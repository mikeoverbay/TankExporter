Imports System.IO
Imports System.Xml.Serialization

' Shared by Tank Exporter and Ground Editor (linked into both projects). No OpenGL in this file.
'
' The war-zone ground under the tank: our own shape at real scale (metres; a tank is ~7 m long),
' painted with World of Tanks terrain tiles (maps/landscape/00_AllTerrain3_tiles/<name>_AM/_NM.dds).
' Shape: flat where the tank stands, gentle rolling ground, low hills at the rim, two zig-zag infantry
' trench lines joined by a communication trench, an anti-tank ditch, shell craters and track ruts.
' Trench sizes follow WWII field works: infantry trench ~1.6 m wide at the top, 1.7 m deep, zig-zag;
' anti-tank ditch ~3.6 m wide, 2 m deep.

' One painted layer. Role decides where the generator puts it (see GroundScene.Evaluate).
Public Class GroundLayer
    Public Role As String = ""
    Public Tile As String = ""          ' tile base name, e.g. "Grass_Lawn_Dry_01" (+ _AM.dds / _NM.dds)
    Public TileMetres As Single = 3.0!  ' the texture repeats every this many metres (WoT: 3-4 m)
    Public RotationDeg As Single = 0.0! ' rotation of the projection, so layers don't line up

    Public Sub New()
    End Sub
    Public Sub New(role As String, tile As String, metres As Single, rot As Single)
        Me.Role = role : Me.Tile = tile : Me.TileMetres = metres : Me.RotationDeg = rot
    End Sub
End Class

Public Class GroundSettings
    Public Const LAYER_COUNT As Integer = 6
    Public Shared ReadOnly RoleNames() As String = {
        "Base ground", "Patches", "Churned soil", "Mud (trench and crater floors)", "Scorched (fresh craters)", "Burned grass"}

    Public Layers As New List(Of GroundLayer)
    Public Seed As Integer = 1943
    Public FlatRadius As Single = 9.0!      ' flat, undamaged ground under the tank
    Public Trenches As Boolean = True
    Public AntiTankDitch As Boolean = True
    Public CraterCount As Integer = 150
    Public Ruts As Boolean = True
    Public Hills As Single = 1.0!           ' 0 = flat field, 1 = rolling ground and rim hills
    Public SunAzimuthDeg As Single = 35.0!  ' editor preview only
    Public SunElevationDeg As Single = 38.0!

    Public Shared Function Defaults() As GroundSettings
        Dim s As New GroundSettings
        s.Layers.Add(New GroundLayer(RoleNames(0), "Grass_Lawn_Dry_01", 3.0!, 0.0!))
        s.Layers.Add(New GroundLayer(RoleNames(1), "Grass_Lawn_Dry_22", 3.0!, 35.0!))
        s.Layers.Add(New GroundLayer(RoleNames(2), "Soil_Damaged_Big_01", 4.0!, 67.0!))
        s.Layers.Add(New GroundLayer(RoleNames(3), "Mud_Soil_02", 3.0!, 20.0!))
        s.Layers.Add(New GroundLayer(RoleNames(4), "Soil_Damaged_Burned_01", 3.0!, 110.0!))
        s.Layers.Add(New GroundLayer(RoleNames(5), "Burned_Grass_02", 3.0!, 150.0!))
        Return s
    End Function

    ' The scene file both programs use. In the user's AppData, because Program Files is read-only.
    Public Shared Function DefaultPath() As String
        Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "Coffee_", "Tank Exporter", "ground_scene.xml")
    End Function

    Public Shared Function LoadOrDefault(file As String) As GroundSettings
        Try
            If IO.File.Exists(file) Then
                Using fs As New FileStream(file, FileMode.Open, FileAccess.Read)
                    Dim s = CType(New XmlSerializer(GetType(GroundSettings)).Deserialize(fs), GroundSettings)
                    If s IsNot Nothing AndAlso s.Layers.Count = LAYER_COUNT Then Return s
                End Using
            End If
        Catch
        End Try
        Return Defaults()
    End Function

    Public Sub Save(file As String)
        Directory.CreateDirectory(Path.GetDirectoryName(file))
        Using fs As New FileStream(file, FileMode.Create, FileAccess.Write)
            Dim x As New XmlSerializer(GetType(GroundSettings))
            x.Serialize(fs, Me)
        End Using
    End Sub
