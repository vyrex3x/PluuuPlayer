using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Views;

/// <summary>Maße der Kacheln am PC, zwischen iPhone und Apple TV.</summary>
public static class Metrics
{
    public const double PosterWidth = 150;
    public const double LandscapeWidth = 280;
    public const double EpisodeWidth = 168;
    public const double PersonWidth = 96;
    public const double Spacing = 20;
    /// <summary>Abstand zum Rand der Seite.</summary>
    public const double Edge = 28;
}

/// <summary>
/// Bild vom Server, das genau den angebotenen Platz füllt. Hält es nur im Speicher, solange es zu sehen ist, denn eine Startseite kann über tausend haben.
/// </summary>
public sealed class RemoteImage : Control
{
    private readonly string? _url;
    private readonly int _pixels;
    private readonly bool _fits;
    private readonly bool _showsFigure;
    private Picture? _picture;
    private bool _isMissing;
    private bool _isWanted;
    private bool _rests;

    /// <param name="pixels">Breite in Bildpunkten, die das Bild höchstens braucht.</param>
    /// <param name="fits">Zeigt das Bild ganz und ohne Hintergrund, etwa bei Senderlogos.</param>
    public RemoteImage(string? url, int pixels = 1920, bool fits = false, bool showsFigure = true)
    {
        (_url, _pixels, _fits, _showsFigure, _isMissing) = (url, pixels, fits, showsFigure, url is null);
        ClipToBounds = true;
        IsHitTestVisible = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
    }

    /// <summary>Das Bild lässt sich nicht laden.</summary>
    public event Action? Failed;

    /// <summary>Lädt schon, bevor es zu sehen ist. Für Kacheln, die es ohnehin nur in der Nähe des sichtbaren Bereichs gibt.</summary>
    public bool LoadsAhead { get; init; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (LoadsAhead) Want(true);
        else EffectiveViewportChanged += ViewportChanged;
    }

    /// <summary>Gibt das Bild frei, solange die Seite verdeckt ist.</summary>
    public void Rest(bool rests)
    {
        if (rests == _rests || rests && !_isWanted) return;
        _rests = rests;
        Want(!rests);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _rests = false;
        EffectiveViewportChanged -= ViewportChanged;
        Want(false);
    }

    /// <summary>
    /// Außerhalb des Fensters meldet Avalonia einen leeren Bereich an der Stelle 0, 0. Ohne die Prüfung auf die Größe hielte sich jedes Bild für sichtbar.
    /// </summary>
    private void ViewportChanged(object? sender, Avalonia.Layout.EffectiveViewportChangedEventArgs e) =>
        Want(e.EffectiveViewport is { Width: > 0, Height: > 0 } viewport && viewport.Intersects(new Rect(Bounds.Size)));

    private async void Want(bool isWanted)
    {
        if (_url is null || _isMissing || _isWanted == isWanted) return;
        _isWanted = isWanted;
        if (!isWanted)
        {
            if (_picture is { } old) ImageStore.Return(old);
            _picture = null;
            return;
        }
        var picture = ImageStore.TakeKnown(_url) ?? await ImageStore.Take(_url, _pixels);
        // Inzwischen kann das Bild wieder aus dem Fenster gerutscht sein, oder ein zweiter Anlauf war schneller.
        if (!_isWanted || _picture is not null)
        {
            if (picture is not null) ImageStore.Return(picture);
            return;
        }
        (_picture, _isMissing) = (picture, picture is null);
        InvalidateVisual();
        if (_isMissing) Failed?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        var theme = Look.GetTheme(this);
        if (!_fits) context.DrawRectangle(theme.Colors.Surface.Brush, null, area);
        var image = _picture?.Image ?? (_isMissing && !_fits && _showsFigure ? Look.Figure(theme.Style) : null);
        if (image is null || area.Width <= 0) return;
        var isFigure = _picture is null;
        double x = area.Width / image.Size.Width, y = area.Height / image.Size.Height;
        var scale = _fits || isFigure ? Math.Min(x, y) * (isFigure ? 0.8 : 1) : Math.Max(x, y);
        var size = image.Size * scale;
        using (context.PushOpacity(isFigure ? 0.6 : 1))
            context.DrawImage(image, new Rect(image.Size), new Rect((area.Width - size.Width) / 2, (area.Height - size.Height) / 2, size.Width, size.Height));
    }
}

