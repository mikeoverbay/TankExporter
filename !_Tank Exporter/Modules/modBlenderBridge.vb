Imports System.IO
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Linq

' Export and import FBX through Blender 4.2, using the headless scripts in resources\blender.
' Blender's own FBX exporter writes the texture links, so the textures survive the trip.
Module modBlenderBridge

    Private Function blender_script(name As String) As String
        Return Path.Combine(Application.StartupPath, "resources", "blender", name)
    End Function

    ' Runs Blender headless with one of the scripts. Returns True when Blender exits with code 0.
    ' Keeps the window responsive while Blender works.
    Private Function run_blender(script As String, script_args As String, log_path As String) As Boolean
        Dim exe As String = FindBlender()
        If exe Is Nothing AndAlso MessageBox.Show(frmMain,
                "Blender was not found in Program Files\Blender Foundation." & vbCrLf & vbCrLf &
                "If Blender is installed somewhere else (Steam, a portable folder, another drive), click Yes and pick blender.exe.",
                "Blender not found", MessageBoxButtons.YesNo, MessageBoxIcon.Question) = DialogResult.Yes Then
            exe = BrowseForBlender(frmMain)
        End If
        If exe Is Nothing Then
            Throw New Exception("Blender was not found. Install Blender 4.2 LTS (blender-4.2.xx-windows-x64.msi from https://download.blender.org/release/Blender4.2/, not the Microsoft Store version), then try again.")
        End If
        Dim psi As New ProcessStartInfo(exe, "--background --factory-startup --python """ & script & """ -- " & script_args)
        psi.UseShellExecute = False
        psi.RedirectStandardOutput = True
        psi.RedirectStandardError = True
        psi.CreateNoWindow = True
        Using p As Process = Process.Start(psi)
            Dim out_task = p.StandardOutput.ReadToEndAsync()
            Dim err_task = p.StandardError.ReadToEndAsync()
            While Not p.WaitForExit(100)
                Application.DoEvents()
            End While
            p.WaitForExit()
            File.WriteAllText(log_path, out_task.Result & vbCrLf & err_task.Result)
            Return p.ExitCode = 0
        End Using
    End Function

    ' Print scale 1:N for STL / 3MF, remembered for the session.
    Private print_scale As Double = 35.0

    ' Menu "Export 2014 FBX": the same save dialog and texture export as before, then Blender writes the FBX.
    ' preset_path skips the dialog (test hook).
    Public Sub export_fbx_blender_gui(Optional preset_path As String = "")
        export_blender_gui("fbx", preset_path)
    End Sub

    ' Menus "Export FBX / OBJ / STL / 3MF". format: fbx, obj, stl or 3mf.
    ' FBX and OBJ get the textures (PNG, in "<file folder>\<tank name>"); STL and 3MF are for 3D printing
    ' and ask for the print scale instead.
    Public Sub export_blender_gui(format As String, Optional preset_path As String = "", Optional preset_scale As Double = 0)
        Dim ar() As String
        If PRIMITIVES_MODE Then
            ar = Path.GetFileNameWithoutExtension(frmMain.OpenFileDialog1.FileName).Split("~")
        Else
            ar = TANK_NAME.Split(":")
        End If
        file_name = current_tank_name
        Dim upper As String = format.ToUpperInvariant()
        Dim out_path As String = preset_path
        If out_path = "" Then
            With frmMain.SaveFileDialog1
                .InitialDirectory = If(String.IsNullOrEmpty(My.Settings.fbx_path), "", Path.GetDirectoryName(My.Settings.fbx_path))
                .Filter = upper & "|*." & format
                .Title = "Save " & upper & ".."
                .FileName = Path.GetFileName(ar(0)) & If(CRASH_MODE, "_CRASHED", "") & "." & format
                .AddExtension = True
                .RestoreDirectory = True
                If .ShowDialog <> DialogResult.OK Then Return
                out_path = .FileName
            End With
        End If

        Dim scale As Double = print_scale
        If format = "stl" OrElse format = "3mf" Then
            If preset_scale > 0 Then
                scale = preset_scale
            Else
                Dim answer As String = InputBox("Print scale 1 : N" & vbCrLf & vbCrLf &
                                                "For example 35 for 1:35, 72 for 1:72. The file is written in millimetres." &
                                                If(format = "3mf", vbCrLf & "The parts are laid out side by side on the print bed.", ""),
                                                "Export " & upper, print_scale.ToString(Globalization.CultureInfo.InvariantCulture))
                If answer.Trim() = "" Then Return
                If Not Double.TryParse(answer.Trim().Replace(",", "."), Globalization.NumberStyles.Float,
                                       Globalization.CultureInfo.InvariantCulture, scale) OrElse scale <= 0 Then
                    MsgBox("Please enter a number such as 35.", MsgBoxStyle.Exclamation, "Export " & upper)
                    Return
                End If
            End If
            print_scale = scale
        End If

        My.Settings.fbx_path = out_path
        If format = "fbx" OrElse format = "obj" Then
            ' Writes the PNGs to FBX_Texture_path = "<file folder>\<model name>".
            ' A loaded .primitives_processed (buildings etc.) has its own texture export: atlas
            ' materials are baked to Atlas_AM_map_<n> / Atlas_NM_map_<n>.
            If PRIMITIVES_MODE Then
                export_primitive_fbx_textures()
            Else
                export_fbx_textures(False, 0)
            End If
        End If
        Try
            frmMain.info_Label.Text = "Writing the " & upper & " with Blender..."
            frmMain.info_Label.Visible = True
            Application.DoEvents()
            export_fbx_with_blender(out_path, FBX_Texture_path, format, scale)
        Catch ex As Exception
            MsgBox(ex.Message, MsgBoxStyle.Exclamation, upper & " export")
        Finally
            frmMain.info_Label.Visible = False
        End Try
    End Sub

    ' Writes the loaded tank (_group / _object) through Blender as FBX (default), OBJ, STL or 3MF.
    ' The FBX holds the same data the Aspose export wrote (export_aspose_fbx), so the import code and
    ' older files work the same. Textures are expected in tex_dir (export_fbx_textures writes them there).
    Public Function export_fbx_with_blender(output_path As String, Optional tex_dir As String = Nothing,
                                            Optional format As String = "fbx", Optional scale As Double = 35.0) As Boolean
        If Not output_path.EndsWith("." & format, StringComparison.OrdinalIgnoreCase) Then output_path &= "." & format
        If String.IsNullOrEmpty(tex_dir) Then tex_dir = FBX_Texture_path
        If String.IsNullOrEmpty(tex_dir) OrElse Not Directory.Exists(tex_dir) Then tex_dir = Path.GetDirectoryName(output_path)

        Dim payload_path As String = Path.Combine(Path.GetTempPath(), "tank_blender_export.json")
        Dim count As Integer = write_export_payload(payload_path, Path.GetFileNameWithoutExtension(output_path), tex_dir)
        If count = 0 Then Throw New Exception("Nothing loaded to export.")

        ' Write next to the target first, so a failed export leaves an existing file untouched.
        ' OBJ is the exception: its .mtl is named after the OBJ, so it is written under its final name.
        Dim temp_out As String = If(format = "obj", output_path,
                                    Path.Combine(Path.GetDirectoryName(output_path),
                                                 Path.GetFileNameWithoutExtension(output_path) & ".blender_tmp." & format))
        If format <> "obj" AndAlso File.Exists(temp_out) Then File.Delete(temp_out)
        Dim log_path As String = Path.Combine(Path.GetTempPath(), "tank_blender_export.log")
        Dim inv = Globalization.CultureInfo.InvariantCulture
        Dim ok As Boolean = run_blender(blender_script("_blender_runner.py"),
                                        "--input """ & payload_path & """ --output """ & temp_out & """ --format " & format &
                                        " --scale " & scale.ToString("R", inv),
                                        log_path)
        If Not ok OrElse Not File.Exists(temp_out) Then
            Throw New Exception("Blender could not write the " & format.ToUpperInvariant() & ". Details are in " & log_path)
        End If
        If temp_out <> output_path Then
            File.Copy(temp_out, output_path, True)
            File.Delete(temp_out)
        End If
        Return True
    End Function

    ' Payload for _blender_runner.py: one entry per group, converted exactly as export_aspose_fbx does
    ' (names, normals, UVs, bone colours, node transform, primitive_table / primitive_index).
    Private Function write_export_payload(payload_path As String, name As String, tex_dir As String) As Integer
        Dim count As Integer = 0
        Using sw As New StreamWriter(payload_path, False, New System.Text.UTF8Encoding(False))
            Using w As New JsonTextWriter(sw)
                w.WriteStartObject()
                w.WritePropertyName("name") : w.WriteValue(name)
                w.WritePropertyName("tex_dir") : w.WriteValue(tex_dir)
                w.WritePropertyName("meshes") : w.WriteStartArray()
                For item = 1 To object_count
                    Dim g = _group(item)
                    If g.vertices Is Nothing OrElse g.indices Is Nothing OrElse g.nVertices_ <= 0 Then Continue For
                    Dim nv As Integer = CInt(g.nVertices_)
                    Dim color_name As String = If(g.color_name, "")

                    Dim model_name = g.name.Replace("/", "\")
                    model_name = model_name.Replace(":", "~")
                    model_name = model_name.Replace("vehicles\", "")
                    model_name = model_name.Replace("primitives_processed", "pri")
                    model_name = model_name.Replace("\lod0\", "\l\")

                    w.WriteStartObject()
                    w.WritePropertyName("name") : w.WriteValue(model_name)
                    w.WritePropertyName("primitive_table")
                    If String.IsNullOrEmpty(g.table_entry_name) Then w.WriteNull() Else w.WriteValue(g.table_entry_name)
                    w.WritePropertyName("primitive_index") : w.WriteValue(item)
                    w.WritePropertyName("material") : w.WriteValue("Material00" & item.ToString())
                    If PRIMITIVES_MODE AndAlso g.is_atlas_type = 1 Then
                        ' Names export_primitive_fbx_textures gave the baked atlas textures.
                        w.WritePropertyName("diffuse") : w.WriteValue("Atlas_AM_map_" & g.fbx_texture_id.ToString() & ".png")
                        w.WritePropertyName("normal") : w.WriteValue("Atlas_NM_map_" & g.fbx_N_texture_id.ToString() & ".png")
                    Else
                        w.WritePropertyName("diffuse") : write_texture_name(w, g.color_name)
                        w.WritePropertyName("normal") : write_texture_name(w, g.normal_name)
                    End If

                    w.WritePropertyName("positions") : w.WriteStartArray()
                    For i = 0 To nv - 1
                        w.WriteValue(g.vertices(i).x) : w.WriteValue(g.vertices(i).y) : w.WriteValue(g.vertices(i).z)
                    Next
                    w.WriteEndArray()

                    Dim is_track As Boolean = color_name.Contains("track")
                    w.WritePropertyName("normals") : w.WriteStartArray()
                    For i = 0 To nv - 1
                        w.WriteValue(-g.vertices(i).nx) : w.WriteValue(g.vertices(i).ny)
                        w.WriteValue(If(is_track, -g.vertices(i).nz, g.vertices(i).nz))
                    Next
                    w.WriteEndArray()

                    w.WritePropertyName("uv") : w.WriteStartArray()
                    For i = 0 To nv - 1
                        w.WriteValue(CDbl(g.vertices(i).u)) : w.WriteValue(1.0 - CDbl(g.vertices(i).v))
                    Next
                    w.WriteEndArray()

                    w.WritePropertyName("uv2")
                    If g.has_uv2 = 1 Then
                        w.WriteStartArray()
                        For i = 0 To nv - 1
                            w.WriteValue(CDbl(g.vertices(i).u2)) : w.WriteValue(-CDbl(g.vertices(i).v2))
                        Next
                        w.WriteEndArray()
                    Else
                        w.WriteNull()
                    End If

                    w.WritePropertyName("color0")
                    If g.has_color = 1 Then
                        w.WriteStartArray()
                        For i = 0 To nv - 1
                            w.WriteValue(g.vertices(i).r) : w.WriteValue(g.vertices(i).g)
                            w.WriteValue(g.vertices(i).b) : w.WriteValue(g.vertices(i).a)
                        Next
                        w.WriteEndArray()
                    Else
                        w.WriteNull()
                    End If
                    w.WritePropertyName("color1")
                    If g.has_color = 1 Then
                        w.WriteStartArray()
                        For i = 0 To nv - 1
                            w.WriteValue(g.vertices(i).ir) : w.WriteValue(g.vertices(i).ig)
                            w.WriteValue(g.vertices(i).ib) : w.WriteValue(g.vertices(i).ia)
                        Next
                        w.WriteEndArray()
                    Else
                        w.WriteNull()
                    End If

                    w.WritePropertyName("indices") : w.WriteStartArray()
                    For t As Integer = 1 To CInt(g.nPrimitives_)
                        w.WriteValue(CLng(g.indices(t).v1)) : w.WriteValue(CLng(g.indices(t).v2)) : w.WriteValue(CLng(g.indices(t).v3))
                    Next
                    w.WriteEndArray()

                    Dim loc(2) As Double, quat(3) As Double, scl(2) As Double
                    node_transform(item, color_name, loc, quat, scl)
                    w.WritePropertyName("loc") : write_doubles(w, loc)
                    w.WritePropertyName("quat") : write_doubles(w, quat)
                    w.WritePropertyName("scale") : write_doubles(w, scl)
                    w.WriteEndObject()
                    count += 1
                Next
                w.WriteEndArray()
                w.WriteEndObject()
            End Using
        End Using
        Return count
    End Function

    ' Node transform for one group, worked out the same way export_aspose_fbx does:
    ' decompose the component matrix, mirror X, and flip Y/Z scale on chassis, tracks and gun.
    ' quat is (w, x, y, z).
    Private Sub node_transform(item As Integer, color_name As String, loc() As Double, quat() As Double, scl() As Double)
        Dim m As New Aspose.ThreeD.Utilities.Matrix4
        Dim t = _object(item).matrix
        m.m00 = t(0) : m.m01 = t(1) : m.m02 = t(2) : m.m03 = t(3)
        m.m10 = t(4) : m.m11 = t(5) : m.m12 = t(6) : m.m13 = t(7)
        m.m20 = t(8) : m.m21 = t(9) : m.m22 = t(10) : m.m23 = t(11)
        m.m30 = t(12) : m.m31 = t(13) : m.m32 = t(14) : m.m33 = t(15)

        Dim rs As Aspose.ThreeD.Utilities.Quaternion
        Dim ts, ss As Aspose.ThreeD.Utilities.Vector3
        m.Decompose(ts, ss, rs)
        rs.Normalize()
        Dim sx As Double = -ss.X, sy As Double = ss.Y, sz As Double = ss.Z
        ' Three separate checks, as in export_aspose_fbx: a name matching two of them flips twice.
        Dim cn As String = color_name.ToLower
        If cn.Contains("chassis") AndAlso Not CRASH_MODE Then sy = -sy : sz = -sz
        If cn.Contains("tracks") Then sy = -sy : sz = -sz
        If cn.Contains("gun") AndAlso Not CRASH_MODE Then sy = -sy : sz = -sz
        loc(0) = -ts.X : loc(1) = ts.Y : loc(2) = ts.Z
        quat(0) = rs.W : quat(1) = rs.X : quat(2) = rs.Y : quat(3) = rs.Z
        scl(0) = sx : scl(1) = sy : scl(2) = sz
    End Sub

    ' Texture name as the PNG the texture export saved: the file name with its extension changed to .png
    ' (same as the old export's ".dds" -> ".png", and also right for names without an extension, such as
    ' the "empty_AM_<n>" placeholders of primitives).
    Private Sub write_texture_name(w As JsonTextWriter, source As String)
        If String.IsNullOrEmpty(source) Then
            w.WriteNull()
        Else
            w.WriteValue(Path.ChangeExtension(Path.GetFileName(source), ".png"))
        End If
    End Sub

    Private Sub write_doubles(w As JsonTextWriter, values() As Double)
        w.WriteStartArray()
        For Each d In values
            w.WriteValue(d)
        Next
        w.WriteEndArray()
    End Sub

    ' Reads an FBX through Blender (resources\blender\_blender_fbx_reader.py). The script returns
    ' exactly what fbx_reader.dll returns, so the result feeds the same import code.
    ' prepost: include pre/post rotation and pivots in the matrix (Import Primitives FBX).
    Public Function read_fbx_meshes_blender(open_path As String, Optional prepost As Boolean = False) As List(Of FbxMeshData)
        check_fbx_version(open_path)
        Dim json_path As String = Path.Combine(Path.GetTempPath(), "tank_blender_import.json")
        Dim log_path As String = Path.Combine(Path.GetTempPath(), "tank_blender_import.log")
        If File.Exists(json_path) Then File.Delete(json_path)
        Dim ok As Boolean = run_blender(blender_script("_blender_fbx_reader.py"),
                                        "--input """ & open_path & """ --output """ & json_path & """" & If(prepost, " --prepost", ""),
                                        log_path)
        If Not ok OrElse Not File.Exists(json_path) Then
            Throw New Exception("Blender could not read the FBX. Details are in " & log_path)
        End If

        Dim root As JObject = JObject.Parse(File.ReadAllText(json_path))
        Dim list As New List(Of FbxMeshData)
        For Each jm As JObject In CType(root("meshes"), JArray)
            Dim m As New FbxMeshData
            m.name = CStr(jm("name"))
            m.primitive_table = CStr(jm("primitive_table"))
            m.primitive_index = CInt(jm("primitive_index"))
            m.diffuse = CStr(jm("diffuse"))
            m.normal = CStr(jm("normal"))
            m.has_uv2 = CInt(jm("has_uv2"))
            m.color_ch = CInt(jm("color_ch"))
            If jm("parent") IsNot Nothing Then m.parent = CStr(jm("parent"))
            If jm("cp_count") IsNot Nothing Then m.cp_count = CInt(jm("cp_count"))

            Dim vs = CType(jm("verts"), JArray)
            Dim vc As Integer = vs.Count \ 18
            m.verts = New FbxVertex_Native(vc - 1) {}
            For k = 0 To vc - 1
                Dim b As Integer = k * 18
                m.verts(k).x = jsingle(vs(b)) : m.verts(k).y = jsingle(vs(b + 1)) : m.verts(k).z = jsingle(vs(b + 2))
                m.verts(k).nx = jsingle(vs(b + 3)) : m.verts(k).ny = jsingle(vs(b + 4)) : m.verts(k).nz = jsingle(vs(b + 5))
                m.verts(k).u = jsingle(vs(b + 6)) : m.verts(k).v = jsingle(vs(b + 7))
                m.verts(k).u2 = jsingle(vs(b + 8)) : m.verts(k).v2 = jsingle(vs(b + 9))
                m.verts(k).index_1 = jbyte(vs(b + 10)) : m.verts(k).index_2 = jbyte(vs(b + 11))
                m.verts(k).index_3 = jbyte(vs(b + 12)) : m.verts(k).index_4 = jbyte(vs(b + 13))
                m.verts(k).weight_1 = jbyte(vs(b + 14)) : m.verts(k).weight_2 = jbyte(vs(b + 15))
                m.verts(k).weight_3 = jbyte(vs(b + 16)) : m.verts(k).weight_4 = jbyte(vs(b + 17))
            Next

            Dim fs = CType(jm("faces"), JArray)
            Dim fc As Integer = fs.Count \ 3
            m.faces = New FbxFace_Native(fc - 1) {}
            For k = 0 To fc - 1
                m.faces(k).v1 = CUInt(CType(fs(k * 3), JValue).Value)
                m.faces(k).v2 = CUInt(CType(fs(k * 3 + 1), JValue).Value)
                m.faces(k).v3 = CUInt(CType(fs(k * 3 + 2), JValue).Value)
            Next

            Dim mt = TryCast(jm("matrix"), JArray)
            If mt IsNot Nothing AndAlso mt.Count = 16 Then
                m.matrix = New Double(15) {}
                For k = 0 To 15
                    m.matrix(k) = Convert.ToDouble(CType(mt(k), JValue).Value, Globalization.CultureInfo.InvariantCulture)
                Next
            End If
            list.Add(m)
        Next
        Return list
    End Function

    ' File > Import Primitives FBX, read through Blender. Fills fbxgrp(1..n) exactly as the FBX SDK code
    ' (modFBX.read_primitives_sdk / get_mesh_geo) did, so the display and primitive writer are unchanged:
    ' top-level meshes only (names containing "clone" skipped), one vertex per triangle corner with
    ' indices(k).v1 = k, the file's normals, V stored as -V, vertex colour layer 0 as bytes, and the node's
    ' full transform stored the way build_fbx_matrix stored it. Returns the number of groups.
    Public Function read_primitives_blender(filename As String) As Integer
        Dim meshes = read_fbx_meshes_blender(filename, True)
        Dim count As Integer = 0
        For Each md In meshes
            If md.parent <> "" Then Continue For
            If md.name.ToLower.Contains("clone") Then Continue For
            count += 1
            ReDim Preserve fbxgrp(count)
            fill_primitive_group(count, md)
        Next
        Return count
    End Function

    Private Sub fill_primitive_group(g As Integer, md As FbxMeshData)
        fbxgrp(g).name = md.name
        ReDim fbxgrp(g).matrix(15)
        If md.matrix IsNot Nothing Then
            ' Same layout as build_fbx_matrix produced (OpenGL order, translation at 12..14), rounded to Single.
            For i = 0 To 15
                fbxgrp(g).matrix(i) = CSng(md.matrix(i))
            Next
        Else
            fbxgrp(g).matrix(0) = 1 : fbxgrp(g).matrix(5) = 1 : fbxgrp(g).matrix(10) = 1 : fbxgrp(g).matrix(15) = 1
        End If

        Dim fc As Integer = md.faces.Length
        fbxgrp(g).nPrimitives_ = fc
        fbxgrp(g).startIndex_ = 0     ' the SDK code passed these ByVal, so they were always 0
        fbxgrp(g).startVertex_ = 0
        fbxgrp(g).has_uv2 = md.has_uv2
        If md.has_uv2 = 1 Then save_has_uv2 = True
        fbxgrp(g).has_Vcolor = If(md.color_ch > 0, 1, 0)
        fbxgrp(g).nVertices_ = md.cp_count

        ReDim fbxgrp(g).vertices(Math.Max(fc * 3 - 1, 0))
        ReDim fbxgrp(g).indices(Math.Max(fc * 3 - 1, 0))
        Dim k As Integer = 0
        For f = 0 To fc - 1
            For Each vi In New UInteger() {md.faces(f).v1, md.faces(f).v2, md.faces(f).v3}
                Dim s = md.verts(CInt(vi))
                Dim v As New vertice_
                v.x = s.x : v.y = s.y : v.z = s.z
                v.nx = -s.nx : v.ny = s.ny : v.nz = s.nz          ' reader negates X; the SDK path did not
                v.n = pack_normal_888(v.nx, v.ny, v.nz)
                v.u = s.u : v.v = s.v - 1.0!                       ' reader gives 1 - V; the SDK path stored -V
                If md.has_uv2 = 1 Then v.u2 = s.u2 : v.v2 = s.v2   ' reader already gives -V for UV2
                ' Vertex colour layer 0. (The SDK code read this layer as if it were stored per corner,
                ' which picked the wrong vertices' colours on files that store it per vertex.)
                If md.color_ch > 0 Then
                    v.index_1 = s.index_1 : v.index_2 = s.index_2 : v.index_3 = s.index_3 : v.index_4 = s.index_4
                Else
                    v.index_1 = 255 : v.index_2 = 255 : v.index_3 = 255 : v.index_4 = 255   ' SDK default: white
                End If
                v.r = v.index_1 : v.g = v.index_2 : v.b = v.index_3 : v.a = v.index_4
                fbxgrp(g).vertices(k) = v
                fbxgrp(g).indices(k) = New uvect3
                fbxgrp(g).indices(k).v1 = k
                k += 1
            Next
        Next
        create_TBNS2(g)
    End Sub

    ' Same packing as modFBX.packnormalFBX888, without the FBX SDK's vector type.
    Private Function pack_normal_888(x As Double, y As Double, z As Double) As UInt32
        Dim len As Double = Math.Sqrt(x * x + y * y + z * z)
        If len > 0 Then x /= len : y /= len : z /= len
        x = Math.Round(x, 4) : y = Math.Round(y, 4) : z = Math.Round(z, 4)
        Dim nx As Integer = normal_byte(-x), ny As Integer = normal_byte(-y), nz As Integer = normal_byte(-z)
        Return CUInt(((CLng(nz) << 16) And &HFF0000) + ((CLng(ny) << 8) And &HFF00) + (nx And &HFF))
    End Function

    ' Same as modFBX.s_to_int.
    Private Function normal_byte(n As Double) As Byte
        Dim index As Integer = CInt(Math.Round(((n + 1.0) * 0.5) * 254.0))
        If index < 0 Then index = 0
        If index > 254 Then index = 254
        Return CByte(254 - index)
    End Function

    ' Test hook output: everything the primitives import put in fbxgrp, for comparing the SDK and Blender paths.
    Public Sub dump_primitive_groups(out_path As String)
        Dim inv = Globalization.CultureInfo.InvariantCulture
        Dim r = Function(d As Double) CSng(d).ToString("R", inv)
        Using w As New StreamWriter(out_path, False)
            For g = 1 To fbxgrp.Length - 1
                With fbxgrp(g)
                    w.WriteLine("GROUP " & g & " " & .name)
                    w.WriteLine("nPrimitives " & .nPrimitives_ & " nVertices " & .nVertices_ & " has_uv2 " & .has_uv2 & " has_Vcolor " & .has_Vcolor &
                                " startIndex " & .startIndex_ & " startVertex " & .startVertex_)
                    w.WriteLine("matrix " & If(.matrix Is Nothing, "none", String.Join(" ", .matrix.Select(Function(d) r(d)))))
                    If .vertices IsNot Nothing Then
                        For Each v In .vertices
                            If v Is Nothing Then w.WriteLine("v null") : Continue For
                            w.WriteLine("v " & String.Join(" ", {r(v.x), r(v.y), r(v.z), r(v.nx), r(v.ny), r(v.nz), r(v.u), r(v.v), r(v.u2), r(v.v2),
                                                                 v.n.ToString(inv), v.index_1.ToString(inv), v.index_2.ToString(inv), v.index_3.ToString(inv), v.index_4.ToString(inv),
                                                                 r(v.tx), r(v.ty), r(v.tz), r(v.bnx), r(v.bny), r(v.bnz)}))
                        Next
                    End If
                End With
            Next
        End Using
    End Sub

    ' Blender reads binary FBX 7.1 (FBX 2011) and newer only. Older Tank Exporter versions wrote FBX 2009
    ' (6.1) files; say how to convert them instead of showing Blender's error.
    Private Sub check_fbx_version(open_path As String)
        Dim head(26) As Byte
        Using fs As New FileStream(open_path, FileMode.Open, FileAccess.Read)
            If fs.Read(head, 0, head.Length) < head.Length Then Throw New Exception("This file is too small to be an FBX file.")
        End Using
        Dim magic As String = System.Text.Encoding.ASCII.GetString(head, 0, 18)
        Const how_to As String = "Convert it to FBX 2013 (binary) with Autodesk FBX Converter, then import the converted file."
        If magic <> "Kaydara FBX Binary" Then
            Throw New Exception("This is a text (ASCII) FBX file, which Blender cannot read." & vbCrLf & how_to)
        End If
        Dim version As Integer = BitConverter.ToInt32(head, 23)
        If version < 7100 Then
            Throw New Exception("This FBX file is version " & (version / 1000.0).ToString("0.0", Globalization.CultureInfo.InvariantCulture) &
                                " (FBX 2010 or older). Blender reads FBX 2011 and newer." & vbCrLf & how_to)
        End If
    End Sub

    Private Function jsingle(t As JToken) As Single
        ' The script writes the exact float32 value as a double, so this conversion is exact.
        Return Convert.ToSingle(CType(t, JValue).Value, Globalization.CultureInfo.InvariantCulture)
    End Function

    Private Function jbyte(t As JToken) As Byte
        Return Convert.ToByte(CType(t, JValue).Value, Globalization.CultureInfo.InvariantCulture)
    End Function

End Module