End Class

' Mesh produced by GroundScene.Build: a grid that is fine near the tank and coarser at the rim.
Public Class GroundMesh
    Public N As Integer                 ' cells per side
    Public Positions() As Single        ' xyz per vertex
    Public Normals() As Single          ' xyz per vertex
    Public Weights0() As Single         ' layers 0..3 per vertex
    Public Weights1() As Single         ' layers 4..5 per vertex
    Public Indices() As Integer         ' triangles, counter-clockwise seen from above
    Public ReadOnly Property VertexCount As Integer
        Get
            Return (N + 1) * (N + 1)
        End Get
    End Property
End Class

Public Class GroundScene
    Public Const SIZE As Single = 300.0!
    Public Const HALF As Single = 150.0!
    Private Const CELLS As Integer = 448     ' ~0.3 m between points at the tank, ~1.3 m at the rim
    Private Const WARP As Single = 0.45!

    Public ReadOnly Settings As GroundSettings

    Private Class Trench
        Public Xs As New List(Of Single), Zs As New List(Of Single)
        Public TopHalf, FloorHalf, Depth, SpoilBand, SpoilHeight As Single
        Public MinX, MaxX, MinZ, MaxZ As Single
    End Class
    Private Structure Crater
        Public X, Z, R As Single
        Public Fresh As Boolean
    End Structure

    Private trenches As New List(Of Trench)
    Private craters As New List(Of Crater)
    Private crater_cells As Dictionary(Of Integer, List(Of Integer))
    Private Const CRATER_CELL As Single = 10.0!

    Public Sub New(settings As GroundSettings)
        Me.Settings = settings
        make_features()
    End Sub

    '==============================================================================================
    ' Features
    '==============================================================================================
    Private Sub make_features()
        Dim rnd As New Random(Settings.Seed)
        trenches.Clear()
        craters.Clear()
        If Settings.Trenches Then
            ' front line in front of the tank, support line behind it, communication trench between them
            trenches.Add(zigzag_trench(-170.0!, 170.0!, 26.0!, 7.5!, 2.2!, 3.0!, 37.0!, 0.8!, 0.4!, 1.7!, 2.6!, 0.45!))
            trenches.Add(zigzag_trench(-170.0!, 170.0!, -38.0!, 9.0!, 2.0!, 4.0!, 51.0!, 0.8!, 0.4!, 1.7!, 2.6!, 0.45!))
            Dim c As New Trench With {.TopHalf = 0.7!, .FloorHalf = 0.35!, .Depth = 1.6!, .SpoilBand = 2.2!, .SpoilHeight = 0.35!}
            For i = 0 To 12
                Dim z = -38.0! + i * (64.0! / 12)
                c.Xs.Add(-26.0! + CSng(Math.Sin(i * 1.3) * 2.5) + i * 0.6!)
                c.Zs.Add(z)
            Next
            finish_trench(c)
            trenches.Add(c)
        End If
        If Settings.AntiTankDitch Then
            trenches.Add(zigzag_trench(-175.0!, 175.0!, 64.0!, 22.0!, 6.0!, 0.0!, 1.0!, 1.8!, 0.5!, 2.0!, 4.0!, 0.7!))
        End If

        ' Craters: mostly small, a few big ones, more of them in no-man's land in front of the line.
        Dim tries = 0
        While craters.Count < Settings.CraterCount AndAlso tries < Settings.CraterCount * 50
            tries += 1
            Dim x = CSng(rnd.NextDouble() * 280.0 - 140.0)
            Dim z = CSng(rnd.NextDouble() * 280.0 - 140.0)
            Dim r = CSng(Math.Sqrt(x * x + z * z))
            Dim u = CSng(rnd.NextDouble())
            Dim radius = If(rnd.NextDouble() < 0.06, 4.5! + 2.5! * u, 0.9! + 3.0! * u * u)
            If r < Settings.FlatRadius + radius * 1.8! + 2.0! Then Continue While
            If r > 145.0! Then Continue While
            Dim keep = If(z > 26.0! AndAlso z < 64.0!, 1.0, If(z > -38.0! AndAlso z < 26.0!, 0.45, 0.3))
            If rnd.NextDouble() > keep Then Continue While
            craters.Add(New Crater With {.X = x, .Z = z, .R = radius, .Fresh = rnd.NextDouble() < 0.4})
        End While
        crater_cells = New Dictionary(Of Integer, List(Of Integer))
        For i = 0 To craters.Count - 1
            Dim c = craters(i)
            Dim reach = c.R * 2.6!
            For cx = CInt(Math.Floor((c.X - reach) / CRATER_CELL)) To CInt(Math.Floor((c.X + reach) / CRATER_CELL))
                For cz = CInt(Math.Floor((c.Z - reach) / CRATER_CELL)) To CInt(Math.Floor((c.Z + reach) / CRATER_CELL))
                    Dim key = cx * 1000 + cz
                    If Not crater_cells.ContainsKey(key) Then crater_cells(key) = New List(Of Integer)
                    crater_cells(key).Add(i)
                Next
            Next
        Next
    End Sub

    Private Function zigzag_trench(x0 As Single, x1 As Single, z0 As Single, stp As Single, amp As Single,
                                   wobble As Single, wobble_len As Single, top As Single, floor As Single,
                                   depth As Single, band As Single, spoil As Single) As Trench
        Dim t As New Trench With {.TopHalf = top, .FloorHalf = floor, .Depth = depth, .SpoilBand = band, .SpoilHeight = spoil}
        Dim k = 0
        Dim x = x0
        While x <= x1
            t.Xs.Add(x)
            t.Zs.Add(z0 + If(k Mod 2 = 0, amp, -amp) + wobble * CSng(Math.Sin(x / wobble_len)))
            x += stp
            k += 1
        End While
        finish_trench(t)
        Return t
    End Function

    Private Sub finish_trench(t As Trench)
        Dim reach = t.TopHalf + t.SpoilBand + 1.0!
        t.MinX = t.Xs.Min() - reach : t.MaxX = t.Xs.Max() + reach
        t.MinZ = t.Zs.Min() - reach : t.MaxZ = t.Zs.Max() + reach
    End Sub

    '==============================================================================================
    ' Height and layer weights at a point
    '==============================================================================================
    ' Ground without trenches/craters/ruts. Decals that were laid out on the old terrain follow this.
    Public Function BaseHeight(x As Single, z As Single) As Single
        Dim r = CSng(Math.Sqrt(x * x + z * z))
        Dim rolling = (fbm(x / 60.0!, z / 60.0!, 3, 7) - 0.5!) * 5.0!
        Dim near = smoothstep(Settings.FlatRadius, Settings.FlatRadius + 30.0!, r)
        Dim rim = smoothstep(60.0!, 150.0!, r) * (5.0! + 10.0! * value_noise(x / 80.0!, z / 80.0!, 3))
        Return (near * rolling + rim) * Settings.Hills
    End Function

    ' Full height; w(0..5) receives the layer weights (sum 1).
    Public Function Evaluate(x As Single, z As Single, w() As Single) As Single
        Dim r = CSng(Math.Sqrt(x * x + z * z))
        Dim h = BaseHeight(x, z)
        Dim churn = 0.0!, mud = 0.0!, scorch = 0.0!, burned = 0.0!

        ' trenches
        For Each t In trenches
            If x < t.MinX OrElse x > t.MaxX OrElse z < t.MinZ OrElse z > t.MaxZ Then Continue For
            Dim d = polyline_distance(t, x, z)
            If d >= t.TopHalf + t.SpoilBand Then Continue For
            If d < t.TopHalf Then
                h -= t.Depth * (1.0! - smoothstep(t.FloorHalf, t.TopHalf, d))
                mud = Math.Max(mud, 1.0!)
            Else
                Dim s = (d - t.TopHalf) / t.SpoilBand
                h += t.SpoilHeight * CSng(Math.Sin(Math.PI * s)) * (1.0! - s * 0.3!)
                churn = Math.Max(churn, 1.0! - smoothstep(0.55!, 1.0!, s))
            End If
        Next

        ' craters
        Dim cell_list As List(Of Integer) = Nothing
        Dim key = CInt(Math.Floor(x / CRATER_CELL)) * 1000 + CInt(Math.Floor(z / CRATER_CELL))
        If crater_cells IsNot Nothing AndAlso crater_cells.TryGetValue(key, cell_list) Then
            For Each i In cell_list
                Dim c = craters(i)
                Dim dx = x - c.X, dz = z - c.Z
                Dim t = CSng(Math.Sqrt(dx * dx + dz * dz)) / c.R
                If t > 2.6! Then Continue For
                Dim depth = c.R * 0.45!
                If t < 1.0! Then h -= depth * (1.0! - t * t)
                h += c.R * 0.12! * CSng(Math.Exp(-((t - 1.05!) / 0.3!) ^ 2))
                If t < 0.85! Then mud = Math.Max(mud, 1.0! - smoothstep(0.6!, 0.85!, t))
                churn = Math.Max(churn, 1.0! - smoothstep(1.3!, 1.8!, t))
                If c.Fresh Then
                    scorch = Math.Max(scorch, 1.0! - smoothstep(0.75!, 1.35!, t + (value_noise(x * 0.9!, z * 0.9!, 61) - 0.5!) * 0.5!))
                    burned = Math.Max(burned, 1.0! - smoothstep(1.6!, 2.5!, t + (value_noise(x * 0.5!, z * 0.5!, 67) - 0.5!) * 0.8!))
                End If
            Next
        End If

        ' track ruts: two tanks drove across the field
        If Settings.Ruts Then
            Dim fade = smoothstep(Settings.FlatRadius - 2.0!, Settings.FlatRadius + 4.0!, r)
            For p = 0 To 1
                Dim ax As Single, az As Single
                If p = 0 Then
                    ax = x - (5.0! * CSng(Math.Sin(z / 31.0!)) - 2.0!) : az = z
                Else
                    Dim c = CSng(Math.Cos(0.7)), s = CSng(Math.Sin(0.7))
                    Dim rx = c * x - s * z, rz = s * x + c * z
                    ax = rx - (30.0! + 6.0! * CSng(Math.Sin(rz / 45.0!))) : az = rz
                End If
                Dim o = Math.Abs(ax)
                If o < 2.6! Then
                    Dim g = Math.Abs(o - 1.6!)   ' each track 1.6 m from the middle
                    If g < 0.55! Then h -= 0.09! * (1.0! - smoothstep(0.15!, 0.55!, g)) * fade
                    churn = Math.Max(churn, (1.0! - smoothstep(1.9!, 2.6!, o)) * 0.9! * fade)
                End If
            Next
        End If

        ' worn soil where the tank stands
        churn = Math.Max(churn, 1.0! - smoothstep(4.0!, 7.5!, r + (value_noise(x / 3.0!, z / 3.0!, 23) - 0.5!) * 4.0!))

        ' layer weights, top priority first
        Dim patches = smoothstep(0.45!, 0.7!, fbm(x / 22.0!, z / 22.0!, 2, 11))
        Dim rest = 1.0!
        w(3) = mud * rest : rest -= w(3)
        w(4) = scorch * rest : rest -= w(4)
        w(2) = churn * rest : rest -= w(2)
        w(5) = burned * 0.85! * rest : rest -= w(5)
        w(1) = patches * rest : rest -= w(1)
        w(0) = rest
        Return h
    End Function

    Private Function polyline_distance(t As Trench, x As Single, z As Single) As Single
        Dim best = Single.MaxValue
        Dim reach = t.TopHalf + t.SpoilBand
        For i = 0 To t.Xs.Count - 2
            Dim ax = t.Xs(i), az = t.Zs(i), bx = t.Xs(i + 1), bz = t.Zs(i + 1)
            If x < Math.Min(ax, bx) - reach OrElse x > Math.Max(ax, bx) + reach Then Continue For
            If z < Math.Min(az, bz) - reach OrElse z > Math.Max(az, bz) + reach Then Continue For
            Dim vx = bx - ax, vz = bz - az
            Dim l2 = vx * vx + vz * vz
            Dim u = If(l2 > 0, ((x - ax) * vx + (z - az) * vz) / l2, 0.0!)
            u = Math.Min(Math.Max(u, 0.0!), 1.0!)
            Dim px = ax + u * vx - x, pz = az + u * vz - z
            Dim d = CSng(Math.Sqrt(px * px + pz * pz))
            If d < best Then best = d
        Next
        Return best
    End Function

    '==============================================================================================
    ' Mesh
    '==============================================================================================
    ' Grid coordinate of line i: fine spacing near the tank, coarser toward the rim.
    Public Shared Function GridCoord(i As Integer, n As Integer) As Single
        Dim u = 2.0! * i / n - 1.0!
        Return HALF * (WARP * u + (1.0! - WARP) * u * u * u)
    End Function

    Public Function Build() As GroundMesh
        Dim n = CELLS
        Dim m As New GroundMesh With {.N = n}
        Dim nv = (n + 1) * (n + 1)
        Dim cs(n) As Single
        For i = 0 To n
            cs(i) = GridCoord(i, n)
        Next
        Dim hs(n, n) As Single
        ReDim m.Positions(nv * 3 - 1), m.Normals(nv * 3 - 1), m.Weights0(nv * 4 - 1), m.Weights1(nv * 2 - 1)
        Dim w(5) As Single
        For i = 0 To n
            For j = 0 To n
                Dim v = i * (n + 1) + j
                Dim hgt = Evaluate(cs(i), cs(j), w)
                hs(i, j) = hgt
                m.Positions(v * 3) = cs(i) : m.Positions(v * 3 + 1) = hgt : m.Positions(v * 3 + 2) = cs(j)
                m.Weights0(v * 4) = w(0) : m.Weights0(v * 4 + 1) = w(1) : m.Weights0(v * 4 + 2) = w(2) : m.Weights0(v * 4 + 3) = w(3)
                m.Weights1(v * 2) = w(4) : m.Weights1(v * 2 + 1) = w(5)
            Next
        Next
        For i = 0 To n
            For j = 0 To n
                Dim i0 = Math.Max(i - 1, 0), i1 = Math.Min(i + 1, n)
                Dim j0 = Math.Max(j - 1, 0), j1 = Math.Min(j + 1, n)
                Dim dx = (hs(i1, j) - hs(i0, j)) / (cs(i1) - cs(i0))
                Dim dz = (hs(i, j1) - hs(i, j0)) / (cs(j1) - cs(j0))
                Dim l = CSng(Math.Sqrt(dx * dx + 1.0! + dz * dz))
                Dim v = i * (n + 1) + j
                m.Normals(v * 3) = -dx / l : m.Normals(v * 3 + 1) = 1.0! / l : m.Normals(v * 3 + 2) = -dz / l
            Next
        Next
        ' (i,j) (i,j+1) (i+1,j)  and  (i+1,j) (i,j+1) (i+1,j+1): counter-clockwise seen from above
        ReDim m.Indices(n * n * 6 - 1)
        Dim k = 0
        For i = 0 To n - 1
            For j = 0 To n - 1
                Dim a = i * (n + 1) + j, b = a + 1, c = a + (n + 1), d = c + 1
                m.Indices(k) = a : m.Indices(k + 1) = b : m.Indices(k + 2) = c
                m.Indices(k + 3) = c : m.Indices(k + 4) = b : m.Indices(k + 5) = d
                k += 6
            Next
        Next
        Return m
    End Function

    '==============================================================================================
    ' Decals in Tank Exporter were laid out on the old terrain.te heights. They keep their X/Z and
    ' height above the ground: shift = BaseHeight(new) - old height at that spot.
    '==============================================================================================
    Private old_heights(,) As Single
    Private Const OLD_STEP As Single = 2.0!
    Private Const OLD_HALF As Single = 154.0!

    Public Function DecalShift(x As Single, z As Single) As Single
        Return BaseHeight(x, z) - old_height(x, z)
    End Function

    Private Function old_height(x As Single, z As Single) As Single
        If old_heights Is Nothing Then Return 0.0!
        Dim gx = (x + OLD_HALF) / OLD_STEP, gz = (z + OLD_HALF) / OLD_STEP
        Dim m = old_heights.GetLength(0) - 1
        If gx < 0 OrElse gz < 0 OrElse gx >= m OrElse gz >= m Then Return 0.0!
        Dim i = CInt(Math.Floor(gx)), j = CInt(Math.Floor(gz))
        Dim fx = gx - i, fz = gz - j
        Dim a = old_heights(i, j) * (1 - fx) + old_heights(i + 1, j) * fx
        Dim b = old_heights(i, j + 1) * (1 - fx) + old_heights(i + 1, j + 1) * fx
        Return a * (1 - fz) + b * fz
    End Function

    ' Rasterises the up-facing triangles of terrain.te (normal xyz, uv, position xyz per vertex).
    Public Sub LoadOldTerrain(file As String)
        old_heights = Nothing
        If Not IO.File.Exists(file) Then Return
        Dim data = IO.File.ReadAllBytes(file)
        Dim tri_count = BitConverter.ToInt32(data, 0)
        Dim m = CInt(OLD_HALF * 2 / OLD_STEP)
        Dim g(m, m) As Single
        Dim hit(m, m) As Boolean
        Dim px(2), py(2), pz(2) As Single
        For t = 0 To tri_count - 1
            If 4 + (t * 3 + 3) * 32 > data.Length Then Exit For
            For v = 0 To 2
                Dim o = 4 + (t * 3 + v) * 32 + 20
                px(v) = BitConverter.ToSingle(data, o)
                py(v) = BitConverter.ToSingle(data, o + 4)
                pz(v) = BitConverter.ToSingle(data, o + 8)
            Next
            Dim ax = px(1) - px(0), az = pz(1) - pz(0), bx = px(2) - px(0), bz = pz(2) - pz(0)
            Dim cy = az * bx - ax * bz
            If cy <= 0.000001! Then Continue For
            Dim minx = Math.Max(0, CInt(Math.Ceiling((Math.Min(px(0), Math.Min(px(1), px(2))) + OLD_HALF) / OLD_STEP)))
            Dim maxx = Math.Min(m, CInt(Math.Floor((Math.Max(px(0), Math.Max(px(1), px(2))) + OLD_HALF) / OLD_STEP)))
            Dim minz = Math.Max(0, CInt(Math.Ceiling((Math.Min(pz(0), Math.Min(pz(1), pz(2))) + OLD_HALF) / OLD_STEP)))
            Dim maxz = Math.Min(m, CInt(Math.Floor((Math.Max(pz(0), Math.Max(pz(1), pz(2))) + OLD_HALF) / OLD_STEP)))
            For i = minx To maxx
                For j = minz To maxz
                    Dim qx = i * OLD_STEP - OLD_HALF - px(0), qz = j * OLD_STEP - OLD_HALF - pz(0)
                    Dim u = (qz * bx - qx * bz) / cy
                    Dim w = (az * qx - ax * qz) / cy
                    If u < -0.0001! OrElse w < -0.0001! OrElse u + w > 1.0001! Then Continue For
                    Dim y = py(0) + u * (py(1) - py(0)) + w * (py(2) - py(0))
                    If Not hit(i, j) OrElse y > g(i, j) Then g(i, j) = y : hit(i, j) = True
                Next
            Next
        Next
        old_heights = g
    End Sub

    '==============================================================================================
    ' Noise (deterministic, so the ground is the same every run)
    '==============================================================================================
    Private Shared Function hash01(ix As Integer, iz As Integer, seed As Integer) As Single
        Dim h As Long = (CLng(ix) * 374761393L + CLng(iz) * 668265263L + CLng(seed) * 1442695041L) And &HFFFFFFFFL
        h = ((h Xor (h >> 13)) * 1274126177L) And &HFFFFFFFFL
        h = h Xor (h >> 16)
        Return CSng((h And &HFFFFFFL) / 16777215.0)
    End Function

    Private Shared Function value_noise(x As Single, z As Single, seed As Integer) As Single
        Dim ix = CInt(Math.Floor(x)), iz = CInt(Math.Floor(z))
        Dim fx = x - ix, fz = z - iz
        fx = fx * fx * (3.0! - 2.0! * fx)
        fz = fz * fz * (3.0! - 2.0! * fz)
        Dim a = hash01(ix, iz, seed), b = hash01(ix + 1, iz, seed)
        Dim c = hash01(ix, iz + 1, seed), d = hash01(ix + 1, iz + 1, seed)
        Dim ab = a + (b - a) * fx
        Return ab + ((c + (d - c) * fx) - ab) * fz
    End Function

    Private Shared Function fbm(x As Single, z As Single, octaves As Integer, seed As Integer) As Single
        Dim sum = 0.0!, amp = 0.5!, norm = 0.0!
        For o = 0 To octaves - 1
            sum += value_noise(x, z, seed + o * 101) * amp
            norm += amp
            x *= 2.03! : z *= 2.03!
            amp *= 0.5!
        Next
        Return sum / norm
    End Function

    Private Shared Function smoothstep(e0 As Single, e1 As Single, x As Single) As Single
        Dim t = Math.Min(Math.Max((x - e0) / (e1 - e0), 0.0!), 1.0!)
        Return t * t * (3.0! - 2.0! * t)
    End Function
End Class
