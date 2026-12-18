using System.Windows.Media;

namespace SnapStep.Studio;

// Hex without a prefix also works in WordprocessingML. Freeze the WPF brushes for cross-thread rendering.
internal static class ExportStyle
{
    internal const string Navy = "041f42", Blue = "0257b7", Mist = "f2f6f9", Line = "dee4ec", Sky = "6fb1ff";
    internal const string Serif = "Georgia", Body = "Segoe UI", Strong = "Segoe UI Semibold";
    internal const string WebFont = "Poppins,'Segoe UI',Arial,sans-serif";
    internal const string Prerequisites = "Before you start", Result = "Check your result";

    private static SolidColorBrush Brush(string hex)
    {
        var result = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
        result.Freeze();
        return result;
    }

    internal static readonly SolidColorBrush Ink = Brush(Navy), Accent = Brush(Blue),
        Background = Brush(Mist), Divider = Brush(Line), Highlight = Brush(Sky);
}
