<div align="center">





<img src="docs/images/readme-main-pic.png" alt="TerrariaSplit 计时器预览">

<br>
<br>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square" alt="Windows x64">
  <img src="https://img.shields.io/badge/Platform-Linux%20x64-333333?style=flat-square" alt="Linux x64">
  <img src="https://img.shields.io/badge/Terraria-1.4.6.2%20%7C%201.4.5.8%20%7C%201.4.4.9-369684?style=flat-square" alt="Terraria Versions">
  <img src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" alt="MIT License">
</p>

<p>
  <a href="docs/README.en.md">English</a> ·
  简体中文
</p>
</div>



TerrariaSplit 是一款适用于 Windows 和 Linux 的 Terraria 分段计时器。进入世界自动计时，击败 Boss 或达成自定义目标自动分段，支持统计对比、自动创图和多人竞速。

## 功能亮点

- **自定义路线**
  - 自动检测 Boss 击败、物品获取、城镇 NPC 入住与生物群系进入。
  - 支持“全部完成”“任意完成”“至少完成 N 个”等多目标组合，以及主分组、附属分组与自定义显示窗口。
- **自定义外观**
  - 无边框透明浮层支持鼠标穿透。Windows 可通过 RTSS 在独占全屏下显示计时信息。
  - 自由调整四列排版、字体、透明度、颜色、描边与阴影。
  - 内置 Boss 图标点亮、当前阶段聚焦、差值动态渐变、单段最佳高亮、Boss 击败过场动画与自定义音效（WAV、MP3、FLAC、Ogg Vorbis）。
- **数据统计**
  - 每条路线独立保存参考时间、累计个人最佳（PB）、单段最佳和普通局历史。多份配置可以共用同一路线。
  - 统计面板可选择任一路线的历史记录，参考时间和个人最佳跟随所选记录的路线。竞速局不写入普通历史或 PB。
- **自动化创图与加载世界**
  - 一键创建世界（支持彩蛋与秘密种子）、快捷加载练习存档、Zenith 世界自动接星。
  - 支持按金字塔物品、深度与金币堆数量，地牢类型与地牢侧猩红距离，出生点树木、直通车宝石、星怒/雀杖距离及丛林深度/资源筛选种子，并可选后台世界池预热实现快速开图。
- **竞速**
  - 房主创建房间，一键同步同一份世界、路线与参考时间，实时查看全员进度、排名浮窗、游戏内菜单与语音播报。
  - 支持统一随机数控制与 Boss 战失败罚时机制。

## 快速开始

