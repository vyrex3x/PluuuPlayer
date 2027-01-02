using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Views;

/// <summary>Reihen untereinander. Beim Auffrischen bleiben unveränderte Reihen stehen, damit nichts springt.</summary>
internal sealed class ShelfList(JellyfinClient client)
{
    private readonly Dictionary<string, (Shelf Shelf, ItemRow Row)> _rows = [];

    public IEnumerable<Control> Rows(IEnumerable<Shelf> shelves)
    {
        List<Control> result = [];
        foreach (var shelf in shelves)
        {
            if (!_rows.TryGetValue(shelf.Id, out var known) || !IsSame(known.Shelf, shelf))
                _rows[shelf.Id] = known = (shelf, new ItemRow(client, shelf.Title, shelf.Items, shelf.IsWide ? ImageShape.Landscape : ImageShape.Poster));
            result.Add(known.Row);
        }
        return result;
    }

    private static bool IsSame(Shelf left, Shelf right) => left.Kind == right.Kind && left.Name == right.Name
        && left.Items.Select(Key).SequenceEqual(right.Items.Select(Key));

    private static (string, double?, bool?, bool?) Key(JellyfinItem item) => (item.Id, item.UserData?.PlayedPercentage, item.UserData?.Played, item.UserData?.IsFavorite);
}

public sealed class HomePage(JellyfinClient client) : Page(client)
{
    private readonly ShelfList _shelves = new(client);
    private readonly StackPanel _list = new() { Spacing = 26, Margin = new Thickness(0, 6, 0, 40) };
    private readonly CategoryTiles _tiles = new();
    private ScrollViewer? _scroll;
    private List<Shelf>? _rows;
    private bool _isComplete;
    private string? _failure;
    private int? _version;

