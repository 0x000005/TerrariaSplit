# Tests 局部约束

- 自定义测试宿主入口为 `Suites/Program.cs`；顶层测试应覆盖完整行为链而非锁死私有字段或源码文本。
- 临时文件仅写 `Temp/`，生成指标写 `Results/`，机器无关基准放 `Baselines/`；`Diagnostics/` 与 `Probes/` 不属于默认测试。
- 依赖原生 DLL 或本机 Terraria 的用例归入 `Native` 套件（`TERRARIA_SPLIT_TEST_SUITE=Native`），缺依赖必须失败，不得静默通过。
- 测试须保持确定性（使用 fake、显式时间与小 fixture）；架构边界测试仅约束稳定模块边界。
- 测试宿主遇到未知套件或零匹配时返回非零退出码。托管金字塔模拟器和诊断扫描器使用 `TERRARIA_SPLIT_TEST_SUITE=Diagnostics`，与生产筛选分开。默认套件使用子进程校验单实例和保存中断恢复。

## 测试入口

在仓库根目录使用 PowerShell 7、.NET 10 SDK 和 [Test-Workspace.ps1](../eng/Test-Workspace.ps1)。`-Platform Auto` 按宿主选择，Windows 上的 `Both` 同时运行 WSL 测试，`Linux` 只运行 Linux 适用项。WSL 使用自包含测试宿主，可用 `-Distribution Debian` 选择发行版。命令中以 Linux 默认 Steam 库为例，自定义库请替换 `$game`。

```powershell
$ErrorActionPreference = 'Stop'
$linuxHome = (wsl.exe -d Debian --exec printenv HOME).Trim()
$game = "$linuxHome/.local/share/Steam/steamapps/common/Terraria"
pwsh -NoProfile -File eng/Test-Workspace.ps1 -Platform Both -Suite Default -Distribution Debian
pwsh -NoProfile -File eng/Test-Workspace.ps1 -Platform Both -Suite All -Distribution Debian -LinuxGameDirectory $game
```

| 套件 | 覆盖范围与准备 |
|---|---|
| `Default` | Windows 默认测试；Linux 存档与世界池、兼容性、进程观测、竞速导入、更新、Zenith、前台输入逻辑。 |
| `Transport` | SDK 宿主启动回环服务端及 TCP 代理，模拟 Windows 和 Linux 客户端身份，测试断线、房间复用和消息去重。 |
| `Desktop` | Linux 管理窗口、外观、竞速面板、练习选择、路线拖拽、输入与快捷键，以及真实浮层完成分段、退出并重读 PB。需要 Xvfb、xauth、Openbox、xdotool、xprop、X11/XTest/Xext、libxcb、libxkbcommon、D-Bus 和 Python dbus-next。 |
| `Overlay` | Windows 生成 `test/Results/LinuxOverlayParity/windows-layout.json`，Linux 在 Xvfb 中比对。分机运行时先执行 `-Platform Windows`，将该文件复制到 Linux 相同相对路径再执行 `-Platform Linux`。 |
| `Audio` | Linux 语音和音效。先准备下文的私有 PulseAudio 工具，使用空输出设备。`-Platform Both` 会用同一批 WAV、MP3、FLAC、Ogg Vorbis 样本验证 Windows 解码。 |
| `Native` | Windows 需要实际 Terraria 和 ABI8 DLL，可用 `TERRARIA_SPLIT_TEST_TERRARIA_EXE` 指定游戏文件。Linux 需要 `-LinuxGameDirectory` 下的 `Terraria.exe`、`FNA.dll` 和 `TerrariaServer.bin.x86_64`；`-LinuxLibrary` 可指定 ABI8 `.so`。 |
| `All` | 顺序执行所选平台的上述套件。Steam 游戏实机操作、发布包替换和双端原生库样本比对按下文单独执行。 |

Linux 本机执行时直接使用 Linux 路径，省去 `wsl.exe` 前缀。依赖实际游戏进程或存档的测试串行运行。Xvfb 用例只向测试显示发送输入；真实 GNOME/KDE 桌面的授权、全屏堆叠、多屏缩放和声音输出需单独验收。

## 专项检查

### 存档、观测与筛选

