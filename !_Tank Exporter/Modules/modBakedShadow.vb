Imports Tao.OpenGl

' Baked shadows for the environment (terrain, and the trees placed with the Terrain Editor).
'
' The light that shadows the tank (Set Shadow Light: position0/1/2) is a point light ~12 m from the tank.
' Over a 300 m ground it is used as a sun: the direction from the middle of the ground to that light.
' The casters are drawn once from that direction into one big depth texture (2048 to 16384 square, menu
' "Baked Shadow Map") covering the whole ground. A screen pass after the decals (bakedPass_*.glsl) darkens
' the terrain and decals with it; the tree shader looks it up itself (sampler2DShadow, 3x3 PCF).
'
' Baked again only when something changes: the map size or the shadow light (moved, spun or another
' light picked); set baked_dirty for anything else. While the light is moving the baked shadows are
' switched off and the map is baked once the light has been still for a moment.
Module modBakedShadow
    Public baked_shadow_tex As Integer = 0
    Public baked_valid As Boolean = False       ' a map matching the current light exists
    Public baked_dirty As Boolean = True        ' something changed, bake again when the light is still
    Public baked_matrix(15) As Single           ' world -> shadow map (s, t, depth) in 0..1
    Public baked_texel As Single = 0.1!          ' metres per shadow map texel
    Public baked_size_used As Integer = 0

    Private baked_fbo As Integer = 0
    Private baked_tex_size As Integer = 0
    Private baked_light(2) As Single
    Private ReadOnly light_still As New Stopwatch
    Private ReadOnly edits_still As New Stopwatch

    ' Something in the scene changed (trees placed, moved, deleted): bake again once edits stop for a moment.
    Public Sub baked_mark_dirty()
        baked_dirty = True
        edits_still.Restart()
    End Sub

    ' Box the map covers: the whole ground plus room for hills and trees.
    Private Const BOX_HALF As Single = 160.0!
    Private Const BOX_Y_MIN As Single = -8.0!
    Private Const BOX_Y_MAX As Single = 64.0!

    Private Function shadow_light() As Single()
        Select Case selected_light
            Case 1 : Return position1
            Case 2 : Return position2
            Case Else : Return position0
        End Select
    End Function

    ' Called every frame by draw_scene with the 3D view's GL context current, before the G-buffer is bound.
    Public Sub update_baked_shadows()
        If My.Settings.baked_shadow_size <= 0 Then
            If baked_shadow_tex <> 0 Then free_baked_shadows()
            baked_valid = False
            Return
        End If
        Dim lp = shadow_light()
        If lp(0) <> baked_light(0) Or lp(1) <> baked_light(1) Or lp(2) <> baked_light(2) Then
            baked_light(0) = lp(0) : baked_light(1) = lp(1) : baked_light(2) = lp(2)
            baked_valid = False
            baked_dirty = True
            light_still.Restart()
            Return
        End If
        If Not baked_dirty Then Return
        If light_still.IsRunning AndAlso light_still.ElapsedMilliseconds < 300 Then Return
        If edits_still.IsRunning AndAlso edits_still.ElapsedMilliseconds < 400 Then Return
        bake()
    End Sub

    Public Sub free_baked_shadows()
        If baked_fbo <> 0 Then Gl.glDeleteFramebuffersEXT(1, baked_fbo)
        If baked_shadow_tex <> 0 Then Gl.glDeleteTextures(1, baked_shadow_tex)
        baked_fbo = 0 : baked_shadow_tex = 0 : baked_tex_size = 0
        baked_valid = False
    End Sub

    ' Size asked for, cut down to what the card can do.
    Private Function usable_size(want As Integer) As Integer
        Dim max_tex, max_rb As Integer
        Dim vp(1) As Integer
        Gl.glGetIntegerv(Gl.GL_MAX_TEXTURE_SIZE, max_tex)
        Gl.glGetIntegerv(Gl.GL_MAX_RENDERBUFFER_SIZE_EXT, max_rb)
        Gl.glGetIntegerv(Gl.GL_MAX_VIEWPORT_DIMS, vp)
        Dim s = want
        For Each m In {max_tex, max_rb, vp(0), vp(1)}
            If m > 0 AndAlso s > m Then s = m
        Next
        Return s
    End Function

    Private Function make_target(size As Integer) As Boolean
        free_baked_shadows()
        Gl.glGetError()
        Gl.glGenTextures(1, baked_shadow_tex)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, baked_shadow_tex)
        ' 16384^2 at 24 bits would be 1 GB; 16 bits is plenty for this depth range (~2 cm steps)
        Dim fmt = If(size > 8192, Gl.GL_DEPTH_COMPONENT16, Gl.GL_DEPTH_COMPONENT24)
        Gl.glTexImage2D(Gl.GL_TEXTURE_2D, 0, fmt, size, size, 0, Gl.GL_DEPTH_COMPONENT, Gl.GL_UNSIGNED_INT, Nothing)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MIN_FILTER, Gl.GL_LINEAR)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAG_FILTER, Gl.GL_LINEAR)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_S, Gl.GL_CLAMP_TO_EDGE)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_T, Gl.GL_CLAMP_TO_EDGE)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_COMPARE_MODE, Gl.GL_COMPARE_R_TO_TEXTURE)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_COMPARE_FUNC, Gl.GL_LEQUAL)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        If Gl.glGetError() <> Gl.GL_NO_ERROR Then
            free_baked_shadows()
            Return False
        End If
        Gl.glGenFramebuffersEXT(1, baked_fbo)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, baked_fbo)
        Gl.glFramebufferTexture2DEXT(Gl.GL_FRAMEBUFFER_EXT, Gl.GL_DEPTH_ATTACHMENT_EXT, Gl.GL_TEXTURE_2D, baked_shadow_tex, 0)
        Gl.glDrawBuffer(Gl.GL_NONE)
        Gl.glReadBuffer(Gl.GL_NONE)
        Dim status = Gl.glCheckFramebufferStatusEXT(Gl.GL_FRAMEBUFFER_EXT)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, 0)
        If status <> Gl.GL_FRAMEBUFFER_COMPLETE_EXT Then
            free_baked_shadows()
            Return False
        End If
        baked_tex_size = size
        Return True
    End Function

    Private Sub bake()
        baked_dirty = False
        baked_valid = False
        Dim size = usable_size(My.Settings.baked_shadow_size)
        If size <> baked_tex_size Then
            ' if the card can't take it, halve until it fits
            While size >= 1024 AndAlso Not make_target(size)
                size \= 2
            End While
            If baked_tex_size = 0 Then
                frmMain.update_log("Baked shadows: couldn't make a shadow map")
                Return
            End If
            If size <> My.Settings.baked_shadow_size Then
                frmMain.update_log("Baked shadows: couldn't make a " + My.Settings.baked_shadow_size.ToString + " map (card limit or out of memory; x86 runs out first), using " + size.ToString)
            End If
        End If
        size = baked_tex_size
        baked_size_used = size

        ' sun direction: from the middle of the ground to the shadow light, never lower than ~9 degrees
        ' (the middle, not the tank centre, so loading another tank doesn't move the sun)
        Dim lp = shadow_light()
        Dim dx = lp(0), dy = lp(1), dz = lp(2)
        Dim l = CSng(Math.Sqrt(dx * dx + dy * dy + dz * dz))
        If l < 0.001! Then dx = 0 : dy = 1 : dz = 0 : l = 1
        dx /= l : dy /= l : dz /= l
        If dy < 0.15! Then
            dy = 0.15!
            Dim hl = CSng(Math.Sqrt(dx * dx + dz * dz))
            If hl > 0.0001! Then dx *= 0.989! / hl : dz *= 0.989! / hl
        End If
        Dim upx = 0.0!, upy = 1.0!, upz = 0.0!
        If dy > 0.99! Then upy = 0 : upz = 1

        Dim view(15), proj(15) As Single
        Gl.glMatrixMode(Gl.GL_PROJECTION)
        Gl.glPushMatrix()
        Gl.glLoadIdentity()
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        Gl.glPushMatrix()
        Gl.glLoadIdentity()
        Glu.gluLookAt(dx * 500, dy * 500, dz * 500, 0, 0, 0, upx, upy, upz)
        Gl.glGetFloatv(Gl.GL_MODELVIEW_MATRIX, view)

        ' fit an orthographic box around the ground
        Dim minx = Single.MaxValue, maxx = Single.MinValue, miny = Single.MaxValue, maxy = Single.MinValue
        Dim minz = Single.MaxValue, maxz = Single.MinValue
        For Each cx In {-BOX_HALF, BOX_HALF}
            For Each cy In {BOX_Y_MIN, BOX_Y_MAX}
                For Each cz In {-BOX_HALF, BOX_HALF}
                    Dim vx = view(0) * cx + view(4) * cy + view(8) * cz + view(12)
                    Dim vy = view(1) * cx + view(5) * cy + view(9) * cz + view(13)
                    Dim vz = view(2) * cx + view(6) * cy + view(10) * cz + view(14)
                    minx = Math.Min(minx, vx) : maxx = Math.Max(maxx, vx)
                    miny = Math.Min(miny, vy) : maxy = Math.Max(maxy, vy)
                    minz = Math.Min(minz, vz) : maxz = Math.Max(maxz, vz)
                Next
            Next
        Next
        Gl.glMatrixMode(Gl.GL_PROJECTION)
        Gl.glLoadIdentity()
        Gl.glOrtho(minx, maxx, miny, maxy, -maxz - 1.0!, -minz + 1.0!)
        Gl.glGetFloatv(Gl.GL_PROJECTION_MATRIX, proj)
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        baked_texel = Math.Max(maxx - minx, maxy - miny) / size

        ' draw the casters, depth only
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, baked_fbo)
        Gl.glViewport(0, 0, size, size)
        Gl.glUseProgram(0)
        Gl.glClearDepth(1.0)
        Gl.glClear(Gl.GL_DEPTH_BUFFER_BIT)
        Gl.glDisable(Gl.GL_BLEND)
        Gl.glDisable(Gl.GL_CULL_FACE)
        Gl.glDisable(Gl.GL_LIGHTING)
        Gl.glEnable(Gl.GL_DEPTH_TEST)
        Gl.glDepthMask(Gl.GL_TRUE)
        Gl.glColorMask(Gl.GL_FALSE, Gl.GL_FALSE, Gl.GL_FALSE, Gl.GL_FALSE)
        Gl.glEnable(Gl.GL_POLYGON_OFFSET_FILL)
        Gl.glPolygonOffset(1.5!, 4.0!)

        draw_environment_casters()
        draw_placed_tree_casters()

        Gl.glDisable(Gl.GL_POLYGON_OFFSET_FILL)
        Gl.glColorMask(Gl.GL_TRUE, Gl.GL_TRUE, Gl.GL_TRUE, Gl.GL_TRUE)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, 0)

        ' world -> shadow map: bias * proj * view
        Gl.glLoadIdentity()
        Gl.glTranslatef(0.5!, 0.5!, 0.5!)
        Gl.glScalef(0.5!, 0.5!, 0.5!)
        Gl.glMultMatrixf(proj)
        Gl.glMultMatrixf(view)
        Gl.glGetFloatv(Gl.GL_MODELVIEW_MATRIX, baked_matrix)

        Gl.glPopMatrix()
        Gl.glMatrixMode(Gl.GL_PROJECTION)
        Gl.glPopMatrix()
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        baked_valid = True
#If DEBUG Then
        dump_baked_map()