/// <summary>Hält ein Seitenverhältnis ein.</summary>
public sealed class Ratio(Control child, double ratio) : Decorator
{
    private readonly Control _child = child;

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Child ??= _child;
    }

    protected override Size MeasureOverride(Size available)
    {
        Child ??= _child;
        var size = new Size(available.Width, available.Width / ratio);
        Child.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(final));
        return final;
    }
}

/// <summary>Balken, der zeigt, wie weit ein Titel geschaut ist.</summary>
public sealed class ProgressLine : Control
{
    private readonly double _value;
    private readonly bool _isOnAccent;

    /// <param name="isOnAccent">Auf einer Zeile in der Akzentfarbe wechselt der Balken die Farbe, sonst sähe man ihn nicht.</param>
    public ProgressLine(double value, double height = 10, bool isOnAccent = false) => (_value, Height, IsHitTestVisible, _isOnAccent) = (Math.Clamp(value, 0, 1), height, false, isOnAccent);

    public override void Render(DrawingContext context)
    {
        var theme = Look.GetTheme(this);
        var area = new RoundedRect(new Rect(Bounds.Size), Bounds.Height / 2);
        using (context.PushClip(area))
        {
            // Die dunklen Stile füllen den Balken fast weiß. Auf weißem Grund sähe man ihn nicht.
            context.DrawRectangle(theme.Spec.IsQuiet ? Avalonia.Media.Colors.Black.Brush(0.65) : Brushes.White, null, area.Rect);
            context.DrawRectangle(_isOnAccent ? theme.Colors.Accent.Text.Brush() : theme.Colors.Accent.Brush, null, new Rect(0, 0, Bounds.Width * _value, Bounds.Height));
        }
        if (Bounds.Height >= 8) context.DrawRectangle(null, new Pen(theme.Outline.Brush(), 2), area);
    }
}

/// <summary>Kachel mit Bild, Titel und Fortschritt. Führt zur Detailseite.</summary>
public sealed class ItemCard : View
{
    public const double CaptionHeight = 46;

    private readonly JellyfinClient _client;
    private readonly JellyfinItem _item;
    private readonly ImageShape _shape;

    /// <param name="width">NaN: füllt die Spalte eines Rasters.</param>
    public ItemCard(JellyfinClient client, JellyfinItem item, ImageShape shape = ImageShape.Poster, double width = double.NaN)
    {
        (_client, _item, _shape, Width) = (client, item, shape, width);
        VerticalAlignment = VerticalAlignment.Top;
    }

    /// <summary>Höhe einer Kachel samt Titel.</summary>
    public static double HeightOf(ImageShape shape, double width) => width * (shape == ImageShape.Poster ? 1.5 : 9d / 16) + CaptionHeight;

