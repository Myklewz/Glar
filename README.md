<div align="center">

<img src="docs/icon.png" width="96" alt="">

<h1>Glar</h1>

A dock for Windows, made of glass that actually bends light.

<a href="https://github.com/myklewz/glar/releases/latest"><img src="https://img.shields.io/github/v/release/myklewz/glar?style=flat-square&label=release&color=4d8fff" alt="Latest release"></a>
<a href="https://github.com/myklewz/glar/releases"><img src="https://img.shields.io/github/downloads/myklewz/glar/total?style=flat-square&color=4d8fff" alt="Downloads"></a>
<img src="https://img.shields.io/badge/Windows-10%20%C2%B7%2011-4d8fff?style=flat-square" alt="Windows 10 and 11">
<img src="https://img.shields.io/badge/languages-5-4d8fff?style=flat-square" alt="Five languages">

<br><br>

<a href="https://github.com/myklewz/glar/releases/latest"><b>Download</b></a>
&nbsp;&nbsp;·&nbsp;&nbsp;
<a href="https://myklewz.github.io/Glar/"><b>See it bend</b></a>
&nbsp;&nbsp;·&nbsp;&nbsp;
<a href="#the-glass">How the glass works</a>
&nbsp;&nbsp;·&nbsp;&nbsp;
<a href="#install">Install</a>
&nbsp;&nbsp;·&nbsp;&nbsp;
<a href="#building">Build</a>

<br><br>

<img src="docs/hero.webp" alt="A window minimising into its icon on Glar's glass dock, then coming back out" width="100%">

</div>

<br>

Glar replaces the Windows taskbar with a floating dock. The dock isn't blurred or tinted to look like glass: it is
rendered as a thick, polished slab, and everything behind it is refracted through that slab on the graphics card.
Windows slide underneath it, the rim lenses and flips what passes below, and the edge splits light into a faint
spectrum the way real glass does.

Around that sits everything a taskbar should do, and a few things it never did.

<table>
<tr>
<td width="33%" valign="top"><b>Real refraction</b><br><sub>The live screen bent through a glass slab on the GPU, with dispersion and Fresnel reflection. Not a blur.</sub></td>
<td width="33%" valign="top"><b>Controls made of glass</b><br><sub>Buttons and sliders rise out of the panel's own glass and bend the light at their edges.</sub></td>
<td width="33%" valign="top"><b>Minimise into the dock</b><br><sub>Windows pour into their icon, which opens like a lid, and come back out of it.</sub></td>
</tr>
<tr>
<td valign="top"><b>Control Center</b><br><sub>Wi‑Fi, Bluetooth, do not disturb, night light, brightness and volume, one click from the dock.</sub></td>
<td valign="top"><b>A launcher that knows Windows</b><br><sub>Apps, files, maths, and settings found by what you type: <i>gpu</i>, <i>cmd</i>, <i>hz</i>, <i>uninstall</i>.</sub></td>
<td valign="top"><b>Invisible to games</b><br><sub>Fullscreen means Glar is gone: no capture, no hooks, nothing drawn over the game.</sub></td>
</tr>
</table>

<br>

## The glass

Windows doesn't let an app see what's behind its own window, and its built-in materials can only blur. So Glar
captures the screen itself with Desktop Duplication, keeps its own windows out of that capture, and shades every
panel as a physical object:

- **Shape.** A rounded bevel whose height eases smoothly into the flat middle, so there's no crease where the edge ends.
- **Refraction.** Each pixel looks through that surface and bends by Snell's law, with the index of window glass (1.5).
- **Dispersion.** Red, green and blue bend by slightly different amounts, which draws a thin spectrum along the rim.
- **Reflection.** A Fresnel term makes the surface mirror more at grazing angles, catching a highlight on its lit side.
- **Ink.** The brightness behind each panel is measured continuously, and text and icons switch between light and dark to stay legible.

<table>
<tr>
<td width="62%"><img src="docs/lens.png" alt="A large glass panel over a busy desktop"></td>
<td><img src="docs/rim.png" alt="Close-up of the rim"></td>
</tr>
<tr>
<td><sub>A large panel over a busy desktop. Along the top edge, the window behind is magnified and flipped by the rim.</sub></td>
<td><sub>The rim up close: the text upside down inside the bevel, and the spectrum at the edge.</sub></td>
</tr>
</table>

