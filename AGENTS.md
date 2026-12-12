# TerrariaSplit 开发与维护约束

> 架构全景与模块细节见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)；产品语义、UI 与业务规则见 [docs/DESIGN.md](docs/DESIGN.md)；原生筛选器 ABI8 契约见 `../TerrariaResourceJudge/docs/ABI.md`。

## Windows 构建与运行

在仓库根目录使用 PowerShell 7、.NET 10 SDK 和 Windows x86 C++ 编译工具。跨端套件、隔离桌面及原生游戏联测见 [test/AGENTS.md](test/AGENTS.md)。

- **还原**（首次签出或增删依赖后）：
  ```powershell
  dotnet restore TerrariaSplit.slnx -m:1
  ```
- **日常构建与运行客户端**（复用增量缓存）：
  ```powershell
  dotnet build src\TerrariaSplit.WinForms\TerrariaSplit.WinForms.csproj --no-restore
  dotnet run --project src\TerrariaSplit.WinForms\TerrariaSplit.WinForms.csproj --no-build
  ```
- **构建并运行测试**（执行测试前须先构建测试项目或全量解决方案）：
  ```powershell
  dotnet build test\TerrariaSplit.Tests.csproj --no-restore
  dotnet run --project test\TerrariaSplit.Tests.csproj --no-build
  ```
- **提交/发布前确定性全量构建**：
  ```powershell
  dotnet build TerrariaSplit.slnx --no-restore -m:1 -p:UseSharedCompilation=false
  ```
- **发布与清理**（发布仅产出目录，不自动压缩）：
  ```powershell
  pwsh -NoProfile -File eng\Publish-Release.ps1 -Version $version
  ```
  `$version` 为四段版本号，可追加 `-beta`。产品版本和目录包含后缀，程序集及文件版本只使用数字。`-ClientOnly` 与 `-ServerOnly` 分别仅构建客户端或服务端。工作区清理使用 `eng/Clean-Workspace.ps1`；先预览范围，确认后加 `-Execute`，按需加 `-IncludeIde`。
- **专项选项**：
  - 跳过 MemoryBridge 构建：`-p:TerrariaSplitSkipMemoryBridge=true`
  - 原生集成套件：`$env:TERRARIA_SPLIT_TEST_SUITE='Native'` 后运行测试
  - 聚焦测试：`$env:TERRARIA_SPLIT_TEST_FILTER='<关键字>'` 后运行测试
  - 诊断工具：`dotnet run --project test\TerrariaSplit.Diagnostics.csproj --no-restore -- <命令及参数>`

## Linux 构建与 WSLg 预览

在 Windows 仓库根目录使用 PowerShell 7 和 .NET 10 SDK。WSL 发行版需要支持图形应用。命令中的 `Debian` 可替换为本机发行版名，WSL 默认用户应与登录 Linux Steam 的用户一致。

首次构建原生筛选库或筛选器源码更新时运行：

```powershell
pwsh -NoProfile -File eng/linux/worldfilter/Build-WorldFilter.ps1
```

脚本使用相邻的 TerrariaResourceJudge 源码与 WSL 构建工具。需要 bookworm 软件源、CMake、make 和 binutils；可通过 `-CMake` 指定 Linux 中的 CMake。GCC 12 工具链解压到 `.build`，不替换系统编译器。输出为 `.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so`。

构建并启动测试客户端：

```powershell
$ErrorActionPreference = 'Stop'
$preview = '.build/linux/desktop-preview/' + [guid]::NewGuid().ToString('N')
& ./eng/Publish-LinuxDesktopPreview.ps1 -StagingRoot (Join-Path $PWD $preview)
$package = (Get-ChildItem -LiteralPath $preview -Directory).Name
$linuxHome = (wsl.exe -d Debian --exec printenv HOME).Trim()
wsl.exe -d Debian --exec env "XDG_DATA_HOME=$linuxHome/.local/share/TerrariaSplit-Test" "./$preview/$package/TerrariaSplit.Desktop"
```

