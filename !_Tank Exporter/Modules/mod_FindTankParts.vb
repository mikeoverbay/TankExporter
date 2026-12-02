Module mod_FindTankParts

    Public xmlPartList As DataTable
    Public Function Load_partList() As Boolean
        Try

            Dim xmlFilePath As String = Application.StartupPath + "/resources/XMLdata/TheItemList.xml"

            ' Create a DataSet
            Dim dataSet As New DataSet()

            ' Load the XML file into the DataSet
            dataSet.ReadXml(xmlFilePath)

            ' Assuming the XML file contains a single DataTable
            xmlPartList = dataSet.Tables(0)
        Catch ex As Exception
            Return False
        End Try
        Return True
    End Function
    ' Returns the package that holds a file, using TheItemList.xml.
    ' Game patches move files between the parts of a package set (e.g. vehicles_level_09-part1.pkg ->
    ' -part3.pkg), and the item list is only rebuilt on a fresh install. So when the listed package does
    ' not have the file, its sibling packages are checked and the right one is remembered for this session.
    Public Function Find_entry(ByVal name As String) As String
        Debug.WriteLine("Find_entry =======" + name)
        name = name.Replace("\", "/")
        If xmlPartList IsNot Nothing Then
            For Each row As DataRow In xmlPartList.Rows
                If row("filename").ToString().ToLower = name.ToLower Then
                    Dim listed As String = row("package").ToString()
                    If package_has(listed, name) Then Return listed
                    For Each sibling In package_family(listed)
                        If package_has(sibling, name) Then
                            row("package") = sibling   ' in memory only; the XML file is not changed
                            Return sibling
                        End If
                    Next
                    Return listed   ' not in any sibling either: same result as before
                End If
            Next
        End If
        Return String.Empty
    End Function

    ' File names in each package already opened (lower case, forward slashes).
    Private package_names As New Dictionary(Of String, HashSet(Of String))(StringComparer.OrdinalIgnoreCase)

    Private Function packages_folder() As String
        Return IO.Path.Combine(My.Settings.game_path, "res", "packages")
    End Function

    Private Function package_has(ByVal package As String, ByVal name As String) As Boolean
        If String.IsNullOrEmpty(package) Then Return False
        Dim names As HashSet(Of String) = Nothing
        If Not package_names.TryGetValue(package, names) Then
            names = New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            Dim full As String = IO.Path.Combine(packages_folder(), package)
            If IO.File.Exists(full) Then
                Try
                    Using z As New Ionic.Zip.ZipFile(full)
                        For Each n In z.EntryFileNames
                            names.Add(n.Replace("\", "/"))
                        Next
                    End Using
                Catch
                End Try
            End If
            package_names(package) = names
        End If
        Return names.Contains(name)
    End Function

    ' The other packages of the same set: "vehicles_level_09-part1.pkg" -> vehicles_level_09.pkg,
    ' vehicles_level_09-part2.pkg, vehicles_level_09_hd-part1.pkg, ... (only ones that exist).
    Private Function package_family(ByVal package As String) As List(Of String)
        Dim result As New List(Of String)
        Dim m = Text.RegularExpressions.Regex.Match(package, "^(.+?)(_hd)?(-part\d+)?\.pkg$", Text.RegularExpressions.RegexOptions.IgnoreCase)
        If Not m.Success Then Return result
        Dim base As String = m.Groups(1).Value
        Dim pattern As New Text.RegularExpressions.Regex("^" & Text.RegularExpressions.Regex.Escape(base) & "(_hd)?(-part\d+)?\.pkg$", Text.RegularExpressions.RegexOptions.IgnoreCase)
        Try
            For Each f In IO.Directory.GetFiles(packages_folder(), base & "*.pkg")
                Dim fn As String = IO.Path.GetFileName(f)
                If pattern.IsMatch(fn) AndAlso Not String.Equals(fn, package, StringComparison.OrdinalIgnoreCase) Then result.Add(fn)
            Next
        Catch
        End Try
        result.Sort(StringComparer.OrdinalIgnoreCase)
        Return result
    End Function
    Public Function find_root(ByVal name As String)
        Debug.WriteLine("find_root =======" + name)
        name = name.Replace("\", "/")
        If xmlPartList IsNot Nothing Then
            For Each row As DataRow In xmlPartList.Rows
                If row("filename").ToString().ToLower.Contains(name.ToLower) And
                    row("filename").ToString().ToLower.Contains(".primitives_processed") And
                    Not row("filename").ToString().ToLower.Contains("/crash/") Then
                    Return row("filename").ToString()
                End If
            Next
        End If
        Return String.Empty
    End Function

End Module
