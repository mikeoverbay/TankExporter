Namespace My
    ' The following events are available for MyApplication:
    ' Startup: Raised when the application starts, before the startup form is created.
    ' Shutdown: Raised after all application forms are closed.  This event is not raised if the application terminates abnormally.
    ' UnhandledException: Raised if the application encounters an unhandled exception.
    ' StartupNextInstance: Raised when launching a single-instance application and the application is already active.
    ' NetworkAvailabilityChanged: Raised when the network connection is connected or disconnected.
    Partial Friend Class MyApplication

#If DEBUG Then
        ' Test switches for tools\fbx_tests (Debug builds only; a Release build ignores them).
        '   --dump-fbx <model.fbx> <out.txt> <dll|blender>
        '       Reads the FBX with the chosen backend and writes everything it returned to <out.txt>.
        '   --dump-primitives <model.fbx> <out.txt> <sdk|blender>
        '       Runs the Import Primitives FBX reading step with the FBX SDK or Blender and writes fbxgrp.
        ' Both exit before the main window, OpenGL or the update check start. Errors go to <out.txt>.error.txt.
        Private Sub MyApplication_Startup(sender As Object, e As ApplicationServices.StartupEventArgs) Handles Me.Startup
            Dim a = e.CommandLine
            Dim pi = a.IndexOf("--dump-primitives")
            If pi >= 0 AndAlso pi + 3 < a.Count Then
                Try
                    ReDim fbxgrp(0)
                    If a(pi + 3) = "sdk" Then read_primitives_sdk(a(pi + 1)) Else read_primitives_blender(a(pi + 1))
                    dump_primitive_groups(a(pi + 2))
                Catch ex As Exception
                    IO.File.WriteAllText(a(pi + 2) & ".error.txt", ex.ToString())
                End Try
                e.Cancel = True
                Return
            End If
            Dim i = a.IndexOf("--dump-fbx")
            If i < 0 OrElse i + 3 >= a.Count Then Return
            Dim src As String = a(i + 1), out_path As String = a(i + 2), backend As String = a(i + 3)
            Try
                Dim meshes = If(backend = "dll", read_fbx_meshes_dll(src), read_fbx_meshes_blender(src))
                dump_fbx_meshes(meshes, src, out_path)
            Catch ex As Exception
                IO.File.WriteAllText(out_path & ".error.txt", ex.ToString())
            End Try
            e.Cancel = True
        End Sub
#End If

    End Class
End Namespace