- [LinuxAutomation](LinuxAutomation/) 覆盖收藏、联动备份、安装回滚、进程退出、菜单切换、XDG/Flatpak 双路径和 inode 变化。缺失、权限拒绝、链接以及无法证明目录身份应分别验证。官方服务器场景使用受控的筛选结果；[LinuxPoolPipeline](LinuxPoolPipeline/) 调用真实筛选库和官方服务器，检查延迟发现、签名、租约、取消、按容量补池及生成任务互斥。`DOTNET_PROCESSOR_COUNT=6` 对应两个筛选候选、每个候选一个原生线程。
- [LinuxObservation](LinuxObservation/) 默认用测试子进程检查读取成功、无权限、PID 复用、退出和未知事实，不修改内核策略。`server-layout <服务器绝对路径>` 可核对独立服务器的 Mono 字段；服务器使用测试副本。游戏入场、背包和群系由下文的游戏客户端验证。
- [LinuxCompatibility](LinuxCompatibility/) 的 `--native <Terraria.exe>` 校验成员、关键 IL 和 FNA 接口并复核源文件；`--inspect <程序集>` 输出结构报告。I386 标记本身不能区分 Linux Mono 和 Windows x86，应检查 CLR 标志和运行时。静态检查不启动游戏。
- 从 Windows 运行 `pwsh -NoProfile -File test/LinuxWorldFilter/Run-NativeParity.ps1`，可传 `-WindowsLibrary`、`-LinuxLibrary`、`-Distribution`。脚本使用现成的两端 ABI8 库，对照 1458/1461、16 项条件、尺寸、邪恶、难度、线程预算和并发重放。`test/Results/LinuxWorldFilter/parity-comparison.json` 记录判定、拒因、检查点、指纹和未覆盖分支；生成指纹标识算法版本，不是世界内容摘要。

### 桌面、浮层与声音

- WSLg 窗口归属测试：发布 Foreground 测试宿主后，在 Debian 默认显示上执行 `wsl.exe -d Debian --exec ./.build/publish/TerrariaSplit.Linux.Foreground.Smoke/release_linux-x64/TerrariaSplit.Linux.Foreground.Smoke --verify-wslg-owner`。它使用未显示的自有窗口，验证真实进程和错误 PID，不移动鼠标或切换焦点。
- [LinuxManagement](LinuxManagement/) 验证中英文设置、跨路线统计和应用失败后草稿保留。`pwsh -NoProfile -File test/LinuxManagement/Verify-LinuxManagement.ps1 -Render` 输出截图到 `test/Results/LinuxManagement/`。`run-practice.sh` 验证选择器焦点、数字键、End、回车、Esc 和鼠标，`--route-x11` 验证拖动、跨列松手和取消。只选择测试槽位，不安装存档。
- [LinuxVisualSettings](LinuxVisualSettings/) 验证颜色、透明度、渐变和预览生命周期。[LinuxOverlay](LinuxOverlay/) 在 96 DPI 下以默认路线和 WR 比较两端布局、时间列命中边界、缩放、动画时间轴及默认画面白色数字的垂直中心（容差 2 像素）。`linux-render-metrics.json` 的 250 帧离屏测量包含绘制目标分配，不代表物理屏幕延迟。
- [LinuxDesktopIntegration](LinuxDesktopIntegration/) 用独立 X11 和私有 D-Bus 检查穿透、置顶请求、按键冲突和 Portal 的全部／部分授权、拒绝、取消、注销、撤销及变更。`test/LinuxForeground/run-smoke.sh` 支持 `--wide-desktop`；[LinuxZenith](LinuxZenith/) 的 `run-x11.sh` 验证轨迹、失焦与取消，`inspect-assembly <Terraria.exe>` 核验生成阶段的元数据。
- [LinuxAudio](LinuxAudio/) 需要 Debian 的 espeak-ng、语音数据、libsndfile1、libpulse0 及可下载脚本指定包的 apt 索引。以下脚本将依赖解包至 `test/Temp/LinuxAudio/debian`，不会安装系统软件包。测试覆盖中英文合成、速度、音量、取消、进程回收和 WAV/MP3/FLAC/Ogg 解码。报告为 `test/Results/LinuxAudio/last-run.json`。运行 Windows 默认测试前可将 `TERRARIA_SPLIT_TEST_SOUND_DIRECTORY` 设为包含四种测试音频的目录。

```powershell
wsl.exe -d Debian --exec sh test/LinuxAudio/prepare-debian.sh
pwsh -NoProfile -File eng/Test-Workspace.ps1 -Platform Linux -Suite Audio -Distribution Debian
```

### 竞速与更新

- [LinuxRaceImport](LinuxRaceImport/) 以确定性世界文件验证文件头、身份和尾部信息。[LinuxRaceIdentity](LinuxRaceIdentity/) 使用独立服务端和正式客户端会话，覆盖双向房主身份、上传下载、SHA-256、损坏文件清理、同步开赛、重连确认、死亡去重、进度重置、同号房间复用、踢人与关房。游戏准备为模拟输入，报告在 `test/Temp/LinuxRaceIdentity/<运行 ID>/`。
- [LinuxUpdate](LinuxUpdate/) 使用模拟下载响应和测试子进程验证更新包、启动确认和失败回滚。包内容依据 [LinuxPackageFiles.txt](../src/TerrariaSplit.Client/Updating/LinuxPackageFiles.txt)。验证完整本地包时，使用 `pwsh -NoProfile -File test/LinuxUpdate/Verify-PublishedLinuxUpdate.ps1 -ArchivePath $archive -Distribution Debian -User $linuxUser`，将变量设为实际包路径和 Linux 用户。脚本在私有 Xvfb 和临时 XDG 目录中启动更新器和桌面，检查备份与清理；`-RequireLog` 额外要求 INFO 完成日志。结果位于 `test/Results/LinuxUpdate/`。

