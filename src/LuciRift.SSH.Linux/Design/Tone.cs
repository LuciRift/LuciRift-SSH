using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace LuciRift.SSH.Design;

/// <summary>
/// The colour a chip is shown in, from a short status word.
/// </summary>
/// <remarks>
/// As in the Windows build: "ok" is the success green, "warn" amber, "bad"
/// red, "muted" film, and anything else the accent. The words are always
/// shown too, so colour is never the only signal.
/// </remarks>
public static class Tone
{
    private static IBrush Find(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is IBrush brush
            ? brush
            : Brushes.Transparent;

    public static IBrush Fill(string? tone) => Find(tone switch
    {
        "ok" => "OkSoftBrush",
        "warn" => "WarnSoftBrush",
        "bad" => "BadSoftBrush",
        "muted" => "Film2Brush",
        _ => "AccentSoftBrush",
    });

    public static IBrush Edge(string? tone) => Find(tone switch
    {
        "ok" => "OkEdgeBrush",
        "warn" => "WarnEdgeBrush",
        "bad" => "BadEdgeBrush",
        "muted" => "LineSoftBrush",
        _ => "AccentEdgeBrush",
    });

    public static IBrush Ink(string? tone) => Find(tone switch
    {
        "ok" => "OkBrush",
        "warn" => "WarnBrush",
        "bad" => "BadBrush",
        "muted" => "Fg3Brush",
        _ => "AccentStrongBrush",
    });
}

public sealed class ToneFill : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Tone.Fill(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ToneEdge : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Tone.Edge(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ToneInk : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Tone.Ink(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
