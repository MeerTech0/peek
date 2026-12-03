using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Peek.Services;
using Peek.Shell;

namespace Peek.Tools;

/// <summary>
/// Home: a greeting + clock, then the widget grid. Widgets are added, removed, resized (1–4 columns × S / M / L) and
/// reordered in edit mode (the pencil), and the layout is saved in the settings. The notch grows to fit the grid.
/// </summary>
public partial class HomeView : UserControl, IToolView, IEscapeHandler
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, HomeWidget> _widgets = new(); // by type, kept so a rebuild doesn't lose state
    private List<HomeWidgetPlacement> _layout = [];
    private bool _editing;
    private HomeWidget? _selected;
    private HomeWidget? _pressed;
    private HomeWidget? _dropTarget;
    private Point _pressAt;
    private bool _dragging;
    private Border? _tools; // the size buttons over the selected widget
    private int _rows = 1;
    private string _clockText = "";
    private static NowPlayingService Player => NowPlayingService.Instance;

    public HomeView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) =>
        {
            UpdateClock();
            // Advance the playhead once here. NowWidget.Refresh must not call Tick itself: Tick raises
            // PositionChanged synchronously, and the Home view listens to that event to refresh the widget.
            Player.Tick();
            foreach (var widget in _widgets.Values) widget.Refresh();
        };
        Player.PropertyChanged += OnPlayerChanged;
        ProfileService.Changed += () =>
        {
            UpdateProfile();
            if (IsVisible) OnShown();
        };
    }

    public void OnShown()
    {
        UpdateProfile();
        _clockText = "";
        UpdateClock();
        _layout = HomeLayout.Current();
        Rebuild();
        _timer.Start();
    }

    public void OnHidden()
    {
        _timer.Stop();
        foreach (var widget in _widgets.Values) widget.Sleep();
    }

    // ---------------------------------------------------------------- layout

    /// <summary>Packs the widgets into the grid (first fit) and resizes the notch to fit the rows it needs.</summary>
    private void Rebuild()
    {
        var (cells, rows) = HomeLayout.Pack(_layout);
        _rows = Math.Max(1, rows);

        // Widgets that left the layout: forget them (and their selection).
        foreach (var type in _widgets.Keys.Where(t => _layout.All(p => p.Type != t)).ToList())
        {
            if (_widgets[type] == _selected) Select(null);
            _widgets[type].Sleep();
            _widgets.Remove(type);
        }

        WidgetGrid.Children.Clear();
        WidgetGrid.RowDefinitions.Clear();
        for (var r = 0; r < _rows; r++) WidgetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HomeLayout.RowHeight) });
        if (WidgetGrid.ColumnDefinitions.Count == 0)
            for (var c = 0; c < HomeLayout.Columns; c++) WidgetGrid.ColumnDefinitions.Add(new ColumnDefinition());

        for (var i = 0; i < _layout.Count; i++)
        {
            var place = _layout[i];
            if (!_widgets.TryGetValue(place.Type, out var widget))
                _widgets[place.Type] = widget = HomeLayout.Find(place.Type)!.Create();
            widget.Type = place.Type;
            widget.Rebuild(place.W, place.H);
            Grid.SetRow(widget, cells[i].Row);
            Grid.SetColumn(widget, cells[i].Col);
            Grid.SetRowSpan(widget, place.H);
            Grid.SetColumnSpan(widget, place.W);
            widget.Margin = new Thickness(HomeLayout.Gap / 2);
            WidgetGrid.Children.Add(widget);
        }

        if (_layout.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No widgets yet — press the pencil to add some.",
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            WidgetGrid.Children.Add(empty);
        }

        BuildAddChips();
        RenderSelection();
        Dispatcher.BeginInvoke(UpdateSize, DispatcherPriority.Loaded);
    }

    /// <summary>The notch's tool area is as tall as the header, the edit bar and the rows of widgets.</summary>
    private void UpdateSize()
    {
        var header = HeaderRow.ActualHeight > 0 ? HeaderRow.ActualHeight : 40;
        var bar = _editing ? EditBar.ActualHeight : 0;
        NotchWindow.Instance?.SetToolSize(ToolRegistry.W, header + 8 + bar + _rows * HomeLayout.RowHeight);
    }

    private void Save()
    {
        App.Settings.HomeWidgets = _layout.Select(p => HomeLayout.Place(p.Type, p.W, p.H)).ToList();
        SettingsService.Save(notify: false);
    }

    // ---------------------------------------------------------------- edit mode

    private void OnEditClick(object sender, RoutedEventArgs e) => SetEditing(!_editing);

    /// <summary>Esc leaves edit mode before the notch closes.</summary>
    public bool OnEscape()
    {
        if (!_editing) return false;
        SetEditing(false);
        return true;
    }

    private void SetEditing(bool on)
    {
        _editing = on;
        EditBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        EditIcon.Kind = on ? AppIcon.Check : AppIcon.Pencil;
        EditButton.ToolTip = on ? "Done" : "Edit widgets";
        if (!on) Select(null);
        Dispatcher.BeginInvoke(UpdateSize, DispatcherPriority.Loaded);
    }

    private void BuildAddChips()
    {
        AddChips.Children.Clear();
        foreach (var def in HomeLayout.All)
        {
            var added = _layout.Any(p => p.Type == def.Id);
            var chip = new Button
            {
                Content = def.Name, Height = 26, FontSize = 12, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 6, 6),
                IsEnabled = !added, ToolTip = added ? $"{def.Name} is already on Home" : $"Add {def.Name}",
            };
            chip.Click += (_, _) => Add(def);
            AddChips.Children.Add(chip);
        }
    }

    private void Add(WidgetDef def)
    {
        if (_layout.Any(p => p.Type == def.Id)) return;
        _layout.Add(HomeLayout.Place(def.Id, def.MinW, def.MinH));
        Save();
        Rebuild();
        if (_widgets.TryGetValue(def.Id, out var widget)) Select(widget);
    }

    private void Remove(HomeWidget widget)
    {
        _layout.RemoveAll(p => p.Type == widget.Type);
        Select(null);
        Save();
        Rebuild();
    }

    private void Resize(HomeWidget widget, int dw, int dh)
    {
        var index = _layout.FindIndex(p => p.Type == widget.Type);
        if (index < 0) return;
        var def = HomeLayout.Find(widget.Type)!;
        var place = _layout[index];
        var w = Math.Clamp(place.W + dw, def.MinW, HomeLayout.Columns);
        var h = Math.Clamp(place.H + dh, def.MinH, HomeLayout.MaxRows);
        if (w == place.W && h == place.H) return;
        _layout[index] = HomeLayout.Place(place.Type, w, h);
        Save();
        Rebuild();
    }

    private void OnResetLayout(object sender, RoutedEventArgs e)
    {
        _layout = HomeLayout.Default();
        Select(null);
        Save();
        Rebuild();
    }

    // ---------------------------------------------------------------- selection, resize tools

    private void Select(HomeWidget? widget)
    {
        if (_selected != widget)
        {
            _selected?.Mark(null);
            if (_tools?.Parent is Panel old) old.Children.Remove(_tools);
            _selected = widget;
            if (widget is not null)
            {
                _tools = BuildTools(widget);
                widget.Children.Add(_tools);
            }
        }
        RenderSelection();
    }

    private void RenderSelection()
    {
        foreach (var widget in _widgets.Values)
            widget.Mark(widget == _selected ? "selected" : widget == _dropTarget ? "drop" : null);
    }

    /// <summary>The little W− W+ H− H+ ✕ bar over the selected widget.</summary>
    private Border BuildTools(HomeWidget widget)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Button Tiny(string text, string tip, Action click)
        {
            var button = new Button
            {
                Content = text, ToolTip = tip, Width = 24, Height = 20, Padding = new Thickness(0), FontSize = 10,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 0),
            };
            button.Click += (_, _) => click();
            return button;
        }
        row.Children.Add(Tiny("W−", "Narrower", () => Resize(widget, -1, 0)));
        row.Children.Add(Tiny("W+", "Wider", () => Resize(widget, 1, 0)));
        row.Children.Add(Tiny("H−", "Shorter", () => Resize(widget, 0, -1)));
        row.Children.Add(Tiny("H+", "Taller", () => Resize(widget, 0, 1)));
        var remove = Tiny("✕", "Remove widget", () => Remove(widget));
        remove.SetResourceReference(ForegroundProperty, "BadBrush");
        row.Children.Add(remove);

        var bar = new Border
        {
            Child = row, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -4, 0), Padding = new Thickness(3, 2, 1, 2), CornerRadius = new CornerRadius(8),
        };
        bar.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        return bar;
    }

    // ---------------------------------------------------------------- drag to reorder

    private void OnGridMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editing || InTools(e.OriginalSource) || CardAt(e.OriginalSource) is not { } card) return;
        _pressed = card;
        _pressAt = e.GetPosition(WidgetGrid);
        _dragging = false;
        WidgetGrid.CaptureMouse();
        Select(card);
        e.Handled = true;
    }

    private void OnGridMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is null) return;
        var at = e.GetPosition(WidgetGrid);
        if (!_dragging && (at - _pressAt).Length < 6) return;
        if (!_dragging)
        {
            _dragging = true;
            _pressed.Opacity = 0.5;
        }
        var over = CardAt(WidgetGrid.InputHitTest(at));
        if (over == _pressed) over = null;
        if (over == _dropTarget) return;
        _dropTarget = over;
        RenderSelection();
    }

    private void OnGridMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressed is null) return;
        WidgetGrid.ReleaseMouseCapture();
        var dragged = _pressed;
        var target = _dropTarget;
        (_pressed, _dropTarget, _dragging) = (null, null, false);
        dragged.Opacity = 1;
        if (target is not null) Move(dragged, target);
        RenderSelection();
        e.Handled = true;
    }

    /// <summary>Drops one widget onto another: it takes that widget's place in the order (after it when coming from the left).</summary>
    private void Move(HomeWidget dragged, HomeWidget target)
    {
        var from = _layout.FindIndex(p => p.Type == dragged.Type);
        var to = _layout.FindIndex(p => p.Type == target.Type);
        if (from < 0 || to < 0 || from == to) return;
        var item = _layout[from];
        _layout.RemoveAt(from);
        _layout.Insert(to, item);
        Save();
        Rebuild();
    }

    private static HomeWidget? CardAt(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = ParentOf(node))
            if (node is HomeWidget card) return card;
        return null;
    }

    /// <summary>The press landed on the size buttons of the selected widget (those keep working).</summary>
    private bool InTools(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = ParentOf(node))
            if (ReferenceEquals(node, _tools)) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    // ---------------------------------------------------------------- header

    /// <summary>Clock + greeting; only touches the text when the minute changes.</summary>
    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        var twelveHour = culture.DateTimeFormat.ShortTimePattern.Contains('h');
        var text = now.ToString(twelveHour ? "h:mm" : "HH:mm", culture);
        if (text == _clockText) return;
        _clockText = text;

        Clock.Text = text;
        AmPm.Text = twelveHour ? now.ToString("tt", culture) : "";
        AmPm.Visibility = AmPm.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var hour = now.Hour;
        var part = hour < 5 ? "evening" : hour < 12 ? "morning" : hour < 17 ? "afternoon" : "evening";
        Greeting.Text = $"GOOD {part.ToUpperInvariant()}";
        GreetingIcon.Kind = hour is >= 6 and < 18 ? AppIcon.Sun : AppIcon.Moon;
        NameLine.Text = ProfileService.FirstName;
        DateLine.Text = now.ToString("ddd, MMM d", culture);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        // The Home timer refreshes these twice a second after Player.Tick. Ignore the synchronous notifications
        // here so the visualizer widget cannot re-enter itself while the playhead is being advanced.
        if (e.PropertyName is nameof(NowPlayingService.Position) or nameof(NowPlayingService.PositionText)) return;
        if (_widgets.TryGetValue("now", out var now)) now.OnPlayerChanged(e.PropertyName ?? "");
    }

    private void UpdateProfile()
    {
        var first = ProfileService.FirstName;
        Initial.Text = first[..1].ToUpper(CultureInfo.CurrentCulture);
        var image = ProfileService.LoadAvatar();
        AvatarBrush.ImageSource = image;
        AvatarImage.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAvatarClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        using (NotchWindow.Instance?.HoldOpen()) ProfileService.PickAvatar(NotchWindow.Instance);
    }
}
