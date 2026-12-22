Glar 1.1.1: fixes for *Run as administrator*, minimised windows and Control Center.

**Download `Glar.exe` below and run it**, or let an installed Glar update itself. It isn't code-signed yet, so SmartScreen may ask first: *More info*, then *Run anyway*.

Requires Windows 10 version 2004 or later, or Windows 11.

### Fixed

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
