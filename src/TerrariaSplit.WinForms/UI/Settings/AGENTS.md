# Settings UI 局部约束

- `UI/Settings/` 负责 Windows 的诊断导出、设置提示与错误呈现。双端页面定义和校验使用 `Presentation/Settings`，编辑会话和配置／路线切换使用 `Client/Settings`，默认值与归一化归 `Configuration`。安装、重启、热键和自动化副作用交给 Shell/Host。
- 10 页可视化设置界面位于 `UI/Wpf/Settings/`，托管于 `UI/Wpf/Windows/SettingsWindow`；跨页联动统一走 `SettingsModelChange` / `ISettingsModelListener`，禁止直接持有其他页面控件；优先复用 `WpfSettingsUi`、`WpfSettingsPageBase`、`WpfSettingsDialogService` 与 `UI/Wpf/Theme` 控件样式。
- 异步操作必须可取消并在页面/窗体释放时停止；改动绑定时验证打开、编辑、保存与重载闭环。
