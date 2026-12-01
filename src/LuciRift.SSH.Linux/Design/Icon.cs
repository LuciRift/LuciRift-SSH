using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace LuciRift.SSH.Design;

/// <summary>
/// A line icon, drawn in the text colour it sits in.
/// </summary>
/// <remarks>
/// The Windows build uses glyphs from Segoe Fluent Icons, which Linux does
/// not have. These are simple outline drawings on a 24 by 24 grid with a two
/// unit stroke and round ends, scaled to the control, so they follow the
/// button or label's foreground the way a font glyph would.
/// </remarks>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string?> KindProperty =
        AvaloniaProperty.Register<Icon, string?>(nameof(Kind));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<Icon>();

    static Icon()
    {
        AffectsRender<Icon>(KindProperty, ForegroundProperty);
    }

    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private static readonly Dictionary<string, Geometry> Cache = [];

    private static readonly Dictionary<string, string> Paths = new()
    {
        ["plus"] = "M12,5 V19 M5,12 H19",
        ["search"] = "M4,11 A7,7 0 1 1 18,11 A7,7 0 1 1 4,11 Z M16,16 L20.5,20.5",
        ["server"] = "M4,4 H20 V10 H4 Z M4,14 H20 V20 H4 Z M8,7 H8.5 M8,17 H8.5",
        ["terminal"] = "M4,17 L10,11 L4,5 M12,19 H20",
        ["shield"] = "M12,3 L20,6 V12 C20,16.5 16.5,20 12,21 C7.5,20 4,16.5 4,12 V6 Z M9,12 L11,14 L15,10",
        ["settings"] = "M4,6 H13 M17,6 H20 M4,12 H7 M11,12 H20 M4,18 H11 M15,18 H20 M13,4 V8 M17,4 V8 M7,10 V14 M11,10 V14 M11,16 V20 M15,16 V20",
        ["trash"] = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,20 H17 L18,7 M10,11 V16 M14,11 V16",
        ["arrow"] = "M5,12 H19 M13,6 L19,12 L13,18",
        ["refresh"] = "M20,12 A8,8 0 1 1 17.66,6.34 M20,4 V9 H15",
        ["close"] = "M6,6 L18,18 M18,6 L6,18",
        ["upload"] = "M12,16 V4 M7,9 L12,4 L17,9 M4,20 H20",
        ["download"] = "M12,4 V16 M7,11 L12,16 L17,11 M4,20 H20",
        ["folder"] = "M3,7 C3,5.9 3.9,5 5,5 H9 L11,7 H19 C20.1,7 21,7.9 21,9 V17 C21,18.1 20.1,19 19,19 H5 C3.9,19 3,18.1 3,17 Z",
        ["folderPlus"] = "M3,7 C3,5.9 3.9,5 5,5 H9 L11,7 H19 C20.1,7 21,7.9 21,9 V17 C21,18.1 20.1,19 19,19 H5 C3.9,19 3,18.1 3,17 Z M12,10 V16 M9,13 H15",
        ["file"] = "M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19",
        ["link"] = "M10,14 L14,10 M8,11 L6,13 C4.6,14.4 4.6,16.6 6,18 C7.4,19.4 9.6,19.4 11,18 L13,16 M16,13 L18,11 C19.4,9.6 19.4,7.4 18,6 C16.6,4.6 14.4,4.6 13,6 L11,8",
        ["up"] = "M12,19 V5 M6,11 L12,5 L18,11",
        ["edit"] = "M4,20 H8 L19,9 L15,5 L4,16 Z M13,7 L17,11",
        ["external"] = "M14,4 H20 V10 M20,4 L11,13 M18,14 V20 H4 V6 H10",
        ["power"] = "M12,3 V12 M6.34,6.34 A8,8 0 1 0 17.66,6.34",
        ["clock"] = "M3,12 A9,9 0 1 1 21,12 A9,9 0 1 1 3,12 Z M12,7 V12 L15,14",
        ["key"] = "M4,15 A4,4 0 1 0 12,15 A4,4 0 1 0 4,15 Z M10.8,12.2 L20,3 M16,7 L19,10 M18,5 L21,8",
        ["save"] = "M5,4 H16 L20,8 V20 H4 V4 Z M8,4 V9 H15 V4 M8,20 V14 H16 V20",
        ["copy"] = "M9,9 H20 V20 H9 Z M5,15 H4 V4 H15 V5",
        ["paste"] = "M9,4 H15 V7 H9 Z M7,5 H5 V21 H19 V5 H17",
        ["select"] = "M4,4 H8 M16,4 H20 V8 M20,16 V20 H16 M8,20 H4 V16 M4,8 V4 M9,9 H15 V15 H9 Z",
        ["eraser"] = "M8,20 H20 M5,15 L14,6 L19,11 L10,20 H8 Z M9,11 L14,16",
    };

    public override void Render(DrawingContext context)
    {
        if (Kind is null || !Paths.TryGetValue(Kind, out var data)) return;
        if (!Cache.TryGetValue(Kind, out var geometry))
        {
            geometry = Geometry.Parse(data);
            Cache[Kind] = geometry;
        }

        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var scale = size / 24;
        var x = (Bounds.Width - size) / 2;
        var y = (Bounds.Height - size) / 2;
        var pen = new Pen(Foreground ?? Brushes.White, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
        {
            context.DrawGeometry(null, pen, geometry);
        }
    }
}
