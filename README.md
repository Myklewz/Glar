<div align="center">

<img src="docs/hero.svg" alt="Glar: real glass for your Windows desktop" width="100%">

<br>

[![Release](https://img.shields.io/github/v/release/myklewz/glar?style=for-the-badge&color=ff4fa3&label=release&labelColor=1a0d33)](https://github.com/myklewz/glar/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/myklewz/glar/build.yml?branch=dev&style=for-the-badge&label=build&labelColor=1a0d33)](https://github.com/myklewz/glar/actions)
[![Last commit](https://img.shields.io/github/last-commit/myklewz/glar/dev?style=for-the-badge&color=7b5cff&labelColor=1a0d33)](https://github.com/myklewz/glar/commits/dev)
<br>
![Windows 10 & 11](https://img.shields.io/badge/Windows-10_%26_11-2de2ff?style=for-the-badge&logo=windows11&logoColor=white&labelColor=1a0d33)
![.NET 8](https://img.shields.io/badge/.NET-8-b9a8ff?style=for-the-badge&logo=dotnet&logoColor=white&labelColor=1a0d33)
![Direct3D 11](https://img.shields.io/badge/Direct3D-11-ffb02e?style=for-the-badge&labelColor=1a0d33)
![UI frameworks used](https://img.shields.io/badge/UI_frameworks-0-3ddc84?style=for-the-badge&labelColor=1a0d33)

### Your taskbar is a grey strip. This is a slab of glass.

Glar replaces the Windows taskbar with a floating dock that **bends light like real glass**.
It isn't blur or a frosted texture: every pixel is bent by Snell's law on your graphics card, live, over whatever is behind it.

**[⬇️ Download](https://github.com/myklewz/glar/releases/latest)** · **[✨ Features](#-everything-it-does)** · **[🔬 How the glass works](#-how-the-glass-works)** · **[🧞 The genie](#-the-genie)** · **[🎮 Games](#-games-are-sacred)** · **[⌨️ Shortcuts](#%EF%B8%8F-shortcuts)** · **[❓ FAQ](#-faq)**

</div>

<br>

<div align="center">
<img src="docs/dock.png" alt="The dock over a dusk wallpaper" width="92%">
<br><sub><i>The real glass shader, rendered over a wallpaper. The icons tint the glass around them in their own colour.</i></sub>
</div>

<br>

> [!TIP]
> **Ten-second version:** download `Glar.exe`, run it, click **Install**. Your taskbar steps aside, the glass appears and the
> Windows key opens a glass launcher. Uninstalling puts everything back exactly as it was.

---

## 🧞 The genie

Minimise a window and it **pours into its dock icon**. The icon tips forward like the lid of a folder, the window slides
into the glowing pocket behind it, and the lid snaps shut with a little bounce. Restore it from the dock and the
whole thing plays in reverse.

<div align="center">
<img src="docs/genie.png" alt="A window pouring into its dock icon, in four steps" width="100%">
<br><sub><i>Four frames of the same funnel the app draws: the bottom edge reaches for the icon first, the sides bend, then everything follows it in.</i></sub>
</div>

<br>

- Works on **every monitor**: a window on the next screen flies across to the dock.
- **No flicker:** the moment you press a minimise button, Glar slips an identical picture of the window on top. The
  real window drops away underneath it, so you never see a frame of what's behind.
- Pictures of minimised windows **survive screen sleep and locking**.
- Windows' own minimise animation is turned off while Glar runs and **put back when it quits**, even after a crash.

---

## ✨ Everything it does

<table>
<tr>
<td width="33%" valign="top">

### 🪟 The dock
- Floating glass with your pinned apps, open apps and the tray
- Icons **swell in a wave** under the mouse
- Running dot, active bar, and an **amber pulse** for apps that want attention
- **Live window previews** on hover; slide along and they follow
- **Scroll** over an app to flip through its windows
- Drag to reorder; drag off the dock to unpin
- An app keeps **hopping until its window appears**

</td>
<td width="33%" valign="top">

### 🔎 The launcher
- <kbd>⊞ Win</kbd> opens it, **reliably** (Start doesn't pop up, and <kbd>Win</kbd>+<kbd>E</kbd>/<kbd>D</kbd>/… still work)
- Every app from Start in a glass grid
- Type and it becomes a ranked list:
  - 🧮 `15% of 80` → answer, <kbd>Enter</kbd> copies it
  - 🔤 `vsc` → Visual Studio Code (initials work)
  - 🪟 open windows by title
  - ⚙️ `dark mode`, `wifi`, `uninstall`
  - 📄 recent files and your libraries
  - 🌐 web search
- <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> runs as administrator

</td>
<td width="33%" valign="top">

### 🌊 Living glass
- A **lens** swells under the mouse
- The rim **catches the light** near the pointer
- A click sends a **ripple** through the glass
- Each icon **tints the glass** with its own colour
- All of it can be switched off in Settings if you like your glass still

</td>
</tr>
<tr>
<td valign="top">

### 🎵 Now playing
- The player's icon **wears the album art** and a progress bar
- Its previews start with ⏮ ⏯ ⏭
- The volume panel has a now-playing card with album art

</td>
<td valign="top">

### 🗂️ Folder stacks
- Pin a folder (Downloads, say) and it opens as a **glass grid** of its newest files, with thumbnails
- Drag files **out** into any app, or **in** to move/copy them
- Drop files on an app's icon to **open them with it**
- Hold a drag over a running app and its window **comes forward**

</td>
<td valign="top">

### 🧭 The rest
- **Background apps**: tray icons as sharp glass tiles
- **Wi‑Fi, volume, battery, clock** panels, all in the same glass
- **Jump lists**: an app's recent files, right on its menu
- <kbd>Win</kbd>+<kbd>1</kbd>…<kbd>9</kbd> like the taskbar
- **Multi-monitor**: push the mouse to the bottom of another screen and the dock moves there, **portrait screens included**
- 🇬🇧 🇫🇷 🇪🇸 🇵🇹 🇩🇪 five languages, following Windows

</td>
</tr>
</table>

### Glar vs. the stock taskbar

| | Windows taskbar | **Glar** |
| --- | :---: | :---: |
| Material | flat / Mica blur | **refracting glass with a bevel, dispersion and reflections** |
| Minimise animation | a shrinking rectangle | **🧞 genie into the icon** |
| Icons react to the mouse | – | **magnify in a wave** |
| Glass reacts to the mouse | – | **lens, rim light, ripple** |
| Album art on the player's icon | – | ✅ |
| Calculator, settings and files in the launcher | partly | ✅ |
| Folder stacks with drag in/out | – | ✅ |
| Gets out of the way of games | – | **✅ fully: no hooks, no capture** |
| Cost when nothing moves | – | **redraws only when the screen behind it changes** |

---

## 🔬 How the glass works

Windows won't show an app what's behind its own window, and its built-in blur only smears. **It can't bend light.**
So Glar builds the whole thing itself, on the graphics card:

```mermaid
flowchart LR
    A["🖥️ Desktop Duplication<br/><sub>the screen, as a GPU texture</sub>"] --> B["🙈 WDA_EXCLUDEFROMCAPTURE<br/><sub>Glar is invisible to its own capture</sub>"]
    B --> C["🔷 Glass shader<br/><sub>bevel · Snell · dispersion · Fresnel</sub>"]
    C --> D["✍️ Direct2D + DirectWrite<br/><sub>icons and text, ink adapts to brightness</sub>"]
    D --> E["🪄 DirectComposition<br/><sub>per-pixel transparency, animated</sub>"]
    E --> F["✨ your screen"]
```

Each panel is treated as a **real slab of glass** with a polished, rounded edge. Its surface height, measured from the edge
(with $s$ the distance in from the edge as a fraction of the bevel, and $T$ the thickness), is

$$h(s) = T\,\bigl(1-(1-s)^{4}\bigr)^{0.4}$$

which flattens out smoothly into the middle, so there's no visible crease where the bevel ends. Every pixel then looks
**through** that surface: the surface normal comes from the slope of $h$, and the view ray bends by Snell's law,

$$n_1 \sin\theta_1 = n_2 \sin\theta_2,\qquad n_{\text{glass}} = 1.5$$

Red, green and blue each get a **slightly different index** (a Cauchy-style spread), so the very edge shows a thin
rainbow fringe, the way a prism does. Reflections follow **Schlick's Fresnel approximation**,

$$F(\theta) = F_0 + (1-F_0)\,(1-\cos\theta)^5,\qquad F_0 = 0.04$$

so the glass mirrors more at grazing angles, near the rim, and barely at all face-on.

<div align="center">
<table>
<tr>
<td align="center"><img src="docs/lens.png" alt="A large glass panel over a busy desktop" width="100%"><br><sub><b>A big panel over a busy desktop.</b> Look at the top edge: the window behind it is magnified and <i>flipped</i> by the rim, as a real lens does.</sub></td>
<td align="center" width="38%"><img src="docs/rim.png" alt="Close-up of the rim" width="100%"><br><sub><b>The rim, up close:</b> "Window 5" upside down inside the bevel, plus the thin colour fringe.</sub></td>
</tr>
</table>
</div>

<details>
<summary><b>🧪 The rest of the recipe</b></summary>

<br>

- **Ink that adapts.** The brightness behind each panel is measured on the GPU (a tiny 16×16 read-back), and text and
  icons switch between light and dark to stay readable.
- **Text tuned for glass.** Greyscale text on a see-through surface comes out pale and thin with Windows' defaults,
  so Glar sets its own contrast and gamma, uses Segoe UI Variable's optical sizes, and gives every line a soft
  contact shadow.
- **Idle is idle.** Desktop Duplication reports *which rectangles* of the screen changed. A panel only redraws when
  something changed behind it, or when it is animating, and hidden panels hand their GPU memory back after 8 seconds.
- **Portrait monitors.** Rotated screens are captured sideways; Glar turns the picture upright on the GPU first.
- **When capture fails** (some multi-GPU setups), the glass bends your wallpaper instead of going blank.
- **Single thread, no framework.** One message loop, raw Win32, Direct3D 11, Direct2D, DirectWrite and
  DirectComposition. No WPF, no WinUI, no Electron.

</details>

---

## 🎮 Games are sacred

> [!IMPORTANT]
> The moment **any** app goes fullscreen on the dock's monitor (a game, F11 in a browser, a video, a presentation), Glar
> disappears at once, **even if you're working on the other monitor**. While it's gone it:
>
> - 🛑 **stops capturing the screen** completely;
> - 🖱️ **removes its keyboard and mouse hooks**, so it neither watches nor sends a single keystroke (nothing for an anti-cheat to see);
> - ⊞ **gives the Windows key back** to Windows;
> - 🧞 **sits the genie out**.
>
> It comes back when you leave fullscreen. A *maximised* window isn't fullscreen: there the dock slides out of the way
> and comes back when you push the mouse against the bottom edge.

**The dock and maximised windows:** only windows that actually reach down to the dock count. A dialog floating over a
maximised app doesn't bring the dock back, a normal window down by the dock keeps it in front, and apps that fill the
screen in their own way count as maximised. The answer has to hold for a moment before anything moves, so opening and
closing windows never makes it jump.

---

## ⌨️ Shortcuts

| Keys | What happens |
| --- | --- |
| <kbd>⊞ Win</kbd> | Open or close the launcher |
| <kbd>⊞ Win</kbd> + <kbd>1</kbd> … <kbd>9</kbd>, <kbd>0</kbd> | Open or switch to the 1st…10th app on the dock |
| <kbd>Shift</kbd> + click, or middle-click | New window of that app |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + click | Run as administrator (dock **and** launcher) |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>Enter</kbd> | Run the selected launcher result as administrator |
| Scroll over an app | Flip through its windows |
| Scroll over the volume icon | Change the volume |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>S</kbd> | Screenshot with the glass in it, saved to `Pictures\Glar\` |
| <kbd>Esc</kbd> | Close the launcher or Settings |

---

## 🚀 Install

**Requires** Windows 10 version 2004 (May 2020) or newer, or Windows 11.

1. Grab **`Glar.exe`** from **[Releases](https://github.com/myklewz/glar/releases/latest)**.
2. Run it. The exe isn't signed yet, so SmartScreen may warn you: **More info → Run anyway**.
3. The welcome window offers **Install**:
   - per-user, **no admin rights**, into `%LOCALAPPDATA%\Programs\Glar`
   - a Start menu entry, start with Windows, and an entry in *Settings › Apps › Installed apps*
   - or just **Try it** without installing anything

**Updates** arrive by themselves: Glar checks the Releases page a minute after it starts and every six hours, downloads in
the background and switches over on the next start (or right away from Settings).

> [!NOTE]
> **Used to be called Glass Dock?** The first start under the new name moves your settings, pins and install over and
> tidies up the old name's leftovers. Older copies update themselves straight into Glar.

<details>
<summary><b>🛠️ Build it yourself</b></summary>

<br>

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). It builds on Windows, and even on Linux
or macOS (cross-targeting Windows):

```powershell
cd src/Glar
dotnet run -c Release
```

The CI publishes a single self-contained exe:

```powershell
dotnet publish src/Glar/Glar.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o out
```

Push a tag like `v1.2.0` and the workflow publishes a GitHub release that every installed copy updates to.

</details>

---

## 🎛️ Make it yours

Right-click the dock → **Settings** (or the gear in the launcher). On/off tiles at the top, pickers and sliders below:

| General | Look |
| --- | --- |
| Start with Windows · Replace the taskbar · Windows key opens the launcher · Collect background app icons · Show in screen capture · Updates · Language · Which monitor · When to hide | Living glass · Genie effect · Glass style (*clear*, *frosted*, *milky*) · Icon size · Magnification · Refraction · Advanced glass look |

Everything lives in `%APPDATA%\Glar\`. **`glass.json`** holds the full optics and **reloads live while you edit it**:

<details>
<summary><b>🔩 Every glass.json knob</b></summary>

<br>

| Key | What it does |
| --- | --- |
| `ThicknessDip` | How thick the slab is: thicker = stronger lensing at the rim |
| `BevelDip` | Width of the rounded edge; `-1` = fully rounded |
| `Ior` | Index of refraction: 1.5 window glass, 1.33 water, 2.4 diamond 💎 |
| `Refraction` | Overall bending strength |
| `Dispersion` | The rainbow fringe, 0–1 |
| `DockFrost` | Blur: 0 = crystal clear (all panels use it) |
| `DockTint` | Lift toward the tint colour |
| `TintColor` | `#FFFFFF` for milky glass, near black for smoked glass |
| `Saturation` | Colour richness, 1 = unchanged |
| `Reflection`, `Specular` | Surface reflection and highlight |
| `Sheen` | A soft gloss across the top |
| `RimLight` | A bright line traced just inside the edge |
| `ShadowAlpha`, `ShadowRadiusDip` | The drop shadow |
| `LightAngleDeg` | Where the light comes from (250 = top-left) |

</details>

There's also a **browser playground**: `preview/index.html` runs the very same glass shader in WebGL, with a slider for
every knob. After editing `Shaders/GlassCore.hlsli`, `python3 tools/sync_preview.py` copies it over.

---

## ❓ FAQ

<details>
<summary><b>Why can't my screenshot tool / OBS / Discord see the dock?</b></summary>

<br>

On purpose: Glar hides from screen capture so it can see *behind* itself, otherwise the glass would bend its own
reflection forever. Turn on **Show in screen capture and streams** in Settings and it appears in Discord, OBS and
screenshots; the glass then bends your wallpaper instead of the live screen. Or press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>S</kbd>
for a screenshot with the glass drawn in.

</details>

<details>
<summary><b>Will an anti-cheat flag it?</b></summary>

<br>

In fullscreen games Glar has no hooks installed, captures nothing and sends nothing. See [🎮 Games are sacred](#-games-are-sacred).

</details>

<details>
<summary><b>What happens to my real taskbar?</b></summary>

<br>

Glar turns on Windows' own *Automatically hide the taskbar* and keeps it out of sight, so windows use the whole screen
and slide under the glass. Your original setting is saved and restored when Glar quits, and a tiny **watchdog
process** restores it even if Glar crashes. Worst case: `Glar.exe --restore-taskbar`, or restart *Windows Explorer*
in Task Manager.

</details>

<details>
<summary><b>It crashed. Now what?</b></summary>

<br>

The watchdog brings the taskbar back, writes what happened (exit code, stack trace and the Windows error events) into
`%APPDATA%\Glar\log.txt` and `crash-details.txt`, and restarts Glar once in a careful **safe mode**. Send those two
files along with a bug report.

</details>

<details>
<summary><b>How do I quit or uninstall?</b></summary>

<br>

Right-click an empty spot on the dock → **Quit Glar**. To uninstall: *Settings › Apps › Installed apps › Glar*. The
taskbar and Windows' minimise animation come back, and your settings stay in `%APPDATA%\Glar\` in case you return.

</details>

<details>
<summary><b>Known limits</b></summary>

<br>

- A window restored with <kbd>Alt</kbd>+<kbd>Tab</kbd> or minimised with <kbd>Win</kbd>+<kbd>Down</kbd> can skip the genie or flicker (Windows doesn't announce those early enough).
- A window that was already minimised before Glar started has no picture yet, so its first restore isn't animated.
- If something covered part of a window when it minimised, that part shows in its genie.
- The exe isn't code-signed yet, so SmartScreen asks once.

</details>

---

## 🧬 Under the hood

```text
src/Glar
├── Engine/          the glass: capture, shaders, composition, the genie
│   ├── GlassEngine.cs     Direct3D 11 device, panels, backdrop, ink
│   ├── DesktopCapture.cs  Desktop Duplication, change tracking, portrait screens
│   ├── Genie.cs           minimise and restore animations
│   └── DrawContext.cs     Direct2D/DirectWrite drawing, 3D icon tilt
├── Shaders/
│   ├── GlassCore.hlsli    the glass maths (shared with the browser preview)
│   └── Genie.hlsl         the funnel
├── UI/              the dock, launcher, panels and settings
├── Shell/           taskbar, tray, windows, installer, updater, crash reports
├── Search/          the launcher's calculator, file index and settings index
└── App.cs           one message loop that runs it all
```

<div align="center">

<br>

**If this made your desktop a little more beautiful, leave a ⭐**

<sub>Glar: glass, but it actually bends.</sub>

</div>