The glass is alive, too. It swells into a lens under the pointer, the rim lights up where the pointer is near, a click
sends a ripple through it, and each icon tints the glass around it with its own colour. All of it redraws only when
something behind the glass or on it changes; when nothing moves, it draws nothing.

<br>

## Controls made of glass

<table>
<tr>
<td width="50%"><img src="docs/control-center.png" alt="Control Center: glass tiles, switches and sliders over a window and the wallpaper"></td>
<td valign="top">

Most apps draw their buttons on top of the glass. In Glar the buttons are the glass.

Every panel tells the shader where its controls are, and the slab rises under each one: a rounded step with its own
bevel, so light bends at the button's edge exactly as it does at the panel's rim, and a soft shadow falls on the glass
around it. Switches that are on turn the glass itself into the accent colour. Text fields and slider tracks do the
opposite and sink in.

<img src="docs/controls.png" alt="Close-up: a switch and a tile raised out of the glass, with the window behind bent along their edges">
<sub>Up close: the window behind bends along the edge of each tile and switch.</sub>

</td>
</tr>
</table>

<br>

## Minimise

<img src="docs/genie.png" alt="A window pouring into its dock icon, in four steps" width="100%">

A minimised window pours into its icon. The icon tips forward like the lid of a folder, the window slides into the
pocket behind it, and the lid closes. Restoring from the dock plays it backwards. It works across monitors, and the
window's picture is taken the instant the minimise button is pressed, so there is never a frame of empty desktop
in between.

<br>

## Everything breaks

Ordinary things have consequences, if you want them to. At first only the two black holes are on: the bin and shutting down.
Right-click the dock and choose *Effects* to switch on the others, one by one or all at once.

<img src="docs/effects.png" alt="A closed window shattering, the desktop torn into a black hole at shutdown, a frozen app turned to stone, and a deleted photo in the shredder" width="100%">

| You | It |
| --- | --- |
| Close a window | shatters like glass, starting where you clicked |
| Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Z</kbd> | flies back together, and the app opens again in the same place |
| Fling a window and let go | bounces off the edges of the screen and the dock, and knocks other windows away. Throw it hard enough, twice, and it breaks |
| Wait for an app that has stopped answering | turns to stone; the stone falls off if the app comes back |
| *Force quit* it from the dock | is shaken, glows, and is crushed into a ball |
| Delete a file, anywhere in Windows | goes through a shredder |
| Drop files on the dock's bin | are swallowed by a black hole |
| Empty the bin from the dock | is pressed into a cube of scrap |
| Pin an app | is stamped into the dock, red hot |
| Uninstall an app from the dock | turns to dust and blows away |
| Lock the PC from the launcher | disappears behind two slabs that slam shut |
| Shut down or restart from the launcher | is pulled into a black hole, dock and all |

A window only breaks once it has really closed: if the app asks about unsaved work, it stays whole. Undo brings back the app,
its place and, where the app was started with one, its file; it can't bring back work that was never saved. With several
monitors, each effect plays on the one it belongs to, and locking or shutting down takes all of them. Nothing plays over a
fullscreen game.

<br>

## The dock

<p align="center"><img src="docs/dock.png" alt="The dock" width="78%"></p>

- Pinned and running apps, a launcher button, background apps, keyboard layout and the clock, with a sliver at the
  end that shows the desktop.
- Network, volume and battery sit together as one button that opens **Control Center**: Wi‑Fi, Bluetooth,
  do not disturb, night light, brightness and volume, with arrows into the Wi‑Fi list and the sound panel.
- Switching keyboard layout, turning a switch on or off, changing the audio device or ejecting a drive shows a short
  confirmation in the glass above the dock.
- The Recycle Bin appears while you drag files over the dock. Settings can keep it there for good; right-click it to empty it.
- Icons magnify in a wave under the pointer. A dot marks a running app, a bar the active one.
- Rest on an app to see live previews of its windows. Scroll over it to flip between them.
- Hold <kbd>Ctrl</kbd> and scroll over an app to change the volume of that app alone.
- The player you're listening to wears its album art and a progress bar on its icon.
- An app's menu holds its recent files, from Windows' own jump lists.
- *Mini window*, in an app's menu, shrinks a window to a small live tile that stays on top: drag it anywhere, scroll to
  resize it, double-click it to get the window back.