    /// <summary>Der wievielte in der Reihe. Spätere Kacheln treten etwas später auf.</summary>
    public int Order { get; init; }
    /// <summary>false: war schon einmal zu sehen und steht einfach da.</summary>
    public bool Enters { get; init; } = true;
    /// <summary>Was ein Klick tut, zum Beispiel sofort abspielen. null: Er öffnet die Seite des Titels.</summary>
    public Action<JellyfinItem>? Chosen { get; init; }
    private bool _hasEntered;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_hasEntered || !Enters) return;
        _hasEntered = true;
        Animate.Enter(this, Order);
    }

    private string Title => _item.Kind == ItemKind.Episode ? _item.SeriesName ?? _item.Title : _item.Title;

    private string? Subtitle => _item.Kind == ItemKind.Episode
        ? string.Join(" · ", new[] { _item.EpisodeLabel, _item.Title }.OfType<string>()) : _item.ProductionYear?.ToString();

    protected override Control Build()
    {
        // Doppelte Punkte für scharfe Bilder auf 4K-Bildschirmen, gerundet, damit die Adresse gleich bleibt.
        var pixels = _shape == ImageShape.Poster ? 400 : 640;
        var picture = Ui.Layers(new RemoteImage(_client.ImageUrl(_item, _shape, pixels), pixels) { LoadsAhead = true });
        if (_item.UserData?.PlayedPercentage is > 0 and < 100 and var percentage)
            picture.Children.Add(new ProgressLine(percentage / 100).Align(vertical: VerticalAlignment.Bottom)
                .Margin(10, 0, 10, Theme.Spec.Frame == FrameKind.Drip ? 20 : 10));
        if (_item.UserData?.Played == true) picture.Children.Add(new PlayedMark(Symbols.Check).Align(HorizontalAlignment.Right, VerticalAlignment.Top).Margin(0, 7, 7, 0));
        if (Chosen is null && _item.UserData?.IsFavorite == true) picture.Children.Add(new PlayedMark(Symbols.Heart).Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(7, 7, 0, 0));

        if (Chosen is not null) picture.Children.Add(new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Colors.Accent.Brush, BorderBrush = Theme.Outline.Brush(), BorderThickness = new Thickness(2),
            Child = Ui.Icon(Symbols.Play, 18, Colors.Accent.Text.Brush()).Center(),
        }.Align(HorizontalAlignment.Left, VerticalAlignment.Top).Margin(8, 8, 0, 0));

        var button = new SquishButton(new Ratio(new ThemedFrame(picture), _shape == ImageShape.Poster ? 2d / 3 : 16d / 9), Open, lifts: true)
            .Named(string.Join(", ", new[] { Title, Subtitle, Chosen is null ? null : "sofort abspielen" }.OfType<string>()), showsTip: false);
        button.ContextMenu = ItemMenu.For(_client, _item, this);
        return Ui.Column(8, button, Ui.Column(1,
            Ui.Text(Title, 13.5, FontWeight.ExtraBold, lines: 1), Subtitle is null ? null : Ui.Text(Subtitle, 12, FontWeight.SemiBold, 0.75, lines: 1)));
    }

    private void Open()
    {
        if (Chosen is { } choose) choose(_item);
        else Shell.Of(this)?.Push(Page.For(_client, _item));
    }

    private sealed class PlayedMark(string symbol) : View
    {
        protected override Control Build() => new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Colors.Accent.Brush,
            BorderBrush = Theme.Outline.Brush(), BorderThickness = new Thickness(2), Child = Ui.Icon(symbol, 14, Colors.Accent.Text.Brush()).Center(),
        };
    }
}

/// <summary>Als gesehen markieren und Favoriten, überall gleich.</summary>
internal static class Marks
{
    public static void SetPlayed(JellyfinClient client, Control owner, JellyfinItem item, bool isPlayed)
    {
        if (item.Kind is ItemKind.Series or ItemKind.Season) SetPlayed(client, owner, item.Title, [item.Id], isPlayed);
        else Change(owner, () => client.SetPlayed(isPlayed, item.Id));
    }

    /// <summary>Fragt nach, bevor eine ganze Staffel oder Serie ihren Stand verliert.</summary>
    public static void SetPlayed(JellyfinClient client, Control owner, string title, IReadOnlyList<string> ids, bool isPlayed) => MainWindow.Of(owner)?.Ask(
        isPlayed ? "Als gesehen markieren?" : "Als ungesehen markieren?", $"Das gilt für alle Folgen: {title}. Gemerkte Stellen gehen dabei verloren.", isPlayed ? "Gesehen" : "Ungesehen", () => Change(owner, async () =>
        {
            foreach (var id in ids) await client.SetPlayed(isPlayed, id);
        }));