#End If
        frmMain.update_log("Baked shadows: " + size.ToString + " x " + size.ToString + ", " +
                           (baked_texel * 100).ToString("0.0") + " cm per texel")
    End Sub

#If DEBUG Then
    ' Test switch --baked-dump=<file.png>: writes a 1024 px full-resolution crop from the middle of the baked depth map (near = dark) after each bake.
    Private Sub dump_baked_map()
        Dim f = Environment.GetCommandLineArgs().FirstOrDefault(Function(a) a.StartsWith("--baked-dump="))
        If f Is Nothing Then Return
        Dim n = baked_tex_size
        Dim d(n * n - 1) As Single
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, baked_shadow_tex)
        Gl.glGetTexImage(Gl.GL_TEXTURE_2D, 0, Gl.GL_DEPTH_COMPONENT, Gl.GL_FLOAT, d)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Dim o = 1024, stp = Math.Max(1, n \ o)
        Dim lo = Single.MaxValue, hi = Single.MinValue
        For Each v In d
            If v < 1.0! Then lo = Math.Min(lo, v) : hi = Math.Max(hi, v)
        Next
        Using bmp As New Drawing.Bitmap(o, o)
            For y = 0 To o - 1
                For x = 0 To o - 1
                    ' full resolution crop of the middle of the map
                    Dim v = d(Math.Min(n - 1, n \ 2 - o \ 2 + y) * n + Math.Min(n - 1, n \ 2 - o \ 2 + x))
                    Dim g = If(v >= 1.0!, 255, CInt(200 * (v - lo) / Math.Max(0.000001!, hi - lo)))
                    bmp.SetPixel(x, o - 1 - y, Drawing.Color.FromArgb(g, g, g))
                Next
            Next
            bmp.Save(f.Substring(13), Drawing.Imaging.ImageFormat.Png)
        End Using
        frmMain.update_log("Baked shadows: depth range " + lo.ToString + " .. " + hi.ToString)
    End Sub