- Drag files over the dock and a phone appears: drop them on it and scan the code to download them over your Wi‑Fi. Only
  those files are shared, directly from your PC, and the link ends after ten minutes.
- Drag an app out of the launcher, or drop a shortcut anywhere on the dock, to pin it; files and folders too, between the icons. Drop files on the
  middle of an app's icon to open them with it.
- Pinned folders open as stacks: a grid of their newest files that you can drag out of, or into.
- Over a maximised window the dock steps aside, and returns when the pointer touches the bottom of the screen.
- It sits at the bottom, the top, the left or the right of the screen, as you like.
- On several monitors it follows you: push the pointer against the bottom of another screen and it moves there. Settings can
  put a dock on every screen instead.

## Extras

Right-click the dock and choose *Extras*. What changes how Windows works is off until you switch it on.

- **Glass Alt+Tab:** every open window as a live picture, the last one used first. Arrows and the mouse work too,
  <kbd>Del</kbd> closes a window, <kbd>Esc</kbd> leaves everything as it was.
- **Music player:** pull the album cover out of the sound panel and it becomes a player that floats anywhere, lit in the
  cover's colours. Scroll to resize it. With lyrics on, the line being sung stays in the middle; click a line to go there.
- **Album colours:** the dock, every panel and the accent colour take the colours of the cover, and the dock moves with the
  music.
- **Notch:** a drop of glass at the top of the screen while music plays or a timer runs. Point at it and it opens. It can
  show new notifications too.
- **Timers:** type *timer 12* or *1h 30m* in the launcher, or pick one from the notch or the dock's menu.
- **Clipboard history:** <kbd>Win</kbd> + <kbd>V</kbd> shows the texts, pictures and files you copied. Type to search,
  <kbd>Enter</kbd> pastes. It stays in memory and is gone when Glar closes, except what you pin; what password managers
  mark as private is left out.
- **Modes:** one click changes Windows' colours, notifications, night light, volume, brightness and music and opens apps;
  a second click puts it all back. Four are there to start with; change them or make your own.
- **Your own icons:** a picture or a GIF as the launcher button, or for any app on the dock.
- The clock with seconds, minimised apps paler than the rest, and icons that hop when an app wants something.

## The launcher

The Windows key opens it, reliably, without Start appearing, and with every other Windows shortcut left working.
It shows all your apps; typing turns it into a single ranked list of apps (by name, word or initials), open
windows, Windows settings pages and tools, recent and personal files, a calculator answer and a web search.
Settings are found by what you type, the way Windows search finds them: "gpu" brings up Graphics, Device Manager
and the DirectX diagnostic tool; "hz" the refresh rate; "uninstall" Installed apps.

## Panels

Every panel is the same glass as the dock, and glides to its new size when a list opens or closes.

- **Control Center:** Wi‑Fi, Bluetooth, do not disturb and night light as tiles, screen brightness and volume.
- **Sound:** volume, the output device and the microphone (mute it, or pick another), and the song playing, with a
  position you can drag.
- **Wi‑Fi and Bluetooth:** nearby networks to join, with a password field, and your paired devices.
- **Calendar:** the month, and your next appointments where Windows shares them.
- **Background apps:** tray apps, and USB drives with an Eject button.

## Games

When anything goes fullscreen, a game, a video, a presentation, the dock on that monitor leaves completely; docks on other
monitors stay. While you play, Glar stops capturing that screen, removes its keyboard and mouse hooks so it neither sees nor sends any input, and hands
the Windows key back. Nothing is drawn over the game. It returns when you leave
fullscreen.

<br>

## Boss key

<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>B</kbd> covers every screen with a quarterly budget and mutes the sound; the same keys bring
everything back. Your windows are only covered, never closed or moved, and you can type into the spreadsheet.

<br>

## Install

Glar runs on Windows 10 (version 2004 or later) and Windows 11.