    public static void SetFavorite(JellyfinClient client, Control owner, JellyfinItem item, bool isFavorite) => Change(owner, () => client.SetFavorite(isFavorite, item.Id));

    private static async void Change(Control owner, Func<Task> work)
    {
        var (shell, client) = (Shell.Of(owner), AppModel.Shared.Client);
        try { await work(); }
        catch (Exception error) { shell?.Say($"Das hat nicht geklappt: {Formats.ErrorText(error)}"); }
        // Auch nach einem Fehler: Ein Teil der Folgen kann schon markiert sein.
        if (ReferenceEquals(client, AppModel.Shared.Client)) AppModel.Shared.NotifyLibraryChanged();
    }
}

/// <summary>Das Herz auf der Seite eines Titels, einer Sammlung oder einer Playlist.</summary>
internal sealed class FavoriteButton(JellyfinClient client, JellyfinItem item) : View
{
    private bool _isFavorite = item.UserData?.IsFavorite == true;

    protected override Control Build() => new ThemedButton(Ui.Icon(_isFavorite ? Symbols.Heart : Symbols.HeartLine, 22), false, () =>
    {
        _isFavorite = !_isFavorite;
        Marks.SetFavorite(client, this, item, _isFavorite);
        Refresh();
    }).Named(_isFavorite ? "Aus den Favoriten nehmen" : "Zu den Favoriten");
}

/// <summary>Rechtsklick auf eine Kachel.</summary>
public static class ItemMenu
{
    public static ContextMenu? For(JellyfinClient client, JellyfinItem item, Control owner)
    {
        if (item.Kind == ItemKind.Other || item.Kind == ItemKind.Collection && !item.IsPlaylist && item.Type != "BoxSet") return null;
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            void Add(string title, string symbol, Action action)
            {
                var entry = new MenuItem { Header = title, Icon = Ui.Icon(symbol, 18) };
                entry.Click += (_, _) => action();
                menu.Items.Add(entry);
            }
            var app = AppModel.Shared;
            if (item.IsPlayable) Add(item.ResumeSeconds > 5 ? "Weiterschauen" : "Abspielen", Symbols.Play, () => app.Play(item));
            if (item.IsPlayable && item.ResumeSeconds > 5) Add("Von vorn", Symbols.Retry, () => app.Play(item, fromBeginning: true));
            Add("Infos", Symbols.Info, () => Shell.Of(owner)?.Push(Page.For(client, item)));
            var isFavorite = item.UserData?.IsFavorite == true;
            Add(isFavorite ? "Aus den Favoriten nehmen" : "Zu den Favoriten", isFavorite ? Symbols.HeartLine : Symbols.Heart, () => Marks.SetFavorite(client, owner, item, !isFavorite));
            if (!item.CanBePlayed) return;
            var isPlayed = item.UserData?.Played == true;
            Add(isPlayed ? "Als ungesehen markieren" : "Als gesehen markieren", isPlayed ? Symbols.EyeLine : Symbols.Eye, () => Marks.SetPlayed(client, owner, item, !isPlayed));
            if (item.IsPlayable && !AddonLibrary.Owns(item.Id) && app.Downloads[item.Id] is null) Add("Herunterladen", Symbols.DownloadLine, () => app.Download(item));
        };
        return menu;
    }
}

/// <summary>Waagerechte Reihe, die sich mit Pfeilen, Touchpad oder Umschalt und Mausrad verschieben lässt.</summary>
public sealed class ScrollRow : Panel
{
    private readonly ScrollViewer _scroll;
    private readonly ArrowButton _left;
    private readonly ArrowButton _right;

    public IReadOnlyList<Control> Items => (_scroll.Content as Panel)?.Children ?? (IReadOnlyList<Control>)[];

    public ScrollRow(IEnumerable<Control> items, double spacing, double edge = Metrics.Edge, double arrowOffset = 0) : this(Ui.Row(spacing, items), edge, arrowOffset) { }

