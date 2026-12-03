using System.Windows;

namespace Peek.Shell;

/// <summary>
/// The idle motion of the Peek mark's eye: where it looks and how far it is open. The in-app <see cref="BrandMark"/>
/// and the tray icon (Services/LiveTrayIcon.cs) share it, so both behave the same. It is plain state: <see cref="Step"/>
/// is handed the time, so nothing here needs a dispatcher.
/// </summary>
internal sealed class MarkMotion
{
    private static readonly Random Random = new(); // shared: a few marks are alive at once
    private Vector _target;
    private DateTime _blinkStart;
    private DateTime _blinkAt = DateTime.UtcNow.AddSeconds(1.5 + Random.NextDouble() * 2.5);
    private DateTime _saccadeAt = DateTime.UtcNow.AddSeconds(0.6 + Random.NextDouble() * 1.4);

    /// <summary>Where the pupil looks: -1 (left / up) to 1 (right / down) on each axis.</summary>
    public Vector Look { get; private set; }

    /// <summary>How far the eye is open: 1 is wide open, 0 is shut.</summary>
    public double Open { get; private set; } = 1;

    /// <summary>Sets a pose directly, with no animation.</summary>
    public void Pose(Vector look, double open)
    {
        Look = look;
        Open = open;
    }

    /// <summary>
    /// Advances to <paramref name="now"/>. <paramref name="toward"/> is where something wants the eye to look (the
    /// pointer, the open notch), or null to look around on its own. True when the pose changed and needs redrawing.
    /// </summary>
    public bool Step(DateTime now, Vector? toward)
    {
        if (toward is { } direction) _target = direction;
        else if (now >= _saccadeAt)
        {
            _target = Random.NextDouble() < 0.3 ? new Vector(0, 0) // back to centre
                : new Vector(Random.NextDouble() * 2 - 1, (Random.NextDouble() * 2 - 1) * 0.6);
            _saccadeAt = now.AddMilliseconds(1200 + Random.NextDouble() * 2600);
        }
        if (now >= _blinkAt)
        {
            _blinkStart = now;
            _blinkAt = now.AddMilliseconds(2600 + Random.NextDouble() * 4500);
        }
        var open = 1.0;
        if (_blinkStart != default)
        {
            var t = (now - _blinkStart).TotalMilliseconds / 240;
            if (t >= 1) _blinkStart = default;
            else open = 1 - Math.Sin(t * Math.PI) * 0.92; // shut, then open again
        }
        var look = Look + (_target - Look) * 0.22;
        if (Math.Abs(Open - open) < 0.002 && (look - _target).Length < 0.01) return false; // settled
        Look = look;
        Open = open;
        return true;
    }
}
