Imports System.IO
Imports Ionic.Zip

' Shared by Tank Exporter and Ground Editor. Finds World of Tanks terrain tiles in the game packages.
' The tiles live in maps/landscape/00_AllTerrain3_tiles/ inside shared_content*.pkg; game patches move
' files between -part1..N, so every shared_content package is indexed (read only, nothing is extracted
' to disk).
Public Class GroundTiles
    Implements IDisposable
    Public Const FOLDER As String = "maps/landscape/00_allterrain3_tiles/"
    Private ReadOnly where As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) ' file name -> package
    Private ReadOnly entry_name As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase) ' file name -> entry path

    Public ReadOnly PackagesFolder As String

    Public Sub New(packages_folder As String)
        Me.PackagesFolder = packages_folder
        If Not Directory.Exists(packages_folder) Then Return
        Dim pkgs = Directory.GetFiles(packages_folder, "shared_content*.pkg").ToList()
        pkgs.Sort(StringComparer.OrdinalIgnoreCase)   ' shared_content-partN before the _hd and _sandbox sets
        For Each p In pkgs
            Try
                Using z As New ZipFile(p)
                    For Each e In z.Entries
                        If e.IsDirectory Then Continue For
                        Dim n = e.FileName.Replace("\", "/")
                        If Not n.ToLower.StartsWith(FOLDER) Then Continue For
                        Dim fn = Path.GetFileName(n)
                        If Not where.ContainsKey(fn) Then
                            where(fn) = p
                            entry_name(fn) = e.FileName
                        End If
                    Next
                End Using
            Catch
            End Try
        Next
    End Sub

    ' Tile base names that have both an _AM and an _NM texture, sorted.
    Public Function TileNames() As List(Of String)
        Dim result As New List(Of String)
        For Each fn In where.Keys
            If fn.EndsWith("_AM.dds", StringComparison.OrdinalIgnoreCase) AndAlso
               fn.IndexOf("_macro_", StringComparison.OrdinalIgnoreCase) < 0 Then
                Dim b = fn.Substring(0, fn.Length - 7)
                If where.ContainsKey(b + "_NM.dds") Then result.Add(b)
            End If
        Next
        result.Sort(StringComparer.OrdinalIgnoreCase)
        Return result
    End Function

    Public Function Has(file_name As String) As Boolean
        Return where.ContainsKey(file_name)
    End Function

    ' Several files at once, opening each package only once. Missing files are left out.
    Public Function ReadMany(file_names As IEnumerable(Of String)) As Dictionary(Of String, Byte())
        Dim result As New Dictionary(Of String, Byte())(StringComparer.OrdinalIgnoreCase)
        Dim by_pkg = file_names.Distinct(StringComparer.OrdinalIgnoreCase).Where(Function(f) where.ContainsKey(f)).GroupBy(Function(f) where(f))
        For Each g In by_pkg
            Dim z = open_zip(g.Key)
            For Each fn In g
                Dim e = z(entry_name(fn))
                If e Is Nothing Then Continue For
                Using ms As New MemoryStream
                    e.Extract(ms)
                    result(fn) = ms.ToArray()
                End Using
            Next
        Next
        Return result
    End Function

    ' Packages stay open (read only) until Dispose, so repeated reads don't re-read their directories.
    Private ReadOnly open_zips As New Dictionary(Of String, ZipFile)(StringComparer.OrdinalIgnoreCase)
    Private Function open_zip(p As String) As ZipFile
        Dim z As ZipFile = Nothing
        If Not open_zips.TryGetValue(p, z) Then
            z = New ZipFile(p)
            open_zips(p) = z
        End If
        Return z
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        For Each z In open_zips.Values
            z.Dispose()
        Next
        open_zips.Clear()
    End Sub

    ' The bytes of a tile file ("Grass_Lawn_Dry_01_AM.dds"), or Nothing.
    Public Function Read(file_name As String) As Byte()
        Dim p As String = Nothing
        If Not where.TryGetValue(file_name, p) Then Return Nothing
        Dim e = open_zip(p)(entry_name(file_name))
        If e Is Nothing Then Return Nothing
        Using ms As New MemoryStream
            e.Extract(ms)
            Return ms.ToArray()
        End Using
    End Function
End Class
