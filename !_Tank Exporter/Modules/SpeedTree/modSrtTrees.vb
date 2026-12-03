Imports System.IO
Imports Ionic.Zip
Imports Tao.OpenGl
Imports Tao.Platform.Windows

' World of Tanks' own SpeedTree trees (.srt) for the Terrain Editor.
'
' The game's trees live in the shared_content packages under vegetation/ (Broadleaves, Conifers, Debris,
' Grass, Misc, Outland, palms_cacti), ~900 of them. SrtFile (nuTerra's reader) decodes them; here each
' tree becomes display lists, one per drawn part of LOD 0, textured with the part's own _AM.dds from the
' tree's folder. Bones and collision hulls are skipped.
'
' Models are cached by path, so a tree loaded for the browser preview is the same one that gets placed.
' Everything that touches GL must run with the main 3D view's context current.
Module modSrtTrees

    Public Class SrtPart
        Public List As Integer
        Public Texture As Integer
        Public Foliage As Boolean       ' leaf/frond cards: alpha tested, lit from both sides
        Public Triangles As Integer
    End Class

    Public Class SrtModel
        Public Path As String
        Public Parts As New List(Of SrtPart)
        Public BoundsMin() As Single = {0, 0, 0}
        Public BoundsMax() As Single = {0, 0, 0}
        Public Triangles As Integer
        Public Ok As Boolean
        Public Message As String = ""
    End Class

    Private Class PkgEntry
        Public Package As String
        Public Name As String
    End Class

    Private srt_index As Dictionary(Of String, PkgEntry)      ' every .srt under vegetation/
    Private veg_index As Dictionary(Of String, PkgEntry)      ' every file under vegetation/ (textures)
    Private ReadOnly models As New Dictionary(Of String, SrtModel)(StringComparer.OrdinalIgnoreCase)
    Private ReadOnly textures As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)

    '----------------------------------------------------------------------------------------------
    ' Package index
    '----------------------------------------------------------------------------------------------
    ' Paths of every tree in the game, sorted. The first call reads the package directories (~1-2 s).
    Public Function srt_paths() As List(Of String)
        build_index()
        Dim l = srt_index.Keys.ToList()
        l.Sort(StringComparer.OrdinalIgnoreCase)
        Return l
    End Function

    Private Sub build_index()
        If srt_index IsNot Nothing Then Return
        srt_index = New Dictionary(Of String, PkgEntry)(StringComparer.OrdinalIgnoreCase)
        veg_index = New Dictionary(Of String, PkgEntry)(StringComparer.OrdinalIgnoreCase)
        If shared_pkg_search_list Is Nothing Then Return
        ' name order puts shared_content-partN before the _hd and _sandbox sets, so the first copy of a
        ' texture found is the standard resolution one
        Dim pkgs = shared_pkg_search_list.Where(Function(p) Not String.IsNullOrEmpty(p) AndAlso File.Exists(p)).ToList()
        pkgs.Sort(StringComparer.OrdinalIgnoreCase)
        For Each p In pkgs
            Using z As New ZipFile(p)
                For Each e In z.Entries
                    If e.IsDirectory Then Continue For
                    Dim n = e.FileName.Replace("\", "/")
                    If Not n.StartsWith("vegetation/", StringComparison.OrdinalIgnoreCase) Then Continue For
                    Dim pe As New PkgEntry With {.Package = p, .Name = e.FileName}
                    If Not veg_index.ContainsKey(n) Then veg_index(n) = pe
                    If n.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) AndAlso Not srt_index.ContainsKey(n) Then
                        srt_index(n) = pe
                    End If
                Next
            End Using
        Next
    End Sub

    Private Function read_veg_file(path As String) As Byte()
        build_index()
        Dim pe As PkgEntry = Nothing
        If Not veg_index.TryGetValue(path, pe) Then Return Nothing
        Using z As New ZipFile(pe.Package)
            Dim e = z(pe.Name)
            If e Is Nothing Then Return Nothing
            Using ms As New MemoryStream
                e.Extract(ms)
                Return ms.ToArray()
            End Using
        End Using
    End Function

    '----------------------------------------------------------------------------------------------
    ' Models
    '----------------------------------------------------------------------------------------------
    ' Loads (once) and returns a tree. Never Nothing: check .Ok and .Message.
    Public Function get_srt_model(path As String) As SrtModel
        Dim m As SrtModel = Nothing
        If models.TryGetValue(path, m) Then Return m
        m = New SrtModel With {.Path = path}
        models(path) = m
        Try
            Dim bytes = read_veg_file(path)
            If bytes Is Nothing Then m.Message = "not found in the packages" : Return m
            Dim srt = SrtFile.FromBytes(bytes, path)
            If Not srt.Solved Then m.Message = "can't decode: " + srt.Notes : Return m
            Dim dir = path.Substring(0, path.LastIndexOf("/"c) + 1)
            Dim lo() As Single = {Single.MaxValue, Single.MaxValue, Single.MaxValue}
            Dim hi() As Single = {Single.MinValue, Single.MinValue, Single.MinValue}
            For Each dc In srt.DrawCalls
                If dc.Lod <> 0 OrElse Not dc.Renderable OrElse dc.Structural Then Continue For
                If dc.Positions Is Nothing OrElse dc.Indices Is Nothing OrElse dc.IndexCount = 0 Then Continue For
                Dim foliage = dc.Kind <> SrtFile.PartKind.Skin
                Dim tex_name = dc.DiffuseTexture
                If String.IsNullOrEmpty(tex_name) Then tex_name = If(foliage, srt.FoliageTexture, srt.BarkTexture)
                Dim part As New SrtPart With {.Foliage = foliage, .Triangles = dc.IndexCount \ 3}
                If Not String.IsNullOrEmpty(tex_name) Then part.Texture = load_tree_texture(dir + tex_name)
                part.List = compile_part(dc)
                m.Parts.Add(part)
                m.Triangles += part.Triangles
                For v = 0 To dc.VertexCount - 1
                    For a = 0 To 2
                        Dim c = dc.Positions(v * 3 + a)
                        If c < lo(a) Then lo(a) = c
                        If c > hi(a) Then hi(a) = c
                    Next
                Next
            Next
            If m.Parts.Count = 0 Then m.Message = "nothing to draw in LOD 0" : Return m
            m.BoundsMin = lo : m.BoundsMax = hi
            m.Ok = True
        Catch ex As Exception
            m.Message = "failed: " + ex.Message
        End Try
        Return m
    End Function

    Private Function compile_part(dc As SrtFile.DrawCall) As Integer
        Dim id = Gl.glGenLists(1)
        Gl.glNewList(id, Gl.GL_COMPILE)
        Gl.glBegin(Gl.GL_TRIANGLES)
        Dim has_n = dc.Normals IsNot Nothing
        For k = 0 To dc.IndexCount - 1
            Dim v = CInt(dc.Indices(k))
            If has_n Then Gl.glNormal3f(dc.Normals(v * 3), dc.Normals(v * 3 + 1), dc.Normals(v * 3 + 2))
            Gl.glTexCoord2f(dc.TexCoords(v * 2), dc.TexCoords(v * 2 + 1))
            Gl.glVertex3f(dc.Positions(v * 3), dc.Positions(v * 3 + 1), dc.Positions(v * 3 + 2))
        Next
        Gl.glEnd()
        Gl.glEndList()
        Return id
    End Function

    Private Function load_tree_texture(path As String) As Integer
        Dim id As Integer
        If textures.TryGetValue(path, id) Then Return id
        id = 0
        Dim bytes = read_veg_file(path)
        If bytes IsNot Nothing Then
            Using ms As New MemoryStream(bytes)
                id = get_texture_from_stream(ms)
            End Using
            If id > 0 Then
                Gl.glBindTexture(Gl.GL_TEXTURE_2D, id)
                Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_S, Gl.GL_REPEAT)   ' bark tiles
                Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_T, Gl.GL_REPEAT)
                Gl.glTexParameterf(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAX_ANISOTROPY_EXT, largestAnsio)
                Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
            End If
        End If
        textures(path) = id
        Return id
    End Function

    '----------------------------------------------------------------------------------------------
    ' Preview: the tree drawn into an off-screen buffer and handed back as a Bitmap
    '----------------------------------------------------------------------------------------------
    Private pv_fbo, pv_color, pv_depth, pv_w, pv_h As Integer

    Private Sub make_preview_target(w As Integer, h As Integer)
        If pv_fbo <> 0 AndAlso w = pv_w AndAlso h = pv_h Then Return
        If pv_fbo <> 0 Then
            Gl.glDeleteFramebuffersEXT(1, pv_fbo)
            Gl.glDeleteTextures(1, pv_color)
            Gl.glDeleteRenderbuffersEXT(1, pv_depth)
        End If
        pv_w = w : pv_h = h
        Gl.glGenTextures(1, pv_color)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, pv_color)
        Gl.glTexImage2D(Gl.GL_TEXTURE_2D, 0, Gl.GL_RGBA8, w, h, 0, Gl.GL_RGBA, Gl.GL_UNSIGNED_BYTE, Nothing)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MIN_FILTER, Gl.GL_LINEAR)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Gl.glGenRenderbuffersEXT(1, pv_depth)
        Gl.glBindRenderbufferEXT(Gl.GL_RENDERBUFFER_EXT, pv_depth)
        Gl.glRenderbufferStorageEXT(Gl.GL_RENDERBUFFER_EXT, Gl.GL_DEPTH_COMPONENT24, w, h)
        Gl.glBindRenderbufferEXT(Gl.GL_RENDERBUFFER_EXT, 0)
        Gl.glGenFramebuffersEXT(1, pv_fbo)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, pv_fbo)
        Gl.glFramebufferTexture2DEXT(Gl.GL_FRAMEBUFFER_EXT, Gl.GL_COLOR_ATTACHMENT0_EXT, Gl.GL_TEXTURE_2D, pv_color, 0)
        Gl.glFramebufferRenderbufferEXT(Gl.GL_FRAMEBUFFER_EXT, Gl.GL_DEPTH_ATTACHMENT_EXT, Gl.GL_RENDERBUFFER_EXT, pv_depth)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, 0)
    End Sub

    ' yaw/pitch in radians around the tree, zoom 1 = whole tree in view.
    Public Function render_tree_preview(m As SrtModel, w As Integer, h As Integer,
                                        yaw As Single, pitch As Single, zoom As Single) As Drawing.Bitmap
        If m Is Nothing OrElse Not m.Ok Then Return Nothing
        Return render_preview(m.BoundsMin, m.BoundsMax, w, h, yaw, pitch, zoom,
            Sub()
                For Each p In m.Parts
                    Gl.glUniform1i(srtPreview_foliage, If(p.Foliage, 1, 0))
                    Gl.glUniform1i(srtPreview_hasTexture, If(p.Texture > 0, 1, 0))
                    Gl.glBindTexture(Gl.GL_TEXTURE_2D, p.Texture)
                    Gl.glCallList(p.List)
                Next
            End Sub)
    End Function

    ' The same for a model of the Models... window
    Public Function render_prop_preview(m As PropModel, w As Integer, h As Integer,
                                        yaw As Single, pitch As Single, zoom As Single) As Drawing.Bitmap
        If m Is Nothing OrElse Not m.Ok Then Return Nothing
        Return render_preview(m.BoundsMin, m.BoundsMax, w, h, yaw, pitch, zoom,
            Sub()
                For Each p In m.Parts
                    Gl.glUniform1i(srtPreview_foliage, If(p.AlphaTest, 1, 0))
                    Gl.glUniform1i(srtPreview_hasTexture, If(p.ColorTex > 0, 1, 0))
                    Gl.glBindTexture(Gl.GL_TEXTURE_2D, p.ColorTex)
                    Gl.glCallList(p.DisplayList)
                Next
            End Sub)
    End Function

    Private Function render_preview(bmin() As Single, bmax() As Single, w As Integer, h As Integer,
                                    yaw As Single, pitch As Single, zoom As Single, draw As Action) As Drawing.Bitmap
        If w < 8 OrElse h < 8 Then Return Nothing
        If Not Wgl.wglMakeCurrent(pb1_hDC, pb1_hRC) Then Return Nothing
        make_preview_target(w, h)

        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, pv_fbo)
        Gl.glDrawBuffer(Gl.GL_COLOR_ATTACHMENT0_EXT)
        Gl.glViewport(0, 0, w, h)
        Gl.glClearColor(0.3!, 0.33!, 0.36!, 1.0!)
        Gl.glClear(Gl.GL_COLOR_BUFFER_BIT Or Gl.GL_DEPTH_BUFFER_BIT)

        Dim cx = (bmin(0) + bmax(0)) / 2, cy = (bmin(1) + bmax(1)) / 2
        Dim cz = (bmin(2) + bmax(2)) / 2
        Dim ext = Math.Max(bmax(0) - bmin(0), Math.Max(bmax(1) - bmin(1), bmax(2) - bmin(2)))
        Dim dist = Math.Max(0.5!, ext * 1.45! / Math.Max(0.1!, zoom))

        Gl.glMatrixMode(Gl.GL_PROJECTION)
        Gl.glPushMatrix()
        Gl.glLoadIdentity()
        Glu.gluPerspective(40.0, w / CDbl(h), dist * 0.01, dist * 10 + ext)
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        Gl.glPushMatrix()
        Gl.glLoadIdentity()
        Dim ex = cx + dist * Math.Cos(pitch) * Math.Sin(yaw)
        Dim ey = cy + dist * Math.Sin(pitch)
        Dim ez = cz + dist * Math.Cos(pitch) * Math.Cos(yaw)
        Glu.gluLookAt(ex, ey, ez, cx, cy, cz, 0, 1, 0)

        Gl.glEnable(Gl.GL_DEPTH_TEST)
        Gl.glDepthMask(Gl.GL_TRUE)
        Gl.glDisable(Gl.GL_BLEND)
        Gl.glDisable(Gl.GL_CULL_FACE)
        Gl.glUseProgram(shader_list.srtPreview_shader)
        Gl.glUniform1i(srtPreview_colorMap, 0)
        Gl.glUniform3f(srtPreview_lightDir, 0.45!, 0.8!, 0.4!)
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
        draw()
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Gl.glUseProgram(0)

        Dim px(w * h * 4 - 1) As Byte
        Gl.glPixelStorei(Gl.GL_PACK_ALIGNMENT, 1)
        Gl.glReadBuffer(Gl.GL_COLOR_ATTACHMENT0_EXT)
        Gl.glReadPixels(0, 0, w, h, Gl.GL_BGRA, Gl.GL_UNSIGNED_BYTE, px)

        Gl.glPopMatrix()
        Gl.glMatrixMode(Gl.GL_PROJECTION)
        Gl.glPopMatrix()
        Gl.glMatrixMode(Gl.GL_MODELVIEW)
        Gl.glBindFramebufferEXT(Gl.GL_FRAMEBUFFER_EXT, 0)
        Gl.glDrawBuffer(Gl.GL_BACK)
        Gl.glReadBuffer(Gl.GL_BACK)

        Dim bmp As New Drawing.Bitmap(w, h, Drawing.Imaging.PixelFormat.Format32bppArgb)
        Dim bd = bmp.LockBits(New Drawing.Rectangle(0, 0, w, h), Drawing.Imaging.ImageLockMode.WriteOnly, Drawing.Imaging.PixelFormat.Format32bppArgb)
        For y = 0 To h - 1
            Dim row = (h - 1 - y) * w * 4
            For x = 0 To w - 1
                px(row + x * 4 + 3) = 255
            Next
            Runtime.InteropServices.Marshal.Copy(px, row, bd.Scan0 + y * bd.Stride, w * 4)
        Next
        bmp.UnlockBits(bd)
        Return bmp
    End Function
End Module
