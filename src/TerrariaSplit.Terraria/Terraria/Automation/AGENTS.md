# Automation 局部约束

- 仅编排窗口激活、菜单驱动、存档准备、世界池安装与筛种循环；不实现生成模拟、内存布局解析或 UI 绘制。
- 所有步骤必须可取消、可记录。Windows 1.4.4 使用 `LegacyWorldCreationMenu` 与 `TerrariaMenuGeometry`；现代菜单通过 `TerrariaMenuObserver` 读取状态和目标，使用 `Terraria.Core/Automation` 的 `ModernCreationWorkflow` 与 `ObservedMenuSession` 决定流程、等待和重试。
- 存档清理/清点必须在世界池安装与建人之前执行；后台世界池仅操作私有 scratch 目录，严禁触碰用户 `Players/`/`Worlds/`。
- 生产筛选通过 `WorldSeedFilterEvaluator` 调用原生 ABI8 DLL。后台与竞速生成必须持有独立 `GenerationWorkspace` 直至产物被复制或入库。世界池由 `WorldPoolCoordinator` 调度，安装成功才提交 `PooledWorldLease`。改动流程或失败策略后运行自动化与筛选聚焦测试。
