using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Peek.Services;

namespace Peek.Shell;

public enum VisualizerStyle
{
    Bars,
    Wave,
}

/// <summary>
/// One level meter for every music visualizer in the app (the closed notch, beside the idle items, the side tab,
/// Now Playing, the Home widget). Windows gives apps the speakers' peak level, not a spectrum, so each band is that
/// level shaped by its own wobble; bands rise fast and fall slowly, like a VU meter. It ticks ~30 times a second
/// only while at least one visualizer is switched on.
/// </summary>
public sealed class VisualizerService
{
    public const int MaxBands = 48;
    public static VisualizerService Instance { get; } = new();

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render, Application.Current.Dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly float[] _levels = new float[MaxBands];
    private int _users;
    private long _last;
    private long _lastProbe;
    private bool _live;

    /// <summary>Raised after every tick, on the UI thread.</summary>
    public event Action? Updated;

    private VisualizerService()
    {
        _timer.Tick += (_, _) => Tick();
        for (var i = 0; i < MaxBands; i++) _levels[i] = 0.3f;
    }

    /// <summary>The current level of each band, 0–1. Read-only for callers (the array is reused every tick).</summary>
    public float[] Levels => _levels;

    public void Acquire()
    {
        if (++_users > 1) return;
        _last = Environment.TickCount64;
        _lastProbe = 0;
        _timer.Start();
    }

    public void Release()
    {
        if (_users == 0) return;
        if (--_users > 0) return;
        _timer.Stop();
    }

    private void Tick()
    {
        var now = Environment.TickCount64;
        var dt = (float)Math.Clamp((now - _last) / 1000.0, 0.001, 0.1);
        _last = now;
        var t = (float)(now / 1000.0);

        // Nothing playing: the bars sink to a low, flat line. (A game's sound would otherwise move the bars.)
        var peak = 0f;
        if (NowPlayingService.Instance.IsPlaying)
        {
            if (now - _lastProbe > 1000)
            {
                _lastProbe = now;
                _live = App.Settings.ReactivePill && !BatterySaver() && VolumeService.Instance.Peak() is not null;
            }
            // Square root: quiet passages still move. Without the meter the bars sway on their own.
            peak = _live ? MathF.Sqrt(VolumeService.Instance.Peak() ?? 0) : 0.5f + 0.22f * MathF.Sin(t * 1.7f);
        }

        var rise = 1 - MathF.Exp(-dt / 0.045f);
        var fall = 1 - MathF.Exp(-dt / 0.20f);
        for (var i = 0; i < MaxBands; i++)
        {
            var wobble = 0.62f + 0.28f * MathF.Sin(t * (4.1f + i * 0.31f) + i * 1.9f) + 0.18f * MathF.Sin(t * (8.7f + i * 0.13f) - i * 0.7f);
            var tilt = 1.05f - 0.3f * i / MaxBands; // the low end reads fuller, like real music
            var target = Math.Clamp(0.1f + peak * wobble * tilt, 0.1f, 1f);
            var level = _levels[i];
            level += (target - level) * (target > level ? rise : fall);
            _levels[i] = level;
        }
        Updated?.Invoke();
    }

    private static bool BatterySaver()
    {
        try
        {
            return Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// Music visualizer: pixel-aligned bars with rounded caps, a vertical gradient and falling peak caps, or a mirrored
/// wave. Each bar's edges land on whole device pixels and no scale transform is involved, so they stay crisp at any
/// size (the old five rectangles were scaled, which blurred their edges). A blurred copy behind the bars is the glow.
/// </summary>
public sealed class AudioVisualizer : Grid
{
    public static readonly DependencyProperty BandsProperty = DependencyProperty.Register(nameof(Bands), typeof(int), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(9, (d, _) => ((AudioVisualizer)d).Sync()));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(nameof(Mode), typeof(VisualizerStyle), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(VisualizerStyle.Bars, (d, _) => ((AudioVisualizer)d).Sync()));

    public static readonly DependencyProperty PeakCapsProperty = DependencyProperty.Register(nameof(PeakCaps), typeof(bool), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(true, (d, _) => ((AudioVisualizer)d).Sync()));

    public static readonly DependencyProperty GlowProperty = DependencyProperty.Register(nameof(Glow), typeof(bool), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(true, (d, _) => ((AudioVisualizer)d).Sync()));

    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Color), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(Colors.HotPink, (d, _) => ((AudioVisualizer)d).Sync()));

    /// <summary>Second colour of the gradient (bottom). Unset: a lighter <see cref="Tint"/> at the top.</summary>
    public static readonly DependencyProperty Tint2Property = DependencyProperty.Register(nameof(Tint2), typeof(Color?), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(null, (d, _) => ((AudioVisualizer)d).Sync()));

    /// <summary>Switches the level meter on (it ticks only while something is on). Passive copies still redraw with it.</summary>
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(AudioVisualizer),
        new FrameworkPropertyMetadata(false, (d, e) => ((AudioVisualizer)d).OnActiveChanged((bool)e.NewValue)));

