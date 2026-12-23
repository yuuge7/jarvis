using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Jarvis;

/// <summary>
/// The colours of the faceplate, light or dark. App.xaml holds the light ones. Controls refer to them as dynamic
/// resources, so a change shows at once. The display (Glass, Phosphor) is dark in both.
/// </summary>
public static class Theme
{
    private static readonly Dictionary<string, string> Dark = new()
    {
        ["Face"] = "#1D2223", ["Panel"] = "#272D2E", ["PanelHover"] = "#323A3B", ["Field"] = "#3A4344", ["Line"] = "#434D4D", ["Edge"] = "#76827F",
        ["Ink"] = "#E7EBE8", ["Muted"] = "#A7B3AF", ["Cobalt"] = "#3D63E6", ["CobaltHover"] = "#3254CC", ["Accent"] = "#A3B6FF", ["Red"] = "#FF8F7D", ["Pick"] = "#3B4778", ["Veil"] = "#1EFFFFFF",
    };
    private static Dictionary<string, object>? _light;
    private static Look _look;
    private static bool _listening;

    public static bool IsDark { get; private set; }

    public static void Apply(Look look)
    {
        _look = look;
        if (!_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.BeginInvoke(() => Apply(_look)); };
        }
        bool dark = look == Look.Dark || (look == Look.Windows && WindowsIsDark());
        var resources = Application.Current.Resources;
        _light ??= Dark.Keys.ToDictionary(k => k, k => resources[k]);
        if (dark == IsDark) return;
        IsDark = dark;
        foreach (var (name, colour) in Dark) resources[name] = dark ? Brush(colour) : _light[name];
        foreach (Window w in Application.Current.Windows) PaintTitle(w);
    }

    private static SolidColorBrush Brush(string colour) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)); b.Freeze(); return b; }

    private static bool WindowsIsDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch { return false; }
    }

    /// <summary>Gives a window a title bar that fits. Call it from the constructor.</summary>
    public static void Dress(Window window) => window.SourceInitialized += (_, _) => PaintTitle(window);

    private static void PaintTitle(Window window)
    {
        if (window.WindowStyle == WindowStyle.None || new WindowInteropHelper(window).Handle is not (not 0 and var handle)) return;
        int dark = IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, 20, dark, 4) != 0) DwmSetWindowAttribute(handle, 19, dark, 4); // 19 before Windows 10 2004
    }

    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