#End If

    ' The ground. With the new ground loaded, terrain_modelId is its geometry list (both faces), so this stays as is.
    Private Sub draw_environment_casters()
        If terrain_modelId > 0 Then Gl.glCallList(terrain_modelId)
    End Sub

    ' Brightness left in full baked shadow (the tree shader uses the same 0.42)
    Public Const BAKED_DARKNESS As Single = 0.42!

    ' Screen pass after the terrain and decals: rebuilds each pixel's world position from depth and multiplies
    ' the colour buffer by the baked shadow there. One pass covers the terrain and every decal on it, so
    ' neither shader needs to know about the baked map. The colour texture must be the only attachment.
    Public Sub draw_baked_shadows(w As Integer, h As Integer)
        If Not baked_valid OrElse baked_shadow_tex = 0 Then Return
        G_Buffer.get_depth_buffer(w, h)
        Gl.glUseProgram(shader_list.bakedPass_shader)
        Gl.glUniform1i(bakedPass_depthMap, 0)
        Gl.glUniform1i(bakedPass_normalMap, 1)
        Gl.glUniform1f(bakedPass_darkness, BAKED_DARKNESS)
        bind_baked_shadow(2, bakedPass_bakedShadow, bakedPass_bakedMatrix, bakedPass_useBaked, bakedPass_bakedTexel)
        Gl.glActiveTexture(Gl.GL_TEXTURE0 + 1)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, gNormal)
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, gDepth)

        Gl.glDisable(Gl.GL_DEPTH_TEST)
        Gl.glDepthMask(Gl.GL_FALSE)
        Gl.glDisable(Gl.GL_CULL_FACE)
        Gl.glEnable(Gl.GL_BLEND)
        Gl.glBlendFunc(Gl.GL_DST_COLOR, Gl.GL_ZERO)
        Gl.glBegin(Gl.GL_QUADS)
        Gl.glVertex2f(-1, -1) : Gl.glVertex2f(1, -1) : Gl.glVertex2f(1, 1) : Gl.glVertex2f(-1, 1)
        Gl.glEnd()
        Gl.glBlendFunc(Gl.GL_SRC_ALPHA, Gl.GL_ONE_MINUS_SRC_ALPHA)
        Gl.glDisable(Gl.GL_BLEND)
        Gl.glDepthMask(Gl.GL_TRUE)
        Gl.glEnable(Gl.GL_DEPTH_TEST)

        For u = 2 To 0 Step -1
            Gl.glActiveTexture(Gl.GL_TEXTURE0 + u)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Next
        Gl.glUseProgram(0)
    End Sub

    ' Binds the map and sets the four uniforms a shader needs (see baked_shadow() in tree_fragment.glsl)
    Public Sub bind_baked_shadow(unit As Integer, loc_map As Integer, loc_matrix As Integer, loc_use As Integer, loc_texel As Integer)
        Dim use = baked_valid AndAlso baked_shadow_tex <> 0
        Gl.glUniform1i(loc_use, If(use, 1, 0))
        Gl.glUniform1i(loc_map, unit)
        Gl.glUniformMatrix4fv(loc_matrix, 1, 0, baked_matrix)
        Gl.glUniform1f(loc_texel, baked_texel)
        Gl.glActiveTexture(Gl.GL_TEXTURE0 + unit)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, If(use, baked_shadow_tex, 0))
    End Sub
End Module
