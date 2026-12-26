# Runs Glar on this desktop, uses it, takes screenshots and collects its log.
param([string]$Exe, [ValidateSet("windows", "files", "drag", "apps", "look", "monitors")][string]$Part = "windows")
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
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowW(string c, string t);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern void keybd_event(byte k, byte s, uint f, UIntPtr e);
  public static void Keys(params byte[] ks) { foreach (var k in ks) { keybd_event(k,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(40); } for (int i = ks.Length-1; i >= 0; i--) keybd_event(ks[i],0,2,UIntPtr.Zero); }
  public static void Fling(int x, int y, int dx, int dy, int steps) {
    SetCursorPos(x, y); System.Threading.Thread.Sleep(200); mouse_event(2,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(80);
    for (int i = 1; i <= steps; i++) { mouse_event(0x8001 , (uint)((x + dx*i/steps) * 65536 / W0 + 1), (uint)((y + dy*i/steps) * 65536 / H0 + 1), 0, UIntPtr.Zero); System.Threading.Thread.Sleep(12); }
    mouse_event(4,0,0,0,UIntPtr.Zero); }
  public static int W0 = 1024, H0 = 768;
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
function Burst($name, $n, $ms) { for ($k = 1; $k -le $n; $k++) { Shot "$name-$k"; Start-Sleep -Milliseconds $ms } }
function Rect($h) { $r = New-Object W+R; [W]::GetWindowRect($h, [ref]$r) | Out-Null; $r }
function Play($what) { Start-Process (Resolve-Path $Exe) -ArgumentList "--play", $what -Wait }
function Check($what, $ok) { if ($ok) { "PASS  $what" } else { "FAIL  $what"; $script:failed += $what } }
function Item($name) {
  $l = Get-Content "$dir\trace.txt" | Where-Object { $_ -match $name } | Select-Object -First 1
  if ($l) { $f = $l -split "`t"; [pscustomobject]@{ X = [int]$f[2]; Y = [int]$f[3] } }
}

"screen $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds), shell window $([W]::GetShellWindow()), explorer $((Get-Process explorer -ErrorAction SilentlyContinue).Count)"
$start = '{ "GlassShows": "wallpaper", "EffectsVersion": 2, "WelcomeShown": true, "RunAsAdmin": true, "AutoHide": "never", "PinsInitialized": true, "Pinned": [] }'
if ($Part -eq "look") { $start = $start -replace '"GlassShows": "wallpaper", "EffectsVersion": 2', '"VisibleInCapture": true' } # as 1.2 left it
if ($Part -eq "monitors") { $start = $start -replace '"Pinned"', '"DockMonitor": "all", "Pinned"' }
$start | Set-Content "$dir\settings.json"
function Setting($name, $value) { # changes one while Glar runs, as Settings would
  $s = Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json; $s | Add-Member -Force $name $value; $s | ConvertTo-Json -Depth 8 | Set-Content "$dir\settings.json"; Start-Sleep 4
}
function Logged($pattern) { [bool](Select-String -Path "$dir\log.txt" -Pattern $pattern -Quiet) }
function Pixel($name, $x, $y) { $b = New-Object System.Drawing.Bitmap "$out\$name.png"; $c = $b.GetPixel($x, $y); $b.Dispose(); $c }

if ($Part -eq "monitors") { # A second screen that isn't there: a driver made for this, only ever on this throwaway machine.
  $zip = "$env:TEMP\idd.zip"; for ($k = 0; $k -lt 5 -and -not (Test-Path $zip); $k++) { curl.exe -sSfL -m 30 -o $zip "https://www.amyuni.com/downloads/usbmmidd_v2.zip"; if (-not (Test-Path $zip)) { Start-Sleep 5 } }
  if (-not (Test-Path $zip)) { "FAIL  the driver could not be downloaded"; exit 1 }
  if ((Get-FileHash $zip).Hash -ne "629B51E9944762BAE73948171C65D09A79595CF4C771A82EBC003FBBA5B24F51") { "FAIL  the driver is another one than expected"; exit 1 }
  Expand-Archive $zip "$env:TEMP\idd" -Force; $idd = "$env:TEMP\idd\usbmmidd_v2"
  $cert = (Get-AuthenticodeSignature "$idd\usbmmidd.cat").SignerCertificate
  $store = New-Object Security.Cryptography.X509Certificates.X509Store "TrustedPublisher", "LocalMachine"; $store.Open("ReadWrite"); $store.Add($cert); $store.Close()
  Push-Location $idd; & .\deviceinstaller64.exe install usbmmidd.inf usbmmidd | Out-Host; Start-Sleep 3; & .\deviceinstaller64.exe enableidd 1 | Out-Host; Pop-Location
  Start-Sleep 4; DisplaySwitch.exe /extend; Start-Sleep 5
}
function Screens { $code = 'Add-Type -A System.Windows.Forms; [Windows.Forms.Screen]::AllScreens | ForEach-Object { $b = $_.Bounds; "$($b.X),$($b.Y),$($b.Width),$($b.Height)" }'
  @(powershell -NoProfile -Command $code) } # a fresh process: an old one remembers the old screens
"screens: $((Screens) -join ' | ')"
if ($Part -eq "windows") { # The effects first, drawn to pictures.
$fx = Start-Process (Resolve-Path $Exe) -ArgumentList "--effects", "$($out.FullName)\effects" -PassThru -Wait
Get-Content "$out\effects\effects.txt"
Check "effects draw" (($fx.ExitCode -eq 0) -and -not (Select-String -Path "$out\effects\effects.txt" -Pattern "FAILED" -Quiet))
}

$np = Start-Process charmap -PassThru
Start-Sleep 3; Shot "0-before"
$env:GLAR_TRACE = "1"
$p = Start-Process (Resolve-Path $Exe) -PassThru
Start-Sleep 14
Check "Glar runs" (-not $p.HasExited)
Shot "1-dock"
Get-Content "$dir\trace.txt"

[W]::W0 = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Width; [W]::H0 = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds.Height
if ($Part -eq "windows") {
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

# Throwing a window
[W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 1
$a = Rect $h
[W]::Fling($a.L + 150, $a.T + 14, 170, 30, 7); $b = Rect $h
Burst "4-throw" 4 60
Start-Sleep 2; $c = Rect $h
"thrown: $($a.L),$($a.T) let go at $($b.L),$($b.T) came to rest at $($c.L),$($c.T)"
Check "a thrown window keeps going" ([Math]::Abs($c.L - $b.L) + [Math]::Abs($c.T - $b.T) -gt 40)

# Closing it, and undoing that
[W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 1
$a = Rect $h
[W]::Click($a.Rt - 30, $a.T + 14); Burst "5-shatter" 6 90
Start-Sleep 2
Check "it closed" (-not [W]::IsWindow($h))
[W]::Keys(0x11, 0x12, 0x5A); Burst "6-undo" 7 120
Start-Sleep 3; Shot "6-undone"
$again = Get-Process charmap -ErrorAction SilentlyContinue; $h = [W]::GetForegroundWindow()
Check "undo opens it again" ($null -ne $again)
if ($again) { $c = Rect $h; "was at $($a.L),$($a.T), is at $($c.L),$($c.T)"; Check "in the same place" (([Math]::Abs($a.L - $c.L) -lt 12) -and ([Math]::Abs($a.T - $c.T) -lt 12)) }

# An app that stops answering
@'
Add-Type -A System.Windows.Forms
$f = New-Object Windows.Forms.Form; $f.Text = "Stuck"; $f.Width = 520; $f.Height = 360; $f.StartPosition = "CenterScreen"
$l = New-Object Windows.Forms.Label; $l.Text = "This app is about to hang"; $l.AutoSize = $true; $l.Font = New-Object Drawing.Font("Segoe UI", 20); $l.Top = 100; $l.Left = 60; $f.Controls.Add($l)
$f.Add_Shown({ $f.Activate(); $f.Refresh(); $until = [DateTime]::Now.AddSeconds(22); while ([DateTime]::Now -lt $until) { } })
[Windows.Forms.Application]::Run($f)
'@ | Set-Content hang.ps1
$hang = Start-Process powershell -PassThru -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "hang.ps1"
for ($k = 0; $k -lt 20 -and -not ($s = [W]::FindWindowW($null, "Stuck")).ToInt64(); $k++) { Start-Sleep -Milliseconds 500 }
Start-Sleep 1; $s = [W]::FindWindowW($null, "Stuck"); [W]::SetForegroundWindow($s) | Out-Null
"stuck window $s, in front: $([W]::GetForegroundWindow())"
Start-Sleep 9; "hung: $([W]::IsHungAppWindow($s)), in front: $([W]::Class([W]::GetForegroundWindow()))"; Shot "7-stone-a"; Start-Sleep 2; Shot "7-stone-b"
Check "a hung app turns to stone" (Select-String -Path "$dir\log.txt" -Pattern "doesn.t answer: stone" -Quiet)
Start-Sleep 6; Burst "7-wakes" 14 350
Stop-Process -Id $hang.Id -Force -ErrorAction SilentlyContinue
}

if ($Part -eq "files") {
# Deleting a file
"hello" | Set-Content "$env:USERPROFILE\Desktop\letter.txt"
Add-Type -AssemblyName Microsoft.VisualBasic
[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile("$env:USERPROFILE\Desktop\letter.txt", "OnlyErrorDialogs", "SendToRecycleBin")
Start-Sleep -Milliseconds 900; Burst "8-shredder" 4 250

Play "panel"; Start-Sleep 2; Shot "9-panel"; [W]::Click(5, 400); Start-Sleep 1
foreach ($e in "lockdown", "shutdown") { Play $e; Burst "9-$e" 8 400; Start-Sleep 5 }

# Force quit, mini window, boss key
Stop-Process -Name charmap -ErrorAction SilentlyContinue; Start-Sleep 2
$cm = Start-Process charmap -PassThru; Start-Sleep 3; $cm.Refresh(); $h2 = $cm.MainWindowHandle
[W]::SetForegroundWindow($h2) | Out-Null; Start-Sleep 1
$a = Rect $h2
[W]::Keys(0x11, 0x12, 0x4D); Start-Sleep 2; Shot "a-mini"; $m = Rect $h2
Check "mini parks the window" (([Math]::Abs($m.L - $a.L) + [Math]::Abs($m.T - $a.T)) -gt 100)
Start-Sleep 1; $i = Item "Character Map"; if ($i) { [W]::Click($i.X, $i.Y); Start-Sleep 2 }
$c = Rect $h2; Shot "a-mini-back"
"mini: was $($a.L),$($a.T) parked $($m.L),$($m.T) back $($c.L),$($c.T)"
Check "and brings it back" (($c.L -eq $a.L) -and ($c.T -eq $a.T))
[W]::Keys(0x11, 0x12, 0x42); Start-Sleep 2; Shot "a-boss"; [W]::Keys(0x11, 0x12, 0x42); Start-Sleep 1; Shot "a-boss-off"
[W]::SetForegroundWindow($h2) | Out-Null; Start-Sleep 1
Play "pin"; Start-Sleep -Milliseconds 250; Burst "b-stamp" 6 120; Start-Sleep 2
"swallow me" | Set-Content "$env:USERPROFILE\Desktop\try.txt"
Play "phone"; Start-Sleep 3; Shot "b-phone"
$url = ((Get-Content "$dir\trace.txt" | Where-Object { $_ -match "^Phone" }) -split "`t")[1]
$got = try { (Invoke-WebRequest "$url/0" -UseBasicParsing -TimeoutSec 5).Content } catch { "$_" }; if ($got -is [byte[]]) { $got = [Text.Encoding]::UTF8.GetString($got) }
"phone: $got"; Check "phone page is served" ($got -match "swallow me")
[W]::Click(5, 400); Start-Sleep 1
Play "swallow"; Start-Sleep -Milliseconds 350; Burst "b-hole" 7 150; Start-Sleep 5
Check "the bin got the file" (-not (Test-Path "$env:USERPROFILE\Desktop\try.txt"))
[W]::SetForegroundWindow($h2) | Out-Null; Start-Sleep 1
Play "crush"; Burst "a-crush" 6 170; Start-Sleep 2
Check "force quit ends it" (-not [W]::IsWindow($h2))
}

if ($Part -eq "drag") {
# Files dragged onto the dock: from a program with administrator rights, and from an ordinary one like Explorer
@'
param($file, $name)
Add-Type -A System.Windows.Forms, System.Drawing
$f = New-Object Windows.Forms.Form; $f.Text = "Drag $name"; $f.StartPosition = "Manual"; $f.Location = New-Object Drawing.Point 300, 200; $f.Size = New-Object Drawing.Size 300, 200; $f.TopMost = $true
"$name integrity: $(whoami /groups | Select-String 'Mandatory Label')" | Set-Content "$file.info"
$f.Add_MouseDown({ $d = New-Object Windows.Forms.DataObject; $l = New-Object System.Collections.Specialized.StringCollection; $l.Add($file) | Out-Null; $d.SetFileDropList($l)
  $e = $f.DoDragDrop($d, [Windows.Forms.DragDropEffects]::All); "$name dropped: $e" | Add-Content "$file.info" })
[Windows.Forms.Application]::Run($f)
'@ | Set-Content "$env:PUBLIC\drag.ps1"
foreach ($who in "admin", "ordinary", "program", "deleting") {
  $file = "$env:PUBLIC\drag-$who.txt"; "drag me" | Set-Content $file
  if ($who -eq "program") { $file = "$env:PUBLIC\drag-$who.exe"; Copy-Item C:\Windows\System32\charmap.exe $file }
  $line = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File $env:PUBLIC\drag.ps1 $file $who"
  if ($who -eq "admin") { Start-Process powershell -ArgumentList $line.Substring(15) } else { Start-Process (Resolve-Path $Exe) -ArgumentList "--ordinary C:\Windows\System32\WindowsPowerShell\v1.0\$line" }
  Start-Sleep 7; $t = if ($who -eq "program") { Item "Terminal" } else { Item "^Launcher" }
  [W]::SetCursorPos(450, 320) | Out-Null; Start-Sleep -Milliseconds 300; [W]::mouse_event(2,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 300
  for ($k = 1; $k -le 20; $k++) { [W]::SetCursorPos(450 + ($t.X - 450) * $k / 20, 320 + ($t.Y - 320) * $k / 20) | Out-Null; [W]::mouse_event(1,0,1,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 40 }
  for ($k = 0; $k -lt 12; $k++) { [W]::mouse_event(1,1,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 100 }
  if ($who -eq "deleting") {
    $b = Item "^Trash"; "bin at $($b.X), $($b.Y)"
    for ($k = 1; $k -le 15; $k++) { [W]::SetCursorPos($t.X + ($b.X - $t.X) * $k / 15, $b.Y) | Out-Null; [W]::mouse_event(1,0,1,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 60 }
    $b = Item "^Trash"; [W]::SetCursorPos($b.X, $b.Y) | Out-Null; Start-Sleep -Milliseconds 500
  }
  Shot "d-drag-$who"; [W]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep 2
  Get-Content "$file.info"
  if ($who -eq "deleting") { Start-Sleep 5; Check "a file dragged to the bin is gone" (-not (Test-Path $file)) }
  elseif ($who -eq "program") { Check "a program dropped on another app's icon is pinned" ((Get-Content "$dir\settings.json" -Raw) -match "drag-$who") }
  else { Check "a file dragged from an $who program lands" ((Get-Content "$dir\settings.json" -Raw) -match "drag-$who") }
  Shot "d-dropped-$who"
  $w = [W]::FindWindowW($null, "Drag $who"); if ($w.ToInt64()) { [W]::PostMessageW($w, 16, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }; Start-Sleep 2
}

# The same with the live picture of the desktop, as it is by default
Setting "GlassShows" "screen"
$cm = Start-Process charmap -PassThru; Start-Sleep 3; $cm.Refresh(); $h3 = $cm.MainWindowHandle
[W]::SetForegroundWindow($h3) | Out-Null; Start-Sleep 1; $a = Rect $h3
[W]::Click($a.Rt - 30, $a.T + 14); Burst "c-shatter" 5 90; Start-Sleep 2
[W]::Keys(0x11, 0x12, 0x5A); Burst "c-undo" 5 150; Start-Sleep 3
$h3 = [W]::GetForegroundWindow(); $c = Rect $h3
Check "live: undo puts it back" (([Math]::Abs($a.L - $c.L) -lt 12) -and ([Math]::Abs($a.T - $c.T) -lt 12))
"x" | Set-Content "$env:USERPROFILE\Desktop\try.txt"
Play "swallow"; Start-Sleep -Milliseconds 350; Burst "c-hole" 5 200; Start-Sleep 2
Play "shutdown"; Burst "c-shutdown" 8 350; Start-Sleep 3
Play "crush"; Burst "c-crush" 5 200; Start-Sleep 2
}

if ($Part -eq "apps") {
# Search by program name, and dragging a result onto the dock
function TypeIn($t) { foreach ($c in $t.ToUpper().ToCharArray()) { [W]::keybd_event([byte]$c,0,0,[UIntPtr]::Zero); [W]::keybd_event([byte]$c,0,2,[UIntPtr]::Zero); Start-Sleep -Milliseconds 60 } }
function Found { Get-Content "$dir\trace.txt" | Where-Object { $_ -match "^Found" } }
function Drag($from, $to, $shot) {
  [W]::SetCursorPos($from.X, $from.Y) | Out-Null; Start-Sleep -Milliseconds 300; [W]::mouse_event(2,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 200
  for ($k = 1; $k -le 20; $k++) { [W]::SetCursorPos($from.X + ($to.X - $from.X) * $k / 20, $from.Y + ($to.Y - $from.Y) * $k / 20) | Out-Null; [W]::mouse_event(1,0,1,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 30; if ($k -eq 10) { Shot "$shot-way" } }
  Start-Sleep -Milliseconds 600; Shot "$shot-over"
}
$l = Item "^Launcher"; [W]::Click($l.X, $l.Y); Start-Sleep 3; Shot "e-launcher"
$first = Item "^Found2"; $name = ((Found)[2] -split "`t")[0] -replace "^Found2 ", ""; "dragging $name"
Drag $first (Item "^Launcher") "e-grid"; [W]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep 2; Shot "e-grid-done"
$pins = (Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json).Pinned; "pinned: $pins"
Check "an app dragged from the launcher is pinned" (@($pins).Count -eq 1)
Check "the launcher stays open" ((Found).Count -gt 0)
$before = (Get-Process cmd -ErrorAction SilentlyContinue).Count
TypeIn "cmd"; Start-Sleep 2; Shot "e-cmd"; Found
Check "cmd finds Command Prompt first" ((Found)[0] -match "^Found0 Command Prompt")
Drag (Item "^Found0") (Item "^Chevron") "e-list"
[W]::keybd_event(27,0,0,[UIntPtr]::Zero); [W]::keybd_event(27,0,2,[UIntPtr]::Zero); Start-Sleep -Milliseconds 300; [W]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep 2
Check "Esc calls a drag off" (@((Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json).Pinned).Count -eq 1)
Drag (Item "^Found0") (Item "^Chevron") "e-list"; [W]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep 2; Shot "e-list-done"
Check "a search result dragged to the dock is pinned" (@((Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json).Pinned).Count -eq 2)
[W]::keybd_event(13,0,0,[UIntPtr]::Zero); [W]::keybd_event(13,0,2,[UIntPtr]::Zero); Start-Sleep 3; Shot "e-cmd-open"
Check "Enter opens it" ((Get-Process cmd -ErrorAction SilentlyContinue).Count -gt $before)

# An app like Steam: its window belongs to a helper that the main program keeps starting again. It also started a game.
$fake = "$env:PUBLIC\Vapor"; New-Item -ItemType Directory -Force "$fake\bin", "$fake\games\Quest" | Out-Null
@'
using System; using System.Diagnostics; using System.IO; using System.Threading; using System.Windows.Forms;
static class P { [STAThread] static void Main(string[] a) {
  string me = Path.GetFileNameWithoutExtension(Application.ExecutablePath), dir = Path.GetDirectoryName(Application.ExecutablePath);
  if (me != "vapor") { Application.Run(new Form { Text = me, Width = 500, Height = 320, StartPosition = FormStartPosition.CenterScreen }); return; }
  Process.Start(Path.Combine(dir, @"games\Quest\quest.exe")); Thread.Sleep(1500);
  while (true) { using (var p = Process.Start(Path.Combine(dir, @"bin\vaporwebhelper.exe"))) p.WaitForExit(); Thread.Sleep(300); }
} }
'@ | Set-Content vapor.cs
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$fake\vapor.exe" /r:System.Windows.Forms.dll vapor.cs
Copy-Item "$fake\vapor.exe" "$fake\bin\vaporwebhelper.exe"; Copy-Item "$fake\vapor.exe" "$fake\games\Quest\quest.exe"
Start-Process "$fake\vapor.exe"; Start-Sleep 5
Stop-Process -Name vaporwebhelper -Force; Start-Sleep 3
Check "the stand-in comes back when only its window is ended" ($null -ne (Get-Process vaporwebhelper -ErrorAction SilentlyContinue))
$v = [W]::FindWindowW($null, "vaporwebhelper"); [W]::SetForegroundWindow($v) | Out-Null; Start-Sleep 2; Shot "f-steam"
"in front is the helper: $([W]::GetForegroundWindow() -eq $v)"
Play "crush"; Start-Sleep 5; Shot "f-steam-gone"
Get-Process vapor*, quest -ErrorAction SilentlyContinue | Format-Table Name, Id | Out-String
Check "force quit ends the whole app, for good" ($null -eq (Get-Process vapor* -ErrorAction SilentlyContinue))
Check "the game it started keeps running" ($null -ne (Get-Process quest -ErrorAction SilentlyContinue))
}

if ($Part -eq "look") {
$s = Get-Content "$dir\settings.json" -Raw | ConvertFrom-Json
"shows $($s.GlassShows), old $($s.VisibleInCapture), effects off: $($s.EffectsOff -join ' ')"
Check "an old setting carries over" (($s.GlassShows -eq "wallpaper") -and ($null -eq $s.VisibleInCapture))
Check "all effects are off but two" ((@($s.EffectsOff).Count -eq 9) -and ($s.EffectsOff -notcontains "hole") -and ($s.EffectsOff -notcontains "shutdown"))
$np.Refresh(); $h = $np.MainWindowHandle
function MinimiseIn($mode) {
  [W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 2; $i = Item "Character Map"
  [W]::Click($i.X, $i.Y); Burst "g-min-$mode" 5 40; Start-Sleep 1; Check "$mode`: it minimises" ([W]::IsIconic($h))
  [W]::Click($i.X, $i.Y); Start-Sleep 3; Check "$mode`: it comes back" (-not [W]::IsIconic($h))
}
MinimiseIn "wallpaper"
$i = Item "^Launcher"
Setting "GlassColor" "#1F6FEB"; Setting "GlassShows" "color"; [W]::SetCursorPos(5, 300) | Out-Null; Start-Sleep 1; Shot "g-colour"
$c = Pixel "g-colour" ($i.X - 24) $i.Y; "beside the launcher icon: $c"; Check "the glass has the colour" (($c.B -gt $c.R + 60) -and ($c.B -gt 120))
MinimiseIn "color"
Play "settings"; Start-Sleep 2; Shot "g-settings-colour"; [W]::Click(5, 300); Start-Sleep 1
Setting "GlassColor" "#F2F2F4"; Shot "g-colour-light"
$k = Item "^Clock"; $dark = 0; $b = New-Object System.Drawing.Bitmap "$out\g-colour-light.png"
for ($x = $k.X - 30; $x -lt $k.X + 30; $x++) { for ($y = $k.Y - 18; $y -lt $k.Y + 18; $y++) { if ($b.GetPixel($x, $y).GetBrightness() -lt 0.3) { $dark++ } } }; $b.Dispose()
"dark dots in the clock: $dark"; Check "dark text on a light colour" ($dark -gt 60)
Setting "GlassShows" "screen"; Shot "g-live"
$c = Pixel "g-live" ($i.X - 24) $i.Y; "hidden: $c"
MinimiseIn "screen"
Play "settings"; Start-Sleep 2
[W]::Keys(0x2C); Start-Sleep -Milliseconds 300; Shot "g-printscreen"
$bmp = [System.Windows.Forms.Clipboard]::GetImage(); if ($bmp) { $bmp.Save("$out\g-clipboard.png") }
Check "the screenshot key is noticed" (Logged "Screenshot: visible")
$a = New-Object System.Drawing.Bitmap "$out\g-live.png"; $b = New-Object System.Drawing.Bitmap "$out\g-printscreen.png"; $d = 0
for ($x = 0; $x -lt $a.Width; $x += 4) { $p1 = $a.GetPixel($x, $i.Y); $p2 = $b.GetPixel($x, $i.Y); if ([Math]::Abs($p1.R - $p2.R) + [Math]::Abs($p1.G - $p2.G) + [Math]::Abs($p1.B - $p2.B) -gt 24) { $d++ } }
$a.Dispose(); $b.Dispose(); "differs in $d places"; Check "and the dock is in the screenshot" ($d -gt 10)
[W]::Click(5, 300); Start-Sleep 5; Shot "g-after"
$b = New-Object System.Drawing.Bitmap "$out\g-after.png"; $a = New-Object System.Drawing.Bitmap "$out\g-live.png"; $d = 0
for ($x = 0; $x -lt $a.Width; $x += 4) { $p1 = $a.GetPixel($x, $i.Y); $p2 = $b.GetPixel($x, $i.Y); if ([Math]::Abs($p1.R - $p2.R) + [Math]::Abs($p1.G - $p2.G) + [Math]::Abs($p1.B - $p2.B) -gt 24) { $d++ } }
$a.Dispose(); $b.Dispose(); Check "hidden again afterwards" ($d -lt 10)
Setting "GlassShows" "wallpaper"; Play "panel"; Start-Sleep 2; Shot "g-effects"; [W]::Click(5, 300); Start-Sleep 1
Play "settings"; Start-Sleep 2; Shot "g-settings"
}

if ($Part -eq "monitors") {
function Wide($name, $list = (Screens)) { # every screen in one picture
  $r = @($list) | ForEach-Object { $n = $_ -split ","; New-Object System.Drawing.Rectangle ([int]$n[0]), ([int]$n[1]), ([int]$n[2]), ([int]$n[3]) }
  $u = $r[0]; foreach ($x in $r) { $u = [System.Drawing.Rectangle]::Union($u, $x) }
  $bmp = New-Object System.Drawing.Bitmap $u.Width, $u.Height; $g = [System.Drawing.Graphics]::FromImage($bmp)
  try { $g.CopyFromScreen($u.Location, [System.Drawing.Point]::Empty, $u.Size) } catch { "shot: $_" }
  $bmp.Save("$out\$name.png"); $g.Dispose(); $bmp.Dispose()
}
$list = Screens; Check "there are two screens" ($list.Count -eq 2)
if ($list.Count -eq 2) {
$n = ($list | Where-Object { -not $_.StartsWith("0,0,") }) -split "," | ForEach-Object { [int]$_ }; $x2 = $n[0]; $y2 = $n[1]; $w2 = $n[2]; $h2 = $n[3]
Wide "m-start"
Check "a dock on each" ((Logged "Docks on .+, .+ at") -and ($null -ne (Item "^On2 Launcher")))
# A window on the second screen, minimised and restored from the dock there
$np.Refresh(); $h = $np.MainWindowHandle
Add-Type 'using System; using System.Runtime.InteropServices; public static class M { [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool r); }'
$r = Rect $h; [M]::MoveWindow($h, $x2 + 120, $y2 + 60, $r.Rt - $r.L, $r.B - $r.T, $true) | Out-Null; [W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 2; Wide "m-moved"
$i = Item "^On2 .*Character Map"
$on2 = Screens; [W]::Click($i.X, $i.Y); for ($k = 1; $k -le 5; $k++) { Wide "m-minimising-$k" $on2 }; Start-Sleep 2; Check "the second dock minimises" ([W]::IsIconic($h))
[W]::Click($i.X, $i.Y); Start-Sleep 3; Check "and restores" (-not [W]::IsIconic($h)); Wide "m-restored"
# Panels open where they are asked for
$i = Item "^On2 Launcher"; [W]::Click($i.X, $i.Y); Start-Sleep 2; Wide "m-launcher"; [W]::Click($x2 + 5, $y2 + 200); Start-Sleep 1
# Closing a window there, and shutting down
[W]::SetForegroundWindow($h) | Out-Null; Start-Sleep 1; $a = Rect $h; [W]::Click($a.Rt - 30, $a.T + 14); Start-Sleep -Milliseconds 100; Wide "m-shatter"; Start-Sleep 3
Play "shutdown"; for ($k = 1; $k -le 4; $k++) { Start-Sleep -Milliseconds 700; Wide "m-shutdown-$k" }; Start-Sleep 12
Check "the end plays on both" (Logged "Playing on 2 monitors")
Play "lockdown"; Start-Sleep -Milliseconds 1200; Wide "m-lockdown"; Start-Sleep 14
# Something fullscreen on the second screen only
@"
Add-Type -A System.Windows.Forms, System.Drawing
`$f = New-Object Windows.Forms.Form; `$f.Text = "Full"; `$f.FormBorderStyle = "None"; `$f.StartPosition = "Manual"; `$f.BackColor = "DarkGreen"
`$f.Bounds = New-Object Drawing.Rectangle $x2, $y2, $w2, $h2; `$f.Add_Shown({ `$f.Activate() }); [Windows.Forms.Application]::Run(`$f)
"@ | Set-Content full.ps1
$full = Start-Process powershell -PassThru -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "full.ps1"; Start-Sleep 7; Wide "m-fullscreen"
Check "the dock there steps aside" (Logged "Fullscreen app on the monitor at $x2,$y2")
Check "the other one stays" (-not (Logged "Fullscreen app on the monitor at 0,0"))
Stop-Process -Id $full.Id -Force; Start-Sleep 4; Wide "m-fullscreen-over"; Check "and comes back" (Logged "Fullscreen app gone on the monitor at $x2,$y2")
# Live glass, following the mouse
$np = Start-Process charmap -PassThru; Start-Sleep 2; Setting "GlassShows" "screen"; Setting "DockMonitor" "follow"; Start-Sleep 2
[W]::SetCursorPos($x2 + 300, $y2 + $h2 - 1) | Out-Null; for ($k = 0; $k -lt 15; $k++) { [W]::mouse_event(1,1,0,0,[UIntPtr]::Zero); [W]::SetCursorPos($x2 + 300, $y2 + $h2 - 1) | Out-Null; Start-Sleep -Milliseconds 100 }
Start-Sleep 2; Check "one dock follows the mouse" (Logged "Dock moved to the monitor at $x2,$y2")
[W]::Keys(0x2C); Start-Sleep -Milliseconds 300; Wide "m-follow"; [W]::Keys(0x1B); Start-Sleep 3
# The second screen is unplugged and plugged in again
Setting "DockMonitor" "all"; Setting "GlassShows" "wallpaper"
Push-Location $idd; & .\deviceinstaller64.exe enableidd 0 | Out-Host; Pop-Location; Start-Sleep 7
"screens: $((Screens) -join ' | ')"; Wide "m-unplugged"; Check "one dock is left" ($null -eq (Item "^On2 "))
Push-Location $idd; & .\deviceinstaller64.exe enableidd 1 | Out-Host; Pop-Location; Start-Sleep 9
"screens: $((Screens) -join ' | ')"; Wide "m-replugged"; Check "and it is back with the screen" ($null -ne (Item "^On2 Launcher"))
}
}

Check "the wallpaper loads" (-not (Logged "Wallpaper could not"))
Check "no effect failed" (-not (Select-String -Path "$dir\log.txt" -Pattern "Effects failed|could not start|Effects:|Screen picture" -Quiet))

schtasks /Query /TN Glar /FO LIST | Out-Host
Check "sign-in task" ($LASTEXITCODE -eq 0)
Check "still runs" (-not $p.HasExited)
Copy-Item "$dir\*" $out -Force
Get-Content "$dir\log.txt"
if ($script:failed.Count) { "failed: $($script:failed -join '; ')"; exit 1 }
