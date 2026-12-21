# Paperboy for Windows

**[Download Paperboy for Windows](https://www.tecnicl.com/paperboy/#download)** (x64 and Arm64 installers) from tecnicl.com.

A Windows system tray app that shows Bing homepage images, from today's back to 2010, and sets any of them as your desktop wallpaper (in 4K where available). It's a port of the macOS menu bar app in `../paperboy`.

## Build & run

    pwsh build.ps1            # builds build\Paperboy.exe
    pwsh build.ps1 -Install   # also copies it to %LOCALAPPDATA%\Programs\Paperboy and launches it

Building requires the .NET SDK 8 or newer (`scoop install dotnet-sdk` or `winget install Microsoft.DotNet.SDK.8`). Running requires the .NET 8 or newer Desktop Runtime. The app rolls forward to whatever newer version is installed.

## Installers (Windows ARM64 and x64)

    pwsh build-installer.ps1              # builds build\Paperboy-<version>-arm64-setup.exe and -x64-setup.exe
    pwsh build-installer.ps1 -Arch x64    # just one

The installer bundles the .NET runtime, so the target PC doesn't need .NET. It installs per-user into `%LOCALAPPDATA%\Programs\Paperboy` with no admin prompt. It adds a Start menu shortcut and an optional "Launch Paperboy when I sign in" checkbox, and shows up in Settings → Apps for uninstalling. Uninstalling removes the login item and the app's settings, but leaves downloaded images in `Pictures\Paperboy`. Building it requires Inno Setup 6.3+ (`scoop install extras/inno-setup`). The version comes from `<Version>` in `Paperboy.csproj`.

Silent install: `Paperboy-1.0.2-arm64-setup.exe /VERYSILENT /TASKS=startup` (leave out `/TASKS=startup` to skip the login item).

## Using it

Click the tray icon to open the popup, and click anywhere else (or press Esc) to close it. Right-click the icon for Open, Refresh and Quit. Starting the app a second time opens the popup of the copy that's already running.

## Features

- **Recent** tab: thumbnail grid of the last ~15 days of Bing images with title and caption
- **Archive** tab: browse every Bing image back to 2010 by year and month, or hit shuffle for a random day
- **Saved** tab: every image you've downloaded or set, read from `Pictures\Paperboy`, newest first. Works offline; pick one and hit Set as Wallpaper to switch back to it. Titles are kept in `%LOCALAPPDATA%\Paperboy\saved.json` (files saved before this feature fall back to a title from the file name until they show up in Recent or Archive)
- **Set as Wallpaper** downloads the full-size image and applies it, filling every display
- **Download** saves images to `%USERPROFILE%\Pictures\Paperboy`
- **Automatically use today's image**: checks hourly and switches when Bing posts a new one
- **Launch at login**: adds the app to `HKCU\...\CurrentVersion\Run`. It works best once installed with `-Install`.
- **Updates**: checks for a new version once a day (turn off "Check for updates automatically" to stop), or on demand from Check for Updates in the popup or the tray menu. Install downloads the installer for this PC (ARM64 or x64), checks its SHA-256, installs it silently and restarts Paperboy.

Settings are stored in `HKCU\Software\Paperboy`. The popup follows the Windows light/dark app theme and accent color.

## Releasing an update

The app reads a small JSON manifest (see `update-manifest.sample.json`) from `Updater.DefaultManifestUrl`: `https://www.tecnicl.com/paperboy/downloads/paperboy-update.json`, next to the installers the [Paperboy page](https://www.tecnicl.com/paperboy/) links to. To publish a version:

1. Bump `<Version>` in `Paperboy.csproj` and build the installers.
2. `pwsh scripts/make-update-manifest.ps1 -Notes "What changed"` writes `build\paperboy-update.json` with the version, each installer's download URL (under `https://www.tecnicl.com/paperboy/downloads/`) and its SHA-256.
3. Upload the installers first, then `paperboy-update.json`, to `/home/ubuntu/www.tecnicl.com/public/paperboy/downloads/` on the web server (ssh alias `tecnicl`), e.g. `scp build\Paperboy-1.0.2-*-setup.exe build\paperboy-update.json tecnicl:/home/ubuntu/www.tecnicl.com/public/paperboy/downloads/`. Uploading the manifest last means no app is told about an installer that isn't there yet. Express serves `public/` statically, so no restart is needed. Also update the Windows download links in `public/paperboy/index.html`, which is now in the tecnicl.com repo, and upload it to the same server folder's parent.

The Paperboy page is in the tecnicl.com repo (`public/paperboy/`), so `npm run publish` deploys it. The downloads are git-ignored and live only on the server; publishing never deletes remote files, so it leaves them alone. Static files are cached for up to an hour, so an update can take that long to reach apps that just checked.

The manifest lists installers by architecture (`arm64`, `x64`, `x86`). An ARM64 PC falls back to the `x64` installer if there's no `arm64` one. Installer URLs must be https, and the app refuses a download whose SHA-256 doesn't match. To test against another manifest, set the string value `UpdateManifestUrl` in `HKCU\Software\Paperboy`. The last check time is in `LastUpdateCheck` there; delete it to make the next launch check again.

## Archive

Bing's own API only serves about the last 15 days, so the Archive tab loads one year at a time from the community-run [Bing Wallpaper Archive](https://github.com/npanuhin/Bing-Wallpaper-Archive) (bing.npanuhin.me). It uses your region's archive when one exists and falls back to the US archive otherwise.

Images from 2019 onward come straight from Bing in UHD. Older ones are only available at their original resolution, which can be as low as 958×512 for 2010, so they may look soft on large displays.

## Icon

`Resources/AppIcon.ico` is generated from `Resources/AppIcon.png` (the macOS app's icon) by `pwsh scripts/make-icon.ps1`.
