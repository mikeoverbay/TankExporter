Imports System.IO
Imports Microsoft.Win32

Module modBlender
    ' Blender 4.2 LTS is the tested version. This is Blender's own release folder for 4.2: the user picks the
    ' newest blender-4.2.x-windows-x64.msi (4.2.23 on 2026-12-17). Not the .msix / Microsoft Store copy:
    ' Windows won't let another program run its blender.exe.
    Public Const BLENDER_DOWNLOAD_URL As String = "https://download.blender.org/release/Blender4.2/"

    ' A blender.exe the user picked with Browse (Steam, portable zip, another drive ...).
    ' Kept in the registry, next to the installer's key, so it survives a new version.
    Private Const REG_KEY As String = "Software\Coffee_\Tank Exporter"
    Private Const REG_VALUE As String = "blender_path"

    ' The picked blender.exe if it still exists, else the newest Program Files\Blender Foundation\Blender X.Y.
    Public Function FindBlender() As String
        Dim saved = saved_blender_path()
        If saved <> "" AndAlso File.Exists(saved) Then Return saved

        Dim blender_root As String = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation")
        If Not Directory.Exists(blender_root) Then Return Nothing

        Dim best_exe As String = Nothing
        Dim best_version As Version = Nothing
        For Each install_dir In Directory.GetDirectories(blender_root, "Blender *")
            Dim exe As String = Path.Combine(install_dir, "blender.exe")
            Dim ver As Version = Nothing
            Dim version_text As String = Path.GetFileName(install_dir).Substring("Blender ".Length)
            If File.Exists(exe) AndAlso Version.TryParse(version_text, ver) Then
                If best_version Is Nothing OrElse ver > best_version Then
                    best_version = ver
                    best_exe = exe
                End If
            End If
        Next
        Return best_exe
    End Function

    ' Lets the user pick blender.exe and remembers it. Returns the path, or Nothing on Cancel.
    Public Function BrowseForBlender(owner As IWin32Window) As String
        Using dlg As New OpenFileDialog()
            dlg.Title = "Find blender.exe"
            dlg.Filter = "Blender (blender.exe)|blender.exe|Programs (*.exe)|*.exe"
            dlg.CheckFileExists = True
            Dim current = FindBlender()
            If current IsNot Nothing Then dlg.InitialDirectory = Path.GetDirectoryName(current)
            If dlg.ShowDialog(owner) <> DialogResult.OK Then Return Nothing
            If Not String.Equals(Path.GetFileName(dlg.FileName), "blender.exe", StringComparison.OrdinalIgnoreCase) Then
                MessageBox.Show(owner, "Please pick blender.exe in the Blender folder.", "Find Blender",
                                MessageBoxButtons.OK, MessageBoxIcon.Information)
                Return Nothing
            End If
            Try
                Using k = Registry.CurrentUser.CreateSubKey(REG_KEY)
                    k.SetValue(REG_VALUE, dlg.FileName)
                End Using
            Catch
                ' Not saved: it still works for this run only if the caller uses the return value.
            End Try
            Return dlg.FileName
        End Using
    End Function

    Private Function saved_blender_path() As String
        Try
            Using k = Registry.CurrentUser.OpenSubKey(REG_KEY)
                If k Is Nothing Then Return ""
                Return CStr(k.GetValue(REG_VALUE, ""))
            End Using
        Catch
            Return ""
        End Try
    End Function
End Module
