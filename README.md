# SOTF Server Manager

**Run your own Sons Of The Forest dedicated server from one simple Windows app.**
Start, configure, update and back up the server, switch between worlds, and look after Kelvin and Virginia, all without editing files by hand.

![Windows](https://img.shields.io/badge/Windows-x64-0078D6)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Version](https://img.shields.io/badge/version-0.3.0-2EA44F)

![Live server console](docs/screenshots/console.png)

## Features

| | |
|---|---|
| **One-click control** | Start, stop, restart and update the server, with its output shown live and searchable. |
| **Several worlds** | Every save slot is a world with its own name and server settings. Switch between them, create new ones, or import a save from your own game. |
| **Companion editor** | Revive Kelvin and Virginia, and set their trust, fear, anger, health and needs. |
| **Automatic backups** | On a timer, when the server stops, and before updates, restores and save edits. Restore with a click. |
| **Restarts** | Restarts the server after a crash (with a limit) and at the daily times you choose. |
| **Clear error help** | Explains closed ports and other startup failures, and collects crash reports you can export with Steam IDs and the server password removed. |
| **Network tools** | Shows local and public IP and port use, and can add the Windows Firewall rule for you. |
| **Discord messages** | Optional webhook messages for starts, stops, crashes, updates and failed backups. |

## Screenshots

### Worlds and companions

Kelvin afraid of cannibals? Virginia keeping her distance? Change how they feel about players, cannibals and creepies.

![Worlds and companion editor](docs/screenshots/worlds.png)

### Server settings

The settings in `dedicatedserver.cfg`, in a normal form.

![Server settings](docs/screenshots/server-config.png)

### Backups

![Backups](docs/screenshots/backups.png)

<details>
<summary>More: app settings</summary>

![App settings](docs/screenshots/settings.png)

</details>

*The screenshots use demo data.*

## Getting started

You need 64-bit Windows and the **Sons Of The Forest Dedicated Server** (listed under Tools in your Steam library).

1. **[Download SotfServerManager.exe](https://github.com/Zoh63392187/Sons-Of-The-Forest-dedicated-server/releases/latest)** from the latest release.
2. Put it in your server folder, next to `SonsOfTheForestDS.exe`.
3. Start it, check the **Server config** tab and press **Start**.

It is one self-contained file, so you don't need to install .NET. The app isn't code-signed, so Windows SmartScreen may warn you the first time you open it.

### Let your friends join

Forward these **UDP** ports in your router to the server PC, and add the firewall rule in the **Network** tab:

| Port | Used for |
|---|---|
| 8766 | Game |
| 27016 | Steam server query |
| 9700 | Blob sync |

These are the defaults; you can change them under **Server config**. If a port is closed, the server stops during startup and the app tells you which one.

## Good to know

- **Closing the window doesn't stop the server.** The app moves to the system tray. Right-click its icon and choose **Exit** to close it, which also stops the server.
- **It isn't a Windows service.** Signing out of Windows stops the server. With Remote Desktop, disconnect instead of signing out.
- **Companion editing is new.** It has been tested on real save files, but its effect in the game hasn't been confirmed yet. The game keeps adjusting the values as you play. A backup is always made first.

## Your data

Settings and logs stay on your PC in `%APPDATA%\SotfServerManager`. The app only goes online to update the server through SteamCMD, to look up your public IP when you ask for it, and to send Discord messages if you turn them on.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Run this from the repository folder:

```powershell
dotnet publish src/SotfServerManager -p:PublishProfile=Root
```

The finished `SotfServerManager.exe` is placed in the repository folder.

## Built with

C#, WPF and .NET 10, with no third-party packages.

## Terms of use

By using this app, you accept that:

- **You use it at your own risk.** It comes without any warranty, and the author isn't liable for lost worlds, downtime or other damage.
- **You keep your own backups.** The app makes backups, but copy worlds you care about somewhere else too. Companion editing changes your save files.
- **You are responsible for your server.** That includes open ports, passwords, your players, and following the terms of Steam and Endnight Games.

The code is released under the [MIT License](LICENSE): you may use, change and share it if you keep the copyright notice. The license covers only this app, not Sons Of The Forest, its dedicated server or any of their files.

---

*Unofficial fan project, not affiliated with or endorsed by Endnight Games. Sons Of The Forest belongs to its owners. No game files are included.*
