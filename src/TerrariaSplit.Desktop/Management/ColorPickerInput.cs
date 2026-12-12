using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Management;

/// <summary>Exact color text and a lazily created, platform-neutral HSV/RGBA picker.</summary>
internal sealed class ColorPickerInput : UserControl
{
    private readonly TextBox input;
    private readonly ColorSwatch swatch = new() { Width = 20, Height = 20 };

    public ColorPickerInput(string value, Action<string> changed, Func<string, string> translate, string fallback = "#FFFFFF")
    {
        input = new TextBox { Text = value, FontFamily = new FontFamily("monospace"), MinWidth = 0 };
        AutomationProperties.SetName(input, translate("Color value"));
        var button = new Button { Content = swatch, Padding = new Thickness(2), MinHeight = ManagementDesign.ControlHeight };
        AutomationProperties.SetName(button, translate("Choose color"));
        ToolTip.SetTip(button, translate("Choose color"));
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            Color pending = Color.TryParse(input.Text, out var current) ? current : Colors.White;
            var picker = new ColorPickerPanel(color => pending = color, translate);
            picker.SetColor(pending);
            var dialog = new Window
            {
                Title = translate("Choose color"), SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Classes = { "management" }
            };
            var ok = ManagementUi.Button(translate("OK"), () => dialog.Close(true));
            ok.IsDefault = true;
            ok.Classes.Add("primary");
            var cancel = ManagementUi.Button(translate("Cancel"), () => dialog.Close(false));
            cancel.IsCancel = true;
            var actions = ManagementUi.Actions(cancel, ok);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            var content = ManagementUi.Stack(picker, actions);
            content.Margin = new Thickness(16);
            dialog.Content = content;
            if (await dialog.ShowDialog<bool>(owner)) SetPickedColor(pending);
        };
        input.TextChanged += (_, _) =>
        {
            var parsed = ColorText.Parse(input.Text, ColorText.Parse(fallback, System.Drawing.Color.White));
            swatch.Color = Color.FromArgb(parsed.A, parsed.R, parsed.G, parsed.B);
            changed(ColorText.Format(parsed));
        };
        if (Color.TryParse(value, out Color initial)) swatch.Color = initial;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(input);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        Content = row;
    }

    public bool IsValid => !ColorText.Parse(input.Text, System.Drawing.Color.Empty).IsEmpty;

    private void SetPickedColor(Color color) => input.Text = color.A == byte.MaxValue
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private sealed class ColorPickerPanel : UserControl
    {
        private readonly ColorField field = new();
        private readonly NumericUpDown[] channels = new NumericUpDown[4];
        private readonly Action<Color> changed;
        private bool synchronizing;

        public ColorPickerPanel(Action<Color> changed, Func<string, string> translate)
        {
            this.changed = changed;
            var body = ManagementUi.Stack(field);
            var channelRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 8 };
            string[] labels = ["R", "G", "B", "A"];
            string[] names = [translate("Red"), translate("Green"), translate("Blue"), translate("Alpha")];
            for (int index = 0; index < channels.Length; index++)
            {
                var channel = new NumericUpDown { Minimum = 0, Maximum = 255, Increment = 1, FormatString = "0", MinWidth = 64 };
                channels[index] = channel;
                AutomationProperties.SetName(channel, names[index]);
                channel.ValueChanged += (_, _) =>
                {
                    if (synchronizing) return;
                    Color color = Color.FromArgb(Value(3), Value(0), Value(1), Value(2));
                    field.SetColor(color);
                    changed(color);
                };
                var cell = ManagementUi.Stack(ManagementUi.Text(labels[index], 12, ManagementUi.Muted), channel);
                Grid.SetColumn(cell, index);
                channelRow.Children.Add(cell);
            }
            field.ColorChanged += color => { SetColor(color); this.changed(color); };
            ToolTip.SetTip(field, translate("Saturation / brightness, hue, opacity"));
            body.Children.Add(channelRow);
            var palette = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (string preset in new[] { "#FFFFFF", "#000000", "#101010", "#60CDFF", "#90EE90", "#F08080", "#FFD35A", "#69A7FF", "#00000000" })
            {
                Color color = Color.Parse(preset);
                var button = new Button { Content = new ColorSwatch { Color = color, Width = 20, Height = 20 }, Padding = new Thickness(4), Margin = new Thickness(0, 4, 4, 0) };
                AutomationProperties.SetName(button, color.A == 0 ? translate("Transparent") : preset);
                ToolTip.SetTip(button, color.A == 0 ? translate("Transparent") : preset);
                button.Click += (_, _) => { SetColor(color); changed(color); };
                palette.Children.Add(button);
            }
            body.Children.Add(palette);
            Width = 288;
            Content = body;
        }

        public void SetColor(Color color)
        {
            synchronizing = true;
            try
            {
                field.SetColor(color);
                channels[0].Value = color.R;
                channels[1].Value = color.G;
                channels[2].Value = color.B;
                channels[3].Value = color.A;
            }
            finally { synchronizing = false; }
        }

        private byte Value(int index) => (byte)Math.Clamp(channels[index].Value ?? 0, 0, 255);
    }

    private sealed class ColorField : Control
    {
        private double hue;
        private double saturation;
        private double brightness = 1;
        private byte alpha = 255;
        private int? dragging;

        public ColorField() { Height = 216; ClipToBounds = true; }
        public event Action<Color>? ColorChanged;

        public void SetColor(Color color)
        {
            double red = color.R / 255d;
            double green = color.G / 255d;
            double blue = color.B / 255d;
            double maximum = Math.Max(red, Math.Max(green, blue));
            double minimum = Math.Min(red, Math.Min(green, blue));
            double difference = maximum - minimum;
            if (difference > 0)
            {
                double sector = maximum == red ? (green - blue) / difference
                    : maximum == green ? (blue - red) / difference + 2 : (red - green) / difference + 4;
                hue = (sector * 60 + 360) % 360;
            }
            saturation = maximum == 0 ? 0 : difference / maximum;
            brightness = maximum;
            alpha = color.A;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            Rect square = new(0, 0, Bounds.Width, 160);
            context.DrawRectangle(Gradient(Colors.White, Hsv(hue, 1, 1)), null, square);
            context.DrawRectangle(Gradient(Colors.Transparent, Colors.Black, vertical: true), null, square);
            var hues = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative) };
            for (int index = 0; index <= 6; index++) hues.GradientStops.Add(new GradientStop(Hsv(index * 60, 1, 1), index / 6d));
            context.DrawRectangle(hues, null, new Rect(0, 172, Bounds.Width, 16));
            Rect opacity = new(0, 200, Bounds.Width, 16);
            DrawCheckerboard(context, opacity);
            Color opaque = Hsv(hue, saturation, brightness);
            context.DrawRectangle(Gradient(Color.FromArgb(0, opaque.R, opaque.G, opaque.B), opaque), null, opacity);
            Point point = new(Math.Clamp(saturation * Bounds.Width, 4, Math.Max(4, Bounds.Width - 4)), Math.Clamp((1 - brightness) * square.Height, 4, square.Height - 4));
            context.DrawEllipse(null, new Pen(Brushes.Black, 3), point, 4, 4);
            context.DrawEllipse(null, new Pen(Brushes.White, 1.5), point, 4, 4);
            Marker(hue / 360, 172);
            Marker(alpha / 255d, 200);

            void Marker(double position, double top)
            {
                double x = Math.Clamp(position * Bounds.Width, 2, Math.Max(2, Bounds.Width - 2));
                context.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(x - 2, top, 4, 16));
                context.DrawRectangle(null, new Pen(Brushes.White, 1), new Rect(x - 2, top, 4, 16));
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Point point = e.GetPosition(this);
            dragging = point.Y <= 160 ? 0 : point.Y is >= 172 and <= 188 ? 1 : point.Y >= 200 ? 2 : null;
            if (!dragging.HasValue) return;
            e.Pointer.Capture(this);
            UpdateColor(point);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (dragging.HasValue) UpdateColor(e.GetPosition(this));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!dragging.HasValue) return;
            dragging = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { dragging = null; base.OnPointerCaptureLost(e); }

        private void UpdateColor(Point point)
        {
            double horizontal = Math.Clamp(point.X / Math.Max(1, Bounds.Width), 0, 1);
            if (dragging == 0) { saturation = horizontal; brightness = 1 - Math.Clamp(point.Y / 160, 0, 1); }
            else if (dragging == 1) hue = Math.Min(359.999, horizontal * 360);
            else alpha = (byte)Math.Round(horizontal * 255);
            Color color = Hsv(hue, saturation, brightness);
            InvalidateVisual();
            ColorChanged?.Invoke(Color.FromArgb(alpha, color.R, color.G, color.B));
        }

        private static Color Hsv(double hue, double saturation, double value)
        {
            double sector = ((hue % 360) + 360) % 360 / 60;
            double chroma = value * saturation;
            double second = chroma * (1 - Math.Abs(sector % 2 - 1));
            double offset = value - chroma;
            (double red, double green, double blue) = sector switch
            {
                < 1 => (chroma, second, 0d), < 2 => (second, chroma, 0d), < 3 => (0d, chroma, second),
                < 4 => (0d, second, chroma), < 5 => (second, 0d, chroma), _ => (chroma, 0d, second)
            };
            return Color.FromRgb((byte)Math.Round((red + offset) * 255), (byte)Math.Round((green + offset) * 255), (byte)Math.Round((blue + offset) * 255));
        }
    }

    private sealed class ColorSwatch : Control
    {
        static ColorSwatch() => AffectsRender<ColorSwatch>(IsEffectivelyEnabledProperty);
        private Color color = Colors.White;
        public Color Color { get => color; set { color = value; InvalidateVisual(); } }
        public override void Render(DrawingContext context)
        {
            Rect bounds = new(Bounds.Size);
            if (!IsEffectivelyEnabled)
            {
                context.DrawRectangle(ManagementUi.DisabledSelected, new Pen(ManagementUi.Divider), bounds);
                return;
            }
            DrawCheckerboard(context, bounds);
            context.DrawRectangle(new SolidColorBrush(color), new Pen(ManagementUi.Divider), bounds);
        }
    }

    private static LinearGradientBrush Gradient(Color start, Color end, bool vertical = false) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(vertical ? 0 : 1, vertical ? 1 : 0, RelativeUnit.Relative),
        GradientStops = [new GradientStop(start, 0), new GradientStop(end, 1)]
    };

    private static void DrawCheckerboard(DrawingContext context, Rect bounds)
    {
        context.DrawRectangle(Brushes.LightGray, null, bounds);
        const int size = 6;
        for (int row = 0; row < Math.Ceiling(bounds.Height / size); row++)
            for (int column = row % 2; column < Math.Ceiling(bounds.Width / size); column += 2)
                context.DrawRectangle(Brushes.Gray, null, new Rect(bounds.X + column * size, bounds.Y + row * size,
                    Math.Min(size, bounds.Width - column * size), Math.Min(size, bounds.Height - row * size)));
    }
}
