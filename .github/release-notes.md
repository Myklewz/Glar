Glar 1.2: close a window and it shatters. And a dozen other things that shouldn't happen to a desktop.

**Download `Glar.exe` below and run it**, or let an installed Glar update itself. It isn't code-signed yet, so SmartScreen may ask first: *More info*, then *Run anyway*.

Requires Windows 10 version 2004 or later, or Windows 11.

### New

- **Effects.** Closed windows shatter where you clicked. Flung windows bounce and knock each other away. Apps that stop answering turn to stone, and *Force quit* crushes them. Deleted files are shredded, files dropped on the bin fall into a black hole, pinned apps are stamped into the dock, uninstalled ones turn to dust, and locking or shutting down from the launcher takes the whole desktop with it. *Effects* in the dock's menu switches each on or off.
- **Dragging onto the dock works while Glar runs as administrator.** Windows kept Explorer and other ordinary apps from dropping anything on it.
- **Pinning by dragging.** Apps and shortcuts dropped anywhere on the dock are pinned, instead of opening with whichever icon was underneath, and the icons no longer slide away during a drag.
- **Drag apps from the launcher onto the dock**, to exactly where you want them. Files found by the search can be dragged out too.
- **Undo close.** Ctrl+Alt+Z puts the pieces back together and opens the app again in the same place.
- **File to phone.** Drop files on the phone that appears on the dock, scan the code, and download them over your own Wi‑Fi.
- **Mini windows.** Ctrl+Alt+M shrinks a window into a small live tile that stays on top.
- **Boss key.** Ctrl+Alt+B covers every screen with a spreadsheet and mutes the sound.
- **Volume per app.** Hold Ctrl and scroll over an app on the dock.

### Fixed

- **Force quit** ends the whole app. Steam and others like it no longer come straight back, and games started from them keep running.
- **Search finds programs by their file name**: "cmd" gives Command Prompt, "regedit" the Registry Editor.
- The dock and its panels keep moving while a file is dragged out of Glar.
- **Minimising from the dock** works again when Windows reports the wrong window in front, and with windows that ignore the first request.
- **Run as administrator** also applies when Glar is opened by hand, not only at sign-in, and the switch shows what is really the case.
- **Run as administrator:** apps opened from the dock or launcher now start with your normal rights instead of inheriting Glar's, and tray icons keep arriving. Opening Glar a second time no longer fails.
- **Background apps show up reliably.** Glar no longer misses icons at sign-in or when Explorer restarts, keeps the icon of an app that restarts, shows more than 16, and on Windows 11 also lists running tray apps that never send their icon.
- If the sign-in task can't be created, Glar still starts with Windows the normal way.
- A window you minimised again right after restoring it no longer pops back up.
- Brightness always ends on the value you let go at, and touchpads can scroll it.
- Joining a new Wi‑Fi network asks for the password without first saying it failed.
- Confirmation cards no longer cover an open panel, and list rows no longer raise the glass outside their list while scrolling.
- Right-clicking a switch in Control Center no longer flips it.

### New in 1.1

- **Control Center.** Network, volume and battery are now one button on the dock. It opens Wi‑Fi, Bluetooth, Do not disturb, night light, brightness and volume, with arrows into the Wi‑Fi list and the sound panel.
- **Controls made of glass.** Buttons, switches and sliders rise out of the panel's own glass and bend the light at their edges, instead of sitting on top of it.
- **Smooth panels.** Panels glide to their new size when a list opens or closes, and switches ease on and off.
- **Sound.** Choose the output and the microphone, mute the mic, and seek in what's playing.
- **Wi‑Fi and Bluetooth.** Join networks (with a password field), turn the radios on and off, and see paired devices.
- **Search finds settings.** About 110 Windows settings and tools, found by what you type in any of Glar's five languages. "gpu" brings up Graphics, Device Manager and DirectX diagnostics.
- **On-screen confirmations** for the keyboard layout, Do not disturb, night light, audio device changes and USB eject.
- **More in the dock and panels.** Keyboard layout switcher, show-desktop sliver, USB drives with Eject, calendar events, and a Recycle Bin you can add in settings.
- **Run as administrator.** A new setting starts Glar elevated at sign-in, with no UAC prompt each time, so windows running as administrator can be restored from the dock.

### Fixed in 1.1

- A minimised window could stay minimised and ignore clicks after a graphics reset during its restore animation.
- With a grey Windows accent colour, Glar now uses its own blue instead of turning everything grey.
