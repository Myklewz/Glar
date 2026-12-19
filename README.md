# Glass Dock

A taskbar replacement for Windows, made of glass that bends light like the real
thing.

## What it does

- **Dock**: a floating strip of clear glass at the bottom of the screen. It
  holds the launcher button, your pinned and open apps, and the tray. Icons under
  the mouse swell in a wave, and they always stay inside the glass.
  - Over a maximised window the dock gets out of the way (or always, or never:
    your choice in Settings). Push the mouse against the bottom of the screen
    to bring it back.
  - A dot marks apps that are running. The active app gets a bar, and an app
    that wants attention pulses amber.
  - Rest the mouse on a running app to see live previews of its windows. Slide
    along the dock and they follow.
  - Click an app to open, switch to or minimise it.
  - Middle-click opens a new window.
  - Right-click shows its windows, its **recent files** (from Windows' jump
    lists, opened in that app), *Pin/Unpin*, *Run as administrator*, *Open file
    location* and *Close*.
  - **Folder stacks**: pin a folder (right-click the dock → *Add Downloads
    stack*, or drop any folder on it). Clicking it opens a glass grid of its
    newest files with thumbnails; click to open, drag them out into any app,
    or drop files onto the stack to move or copy them in.
  - Drag a pinned icon to reorder it. Drag it up off the dock to unpin it.
- **Launcher**: press the **Windows key** or click the grid button.
  - It shows every app from Start in a glass grid. Type and it becomes a
    ranked list:
    - a calculator answer ("12*8", "15% of 80", "2^10"); Enter copies it;
    - apps, by name, word or initials ("vsc" → Visual Studio Code);
    - open windows, by title;
    - Windows settings pages ("wifi", "dark mode", "uninstall");
    - your recent files and what's in Desktop, Documents, Downloads, Pictures,
      Music and Videos;
    - a web search.
  - Arrows and Enter open the selected result.
  - Right-click an app to pin it, run it as admin or open its folder.
  - The bottom bar has your account, Settings and Power (*Lock*, *Sleep*,
    *Sign out*, *Restart*, *Shut down*).
- **Background apps** (the ^ button): the tray icons of Steam, Discord, NVIDIA
  and the rest, as a grid of glass tiles; the header names the one under the mouse.
  - Click one to open it.
  - Right-click for *Open*, the app's own menu, or *Quit*.
- **Tray**:
  - Wi‑Fi: name, signal and internet status, with links to settings.
  - Volume: slider and mute, a now-playing card with album art and
    play/pause/next, and the mouse wheel over the icon changes the volume.
  - Battery, on laptops.
  - Clock and date, with a calendar.
- **Drag and drop**:
  - Drop files on an app in the dock to open them with it (desktop and Store
    apps). Links dragged from a browser open too.
  - Hold a drag over a running app and its window comes forward, so you can
    drop straight into it.
  - Drop an app, shortcut, file or folder on the dock to pin it; a glowing slot
    shows where it will go.
- **Like the taskbar**: Win+1…9 (and Win+0) open or switch to the apps on the
  dock in order, Shift+click or middle-click opens a new window, and
  Ctrl+Shift+click runs an app as administrator.
- **Launch feedback**: an app's icon keeps hopping until its window appears.
- **Minimise into the dock**: windows shrink into their app's icon and grow
  back out of it, with Windows' own animation.
- **Now playing**: the player's icon wears the album art and a progress bar,
  and its previews start with play/pause, next and previous.
- **Scroll** over an app to flip through its windows.
- **Living glass**: the glass swells into a lens under the mouse, its rim
  catches the light near the pointer, a click sends a ripple through it, and
  each icon tints the glass with its own colour. Off in Settings if you prefer
  it still.
- **Multiple monitors**: push the mouse against the bottom of another screen
  and the dock moves there.
- **The Windows key** opens the launcher reliably. Start doesn't pop up, and
  Win+E, Win+D and the other shortcuts still work.
- **Fullscreen apps and games are left alone.** When any app goes fullscreen on
  the dock's monitor, the dock disappears at once. That covers games, F11 in a
  browser, video players and presentations, even if you're working on another
  monitor. While it's hidden, Glass Dock:
  - stops capturing the screen;
  - removes its keyboard and mouse hooks completely, so it neither watches nor
    sends any input (nothing for an anti-cheat to see);
  - gives the Windows key back to Windows.

  The dock returns when you leave fullscreen. A maximised window isn't
  fullscreen, so it keeps the dock.
- **5 languages**: English, Français, Español, Português, Deutsch. The default
  follows Windows.
- **The taskbar steps aside.** Glass Dock turns on Windows' own *Automatically
  hide the taskbar* setting and hides the main screen's taskbar. Windows then
  use the whole screen and slide under the glass. Taskbars on other monitors
  are left alone and simply auto-hide. Your original setting is saved and put
  back when Glass Dock quits, even if it crashes (a small watchdog process
  handles that).

## How the glass works

Windows doesn't let an app see what's behind its own window. Its built-in blur
(Acrylic/Mica) only smears; it can't bend light. So Glass Dock does it itself:

1. **Capture.** The Desktop Duplication API (the one OBS uses) keeps a copy of
   the screen on the graphics card.
2. **Stay out of its own picture.** Every Glass Dock window is marked
   `WDA_EXCLUDEFROMCAPTURE`, so the capture shows what's *behind* the glass.
3. **Shade.** A pixel shader (`Shaders/GlassCore.hlsli`) treats each panel as a
   real slab of glass:
   - **Shape:** the edge is rounded like a polished bevel.
   - **Refraction:** each pixel bends the view through that surface with
     Snell's law (index of refraction 1.5, like window glass). The rim
     magnifies and flips what's behind it, as a real lens does.
   - **Colour:** red, green and blue bend by slightly different amounts, which
     gives the thin rainbow fringe at the very edge.
   - **Reflection:** Fresnel makes the surface reflect more at grazing angles.
     The light catches it with a sharp highlight and a hairline on the lit
     side.
   - **Frost and shadow:** a faint drop shadow. The launcher and menus are
     frosted so their text reads easily; the dock stays crystal clear.
4. **Ink.** The average brightness behind each panel is measured, and text and
   icons switch between light and dark to stay readable.
5. **Show.** DirectComposition puts the result on screen with real per-pixel
   transparency, and animates panels opening and closing.

It only redraws when the screen behind the glass changes or something moves.

## Running it

Requires Windows 10 version 2004 (May 2020) or newer, or Windows 11.

- **Download:** get `GlassDock.exe` from the repo's **Releases** page and run
  it. The exe isn't signed, so SmartScreen may warn you: click **More info →
  Run anyway**.
- **Install:** the welcome screen offers *Install*. It installs for your user
  only (no admin rights): the program goes to
  `%LOCALAPPDATA%\Programs\Glass Dock`, it gets a Start menu entry, starts with
  Windows, and appears in *Settings › Apps › Installed apps*, where you can
  uninstall it. Uninstalling brings the Windows taskbar back.
- **Updates:** installed or not, Glass Dock checks the Releases page a minute
  after it starts and every six hours, downloads a newer version in the
  background and switches to it the next time it starts (or right away from
  *Settings › Updates*). Test builds from the **Actions** tab don't update
  themselves.
- **Build it yourself:** install the .NET 8 SDK, then:
  ```
  cd src/GlassDock
  dotnet run -c Release
  ```

To quit, right-click an empty spot on the dock and choose **Quit Glass Dock**.
If the Windows taskbar ever stays hidden, run `GlassDock.exe --restore-taskbar`
(or restart *Windows Explorer* in Task Manager).

## Screenshots

By default, normal screenshot tools (Win+Shift+S, Print Screen, OBS, Discord)
can't see Glass Dock. It hides itself from screen capture so that it can see
what's behind it; otherwise the glass would bend its own reflection.

To stream or record it, turn on **Show in screen capture and streams** in
Settings. The dock then shows up in Discord, OBS and screenshots, and the glass
bends your wallpaper instead of the live screen (windows behind the dock aren't
refracted in this mode).

Press **Ctrl+Alt+S**, or right-click the dock and choose *Take screenshot*. That
saves the whole monitor, with the glass drawn in, to `Pictures\Glass Dock\`.

## Releases

Push a tag like `v1.2.0` and the build workflow publishes that version as a
GitHub release with `GlassDock.exe` attached; installed copies update to it.

## Settings

Right-click the dock and choose **Settings** (or use the gear in the launcher):

- language
- start with Windows
- replace the taskbar
- Windows key opens the launcher
- collect background app icons
- show in screen capture and streams
- icon size and magnification
- when the dock hides: never, over maximised windows, or always
- glass style: clear, frosted or milky, and refraction
- updates: the current version, and checking or restarting for a new one

Everything is saved in `%APPDATA%\GlassDock\`:

- `settings.json` holds the settings above and your pinned apps.
- `glass.json` holds the full glass look and updates live when you save it.
  *Advanced glass look…* in Settings opens it.
- `log.txt` is the log.

| `glass.json` key | What it does |
| --- | --- |
| `ThicknessDip` | How thick the glass is: more = stronger lensing at the rim |
| `BevelDip` | Width of the rounded edge; `-1` = fully rounded |
| `Ior` | Index of refraction (1.5 = window glass, 1.33 = water) |
| `Refraction` | Overall bending strength |
| `Dispersion` | Rainbow fringe, 0–1 |
| `DockFrost`, `PanelFrost` | Blur of the dock and of the popups, 0 = clear |
| `DockTint`, `PanelTint` | Lift toward white |
| `Saturation` | Colour richness, 1 = unchanged |
| `Reflection`, `Specular` | Surface reflection and highlight strength |
| `ShadowAlpha`, `ShadowRadiusDip` | Drop shadow |
| `LightAngleDeg` | Where the light comes from (250 = top-left) |

## Preview in a browser

`preview/index.html` runs the same glass shader in WebGL over test
backgrounds, with sliders for every setting. After editing
`Shaders/GlassCore.hlsli`, run `python3 tools/sync_preview.py` to
copy it into the preview.
