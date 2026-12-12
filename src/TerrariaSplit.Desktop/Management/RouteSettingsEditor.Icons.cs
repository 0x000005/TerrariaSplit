using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Models;

namespace TerrariaSplit.Desktop.Management;

internal sealed partial class RouteSettingsEditor
{
    private static readonly string[] IconPatterns = ["*.png", "*.gif", "*.jpg", "*.jpeg", "*.bmp", "*.webp"];
    private bool pickingCustomIcon;
    private sealed record IconChoice(string Source, string TargetId, string Text)
    {
        public override string ToString() => Text;
    }

    private void RefreshConditionIcons()
    {
        if (!conditionDraft.TryGetCondition(draft.General.Language, out SplitCondition current, out _)) return;
        var selected = iconSource.SelectedItem as IconChoice;
        string source = selected?.Source ?? editedIcon.Source;
        string targetId = selected?.TargetId ?? editedIcon.TargetId;
        TargetChoice[] choices = SplitCatalog.InferTargetIds(current)
            .Select(id => SplitCatalog.TryGetTarget(id, out SplitTargetDefinition target) ? CreateTargetChoice(target) : null)
            .OfType<TargetChoice>().ToArray();
        IconChoice[] icons =
        [
            new(SplitIconOverrideSource.All, "", T("All icons")),
            .. choices.Select(choice => new IconChoice(SplitIconOverrideSource.Target, choice.Target.Id,
                string.Format(T("Single icon: {0}"), choice.Display))),
            new(SplitIconOverrideSource.CustomFile, "", string.Format(T("Single icon: {0}"), T("Custom image")))
        ];
        iconSource.ItemsSource = icons;
        iconSource.SelectedItem = icons.FirstOrDefault(option => option.Source == source &&
            (source != SplitIconOverrideSource.Target || option.TargetId.Equals(targetId, StringComparison.OrdinalIgnoreCase))) ?? icons[0];

        SplitIconOverride icon = editedIcon;
        iconFiles.Children.Clear();
        if (selectedEntry is not null)
        {
            iconFiles.Children.Add(ManagementUi.Heading(T("Icon files")));
            foreach (TargetChoice target in choices)
            {
                string id = target.Target.Id;
                Control file = fileInput(icon.AllIconFilePaths.GetValueOrDefault(id, string.Empty), value =>
                {
                    if (string.IsNullOrWhiteSpace(value)) icon.AllIconFilePaths.Remove(id);
                    else icon.AllIconFilePaths[id] = value;
                }, IconPatterns);
                file.Name = "ConditionIconPath" + id;
                var clear = ManagementUi.Button(T("Clear"), () =>
                    file.GetLogicalDescendants().OfType<TextBox>().Single().Text = string.Empty);
                var editor = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
                editor.Children.Add(file);
                Grid.SetColumn(clear, 1);
                editor.Children.Add(clear);
                iconFiles.Children.Add(ManagementUi.Row(target.Name, editor, "120,*"));
            }
        }
        RefreshIconAvailability();
    }

    private void ConfigureCustomIconSelection()
    {
        iconSource.ContainerPrepared += (_, args) =>
        {
            args.Container.RemoveHandler(InputElement.PointerReleasedEvent, IconOptionPointerReleased);
            args.Container.AddHandler(InputElement.PointerReleasedEvent, IconOptionPointerReleased, RoutingStrategies.Tunnel);
        };
        iconSource.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (updating || args.Key is not (Key.Enter or Key.Space or Key.Up or Key.Down or Key.Home or Key.End)) return;
            // Navigation while the popup is open is provisional. Enter/Space commits it;
            // closing with Escape or clicking outside must not launch a file dialog.
            if (iconSource.IsDropDownOpen && args.Key is not (Key.Enter or Key.Space)) return;
            if (!iconSource.IsDropDownOpen && args.Key is (Key.Enter or Key.Space)) return;
            QueueCustomIconSelection(requireChange: !iconSource.IsDropDownOpen);
        }, RoutingStrategies.Tunnel);
    }

    private void IconOptionPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (sender is not Control container || args.InitialPressMouseButton != MouseButton.Left ||
            iconSource.IndexFromContainer(container) != iconSource.ItemCount - 1) return;
        QueueCustomIconSelection(requireChange: false);
    }

    private void QueueCustomIconSelection(bool requireChange)
    {
        SplitRouteEntry? entry = selectedEntry;
        int previous = iconSource.SelectedIndex;
        Dispatcher.UIThread.Post(() =>
        {
            if (updating || pickingCustomIcon || iconSource.SelectedItem is not IconChoice { Source: SplitIconOverrideSource.CustomFile } || entry is null ||
                !ReferenceEquals(selectedEntry, entry) || (requireChange && iconSource.SelectedIndex == previous)) return;
            _ = PickCustomIconAsync();
        }, DispatcherPriority.Background);
    }

    internal void ApplyCustomIcon(string path)
    {
        editedIcon.FilePath = path;
        iconSource.SelectedIndex = iconSource.ItemCount - 1;
    }

    private async Task PickCustomIconAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        SplitIconOverride icon = editedIcon;
        SplitRouteEntry? entry = selectedEntry;
        pickingCustomIcon = true;
        try
        {
            IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("Custom image"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(T("Images")) { Patterns = IconPatterns }, FilePickerFileTypes.All]
            });
            if (!ReferenceEquals(selectedEntry, entry) || !ReferenceEquals(editedIcon, icon)) return;
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path)
            {
                ApplyCustomIcon(path);
            }
            else if (string.IsNullOrWhiteSpace(icon.FilePath))
            {
                iconSource.SelectedIndex = 0;
            }
        }
        catch (Exception exception)
        {
            error(exception.Message);
            if (ReferenceEquals(editedIcon, icon) && string.IsNullOrWhiteSpace(icon.FilePath)) iconSource.SelectedIndex = 0;
        }
        finally
        {
            pickingCustomIcon = false;
        }
    }
}
