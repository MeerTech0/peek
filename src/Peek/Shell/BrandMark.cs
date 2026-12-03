using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Peek.Services;

namespace Peek.Shell;

/// <summary>Which artwork to render. <see cref="Auto"/> follows the theme: gradient on dark, near-black mono on light.</summary>
public enum BrandVariant
{
    Auto,
    Gradient,
    MonoWhite,
    MonoDark,
    Outline,
}

/// <summary>Brand colours: the mark's gradient runs pink → orange (from the logo artwork).</summary>
public static class BrandPalette
{
    public static readonly Color Pink = Color.FromRgb(0xFD, 0x03, 0x88);
    public static readonly Color Orange = Color.FromRgb(0xFC, 0x6F, 0x18);
    public static readonly Color MonoDark = Color.FromRgb(0x11, 0x13, 0x18);

    public static LinearGradientBrush CreateGradientBrush()
    {
        var brush = new LinearGradientBrush(Pink, Orange, new Point(0, 0.5), new Point(1, 0.5));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// The Peek mark (the notch pill with an eye in it), drawn from Assets/Brand/mark.svg, the same file the
/// icon, Store-art and phone-page scripts use (tools/BrandMark.ps1). Keeps its aspect ratio, centred in the control.
/// <para>
/// It is alive: the pupil looks around, follows the pointer when it comes near and blinks. Set <see cref="Live"/> to
/// false for the resting pose (the tray icon draws poses of a non-live mark itself, see Services/LiveTrayIcon.cs).
/// </para>
/// </summary>
public class BrandMark : Control
{
    // mark.svg's three paths in its 1024-unit box: the pill, the eye (a hole in the pill) and the pupil (filled again inside the hole).
    private static readonly Geometry Pill;
    private static readonly Geometry Eye;
    private static readonly Geometry Pupil;
    private static readonly LinearGradientBrush Gradient;
    private static readonly SolidColorBrush WhiteBrush = Freeze(new SolidColorBrush(Colors.White));
    private static readonly SolidColorBrush DarkBrush = Freeze(new SolidColorBrush(BrandPalette.MonoDark));

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly MarkMotion _motion = new();

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(BrandVariant), typeof(BrandMark),
        new FrameworkPropertyMetadata(BrandVariant.Auto, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Whether the eye moves (looks around, follows the pointer, blinks). Off draws the resting pose.</summary>
    public static readonly DependencyProperty LiveProperty = DependencyProperty.Register(
        nameof(Live), typeof(bool), typeof(BrandMark),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((BrandMark)d).Sync()));

    static BrandMark()
    {
        FocusableProperty.OverrideMetadata(typeof(BrandMark), new FrameworkPropertyMetadata(false));
        (Pill, Eye, Pupil) = LoadParts();
        // One sweep across the whole pill, so the pupil carries on the pill's gradient instead of restarting it.
        var bounds = Pill.Bounds;
        Gradient = new LinearGradientBrush(BrandPalette.Pink, BrandPalette.Orange, new Point(bounds.Left, 0), new Point(bounds.Right, 0))
        {
            MappingMode = BrushMappingMode.Absolute,
        };
        Gradient.Freeze();
    }

    public BrandMark()
    {
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => Sync();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => Sync();
    }

    public BrandVariant Variant
    {
        get => (BrandVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public bool Live
    {
        get => (bool)GetValue(LiveProperty);
        set => SetValue(LiveProperty, value);
    }

    private BrandVariant EffectiveVariant()
    {
        if (Variant != BrandVariant.Auto) return Variant;
        try
        {
            return ThemeService.CurrentScheme.IsLight ? BrandVariant.MonoDark : BrandVariant.Gradient;
        }
        catch
        {
            return BrandVariant.Gradient;
        }
    }

    /// <summary>Animates only while the mark is on screen and live.</summary>
    private void Sync()
    {
        if (Live && IsLoaded && IsVisible) _timer.Start();
        else _timer.Stop();
    }

    private void Tick()
    {
        if (!_motion.Step(DateTime.UtcNow, PointerLook())) return; // settled: nothing to redraw
        InvalidateVisual();
    }

    /// <summary>Where the pointer is as a look direction (-1..1), when it is near enough to matter; null otherwise.</summary>
    private Vector? PointerLook()
    {
        var size = RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var pointer = Mouse.GetPosition(this);
        if (pointer == default) return null; // no pointer position (the mark is not in a window)
        var reach = Math.Max(size.Width, size.Height) * 5;
        var offset = pointer - new Point(size.Width / 2, size.Height / 2);
        var length = offset.Length;
        if (length > reach) return null;
        if (length < 0.5) return new Vector(0, 0);
        return offset / length * Math.Min(1, length / (reach / 2));
    }

    /// <summary>Freezes the eye for one draw: <paramref name="look"/> is -1..1 on each axis, <paramref name="open"/> is 1 (open) to 0 (shut).</summary>
    internal void Pose(Vector look, double open)
    {
        _motion.Pose(look, open);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var bounds = Pill.Bounds;
        var size = RenderSize;
        if (size.Width <= 0 || size.Height <= 0 || bounds.IsEmpty) return;
        var variant = EffectiveVariant();
        Brush brush = variant switch
        {
            BrandVariant.MonoWhite => WhiteBrush,
            BrandVariant.MonoDark => DarkBrush,
            BrandVariant.Outline => Brushes.Transparent,
            _ => Gradient,
        };
        var scale = Math.Min(size.Width / bounds.Width, size.Height / bounds.Height);
        var pen = variant == BrandVariant.Outline ? new Pen(Foreground, 1.5 / scale) { LineJoin = PenLineJoin.Round } : null;

        // The eye squashes shut around its own centre; the pupil slides inside it (and is clipped by it).
        var eyeBounds = Eye.Bounds;
        var center = new Point(eyeBounds.X + eyeBounds.Width / 2, eyeBounds.Y + eyeBounds.Height / 2);
        var eye = _motion.Open >= 0.999 ? Eye : Moved(Eye, new ScaleTransform(1, _motion.Open, center.X, center.Y));
        var pupil = Moved(Pupil, new TranslateTransform(_motion.Look.X * eyeBounds.Width * 0.16, _motion.Look.Y * eyeBounds.Height * 0.12));

        dc.PushTransform(new TranslateTransform(
            (size.Width - bounds.Width * scale) / 2 - bounds.X * scale,
            (size.Height - bounds.Height * scale) / 2 - bounds.Y * scale));
        dc.PushTransform(new ScaleTransform(scale, scale));

        // The pill with the eye cut out of it (even-odd), then the pupil inside the eye.
        var body = new GeometryGroup { FillRule = FillRule.EvenOdd };
        body.Children.Add(Pill);
        body.Children.Add(eye);
        dc.DrawGeometry(brush, pen, body);
        dc.PushClip(eye);
        dc.DrawGeometry(brush, pen, pupil);
        dc.Pop();

        dc.Pop();
        dc.Pop();
    }

    private static Geometry Moved(Geometry source, Transform transform)
    {
        var geometry = source.Clone();
        geometry.Transform = transform;
        return geometry;
    }

    /// <summary>mark.svg's paths by id (pill, eye, pupil), each with its own translate. Empty geometry when the asset is missing or broken.</summary>
    private static (Geometry Pill, Geometry Eye, Geometry Pupil) LoadParts()
    {
        var parts = new Dictionary<string, Geometry>();
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Brand/mark.svg"));
            using (var stream = resource.Stream)
            {
                foreach (var path in XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "path"))
                {
                    if (path.Attribute("id")?.Value is not { } id) continue;
                    var geometry = Geometry.Parse(path.Attribute("d")?.Value ?? "").Clone();
                    var move = Regex.Match(path.Attribute("transform")?.Value ?? "", @"translate\(\s*([-\d.]+)[\s,]+([-\d.]+)\s*\)");
                    if (move.Success)
                        geometry.Transform = new TranslateTransform(
                            double.Parse(move.Groups[1].Value, CultureInfo.InvariantCulture),
                            double.Parse(move.Groups[2].Value, CultureInfo.InvariantCulture));
                    geometry.Freeze();
                    parts[id] = geometry;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log(ex); // missing or broken asset: draw nothing rather than crash the About page
        }
        return (Part("pill"), Part("eye"), Part("pupil"));

        Geometry Part(string id) => parts.TryGetValue(id, out var geometry) ? geometry : Geometry.Empty;
    }

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}
