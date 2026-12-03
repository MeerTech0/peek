using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Peek.Interop;
using Peek.Services;
using Peek.Shell;

namespace Peek.Tools;

/// <summary>What a widget is called, its glyph, the smallest size it reads well at, and how to make one.</summary>
public sealed record WidgetDef(string Id, string Name, AppIcon Icon, int MinW, int MinH, Func<HomeWidget> Create);

/// <summary>The Home screen's widget grid: the catalogue, the default layout, and the first-fit packing.</summary>
public static class HomeLayout
{
    public const int Columns = 4;
    public const int MaxRows = 3;         // S, M, L
    public const double RowHeight = 96;   // one row of cells, the gap included
    public const double Gap = 10;

    public static readonly WidgetDef[] All =
    [
        new("now", "Now Playing", AppIcon.MusicNote, 2, 2, () => new NowWidget()),
        new("clock", "Clock", AppIcon.Clock, 1, 1, () => new ClockWidget()),
        new("weather", "Weather", AppIcon.Cloud, 1, 1, () => new WeatherWidget()),
        new("today", "Today", AppIcon.CalendarDays, 2, 1, () => new TodayWidget()),
        new("todos", "Reminders", AppIcon.ListBullet, 2, 1, () => new TodosWidget()),
        new("focus", "Focus timer", AppIcon.Bolt, 1, 1, () => new FocusWidget()),
        new("system", "System", AppIcon.Cpu, 1, 1, () => new SystemWidget()),
        new("screentime", "Screen time", AppIcon.Hourglass, 1, 1, () => new ScreenTimeWidget()),
        new("shelf", "Shelf", AppIcon.ArchiveBox, 2, 1, () => new ShelfWidget()),
        new("quick", "Quick launch", AppIcon.Rocket, 2, 1, () => new QuickWidget()),
        new("notes", "Note", AppIcon.BookOpen, 2, 1, () => new NotesWidget()),
    ];

    public static WidgetDef? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    public static HomeWidgetPlacement Place(string id, int w = 1, int h = 1) => new() { Type = id, W = w, H = h };

    /// <summary>What a new install (or "Reset layout") gets: the dashboard Home used to be, with Screen time in the corner.</summary>
    public static List<HomeWidgetPlacement> Default() =>
    [
        Place("now", 2, 2), Place("clock"), Place("weather"), Place("today", 2), Place("todos", 2), Place("system"), Place("screentime"),
    ];

    /// <summary>The saved layout, or the default one. Unknown types are dropped and sizes are kept inside what each widget allows.</summary>
    public static List<HomeWidgetPlacement> Current() => Normalize(App.Settings.HomeWidgets ?? Default());

    public static List<HomeWidgetPlacement> Normalize(IEnumerable<HomeWidgetPlacement> items) => items
        .Where(p => Find(p.Type) is not null && p.W >= 1 && p.H >= 1)
        .Select(p => { var def = Find(p.Type)!; return Place(p.Type, Math.Clamp(p.W, def.MinW, Columns), Math.Clamp(p.H, def.MinH, MaxRows)); })
        .ToList();

    /// <summary>
    /// First-fit placement, row by row, like a dense CSS grid: each widget takes the first free block big enough for
    /// it, so a gap left by a removed widget is filled by the next one that fits. Returns each widget's cell and the
    /// number of rows used.
    /// </summary>
    public static (List<(int Row, int Col)> Cells, int Rows) Pack(IReadOnlyList<HomeWidgetPlacement> items)
    {
        var taken = new List<bool[]>();
        var cells = new List<(int, int)>();
        foreach (var item in items)
        {
            var w = Math.Clamp(item.W, 1, Columns);
            var h = Math.Clamp(item.H, 1, MaxRows);
            var placed = false;
            for (var r = 0; !placed; r++)
            {
                while (taken.Count < r + h) taken.Add(new bool[Columns]);
                for (var c = 0; c + w <= Columns && !placed; c++)
                {
                    var free = true;
                    for (var y = r; y < r + h && free; y++)
                        for (var x = c; x < c + w; x++)
                            if (taken[y][x])
                            {
                                free = false;
                                break;
                            }
                    if (!free) continue;
                    for (var y = r; y < r + h; y++)
                        for (var x = c; x < c + w; x++) taken[y][x] = true;
                    cells.Add((r, c));
                    placed = true;
                }
            }
        }
        return (cells, taken.Count);
    }

