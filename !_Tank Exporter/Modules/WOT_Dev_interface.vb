#Region "imports"
Imports System.Windows
Imports System.Windows.Forms
Imports System.Drawing
Imports System.IO
Imports System.Text
Imports System.Xml
Imports System.Data
Imports System.Collections.Generic
Imports Ionic.Zip

#End Region


' Tank data comes only from the game's own files (no internet / World of Tanks API).
' scripts.pkg holds scripts/item_defs/vehicles/<nation>/list.xml: one element per vehicle with
' id, userString (localization key), shortUserString, description, tags (class such as mediumTank), level (tier).
' Display names come from res/text/lc_messages/<nation>_vehicles.mo.
Module WOT_Dev_interface
    Public tank_list(0) As tankitem_
    Public TankDataTable As New DataTable
    Public Structure tankitem_
        Public path As String
        Public tier As String
        Public short_name As String
        Public nation As String
        Public type As String
        Public id As String           ' vehicle tag; used to find the tank's description
        Public description As String  ' localization key for the description
    End Structure

    Private ReadOnly tank_classes As String() = {"lightTank", "mediumTank", "heavyTank", "AT-SPG", "SPG"}
    Private mo_cache As New Dictionary(Of String, Dictionary(Of String, String))

    Public Sub load_tank_info_from_game()
        frmMain.info_Label.Text = "Loading tank data from game files..."
        Application.DoEvents()

        alltanks.Clear()
        mo_cache.Clear()
        Dim items As New List(Of tankitem_)
        Dim scriptsPkg As String = Path.Combine(My.Settings.game_path, "res", "packages", "scripts.pkg")
        If Not File.Exists(scriptsPkg) Then
            frmMain.update_log("scripts.pkg not found at " & scriptsPkg & " - set the game folder first.")
            tank_list = New tankitem_() {}
            build_tank_table()
            Return
        End If

        Using zipf As New ZipFile(scriptsPkg)
            For Each entry As ZipEntry In zipf
                If entry.IsDirectory Then Continue For
                Dim n As String = entry.FileName.Replace("\", "/")
                If Not n.StartsWith("scripts/item_defs/vehicles/", StringComparison.OrdinalIgnoreCase) Then Continue For
                If Not n.EndsWith("/list.xml", StringComparison.OrdinalIgnoreCase) Then Continue For
                Dim parts() As String = n.Split("/"c)
                If parts.Length < 5 Then Continue For
                Dim nation As String = parts(3)

                Try
                    Using ms As New MemoryStream()
                        entry.Extract(ms)
                        ms.Position = 0
                        vis_main.openXml_stream_3(ms, "list")
                    End Using
                    For Each v As XmlNode In vis_main.xDoc.DocumentElement.ChildNodes
                        If v.NodeType <> XmlNodeType.Element Then Continue For
                        Dim item As tankitem_ = read_vehicle(v, nation)
                        If item.type IsNot Nothing Then items.Add(item)
                    Next
                Catch ex As Exception
                    frmMain.update_log("Could not read " & n & ": " & ex.Message)
                End Try
            Next
        End Using

        ' Keep only tanks the app can load: they need a model folder in TheItemList.xml.
        ' Dummy, test and placeholder entries are not playable tanks, so they are dropped too.
        Dim model_folders As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
        Dim list_path As String = Path.Combine(Application.StartupPath, "resources", "XMLdata", "TheItemList.xml")
        If File.Exists(list_path) Then
            For Each line As String In File.ReadLines(list_path)
                If Not line.Contains("<filename>vehicles/") Then Continue For
                Dim seg() As String = line.Replace("<filename>", "").Replace("</filename>", "").Trim().Split("/"c)
                If seg.Length > 2 Then model_folders.Add(seg(2))
            Next
        End If
        Dim kept As New List(Of tankitem_)
        Dim dropped As Integer = 0
        For Each it As tankitem_ In items
            Dim lower As String = it.path.ToLower
            Dim is_dummy As Boolean = lower.Contains("dummy") OrElse lower.Contains("_test") OrElse lower.Contains("placeholder") _
                OrElse lower.StartsWith("env_") OrElse lower.StartsWith("observer")
            If (model_folders.Count = 0 OrElse model_folders.Contains(it.path)) AndAlso Not is_dummy Then
                kept.Add(it)
            Else
                dropped += 1
            End If
        Next
        frmMain.update_log("Skipped " & dropped.ToString & " entries with no model folder or that are dummy/test.")
        items = kept

        tank_list = items.ToArray()
        build_tank_table()
        frmMain.update_log("Loaded " & tank_list.Length.ToString & " tanks from game files.")
        Dim per_tier As New Dictionary(Of String, Integer)
        For Each t In tank_list
            If per_tier.ContainsKey(t.tier) Then per_tier(t.tier) += 1 Else per_tier(t.tier) = 1
        Next
        For Each kv In per_tier
            frmMain.update_log("  tier '" & kv.Key & "': " & kv.Value.ToString & " tanks")
        Next
    End Sub

    ' Reads one <vehicle> element from a nation list. type stays Nothing when the vehicle has no tank class.
    Private Function read_vehicle(ByVal v As XmlNode, ByVal nation As String) As tankitem_
        Dim item As New tankitem_
        Dim tags As String = child_text(v, "tags")
        For Each tok As String In tags.Split(" "c)
            If Array.IndexOf(tank_classes, tok.Trim()) >= 0 Then
                item.type = tok.Trim()
                Exit For
            End If
        Next
        ' Pillboxes, spawned event units, observers and training dummies are not playable tanks.
        Dim excluded_tags As String() = {"bunkerTurret", "spawned", "observer", "maps_training"}
        For Each tok As String In tags.Split({" "c, ControlChars.Tab})
            If Array.IndexOf(excluded_tags, tok) >= 0 Then
                item.type = Nothing
                Exit For
            End If
        Next
        item.path = v.Name
        If item.path.Contains("G115_Typ_205B") Then item.path = "G115_Typ_205_4_Jun"
        item.nation = nation
        item.tier = child_text(v, "level")
        item.id = item.path
        item.description = child_text(v, "description")
        Dim short_key As String = child_text(v, "shortUserString")
        If short_key = "" Then short_key = child_text(v, "userString")
        item.short_name = localize(short_key)
        Return item
    End Function

    Private Function child_text(ByVal parent As XmlNode, ByVal name As String) As String
        Dim node As XmlNode = parent.SelectSingleNode(name)
        If node Is Nothing Then Return ""
        Return node.InnerText.Trim()
    End Function

    Private Sub build_tank_table()
        TankDataTable = New DataTable
        For Each col_name As String In {"tag", "shortname", "tier", "nation", "type", "id"}
            TankDataTable.Columns.Add(col_name, GetType(String))
        Next

        For Each q In tank_list
            Dim r = TankDataTable.NewRow
            r("tag") = q.path
            r("shortname") = q.short_name
            r("tier") = q.tier
            r("nation") = q.nation
            Dim t As String = q.type
            t = t.Replace("heavyTank", "Heavy")
            t = t.Replace("lightTank", "Light")
            t = t.Replace("mediumTank", "Medium")
            t = t.Replace("AT-SPG", "Destoryer")
            t = t.Replace("SPG", "Artillary")
            r("type") = t
            r("id") = q.id
            TankDataTable.Rows.Add(r)
            alltanks.Append(q.nation + ";" + q.tier + ";" + q.path + ";" + q.short_name + ";" + t + vbCrLf)
        Next
        TankDataTable.AcceptChanges()
    End Sub

    ' True only on a fresh install (no TheItemList.xml yet) or when the game folder has changed
    ' since the list was built. The game path the list was built from is saved in My.Settings.
    Public Function vehicle_list_is_stale() As Boolean
        Dim list_path As String = Path.Combine(Application.StartupPath, "resources", "XMLdata", "TheItemList.xml")
        If Not File.Exists(list_path) Then Return True
        ' An existing list with no saved path (settings are per exe location) is kept, not rebuilt.
        If My.Settings.item_list_game_path = "" Then Return False
        Return My.Settings.item_list_game_path <> My.Settings.game_path
    End Function

    ' Call after the item list has been rebuilt, so the next start knows which game it was built for.
    Public Sub save_item_list_game_path()
        My.Settings.item_list_game_path = My.Settings.game_path
        My.Settings.Save()
    End Sub

    ' Description text for a tank tag (empty when the game has none).
    Public Function get_tank_description(ByVal tag As String) As String
        For Each t In tank_list
            If t.path = tag Then Return localize(t.description)
        Next
        Return ""
    End Function

    ' Turns "#nation_vehicles:Key" into the translated text from the game's .mo file.
    ' Falls back to the key itself when there is no translation.
    Public Function localize(ByVal key As String) As String
        If key Is Nothing OrElse key = "" Then Return ""
        If Not key.StartsWith("#") Then Return key
        Dim colon As Integer = key.IndexOf(":"c)
        If colon < 2 Then Return key.TrimStart("#"c)
        Dim domain As String = key.Substring(1, colon - 1)
        Dim msgid As String = key.Substring(colon + 1)
        If Not mo_cache.ContainsKey(domain) Then
            mo_cache(domain) = read_mo(Path.Combine(My.Settings.game_path, "res", "text", "lc_messages", domain & ".mo"))
        End If
        Dim table = mo_cache(domain)
        If table.ContainsKey(msgid) AndAlso table(msgid) <> "" Then Return table(msgid)
        Return msgid
    End Function

    ' Reads a gettext .mo file (little-endian, as shipped with the game).
    Private Function read_mo(ByVal path As String) As Dictionary(Of String, String)
        Dim result As New Dictionary(Of String, String)
        If Not File.Exists(path) Then Return result
        Dim d As Byte() = File.ReadAllBytes(path)
        If d.Length < 28 OrElse BitConverter.ToUInt32(d, 0) <> &H950412DEUI Then Return result
        Dim count As Integer = BitConverter.ToInt32(d, 8)
        Dim orig_off As Integer = BitConverter.ToInt32(d, 12)
        Dim trans_off As Integer = BitConverter.ToInt32(d, 16)
        For i As Integer = 0 To count - 1
            Dim k_len As Integer = BitConverter.ToInt32(d, orig_off + 8 * i)
            Dim k_pos As Integer = BitConverter.ToInt32(d, orig_off + 8 * i + 4)
            Dim v_len As Integer = BitConverter.ToInt32(d, trans_off + 8 * i)
            Dim v_pos As Integer = BitConverter.ToInt32(d, trans_off + 8 * i + 4)
            Dim key As String = decode_mo_text(d, k_pos, k_len)
            If key.Contains(ChrW(4)) Then key = key.Substring(key.IndexOf(ChrW(4)) + 1)
            result(key) = decode_mo_text(d, v_pos, v_len)
        Next
        Return result
    End Function

    Private Function decode_mo_text(ByVal d As Byte(), ByVal pos As Integer, ByVal len As Integer) As String
        Try
            Return New UTF8Encoding(False, True).GetString(d, pos, len)
        Catch ex As Exception
            Return Encoding.GetEncoding(1252).GetString(d, pos, len)
        End Try
    End Function

End Module