1. 从 [Releases](https://github.com/0x000005/TerrariaSplit/releases) 选择对应平台的客户端包，解压到可写目录。
2. Windows 运行 `TerrariaSplit.exe`。Linux 运行 `./TerrariaSplit.Desktop`，保持 Steam 登录，从计时器右键菜单启动原生 Terraria。
3. 从游戏菜单进入世界时自动开始计时。
4. 右键计时器可打开设置、统计和竞速，也可切换路线或配置。


### 默认快捷键

| 快捷键 | 功能 |
|---|---|
| `F8` | 暂停 / 继续计时 |
| `F6` | 重置计时 |
| `F9` | 开关鼠标穿透 |

创图和加载练习世界默认未绑定，在“设置 → 常规”指定按键。手动分段在“设置 → 高级”启用并绑定。打开练习选择器后，主键盘或小键盘的 `1`～`9` 和 `0` 分别选择第 1～10 个槽位。

创图或加载练习世界的快捷键一经接受，计时器就会收尾上一局。取消选择或创图失败不会恢复计时。自动创图默认将非收藏人物和世界移入游戏存档目录下的 `TerrariaSplitDeleted`，最多保留 50 批。若希望原文件留在游戏列表中，请在自动化设置中启用保留存档。

## 游戏版本支持

下表列出 Windows 的代表版本。普通功能按版本组选择实现，未登记版本需通过运行时检查。Linux 支持原生 Terraria 1.4.6+，菜单自动化需要 X11 或 XWayland，不提供 UI 缩放增强、RTSS 或 Proton 支持。两端竞速均限 1.4.6.x。

| 功能 | 1.4.4.9 | 1.4.5.8 | 1.4.6.2 |
|---|---|---|---|
| 自动分段检测 | ✅ 支持 | ✅ 支持 | ✅ 支持 |
| 一键自动创图 | 定时点击 | ✅ 状态驱动流程 | ✅ 状态驱动流程 |
| 种子自动筛选 | ✅ 支持 | ✅ 支持 | ✅ 支持 |
| 游戏界面缩放增强 | ❌ 不支持 | ✅ 支持 | ✅ 支持 |
| 多人联机竞速 | ❌ 不支持 | ❌ 不支持 | ✅ 支持 |

### Linux 端额外说明

- 在 GNOME 或 KDE 的 Wayland 会话中，游戏和计时器需要使用同一 XWayland 显示。可在设置中申请桌面全局快捷键授权；只有 X11 注册时，快捷键仅覆盖 X11 应用。
- 若系统限制读取独立启动的游戏，请退出游戏并在计时器右键菜单中选择“启动 Terraria”。普通模式只读游戏进程，退出计时器不会关闭普通游戏。
- 音效使用 `pw-play`、`paplay` 或 `aplay`，语音使用 `espeak-ng` 或 `espeak`。
- 竞速前请退出普通游戏。开启竞速后，程序从私有目录启动游戏副本。副本意外退出时，在竞速面板选择“恢复竞速游戏”即可重新绑定原房间和世界。

## 架设联机竞速服务器

多人竞速需要单独运行 TerrariaSplit Race Server（支持 Windows / Linux）：

**Windows：**
```powershell
.\TerrariaSplit.Race.Server.exe --urls http://0.0.0.0:5000
```

**Linux：**
```bash
./TerrariaSplit.Race.Server --urls http://0.0.0.0:5000
```

在竞速连接设置中填写所有玩家都能访问的地址，例如 `http://192.168.1.10:5000`。房主在游戏内选择并上传世界，成员用四位房号加入。

## 常见问题

<details>
<summary><strong>Windows 上 OBS 窗口捕获出现黑色背景怎么办？</strong></summary>

请将 OBS“窗口捕获”属性中的捕获方式改为 Windows 10，不要使用传统的 BitBlt 捕获方式。

</details>

<details>
<summary><strong>遇到运行异常，如何导出诊断日志反馈？</strong></summary>

TerrariaSplit 默认在出错时自动保存 `terrariasplit.log`。反馈问题时，请按以下任一方式导出诊断包：

1. 右键计时器打开 设置 → 高级 → 日志，点击 导出诊断信息 导出 `.zip` 诊断包；
2. 在自动化失败弹窗中直接点击 导出诊断信息；
3. 如需记录更完整的日常过程日志，可在 设置 → 高级 → 日志 中将日志级别调整为 `INFO` 或 `DEBUG`。

如需调整 Race Server 的日志级别，可在启动前设置 `TERRARIA_SPLIT_LOG_LEVEL`（可选 `DEBUG` / `INFO` / `WARN` / `ERROR` / `NONE`）：

```powershell
$env:TERRARIA_SPLIT_LOG_LEVEL = 'INFO'
.\TerrariaSplit.Race.Server.exe --urls http://0.0.0.0:5000
```

</details>

## 致谢与说明

- 本项目主要使用 AI 辅助构建。
- 感谢 [LiveSplit](https://github.com/LiveSplit/LiveSplit) 对速通计时器布局和分段展示方式的启发。
- 感谢 [kengho/terraria-boss-checklist](https://github.com/kengho/terraria-boss-checklist) 对 Boss 图标点亮与呈现方式的启发。

<sub><a href="AGENTS.md">源码构建和双端启动</a> · <a href="docs/ARCHITECTURE.md">系统架构</a> · <a href="docs/DESIGN.md">产品规则</a> · <a href="test/AGENTS.md">测试指南</a></sub>

## License

本项目采用 [MIT License](LICENSE) 开源许可。
