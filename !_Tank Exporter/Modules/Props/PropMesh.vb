Imports System.IO
Imports System.Text
Imports System.Xml
Imports System.Collections.Generic

' Reads a WoT static map model (.model -> .visual_processed -> .primitives_processed) into plain
' arrays. Nothing here touches OpenGL or the tank globals, so it can be tested on its own;
' modPropModels uploads the result.
'
' Checked against the game's pillboxes (2026-12-03):
'   BPVT normals: x = byte 0, y = byte 1, z = byte 2, each (b / 127.5) - 1.
'   Triangles in file order are counter-clockwise when seen from the front (raw model space).

Public Class PropMeshGroup
    Public Positions() As Single          ' x,y,z per vertex, metres, model space as stored
    Public Normals() As Single
    Public Tangents() As Single           ' Nothing when the vertex format has none
    Public Binormals() As Single
    Public UVs() As Single                ' u,v per vertex, as stored (same as the tank loader uses)
    Public UV2s() As Single               ' second uv set, Nothing when the model has none
    Public Indices() As Integer           ' 3 per triangle, file order
    Public DiffusePath As String = ""
    Public NormalPath As String = ""
    Public GmmPath As String = ""
    Public AlphaTest As Boolean
    Public DoubleSided As Boolean
    ' PBS_tiled (most pillbox concrete): up to 4 repeating albedo+height tiles on uv, mixed by
    ' blendMask on uv2, with a dirt map on uv2 tinted by DirtColor (rgb, a = amount).
    Public Tiled As Boolean
    Public BlendPath As String = ""
    Public TilePaths() As String = {"", "", "", ""}
    Public DirtPath As String = ""
    Public DirtColor() As Single = {0, 0, 0, 0}
End Class

Public Class PropMesh
    Public Groups As New List(Of PropMeshGroup)
    Public BoundsMin() As Single = {0, 0, 0}
    Public BoundsMax() As Single = {0, 0, 0}
    Public VisualPath As String = ""
End Class