    /// <summary>How many list lines fit in a widget that is <paramref name="rows"/> tall (under its title row).</summary>
    public static int Slots(int rows) => Math.Clamp((int)((rows * RowHeight - Gap - 43) / 19), 1, 9);

    /// <summary>The grid's height for a number of rows (the header and the edit bar are added by the view).</summary>
    public static double HeightFor(int rows) => rows * RowHeight;
}

/// <summary>
/// One Home widget: a card with its content. The content is rebuilt whenever the size changes
/// (<see cref="Rebuild"/>), so a widget can show more at a larger size; <see cref="Refresh"/> then updates live
/// values twice a second while Home is open.
/// </summary>
public abstract class HomeWidget : Grid
{
    private readonly Border _shell = new() { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8) };
    private readonly ContentControl _host = new();

    protected HomeWidget()
    {
        _shell.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _shell.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        _shell.Child = _host;
        Children.Add(_shell);
    }

    /// <summary>The widget's type id (see <see cref="HomeLayout.All"/>); set by the Home view.</summary>
    public string Type { get; internal set; } = "";

    public int W { get; private set; } = 1;
    public int H { get; private set; } = 1;

    /// <summary>Rebuilds the content for a size (the grid cell is <paramref name="w"/> columns by <paramref name="h"/> rows).</summary>
    public void Rebuild(int w, int h)
    {
        W = w;
        H = h;
        _host.Content = Build();
        Refresh();
    }

    protected abstract FrameworkElement Build();

    /// <summary>Updates live values; called twice a second while Home is open.</summary>
    public virtual void Refresh() { }

    /// <summary>True on every <paramref name="n"/>-th refresh (the first one included): for widgets that read a file or a sensor.</summary>
    private int _ticks;
    protected bool Every(int n) => _ticks++ % n == 0;

    /// <summary>Home was closed or the widget was removed: stop anything that keeps running (a meter, a request).</summary>
    public virtual void Sleep() { }

    /// <summary>The music session changed (track, art, play state).</summary>
    public virtual void OnPlayerChanged(string property) { }

    /// <summary>Edit mode: marks the card as selected or as the drop target of a drag (null: normal).</summary>
    public void Mark(string? kind)
    {
        _shell.BorderThickness = new Thickness(kind is null ? 1 : 1.8);
        if (kind is null) _shell.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        else _shell.SetResourceReference(Border.BorderBrushProperty, kind == "drop" ? "GoodBrush" : "AccentBrush");
    }

    protected static Style GetStyle(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>A small secondary line of text.</summary>
    protected static TextBlock Sub(string text = "", double size = 11)
    {
        var tb = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        return tb;
    }

    /// <summary>A count badge (hidden when zero).</summary>
    protected static (Border Pill, TextBlock Label) Count()
    {
        var label = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var pill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 0), MinWidth = 18, Child = label, VerticalAlignment = VerticalAlignment.Center };
        pill.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        return (pill, label);
    }

    protected static void SetCount((Border Pill, TextBlock Label) count, int value)
    {
        count.Label.Text = value.ToString(CultureInfo.CurrentCulture);
        count.Pill.Visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A widget's title row: icon tile, name, an optional count; opens the tool behind it when clicked.</summary>
    protected FrameworkElement Head(AppIcon icon, string title, string? tool, (Border Pill, TextBlock Label)? count = null)
    {
        var glyph = new HeroIcon { Kind = icon, Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
        var tile = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(6), Child = glyph, VerticalAlignment = VerticalAlignment.Center };
        tile.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(tile);
        row.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (count is { } c)
        {
            c.Pill.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(c.Pill);
        }
        if (tool is null) return row;
        var button = new Button
        {
            Style = GetStyle("RowButton"), Content = row, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 2, 6, 2), Margin = new Thickness(-4, -2, 0, 0), ToolTip = $"Open {title}",
        };
        button.Click += (_, _) => NotchWindow.Instance?.ShowTool(tool, backTo: "home");
        return button;
    }

    /// <summary>A list line: a coloured marker, the text, and an optional value on the right.</summary>
    protected static FrameworkElement Line(FrameworkElement marker, string text, string? value = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(marker, 0);
        marker.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(marker);
        var label = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (value is not null)
        {
            var right = Sub(value, 11);
            right.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        return grid;
    }

    protected static Border Marker(string brush, double width = 3, double height = 13, double radius = 1.5)
    {
        var bar = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(radius) };
        bar.SetResourceReference(Border.BackgroundProperty, brush);
        return bar;
    }
}

