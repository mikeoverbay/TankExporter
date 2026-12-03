Imports System.IO
Imports System.Collections.Generic
Imports Tao.OpenGl

' Military scenery props (pillboxes, guns) loaded straight from the game's shared packages.
' Tank Exporter work owns this file; the tree session places, draws, picks and saves the props.
' Nothing here touches the tank globals (_group, _object, xmldataset ...).
'
' Model space is the game's, as stored: metres, Y up, the same space trees and tanks are drawn in.
' Front faces are counter-clockwise in that space. Display list attributes follow the tank lists:
'   glNormal, TEXTURE0 = uv, TEXTURE1 = tangent, TEXTURE2 = bitangent.

Public Class PropPart
    Public DisplayList As Integer
    Public ColorTex As Integer       ' 0 = none
    Public NormalTex As Integer
    Public GmmTex As Integer
    Public AlphaTest As Boolean
    Public DoubleSided As Boolean
    ' Optional, for a shader that wants the game's tiled concrete. Tiled parts already carry
    ' TileTex(0) as ColorTex and NormalTex = 0, so the plain path shows concrete without this.
    Public Tiled As Boolean
    Public TileTex(3) As Integer      ' albedo (rgb) + height (a), on uv (TEXTURE0), repeating
    Public BlendTex As Integer        ' tile weights, on uv2 (TEXTURE4)
    Public DirtTex As Integer         ' on uv2
    Public DirtColor(3) As Single     ' rgb tint, a = amount
End Class

Public Class PropModel
    Public Parts As New List(Of PropPart)
    Public BoundsMin(2) As Single
    Public BoundsMax(2) As Single
    Public Ok As Boolean
    Public Message As String = ""
End Class