' Which game package holds each file. One model's files are spread over several
' shared_content packages (the .model in one, the textures in two others).
Public Class PropPackageIndex
    Implements IDisposable

    Private ReadOnly where As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
    Private ReadOnly open_zips As New Dictionary(Of String, Ionic.Zip.ZipFile)(StringComparer.OrdinalIgnoreCase)

    ' Packages listed first win when two hold the same path.
    Public Sub New(package_files As IEnumerable(Of String))
        For Each pk In package_files
            If Not File.Exists(pk) Then Continue For
            Using z = Ionic.Zip.ZipFile.Read(pk)
                For Each e In z.Entries
                    If e.IsDirectory Then Continue For
                    Dim key = e.FileName.Replace("\", "/")
                    If Not where.ContainsKey(key) Then where(key) = pk
                Next
            End Using
        Next
    End Sub

    ' shared_content*.pkg in the game's res\packages folder, normal packages before _hd ones.
    Public Shared Function default_packages(packages_dir As String) As List(Of String)
        Dim all = Directory.GetFiles(packages_dir, "shared_content*.pkg")
        Array.Sort(all, StringComparer.OrdinalIgnoreCase)
        Dim normal = all.Where(Function(f) Not Path.GetFileName(f).ToLowerInvariant.Contains("_hd")).ToList()
        normal.AddRange(all.Where(Function(f) Path.GetFileName(f).ToLowerInvariant.Contains("_hd")))
        Return normal
    End Function

    Public Function Contains(file_path As String) As Boolean
        Return where.ContainsKey(file_path.Replace("\", "/"))
    End Function

    Public Function Entries() As IEnumerable(Of String)
        Return where.Keys
    End Function

    Public Function ReadBytes(file_path As String) As Byte()
        Dim key = file_path.Replace("\", "/")
        Dim pk As String = Nothing
        If Not where.TryGetValue(key, pk) Then Return Nothing
        Dim z As Ionic.Zip.ZipFile = Nothing
        If Not open_zips.TryGetValue(pk, z) Then
            z = Ionic.Zip.ZipFile.Read(pk)
            open_zips(pk) = z
        End If
        Dim e = z(key)
        If e Is Nothing Then Return Nothing
        Using ms As New MemoryStream
            e.Extract(ms)
            Return ms.ToArray()
        End Using
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        For Each z In open_zips.Values
            z.Dispose()
        Next
        open_zips.Clear()
    End Sub
End Class

Public Class PropMeshReader

    ' model_path: a .model, .visual_processed or .visual path inside the packages.
    Public Shared Function Read(index As PropPackageIndex, model_path As String) As PropMesh
        Dim visual_path = resolve_visual(index, model_path.Replace("\", "/"))
        If visual_path Is Nothing Then Throw New FileNotFoundException("No visual found for " & model_path)

        Dim visual = read_xml(index.ReadBytes(visual_path))
        Dim prim_path = Path.ChangeExtension(visual_path, ".primitives_processed").Replace("\", "/")
        Dim prim = index.ReadBytes(prim_path)
        If prim Is Nothing Then
            prim_path = Path.ChangeExtension(visual_path, ".primitives").Replace("\", "/")
            prim = index.ReadBytes(prim_path)
        End If
        If prim Is Nothing Then Throw New FileNotFoundException("No primitives for " & visual_path)

        Dim sections = read_sections(prim)
        Dim mesh As New PropMesh With {.VisualPath = visual_path}
        Dim lo() As Single = {Single.MaxValue, Single.MaxValue, Single.MaxValue}
        Dim hi() As Single = {Single.MinValue, Single.MinValue, Single.MinValue}

        For Each render_set As XmlNode In visual.SelectNodes("renderSet")
            For Each geometry As XmlNode In render_set.SelectNodes("geometry")
                Dim v_name = own_text(geometry.SelectSingleNode("vertices"))
                Dim i_name = own_text(geometry.SelectSingleNode("primitive"))
                Dim vb = find_section(prim, sections, v_name)
                Dim ib = find_section(prim, sections, i_name)
                If vb Is Nothing OrElse ib Is Nothing Then
                    Throw New InvalidDataException("Sections '" & v_name & "' / '" & i_name & "' missing in " & prim_path)
                End If
                Dim verts = read_vertices(vb)
                For Each st As XmlNode In geometry.SelectNodes("stream")
                    Dim s_name = own_text(st)
                    If s_name.ToLowerInvariant().Contains("uv2") Then
                        verts.UV2 = read_uv2(find_section(prim, sections, s_name), verts.Count)
                    End If
                Next
                Dim inds = read_indices(ib)

                For Each pg As XmlNode In geometry.SelectNodes("primitiveGroup")
                    Dim g_id As Integer
                    If Not Integer.TryParse(own_text(pg), g_id) Then g_id = 0
                    If g_id < 0 OrElse g_id >= inds.Groups.Count Then Continue For
                    Dim grp = build_group(verts, inds, inds.Groups(g_id))
                    If grp Is Nothing Then Continue For
                    If Not read_material(index, pg.SelectSingleNode("material"), grp) Then Continue For   ' collision / untextured: not loaded
                    For i = 0 To grp.Positions.Length - 1 Step 3
                        For k = 0 To 2
                            lo(k) = Math.Min(lo(k), grp.Positions(i + k))
                            hi(k) = Math.Max(hi(k), grp.Positions(i + k))
                        Next
                    Next
                    mesh.Groups.Add(grp)
                Next
            Next
        Next
        If mesh.Groups.Count = 0 Then Throw New InvalidDataException("No triangles in " & visual_path)
        mesh.BoundsMin = lo
        mesh.BoundsMax = hi
        Return mesh
    End Function

    ' --------------------------------------------------------------- files

    Private Shared Function resolve_visual(index As PropPackageIndex, p As String) As String
        Dim candidates As New List(Of String)
        Dim ext = Path.GetExtension(p).ToLowerInvariant()
        Dim base = p.Substring(0, p.Length - ext.Length)
        If ext = ".model" AndAlso index.Contains(p) Then
            Dim model = read_xml(index.ReadBytes(p))
            For Each tag In {"nodelessVisual", "nodefullVisual"}
                Dim n = model.SelectSingleNode(tag)
                If n IsNot Nothing AndAlso own_text(n) <> "" Then candidates.Add(own_text(n).Replace("\", "/"))
            Next
        End If
        candidates.Add(base)
        ' A model whose lod0 visual is missing falls back to the next lod.
        If base.Contains("/lod0/") Then
            For l = 1 To 3
                candidates.Add(base.Replace("/lod0/", "/lod" & l & "/"))
            Next
        End If
        For Each c In candidates
            For Each e In {".visual_processed", ".visual"}
                If index.Contains(c & e) Then Return c & e
            Next
        Next
        Return Nothing
    End Function

    ' Packed BigWorld section or plain text XML -> the root element holding the file.
    Public Shared Function read_xml(bytes() As Byte) As XmlElement
        If bytes Is Nothing Then Throw New FileNotFoundException("missing xml")
        Dim doc As New XmlDocument
        If bytes.Length >= 4 AndAlso BitConverter.ToInt32(bytes, 0) = Packed_Section.Packed_Header Then
            Dim ps As New Packed_Section()
            Using br As New BinaryReader(New MemoryStream(bytes), Encoding.ASCII)
                br.ReadInt32()
                br.ReadSByte()
                Dim dict = ps.readDictionary(br)
                Dim root = doc.CreateElement("root")
                doc.AppendChild(root)
                ps.readElement(br, root, doc, dict)
                Return root
            End Using
        End If
        doc.LoadXml(Encoding.UTF8.GetString(bytes))
        Return doc.DocumentElement
    End Function

    ' The element's own text, not its children's.
    Private Shared Function own_text(n As XmlNode) As String
        If n Is Nothing Then Return ""
        Dim sb As New StringBuilder
        For Each c As XmlNode In n.ChildNodes
            If c.NodeType = XmlNodeType.Text Then sb.Append(c.Value)
        Next
        Return sb.ToString().Trim()
    End Function

    ' Fills grp from the material. Returns False for a part the game never draws: collision
    ' geometry (e.g. "s_wall_0" on the guns) has no shader (<fx>) and no texture.
    Private Shared Function read_material(index As PropPackageIndex, mat As XmlNode, grp As PropMeshGroup) As Boolean
        If mat Is Nothing Then Return False
        Dim props As New List(Of XmlNode)
        For Each p As XmlNode In mat.SelectNodes("property")
            props.Add(p)
        Next
        Dim fx = own_text(mat.SelectSingleNode("fx"))
        ' A material can point at an .mfm file instead of carrying its properties.
        Dim mfm = own_text(mat.SelectSingleNode("mfm"))
        If mfm <> "" AndAlso index.Contains(mfm) Then
            Dim m = read_xml(index.ReadBytes(mfm))
            For Each p As XmlNode In m.SelectNodes("property")
                props.Add(p)
            Next
            If fx = "" Then fx = own_text(m.SelectSingleNode("fx"))
        End If
        For Each p In props
            Dim name = own_text(p)
            Select Case name
                Case "diffuseMap"
                    grp.DiffusePath = tex(index, own_text(p.SelectSingleNode("Texture")))
                Case "normalMap"
                    grp.NormalPath = tex(index, own_text(p.SelectSingleNode("Texture")))
                Case "metallicGlossMap"
                    grp.GmmPath = tex(index, own_text(p.SelectSingleNode("Texture")))
                Case "alphaTestEnable"
                    grp.AlphaTest = own_text(p.SelectSingleNode("Bool")).ToLowerInvariant() = "true"
                Case "doubleSided"
                    grp.DoubleSided = own_text(p.SelectSingleNode("Bool")).ToLowerInvariant() = "true"
                Case "blendMask"
                    grp.BlendPath = tex(index, own_text(p.SelectSingleNode("Texture")))
                Case "dirtMap"
                    grp.DirtPath = tex(index, own_text(p.SelectSingleNode("Texture")))
                Case "g_dirtColor"
                    Dim f = floats(own_text(p.SelectSingleNode("Vector4")))
                    If f.Length = 4 Then grp.DirtColor = f
                Case "albedoHeightTile0", "albedoHeightTile1", "albedoHeightTile2", "albedoHeightTile3"
                    grp.TilePaths(CInt(name.Substring(name.Length - 1))) = tex(index, own_text(p.SelectSingleNode("Texture")))
            End Select
        Next
        grp.Tiled = grp.TilePaths(0) <> ""
        Return fx <> "" AndAlso (grp.DiffusePath <> "" OrElse grp.Tiled)
    End Function

    ' The visual names a texture as authored; the packages often hold only the converted .dds.
    Private Shared Function tex(index As PropPackageIndex, p As String) As String
        If p = "" OrElse index.Contains(p) Then Return p
        Dim dds = Path.ChangeExtension(p, ".dds").Replace("\", "/")
        If index.Contains(dds) Then Return dds
        Return p
    End Function

    ' --------------------------------------------------------------- primitives

    Private Structure Section
        Public Name As String
        Public Offset As Integer
        Public Size As Integer
    End Structure

    ' The section table sits at the end of the file; data starts at byte 4, each block 4-aligned.
    Private Shared Function read_sections(data() As Byte) As List(Of Section)
        Dim out As New List(Of Section)
        Dim table_len = BitConverter.ToInt32(data, data.Length - 4)
        Dim pos = data.Length - 4 - table_len
        Dim offset = 4
        While pos < data.Length - 4
            Dim size = BitConverter.ToInt32(data, pos)
            Dim name_len = BitConverter.ToInt32(data, pos + 20)
            Dim name = Encoding.ASCII.GetString(data, pos + 24, name_len)
            pos += 24 + name_len
            pos += (4 - pos Mod 4) Mod 4
            out.Add(New Section With {.Name = name, .Offset = offset, .Size = size})
            offset += size
            offset += (4 - offset Mod 4) Mod 4
        End While
        Return out
    End Function

    Private Shared Function find_section(data() As Byte, sections As List(Of Section), name As String) As Byte()
        If name = "" Then Return Nothing
        For Each s In sections
            If s.Name = name OrElse s.Name.EndsWith("." & name) OrElse name.EndsWith("." & s.Name) Then
                Dim b(s.Size - 1) As Byte
                Buffer.BlockCopy(data, s.Offset, b, 0, s.Size)
                Return b
            End If
        Next
        Return Nothing
    End Function

    Private Shared Function c_string(b() As Byte, start As Integer, len As Integer) As String
        Dim e = start
        While e < start + len AndAlso e < b.Length AndAlso b(e) <> 0
            e += 1
        End While
        Return Encoding.ASCII.GetString(b, start, e - start)
    End Function

    Private Class Verts
        Public Count As Integer
        Public Pos() As Single
        Public Nrm() As Single
        Public Tan() As Single
        Public Bin() As Single
        Public UV() As Single
        Public UV2() As Single
    End Class

    ' BPVS stream: 64-byte name, second name at 68, count at 132, then u,v floats.
    Private Shared Function read_uv2(sb() As Byte, count As Integer) As Single()
        If sb Is Nothing OrElse sb.Length < 136 Then Return Nothing
        Dim start = If(c_string(sb, 0, 4) = "BPVS", 136, 68)
        Dim n = BitConverter.ToInt32(sb, start - 4)
        If n <> count OrElse start + CLng(n) * 8 > sb.Length Then Return Nothing
        Dim uv(n * 2 - 1) As Single
        For i = 0 To n * 2 - 1
            uv(i) = BitConverter.ToSingle(sb, start + i * 4)
        Next
        Return uv
    End Function

    ' The packed-section reader writes floats with the current culture, separated by spaces.
    Private Shared Function floats(s As String) As Single()
        Dim parts = s.Split(New Char() {" "c}, StringSplitOptions.RemoveEmptyEntries)
        Dim out(parts.Length - 1) As Single
        For i = 0 To parts.Length - 1
            If Not Single.TryParse(parts(i), Globalization.NumberStyles.Float, Globalization.CultureInfo.CurrentCulture, out(i)) Then
                Single.TryParse(parts(i), Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, out(i))
            End If
        Next
        Return out
    End Function

    Private Shared Function read_vertices(vb() As Byte) As Verts
        Dim fmt = c_string(vb, 0, 64)
        Dim bpvt = fmt.StartsWith("BPVT")
        Dim count As Integer, start As Integer
        If bpvt Then
            fmt = c_string(vb, 68, 64).Replace("set3/", "")
            If fmt.EndsWith("pc") Then fmt = fmt.Substring(0, fmt.Length - 2)
            count = BitConverter.ToInt32(vb, 132)
            start = 136
        Else
            count = BitConverter.ToInt32(vb, 64)
            start = 68
        End If
        Dim real_normals = (Not bpvt) AndAlso fmt = "xyznuv"
        Dim bone_bytes = If(fmt.Contains("iiiww"), If(bpvt, 8, 5), 0)
        Dim has_tb = fmt.EndsWith("tb")
        Dim stride = 12 + If(real_normals, 12, 4) + 8 + bone_bytes + If(has_tb, 8, 0)
        If count <= 0 Then Throw New InvalidDataException("vertex count 0 (" & fmt & ")")
        If start + CLng(count) * stride > vb.Length Then
            Throw New InvalidDataException("vertex data shorter than " & count & " x " & stride & " (" & fmt & ")")
        End If

        Dim v As New Verts With {.Count = count}
        ReDim v.Pos(count * 3 - 1)
        ReDim v.Nrm(count * 3 - 1)
        ReDim v.UV(count * 2 - 1)
        If has_tb Then
            ReDim v.Tan(count * 3 - 1)
            ReDim v.Bin(count * 3 - 1)
        End If
        For i = 0 To count - 1
            Dim o = start + i * stride
            v.Pos(i * 3) = BitConverter.ToSingle(vb, o)
            v.Pos(i * 3 + 1) = BitConverter.ToSingle(vb, o + 4)
            v.Pos(i * 3 + 2) = BitConverter.ToSingle(vb, o + 8)
            o += 12
            If real_normals Then
                v.Nrm(i * 3) = BitConverter.ToSingle(vb, o)
                v.Nrm(i * 3 + 1) = BitConverter.ToSingle(vb, o + 4)
                v.Nrm(i * 3 + 2) = BitConverter.ToSingle(vb, o + 8)
                o += 12
            Else
                unpack(BitConverter.ToUInt32(vb, o), bpvt, v.Nrm, i * 3)
                o += 4
            End If
            v.UV(i * 2) = BitConverter.ToSingle(vb, o)
            v.UV(i * 2 + 1) = BitConverter.ToSingle(vb, o + 4)
            o += 8 + bone_bytes
            If has_tb Then
                unpack(BitConverter.ToUInt32(vb, o), bpvt, v.Tan, i * 3)
                unpack(BitConverter.ToUInt32(vb, o + 4), bpvt, v.Bin, i * 3)
            End If
        Next
        Return v
    End Function

    ' BPVT: 8-8-8 unsigned, x in byte 0. Older files: 11-11-10 signed, x in the low bits.
    Private Shared Sub unpack(p As UInteger, bpvt As Boolean, dst() As Single, at As Integer)
        If bpvt Then
            dst(at) = CSng((p And &HFFUI) / 127.5 - 1.0)
            dst(at + 1) = CSng(((p >> 8) And &HFFUI) / 127.5 - 1.0)
            dst(at + 2) = CSng(((p >> 16) And &HFFUI) / 127.5 - 1.0)
        Else
            dst(at) = signed_bits(p, 11) / 1023.0F
            dst(at + 1) = signed_bits(p >> 11, 11) / 1023.0F
            dst(at + 2) = signed_bits(p >> 22, 10) / 511.0F
        End If
    End Sub

    Private Shared Function signed_bits(v As UInteger, bits As Integer) As Single
        Dim mask = (1UI << bits) - 1UI
        Dim x = CLng(v And mask)
        If (x And (1L << (bits - 1))) <> 0 Then x -= (1L << bits)
        Return CSng(x)
    End Function

    Private Class Inds
        Public Values() As Integer
        Public Groups As New List(Of Integer())   ' startIndex, nPrimitives, startVertex, nVertices
    End Class

    Private Shared Function read_indices(ib() As Byte) As Inds
        Dim fmt = c_string(ib, 0, 64)
        Dim n = BitConverter.ToInt32(ib, 64)
        Dim ng = BitConverter.ToInt32(ib, 68)
        Dim wide = fmt.Contains("list32")
        Dim sz = If(wide, 4, 2)
        Dim r As New Inds
        ReDim r.Values(n - 1)
        For i = 0 To n - 1
            r.Values(i) = If(wide, BitConverter.ToInt32(ib, 72 + i * 4), CInt(BitConverter.ToUInt16(ib, 72 + i * 2)))
        Next
        Dim g0 = 72 + n * sz
        For g = 0 To ng - 1
            Dim o = g0 + g * 16
            r.Groups.Add({BitConverter.ToInt32(ib, o), BitConverter.ToInt32(ib, o + 4),
                          BitConverter.ToInt32(ib, o + 8), BitConverter.ToInt32(ib, o + 12)})
        Next
        Return r
    End Function

    ' One primitive group -> its own compact vertex arrays (indices in the file are absolute).
    Private Shared Function build_group(v As Verts, ind As Inds, g() As Integer) As PropMeshGroup
        Dim first = g(0), tris = g(1)
        If tris <= 0 OrElse first < 0 OrElse first + tris * 3 > ind.Values.Length Then Return Nothing
        Dim remap As New Dictionary(Of Integer, Integer)
        Dim order As New List(Of Integer)
        Dim idx As New List(Of Integer)(tris * 3)
        For t = 0 To tris - 1
            Dim a = ind.Values(first + t * 3), b = ind.Values(first + t * 3 + 1), c = ind.Values(first + t * 3 + 2)
            If a >= v.Count OrElse b >= v.Count OrElse c >= v.Count Then Continue For
            For Each src In {a, b, c}
                Dim dst As Integer
                If Not remap.TryGetValue(src, dst) Then
                    dst = order.Count
                    remap(src) = dst
                    order.Add(src)
                End If
                idx.Add(dst)
            Next
        Next
        If idx.Count = 0 Then Return Nothing
        Dim n = order.Count
        Dim grp As New PropMeshGroup With {.Indices = idx.ToArray()}
        ReDim grp.Positions(n * 3 - 1)
        ReDim grp.Normals(n * 3 - 1)
        ReDim grp.UVs(n * 2 - 1)
        If v.Tan IsNot Nothing Then
            ReDim grp.Tangents(n * 3 - 1)
            ReDim grp.Binormals(n * 3 - 1)
        End If
        If v.UV2 IsNot Nothing Then ReDim grp.UV2s(n * 2 - 1)
        For i = 0 To n - 1
            Dim s = order(i)
            If v.UV2 IsNot Nothing Then
                grp.UV2s(i * 2) = v.UV2(s * 2)
                grp.UV2s(i * 2 + 1) = v.UV2(s * 2 + 1)
            End If
            For k = 0 To 2
                grp.Positions(i * 3 + k) = v.Pos(s * 3 + k)
                grp.Normals(i * 3 + k) = v.Nrm(s * 3 + k)
                If v.Tan IsNot Nothing Then
                    grp.Tangents(i * 3 + k) = v.Tan(s * 3 + k)
                    grp.Binormals(i * 3 + k) = v.Bin(s * 3 + k)
                End If
            Next
            grp.UVs(i * 2) = v.UV(s * 2)
            grp.UVs(i * 2 + 1) = v.UV(s * 2 + 1)
        Next
        Return grp
    End Function
End Class
