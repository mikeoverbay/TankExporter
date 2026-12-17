param(
    [string]$Exe = "C:\!_Tank Exporter\.claude\worktrees\musing-meninsky\!_Tank Exporter\bin\x86\Debug\!_Tank Exporter.exe",
    [string]$Tank = "A38_T92",
    [string]$Out = "C:\Users\theco\AppData\Local\Temp\claude\1701ff81c5bae526\a84b59fb-d5ba-4534-86ca-c255c4808723\scratchpad\export_test",
    [int]$WaitSeconds = 300,
    [string]$Skin = ''    # take the skin parts whose path contains this (e.g. 3Dst); output goes to <Tank>_skin_<Skin>
)
# Loads one tank with --export-test and writes it with both exporters:
#   <Out>\<Tank>\aspose\<Tank>.fbx   (old Aspose export, reference)
#   <Out>\<Tank>\blender\<Tank>.fbx  (new Blender export)
# Then dumps both through the Blender reader for compare_dumps.py / compare_corners.py.
# Closes only the instance it started.
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W2 {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
}
"@
# -Tank is a tank tag (A38_T92) or the path of a .primitives_processed file (building, single part).
# -Skin may end in \normal to match one skin exactly (R97_Object_140_3Dst\normal, not ..._3Dst_TLXXL).
$dir = Join-Path $Out ([IO.Path]::GetFileNameWithoutExtension($Tank) + $(if ($Skin) { "_skin_" + (($Skin -replace '\\normal$', '') -replace '[\\/:*?"<>|]', '') } else { "" }))
New-Item -ItemType Directory -Force $dir | Out-Null
$done = Join-Path $dir "export_test_done.txt"
Remove-Item $done -ErrorAction SilentlyContinue

$p = Start-Process -FilePath $Exe -ArgumentList ("--export-test `"$Tank`" `"$dir`"" + $(if ($Skin) { " --skin `"$Skin`"" } else { "" })) -PassThru
$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $WaitSeconds -and -not $p.HasExited -and -not (Test-Path $done)) { Start-Sleep -Seconds 2 }
"elapsed: $([int]$sw.Elapsed.TotalSeconds)s exited: $($p.HasExited)"
if (Test-Path $done) { "result: $(Get-Content $done -Raw)" }
else {
    # Timed out: screenshot the window to see what it is waiting on.
    $p.Refresh(); $h = $p.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) {
        $r = New-Object W2+RECT; [W2]::GetWindowRect($h, [ref]$r) | Out-Null
        $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
        $g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
        $shot = Join-Path $dir "timeout.png"; $bmp.Save($shot); "screenshot: $shot"
    }
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; "closed test instance pid $($p.Id)" }
$log = Join-Path $env:TEMP "tank_blender_export.log"
if (Test-Path $log) { "--- blender export log (tail) ---"; Get-Content $log -Tail 6 }
