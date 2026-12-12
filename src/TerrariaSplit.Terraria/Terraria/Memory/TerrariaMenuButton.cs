using System.Drawing;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Terraria.Memory;

// Index is the game's own difficulty/evil value, world size code, special-seed index, or player-list index.
internal readonly record struct TerrariaMenuTarget(TerrariaMenuButton Button, int Index = 0, string? FilePath = null);

internal readonly record struct TerrariaMenuButtonPosition(Point Point, string Detail, IntPtr Element = default, SaveListScroll Scroll = default);
