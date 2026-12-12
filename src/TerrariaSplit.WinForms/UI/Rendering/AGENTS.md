# Rendering 局部约束

- 纯绘制层：仅消费不可变 `AppSettings`、`UiPalette`、`SplitLayout`、快照与动画模型，不读取应用可变状态，不触发命令、文件、音效或自动化。
- 明确 GDI+ 资源所有权并复用 `OverlayRenderResources` / `BossIconCache`；主状态层与 `TimerOverlayForm` 共享同一套布局和缩放来源。
- `Presentation/Overlay` 负责布局、图标状态和动画时间轴。主时间与小数的基线、指示点和完成动画的水平中心使用 `TimerTextLayout`；隐藏列不参与尺寸或位置计算。
- 改动布局、文字效果、图标或动画模型时同步校验 `OverlayCompositeLayoutCalculator`、Windows 重绘范围与双端 `Overlay` 套件，命令见 [测试指南](../../../../test/AGENTS.md)。