    public override string Title => "Start";
    private string CacheKey => Client.CacheKey("start");

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.LibraryChanged += Update;
        App.Resume.Changed += ShowResume;
        App.Catalog.Changed += ShowCatalog;
        _ = App.Catalog.Load();
        App.Addons.Changed += ShowCatalog;
        _ = App.Addons.Load();
        Update();
        _ = App.Resume.Open(Client);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.LibraryChanged -= Update;
        App.Resume.Changed -= ShowResume;
        App.Catalog.Changed -= ShowCatalog;
        App.Addons.Changed -= ShowCatalog;
    }

    private readonly Dictionary<string, (List<CatalogItem> Items, Control Row)> _catalog = [];
    private Shelf? _favorites;
    private int? _favoritesVersion;

    private void ShowCatalog()
    {
        LoadFavorites();
        if (_rows is null) return;
        if (_rows.Count == 0) Refresh();
        else Fill();
    }

    /// <summary>Reihen aus dem Katalog. Steht eine davon schon als Mediathek auf dem Server, reicht die.</summary>
    private IEnumerable<Control> CatalogRows()
    {
        if (!App.Catalog.IsOn) yield break;
        var known = (_rows ?? []).Select(shelf => TitleText.Plain(shelf.Name)).ToHashSet();
        foreach (var shelf in App.Catalog.Shelves.Where(shelf => !known.Any(name => name.EndsWith(TitleText.Plain(shelf.Title), StringComparison.Ordinal))))
        {
            // Unveränderte Reihen bleiben stehen, damit nichts springt.
            if (!_catalog.TryGetValue(shelf.Id, out var row) || !ReferenceEquals(row.Items, shelf.Items))
                _catalog[shelf.Id] = row = (shelf.Items, new CatalogRowView(Client, shelf.Title, shelf.Items, () => Open(new CatalogListPage(Client, shelf.Title, page => App.Catalog.Row(shelf.Id, page)))));
            yield return row.Row;
        }
    }

    private readonly Dictionary<string, (string Key, Control Row)> _addons = [];

    private IEnumerable<Control> AddonRows()
    {
        foreach (var shelf in App.Addons.Rows)
        {
            var key = string.Join(' ', shelf.Items.Select(item => $"{item.Id}{item.UserData?.PlaybackPositionTicks}{item.UserData?.Played}{item.UserData?.IsFavorite}"));
            if (!_addons.TryGetValue(shelf.Id, out var row) || row.Key != key)
                _addons[shelf.Id] = row = (key, new AddonRowView(Client, shelf.Title, shelf.Items, shelf.Catalog is null ? null : () => Open(new AddonListPage(Client, shelf))));
            yield return row.Row;
        }
    }

    /// <summary>Nur mit „Entdecken“ steht hier auch, was ein Herz hat.</summary>
    private async void LoadFavorites()
    {
        if (!App.Catalog.IsOn || _favoritesVersion == App.LibraryVersion) return;
        _favoritesVersion = App.LibraryVersion;
        try
        {
            var filter = new TitleFilter(OnlyFavorites: true);
            var found = await Task.WhenAll(Client.Titles(new TitleQuery(["Movie"], Filter: filter), limit: 40), Client.Titles(new TitleQuery(["Series"], Filter: filter), limit: 40));
            _favorites = found.Sum(items => items.Count) == 0 ? null : new Shelf("favoriten", ShelfKind.Named, [.. found.SelectMany(items => items)], "Favoriten");
        }
        catch (Exception error) when (error is JellyfinException or HttpRequestException or OperationCanceledException) { return; }
        if (_rows is not null) Fill();
    }

    private void Update()
    {
        if (_version == App.LibraryVersion) return;
        var isFirst = _version is null;
        _version = App.LibraryVersion;
        Load();
        LoadFavorites();
        if (isFirst) return;
        _ = App.Addons.Load();
        RefreshResume();
    }

    /// <summary>Nach dem Schauen kennt der Dienst die neue Stelle, sobald er die letzte Meldung hat.</summary>
    private async void RefreshResume()
    {
        await App.Trackers.Reported;
        await App.Resume.Open(Client, isForced: true);
    }

    private void ShowResume()
    {
        if (_rows is null) return;
        if (_rows.Count == 0) Refresh();
        else Fill();
    }

    /// <summary>Oben die Reihe der Dienste. Was dort steht, muss darunter nicht noch einmal stehen.</summary>
    private IEnumerable<Shelf> Arranged()
    {
        var own = App.Resume.Shelf;
        if (own is not null) yield return own;
        var known = own?.Items.Select(item => item.Id).ToHashSet() ?? [];
        foreach (var shelf in _rows ?? [])
        {
            if (shelf.Kind != ShelfKind.Resume) yield return shelf;
            else if (shelf.Items.Where(item => !known.Contains(item.Id)).Select(App.Resume.Apply).ToList() is { Count: > 0 } rest) yield return shelf with { Items = rest };
        }
    }

    protected override Control Build()
    {
        // Die Reihen behalten ihren Platz, auch wenn sich das Design ändert.
        _scroll ??= Ui.Scroll(_list);
        (_scroll.Parent as Panel)?.Children.Remove(_scroll);
        Fill();
        return Ui.Layers(_scroll,
            _rows is null && _failure is not null ? new FailureView(_failure, Load) : _rows is null ? new BusyMascot()
            : _isComplete && _rows.Count == 0 && App.Resume.Shelf is null && !App.Addons.Rows.Any() && (!App.Catalog.IsOn || App.Catalog.Shelves.Count == 0) ? new EmptyView("Auf dem Server gibt es noch keine Filme oder Serien.") : null);
    }

    private void Fill()
    {
        _list.Children.Clear();
        _list.Children.Add(_tiles);
        _list.Children.AddRange(_shelves.Rows(Arranged().Concat(App.Catalog.IsOn && _favorites is { } favorites ? [favorites] : [])));
        _list.Children.AddRange(CatalogRows());
        _list.Children.AddRange(AddonRows());
        if (_rows is not null && !_isComplete) _list.Children.Add(new BusyRing());
    }

    private void Show(List<Shelf> rows, bool isComplete)
    {
        var needsBuild = _rows is null || _rows.Count == 0 || rows.Count == 0;
        (_rows, _isComplete) = (rows, isComplete);
        if (needsBuild) Refresh();
        else Fill();
    }

    private int _loads;

    private async void Load()
    {
        // Lädt die Seite noch einmal, bevor die erste Antwort da ist, darf die ältere die neuere nicht überschreiben.
        var load = ++_loads;
        _failure = null;
        // Die Seite vom letzten Mal steht sofort da. Im Hintergrund holt die App den neuen Stand.
        if (_rows is null && await DiskCache.Load<List<Shelf>>(CacheKey) is { Count: > 0 } saved && _rows is null) Show(saved, true);
        try
        {
            var (resume, nextUp) = (Client.ResumeItems(), Client.NextUp());
            var libraries = (await Client.Libraries()).Where(library => library.IsVideoLibrary).ToList();
            var top = new[]
            {
                new Shelf("resume", ShelfKind.Resume, await resume, IsWide: true), new Shelf("nextUp", ShelfKind.NextUp, await nextUp, IsWide: true),
            }.Where(shelf => shelf.Items.Count > 0).ToList();

            // Beim ersten Öffnen erscheint jede Reihe, sobald sie da ist. Beim Auffrischen bleibt die alte Seite stehen, bis alles geladen ist.
            if (load != _loads) return;
            var isFirst = _rows is null;
            if (isFirst) Show(top, false);
            var loaded = new Shelf?[libraries.Count];
            List<Shelf> Current() => [.. top, .. loaded.OfType<Shelf>()];
            await Task.WhenAll(libraries.Select(async (library, index) =>
            {
                if (await Row(library) is not { Items.Count: > 0 } row) return;
                loaded[index] = row;
                if (isFirst && load == _loads) Show(Current(), false);
            }));
            if (load != _loads) return;
            Show(Current(), true);
            DiskCache.Save(CacheKey, Current());
        }
        catch (Exception error)
        {
            if (_rows is not null || load != _loads) return;
            _failure = Formats.ErrorText(error);
            Refresh();
        }
    }

    /// <summary>Mediatheken aus Plugins kennen oft kein „Neu hinzugefügt". Dann zeigt die Reihe ihre ersten Titel.</summary>
    private async Task<Shelf?> Row(JellyfinItem library)
    {
        try
        {
            if (await Client.Latest(library.Id) is { Count: > 0 } latest) return new Shelf(library.Id, ShelfKind.Latest, latest, library.Title);
        }
        catch (JellyfinException) { }
        try { return new Shelf(library.Id, ShelfKind.Named, (await Client.Titles(library, limit: 20)).Items, library.Title); }
        catch (JellyfinException) { return null; }
    }
}

/// <summary>Vier Kategorien als große Knöpfe auf der Startseite.</summary>
internal sealed class CategoryTiles : View
{
    protected override Control Build()
    {
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1, ColumnSpacing = 14 };
        foreach (var category in Categories.All.Where(category => category != Category.Favorites))
        {
            var box = new Border
            {
                Background = Colors.Surface.Brush, Height = 84,
                Child = Ui.Column(6, Ui.Icon(category.Symbol(), 30, Colors.Accent.Brush), Ui.Text(category.Title(), 14, FontWeight.ExtraBold, lines: 1).Align(HorizontalAlignment.Center)).Center(),
            };
            TextElement.SetForeground(box, Colors.Surface.Text.Brush());
            grid.Children.Add(new SquishButton(new ThemedFrame(box), () => Shell.Of(this)?.Open(category), lifts: true).Named(category.Title(), showsTip: false).Entering(grid.Children.Count));
        }
        return grid.Margin(Metrics.Edge, 4, Metrics.Edge, 4);
    }
}
