param(
    [string]$Exe = "C:\!_Tank Exporter\.claude\worktrees\musing-meninsky\!_Tank Exporter\bin\x86\Debug\!_Tank Exporter.exe",
    [string]$Fbx = "C:\!TD\A38_T92.fbx",
    [string]$Shot = "C:\Users\theco\AppData\Local\Temp\claude\1701ff81c5bae526\a84b59fb-d5ba-4534-86ca-c255c4808723\scratchpad\cmp\gui_import.png",
    [int]$WaitSeconds = 120,
    [string]$Switch = "--import-fbx"   # or --import-primitives-fbx (File > Import Primitives FBX)
)
# End-to-end GUI import test: starts the app with --import-fbx, waits for the import to finish,
# screenshots the main window, then closes only the instance it started.
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint GetDlgItemText(IntPtr h, int id, System.Text.StringBuilder s, int n);
  // Visible windows of a process as "title | message box text".
  public static System.Collections.Generic.List<string> Dialogs(uint pid) {
    var list = new System.Collections.Generic.List<string>();
    EnumWindows((h, l) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p == pid && IsWindowVisible(h)) {
        var t = new System.Text.StringBuilder(512); GetWindowText(h, t, 512);
        var m = new System.Text.StringBuilder(2048); GetDlgItemText(h, 0xFFFF, m, 2048);
        list.Add(t.ToString() + " | " + m.ToString().Replace("\r", " ").Replace("\n", " "));
      }
      return true; }, IntPtr.Zero);
    return list;
  }
}
"@
$tmp = $env:TEMP
$err = Join-Path $tmp "fbx_import_error.txt"
$texlog = Join-Path $tmp "fbx_texture_log.txt"
$bllog = Join-Path $tmp "tank_blender_import.log"
Remove-Item $err, $texlog, $Shot -ErrorAction SilentlyContinue

$p = Start-Process -FilePath $Exe -ArgumentList "$Switch `"$Fbx`"" -PassThru
$sw = [Diagnostics.Stopwatch]::StartNew()
# The FBX import is finished when the texture log has one entry per group and stops growing.
# The primitives import writes no texture log: wait for Blender to finish and the window to settle.
$last = -1; $stable = 0
while ($sw.Elapsed.TotalSeconds -lt $WaitSeconds -and -not $p.HasExited) {
    Start-Sleep -Seconds 2
    if (Test-Path $err) { break }
    if ($Switch -ne "--import-fbx") {
        $blender = @(Get-Process blender -ErrorAction SilentlyContinue | Where-Object { $_.Parent.Id -eq $p.Id })
        if ($sw.Elapsed.TotalSeconds -gt 15 -and $blender.Count -eq 0) { $stable++ } else { $stable = 0 }
        if ($stable -ge 4) { break }
        continue
    }
    $len = if (Test-Path $texlog) { (Get-Item $texlog).Length } else { 0 }
    if ($len -gt 0 -and $len -eq $last) { $stable++ } else { $stable = 0 }
    $last = $len
    if ($stable -ge 3) { break }
}
Start-Sleep -Seconds 4   # let the viewport draw
"elapsed: $([int]$sw.Elapsed.TotalSeconds)s exited: $($p.HasExited)"
if (Test-Path $err) { "ERROR FILE:"; Get-Content $err -Raw }
if (Test-Path $texlog) { "--- texture log ---"; Get-Content $texlog }
if (Test-Path $bllog) { "--- blender log (tail) ---"; Get-Content $bllog -Tail 4 }
if (-not $p.HasExited) { "--- open windows ---"; [W]::Dialogs([uint32]$p.Id) | ForEach-Object { "  $_" } }

if (-not $p.HasExited) {
    $p.Refresh()
    $h = $p.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) {
        [W]::ShowWindow($h, 9) | Out-Null; [W]::SetForegroundWindow($h) | Out-Null; Start-Sleep -Seconds 2
        $r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
        $w = $r.R - $r.L; $hh = $r.B - $r.T
        if ($w -gt 0 -and $hh -gt 0) {
            $bmp = New-Object System.Drawing.Bitmap $w, $hh
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
            $bmp.Save($Shot, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
            "screenshot: $Shot"
        }
    }
    Stop-Process -Id $p.Id -Force
    "closed test instance pid $($p.Id)"
}