1. Download `Glar.exe` from the [latest release](https://github.com/myklewz/glar/releases/latest).
2. Run it. The program isn't code-signed yet, so SmartScreen may ask first: *More info*, then *Run anyway*.
3. Choose *Install* in the welcome window, or *Just try it* to run it without installing.

Installing is per user and needs no administrator rights. Glar goes to `%LOCALAPPDATA%\Programs\Glar`, starts with
Windows, and appears in *Settings › Apps › Installed apps*, where it can be uninstalled. It keeps itself up to date
from the releases page. After installing, [a page with everything it does](https://myklewz.github.io/Glar/) opens once in your browser. Uninstalling restores the Windows taskbar and minimise animation exactly as they were.

## Shortcuts

| | |
| --- | --- |
| <kbd>Win</kbd> | Open the launcher |
| <kbd>Win</kbd> + <kbd>1</kbd>…<kbd>9</kbd> | Open or switch to an app on the dock |
| <kbd>Shift</kbd> + click, middle click | Open a new window |
| <kbd>Ctrl</kbd> + scroll | Change the volume of one app, over its icon on the dock |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + click | Run as administrator, from the dock or the launcher |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>Enter</kbd> | Run the launcher's selection as administrator |
| <kbd>Alt</kbd> + <kbd>Tab</kbd> | The glass window switcher, if it is on in *Extras* |
| <kbd>Win</kbd> + <kbd>V</kbd> | The clipboard history, if it is on in *Extras* |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>S</kbd> | Screenshot with the glass included, saved to `Pictures\Glar` |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Z</kbd> | Undo closing a window |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> | Shrink the window in use to a mini window |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> | Boss key: a dull spreadsheet covers everything and the sound goes off; press again to go back |

## Settings

Right-click the dock and choose *Settings*. Among the switches there: the Recycle Bin on the dock, the minimise
animation, and *Run as administrator*, which starts Glar elevated at sign-in so it can also restore windows that run
as administrator (Windows doesn't let a normal app touch those). Apps you open from an elevated Glar still start with
your normal rights. Everything is stored in `%APPDATA%\Glar`. The file `glass.json` there
describes the glass itself and is reloaded the moment it changes, so the look can be tuned live:

<details>
<summary><code>glass.json</code></summary>

<br>

| Key | |
| --- | --- |
| `ThicknessDip` | Thickness of the slab; thicker glass lenses more strongly at the rim |
| `BevelDip` | Width of the rounded edge, or `-1` for fully rounded |
| `Ior` | Index of refraction: 1.5 for glass, 1.33 for water, 2.4 for diamond |
| `Refraction` | Overall strength of the bending |
| `Dispersion` | Strength of the spectrum at the rim, 0 to 1 |
| `DockFrost` | Blur, 0 for perfectly clear |
| `DockTint`, `TintColor` | How far the glass leans toward a colour: white for milky, near black for smoked |
| `Saturation` | Colour intensity of what's seen through the glass |
| `Reflection`, `Specular` | Surface reflection and highlight |
| `Sheen`, `RimLight` | A soft gloss across the top, a fine line just inside the edge |
| `ShadowAlpha`, `ShadowRadiusDip` | The shadow beneath the glass |
| `LightAngleDeg` | Direction of the light |

</details>

`preview/index.html` runs the same glass shader in a browser, with a control for every value. The website in `docs`
uses it too; `tools/sync_preview.py` copies the shader to both.

## Screen capture

To see behind itself, Glar hides from recordings and streams. *Glass shows* in Settings decides that:

| | The glass bends | In recordings, Discord and OBS |
| --- | --- | --- |
| **Live screen** | whatever is behind it, live | hidden |
| **Wallpaper** | your wallpaper | visible |
| **One colour** | a colour you pick | visible |

Screenshots taken with <kbd>Print Screen</kbd> or <kbd>Win</kbd> + <kbd>Shift</kbd> + <kbd>S</kbd> include the dock in every mode;
*Show in screenshots* turns that off.

## Building

With the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```
cd src/Glar
dotnet run -c Release
```

Raising the version in `version.txt` on `main` builds a single self-contained executable and publishes it as a
release, which installed copies then update to.

## Notes

- If the Windows taskbar ever stays hidden, run `Glar.exe --restore-taskbar`. A watchdog normally does this for you,
  even after a crash, and records what happened in `%APPDATA%\Glar\log.txt`.
- Windows restored with <kbd>Alt</kbd>+<kbd>Tab</kbd>, or minimised with <kbd>Win</kbd>+<kbd>Down</kbd>, may skip the
  minimise animation.
- A window already minimised before Glar started has no picture yet, so its first restore isn't animated.
- With lyrics switched on, the title and artist of the song playing go to [lrclib.net](https://lrclib.net), a free
  collection of lyrics, to look them up. Nothing is sent while they are off.
