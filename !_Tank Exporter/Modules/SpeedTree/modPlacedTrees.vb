Imports System.Globalization
Imports System.IO
Imports Tao.OpenGl

' Trees placed with the Terrain Editor (Trees... window): World of Tanks .srt trees standing on the ground.
' Models (Models... window: pillboxes, field guns, game .model files loaded by modPropModels) are placed,
' edited, drawn and saved the same way and live in the same list; PlacedTree.IsProp tells them apart.
'
'   Place:   Trees... > Place, then left click the ground in the 3D view (one tree per Place; Esc cancels)
'   Select:  its row in the decal list, middle click near it, or decal-style box picking ("pick" + middle click)
'   Edit:    the decal handle panel: move (stays on the ground), turn (around the trunk), scale; Delete key
'
' The ground point under the mouse comes from the depth buffer, read while the 3D view is drawn, right
' after the terrain and decals and before the tank and the trees, so clicks land on the ground only.
'
' Trees are stored with the decals: each tree is a row at the end of the decal list (DecalName = the
' .srt path, DecalID = -1, the decal transform columns hold position, yaw (RotationY, radians), width
' (ScaleX = ScaleZ) and height (ScaleY))
' and is saved and loaded with decal_layout.csv. Tree rows always follow the decal rows, so a decal's row
' number stays its index in decal_matrix_list.
Module modPlacedTrees

    Public Class PlacedTree
        Public Path As String
        Public X, Y, Z As Single
        Public Yaw As Single = 0      ' degrees, around the trunk
        Public Pitch As Single = 0    ' degrees, models only: tilt around X
        Public Roll As Single = 0     ' degrees, models only: tilt around Z
        Public Scale As Single = 1    ' width: X and Z together, so a tree never turns oval
        Public ScaleY As Single = 1   ' height

        ' A game model (.model, modPropModels) rather than a SpeedTree tree
        Public ReadOnly Property IsProp As Boolean
            Get
                Return Path IsNot Nothing AndAlso Path.EndsWith(".model", StringComparison.OrdinalIgnoreCase)
            End Get
        End Property

        ' Column-major world matrix: translate * rotY(yaw) * rotX(pitch) * rotZ(roll) * scale (Scale, ScaleY, Scale)
        Public Function Matrix() As Single()
            Dim d2r = Math.PI / 180.0
            Dim cy = Math.Cos(Yaw * d2r), sy = Math.Sin(Yaw * d2r)
            Dim cp = Math.Cos(Pitch * d2r), sp = Math.Sin(Pitch * d2r)
            Dim cr = Math.Cos(Roll * d2r), sr = Math.Sin(Roll * d2r)
            ' R = Ry * Rx * Rz, by columns
            Dim r00 = cy * cr + sy * sp * sr, r10 = cp * sr, r20 = -sy * cr + cy * sp * sr
            Dim r01 = -cy * sr + sy * sp * cr, r11 = cp * cr, r21 = sy * sr + cy * sp * cr
            Dim r02 = sy * cp, r12 = -sp, r22 = cy * cp
            Return {CSng(r00 * Scale), CSng(r10 * Scale), CSng(r20 * Scale), 0,
                    CSng(r01 * ScaleY), CSng(r11 * ScaleY), CSng(r21 * ScaleY), 0,
                    CSng(r02 * Scale), CSng(r12 * Scale), CSng(r22 * Scale), 0,
                    X, Y, Z, 1}
        End Function
    End Class

    Public placed_trees As New List(Of PlacedTree)
    Public selected_tree As Integer = -1
    Public picked_tree As Integer = -1     ' tree box under the mouse while "pick" is on (mouse_pick_decal)
    ' Non-empty: the next left click on the ground places this tree (place mode)
    Public tree_place_path As String = ""

    ' The 3D view's matrices as they were when the ground was drawn (for picking and selecting)
    Private view_mv(15), view_proj(15) As Double
    Private view_vp(3) As Integer
    Private have_view As Boolean
    Private pick_pending As Boolean
    Private pick_x, pick_y As Integer

    ' Model-space box of a placed tree or model; False while its model can't load
    Public Function item_bounds(t As PlacedTree, ByRef lo() As Single, ByRef hi() As Single) As Boolean
        If t.IsProp Then
            Dim pm = get_prop_model(t.Path)
            If Not pm.Ok Then Return False
            lo = pm.BoundsMin : hi = pm.BoundsMax
        Else
            Dim m = get_srt_model(t.Path)
            If Not m.Ok Then Return False
            lo = m.BoundsMin : hi = m.BoundsMax
        End If
        Return True
    End Function

    ' The Place buttons of both windows show the place mode
    Public Sub notify_place_mode()
        If frmMain.tree_browser IsNot Nothing Then frmMain.tree_browser.place_mode_changed()
        If frmMain.model_browser IsNot Nothing Then frmMain.model_browser.place_mode_changed()
    End Sub

    '----------------------------------------------------------------------------------------------
    ' Ground under the trees. When the new ground lands this becomes
    '     If GROUND_LOADED Then Return ground_height(x, z)
    ' until then the old terrain.te mesh is sampled on a 2 m grid.
    '----------------------------------------------------------------------------------------------
    Private te_heights(,) As Single
    Private Const TE_STEP As Single = 2.0!
    Private Const TE_HALF As Single = 154.0!

    Public Function ground_y(x As Single, z As Single) As Single
        If te_heights Is Nothing Then load_te_heights()
        If te_heights Is Nothing Then Return 0
        Dim gx = (x + TE_HALF) / TE_STEP, gz = (z + TE_HALF) / TE_STEP
        Dim m = te_heights.GetLength(0) - 1
        gx = Math.Max(0, Math.Min(m - 0.001!, gx)) : gz = Math.Max(0, Math.Min(m - 0.001!, gz))
        Dim i = CInt(Math.Floor(gx)), j = CInt(Math.Floor(gz))
        Dim fx = gx - i, fz = gz - j
        Dim a = te_heights(i, j) * (1 - fx) + te_heights(i + 1, j) * fx
        Dim b = te_heights(i, j + 1) * (1 - fx) + te_heights(i + 1, j + 1) * fx
        Return a * (1 - fz) + b * fz
    End Function

    Private Sub load_te_heights()
        Dim f = Path.Combine(Application.StartupPath, "resources\models\terrain.te")
        If Not File.Exists(f) Then Return
        Dim data = File.ReadAllBytes(f)
        Dim tri_count = BitConverter.ToInt32(data, 0)
        Dim m = CInt(TE_HALF * 2 / TE_STEP)
        Dim g(m, m) As Single
        Dim hit(m, m) As Boolean
        Dim px(2), py(2), pz(2) As Single
        For t = 0 To tri_count - 1
            For v = 0 To 2
                Dim o = 4 + (t * 3 + v) * 32 + 20   ' normal(12) uv(8) position(12)
                px(v) = BitConverter.ToSingle(data, o)
                py(v) = BitConverter.ToSingle(data, o + 4)
                pz(v) = BitConverter.ToSingle(data, o + 8)
            Next
            Dim ax = px(1) - px(0), az = pz(1) - pz(0), bx = px(2) - px(0), bz = pz(2) - pz(0)
            Dim den = ax * bz - az * bx
            If Math.Abs(den) < 0.000001! Then Continue For
            Dim i0 = Math.Max(0, CInt(Math.Ceiling((Math.Min(px(0), Math.Min(px(1), px(2))) + TE_HALF) / TE_STEP)))
            Dim i1 = Math.Min(m, CInt(Math.Floor((Math.Max(px(0), Math.Max(px(1), px(2))) + TE_HALF) / TE_STEP)))
            Dim j0 = Math.Max(0, CInt(Math.Ceiling((Math.Min(pz(0), Math.Min(pz(1), pz(2))) + TE_HALF) / TE_STEP)))
            Dim j1 = Math.Min(m, CInt(Math.Floor((Math.Max(pz(0), Math.Max(pz(1), pz(2))) + TE_HALF) / TE_STEP)))
            For i = i0 To i1
                For j = j0 To j1
                    Dim qx = i * TE_STEP - TE_HALF - px(0), qz = j * TE_STEP - TE_HALF - pz(0)
                    Dim s = (qx * bz - qz * bx) / den
                    Dim u = (ax * qz - az * qx) / den
                    If s < -0.0001! Or u < -0.0001! Or s + u > 1.0001! Then Continue For
                    Dim y = py(0) + s * (py(1) - py(0)) + u * (py(2) - py(0))
                    If Not hit(i, j) OrElse y > g(i, j) Then g(i, j) = y : hit(i, j) = True
                Next
            Next
        Next
        te_heights = g
    End Sub

    '----------------------------------------------------------------------------------------------
    ' Placing and selecting
    '----------------------------------------------------------------------------------------------
    ' Left click in place mode: remember the pixel, the next frame reads the ground under it.
    Public Sub request_ground_pick(x As Integer, y As Integer)
        pick_x = x : pick_y = y
        pick_pending = True
    End Sub

    ' Called by draw_scene with the G-buffer bound, after the terrain and decals, before the tank.
    Public Sub capture_view_and_pick()
        Gl.glGetDoublev(Gl.GL_MODELVIEW_MATRIX, view_mv)
        Gl.glGetDoublev(Gl.GL_PROJECTION_MATRIX, view_proj)
        Gl.glGetIntegerv(Gl.GL_VIEWPORT, view_vp)
        have_view = True
        If Not pick_pending Then Return
        pick_pending = False
        If tree_place_path = "" Then Return
        Dim wy = view_vp(3) - 1 - pick_y
        If pick_x < 0 OrElse wy < 0 OrElse pick_x >= view_vp(2) OrElse wy >= view_vp(3) Then Return
        Dim d(0) As Single
        Gl.glReadPixels(pick_x, wy, 1, 1, Gl.GL_DEPTH_COMPONENT, Gl.GL_FLOAT, d)
        If d(0) >= 0.99999! Then Return                     ' sky
        Dim ox, oy, oz As Double
        Glu.gluUnProject(pick_x, wy, d(0), view_mv, view_proj, view_vp, ox, oy, oz)
        Dim t As New PlacedTree With {.Path = tree_place_path, .X = CSng(ox), .Y = CSng(oy), .Z = CSng(oz),
                                      .Yaw = CSng(New Random().NextDouble() * 360.0)}
        placed_trees.Add(t)
        selected_tree = placed_trees.Count - 1
        tree_place_path = ""                ' one tree per Place
        notify_place_mode()
        frmMain.sync_tree_rows()
        baked_mark_dirty()
    End Sub

    ' Middle click: the placed tree whose trunk (base to top, on screen) is nearest the mouse,
    ' within 25 px. -1 when none.
    Public Function tree_at_screen(mx As Integer, my As Integer) As Integer
        If Not have_view Then Return -1
        Dim best = -1, best_d = 25.0
        For i = 0 To placed_trees.Count - 1
            Dim t = placed_trees(i)
            Dim lo() As Single = Nothing, hi() As Single = Nothing
            Dim h = If(item_bounds(t, lo, hi), Math.Max(1.0!, hi(1) * t.ScaleY), 5.0!)
            Dim ax, ay, az, bx, by, bz As Double
            Glu.gluProject(t.X, t.Y, t.Z, view_mv, view_proj, view_vp, ax, ay, az)
            Glu.gluProject(t.X, t.Y + h * 0.6, t.Z, view_mv, view_proj, view_vp, bx, by, bz)
            If az > 1 OrElse bz > 1 Then Continue For      ' behind the camera
            ay = view_vp(3) - 1 - ay : by = view_vp(3) - 1 - by
            Dim dx = bx - ax, dy = by - ay
            Dim l2 = dx * dx + dy * dy
            Dim u = If(l2 > 0, Math.Max(0, Math.Min(1, ((mx - ax) * dx + (my - ay) * dy) / l2)), 0)
            Dim px = ax + u * dx - mx, py = ay + u * dy - my
            Dim dist = Math.Sqrt(px * px + py * py)
            If dist < best_d Then best_d = dist : best = i
        Next
        Return best
    End Function

    '----------------------------------------------------------------------------------------------
    ' Editing with the decal handle panel (upton states: 1-4 scale, 5/7 move on the ground,
    ' 6 up/down, 8-10 turn). dx/dy are the mouse movement in pixels.
    '----------------------------------------------------------------------------------------------
    Public Sub edit_selected_tree(state As Integer, dx As Single, dy As Single, cam_x_angle As Single, view_radius As Single, speed As Single)
        If selected_tree < 0 OrElse selected_tree >= placed_trees.Count Then Return
        Dim t = placed_trees(selected_tree)
        Dim ms = CSng(Math.Sin((view_radius / 80.0!) * (Math.PI / 2.0))) * speed * 0.2!
        Select Case state
            Case 1, 3   ' X or Z: the width, both together
                t.Scale = clamp_scale(t.Scale * (1.0! - dy * 0.005! * speed))
            Case 2      ' Y: the height only
                t.ScaleY = clamp_scale(t.ScaleY * (1.0! - dy * 0.005! * speed))
            Case 4      ' U: the whole tree, drag up = bigger, like the decals' U
                Dim k = 1.0! + dy * 0.005! * speed
                t.Scale = clamp_scale(t.Scale * k)
                t.ScaleY = clamp_scale(t.ScaleY * k)
            Case 5, 7
                Dim x = dx * ms, z = dy * ms
                Dim offset = t.Y - ground_y(t.X, t.Z)       ' keep how far it was sunk or raised
                t.X += (x * -CSng(Math.Cos(cam_x_angle))) + (z * -CSng(Math.Sin(cam_x_angle)))
                t.Z += (z * -CSng(Math.Cos(cam_x_angle))) + (x * CSng(Math.Sin(cam_x_angle)))
                t.Y = ground_y(t.X, t.Z) + offset
            Case 6
                t.Y -= dy * ms
            Case 8, 9, 10
                Dim turn = dy * 0.5! * speed
                If t.IsProp AndAlso state = 8 Then         ' models tilt too, to sit into a slope
                    t.Pitch = Math.Max(-60.0!, Math.Min(60.0!, t.Pitch + turn))
                ElseIf t.IsProp AndAlso state = 10 Then
                    t.Roll = Math.Max(-60.0!, Math.Min(60.0!, t.Roll + turn))
                Else
                    t.Yaw += turn
                End If
        End Select
        trees_changed()
    End Sub

    Private Function clamp_scale(v As Single) As Single
        Return Math.Max(0.1!, Math.Min(10.0!, v))
    End Function

    Public Sub delete_selected_tree()
        If selected_tree < 0 OrElse selected_tree >= placed_trees.Count Then Return
        placed_trees.RemoveAt(selected_tree)
        selected_tree = -1
        frmMain.sync_tree_rows()
        baked_mark_dirty()
    End Sub

    ' A copy of the selected tree 3 m to the side, selected
    Public Sub copy_selected_tree()
        If selected_tree < 0 OrElse selected_tree >= placed_trees.Count Then Return
        Dim o = placed_trees(selected_tree)
        Dim t As New PlacedTree With {.Path = o.Path, .X = o.X + 3, .Z = o.Z, .Yaw = o.Yaw + 37, .Pitch = o.Pitch, .Roll = o.Roll, .Scale = o.Scale, .ScaleY = o.ScaleY}
        t.Y = ground_y(t.X, t.Z) + (o.Y - ground_y(o.X, o.Z))
        placed_trees.Add(t)
        selected_tree = placed_trees.Count - 1
        frmMain.sync_tree_rows()
        baked_mark_dirty()
    End Sub

    ' After a handle edit: only the selected tree's row changes
    Private Sub trees_changed()
        frmMain.update_tree_row(selected_tree)
        baked_mark_dirty()
    End Sub

    '----------------------------------------------------------------------------------------------
    ' Rows in the decal list
    '----------------------------------------------------------------------------------------------
    Public Function is_tree_row(r As DataGridViewRow) As Boolean
        If r Is Nothing OrElse r.DataGridView Is Nothing OrElse Not r.DataGridView.Columns.Contains("DecalID") Then Return False
        Dim v = r.Cells("DecalID").Value
        If v Is Nothing Then Return False
        Dim s = v.ToString().Trim()
        Return s = "-1" OrElse s = "-2"         ' -1 tree, -2 model
    End Function

    Public Function is_model_row(r As DataGridViewRow) As Boolean
        If Not is_tree_row(r) Then Return False
        Return r.Cells("DecalID").Value.ToString().Trim() = "-2"
    End Function

    Public Sub fill_tree_row(r As DataGridViewRow, t As PlacedTree)
        Dim cells As New Dictionary(Of String, Object) From {
            {"DecalName", t.Path}, {"DecalID", If(t.IsProp, -2, -1)}, {"Alpha", 100.0!}, {"Level", 100.0!},
            {"U_Wrap", 1.0!}, {"V_Wrap", 1.0!}, {"UV_Rot", 4},
            {"ScaleX", t.Scale}, {"ScaleY", t.ScaleY}, {"ScaleZ", t.Scale},
            {"TranslateX", t.X}, {"TranslateY", t.Y}, {"TranslateZ", t.Z},
            {"RotationX", CSng(t.Pitch * Math.PI / 180.0)}, {"RotationY", CSng(t.Yaw * Math.PI / 180.0)},
            {"RotationZ", CSng(t.Roll * Math.PI / 180.0)},
            {"U_Wrap_Index", 4}, {"V_Wrap_Index", 4}, {"UV_Rot_Index", 4}}
        For Each kv In cells
            If r.DataGridView.Columns.Contains(kv.Key) Then r.Cells(kv.Key).Value = kv.Value
        Next
    End Sub

    Public Function tree_from_row(r As DataGridViewRow) As PlacedTree
        Dim f = Function(name As String) As Single
                    If Not r.DataGridView.Columns.Contains(name) OrElse r.Cells(name).Value Is Nothing Then Return 0
                    Dim v As Single
                    Single.TryParse(r.Cells(name).Value.ToString(), v)
                    Return v
                End Function
        Dim sc = f("ScaleX"), sy = f("ScaleY")
        Return New PlacedTree With {.Path = Convert.ToString(r.Cells("DecalName").Value),
                                    .X = f("TranslateX"), .Y = f("TranslateY"), .Z = f("TranslateZ"),
                                    .Yaw = CSng(f("RotationY") * 180.0 / Math.PI), .Scale = If(sc > 0, sc, 1.0!),
                                    .Pitch = CSng(f("RotationX") * 180.0 / Math.PI), .Roll = CSng(f("RotationZ") * 180.0 / Math.PI),
                                    .ScaleY = If(sy > 0, sy, If(sc > 0, sc, 1.0!))}
    End Function

    '----------------------------------------------------------------------------------------------
    ' Drawing
    '----------------------------------------------------------------------------------------------
    ' Into the G-buffer like the terrain (tree shader, mode 1 = leaf cards, mode 2 = bark), after the decals.
    Public Sub draw_placed_trees(fog_shift As Single)
        If placed_trees.Count = 0 Then Return
        Gl.glDisable(Gl.GL_BLEND)
        Gl.glEnable(Gl.GL_DEPTH_TEST)
        Dim front_face(0) As Integer
        Gl.glGetIntegerv(Gl.GL_FRONT_FACE, front_face)
        Dim cull_was_on = Gl.glIsEnabled(Gl.GL_CULL_FACE)
        Gl.glDisable(Gl.GL_CULL_FACE)

        Gl.glUseProgram(shader_list.tree_shader)
        Gl.glUniform1i(tree_atlasAM, 4)
        Gl.glUniform1i(tree_gradient, 5)
        Gl.glUniform1i(tree_noise, 6)
        Gl.glUniform1f(tree_shift, fog_shift)
        Gl.glUniform3f(tree_camPosition, eyeX, eyeY, eyeZ)
        Gl.glActiveTexture(Gl.GL_TEXTURE0 + 5)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, gradient_lookup_id)
        Gl.glActiveTexture(Gl.GL_TEXTURE0 + 6)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, terrain_noise_id)
        bind_baked_shadow(7, tree_bakedShadow, tree_bakedMatrix, tree_useBaked, tree_bakedTexel)
        Gl.glActiveTexture(Gl.GL_TEXTURE0 + 4)
        Gl.glColor4f(0, 1, 1, 1)        ' gl_Color.r = burnt amount: none
        For Each t In placed_trees
            If t.IsProp Then
                Dim pm = get_prop_model(t.Path)
                If Not pm.Ok Then Continue For
                Gl.glUniformMatrix4fv(tree_world, 1, 0, t.Matrix())
                Gl.glFrontFace(Gl.GL_CCW)       ' game models: front faces CCW (the shader flips back-face normals)
                For Each pp In pm.Parts
                    Gl.glUniform1i(tree_mode, If(pp.AlphaTest, 1, 2))
                    Gl.glBindTexture(Gl.GL_TEXTURE_2D, pp.ColorTex)
                    Gl.glCallList(pp.DisplayList)
                Next
                Gl.glFrontFace(front_face(0))
                Continue For
            End If
            Dim m = get_srt_model(t.Path)
            If Not m.Ok Then Continue For
            Gl.glUniformMatrix4fv(tree_world, 1, 0, t.Matrix())
            For Each p In m.Parts
                Gl.glUniform1i(tree_mode, If(p.Foliage, 1, 2))
                Gl.glBindTexture(Gl.GL_TEXTURE_2D, p.Texture)
                Gl.glCallList(p.List)
            Next
        Next
        For u = 7 To 4 Step -1
            Gl.glActiveTexture(Gl.GL_TEXTURE0 + u)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Next
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
        Gl.glUseProgram(0)
        If cull_was_on <> 0 Then Gl.glEnable(Gl.GL_CULL_FACE)
        Gl.glFrontFace(front_face(0))
    End Sub

    ' Depth only, for the baked shadow map: fixed function, leaf cards alpha tested.
    Public Sub draw_placed_tree_casters()
        If placed_trees.Count = 0 Then Return
        Dim tex2d_was_on = Gl.glIsEnabled(Gl.GL_TEXTURE_2D)
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
        Gl.glEnable(Gl.GL_TEXTURE_2D)
        Gl.glAlphaFunc(Gl.GL_GREATER, 0.4!)
        Gl.glColor4f(1, 1, 1, 1)
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        For Each t In placed_trees
            If t.IsProp Then
                Dim pm = get_prop_model(t.Path)
                If Not pm.Ok Then Continue For
                Gl.glPushMatrix()
                Gl.glMultMatrixf(t.Matrix())
                For Each pp In pm.Parts
                    If pp.AlphaTest Then Gl.glEnable(Gl.GL_ALPHA_TEST) Else Gl.glDisable(Gl.GL_ALPHA_TEST)
                    Gl.glBindTexture(Gl.GL_TEXTURE_2D, pp.ColorTex)
                    Gl.glCallList(pp.DisplayList)
                Next
                Gl.glPopMatrix()
                Continue For
            End If
            Dim m = get_srt_model(t.Path)
            If Not m.Ok Then Continue For
            Gl.glPushMatrix()
            Gl.glMultMatrixf(t.Matrix())
            For Each p In m.Parts
                If p.Foliage Then Gl.glEnable(Gl.GL_ALPHA_TEST) Else Gl.glDisable(Gl.GL_ALPHA_TEST)
                Gl.glBindTexture(Gl.GL_TEXTURE_2D, p.Texture)
                Gl.glCallList(p.List)
            Next
            Gl.glPopMatrix()
        Next
        Gl.glDisable(Gl.GL_ALPHA_TEST)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        If tex2d_was_on = 0 Then Gl.glDisable(Gl.GL_TEXTURE_2D)
    End Sub

    ' Grey of the boxes that are not selected while something is
    Public Const BOX_DIM As Single = 0.3!

    ' The view turns around this tree (its foot)
    Public Sub center_on_tree(i As Integer)
        If i < 0 OrElse i >= placed_trees.Count Then Return
        look_point_x = placed_trees(i).X
        look_point_y = placed_trees(i).Y
        look_point_z = placed_trees(i).Z
    End Sub

    ' Box around every placed tree, like the decal boxes: white, the selected (or picked) one red,
    ' the others dim grey when dim_others is set (something is selected).
    Public Sub draw_tree_boxes(highlight As Integer, dim_others As Boolean)
        If placed_trees.Count = 0 Then Return
        Gl.glUseProgram(0)
        Gl.glDisable(Gl.GL_LIGHTING)
        Gl.glDisable(Gl.GL_TEXTURE_2D)
        For i = 0 To placed_trees.Count - 1
            Gl.glLineWidth(If(i = highlight, 3.0!, 1.5!))
            If i = highlight Then
                Gl.glColor3f(1.0!, 0.0!, 0.0!)
            ElseIf dim_others Then
                Gl.glColor3f(BOX_DIM, BOX_DIM, BOX_DIM)
            Else
                Gl.glColor3f(1.0!, 1.0!, 1.0!)
            End If
            tree_box(i, False)
        Next
        Gl.glLineWidth(1.0!)
    End Sub

    ' Solid boxes in colour (0, i+1, 0) for mouse_pick_decal (decals use the red channel)
    Public Sub draw_tree_pick_boxes()
        For i = 0 To Math.Min(placed_trees.Count, 254) - 1
            Gl.glColor3ub(0, CByte(i + 1), 0)
            tree_box(i, True)
        Next
    End Sub

    Private Sub tree_box(i As Integer, solid As Boolean)
        Dim t = placed_trees(i)
        Dim lo() As Single = Nothing, hi() As Single = Nothing
        If Not item_bounds(t, lo, hi) Then Return
        Dim c(7)() As Single
        For k = 0 To 7
            c(k) = {If((k And 1) = 0, lo(0), hi(0)), If((k And 2) = 0, lo(1), hi(1)), If((k And 4) = 0, lo(2), hi(2))}
        Next
        Gl.glPushMatrix()
        Gl.glMultMatrixf(t.Matrix())
        If solid Then
            Dim faces()() As Integer = {New Integer() {0, 1, 3, 2}, New Integer() {4, 5, 7, 6}, New Integer() {0, 1, 5, 4},
                                        New Integer() {2, 3, 7, 6}, New Integer() {0, 2, 6, 4}, New Integer() {1, 3, 7, 5}}
            Gl.glBegin(Gl.GL_QUADS)
            For Each fc In faces
                For Each k In fc
                    Gl.glVertex3f(c(k)(0), c(k)(1), c(k)(2))
                Next
            Next
            Gl.glEnd()
        Else
            Dim edges()() As Integer = {New Integer() {0, 1}, New Integer() {2, 3}, New Integer() {4, 5}, New Integer() {6, 7},
                                        New Integer() {0, 2}, New Integer() {1, 3}, New Integer() {4, 6}, New Integer() {5, 7},
                                        New Integer() {0, 4}, New Integer() {1, 5}, New Integer() {2, 6}, New Integer() {3, 7}}
            Gl.glBegin(Gl.GL_LINES)
            For Each ed In edges
                Gl.glVertex3f(c(ed(0))(0), c(ed(0))(1), c(ed(0))(2))
                Gl.glVertex3f(c(ed(1))(0), c(ed(1))(1), c(ed(1))(2))
            Next
            Gl.glEnd()
        End If
        Gl.glPopMatrix()
    End Sub
End Module
