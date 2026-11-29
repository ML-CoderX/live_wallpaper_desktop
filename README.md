# Stillwall

Stillwall is a Windows 11 x64 wallpaper app. Energy Saver switches the wallpaper to a retained frame on battery power. Plugging in or charging allows animation even with Energy Saver on. A fully covered display switches to a retained frame on any power source. The host releases the player when playback stops and restores video position and customization when it resumes.

When playback stops, Stillwall also sets the selected frame as that monitor's Windows background. Clearing the assignment or exiting Stillwall restores the previous Windows picture if Stillwall still owns the background.

## Install and use

1. Open **Stillwall-x64.msi** from the release artifacts, then launch **Stillwall** from Start.
2. In **Library**, choose a display, select **Set video wallpaper**, and open your video. This copies the file into your library and applies it immediately. For an existing library item, choose **Apply** on its card. The confirmation shows whether the wallpaper is playing or why it is showing a still. **Chromatic current** is the bundled 1080p video.
3. Drag in media or a `.wallpack`. Use **Project folder** for HTML projects with relative assets. The library copies the assets. Use a wallpaper's card menu to customize, rename, export, or remove it.
4. Use **Playback** to set the coverage threshold. The default is 100%. Enable **Pause on battery power** to use a still whenever the laptop is on battery, including with Energy Saver off. Display sleep and session lock pause playback on all power sources. Closing Studio leaves the tray host running. **Exit** in the tray stops it.

The default installation includes mpv, WebView2 integration, Windows screensaver support through `wallctl screensaver`, and the offline depth model. Web wallpapers require the Microsoft Edge WebView2 Runtime. The VLC backend uses an installed 64-bit VLC 3 runtime. To include the optional CEF player at first installation, run `msiexec /i Stillwall-x64.msi ADDLOCAL=Desktop,Chromium`.

## Developer Dashboard

In Studio, open **Dashboard** and enable **Developer Dashboard**. It stays over your desktop when you switch between Windows backgrounds and Stillwall wallpapers. Use the same page to assign folder shortcuts, choose a Git working folder, and move or reset the four widgets. Desktop icons and the taskbar remain usable.

Choose **Connect GitHub** to use your contribution calendar. A classic personal access token with no scopes can read public contributions. Stillwall encrypts the token for your Windows user and keeps the last retrieved calendar for offline use. **Disconnect** clears both. The dashboard pauses its live data updates along with the wallpaper on a covered display and when Energy Saver is active on battery.

## Automation and authoring

Run `wallctl.exe` from the installation folder, normally `%LOCALAPPDATA%\Programs\Stillwall`. Studio and the CLI use the same per-user host. Display numbers come from `wallctl displays`. Wallpaper IDs come from `wallctl list`.

```powershell
.\wallctl.exe displays
.\wallctl.exe list
.\wallctl.exe apply <wallpaper-id> primary
.\wallctl.exe set coverage 100
.\wallctl.exe status
.\wallctl.exe help
```

A `.wallpack` is a ZIP with a version-1 `manifest.json` at its root. Entry and preview paths are relative to the root. Local web wallpapers subscribe using `window.wallpaper.on(event, callback)`. The return value unsubscribes the callback. Supported events include `property`, `playback`, `spectrum`, `hardware`, and `music`. The samples demonstrate typed controls, translated titles, and opt-in data feeds. [Interactive sample](Samples/Tide) · [Reactive sample](Samples/Signal) · [Manifest types](src/Core/Model.cs)

## Build and test

Use x64 Windows, the .NET 8 SDK, the Windows 11 SDK, Python 3.11 or newer, and access to NuGet. Dependency preparation verifies the mpv and MiDaS downloads. The build publishes self-contained executables, runs the core checks, and validates the MSI through Windows Installer.

```powershell
.\scripts\dependencies.ps1
.\scripts\build.ps1
```

The published app is in `.build\app` and the MSI is in `artifacts`. For runtime verification, install FFmpeg and VLC 3 x64. Run the following in an interactive Windows session. The integration test creates a separate profile, briefly shows two windows on the primary display, and sends power notifications only to its test host.

```powershell
.\scripts\fixtures.ps1
.\.build\check\Check.exe integration .build/app evidence/integration
.\.build\check\Check.exe visibility .build/app evidence/integration
.\.build\check\Check.exe urls .build/app evidence/urls
.\.build\check\Check.exe bench .build/app evidence/performance
.\scripts\test-dashboard.ps1 -Benchmark
.\scripts\test-dashboard.ps1 -VerifyPixels
```

The dashboard tests temporarily stop the existing Stillwall host, use an isolated test profile, and restart the original host afterward. Run the pixel check from the unlocked Windows desktop session.

[Feature and performance evidence](evidence/REPORT.md) · [Component notices](notices/Components.md)
