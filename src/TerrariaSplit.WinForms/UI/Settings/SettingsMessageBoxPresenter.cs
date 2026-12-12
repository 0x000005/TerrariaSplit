using System.Windows.Forms;

namespace TerrariaSplit.UI.Settings;

internal delegate DialogResult SettingsMessageBoxPresenter(
    IWin32Window owner,
    string text,
    string caption,
    MessageBoxButtons buttons,
    MessageBoxIcon icon);
