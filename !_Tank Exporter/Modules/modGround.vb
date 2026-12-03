Imports Tao.OpenGl

' The ground under the tank. Built by the shared code in Ground\ (also used by Ground Editor):
'   GroundScene  - shape (trenches, craters, ruts) and layer weights, at real scale in metres
'   GroundTiles  - finds World of Tanks terrain tiles in the shared_content packages
'   GroundRenderer - textures and display lists
' The scene settings come from the file Ground Editor saves (GroundSettings.DefaultPath), or defaults.
' If the tiles can't be read (no game path, packages changed) the old terrain.te mesh is used instead.
Module modGround
    Public GROUND_LOADED As Boolean = False
    Public ground_scene As GroundScene
    Public ground_renderer As GroundRenderer
    Public Const GROUND_FIRST_UNIT As Integer = 5   ' layer textures on units 5..16 (1, 3, 4 are shadow, gradient, noise)

    ' Builds the ground and puts its geometry in terrain_modelId for the shadow passes.
    ' On failure the previous ground (or the old terrain) stays as it was.
    Public Function load_ground() As Boolean
        Try
            Dim t As New Stopwatch
            t.Start()
            Dim settings = GroundSettings.LoadOrDefault(GroundSettings.DefaultPath())
            Dim renderer As New GroundRenderer
            Dim msg As String
            Using tiles As New GroundTiles(IO.Path.Combine(My.Settings.game_path, "res", "packages"))
                msg = renderer.LoadTextures(tiles, settings)
            End Using
            If msg <> "" Then
                frmMain.update_log("Ground: " + msg)
                renderer.DeleteTextures()
                Return False
            End If
            Dim scene As New GroundScene(settings)
            scene.LoadOldTerrain(IO.Path.Combine(Application.StartupPath, "resources\models\terrain.te"))
            renderer.BuildLists(scene.Build())
            If ground_renderer IsNot Nothing Then
                ground_renderer.DeleteLists()
                ground_renderer.DeleteTextures()
            End If
            If terrain_modelId > 0 Then Gl.glDeleteLists(terrain_modelId, 1)
            terrain_modelId = renderer.TakeShadowList()
            ground_renderer = renderer
            ground_scene = scene
            GROUND_LOADED = True
            frmMain.update_log("Ground: built from game terrain tiles in " & t.ElapsedMilliseconds & " ms")
        Catch ex As Exception
            frmMain.update_log("Ground: failed. " + ex.Message)
            Return False
        End Try
        Return GROUND_LOADED
    End Function

    ' Height of the ground at a point in metres, trenches and craters included (0 if no ground is loaded).
    ' Used to stand things (trees, props) on the ground.
    Public Function ground_height(x As Single, z As Single) As Single
        If Not GROUND_LOADED OrElse ground_scene Is Nothing Then Return 0.0!
        Dim w(GroundSettings.LAYER_COUNT - 1) As Single
        Return ground_scene.Evaluate(x, z, w)
    End Function

    ' False inside a trench, crater, spoil bank or rut (places where nothing should stand).
    Public Function ground_is_open(x As Single, z As Single) As Boolean
        If Not GROUND_LOADED OrElse ground_scene Is Nothing Then Return True
        Dim w(GroundSettings.LAYER_COUNT - 1) As Single
        ground_scene.Evaluate(x, z, w)
        Return w(2) + w(3) + w(4) < 0.3!   ' churned soil + mud + scorched
    End Function

    ' Decals were laid out on the old terrain: they keep their X/Z and height above the ground.
    Public Function decal_ground_shift(x As Single, z As Single) As Single
        If Not GROUND_LOADED OrElse ground_scene Is Nothing Then Return 0.0!
        Return ground_scene.DecalShift(x, z)
    End Function

    '==================================================================================================
    ' Ground Editor (its own exe next to this one). When it closes, the ground is rebuilt from what it saved.
    '==================================================================================================
    Public Sub open_ground_editor()
        Dim exe = IO.Path.Combine(Application.StartupPath, "GroundEditor.exe")
        If Not IO.File.Exists(exe) Then
            MsgBox("GroundEditor.exe is not installed next to Tank Exporter.", MsgBoxStyle.Exclamation, "Ground Editor")
            Return
        End If
        Dim p As New Process
        p.StartInfo.FileName = exe
        p.StartInfo.Arguments = "--game """ + My.Settings.game_path.TrimEnd("\"c) + """"
        p.StartInfo.WorkingDirectory = Application.StartupPath
        p.EnableRaisingEvents = True
        AddHandler p.Exited, Sub() frmMain.BeginInvoke(New MethodInvoker(AddressOf reload_ground))
        p.Start()
    End Sub

    Private Sub reload_ground()
        Tao.Platform.Windows.Wgl.wglMakeCurrent(pb1_hDC, pb1_hRC)   ' all GL contexts share lists and textures
        If Not load_ground() Then
            frmMain.update_log("Ground: reload failed, keeping the previous ground.")
        End If
    End Sub
End Module