// ---------------------------------------------------------------------------------------------- clock

public sealed class ClockWidget : HomeWidget
{
    private TextBlock _time = new(), _ampm = new(), _date = new();

    protected override FrameworkElement Build()
    {
        _time = new TextBlock
        {
            FontSize = Math.Min(52, 26 + 9 * (W - 1) + 6 * (H - 1)),
            FontWeight = FontWeights.Light,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        _ampm = Sub("", 11);
        _ampm.FontWeight = FontWeights.SemiBold;
        _ampm.Margin = new Thickness(4, 0, 0, 4);
        _ampm.VerticalAlignment = VerticalAlignment.Bottom;
        _date = Sub("", 11.5);
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        line.Children.Add(_time);
        line.Children.Add(_ampm);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(line);
        stack.Children.Add(_date);
        return stack;
    }

    public override void Refresh()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        var twelve = culture.DateTimeFormat.ShortTimePattern.Contains('h');
        _time.Text = now.ToString(twelve ? "h:mm" : "HH:mm", culture);
        _ampm.Text = twelve ? now.ToString("tt", culture) : "";
        _ampm.Visibility = twelve ? Visibility.Visible : Visibility.Collapsed;
        _date.Text = now.ToString("dddd, d MMM", culture);
    }
}

// ---------------------------------------------------------------------------------------------- weather

public sealed class WeatherWidget : HomeWidget
{
    private sealed record Now(string Temp, string Text, string Range, AppIcon Icon, string Tone, string Place);

    private static Now? _cache;
    private static DateTime _fetched = DateTime.MinValue;
    private static bool _loading;

    private TextBlock _temp = new(), _text = new(), _range = new();
    private HeroIcon _icon = new();

