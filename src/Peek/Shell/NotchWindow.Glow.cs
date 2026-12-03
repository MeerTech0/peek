using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Peek.Services;

namespace Peek.Shell;

/// <summary>
/// Border glow (Appearance › Border glow): a bright line along the notch's outline with a blurred halo behind it.
/// Neon = a crisp line, Soft = a wide halo, Flow = the colours travel around the border. The glow is drawn on its
/// own two paths over the silhouette, so it works on every shape, edge and corner turn, open or closed.
/// </summary>
public partial class NotchWindow
{
    private static readonly Color BrandPink = Color.FromRgb(0xFD, 0x03, 0x88);
    private static readonly Color BrandOrange = Color.FromRgb(0xFC, 0x6F, 0x18);
    private static readonly Color[] Rainbow =
    [
        Color.FromRgb(0xFF, 0x3B, 0x5C), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xFF, 0xD6, 0x0A), Color.FromRgb(0x30, 0xD1, 0x58),
        Color.FromRgb(0x64, 0xD2, 0xFF), Color.FromRgb(0x5E, 0x5C, 0xE6), Color.FromRgb(0xBF, 0x5A, 0xF2), Color.FromRgb(0xFF, 0x3B, 0x5C),
    ];

    private readonly BlurEffect _glowBlur = new() { Radius = 9, KernelType = KernelType.Gaussian };
    private string? _glowState;      // what the glow is for right now (null = off): "idle" | "music" | "focus" | "call"
    private string _glowKey = "";    // what the brushes were built for
    private bool _glowBreathing;
    private bool _glowBreatheShown;
    private double _glowLineOpacity = -1, _glowHaloOpacity = -1;
    private RotateTransform? _glowFlow;

    /// <summary>Settings changed (or the theme did): rebuild the glow.</summary>
    public void RefreshGlow()
    {
        _glowKey = "";
        UpdateGlow();
        RenderGlow();
    }

    private void UpdateGlow()
    {
        var s = App.Settings;
        string? state = null;
        if (s.NotchGlow)
        {
            var activity = InCall ? "call" : PomodoroService.Instance.Focusing ? "focus" : NowPlayingService.Instance.IsPlaying ? "music" : "idle";
            state = s.GlowWhen switch
            {
                "Music" => activity == "idle" ? null : activity,
                "Open" => "idle", // drawn only while the notch is open (ApplyGlowOpacity fades it with the spring)
                _ => activity,
            };
        }
        if (state == _glowState)
        {
            RenderGlow(); // also catches a new album-art tint while the music state itself stays the same
            return;
        }
        _glowState = state;
        _glowKey = "";
        RenderGlow();
    }

    private void RenderGlow()
    {
        var s = App.Settings;
        var art = s.GlowColor == "Art" && _glowState == "music" ? NowPlayingService.Instance.ArtTint?.ToString() ?? "" : "";
        var key = $"{s.GlowStyle}|{s.GlowColor}|{_glowState}|{art}";
        if (key == _glowKey) return;
        _glowKey = key;

        StopFlow();
        _glowBreathing = false;
        if (_glowState is null)
        {
            GlowHalo.BeginAnimation(OpacityProperty, null);
            GlowLine.Visibility = GlowHalo.Visibility = Visibility.Collapsed;
            GlowLine.Stroke = GlowHalo.Stroke = null;
            _glowBreatheShown = false;
            _glowLineOpacity = _glowHaloOpacity = -1;
            return;
        }

        var soft = s.GlowStyle == "Soft";
        var flow = s.GlowStyle == "Flow";
        var brush = GlowBrush(s.GlowColor, _glowState, ref flow, out var breathe);
        if (flow && brush is SolidColorBrush solid)
        {
            var light = ThemeService.Mix(solid.Color, Colors.White, 0.48);
            var travel = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), SpreadMethod = GradientSpreadMethod.Repeat };
            travel.GradientStops.Add(new GradientStop(solid.Color, 0));
            travel.GradientStops.Add(new GradientStop(light, 0.48));
            travel.GradientStops.Add(new GradientStop(solid.Color, 1));
            brush = travel;
        }
        _glowBreathing = breathe && !Motion.Reduced;

        GlowLine.Stroke = GlowHalo.Stroke = brush;
        GlowLine.StrokeThickness = flow ? 2 : 1.6;
        GlowHalo.StrokeThickness = soft ? 12 : 5;
        _glowBlur.Radius = soft ? 20 : 9;
        GlowHalo.Effect = _glowBlur;
        if (flow && !Motion.Reduced) StartFlow(brush);
        _glowLineOpacity = _glowHaloOpacity = -1;
        ApplyGlowOpacity();
    }

    /// <summary>Brightness of the line and the halo: the intensity slider, and the open amount for "When open".</summary>
    private void ApplyGlowOpacity()
    {
        if (_glowState is null) return;
        var s = App.Settings;
        var open = s.GlowWhen == "Open" ? Math.Clamp((_openP - 0.25) / 0.5, 0, 1) : 1;
        var k = Math.Clamp(s.GlowIntensity, 0, 1) * open;
        var shown = k > 0.004;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (GlowLine.Visibility != visibility) GlowLine.Visibility = GlowHalo.Visibility = visibility;
        if (!shown) return;

        var soft = s.GlowStyle == "Soft";
        var line = (soft ? 0.3 : 0.95) * k;
        var halo = (soft ? 1.0 : 0.85) * k;
        if (Math.Abs(line - _glowLineOpacity) > 0.002)
        {
            _glowLineOpacity = line;
            GlowLine.Opacity = line;
        }
        if (Math.Abs(halo - _glowHaloOpacity) > 0.002 || _glowBreathing != _glowBreatheShown)
        {
            _glowHaloOpacity = halo;
            if (_glowBreathing)
            {
                // Focus sessions and calls breathe slowly, as the old soft glow did.
                var pulse = new DoubleAnimation(halo * 0.45, halo, TimeSpan.FromSeconds(2.2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase(),
                };
                Timeline.SetDesiredFrameRate(pulse, 20); // a slow breath doesn't need 60 fps
                GlowHalo.BeginAnimation(OpacityProperty, pulse);
            }
            else
            {
                GlowHalo.BeginAnimation(OpacityProperty, null);
                GlowHalo.Opacity = halo;
            }
            _glowBreatheShown = _glowBreathing;
        }
    }

    /// <summary>The stroke for a colour mode. Solid colours keep the old cues: red on a call, breathing in a focus session.</summary>
    private static Brush GlowBrush(string mode, string state, ref bool flow, out bool breathe)
    {
        breathe = false;
        var accent = ThemeService.CurrentAccent.Mean;
        switch (mode)
        {
            case "Brand":
                return new LinearGradientBrush(BrandPink, BrandOrange, 45);
            case "Rainbow":
                flow = true;
                var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), SpreadMethod = GradientSpreadMethod.Repeat };
                for (var i = 0; i < Rainbow.Length; i++) rainbow.GradientStops.Add(new GradientStop(Rainbow[i], i / (double)(Rainbow.Length - 1)));
                return rainbow;
            case "Art":
                var art = NowPlayingService.Instance.ArtTint;
                return SolidGlow(state == "music" && art is { } tint ? tint : accent, state, out breathe);
            default:
                return SolidGlow(accent, state, out breathe);
        }
    }

    private static Brush SolidGlow(Color color, string state, out bool breathe)
    {
        breathe = state is "focus" or "call";
        if (state == "call") color = (ThemeService.Get("BadBrush") as SolidColorBrush)?.Color ?? Colors.Red;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Flow: the gradient turns about the notch's centre, so the light travels around the border.</summary>
    private void StartFlow(Brush brush)
    {
        if (brush is not LinearGradientBrush linear) return;
        var rotate = new RotateTransform(0, 0.5, 0.5);
        linear.RelativeTransform = rotate;
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(4.5)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin, 30); // a layered window repaints in full: a calm 30 fps is plenty
        _glowFlow = rotate;
        rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
    }

    private void StopFlow()
    {
        _glowFlow?.BeginAnimation(RotateTransform.AngleProperty, null);
        _glowFlow = null;
    }
}