在同一 PowerShell 会话中，重复最后一行即可启动同一构建。`XDG_DATA_HOME` 隔离计时器数据，Terraria 的存档目录单独指定。涉及存档写入的自动化测试请使用[独立游戏存档](test/AGENTS.md#原生游戏联测)。

`eng/Publish-LinuxDesktopPreview.ps1 -Archive` 同时生成带执行权限和更新清单的 `.tar.gz`。正式发布使用 `eng/Publish-Release.ps1 -Version <版本> -IncludeLinuxClient`，产物为目录。Linux 更新器校验完整安装包并等待桌面就绪确认，安装目录的同级备份用于失败恢复。

## 核心工程红线

以下架构边界由 `QualityGateTests` 持续校验：

- **单向依赖**：严格保持 23 个生产项目的声明依赖方向——全图无环、`Terraria` 不依赖 `Storage` 或 `WinForms`、`Race.Client` 不依赖 UI、`Domain` 与 `Application` 保持零平台副作用。
- **双端职责**：共享业务时序放在 `Application`、`Client`、`Terraria.Core`，展示与交互规则放在 `Presentation`。平台层处理系统输入、运行时观测、进程启动、存档身份和控件绘制。普通观测只读；Windows UI 缩放增强与竞速分别按显式开关启用，Linux 竞速使用私有游戏副本。
- **单向数据流**：外部输入统一转为 `AppCommand`/`SystemEvent`，经 `ApplicationController` 产出 `ApplicationEffect` 与 `DisplayInvalidation`，由外层 Shell/执行器落地副作用；跨线程一律传递不可变快照。
- **跨位数统一入口**：所有 32 位 CLRMD 探测与注入统一走 `TerrariaSplit.MemoryBridge`（`win-x86`），不在其他项目另建注入器或探测进程；修改协议、参数或位数时同步更新 `MemoryBridge.targets`、`Payload`/`Bootstrap`、消费方与测试。
- **版本与竞速门禁**：Windows 普通功能按 `1.4.4`/`1.4.5`/`1.4.6+` 版本组路由，Linux 使用 `1.4.6+`。竞速仅允许 `1.4.6.x` 的 Windows x86 和 Linux x64 游戏同房，按平台身份恢复，使用同一确定性协议与世界格式 `329`，按成员签名及关键 IL 结构验证，不绑定固定 MVID、Token 或完整方法哈希。
- **原生筛选契约**：
  - Windows 使用 `../TerrariaResourceJudge/out/resourcejudge-release/abi8-current/TerrariaSplit.WorldFilter.dll`，Linux 使用 `.build/linux/worldfilter/build/TerrariaSplit.WorldFilter.so`。两端使用 72 字节 ABI8，`1.4.4`/`1.4.5` 传 `1458`，`1.4.6+` 传 `1461`，仅接受版本与指纹一致的响应；
  - 单世界自动预算 `max(1,min(6,floor(3×可用物理核/4)))`，多候选并发固定每世界 1 线程。物理核识别由平台实现，`Terraria.Core/Filtering` 统一管理预算和调用，实际预留数原样传给原生库。
- **日志与故障规范**：
  - 共享接口为 `Microsoft.Extensions.Logging`（`AppLog`），`Domain` 零日志依赖，`Race.Client` 仅接收 `ILoggerFactory`；
  - 日志消息、事件码、字段名与故障报告统一使用英文，并由 `TERRARIA_SPLIT_LOG_LEVEL` 控制环境变量级别；
  - 级别分工：候选未命中与重试记 `DEBUG`，用户取消记 `INFO`，可恢复降级记 `WARN`，最终操作失败经 `AppLog.Failure` 记一次 `ERROR`（向上传播只补充上下文，不重复记同级 `ERROR`）；禁止逐轮询 tick 输出日志。

## 构建、目录与变更联动

- **构建输出与版本真源**：中间产物由 [Directory.Build.props](Directory.Build.props) 统一托管在 `.build/`，禁止在单个 `.csproj` 中配置 `BaseOutputPath`/`OutputPath` 或使用 `dotnet build -o`；版本号唯一真源为 `TerrariaSplitProductVersion`，发布产物输出至 `publish/<产品名>-v<版本>-<平台>/`。
- **数据隔离**：用户数据（`Settings/`、`Data/`、`Worlds/`、`terrariasplit.log`）严禁写入 `src/` 或打入发布包；测试临时文件只放 `test/Temp/`，保留结果放 `test/Results/`。
- **构建进程异常**：若出现无编译错误但构建失败或 `dotnet` 子进程异常堆积，先停止并仅清理本次残留进程，再以 `-m:1` 重试。
- **设置项变更联动**：新增或修改设置项时同步核对 `settings.default.json`、`AppSettingsCloner`、`SettingsNormalizer`、持久化、当前 run 收尾、UI 绑定与 `WorldPoolSignature`。
- **参考与局部约束**：优先复用现有 helper、主题控件、模型与测试风格；核对游戏原版实现时只读参考 `..\reference\Terraria1458` / `..\reference\Terraria1460`；修改重点子目录前先阅读对应目录下的局部 `AGENTS.md`。