## 原生游戏联测

在 Windows 仓库根目录运行，沿用上面的 `$game`。Linux 用户须已登录 Steam，安装原生 Terraria、Xvfb、xauth、Mesa 软件 OpenGL、X11/XCB 和 ICU。退出其他 Terraria 客户端。只使用 `test/Temp` 内的独立存档。

### 前台创图与观测

```powershell
$ErrorActionPreference = 'Stop'
dotnet publish test/LinuxObservation/TerrariaSplit.Linux.Observation.Smoke.csproj -c Release -r linux-x64 --self-contained true -m:1
wsl.exe -d Debian --exec sh test/LinuxObservation/run-client-smoke.sh "$game/Terraria.bin.x86_64" test/Temp/LinuxObservation/client-saves 600
```

脚本独占 Xvfb `:149`，默认创建人物和固定种子世界，验证目标路径、种子按钮悬停、进图、局中附加和事实读取。末尾参数是超时秒数，范围 10～1800。游戏客户端、日志和测试存档位于独立的测试环境。实机测试只结束自己启动的游戏。

在 `--exec` 和 `sh` 之间插入 `env 变量名=值` 选择场景：

- `TERRARIA_SPLIT_NATIVE_COMBINED=1` 验证中文名、外观模板和醉酒世界；`TERRARIA_SPLIT_NATIVE_INSTALLED=1` 使用测试目录中已有的世界；`TERRARIA_SPLIT_NATIVE_SKIP=1` 跳过高级菜单。这些场景分开运行。
- `TERRARIA_SPLIT_NATIVE_FILTER=1` 配合 `TERRARIA_WORLD_FILTER` 指向 Linux ABI8 库绝对路径。`TERRARIA_SPLIT_NATIVE_REJECTIONS` 为 1～100，控制高树木分数条件的候选次数。`TERRARIA_SPLIT_NATIVE_HOTKEY=1` 用 xdotool 触发测试用 F7。
- `TERRARIA_SPLIT_NATIVE_SECRETS` 为竖线分隔的秘密种子；`TERRARIA_SPLIT_NATIVE_ZENITH` 使用英文停止阶段名。接星用例验证轨迹和阶段，不统计实际接到的星数。
- `TERRARIA_SPLIT_NATIVE_FULLSCREEN=1` 使用独立的全屏测试目录；`TERRARIA_SPLIT_NATIVE_INVENTORY=1` 验证物品丢弃与拾回。可见 WSLg 输入测试须有人监督，不加入无人值守脚本。

### 竞速私有副本

[竞速面板](LinuxRace/) 使用 `--panel`，可追加 `--render` 输出截图。真实房间测试需要上一步生成的 329 格式测试世界。服务端构建必须显式指定独立输出目录，避免清理正式发布目录。

```powershell
$ErrorActionPreference = 'Stop'
$world = Get-ChildItem -LiteralPath test/Temp/LinuxObservation/client-saves/Worlds -Filter '*.wld' -File | Select-Object -First 1
if (!$world) { throw 'Create a test world first.' }
$lab = '.build/linux/race-test-' + [guid]::NewGuid().ToString('N')
$destination = [IO.Path]::GetFullPath($lab)
dotnet publish test/LinuxRace/TerrariaSplit.Linux.Race.Smoke.csproj -c Release -r linux-x64 --self-contained true -m:1
dotnet publish src/TerrariaSplit.Race.Server/TerrariaSplit.Race.Server.csproj -c Release -r linux-x64 --self-contained true -m:1 "-p:PublishDir=$destination"
wsl.exe -d Debian --exec sh test/LinuxRace/run-room.sh "$lab/TerrariaSplit.Race.Server" "test/Temp/LinuxObservation/client-saves/Worlds/$($world.Name)"
```

脚本使用回环服务端和隔离 Xvfb。Linux 原生客户端负责上传、建人、世界锁和同步进图；Windows 协议对端模拟游戏准备。测试核对私有进程身份后模拟异常退出，检查对端等待、原房间恢复、计时启动、关房解锁及普通历史隔离。

在独立显示中设置 `TERRARIA_SPLIT_TEST_SUITE=Native` 后，无参数运行测试宿主可验证 500 次连续菜单请求。传入测试世界路径可验证两次入场，`TERRARIA_SPLIT_TEST_RECOVER=1` 追加恢复验证。