    public ScrollRow(Control row, double edge = Metrics.Edge, double arrowOffset = 0)
    {
        // Platz für Schatten und die leichte Vergrößerung beim Darüberfahren.
        row.Margin = new Thickness(edge, 10, edge, 12);
        _scroll = new ScrollViewer
        {
            Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Transitions = null,
        };
        _left = new ArrowButton(Symbols.ChevronLeft, "Zurückblättern", () => Move(-1)) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 0, 0, arrowOffset) };
        _right = new ArrowButton(Symbols.ChevronRight, "Weiterblättern", () => Move(1)) { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, arrowOffset) };
        Children.AddRange([_scroll, _left, _right]);
        _scroll.ScrollChanged += (_, _) => Update();
        PointerEntered += (_, _) => Update();
        PointerExited += (_, _) => Update();
        Update();
    }

    private void Update()
    {
        _left.IsVisible = IsPointerOver && _scroll.Offset.X > 1;
        _right.IsVisible = IsPointerOver && _scroll.Offset.X < _scroll.Extent.Width - _scroll.Viewport.Width - 1;
    }

    private void Move(int direction)
    {
        var start = _scroll.Offset.X;
        var target = Math.Clamp(start + direction * _scroll.Viewport.Width * 0.8, 0, Math.Max(_scroll.Extent.Width - _scroll.Viewport.Width, 0));
        TimeSpan? began = null;
        void Step(TimeSpan now)
        {
            began ??= now;
            var part = Math.Min((now - began.Value).TotalMilliseconds / 320, 1);
            var eased = 1 - Math.Pow(1 - part, 3);
            _scroll.Offset = new Vector(start + (target - start) * eased, 0);
            if (part < 1) TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
        }
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
    }

    private sealed class ArrowButton : View
    {
        private readonly (string Symbol, string Name, Action Action) _button;

        public ArrowButton(string symbol, string name, Action action)
        {
            _button = (symbol, name, action);
            VerticalAlignment = VerticalAlignment.Center;
        }

        protected override Control Build() => new SquishButton(new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Colors.Accent.Brush, BorderBrush = Theme.Outline.Brush(),
            BorderThickness = new Thickness(Theme.OutlineWidth), Child = Ui.Icon(_button.Symbol, 26, Colors.Accent.Text.Brush()).Center(),
        }, _button.Action) { Focusable = false }.Named(_button.Name, showsTip: false);
    }
}

/// <summary>Überschrift und darunter eine Reihe mit Kacheln.</summary>
public sealed class ItemRow : StackPanel
{
    public ItemRow(JellyfinClient client, Func<StyleWords, string> title, IEnumerable<JellyfinItem> items, ImageShape shape = ImageShape.Poster, Action<JellyfinItem>? chosen = null)
    {
        Spacing = 4;
        Children.Add(new TitleView(title).Margin(Metrics.Edge, 0, Metrics.Edge, 0).Entering(x: -40, y: 0));
        var (list, width) = (items.ToList(), shape == ImageShape.Poster ? Metrics.PosterWidth : Metrics.LandscapeWidth);
        Children.Add(new ScrollRow(new CardStrip(list.Count, new Size(width, ItemCard.HeightOf(shape, width)),
            (index, order) => new ItemCard(client, list[index], shape, width) { Order = order ?? 0, Enters = order is not null, Chosen = chosen }), arrowOffset: ItemCard.CaptionHeight));
    }

    /// <summary>Jeder Stil nennt die Reihe anders, deshalb entsteht der Titel erst mit dem Design.</summary>
    private sealed class TitleView(Func<StyleWords, string> title) : View
    {
        protected override Control Build() => new SectionTitle(title(Theme.Spec.Words));
    }
}

/// <summary>
/// Gleich große Kacheln nebeneinander in einer <see cref="ScrollRow"/>. Baut nur die in der Nähe des sichtbaren Bereichs, denn Server mit vielen
/// Katalogen haben auf der Startseite fast hundert Reihen.
/// </summary>
public sealed class CardStrip : Panel
{
    /// <summary>So weit über und unter dem Fenster steht eine Reihe schon bereit.</summary>
    private const double Ahead = 500;