    private readonly VisualizerCanvas _halo = new() { Halo = true, IsHitTestVisible = false };
    private readonly VisualizerCanvas _bars = new() { IsHitTestVisible = false };
    private bool _subscribed;
    private bool _acquired;

    public AudioVisualizer()
    {
        Children.Add(_halo);
        Children.Add(_bars);
        Loaded += (_, _) =>
        {
            Subscribe();
            SettingsService.Changed += OnSettingsChanged;
            OnActiveChanged(Active);
            Sync();
        };
        Unloaded += (_, _) =>
        {
            Unsubscribe();
            SettingsService.Changed -= OnSettingsChanged;
            if (_acquired) { VisualizerService.Instance.Release(); _acquired = false; }
        };
        SizeChanged += (_, _) => Sync();
        Sync();
    }

    public int Bands
    {
        get => (int)GetValue(BandsProperty);
        set => SetValue(BandsProperty, value);
    }

    public VisualizerStyle Mode
    {
        get => (VisualizerStyle)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public bool PeakCaps
    {
        get => (bool)GetValue(PeakCapsProperty);
        set => SetValue(PeakCapsProperty, value);
    }

    public bool Glow
    {
        get => (bool)GetValue(GlowProperty);
        set => SetValue(GlowProperty, value);
    }

    public Color Tint
    {
        get => (Color)GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public Color? Tint2
    {
        get => (Color?)GetValue(Tint2Property);
        set => SetValue(Tint2Property, value);
    }

    public bool Active
    {
        get => (bool)GetValue(ActiveProperty);
        set => SetValue(ActiveProperty, value);
    }

    private void OnActiveChanged(bool active)
    {
        if (active && !_acquired)
        {
            VisualizerService.Instance.Acquire();
            _acquired = true;
        }
        else if (!active && _acquired)
        {
            VisualizerService.Instance.Release();
            _acquired = false;
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        VisualizerService.Instance.Updated += OnUpdated;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        VisualizerService.Instance.Updated -= OnUpdated;
    }

    private void OnUpdated()
    {
        // Hidden, or animations switched off (the bars then stand still: nothing to redraw).
        if (!IsVisible || Motion.Reduced) return;
        _bars.InvalidateVisual();
        if (_halo.Visibility == Visibility.Visible) _halo.InvalidateVisual();
    }

    private void OnSettingsChanged() => Sync();

    /// <summary>Applies the settings, colours and size to the two drawing layers.</summary>
    private void Sync()
    {
        var top = Tint;
        var bottom = Tint2 ?? Tint;
        if (Tint2 is null) top = ThemeService.Mix(Tint, Colors.White, 0.38);
        var fill = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        fill.Freeze();
        var solid = new SolidColorBrush(bottom);
        solid.Freeze();
        var cap = new SolidColorBrush(ThemeService.Mix(top, Colors.White, 0.55));
        cap.Freeze();
        var rail = new SolidColorBrush(Color.FromArgb(34, bottom.R, bottom.G, bottom.B));
        rail.Freeze();
        var sheen = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));
        sheen.Freeze();

        var settings = App.Settings;
        foreach (var canvas in new[] { _bars, _halo })
        {
            canvas.Bands = Bands;
            canvas.Mode = settings.VisualizerStyle == "Wave" ? VisualizerStyle.Wave : VisualizerStyle.Bars;
            canvas.Peaks = settings.VisualizerPeaks;
            canvas.Fill = fill;
            canvas.Solid = solid;
            canvas.Cap = cap;
            canvas.Track = rail;
            canvas.Sheen = sheen;
            canvas.InvalidateVisual();
        }

        // Glow: a blurred, slightly fatter copy of the bars behind them.
        var glow = Glow && settings.VisualizerGlow && ActualHeight > 0;
        _halo.Visibility = glow ? Visibility.Visible : Visibility.Collapsed;
        if (glow)
        {
            if (_halo.Effect is not BlurEffect blur) _halo.Effect = blur = new BlurEffect { KernelType = KernelType.Gaussian };
            blur.Radius = Math.Clamp(ActualHeight * 0.2, 2, 7);
            _halo.Opacity = 0.8;
        }
    }
}

/// <summary>One drawing layer of <see cref="AudioVisualizer"/> (the crisp bars, or the blurred glow copy).</summary>
internal sealed class VisualizerCanvas : FrameworkElement
{
    public int Bands = 9;
    public VisualizerStyle Mode = VisualizerStyle.Bars;
    public bool Peaks = true;
    public bool Halo;
    public Brush? Fill;
    public Brush? Solid;
    public Brush? Cap;
    public Brush? Track;
    public Brush? Sheen;

