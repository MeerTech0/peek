using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Peek.Shell;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Peek.Services;

/// <summary>
/// Peek's live tray icon: the same mark the app and the website use, drawn from the vector parts at the tray's own
/// size, so its eye can look around and blink. It looks up while the notch is open.
/// </summary>
internal sealed class LiveTrayIcon : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private readonly Forms.NotifyIcon _icon;
    private readonly int _size;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly MarkMotion _motion = new();
    private Drawing.Icon? _current;

    public LiveTrayIcon(Forms.NotifyIcon icon)
    {
        _icon = icon;
        _size = Math.Max(16, Forms.SystemInformation.SmallIconSize.Width);
        _timer.Tick += (_, _) => Tick();
        _icon.Icon = _current = Render();
        _timer.Start();
    }

    private void Tick()
    {
        // Peek up at the notch while it is open; otherwise look around.
        Vector? toward = NotchWindow.Instance?.IsExpanded == true ? new Vector(0, -1) : null;
        if (!_motion.Step(DateTime.UtcNow, toward)) return; // settled: the icon stays as it is
        var icon = Render();
        var old = _current;
        _icon.Icon = _current = icon;
        old?.Dispose(); // the shell keeps its own copy of the handle
    }

    /// <summary>Draws the mark's current pose at the tray's icon size.</summary>
    private Drawing.Icon Render()
    {
        var mark = new BrandMark { Width = _size, Height = _size, Variant = BrandVariant.Gradient, Live = false };
        mark.Pose(_motion.Look, _motion.Open);
        mark.Measure(new Size(_size, _size));
        mark.Arrange(new Rect(0, 0, _size, _size));
        mark.UpdateLayout();
        var bitmap = new RenderTargetBitmap(_size, _size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(mark);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        buffer.Position = 0;
        using var image = new Drawing.Bitmap(buffer); // GDI+ reads the stream lazily: it stays open until the icon is made
        var handle = image.GetHicon();
        try
        {
            using var borrowed = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)borrowed.Clone(); // owns its own handle
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _current?.Dispose();
        _current = null;
    }
}