    private readonly int _count;
    private readonly Size _size;
    private readonly Func<int, int?, Control> _make;
    private readonly Dictionary<int, Control> _shown = [];
    private readonly HashSet<int> _seen = [];
    private ScrollViewer? _row;
    private ScrollViewer? _page;

    /// <param name="make">Baut die Kachel zu einer Nummer. Der zweite Wert sagt, als wievielte sie auftritt, oder null, wenn sie schon einmal da war.</param>
    public CardStrip(int count, Size size, Func<int, int?, Control> make) => (_count, _size, _make) = (count, size, make);

    private double Step => _size.Width + Metrics.Spacing;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var around = this.GetVisualAncestors().OfType<ScrollViewer>().Take(2).ToList();
        (_row, _page) = (around.ElementAtOrDefault(0), around.ElementAtOrDefault(1));
        if (_row is not null) _row.ScrollChanged += Moved;
        if (_page is not null) _page.ScrollChanged += Moved;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_row is not null) _row.ScrollChanged -= Moved;
        if (_page is not null) _page.ScrollChanged -= Moved;
        (_row, _page) = (null, null);
    }

    private void Moved(object? sender, ScrollChangedEventArgs e) => Realize();

    private void Realize()
    {
        if (_row is not { Viewport.Width: > 0 } row) return;
        var top = _page is null ? 0 : this.TranslatePoint(default, _page)?.Y ?? 0;
        var isNear = _page is null || top < _page.Bounds.Height + Ahead && top + _size.Height > -Ahead;
        var first = isNear ? Math.Max((int)(row.Offset.X / Step) - 2, 0) : 0;
        var last = isNear ? Math.Min((int)((row.Offset.X + row.Viewport.Width) / Step) + 2, _count - 1) : -1;
        var isChanged = false;
        // Wer mit der Tastatur auf einer Kachel steht, soll sie nicht verlieren.
        foreach (var index in _shown.Keys.Where(index => (index < first || index > last) && !_shown[index].IsKeyboardFocusWithin).ToList())
        {
            Children.Remove(_shown[index]);
            _shown.Remove(index);
            isChanged = true;
        }
        for (var index = first; index <= last; index++)
        {
            if (_shown.ContainsKey(index)) continue;
            // Die Reihenfolge der Kacheln bestimmt, wohin die Tabulatortaste führt.
            var place = _shown.Keys.Count(other => other < index);
            Children.Insert(place, _shown[index] = _make(index, _seen.Add(index) ? index - first : null));
            isChanged = true;
        }
        if (isChanged) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(_size);
        return new Size(Math.Max(_count * Step - Metrics.Spacing, 0), _size.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (index, child) in _shown) child.Arrange(new Rect(new Point(index * Step, 0), _size));
        return final;
    }
}

/// <summary>Raster aus Plakaten. Baut nur die Kacheln, die zu sehen sind, damit auch Tausende Titel flüssig scrollen.</summary>
public sealed class PosterGrid(JellyfinClient client) : TileGrid<JellyfinItem>((item, order) => new ItemCard(client, item) { Order = order },
    item => (item.Id, item.UserData?.PlayedPercentage, item.UserData?.Played));

/// <summary>Raster aus gleich großen Kacheln im Format von Plakaten.</summary>
public abstract class TileGrid<T> : Panel
{
    private readonly Func<T, int, Control> _make;
    private readonly Func<T, object> _key;
    private readonly Dictionary<int, Control> _shown = [];
    private IReadOnlyList<T> _items = [];
    private Rect _viewport;
    private int _columns = 1;
    private double _width;

    /// <summary>Kurz vor dem Ende der Liste.</summary>
    public event Action? NearEnd;
    /// <summary>Diese Einträge sind gerade zu sehen.</summary>
    public event Action<IReadOnlyList<T>>? RangeChanged;

    public int Count => _items.Count;