    private float[] _peaks = [];
    private float[] _fall = [];
    private long _lastFrame;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0.5 || h <= 0.5 || Fill is null) return;
        var n = Math.Clamp(Bands, 2, VisualizerService.MaxBands);
        var levels = VisualizerService.Instance.Levels;
        // With Windows' animation effects off the bars stand still.
        var still = Motion.Reduced;
        float Level(int i)
        {
            if (still) return 0.2f + 0.32f * (0.5f + 0.5f * MathF.Sin(i * 0.9f + 1f));
            var pos = n <= 1 ? 0 : i * (VisualizerService.MaxBands - 1f) / (n - 1);
            var i0 = (int)MathF.Floor(pos);
            var i1 = Math.Min(VisualizerService.MaxBands - 1, i0 + 1);
            return levels[i0] * (1 - (pos - i0)) + levels[i1] * (pos - i0);
        }

        var now = Environment.TickCount64;
        var dt = (float)Math.Clamp((now - _lastFrame) / 1000.0, 0, 0.1);
        _lastFrame = now;

        if (Mode == VisualizerStyle.Wave) RenderWave(dc, w, h, n, Level);
        else RenderBars(dc, w, h, n, Level, dt);
    }

    private void RenderBars(DrawingContext dc, double w, double h, int n, Func<int, float> level, float dt)
    {
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double Snap(double v) => Math.Round(v * ppd) / ppd;
        var slot = w / n;
        var barW = Math.Max(1.0 / ppd, Math.Floor(slot * 0.62 * ppd) / ppd);       // whole pixels wide
        var caps = Peaks && !Halo && Cap is not null;
        var capH = Math.Max(1.0 / ppd, Math.Round(Math.Max(1.5, barW * 0.32) * ppd) / ppd);
        var gap = Math.Max(1.0 / ppd, Math.Round(Math.Max(1.5, h * 0.12) * ppd) / ppd);
        var usable = Math.Max(1, h - (caps ? capH + gap : 0));
        var radius = Math.Min(barW / 2, h / 2);
        var fat = Halo ? Math.Max(1, h * 0.1) : 0; // the glow copy is a little fatter

        if (_peaks.Length != n) { _peaks = new float[n]; _fall = new float[n]; }
        for (var i = 0; i < n; i++)
        {
            var value = level(i);
            var x = Snap(i * slot + (slot - barW) / 2);
            var barH = Snap(Math.Max(barW, value * usable));
            if (!Halo && Track is not null)
            {
                // A dim, full-height capsule gives the meter a subtle glass rail even in quiet passages.
                dc.DrawRoundedRectangle(Track, null, new Rect(x, 0, barW, h), radius, radius);
            }
            var barY = Snap(h - barH);
            var barRect = new Rect(x - fat, barY - fat, barW + 2 * fat, barH + 2 * fat);
            dc.DrawRoundedRectangle(Halo ? Solid : Fill, null, barRect, radius + fat, radius + fat);
            if (!Halo && Sheen is not null && barH > 4)
            {
                // A fine top glint catches the light without softening the pixel-snapped silhouette.
                var inset = Math.Min(1.0 / ppd, barW * 0.18);
                var glossH = Math.Max(1.0 / ppd, Math.Min(barH * 0.16, 2.4 / ppd));
                dc.DrawRoundedRectangle(Sheen, null, new Rect(x + inset, barY + 1.0 / ppd, Math.Max(1.0 / ppd, barW - 2 * inset), glossH), glossH / 2, glossH / 2);
            }
            if (!caps) continue;

            // The cap holds the loudest level, then drops back under gravity.
            var peak = _peaks[i];
            if (value >= peak) { peak = value; _fall[i] = 0; }
            else
            {
                _fall[i] += 2.4f * dt;
                peak = Math.Max(value, peak - _fall[i] * dt);
            }
            _peaks[i] = peak;
            var y = Math.Max(0, h - Snap(peak * usable) - gap - capH);
            dc.DrawRoundedRectangle(Cap, null, new Rect(x, y, barW, capH), capH / 2, capH / 2);
        }
    }

    private void RenderWave(DrawingContext dc, double w, double h, int n, Func<int, float> level)
    {
        var points = Math.Clamp((int)Math.Round(w / 5), 12, 96);
        var raw = new float[points + 1];
        var smooth = new float[points + 1];
        for (var i = 0; i <= points; i++)
        {
            var pos = i / (float)points * (n - 1);
            var i0 = (int)MathF.Floor(pos);
            var i1 = Math.Min(n - 1, i0 + 1);
            raw[i] = level(i0) * (1 - (pos - i0)) + level(i1) * (pos - i0);
        }
        for (var i = 0; i <= points; i++) smooth[i] = (raw[Math.Max(0, i - 1)] + 2 * raw[i] + raw[Math.Min(points, i + 1)]) / 4; // no kinks

        var line = Math.Max(1, Math.Min(3, h / 16));
        var mid = h / 2;
        var amp = mid - line / 2 - 0.5;
        var top = new Point[points + 1];
        var bottom = new Point[points + 1];
        for (var i = 0; i <= points; i++)
        {
            var f = i / (double)points;
            var edge = Math.Min(1, Math.Min(f, 1 - f) * 7); // tapers to a point at both ends
            var a = Math.Max(line / 2, Math.Min(1, smooth[i] * 1.7) * amp * edge);
            top[i] = new Point(f * w, mid - a);
            bottom[i] = new Point(f * w, mid + a);
        }

        var body = new StreamGeometry();
        using (var c = body.Open())
        {
            c.BeginFigure(top[0], true, true);
            for (var i = 1; i < points; i++)
            {
                var mid1 = new Point((top[i].X + top[i + 1].X) / 2, (top[i].Y + top[i + 1].Y) / 2);
                c.QuadraticBezierTo(top[i], mid1, true, true);
            }
            c.LineTo(top[points], true, true);
            c.LineTo(bottom[points], true, true);
            for (var i = points - 1; i >= 1; i--)
            {
                var mid1 = new Point((bottom[i].X + bottom[i - 1].X) / 2, (bottom[i].Y + bottom[i - 1].Y) / 2);
                c.QuadraticBezierTo(bottom[i], mid1, true, true);
            }
            c.LineTo(bottom[0], true, true);
        }
        body.Freeze();
        dc.DrawGeometry(Halo ? Solid : Fill, null, body);
        if (Halo) return;

        var pen = new Pen(Brushes.White, line) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var topLine = new StreamGeometry();
        using (var c = topLine.Open())
        {
            c.BeginFigure(top[0], false, false);
            for (var i = 1; i < points; i++)
            {
                var mid1 = new Point((top[i].X + top[i + 1].X) / 2, (top[i].Y + top[i + 1].Y) / 2);
                c.QuadraticBezierTo(top[i], mid1, true, true);
            }
            c.LineTo(top[points], true, true);
        }
        topLine.Freeze();
        dc.DrawGeometry(null, pen, topLine);
    }
}
