using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Jarvis;

/// <summary>
/// A small message in the corner of the recorded display. It never takes focus or clicks, so it cannot
/// minimise a game, and it is hidden from capture, so it does not end up in clips.
/// </summary>
public sealed class Toast : Window
{
    private static Toast? _current;
    private readonly DispatcherTimer _life = new();

    /// <param name="seconds">How long it stays. Problems get two more, they take longer to read.</param>
    public static void Show(string title, string detail, nint monitor, bool problem, Corner corner = Corner.TopRight, int seconds = 3)
    {
        try
        {
            _current?.Close();
            _current = new Toast(title, detail, problem);
            _current._life.Interval = TimeSpan.FromSeconds(problem ? seconds + 2 : seconds);
            _current.Place(monitor, corner);
        }
        catch (Exception e) { Log.Write($"Toast: {e.Message}"); }
    }

    private Toast(string title, string detail, bool problem)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;
        Background = (Brush)Application.Current.FindResource("Glass");
        var text = new StackPanel { Margin = new Thickness(16, 11, 20, 13), MaxWidth = 340 };
        text.Children.Add(new TextBlock { Text = title, FontFamily = (FontFamily)Application.Current.FindResource("Din"), FontSize = 17, Foreground = problem ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9C, 0x8A)) : (Brush)Application.Current.FindResource("Phosphor") });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xD5, 0xE4, 0xDD)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        Content = text;
        _life.Tick += (_, _) => Close();
        Closed += (_, _) => { _life.Stop(); if (_current == this) _current = null; };
    }

    /// <summary>Makes a window ignore the mouse and keyboard, and stay out of recordings.</summary>
    internal static nint MakeGhost(Window window)
    {
        nint handle = new WindowInteropHelper(window).EnsureHandle();
        const int exStyle = -20, transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        SetWindowLongPtrW(handle, exStyle, GetWindowLongPtrW(handle, exStyle) | transparent | toolWindow | noActivate);
        SetWindowDisplayAffinity(handle, 0x11); // exclude from capture; Windows 10 2004 and later, harmless before
        return handle;
    }

    private void Place(nint monitor, Corner corner) => MoveToCorner(this, MakeGhost(this), monitor, corner, 3, _life.Start, Application.Current.Windows.OfType<Indicator>().FirstOrDefault());

    /// <summary>Shows a window in a corner of a monitor, at that monitor's scaling.</summary>
    internal static void MoveToCorner(Window window, nint handle, nint monitor, Corner corner, int gapFraction, Action? then = null, Indicator? beside = null)
    {
        if (monitor == 0) monitor = MonitorFromPoint(0, 1);
        var info = new ForegroundApp.MonitorInfo { Size = Marshal.SizeOf<ForegroundApp.MonitorInfo>() };
        ForegroundApp.GetMonitorInfoW(monitor, ref info);
        const uint noSize = 1, noActivateFlag = 0x10, noZOrder = 4;
        SetWindowPos(handle, 0, info.Work.Left, info.Work.Top, 0, 0, noSize | noActivateFlag | noZOrder); // pick up this monitor's scaling first
        window.Show();
        window.UpdateLayout();
        GetWindowRect(handle, out var r);
        int gap = (r.Bottom - r.Top) / gapFraction;
        int x = corner is Corner.TopLeft or Corner.BottomLeft ? info.Work.Left + gap : info.Work.Right - (r.Right - r.Left) - gap;
        int y = corner is Corner.TopLeft or Corner.TopRight ? info.Work.Top + gap : info.Work.Bottom - (r.Bottom - r.Top) - gap;
        // Keep clear of a status badge that sits in the same corner.
        if (beside is { IsVisible: true } && GetWindowRect(new WindowInteropHelper(beside).Handle, out var b) && b.Right > x && b.Left < x + r.Right - r.Left && b.Top < y + r.Bottom - r.Top && b.Bottom > y)
            y = corner is Corner.TopLeft or Corner.TopRight ? b.Bottom + gap / 2 : b.Top - (r.Bottom - r.Top) - gap / 2;
        SetWindowPos(handle, 0, x, y, 0, 0, noSize | noActivateFlag | noZOrder);
        then?.Invoke();
    }

    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out ForegroundApp.Rect rect);
    [DllImport("user32")] private static extern nint MonitorFromPoint(long point, uint flags);
}