    // Maße. Plakate sind die Vorgabe.
    protected virtual double Smallest => Metrics.PosterWidth * 0.95;
    protected virtual int FewestColumns => 2;
    protected virtual double Gap => Metrics.Spacing;
    protected virtual double HeightFor(double width) => width * 1.5 + ItemCard.CaptionHeight;
    /// <summary>Platz, den eine Kachel beim Messen angeboten bekommt.</summary>
    protected virtual double SlotFor(double width) => RowHeight;

    /// <param name="make">Baut eine Kachel. Der zweite Wert sagt, als wievielte sie auftritt.</param>
    /// <param name="key">Woran sich ein unveränderter Titel erkennen lässt.</param>
    protected TileGrid(Func<T, int, Control> make, Func<T, object> key)
    {
        (_make, _key) = (make, key);
        EffectiveViewportChanged += (_, e) =>
        {
            _viewport = e.EffectiveViewport;
            Realize();
        };
    }

    public void SetItems(IReadOnlyList<T> items)
    {
        // Unveränderte Kacheln bleiben stehen, egal ob Titel dazukommen oder nur einzelne sich ändern.
        foreach (var index in _shown.Keys.Where(index => index >= items.Count || !Equals(_key(_items[index]), _key(items[index]))).ToList())
        {
            Children.Remove(_shown[index]);
            _shown.Remove(index);
        }
        _items = items;
        InvalidateMeasure();
        Realize();
    }

    private double RowHeight => HeightFor(_width) + Gap;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsFinite(available.Width) ? available.Width : 1000;
        _columns = Math.Max((int)((width + Gap) / (Smallest + Gap)), FewestColumns);
        _width = (width - (_columns - 1) * Gap) / _columns;
        foreach (var child in _shown.Values) child.Measure(new Size(_width, SlotFor(_width)));
        var rows = (_items.Count + _columns - 1) / _columns;
        return new Size(width, rows * RowHeight);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (index, child) in _shown)
            child.Arrange(new Rect(index % _columns * (_width + Gap), index / _columns * RowHeight, _width, RowHeight - Gap));
        return final;
    }

    private void Realize()
    {
        if (_width <= 0 || _viewport.Height <= 0) return;
        var first = Math.Max((int)(_viewport.Top / RowHeight) - 1, 0) * _columns;
        var last = Math.Min(((int)(_viewport.Bottom / RowHeight) + 2) * _columns, _items.Count) - 1;
        var isChanged = false;
        foreach (var index in _shown.Keys.Where(index => index < first || index > last).ToList())
        {
            Children.Remove(_shown[index]);
            _shown.Remove(index);
            isChanged = true;
        }
        for (var index = first; index <= last; index++)
        {
            if (_shown.ContainsKey(index)) continue;
            Children.Add(_shown[index] = _make(_items[index], index % _columns + (index - first) / _columns * 2));
            isChanged = true;
        }
        if (isChanged) InvalidateMeasure();
        // Schon vor dem Ende nachladen, dann merkt man beim Scrollen nichts davon.
        if (_items.Count > 0 && last >= _items.Count - 1 - 2 * _columns) NearEnd?.Invoke();
        if (isChanged) ReportRange();
    }

    protected void ReportRange()
    {
        if (RangeChanged is not null && _shown.Count > 0) RangeChanged([.. _shown.Keys.Where(index => index < _items.Count).Order().Select(index => _items[index])]);
    }
}

public sealed class FailureView : View
{
    private readonly (string Message, Action Retry) _failure;

    public FailureView(string message, Action retry) => _failure = (message, retry);

    protected override Control Build() => new MascotMessage(Theme.Spec.Words.Error, _failure.Message, new ThemedButton("Erneut versuchen", true, _failure.Retry));
}

/// <summary>Hinweis mit den Worten des Stils, wenn es nichts zu zeigen gibt.</summary>
public sealed class EmptyView(string? message = null, params Control[] actions) : View
{
    protected override Control Build() => new MascotMessage(Theme.Spec.Words.Empty, message, actions);
}
