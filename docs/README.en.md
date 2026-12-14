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



TerrariaSplit is a split timer for Terraria on Windows and Linux. It starts automatically when you enter a world and records splits when you defeat bosses or complete custom objectives. You can also compare runs, automate world creation, and race other players.

## Highlights

- **Custom Routes**
  - Automatically record splits when you defeat a boss, pick up an item, or enter a biome, or when a town NPC moves in.
  - Trigger a split by completing all objectives, any one objective, or at least N objectives. Organize splits into main and attached groups and choose how many rows to show.
  - Set up multiple routes.
- **Custom Appearance**
  - Use a borderless, transparent overlay with mouse click-through.
  - Customize the four-column layout, fonts, opacity, colors, outlines, and shadows.
  - Light up boss icons, highlight the current stage and best segments, and customize dynamic gradients, transition animations, and sound effects.
- **Run Statistics**
  - Each route keeps its own reference times, personal best (PB), best segments, and practice history.
  - Select any practice run in Statistics to compare it with your reference times and PB.
- **Automated World Creation & Loading**
  - Create worlds automatically and quickly load practice saves.
  - Filter seeds by pyramid loot, depth, and gold coin pile count; dungeon type and the distance to the Crimson on the dungeon side; trees near spawn; Hellevator gems; distance to Starfury or Finch Staff; and jungle depth and resources. Enable the optional background world pool for faster starts.
- **Race**
  - Host a room and share the same world, route, and reference times with everyone in one click. Track each player’s progress live with a floating leaderboard, an in-game menu, and voice announcements.
  - Synchronize RNG across players and apply time penalties for failed boss fights.

## Quick Start

1. Download the client for your platform from [Releases](https://github.com/0x000005/TerrariaSplit/releases) and extract it to a writable directory.
2. On Windows, run `TerrariaSplit.exe`. On Linux, run `./TerrariaSplit.Desktop`.
3. Right-click the timer to open Settings, Statistics, or Race. You can also switch routes or profiles from this menu. We recommend setting up hotkeys, routes, and world creation first.

TerrariaSplit stores your settings, routes, and records in `%LOCALAPPDATA%\TerrariaSplit` on Windows or `$XDG_DATA_HOME/TerrariaSplit` on Linux (default: `~/.local/share/TerrariaSplit`).

### Additional Notes for Linux

- In a GNOME or KDE Wayland session, run Terraria and the timer on the same XWayland display. You can request permission for global hotkeys in Settings. Hotkeys registered only through X11 work only in X11 applications.
- If your system prevents the timer from reading a game you launched separately, exit the game and choose Launch Terraria from the timer’s context menu. In normal mode, the timer has read-only access to the game process. Closing the timer leaves the game running.
- Sound effects use `pw-play`, `paplay`, or `aplay`. Voice announcements use `espeak-ng` or `espeak`.
- Exit Terraria before enabling Race. Race launches a copy of the game from a private directory. If it closes unexpectedly, choose Restart Race client in the Race panel to return to the same room and world.

## Terraria Version Support

| Feature | 1.4.4.9 | 1.4.5.8 | 1.4.6.2 |
|---|---|---|---|
| Automatic splitting | ✅ Supported | ✅ Supported | ✅ Supported |
| One-click world creation | Timed clicks | ✅ State-driven | ✅ State-driven |
| Automatic seed filtering | ✅ Supported | ✅ Supported | ✅ Supported |
| Enhanced in-game UI scaling | ❌ Unsupported | ✅ Supported | ✅ Supported |
| Multiplayer Race | ❌ Unsupported | ❌ Unsupported | ✅ Supported |

## Hosting a Race Server

Multiplayer races require a separate TerrariaSplit Race Server:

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

By default, TerrariaSplit saves `terrariasplit.log` when an error occurs. To report an issue, export a `.zip` diagnostic bundle using either method:

- Right-click the timer, go to Settings → Advanced → Logging, and select Export diagnostics.
- In an automation failure dialog, select Export diagnostics.

</details>

## Acknowledgements & Notes

- This project was built with AI assistance.
- Thanks to [LiveSplit](https://github.com/LiveSplit/LiveSplit) for inspiring the speedrun timer layout and split display style.
- Thanks to [kengho/terraria-boss-checklist](https://github.com/kengho/terraria-boss-checklist) for inspiring boss icon lighting and presentation.

<sub><a href="../AGENTS.md">Build and run on Windows and Linux</a> · <a href="ARCHITECTURE.md">Architecture</a> · <a href="DESIGN.md">Product rules</a> · <a href="../test/AGENTS.md">Testing guide</a></sub>

## License

This project is licensed under the [MIT License](../LICENSE).
