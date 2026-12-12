<div align="center">


<img src="images/readme-main-pic.png" alt="TerrariaSplit timer preview">

<br>
<br>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square" alt="Windows x64">
  <img src="https://img.shields.io/badge/Platform-Linux%20x64-333333?style=flat-square" alt="Linux x64">
  <img src="https://img.shields.io/badge/Terraria-1.4.6.2%20%7C%201.4.5.8%20%7C%201.4.4.9-369684?style=flat-square" alt="Terraria Versions">
  <img src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" alt="MIT License">
</p>

<p>
  English ·
  <a href="../README.md">简体中文</a>
</p>
</div>



TerrariaSplit is a split timer for Terraria on Windows and Linux. It starts automatically when you enter a world, splits on boss kills or custom objectives, tracks statistics and personal bests, automates world creation and seed filtering, and powers synchronized multiplayer races.

## Highlights

- **Custom Routes**
  - Detects boss defeats, item pickups, town NPC arrivals, and biome entry automatically.
  - Supports multi-target logic ("all", "any", "at least N"), main & attached groups, and customizable visible row windows.
- **Custom Appearance**
  - Use a borderless transparent overlay with mouse click-through. On Windows, RTSS can show the timer in exclusive fullscreen.
  - Customize the four-column layout, fonts, opacity, colors, outlines, and shadows.
  - Features boss icon lighting, current-stage focus highlight, delta color gradients, segment-best highlights, boss defeat animations, and custom sound effects (WAV, MP3, FLAC, and Ogg Vorbis).
- **Run Statistics**
  - Each route owns its reference times, cumulative personal best (PB), best segments, and run history. Profiles can share a route.
  - Select a run from any route to compare it with that route’s reference and PB. Race sessions do not create local run history or update ordinary PBs.
- **Automated World Creation & Loading**
  - One-click world creation (including special & secret seeds), quick practice save loading, and Zenith auto star catch.
  - Filter seeds by pyramid loot, depth and gold coin piles; dungeon type and dungeon-side Crimson distance; spawn trees, Hellevator gems, Starfury / Finch Staff distance, and jungle depth/resources, with an optional background world pool for instant starts.
- **Race**
  - Host a room sharing the same world, route, and reference times with live progress tracking, a floating leaderboard, an in-game Race menu, and optional voice announcements.
  - Supports synchronized RNG control and configurable boss failure time penalties.

## Quick Start

1. Download the client for your platform from [Releases](https://github.com/0x000005/TerrariaSplit/releases) and extract it to a writable directory.
2. On Windows, launch `TerrariaSplit.exe`. On Linux, run `./TerrariaSplit.Desktop`, stay signed in to Steam, then right-click the timer and choose Launch Terraria to start the native game.
3. The timer starts automatically when you enter a world from the game menu.
4. Right-click the timer to open Settings, Statistics, or Race, or to switch routes or profiles.

### Default Hotkeys

| Hotkey | Action |
|---|---|
| `F8` | Pause / Resume |
| `F6` | Reset |
| `F9` | Toggle Mouse Click-Through |

Assign world creation and practice world hotkeys in Settings → General. Both are unbound by default. Enable and bind manual splitting in Settings → Advanced. In the practice picker, press `1`–`9` or `0` on the keyboard or number pad to select slots 1–10.

Accepting either automation hotkey ends the current run, even if you cancel selection or creation fails. By default, world creation moves non-favorite characters and worlds to `TerrariaSplitDeleted` under the game’s save directory and keeps up to 50 batches. Enable save preservation in Automation to keep them in the game lists.

## Terraria Version Support

The table lists representative Windows builds. Ordinary features use version families and runtime checks for unlisted builds. Linux supports native Terraria 1.4.6 or newer and requires X11 or XWayland for menu automation. Enhanced in-game UI scaling, RTSS and Proton are unavailable on Linux. Race requires Terraria 1.4.6.x on both platforms.

| Feature | 1.4.4.9 | 1.4.5.8 | 1.4.6.2 |
|---|---|---|---|
| Core automatic splitting | ✅ Supported | ✅ Supported | ✅ Supported |
| One-click world creation | Timed clicks | ✅ State-driven | ✅ State-driven |
| Automatic seed filtering | ✅ Supported | ✅ Supported | ✅ Supported |
| Extended UI scaling | ❌ Unsupported | ✅ Supported | ✅ Supported |
| Multiplayer Race | ❌ Unsupported | ❌ Unsupported | ✅ Supported |

### Additional Notes for Linux

- In GNOME or KDE Wayland sessions, run the timer and game on the same XWayland display. Request global shortcut access in Settings. X11-only shortcuts work in X11 applications only.
- If the system restricts access to a separately launched game, exit the game and choose Launch Terraria from the timer’s context menu. In ordinary mode the timer only reads the game process. Closing the timer leaves the game running.
- Sound effects use `pw-play`, `paplay`, or `aplay`. Voice announcements use `espeak-ng` or `espeak`.
- Exit Terraria before enabling Race. Race launches a copy of the game from a private directory. If it closes unexpectedly, choose Restart Race client in the Race panel to return to the same room and world.

## Hosting a Race Server

Multiplayer Race requires a standalone TerrariaSplit Race Server (Windows / Linux):

**Windows:**
```powershell
.\TerrariaSplit.Race.Server.exe --urls http://0.0.0.0:5000
```

**Linux:**
```bash
./TerrariaSplit.Race.Server --urls http://0.0.0.0:5000
```

In Race connection settings, enter a server address reachable by every player, such as `http://192.168.1.10:5000`. The host selects and uploads a world in the game menu. Members join with the four-digit room code.

## FAQ

<details>
<summary><strong>Why does OBS Window Capture show a black background on Windows?</strong></summary>

In your OBS Window Capture source properties, switch the capture method to Windows 10 instead of the legacy BitBlt capture method.

</details>

<details>
<summary><strong>How do I export diagnostic logs when reporting an issue?</strong></summary>

By default, TerrariaSplit automatically writes `terrariasplit.log` whenever an error occurs. To share diagnostics:

1. Right-click the overlay, open Settings → Advanced → Logging, and click Export diagnostics to save a `.zip` bundle;
2. Or click Export diagnostics directly inside an automation failure dialog;
3. To capture more detail continuously, change Minimum log level in Settings → Advanced → Logging to `INFO` or `DEBUG`.

To configure the Race Server log level before launch, set `TERRARIA_SPLIT_LOG_LEVEL` (`DEBUG` / `INFO` / `WARN` / `ERROR` / `NONE`):

```powershell
$env:TERRARIA_SPLIT_LOG_LEVEL = 'INFO'
.\TerrariaSplit.Race.Server.exe --urls http://0.0.0.0:5000
```

</details>

## Acknowledgements & Notes

- This project was primarily built with AI assistance.
- Thanks to [LiveSplit](https://github.com/LiveSplit/LiveSplit) for inspiring the speedrun timer layout and split display style.
- Thanks to [kengho/terraria-boss-checklist](https://github.com/kengho/terraria-boss-checklist) for inspiring boss icon lighting and presentation.

<sub>Developer documentation (Chinese): <a href="../AGENTS.md">Build and run</a> · <a href="ARCHITECTURE.md">Architecture</a> · <a href="DESIGN.md">Product rules</a> · <a href="../test/AGENTS.md">Testing</a></sub>

## License

This project is licensed under the [MIT License](../LICENSE).
