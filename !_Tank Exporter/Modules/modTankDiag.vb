Imports System.IO
Imports System.Text
Imports Ionic.Zip

Module modTankDiag
    Private list_rows As New System.Collections.Generic.List(Of String)

    Public Sub run_tank_diag(ByVal baseDir As String)
        Dim report As New StringBuilder
        Dim resMods As String = My.Settings.res_mods_path
        Dim pkgDir As String = Path.Combine(My.Settings.game_path, "res", "packages")
        report.AppendLine("res_mods: " & resMods)
        report.AppendLine("packages: " & pkgDir)

        Dim pkgs As String() = New String() {}
        Try
            pkgs = Directory.GetFiles(pkgDir, "vehicles*.pkg")
        Catch ex As Exception
            report.AppendLine("could not list packages: " & ex.Message)
        End Try
        report.AppendLine("vehicles packages found: " & pkgs.Length.ToString)

        Dim listPath As String = Path.Combine(baseDir, "diag_tanks.txt")
        If Not File.Exists(listPath) Then
            report.AppendLine("missing list file: " & listPath)
        Else
            For Each raw As String In File.ReadAllLines(listPath)
                Dim name As String = raw.Trim()
                If name = "" OrElse name.StartsWith("#") Then Continue For
                report.AppendLine("")
                report.AppendLine("== " & name)

                Dim resHits As String() = New String() {}
                Try
                    If Directory.Exists(Path.Combine(resMods, "vehicles")) Then
                        resHits = Directory.GetDirectories(Path.Combine(resMods, "vehicles"), name, SearchOption.AllDirectories)
                    End If
                Catch ex As Exception
                    report.AppendLine("  res_mods search error: " & ex.Message)
                End Try
                report.AppendLine("  res_mods folders: " & resHits.Length.ToString)
                For Each h As String In resHits
                    report.AppendLine("    " & h)
                Next

                Dim found As Boolean = False
                For Each pkg As String In pkgs
                    Try
                        Dim counts As New Dictionary(Of String, Integer)
                        Using zipf As New ZipFile(pkg)
                            For Each entry As ZipEntry In zipf
                                If entry.IsDirectory Then Continue For
                                If entry.FileName.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
                                Dim ext As String = Path.GetExtension(entry.FileName).ToLower
                                If counts.ContainsKey(ext) Then
                                    counts(ext) += 1
                                Else
                                    counts.Add(ext, 1)
                                End If
                            Next
                        End Using
                        If counts.Count > 0 Then
                            found = True
                            Dim parts As New List(Of String)
                            For Each k In counts.Keys
                                parts.Add(k & "=" & counts(k).ToString)
                            Next
                            report.AppendLine("  package " & Path.GetFileName(pkg) & ": " & String.Join(", ", parts))
                        End If
                    Catch ex As Exception
                        report.AppendLine("  package " & Path.GetFileName(pkg) & " error: " & ex.Message)
                    End Try
                Next
                If Not found Then report.AppendLine("  NOT FOUND in any vehicles package")
            Next
        End If

        read_tank_defs(report)
        compare_lists(report, baseDir)

        File.WriteAllText(Path.Combine(baseDir, "diag_tanks_report.txt"), report.ToString())
    End Sub

    'Reads every tank definition (scripts/item_defs/vehicles/<nation>/<tag>.xml) out of scripts.pkg.
    'These are the same packed XML as the visuals, so vis_main.openXml_stream_3 decodes them.
    Public Sub read_tank_defs(ByVal report As StringBuilder)
        Dim scriptsPkg As String = Path.Combine(My.Settings.game_path, "res", "packages", "scripts.pkg")
        report.AppendLine("")
        report.AppendLine("== tank definitions from scripts.pkg: " & scriptsPkg)
        If Not File.Exists(scriptsPkg) Then
            report.AppendLine("  scripts.pkg not found")
            Return
        End If

        Dim watch As String() = {"A198_Christie_M1921", "G201_Panzerjager_I_mit_7_5_cm", "R241_T_26_76", "GB160_A20", "G192_E_10", "G21_PanzerJager_I", "A38_T92"}
        Dim decoded As Integer = 0
        Dim failed As Integer = 0
        Dim tagTokens As New System.Collections.Generic.SortedSet(Of String)
        Using zipf As New ZipFile(scriptsPkg)
            For Each entry As ZipEntry In zipf
                If entry.IsDirectory Then Continue For
                Dim n As String = entry.FileName.Replace("\", "/")
                If Not n.StartsWith("scripts/item_defs/vehicles/", StringComparison.OrdinalIgnoreCase) Then Continue For
                If Not n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim tag As String = Path.GetFileNameWithoutExtension(n)
                If tag = "list" Then
                    Dim lnation As String = If(n.Split("/"c).Length > 3, n.Split("/"c)(3), "?")
                    Try
                        Using lms As New MemoryStream()
                            entry.Extract(lms)
                            lms.Position = 0
                            vis_main.openXml_stream_3(lms, "list")
                        End Using
                        Dim ldoc = vis_main.xDoc
                        report.AppendLine("  LIST " & lnation & " root children: " & ldoc.DocumentElement.ChildNodes.Count.ToString)
                        If lnation = "germany" Then
                            Dim sx As String = ldoc.OuterXml
                            report.AppendLine("  LIST germany SAMPLE: " & If(sx.Length > 900, sx.Substring(0, 900), sx))
                        End If
                        For Each w As String In watch
                            Dim nd = ldoc.SelectSingleNode("//" & w)
                            If nd IsNot Nothing Then
                                Dim lx As String = nd.OuterXml
                                report.AppendLine("    " & w & ": " & If(lx.Length > 600, lx.Substring(0, 600), lx))
                            End If
                        Next
                        For Each rv As System.Xml.XmlNode In ldoc.DocumentElement.ChildNodes
                            If rv.NodeType <> System.Xml.XmlNodeType.Element Then Continue For
                            Dim rtags As String = ""
                            Dim rtn = rv.SelectSingleNode("tags")
                            If rtn IsNot Nothing Then rtags = rtn.InnerText.Trim()
                            Dim rlvl As String = ""
                            Dim rln = rv.SelectSingleNode("level")
                            If rln IsNot Nothing Then rlvl = rln.InnerText.Trim()
                            Dim rcls As String = ""
                            For Each rt As String In rtags.Split(" "c)
                                If rt = "lightTank" OrElse rt = "mediumTank" OrElse rt = "heavyTank" OrElse rt = "AT-SPG" OrElse rt = "SPG" Then
                                    rcls = rt
                                    Exit For
                                End If
                            Next
                            list_rows.Add(lnation & "|" & rv.Name & "|" & rlvl & "|" & rcls & "|" & rtags)
                        Next
                    Catch ex As Exception
                        report.AppendLine("  LIST " & lnation & " error: " & ex.Message)
                    End Try
                    Continue For
                End If
                Dim parts() As String = n.Split("/"c)
                Dim nation As String = If(parts.Length > 3, parts(3), "?")

                Dim level As String = "?"
                Dim userString As String = "?"
                Dim tags As String = "?"
                Try
                    Using ms As New MemoryStream()
                        entry.Extract(ms)
                        ms.Position = 0
                        vis_main.openXml_stream_3(ms, tag)
                    End Using
                    Dim doc = vis_main.xDoc
                    Dim lvlNode = doc.SelectSingleNode("//level")
                    Dim usNode = doc.SelectSingleNode("//userString")
                    Dim tagNode = doc.SelectSingleNode("//tags")
                    If lvlNode IsNot Nothing Then level = lvlNode.InnerText.Trim()
                    If usNode IsNot Nothing Then userString = usNode.InnerText.Trim()
                    If tagNode IsNot Nothing Then tags = tagNode.InnerText.Trim()
                    decoded += 1
                    For Each tn As System.Xml.XmlNode In vis_main.xDoc.SelectNodes("//tags")
                        For Each tok As String In tn.InnerText.Split(" "c)
                            If tok.Trim() <> "" AndAlso Not tagTokens.Contains(tok.Trim()) Then tagTokens.Add(tok.Trim())
                        Next
                    Next
                    If Array.IndexOf(watch, tag) >= 0 Then
                        Dim cls As New System.Collections.Generic.List(Of String)
                        For Each tn2 As System.Xml.XmlNode In vis_main.xDoc.SelectNodes("//tags")
                            For Each tok2 As String In tn2.InnerText.Split(" "c)
                                If tok2.Contains("Tank") OrElse tok2.Contains("SPG") OrElse tok2.Contains("AT-") Then cls.Add(tok2)
                            Next
                        Next
                        Dim idNode = vis_main.xDoc.SelectSingleNode("//id")
                        report.AppendLine("  CLASS " & tag & ": " & String.Join(",", cls) & " | id node: " & If(idNode IsNot Nothing, idNode.InnerText, "none"))
                        report.AppendLine("  TOP FIELDS " & tag & ":")
                        For Each child As System.Xml.XmlNode In vis_main.xDoc.DocumentElement.ChildNodes
                            If child.NodeType <> System.Xml.XmlNodeType.Element Then Continue For
                            Dim v As String = child.InnerText.Trim()
                            If v.Length > 80 Then v = "(len " & v.Length.ToString & ")"
                            report.AppendLine("    " & child.Name & " = " & v)
                        Next
                    End If
                Catch ex As Exception
                    failed += 1
                    If Array.IndexOf(watch, tag) >= 0 Then report.AppendLine("  " & tag & " decode error: " & ex.Message)
                End Try

                If Array.IndexOf(watch, tag) >= 0 Then
                    report.AppendLine("  " & tag & " | nation=" & nation & " | tier=" & level & " | name=" & userString & " | tags=" & tags)
                End If
            Next
        End Using
        report.AppendLine("  decoded definitions: " & decoded.ToString & ", failed: " & failed.ToString)
        report.AppendLine("  distinct <tags> tokens (" & tagTokens.Count.ToString & "): " & String.Join(", ", tagTokens))
    End Sub
    ' Compares the game's nation lists with the vehicle folders in TheItemList.xml.
    Private Sub compare_lists(ByVal report As StringBuilder, ByVal baseDir As String)
        File.WriteAllLines(Path.Combine(baseDir, "diag_list_rows.txt"), list_rows.ToArray())
        report.AppendLine("")
        report.AppendLine("== LIST COMPARE")
        Dim idx As String = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "resources", "XMLdata", "TheItemList.xml"))
        report.AppendLine("  TheItemList: " & idx & " exists=" & File.Exists(idx).ToString)
        Dim folders As New System.Collections.Generic.HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        If File.Exists(idx) Then
            For Each line As String In File.ReadLines(idx)
                If Not line.Contains("<filename>vehicles/") Then Continue For
                Dim s As String = line.Replace("<filename>", "").Replace("</filename>", "").Trim()
                Dim seg() As String = s.Split("/"c)
                If seg.Length > 2 Then folders.Add(seg(2))
            Next
        End If
        report.AppendLine("  vehicle folders in TheItemList: " & folders.Count.ToString)

        Dim listed As New System.Collections.Generic.HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim tierCounts As New System.Collections.Generic.SortedDictionary(Of String, Integer)
        Dim classed As Integer = 0
        For Each row As String In list_rows
            Dim f() As String = row.Split("|"c)
            If f(3) = "" Then Continue For
            classed += 1
            listed.Add(f(1))
            If Not tierCounts.ContainsKey(f(2)) Then tierCounts(f(2)) = 0
            tierCounts(f(2)) += 1
        Next
        report.AppendLine("  list children: " & list_rows.Count.ToString & ", with tank class: " & classed.ToString)
        For Each kv In tierCounts
            report.AppendLine("    tier " & kv.Key & ": " & kv.Value.ToString)
        Next

        report.AppendLine("  -- classed in list, NO folder in TheItemList (nation|tag|tier|class|tags):")
        For Each row As String In list_rows
            Dim f() As String = row.Split("|"c)
            If f(3) <> "" AndAlso Not folders.Contains(f(1)) Then report.AppendLine("    " & row)
        Next

        report.AppendLine("  -- tank-like folders with NO classed list entry:")
        For Each fo As String In folders
            If System.Text.RegularExpressions.Regex.IsMatch(fo, "^[A-Za-z]{1,3}\d+_") AndAlso Not listed.Contains(fo) Then
                report.AppendLine("    " & fo)
            End If
        Next

        report.AppendLine("  -- tier 11 classed entries:")
        For Each row As String In list_rows
            Dim f() As String = row.Split("|"c)
            If f(3) <> "" AndAlso f(2) = "11" Then report.AppendLine("    " & row & "  folder=" & folders.Contains(f(1)).ToString)
        Next

        report.AppendLine("  -- classed entries WITHOUT a role_ tag (first 300):")
        Dim norole As Integer = 0
        For Each row As String In list_rows
            Dim f() As String = row.Split("|"c)
            If f(3) <> "" AndAlso Not f(4).Contains("role_") AndAlso norole < 300 Then
                report.AppendLine("    " & f(0) & "|" & f(1) & "|" & f(2) & "|" & f(3) & "|folder=" & folders.Contains(f(1)).ToString & "|" & If(f(4).Length > 160, f(4).Substring(0, 160), f(4)))
                norole += 1
            End If
        Next

        report.AppendLine("  -- non-tank list entries (no class), first 200:")
        Dim shown As Integer = 0
        For Each row As String In list_rows
            Dim f() As String = row.Split("|"c)
            If f(3) = "" AndAlso shown < 200 Then
                report.AppendLine("    " & row)
                shown += 1
            End If
        Next
    End Sub
End Module
