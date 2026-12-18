using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SnapStep.Studio;

// The app preference and the Windows shell preference can differ. The title bar and
// native Fluent templates use ThemeMode.System. SnapStep's custom surfaces share this palette.
internal static class StudioTheme
{
    private static readonly (string Key, string Day, string Night)[] Colors =
    [
        ("Surface", "#FFFFFF", "#202226"), ("Ink", "#162035", "#F3F5F9"),
        ("Canvas", "#E9EDF2", "#121417"), ("TileFill", "#F5F7FB", "#292C32"),
        ("Field", "#FFFFFF", "#2D3036"), ("Edge", "#BAC7D7", "#565C67"),
        ("Line", "#DEE4EC", "#3A3F48"), ("Muted", "#52657B", "#B7C3D2"),
        ("Blue", "#005FB8", "#8DC7FF"), ("AccentFill", "#005FB8", "#155EA7"),
        ("Purple", "#6542A8", "#C7ADFF"), ("Tint", "#E5F1FF", "#243E5B"),
        ("NoticeFill", "#F1F6FC", "#233347"), ("Warning", "#FFF2DA", "#4D371C"),
        ("NoticeInk", "#233E59", "#F0F4FB"), ("Good", "#126345", "#7ADAB2"),
        ("RecordInk", "#B22436", "#FF9EAC")
    ];

    internal static bool IsDark
    {
        get
        {
            try
            {
                return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) is 0;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            { return SystemColors.WindowColor.R < 128; }
        }
    }

    internal static void Watch(Window window)
    {
        Apply(window, IsDark);
        window.SetResourceReference(Control.BackgroundProperty, "Surface");
        window.SetResourceReference(Control.ForegroundProperty, "Ink");
        void Changed(object sender, UserPreferenceChangedEventArgs args)
        {
            if (!window.Dispatcher.HasShutdownStarted)
                window.Dispatcher.InvokeAsync(() => Apply(window, IsDark));
        }
        SystemEvents.UserPreferenceChanged += Changed;
        window.Closed += (_, _) => SystemEvents.UserPreferenceChanged -= Changed;
    }

    internal static void Apply(Window window, bool dark)
    {
        foreach (var (key, day, night) in Colors)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? night : day);
            if (SystemParameters.HighContrast)
                color = key switch
                {
                    "Surface" or "Canvas" or "TileFill" or "Field" or "Warning" or "NoticeFill" or "Tint" => SystemColors.WindowColor,
                    "AccentFill" => SystemColors.HighlightColor,
                    _ => SystemColors.WindowTextColor
                };
            if (window.Resources[key] is SolidColorBrush { IsFrozen: false } existing)
                existing.Color = color;
            else window.Resources[key] = new SolidColorBrush(color);
        }
        if (window is MainWindow studio) studio.PaletteChanged();
    }

    internal static T Styled<T>(T control, string background = "Field") where T : Control
    {
        control.SetResourceReference(Control.ForegroundProperty, "Ink");
        control.SetResourceReference(Control.BackgroundProperty, background);
        control.SetResourceReference(Control.BorderBrushProperty, "Edge");
        return control;
    }
}
