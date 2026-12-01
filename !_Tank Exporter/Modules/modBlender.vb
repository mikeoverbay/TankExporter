Imports System.IO

Module modBlender
    Public Const BLENDER_DOWNLOAD_URL As String = "https://www.blender.org/download/"

    Public Function FindBlender() As String
        Const blender_root As String = "C:\Program Files\Blender Foundation"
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
End Module
