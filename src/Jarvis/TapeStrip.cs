using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Jarvis;

/// <summary>
/// The replay buffer drawn as a strip of tape, oldest on the left, now on the right. The solid line is footage
/// held in memory and the bars are its actual sound, so a glance shows what a save would catch.
/// </summary>
public sealed class TapeStrip : FrameworkElement
{
    public const int Bars = 240;

    private static readonly DependencyProperty GlowProperty = DependencyProperty.Register("Glow", typeof(double), typeof(TapeStrip), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Color Phosphor = Color.FromRgb(0x8F, 0xE0, 0xC0);
    private static readonly Brush Lit = Frozen(Phosphor), Unlit = Frozen(Color.FromRgb(0x2C, 0x4A, 0x42)), Text = Frozen(Color.FromRgb(0xA9, 0xC4, 0xBA));
    private static readonly Typeface Din = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly float[] _peaks = new float[Bars];
    private double _held;
    private int _seconds = 60;

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public void Show(float[] peaks, double held, int seconds)
    {
        peaks.CopyTo(_peaks, 0);
        (_held, _seconds) = (Math.Clamp(held, 0, 1), seconds);
        InvalidateVisual();
    }

    /// <summary>Lights the whole strip for a moment: this is what was just saved.</summary>
    public void Flash()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        BeginAnimation(GlowProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 20, middle = h / 2, step = w / Bars;
        if (w <= 0 || h <= 0) return;
        double glow = (double)GetValue(GlowProperty), from = w * (1 - _held);

        if (glow > 0) dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(glow * 70), Phosphor.R, Phosphor.G, Phosphor.B)), null, new Rect(from, 0, w - from, h), 4, 4);
        dc.DrawRectangle(Unlit, null, new Rect(0, middle - 0.5, w, 1));
        dc.DrawRectangle(Lit, null, new Rect(from, middle - 1, w - from, 2));
        for (int i = 0; i < Bars; i++)
        {
            double x = i * step;
            if (x < from || _peaks[i] < 0.004) continue;
            double tall = Math.Max(3, Math.Pow(_peaks[i], 0.6) * h); // curve so quiet sound still shows
            dc.DrawRectangle(Lit, null, new Rect(x, middle - tall / 2, Math.Max(1, step - 1.5), tall));
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var past = Label(_seconds < 120 ? $"{_seconds} s ago" : $"{_seconds / 60.0:0.#} min ago");
        var now = Label("now");
        dc.DrawText(past, new Point(0, h + 4));
        dc.DrawText(now, new Point(w - now.Width, h + 4));
        FormattedText Label(string t) => new(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Din, 12.5, Text, dpi);
    }
}
