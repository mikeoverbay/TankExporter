Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.Runtime.InteropServices
Imports Tao.OpenGl

' Shared by Tank Exporter and Ground Editor: OpenGL side of the ground (textures and display lists).
' Needs a current GL context. The shaders that draw it belong to each program.
Public Class GroundRenderer
    Public ReadOnly Am(GroundSettings.LAYER_COUNT - 1) As Integer
    Public ReadOnly Nm(GroundSettings.LAYER_COUNT - 1) As Integer
    Public DrawList As Integer      ' up-facing triangles with layer weights (gl_Color = 0..3, texcoord1 = 4..5)
    Public ShadowList As Integer    ' geometry only, up- and down-facing triangles (like the old terrain.te)
    Public LayerScale(GroundSettings.LAYER_COUNT - 1) As Single  ' repeats per metre
    Public LayerRot(GroundSettings.LAYER_COUNT - 1) As Single    ' radians

    ' Loads the 6 layers' tiles. Returns "" or a message naming what is missing.
    Public Function LoadTextures(tiles As GroundTiles, settings As GroundSettings) As String
        Dim names As New List(Of String)
        For Each l In settings.Layers
            names.Add(l.Tile + "_AM.dds")
            names.Add(l.Tile + "_NM.dds")
        Next
        Dim data = tiles.ReadMany(names)
        Dim missing = names.Where(Function(n) Not data.ContainsKey(n)).ToList()
        If missing.Count > 0 Then Return "Missing tiles: " + String.Join(", ", missing)
        DeleteTextures()
        For i = 0 To GroundSettings.LAYER_COUNT - 1
            Dim l = settings.Layers(i)
            Am(i) = LoadDds(data(l.Tile + "_AM.dds"))
            Nm(i) = LoadDds(data(l.Tile + "_NM.dds"))
            If Am(i) = 0 OrElse Nm(i) = 0 Then Return "Can't read " + l.Tile
            LayerScale(i) = 1.0! / Math.Max(l.TileMetres, 0.1!)
            LayerRot(i) = CSng(l.RotationDeg * Math.PI / 180.0)
        Next
        Return ""
    End Function

    Public Sub UpdateLayerParams(settings As GroundSettings)
        For i = 0 To GroundSettings.LAYER_COUNT - 1
            LayerScale(i) = 1.0! / Math.Max(settings.Layers(i).TileMetres, 0.1!)
            LayerRot(i) = CSng(settings.Layers(i).RotationDeg * Math.PI / 180.0)
        Next
    End Sub

    Public Sub DeleteTextures()
        For i = 0 To GroundSettings.LAYER_COUNT - 1
            If Am(i) > 0 Then Gl.glDeleteTextures(1, Am(i))
            If Nm(i) > 0 Then Gl.glDeleteTextures(1, Nm(i))
            Am(i) = 0 : Nm(i) = 0
        Next
    End Sub

    ' Binds the layer textures: albedo/height on first_unit.., normals on first_unit+6..
    Public Sub BindTextures(first_unit As Integer)
        For i = 0 To GroundSettings.LAYER_COUNT - 1
            Gl.glActiveTexture(Gl.GL_TEXTURE0 + first_unit + i)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, Am(i))
            Gl.glActiveTexture(Gl.GL_TEXTURE0 + first_unit + GroundSettings.LAYER_COUNT + i)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, Nm(i))
        Next
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
    End Sub

    Public Sub UnbindTextures(first_unit As Integer)
        For u = first_unit + 2 * GroundSettings.LAYER_COUNT - 1 To first_unit Step -1
            Gl.glActiveTexture(Gl.GL_TEXTURE0 + u)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Next
        Gl.glActiveTexture(Gl.GL_TEXTURE0)
    End Sub

    ' Sets the layer uniforms of a ground shader: amMap[6], nmMap[6], layerScale[6], layerRot[6].
    Public Sub SetLayerUniforms(program As Integer, first_unit As Integer)
        For i = 0 To GroundSettings.LAYER_COUNT - 1
            Gl.glUniform1i(Gl.glGetUniformLocation(program, "amMap[" & i & "]"), first_unit + i)
            Gl.glUniform1i(Gl.glGetUniformLocation(program, "nmMap[" & i & "]"), first_unit + GroundSettings.LAYER_COUNT + i)
        Next
        Gl.glUniform1fv(Gl.glGetUniformLocation(program, "layerScale"), GroundSettings.LAYER_COUNT, LayerScale)
        Gl.glUniform1fv(Gl.glGetUniformLocation(program, "layerRot"), GroundSettings.LAYER_COUNT, LayerRot)
    End Sub

    '==============================================================================================
    ' Display lists from the mesh (vertex arrays are copied into the lists at compile time)
    '==============================================================================================
    Public Sub BuildLists(m As GroundMesh)
        DeleteLists()
        Dim pins As New List(Of GCHandle)
        Try
            Dim pin = Function(o As Object) As IntPtr
                          Dim h = GCHandle.Alloc(o, GCHandleType.Pinned)
                          pins.Add(h)
                          Return h.AddrOfPinnedObject()
                      End Function
            Dim pos = pin(m.Positions), nrm = pin(m.Normals), w0 = pin(m.Weights0), w1 = pin(m.Weights1)
            Dim idx = pin(m.Indices)
            Dim flipped_n(m.Normals.Length - 1) As Single
            For i = 0 To m.Normals.Length - 1
                flipped_n(i) = -m.Normals(i)
            Next
            Dim rev(m.Indices.Length - 1) As Integer
            For i = 0 To m.Indices.Length - 1 Step 3
                rev(i) = m.Indices(i) : rev(i + 1) = m.Indices(i + 2) : rev(i + 2) = m.Indices(i + 1)
            Next
            Dim nrm_down = pin(flipped_n), idx_down = pin(rev)

            Gl.glPushClientAttrib(Gl.GL_CLIENT_VERTEX_ARRAY_BIT)
            Gl.glEnableClientState(Gl.GL_VERTEX_ARRAY)
            Gl.glEnableClientState(Gl.GL_NORMAL_ARRAY)
            Gl.glVertexPointer(3, Gl.GL_FLOAT, 0, pos)

            ' draw list: weights in the colour and in texcoord 1
            Gl.glEnableClientState(Gl.GL_COLOR_ARRAY)
            Gl.glColorPointer(4, Gl.GL_FLOAT, 0, w0)
            Gl.glClientActiveTexture(Gl.GL_TEXTURE1)
            Gl.glEnableClientState(Gl.GL_TEXTURE_COORD_ARRAY)
            Gl.glTexCoordPointer(2, Gl.GL_FLOAT, 0, w1)
            Gl.glNormalPointer(Gl.GL_FLOAT, 0, nrm)
            DrawList = Gl.glGenLists(1)
            Gl.glNewList(DrawList, Gl.GL_COMPILE)
            Gl.glDrawElements(Gl.GL_TRIANGLES, m.Indices.Length, Gl.GL_UNSIGNED_INT, idx)
            Gl.glEndList()
            Gl.glDisableClientState(Gl.GL_TEXTURE_COORD_ARRAY)
            Gl.glClientActiveTexture(Gl.GL_TEXTURE0)
            Gl.glDisableClientState(Gl.GL_COLOR_ARRAY)

            ' shadow list: geometry, both sides
            ShadowList = Gl.glGenLists(1)
            Gl.glNewList(ShadowList, Gl.GL_COMPILE)
            Gl.glNormalPointer(Gl.GL_FLOAT, 0, nrm)
            Gl.glDrawElements(Gl.GL_TRIANGLES, m.Indices.Length, Gl.GL_UNSIGNED_INT, idx)
            Gl.glNormalPointer(Gl.GL_FLOAT, 0, nrm_down)
            Gl.glDrawElements(Gl.GL_TRIANGLES, rev.Length, Gl.GL_UNSIGNED_INT, idx_down)
            Gl.glEndList()
            Gl.glPopClientAttrib()
        Finally
            For Each h In pins
                h.Free()
            Next
        End Try
        Gl.glColor4f(1.0!, 1.0!, 1.0!, 1.0!)
    End Sub

    ' Hands the shadow list to the caller (Tank Exporter keeps it as terrain_modelId) so that
    ' DeleteLists won't delete it.
    Public Function TakeShadowList() As Integer
        Dim id = ShadowList
        ShadowList = 0
        Return id
    End Function

    Public Sub DeleteLists()
        If DrawList > 0 Then Gl.glDeleteLists(DrawList, 1)
        If ShadowList > 0 Then Gl.glDeleteLists(ShadowList, 1)
        DrawList = 0 : ShadowList = 0
    End Sub

    '==============================================================================================
    ' Texture loading
    '==============================================================================================
    ' DXT1/3/5 .dds with its mip chain. Returns 0 if the format isn't one of those.
    Public Shared Function LoadDds(data As Byte()) As Integer
        If data Is Nothing OrElse data.Length < 128 OrElse BitConverter.ToUInt32(data, 0) <> &H20534444UI Then Return 0
        Dim height = BitConverter.ToInt32(data, 12)
        Dim width = BitConverter.ToInt32(data, 16)
        Dim mips = Math.Max(1, BitConverter.ToInt32(data, 28))
        Dim four = System.Text.Encoding.ASCII.GetString(data, 84, 4)
        Dim fmt, block As Integer
        Select Case four
            Case "DXT1" : fmt = &H83F1 : block = 8
            Case "DXT3" : fmt = &H83F2 : block = 16
            Case "DXT5" : fmt = &H83F3 : block = 16
            Case Else : Return 0
        End Select
        Dim id As Integer
        Gl.glGenTextures(1, id)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, id)
        Dim h = GCHandle.Alloc(data, GCHandleType.Pinned)
        Dim loaded = 0
        Try
            Dim offset = 128
            Dim w = width, ht = height
            For level = 0 To mips - 1
                Dim size = Math.Max(1, (w + 3) \ 4) * Math.Max(1, (ht + 3) \ 4) * block
                If offset + size > data.Length Then Exit For
                Gl.glCompressedTexImage2D(Gl.GL_TEXTURE_2D, level, fmt, w, ht, 0, size, h.AddrOfPinnedObject() + offset)
                offset += size
                loaded += 1
                w = Math.Max(1, w \ 2) : ht = Math.Max(1, ht \ 2)
            Next
            Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAX_LEVEL, Math.Max(0, loaded - 1))
        Finally
            h.Free()
        End Try
        set_tiling_params(loaded > 1)
        Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        Return id
    End Function

    ' A .png (or any GDI+ image) as RGBA with mipmaps.
    Public Shared Function LoadImage(file As String) As Integer
        If Not IO.File.Exists(file) Then Return 0
        Using bmp As New Bitmap(file)
            Dim r As New Rectangle(0, 0, bmp.Width, bmp.Height)
            Dim bd = bmp.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb)
            Dim id As Integer
            Gl.glGenTextures(1, id)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, id)
            Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_GENERATE_MIPMAP, Gl.GL_TRUE)
            Gl.glTexImage2D(Gl.GL_TEXTURE_2D, 0, Gl.GL_RGBA8, bmp.Width, bmp.Height, 0, Gl.GL_BGRA, Gl.GL_UNSIGNED_BYTE, bd.Scan0)
            bmp.UnlockBits(bd)
            set_tiling_params(True)
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
            Return id
        End Using
    End Function

    Private Shared Sub set_tiling_params(mipmapped As Boolean)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MIN_FILTER, If(mipmapped, Gl.GL_LINEAR_MIPMAP_LINEAR, Gl.GL_LINEAR))
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAG_FILTER, Gl.GL_LINEAR)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_S, Gl.GL_REPEAT)
        Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_WRAP_T, Gl.GL_REPEAT)
        Dim max_aniso As Single
        Gl.glGetFloatv(Gl.GL_MAX_TEXTURE_MAX_ANISOTROPY_EXT, max_aniso)
        If max_aniso > 1.0! Then Gl.glTexParameterf(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAX_ANISOTROPY_EXT, max_aniso)
    End Sub
End Class
