# Runs Glar on this desktop, uses it, takes screenshots and collects its log.
param([string]$Exe)
$ErrorActionPreference = "Continue"
$out = New-Item -ItemType Directory -Force try-out
$script:failed = @()
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text;
public static class W {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  public static string Class(IntPtr h) { var s = new StringBuilder(200); GetClassNameW(h, s, 200); return s.ToString(); }
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(250); mouse_event(1,1,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(150);
    mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(60); mouse_event(4,0,0,0,UIntPtr.Zero); }
}
"@
[W]::SetProcessDPIAware() | Out-Null
$dir = "$env:APPDATA\Glar"; New-Item -ItemType Directory -Force $dir | Out-Null
function Shot($name) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  try { $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size) } catch { "shot: $_" }
  $bmp.Save("$out\$name.png"); $g.Dispose(); $bmp.Dispose()
}
function Check($what, $ok) { if ($ok) { "PASS  $what" } else { "FAIL  $what"; $script:failed += $what } }
function Item($name) {
  $l = Get-Content "$dir\trace.txt" | Where-Object { $_ -match $name } | Select-Object -First 1
  if ($l) { $f = $l -split "`t"; [pscustomobject]@{ X = [int]$f[2]; Y = [int]$f[3] } }
}

"screen $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds), shell window $([W]::GetShellWindow()), explorer $((Get-Process explorer -ErrorAction SilentlyContinue).Count)"
'{ "VisibleInCapture": true, "WelcomeShown": true, "RunAsAdmin": true, "AutoHide": "never", "PinsInitialized": true, "Pinned": [] }' | Set-Content "$dir\settings.json"
# The effects first, drawn to pictures.
$fx = Start-Process (Resolve-Path $Exe) -ArgumentList "--effects", "$($out.FullName)\effects" -PassThru -Wait
Get-Content "$out\effects\effects.txt"
Check "effects draw" (($fx.ExitCode -eq 0) -and -not (Select-String -Path "$out\effects\effects.txt" -Pattern "FAILED" -Quiet))

$np = Start-Process charmap -PassThru
Start-Sleep 3; Shot "0-before"
$env:GLAR_TRACE = "1"
$p = Start-Process (Resolve-Path $Exe) -PassThru
Start-Sleep 14
Check "Glar runs" (-not $p.HasExited)
Shot "1-dock"
Get-Content "$dir\trace.txt"

$np.Refresh(); $h = $np.MainWindowHandle
[W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 2
"foreground: $([W]::Class([W]::GetForegroundWindow()))"
$i = Item "Character Map"
if ($i) {
  for ($n = 1; $n -le 3; $n++) {
    [W]::Click($i.X, $i.Y); Start-Sleep 2
    Check "click $n minimises" ([W]::IsIconic($h)); if ($n -eq 1) { Shot "2-minimised" }
    [W]::Click($i.X, $i.Y); Start-Sleep 3
    Check "click $n restores" (-not [W]::IsIconic($h))
  }
  Shot "3-restored"
} else { Check "the app is on the dock" $false }

schtasks /Query /TN Glar /FO LIST | Out-Host
Check "sign-in task" ($LASTEXITCODE -eq 0)
Check "still runs" (-not $p.HasExited)
Copy-Item "$dir\*" $out -Force
Get-Content "$dir\log.txt"
if ($script:failed.Count) { "failed: $($script:failed -join '; ')"; exit 1 }