Module modPropModels

    Private Const MLE As String = "content/MilitaryEnvironment/"

    ' Small ones only: cupolas and pillboxes that sit into a hillside, plus the field guns.
    ' The game has no towed howitzer as scenery; BigGun is only a collision mesh.
    ' No crushed / destroyed variants (EightyEight_05 is the wrecked 88; 45mm_02/_04 are debris).
    Private ReadOnly prop_names() As String = {
        "hd_mle_UNI_001_Pillbox_ArmoredTurret",      ' steel cupola, 3.4 m
        "hd_mle_UNI_001_Pillbox_TobrukPillbox",      ' Tobruk pit, 3.4 x 4.9 m
        "hd_mle_UNI_001_Pillbox_GerPillbox",         ' 7.8 m
        "hd_mle_UNI_001_Pillbox",                    ' 7.8 x 9.5 m
        "hd_mle_UNI_001_Pillbox_02",                 ' 10.6 m
        "hd_mle_SU_001_45mm/hd_mle_SU_001_45mm",
        "hd_mle_UNI_812_PAK1940/hd_mle_UNI_812_PAK1940_01",
        "hd_mle_UNI_820_EightyEight/hd_mle_UNI_820_EightyEight_01"}

    Private ReadOnly prop_cache As New Dictionary(Of String, PropModel)(StringComparer.OrdinalIgnoreCase)
    Private ReadOnly prop_textures As New Dictionary(Of String, Integer)(StringComparer.OrdinalIgnoreCase)
    Private prop_index As PropPackageIndex

    ' Package paths of the props, for the browser.
    Public Function prop_paths() As List(Of String)
        Dim out As New List(Of String)
        For Each n In prop_names
            Dim folder = n, file = n
            If n.Contains("/") Then
                folder = n.Split("/"c)(0)
                file = n.Split("/"c)(1)
            End If
            out.Add(MLE & folder & "/normal/lod0/" & file & ".model")
        Next
        Return out
    End Function

    ' Cached. Call on the UI thread with pb1's GL context current.
    Public Function get_prop_model(pkgPath As String) As PropModel
        Dim key = pkgPath.Replace("\", "/")
        Dim m As PropModel = Nothing
        If prop_cache.TryGetValue(key, m) Then Return m
        m = New PropModel
        Try
            If prop_index Is Nothing Then
                Dim dir = Path.Combine(My.Settings.game_path, "res", "packages")
                prop_index = New PropPackageIndex(PropPackageIndex.default_packages(dir))
            End If
            Dim mesh = PropMeshReader.Read(prop_index, key)
            For Each g In mesh.Groups
                Dim part As New PropPart With {
                    .DisplayList = make_list(g),
                    .ColorTex = prop_texture(g.DiffusePath),
                    .NormalTex = prop_texture(g.NormalPath),
                    .GmmTex = prop_texture(g.GmmPath),
                    .AlphaTest = g.AlphaTest,
                    .DoubleSided = g.DoubleSided,
                    .Tiled = g.Tiled}
                If g.Tiled Then
                    For t = 0 To 3
                        part.TileTex(t) = prop_texture(g.TilePaths(t))
                    Next
                    part.BlendTex = prop_texture(g.BlendPath)
                    part.DirtTex = prop_texture(g.DirtPath)
                    part.DirtColor = g.DirtColor
                    If part.ColorTex = 0 Then part.ColorTex = part.TileTex(0)
                End If
                m.Parts.Add(part)
            Next
            m.BoundsMin = mesh.BoundsMin
            m.BoundsMax = mesh.BoundsMax
            m.Ok = True
        Catch ex As Exception
            m.Ok = False
            m.Message = key & ": " & ex.Message
        End Try
        prop_cache(key) = m
        Return m
    End Function

    ' Frees every list and texture (GL context current). The next get_prop_model reloads.
    Public Sub clear_prop_models()
        For Each m In prop_cache.Values
            For Each p In m.Parts
                If p.DisplayList > 0 Then Gl.glDeleteLists(p.DisplayList, 1)
            Next
        Next
        For Each t In prop_textures.Values
            If t > 0 Then
                Dim id = t
                Gl.glDeleteTextures(1, id)
            End If
        Next
        prop_cache.Clear()
        prop_textures.Clear()
        If prop_index IsNot Nothing Then prop_index.Dispose()
        prop_index = Nothing
    End Sub

    Private Function make_list(g As PropMeshGroup) As Integer
        Dim id = Gl.glGenLists(1)
        Gl.glNewList(id, Gl.GL_COMPILE)
        Gl.glBegin(Gl.GL_TRIANGLES)
        Dim has_tb = g.Tangents IsNot Nothing
        Dim uv2 = If(g.UV2s, g.UVs)
        For Each v In g.Indices
            Dim a = v * 3
            Gl.glNormal3f(g.Normals(a), g.Normals(a + 1), g.Normals(a + 2))
            Gl.glMultiTexCoord2f(Gl.GL_TEXTURE0, g.UVs(v * 2), g.UVs(v * 2 + 1))
            Gl.glMultiTexCoord2f(Gl.GL_TEXTURE4, uv2(v * 2), uv2(v * 2 + 1))
            If has_tb Then
                Gl.glMultiTexCoord3f(Gl.GL_TEXTURE1, g.Tangents(a), g.Tangents(a + 1), g.Tangents(a + 2))
                Gl.glMultiTexCoord3f(Gl.GL_TEXTURE2, g.Binormals(a), g.Binormals(a + 1), g.Binormals(a + 2))
            End If
            Gl.glVertex3f(g.Positions(a), g.Positions(a + 1), g.Positions(a + 2))
        Next
        Gl.glEnd()
        Gl.glEndList()
        Return id
    End Function

    Private Function prop_texture(tex_path As String) As Integer
        If String.IsNullOrEmpty(tex_path) Then Return 0
        Dim key = tex_path.Replace("\", "/")
        Dim id As Integer
        If prop_textures.TryGetValue(key, id) Then Return id
        id = 0
        Dim bytes = prop_index.ReadBytes(key)
        If bytes IsNot Nothing Then
            If key.ToLowerInvariant().EndsWith(".dds") Then
                Using ms As New MemoryStream(bytes)
                    id = get_texture_from_stream(ms)
                End Using
            End If
            If id = 0 Then id = upload_bitmap(bytes)   ' blend masks are .png
            Gl.glBindTexture(Gl.GL_TEXTURE_2D, 0)
        End If
        prop_textures(key) = id
        Return id
    End Function

    Private Function upload_bitmap(bytes() As Byte) As Integer
        Try
            Using ms As New MemoryStream(bytes), src As New Drawing.Bitmap(ms),
                  bmp As New Drawing.Bitmap(src.Width, src.Height, Drawing.Imaging.PixelFormat.Format32bppArgb)
                Using g = Drawing.Graphics.FromImage(bmp)
                    g.DrawImage(src, 0, 0, src.Width, src.Height)
                End Using
                Dim data = bmp.LockBits(New Drawing.Rectangle(0, 0, bmp.Width, bmp.Height),
                                        Drawing.Imaging.ImageLockMode.ReadOnly, Drawing.Imaging.PixelFormat.Format32bppArgb)
                Dim id As Integer
                Gl.glGenTextures(1, id)
                Gl.glBindTexture(Gl.GL_TEXTURE_2D, id)
                Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MIN_FILTER, Gl.GL_LINEAR_MIPMAP_LINEAR)
                Gl.glTexParameteri(Gl.GL_TEXTURE_2D, Gl.GL_TEXTURE_MAG_FILTER, Gl.GL_LINEAR)
                Glu.gluBuild2DMipmaps(Gl.GL_TEXTURE_2D, Gl.GL_RGBA8, bmp.Width, bmp.Height, Gl.GL_BGRA, Gl.GL_UNSIGNED_BYTE, data.Scan0)
                bmp.UnlockBits(data)
                Return id
            End Using
        Catch
            Return 0
        End Try
    End Function

End Module
