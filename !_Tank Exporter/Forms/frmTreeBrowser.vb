Imports System.Windows.Forms

' Terrain Editor > Trees...: every World of Tanks tree (.srt) in a folder list with a search box.
' Terrain Editor > Models...: the same window (New(True)) listing the military models of modPropModels.
' Clicking one loads it into the preview on the right (drag to turn it, wheel to zoom).
'
' The preview is drawn with the main 3D view's GL context (modSrtTrees.render_tree_preview), so it
' is rendered from frmMain.update_screen, on the GL side of each frame, whenever preview_dirty is set.
' Built in code, no designer file.
Public Class frmTreeBrowser
    Inherits Form

    Private ReadOnly search As New TextBox
    Private ReadOnly tree As New TreeView
    Private ReadOnly pic As New PictureBox
    Private ReadOnly info As New Label
    Private ReadOnly place_btn As New Button
    Private ReadOnly split As New SplitContainer

    Public selected_path As String = ""
    Public preview_dirty As Boolean
    Private yaw As Single = 0.7!
    Private pitch As Single = 0.2!
    Private zoom As Single = 1.0!
    Private dragging As Boolean
    Private last As Drawing.Point
    Private all_paths As List(Of String)
    Private ReadOnly models As Boolean          ' True: Models... (pillboxes, guns), False: Trees...
    Private ReadOnly noun As String

    Public Sub New(Optional models As Boolean = False)
        Me.models = models
        noun = If(models, "models", "trees")
        Text = If(models, "Models", "Trees")
        Size = New Drawing.Size(980, 640)
        MinimumSize = New Drawing.Size(600, 400)
        StartPosition = FormStartPosition.CenterParent
        ShowInTaskbar = False
        KeyPreview = True

        split.Dock = DockStyle.Fill
        split.FixedPanel = FixedPanel.Panel1
        Controls.Add(split)

        search.Dock = DockStyle.Top
        search.Font = New Drawing.Font("Segoe UI", 10)
        tree.Dock = DockStyle.Fill
        tree.HideSelection = False
        tree.Font = New Drawing.Font("Segoe UI", 9)
        Dim hint As New Label With {.Text = "Search", .Dock = DockStyle.Top, .Height = 18}
        split.Panel1.Controls.Add(tree)
        split.Panel1.Controls.Add(search)
        split.Panel1.Controls.Add(hint)

        pic.Dock = DockStyle.Fill
        pic.BackColor = Drawing.Color.FromArgb(77, 84, 92)
        pic.SizeMode = PictureBoxSizeMode.Normal
        info.Dock = DockStyle.Bottom
        info.Height = 22
        info.TextAlign = Drawing.ContentAlignment.MiddleLeft
        place_btn.Text = "Place"
        place_btn.Enabled = False
        place_btn.Dock = DockStyle.Bottom
        place_btn.Height = 28
        split.Panel2.Controls.Add(pic)
        split.Panel2.Controls.Add(info)
        split.Panel2.Controls.Add(place_btn)

        AddHandler search.TextChanged, Sub() fill_tree(search.Text)
        AddHandler tree.AfterSelect, AddressOf tree_AfterSelect
        AddHandler pic.MouseDown, AddressOf pic_MouseDown
        AddHandler pic.MouseMove, AddressOf pic_MouseMove
        AddHandler pic.MouseUp, Sub() dragging = False
        AddHandler pic.MouseWheel, AddressOf pic_MouseWheel
        AddHandler pic.MouseEnter, Sub() pic.Focus()
        AddHandler pic.Resize, Sub() preview_dirty = True
        AddHandler place_btn.Click, AddressOf place_btn_Click
    End Sub

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        split.SplitterDistance = 300   ' only sticks once the window has its size
        If all_paths Is Nothing Then
            info.Text = "Reading the game packages..."
            Cursor = Cursors.WaitCursor
            Application.DoEvents()
            all_paths = item_paths()
            Cursor = Cursors.Default
            info.Text = all_paths.Count.ToString + " " + noun
            fill_tree("")
        End If
    End Sub

    Private Function item_paths() As List(Of String)
        Return If(models, prop_paths(), srt_paths())
    End Function

    ' Close only hides, so the list and the loaded trees stay
    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If e.CloseReason = CloseReason.UserClosing Then
            e.Cancel = True
            Hide()
        End If
        MyBase.OnFormClosing(e)
    End Sub

    ' Folders under vegetation/ as nested nodes, trees as leaves (Tag = package path)
    Private Sub fill_tree(filter As String)
        If all_paths Is Nothing Then Return
        filter = filter.Trim()
        tree.BeginUpdate()
        tree.Nodes.Clear()
        Dim folders As New Dictionary(Of String, TreeNode)(StringComparer.OrdinalIgnoreCase)
        Dim shown = 0
        For Each p In all_paths
            If filter <> "" AndAlso p.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
            Dim rel = If(models, IO.Path.GetFileName(p), p.Substring("vegetation/".Length))
            Dim parts = rel.Split("/"c)
            Dim parent As TreeNodeCollection = tree.Nodes
            Dim key = ""
            For i = 0 To parts.Length - 2
                key += parts(i) + "/"
                Dim node As TreeNode = Nothing
                If Not folders.TryGetValue(key, node) Then
                    node = parent.Add(parts(i))
                    folders(key) = node
                End If
                parent = node.Nodes
            Next
            Dim leaf = parent.Add(item_name(p))
            leaf.Tag = p
            If p.Equals(selected_path, StringComparison.OrdinalIgnoreCase) Then tree.SelectedNode = leaf
            shown += 1
        Next
        If filter <> "" Then tree.ExpandAll()
        tree.EndUpdate()
        If filter <> "" Then info.Text = shown.ToString + " of " + all_paths.Count.ToString + " " + noun
    End Sub

    ' Shown name: the file name, without the game's hd_mle_ prefix for models
    Public Shared Function item_name(p As String) As String
        Dim n = IO.Path.GetFileNameWithoutExtension(p)
        If n.StartsWith("hd_mle_", StringComparison.OrdinalIgnoreCase) Then n = n.Substring(7)
        Return n
    End Function

    Private Sub tree_AfterSelect(sender As Object, e As TreeViewEventArgs)
        Dim p = TryCast(e.Node.Tag, String)
        If String.IsNullOrEmpty(p) Then Return
        selected_path = p
        info.Text = "Loading " + e.Node.Text + "..."
        preview_dirty = True
    End Sub

    Private Sub pic_MouseDown(sender As Object, e As MouseEventArgs)
        dragging = True
        last = e.Location
    End Sub

    Private Sub pic_MouseMove(sender As Object, e As MouseEventArgs)
        If Not dragging Then Return
        yaw -= (e.X - last.X) * 0.01!
        pitch = Math.Max(-1.2!, Math.Min(1.4!, pitch + (e.Y - last.Y) * 0.01!))
        last = e.Location
        preview_dirty = True
    End Sub

    Private Sub pic_MouseWheel(sender As Object, e As MouseEventArgs)
        zoom = Math.Max(0.3!, Math.Min(8.0!, zoom * If(e.Delta > 0, 1.15!, 1 / 1.15!)))
        preview_dirty = True
    End Sub

    ' Select a tree by its package path (also used by the Debug test switch --tree-browser=)
    Public Sub select_tree(path As String)
        If all_paths Is Nothing Then all_paths = item_paths() : fill_tree("")
        selected_path = path
        search.Text = item_name(path)
        preview_dirty = True
    End Sub

    ' Place: the next left click on the ground in the 3D view drops one of the selected tree (click again to cancel).
    Private Sub place_btn_Click(sender As Object, e As EventArgs)
        If tree_place_path <> "" Then
            tree_place_path = ""
        ElseIf selected_path <> "" Then
            tree_place_path = selected_path
            frmMain.Activate()
            frmMain.pb1.Focus()
        End If
        place_mode_changed()
    End Sub

    Public Sub place_mode_changed()
        If tree_place_path <> "" AndAlso tree_place_path.EndsWith(".model", StringComparison.OrdinalIgnoreCase) = models Then
            place_btn.Text = "Click the ground to place " + item_name(tree_place_path) +
                             " (Esc or click here to cancel)"
            place_btn.BackColor = Drawing.Color.FromArgb(150, 210, 150)
        Else
            place_btn.Text = "Place"
            place_btn.BackColor = Drawing.SystemColors.Control
        End If
    End Sub

    ' Called by frmMain.update_screen each frame while this window is visible.
    Public Sub update_preview()
        If Not preview_dirty OrElse selected_path = "" Then Return
        preview_dirty = False
        If models Then
            update_model_preview()
            Return
        End If
        Dim m = get_srt_model(selected_path)
        Dim name = IO.Path.GetFileNameWithoutExtension(selected_path)
        place_btn.Enabled = m.Ok
        If Not m.Ok Then
            info.Text = name + ": " + m.Message
            Dim old0 = pic.Image
            pic.Image = Nothing
            If old0 IsNot Nothing Then old0.Dispose()
            Return
        End If
        Dim bmp = render_tree_preview(m, pic.ClientSize.Width, pic.ClientSize.Height, yaw, pitch, zoom)
        Dim old = pic.Image
        pic.Image = bmp
        If old IsNot Nothing Then old.Dispose()
        info.Text = String.Format("{0}   {1:N0} triangles   {2:0.0} x {3:0.0} m, {4:0.0} m tall",
                                  name, m.Triangles, m.BoundsMax(0) - m.BoundsMin(0),
                                  m.BoundsMax(2) - m.BoundsMin(2), m.BoundsMax(1) - m.BoundsMin(1))
    End Sub

    Private Sub update_model_preview()
        Dim m = get_prop_model(selected_path)
        Dim name = item_name(selected_path)
        place_btn.Enabled = m.Ok
        Dim bmp = If(m.Ok, render_prop_preview(m, pic.ClientSize.Width, pic.ClientSize.Height, yaw, pitch, zoom), Nothing)
        Dim old = pic.Image
        pic.Image = bmp
        If old IsNot Nothing Then old.Dispose()
        If Not m.Ok Then
            info.Text = name + ": " + m.Message
        Else
            info.Text = String.Format("{0}   {1:0.0} x {2:0.0} m, {3:0.0} m tall", name,
                                      m.BoundsMax(0) - m.BoundsMin(0), m.BoundsMax(2) - m.BoundsMin(2), m.BoundsMax(1) - m.BoundsMin(1))
        End If
    End Sub
End Class