    protected override FrameworkElement Build()
    {
        _icon = new HeroIcon { Kind = AppIcon.Cloud, Width = 26, Height = 26, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        _icon.SetResourceReference(Control.ForegroundProperty, "SubTextBrush");
        _temp = new TextBlock { FontSize = Math.Min(40, 24 + 6 * (W - 1) + 4 * (H - 1)), FontWeight = FontWeights.SemiBold, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        _text = Sub("", 11.5);
        _range = Sub("", 11);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Head(AppIcon.Cloud, "Weather", "weather"));
        left.Children.Add(_temp);
        left.Children.Add(_text);
        if (H >= 2) left.Children.Add(_range);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(_icon, 1);
        grid.Children.Add(_icon);
        Show(_cache);
        _ = LoadAsync();
        return grid;
    }

    private async Task LoadAsync()
    {
        if (_loading || DateTime.Now - _fetched < TimeSpan.FromMinutes(10)) return;
        _loading = true;
        try
        {
            var now = await FetchAsync();
            if (now is null) return;
            _cache = now;
            _fetched = DateTime.Now;
            Show(now);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Offline or a bad answer: the last reading (or the placeholder) stays.
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Show(Now? now)
    {
        if (now is null)
        {
            _temp.Text = "–";
            _text.Text = "Loading…";
            return;
        }
        _temp.Text = now.Temp;
        _text.Text = now.Text;
        _range.Text = now.Range;
        _icon.Kind = now.Icon;
        _icon.SetResourceReference(Control.ForegroundProperty, now.Tone);
        ToolTip = $"{now.Place} · {now.Text}";
    }

    private static async Task<Now?> FetchAsync()
    {
        if (await OpenMeteo.FindAsync(App.Settings.WeatherCity) is not { } place) return null;
        var unit = App.Settings.UseFahrenheit ? "&temperature_unit=fahrenheit" : "";
        var url = FormattableString.Invariant(
            $"https://api.open-meteo.com/v1/forecast?latitude={place.Lat}&longitude={place.Lon}&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1{unit}");
        using var doc = JsonDocument.Parse(await Http.Client.GetStringAsync(url));
        var current = doc.RootElement.GetProperty("current");
        var daily = doc.RootElement.GetProperty("daily");
        var look = WeatherView.Describe(current.GetProperty("weather_code").GetInt32(), current.GetProperty("is_day").GetInt32() == 1);
        return new Now(Deg(current.GetProperty("temperature_2m").GetDouble()), look.Text,
            $"H {Deg(daily.GetProperty("temperature_2m_max")[0].GetDouble())}   L {Deg(daily.GetProperty("temperature_2m_min")[0].GetDouble())}",
            look.Icon, look.Tone, place.Name);
    }

    private static string Deg(double value) => $"{Math.Round(value) + 0.0:0}°"; // + 0.0 turns -0 into 0: no "-0°"
}

// ---------------------------------------------------------------------------------------------- now playing

public sealed class NowWidget : HomeWidget
{
    private static NowPlayingService Player => NowPlayingService.Instance;
    private HeroIcon _play = new();
    private TextBlock _label = new(), _artist = new(), _title = new(), _position = new(), _duration = new();
    private Image _art = new();
    private ProgressBar _progress = new();
    private AudioVisualizer _viz = new();

    protected override FrameworkElement Build()
    {
        _play = new HeroIcon { Kind = Player.IsPlaying ? AppIcon.Pause : AppIcon.Play, Width = 16, Height = 16 };
        _label = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 2) };
        _label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _artist = Sub("", 12);
        _viz = new AudioVisualizer { Width = 66, Height = 20, Bands = 13, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right };

        var art = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top };
        art.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        var artGrid = new Grid();
        artGrid.Children.Add(new HeroIcon { Kind = AppIcon.MusicNote, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        _art = new Image { Stretch = Stretch.UniformToFill, Source = Player.Art };
        artGrid.Children.Add(_art);
        art.Child = artGrid;
        art.Clip = new RectangleGeometry(new Rect(0, 0, 52, 52), 12, 12);

        var text = new StackPanel { Margin = new Thickness(11, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        text.Children.Add(_label);
        _title = new TextBlock { Text = Player.Title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(_title);
        text.Children.Add(_artist);

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(art);
        Grid.SetColumn(text, 1);
        top.Children.Add(text);
        Grid.SetColumn(_viz, 2);
        top.Children.Add(_viz);

        _progress = new ProgressBar { Maximum = Player.Duration, Value = Player.Position, Height = 4, Margin = new Thickness(0, 8, 0, 0) };
        _position = Sub(Player.PositionText, 10.5);
        _duration = Sub(Player.DurationText, 10.5);
        _duration.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        times.Children.Add(_position);
        times.Children.Add(_duration);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), IsEnabled = Player.HasSession };
        var previous = new Button { Style = GetStyle("IconButton"), Width = 30, Height = 30, Content = new HeroIcon { Kind = AppIcon.Backward, Width = 16, Height = 16 }, ToolTip = "Previous", Command = Player.PreviousCommand };
        var play = new Button { Style = GetStyle("PlayButton"), Width = 34, Height = 34, Content = _play, Margin = new Thickness(12, 0, 12, 0), ToolTip = "Play or pause", Command = Player.PlayPauseCommand };
        var next = new Button { Style = GetStyle("IconButton"), Width = 30, Height = 30, Content = new HeroIcon { Kind = AppIcon.Forward, Width = 16, Height = 16 }, ToolTip = "Next", Command = Player.NextCommand };
        controls.Children.Add(previous);
        controls.Children.Add(play);
        controls.Children.Add(next);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(top);
        var bar = new StackPanel();
        bar.Children.Add(_progress);
        bar.Children.Add(times);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Grid.SetRow(controls, 2);
        root.Children.Add(controls);
        return root;
    }

    public override void Refresh()
    {
        Player.Tick();
        _play.Kind = Player.IsPlaying ? AppIcon.Pause : AppIcon.Play;
        _title.Text = Player.Title;
        _art.Source = Player.Art;
        (_progress.Maximum, _progress.Value) = (Player.Duration, Player.Position);
        (_position.Text, _duration.Text) = (Player.PositionText, Player.DurationText);
        _label.Text = Player.IsPlaying ? "NOW PLAYING" : Player.HasSession ? "PAUSED" : "NOTHING PLAYING";
        _artist.Text = string.Join(" · ", new[] { Player.Artist, Player.SourceApp }.Where(s => !string.IsNullOrWhiteSpace(s)));
        _viz.Tint = NotchWindow.WaveColor(Player.ArtTint);
        _viz.Active = Player.IsPlaying;
    }

    public override void OnPlayerChanged(string property) => Refresh();

    public override void Sleep() => _viz.Active = false;
}

// ---------------------------------------------------------------------------------------------- today / reminders

public sealed class TodayWidget : HomeWidget
{
    private ItemsControl _list = new();
    private (Border Pill, TextBlock Label) _count;
    private TextBlock _empty = new();
    private int _slots = 2;

    protected override FrameworkElement Build()
    {
        _slots = Slots();
        _count = Count();
        _list = new ItemsControl { Margin = new Thickness(0, 3, 0, 0) };
        _empty = Sub("Nothing scheduled", 12);
        _empty.Margin = new Thickness(0, 4, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(Head(AppIcon.CalendarDays, "Today", "calendar", _count));
        stack.Children.Add(_list);
        stack.Children.Add(_empty);
        return stack;
    }

    private int Slots() => HomeLayout.Slots(H);

    public override void Refresh()
    {
        if (!Every(4)) return; // the list changes rarely: every 2 seconds
        var today = CalendarEvent.LoadAll().Where(e => e.Date.Date == DateTime.Today).OrderBy(e => e.Time).ToList();
        _list.ItemsSource = today.Take(_slots).Select(e => Line(Marker("AccentBrush"), e.Title, e.TimeLabel)).ToList();
        SetCount(_count, today.Count);
        _empty.Visibility = today.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

public sealed class TodosWidget : HomeWidget
{
    private ItemsControl _list = new();
    private (Border Pill, TextBlock Label) _count;
    private FrameworkElement _empty = new();
    private int _slots = 2;

    protected override FrameworkElement Build()
    {
        _slots = HomeLayout.Slots(H);
        _count = Count();
        _list = new ItemsControl { Margin = new Thickness(0, 3, 0, 0) };
        var ok = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var tick = new HeroIcon { Kind = AppIcon.Check, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        tick.SetResourceReference(Control.ForegroundProperty, "GoodBrush");
        ok.Children.Add(tick);
        ok.Children.Add(Sub("All done", 12));
        _empty = ok;
        var stack = new StackPanel();
        stack.Children.Add(Head(AppIcon.ListBullet, "Reminders", "todos", _count));
        stack.Children.Add(_list);
        stack.Children.Add(_empty);
        return stack;
    }

    private static FrameworkElement Dot()
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, StrokeThickness = 1.3 };
        dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SubTextBrush");
        return dot;
    }

    public override void Refresh()
    {
        if (!Every(4)) return; // the file is read every 2 seconds
        var open = Storage.Load<List<TodoItem>>("todos.json").Where(t => !t.Done).OrderByDescending(t => t.Starred).ToList();
        _list.ItemsSource = open.Take(_slots).Select(t => Line(Dot(), t.Text)).ToList();
        SetCount(_count, open.Count);
        _empty.Visibility = open.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

// ---------------------------------------------------------------------------------------------- focus timer

public sealed class FocusWidget : HomeWidget
{
    private static PomodoroService Timer => PomodoroService.Instance;
    private TextBlock _time = new(), _mode = new();
    private ProgressBar _bar = new();
    private HeroIcon _glyph = new();

    protected override FrameworkElement Build()
    {
        _mode = Sub("", 11);
        _time = new TextBlock { FontSize = Math.Min(38, 22 + 5 * (W - 1) + 4 * (H - 1)), FontWeight = FontWeights.SemiBold, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        _bar = new ProgressBar { Height = 4, Maximum = 1, Margin = new Thickness(0, 6, 0, 0) };
        _glyph = new HeroIcon { Kind = AppIcon.Play, Width = 12, Height = 12 };
        var button = new Button
        {
            Style = GetStyle("PlayButton"), Width = 26, Height = 26, Content = _glyph, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Start or pause",
        };
        button.Click += (_, _) => Timer.ToggleCommand.Execute(null);
        var line = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(_time);
        Grid.SetColumn(button, 1);
        line.Children.Add(button);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Head(AppIcon.Bolt, "Focus", "timer"));
        stack.Children.Add(line);
        if (H >= 2)
        {
            stack.Children.Add(_bar);
            stack.Children.Add(_mode);
        }
        return stack;
    }

    public override void Refresh()
    {
        _time.Text = Timer.RemainingText;
        _mode.Text = Timer.IsRunning ? Timer.ModeText : Timer.IsBreak ? "Break is ready" : $"{App.Settings.PomodoroWorkMin} min session";
        _bar.Value = Timer.Progress;
        _glyph.Kind = Timer.IsRunning ? AppIcon.Pause : AppIcon.Play;
    }
}

// ---------------------------------------------------------------------------------------------- system

public sealed class SystemWidget : HomeWidget
{
    private long _idle, _kernel, _user;
    private (ProgressBar Bar, TextBlock Value) _cpu, _ram, _disk;

    protected override FrameworkElement Build()
    {
        _cpu = Meter();
        _ram = Meter();
        _disk = Meter();
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Head(AppIcon.Cpu, "System", "system"));
        stack.Children.Add(Row("CPU", _cpu));
        stack.Children.Add(Row("RAM", _ram));
        if (H >= 2) stack.Children.Add(Row("Disk", _disk));
        return stack;
    }

    private static (ProgressBar Bar, TextBlock Value) Meter()
    {
        var bar = new ProgressBar { Height = 4, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        var value = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Width = 30, TextAlignment = TextAlignment.Right, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        return (bar, value);
    }

    private static FrameworkElement Row(string name, (ProgressBar Bar, TextBlock Value) meter)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Sub(name, 10.5);
        grid.Children.Add(label);
        Grid.SetColumn(meter.Bar, 1);
        grid.Children.Add(meter.Bar);
        Grid.SetColumn(meter.Value, 2);
        grid.Children.Add(meter.Value);
        return grid;
    }

    public override void Refresh()
    {
        if (!Every(2)) return; // once a second
        if (Win32.GetSystemTimes(out var idle, out var kernel, out var user) && _kernel != 0)
        {
            var total = (kernel - _kernel) + (user - _user); // kernel time includes idle
            var usage = total > 0 ? Math.Clamp(100.0 * (total - (idle - _idle)) / total, 0, 100) : 0;
            (_cpu.Bar.Value, _cpu.Value.Text) = (usage, $"{usage:0}%");
        }
        (_idle, _kernel, _user) = (idle, kernel, user);

        var mem = new Win32.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.MEMORYSTATUSEX>() };
        if (Win32.GlobalMemoryStatusEx(ref mem)) (_ram.Bar.Value, _ram.Value.Text) = (mem.dwMemoryLoad, $"{mem.dwMemoryLoad}%");

        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            var used = 100.0 * (drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;
            (_disk.Bar.Value, _disk.Value.Text) = (used, $"{used:0}%");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _disk.Value.Text = "–";
        }
    }
}

// ---------------------------------------------------------------------------------------------- screen time

public sealed class ScreenTimeWidget : HomeWidget
{
    private TextBlock _total = new(), _sub = new();

    protected override FrameworkElement Build()
    {
        _total = new TextBlock { FontSize = Math.Min(38, 22 + 5 * (W - 1) + 4 * (H - 1)), FontWeight = FontWeights.SemiBold, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        _sub = Sub("", 11);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(Head(AppIcon.Hourglass, "Screen time", "screentime"));
        stack.Children.Add(_total);
        stack.Children.Add(_sub);
        return stack;
    }

    public override void Refresh()
    {
        if (!Every(2)) return;
        var service = ScreenTimeService.Instance;
        if (!service.Enabled)
        {
            _total.Text = "Off";
            _sub.Text = "Turn it on in Screen Time";
            return;
        }
        var total = service.Total(DateTime.Today);
        _total.Text = ScreenTimeService.Format(total);
        var top = service.Day(DateTime.Today).FirstOrDefault();
        _sub.Text = top.App is { Length: > 0 } ? $"Most in {service.DisplayName(top.App)}" : "Nothing tracked yet";
    }
}

// ---------------------------------------------------------------------------------------------- shelf

public sealed class ShelfWidget : HomeWidget
{
    private ItemsControl _list = new();
    private (Border Pill, TextBlock Label) _count;
    private TextBlock _empty = new();

    protected override FrameworkElement Build()
    {
        _count = Count();
        _list = new ItemsControl { Margin = new Thickness(0, 3, 0, 0) };
        _empty = Sub("Drop files on the notch to keep them here", 12);
        _empty.Margin = new Thickness(0, 4, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(Head(AppIcon.ArchiveBox, "Shelf", "shelf", _count));
        stack.Children.Add(_list);
        stack.Children.Add(_empty);
        return stack;
    }

    public override void Refresh()
    {
        if (!Every(4)) return;
        var items = ShelfService.Instance.Items.Where(i => i.Exists).ToList();
        var slots = HomeLayout.Slots(H);
        _list.ItemsSource = items.Take(slots).Select(i =>
        {
            FrameworkElement glyph = i.Icon is { } icon ? new Image { Source = icon, Width = 14, Height = 14, Stretch = Stretch.UniformToFill } : new HeroIcon { Kind = i.IsFolder ? AppIcon.Folder : AppIcon.File, Width = 13, Height = 13 };
            return Line(glyph, i.Name);
        }).ToList();
        SetCount(_count, items.Count);
        _empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

// ---------------------------------------------------------------------------------------------- quick launch

public sealed class QuickWidget : HomeWidget
{
    protected override FrameworkElement Build()
    {
        var rows = H + 1;
        var tools = ToolRegistry.Ordered().Where(t => t.Id != "home").Take(rows * 3).ToList();
        var grid = new UniformGrid { Columns = 3, Rows = rows };
        foreach (var tool in tools)
        {
            var tile = new StackPanel { Margin = new Thickness(2, 1, 2, 1), VerticalAlignment = VerticalAlignment.Center };
            tile.Children.Add(new HeroIcon { Kind = tool.Icon, Width = 15, Height = 15, HorizontalAlignment = HorizontalAlignment.Center });
            tile.Children.Add(new TextBlock
            {
                Text = tool.Name, FontSize = 10.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0),
            });
            var button = new Button { Style = GetStyle("RowButton"), Content = tile, Padding = new Thickness(2, 2, 2, 2), ToolTip = tool.Name };
            button.Click += (_, _) => NotchWindow.Instance?.ShowTool(tool.Id, backTo: "home");
            grid.Children.Add(button);
        }
        return grid;
    }
}

// ---------------------------------------------------------------------------------------------- note

public sealed class NotesWidget : HomeWidget
{
    private TextBlock _title = new(), _body = new(), _when = new();

    protected override FrameworkElement Build()
    {
        _title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
        _body = Sub("", 11.5);
        _body.TextWrapping = TextWrapping.Wrap;
        _body.TextTrimming = TextTrimming.WordEllipsis;
        _body.MaxHeight = Math.Max(18, (H - 1) * 40 + 18);
        _body.Margin = new Thickness(0, 2, 0, 0);
        _when = Sub("", 10.5);
        _when.Margin = new Thickness(0, 3, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(Head(AppIcon.BookOpen, "Note", "note"));
        stack.Children.Add(_title);
        stack.Children.Add(_body);
        stack.Children.Add(_when);
        return stack;
    }

    public override void Refresh()
    {
        if (!Every(4)) return; // the file is read every 2 seconds
        var note = Storage.Load<List<NoteEntry>>("notes.json").Where(n => !n.IsBlank).OrderByDescending(n => n.Updated).FirstOrDefault();
        if (note is null)
        {
            _title.Text = "No notes yet";
            _body.Text = "Jot something down in Quick Note.";
            _when.Text = "";
            return;
        }
        var lines = note.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _title.Text = note.Title;
        _body.Text = string.Join(" ", lines.Skip(1));
        _body.Visibility = H >= 2 && lines.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _when.Text = $"Edited {note.When}";
    }
}
