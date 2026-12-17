Imports System.Diagnostics

Public Class frmBlenderSetup
    Inherits Form

    Private ReadOnly message_label As New Label()
    Private ReadOnly download_button As New Button()
    Private ReadOnly browse_button As New Button()
    Private ReadOnly opt_out_button As New Button()
    Private ReadOnly confirm_opt_out_button As New Button()
    Private ReadOnly back_button As New Button()

    Private Const INSTALL_TEXT As String = "Blender is needed to import and export tank models. Tank Exporter could not find Blender on this computer. Click Download Blender and get the newest Blender 4.2 LTS Windows installer (blender-4.2.xx-windows-x64.msi, not the .msix or Microsoft Store version), install it in its default folder, then restart Tank Exporter." & vbCrLf & vbCrLf & "Already installed somewhere else (Steam, a portable folder, another drive)? Click Browse and pick blender.exe."
    Private Const OPT_OUT_TEXT As String = "If you opt out, you will lose the ability to import and export any files. Tank Exporter cannot import or export tanks until Blender is installed."

    Public Sub New()
        Text = "Blender Required"
        FormBorderStyle = FormBorderStyle.FixedDialog
        StartPosition = FormStartPosition.CenterParent
        MaximizeBox = False
        MinimizeBox = False
        ShowInTaskbar = False
        ClientSize = New Size(460, 230)
        Font = New Font("Segoe UI", 9.0!)

        message_label.SetBounds(16, 16, 428, 150)
        message_label.Text = INSTALL_TEXT

        download_button.SetBounds(16, 180, 132, 32)
        download_button.Text = "Download Blender"
        AddHandler download_button.Click, AddressOf download_click

        browse_button.SetBounds(164, 180, 132, 32)
        browse_button.Text = "Browse..."
        AddHandler browse_button.Click, AddressOf browse_click

        opt_out_button.SetBounds(312, 180, 132, 32)
        opt_out_button.Text = "Opt out"
        AddHandler opt_out_button.Click, AddressOf opt_out_click

        confirm_opt_out_button.SetBounds(16, 180, 180, 32)
        confirm_opt_out_button.Text = "Confirm opt-out"
        confirm_opt_out_button.Visible = False
        AddHandler confirm_opt_out_button.Click, AddressOf confirm_opt_out_click

        back_button.SetBounds(264, 180, 180, 32)
        back_button.Text = "Back"
        back_button.Visible = False
        AddHandler back_button.Click, AddressOf back_click

        Controls.AddRange({message_label, download_button, browse_button, opt_out_button, confirm_opt_out_button, back_button})
    End Sub

    ' Blender installed somewhere we don't look (Steam, portable zip, another drive).
    ' Cancel = the picked path is remembered; OK is reserved for opting out.
    Private Sub browse_click(sender As Object, e As EventArgs)
        If BrowseForBlender(Me) IsNot Nothing Then
            DialogResult = DialogResult.Cancel
            Close()
        End If
    End Sub

    Private Sub download_click(sender As Object, e As EventArgs)
        Process.Start(New ProcessStartInfo(BLENDER_DOWNLOAD_URL) With {.UseShellExecute = True})
    End Sub

    Private Sub opt_out_click(sender As Object, e As EventArgs)
        message_label.Text = OPT_OUT_TEXT
        download_button.Visible = False
        opt_out_button.Visible = False
        confirm_opt_out_button.Visible = True
        back_button.Visible = True
    End Sub

    Private Sub back_click(sender As Object, e As EventArgs)
        message_label.Text = INSTALL_TEXT
        confirm_opt_out_button.Visible = False
        back_button.Visible = False
        download_button.Visible = True
        opt_out_button.Visible = True
    End Sub

    Private Sub confirm_opt_out_click(sender As Object, e As EventArgs)
        DialogResult = DialogResult.OK
        Close()
    End Sub
End Class
