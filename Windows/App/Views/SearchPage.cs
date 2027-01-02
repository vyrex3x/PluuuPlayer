using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Views;

/// <summary>Suche in drei Stufen: ohne Eingabe Ideen, beim Tippen Vorschläge, nach der Eingabetaste alle Treffer.</summary>
public sealed class SearchPage(JellyfinClient client) : Page(client)
{
    private readonly TextBox _field = new()
    {
        PlaceholderText = "Filme, Serien, Schauspieler, Genres", FontSize = 18, MinHeight = 50, VerticalContentAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 8),
    };

    private readonly Decorator _results = new();
    private List<JellyfinItem> _hits = [];
    /// <summary>Eingabe, zu der die Treffer gehören.</summary>
    private string _finished = "";
    private bool _showsAll;
    private List<JellyfinItem> _ideas = [];
    private List<JellyfinPerson> _people = [];
    /// <summary>Ähnlicher Titel, falls es zur Eingabe nichts gibt.</summary>
    private string? _correction;
    private string? _failure;
    private int _run;
    // Treffer aus dem Katalog, nur mit „Erweiterte Suche & Entdecken“
    private JellyfinKit.CatalogPage? _global;
    private string? _globalFailure;
    private string _globalFor = "";
    // Treffer aus Add-ons, nur wenn welche eingetragen sind
    private List<JellyfinItem> _added = [];
    private string _addedFor = "";
    private CancellationTokenSource _typing = new();
    private bool _isPrepared;

    public override string Title => "Suche";
    private string Query => (_field.Text ?? "").Trim();

    public void FocusField() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        _field.Focus();
        _field.SelectAll();
    }, Avalonia.Threading.DispatcherPriority.Loaded);

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_isPrepared) return;
        _isPrepared = true;
        FocusField();
        _field.Named("Suche nach", showsTip: false);
        _field.TextChanged += (_, _) =>
        {
            _showsAll = false;
            Search();
        };
        _field.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            ShowAll();
        };
        await App.Titles.Open(Client);
        Show();
        _ideas = await LoadIdeas();
        Show();
    }

    /// <summary>Manche Server haben noch keine persönlichen Vorschläge. Dann zeigt die App die am besten bewerteten Titel.</summary>
    private async Task<List<JellyfinItem>> LoadIdeas()
    {
        try
        {
            if (await Client.Suggestions() is { Count: > 0 } found) return found;
            return await Client.Titles(new TitleQuery(["Movie", "Series"], Sort: TitleSort.Rating), limit: 12);
        }
        catch (JellyfinException) { return []; }
    }

    protected override Control Build()
    {
        (_field.Parent as Panel)?.Children.Remove(_field);
        (_results.Parent as ScrollViewer)?.Content = null;
        var box = Ui.Layers(new Border { Background = Colors.Surface.Brush, CornerRadius = new CornerRadius(14) }, _field);
        TextElement.SetForeground(box, Colors.Surface.Text.Brush());
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        (_scopes.Parent as Panel)?.Children.Remove(_scopes);
        _scopes.Child = Scopes();
        _scopes.Margin = new Thickness(Metrics.Edge, 0, Metrics.Edge, 12);
        Grid.SetRow(_scopes, 1);
        layout.Children.Add(_scopes);
        layout.Children.Add(box.Within(720).Margin(Metrics.Edge, 4, Metrics.Edge, 12));
        var scroll = Ui.Scroll(_results);
        Grid.SetRow(scroll, 2);
        layout.Children.Add(scroll);
        Show();
        return layout;
    }

    private void Show()
    {
        if (!IsShown) return;
        var query = Query;
        var shown = Shown();
        _results.Child = query.Length == 0 ? Ui.Column(24, Recent(), Genres(App.Titles.Genres, "Stöbern"), Ideas()).Margin(0, 8, 0, 40)
            : _failure is not null && _hits.Count == 0 ? new FailureView(_failure, Search)
            : _finished == query && shown.Count == 0 && (!App.Catalog.IsOn || _globalFor == query && _globalFailure is null && Global().Count == 0) && (App.Addons.IsEmpty || _addedFor == query && Added().Count == 0) && (_people.Count == 0 || App.SearchScope is not null) ? new EmptyView(App.SearchScope is { } scope ? $"Zu „{query}“ gibt es unter „{scope.Title()}“ nichts." : $"Zu „{query}“ gibt es auf dem Server nichts.",
                [
                    .. App.SearchScope is not null && _hits.Count > 0 ? new[] { new ThemedButton("Überall suchen", true, () => { App.SearchScope = null; ScopeChanged(); }) } : [],
                    .. _correction is { } title ? new[] { new ThemedButton($"Meintest du „{title}“?", true, () => Use(title)) } : [],
                    .. App.Wishes.IsConnected ? new[] { new ThemedButton($"„{query}“ wünschen", _correction is null, () => Open(new WishListPage(Client, query)), Symbols.Plus) } : [],
                ])
            : _showsAll ? Ui.Column(24, Posters(shown), GlobalRow(query), AddonRow(query)).Margin(0, 8, 0, 40) : Suggestions(query, shown);
    }

    /// <summary>Was der Katalog kennt und nicht schon als Treffer aus der Bibliothek dasteht.</summary>
    private List<CatalogItem> Global()
    {
        if (!App.Catalog.IsOn || _global is null) return [];
        var ids = _hits.Select(item => item.Id).ToHashSet();
        var numbers = _hits.Select(item => $"{(item.Kind == ItemKind.Movie ? "movie" : "tv")}-{item.ProviderIds?.GetValueOrDefault("Tmdb")}").ToHashSet();
        // Serien bleiben auch dann stehen, wenn Jellyfin sie kennt: Dort gibt es oft nur einzelne Folgen, hier alle.
        return _global.Items.Where(item => (!item.IsMovie || (item.ItemId is null || !ids.Contains(item.ItemId)) && !numbers.Contains(item.Key)) && App.SearchScope switch
        {
            Category.Movies => item.IsMovie && !item.IsAnime, Category.Series => !item.IsMovie && !item.IsAnime, Category.Anime => item.IsAnime, _ => true,
        }).ToList();
    }

    private async void SearchGlobally(string query, CancellationToken cancel)
    {
        if (!App.Catalog.IsOn) return;
        try
        {
            var found = await App.Catalog.Search(query, 1, cancel);
            if (cancel.IsCancellationRequested) return;
            (_global, _globalFailure, _globalFor) = (found, null, query);
        }
        catch (OperationCanceledException) { return; }
        catch (CatalogException error)
        {
            if (cancel.IsCancellationRequested) return;
            (_global, _globalFailure, _globalFor) = (null, error.Message, query);
        }
        Show();
    }

    private async void SearchAddons(string query, int run)
    {
        if (App.Addons.IsEmpty) return;
        var found = await App.Addons.Search(query);
        if (run != _run) return;
        (_added, _addedFor) = (found, query);
        Show();
    }

    private List<JellyfinItem> Added() => _added.Where(item => App.SearchScope switch
    {
        Category.Movies => item.Kind == ItemKind.Movie && !item.IsAnime, Category.Series => item.Kind == ItemKind.Series && !item.IsAnime, Category.Anime => item.IsAnime, _ => true,
    }).ToList();

    private Control? AddonRow(string query)
    {
        if (App.Addons.IsEmpty) return null;
        if (_addedFor != query) return App.Catalog.IsOn && _globalFor != query ? null : new BusyRing().Margin(0, 10, 0, 0);
        return Added() is { Count: > 0 } items ? new AddonRowView(Client, "Aus deinen Add-ons", items) : null;
    }

    private Control? GlobalRow(string query)
    {
        if (!App.Catalog.IsOn) return null;
        if (_globalFor != query) return new BusyRing().Margin(0, 10, 0, 0);
        if (_globalFailure is { } failure) return Ui.Label(Symbols.Info, failure).Margin(Metrics.Edge, 0, Metrics.Edge, 0);
        var items = Global();
        return items.Count == 0 ? null : new CatalogRowView(Client, "Weltweit gefunden", items, _global!.HasMore || items.Count > 12 ? () => Open(new CatalogListPage(Client, $"„{query}“", page => App.Catalog.Search(query, page))) : null, _global!.Episode);
    }

    /// <summary>Treffer im gewählten Bereich.</summary>
    private List<JellyfinItem> Shown()
    {
        if (App.SearchScope is not { } scope) return _hits;
        var anime = _hits.Concat(App.Titles.Items).Where(item => item.IsAnime).Select(item => item.Id).ToHashSet();
        return _hits.Where(item => scope.Includes(item, anime)).ToList();
    }

    public void ScopeChanged()
    {
        _scopes.Child = Scopes();
        Show();
    }

    private readonly Decorator _scopes = new();

    private Control Scopes() => Ui.Flow(10, new Category?[] { null, Category.Movies, Category.Series, Category.Anime }.Select(scope => new ThemedButton(scope?.Title() ?? "Alles", App.SearchScope == scope, () =>
    {
        App.SearchScope = scope;
        ScopeChanged();
    }).Named($"In {scope?.Title() ?? "allem"} suchen", showsTip: false)));

    private void Use(string term)
    {
        _field.Text = term;
        _field.CaretIndex = term.Length;
        _field.Focus();
    }

    // Ohne Eingabe

    private Control? Recent() => App.Searches.Terms.Count == 0 ? null : Ui.Column(14,
        Ui.Row(20, new SectionTitle(Theme.Spec.Words.Recent), new SquishButton(Ui.Text("Löschen", 14, FontWeight.Bold), () =>
        {
            App.Searches.Clear();
            Show();
        }).Align(vertical: VerticalAlignment.Center)),
        Ui.Flow(10, App.Searches.Terms.Select(term => new ThemedButton(term, false, () => Use(term), Symbols.History)))).Margin(Metrics.Edge, 0, Metrics.Edge, 0);

    private Control? Genres(IReadOnlyList<string> genres, string title) => genres.Count == 0 ? null : Ui.Column(4,
        new SectionTitle(title).Margin(Metrics.Edge, 0, Metrics.Edge, 0),
        new ScrollRow(genres.Select(genre => new ThemedButton(genre, false, () => Open(new GenrePage(Client, genre)))), 10));

    private Control? Ideas() => _ideas.Count == 0 ? null : Ui.Column(14, new SectionTitle(Theme.Spec.Words.Ideas).Margin(Metrics.Edge, 0, Metrics.Edge, 0), Posters(_ideas));

    private PosterGrid Posters(IReadOnlyList<JellyfinItem> items)
    {
        var grid = new PosterGrid(Client) { Margin = new Thickness(Metrics.Edge, 0) };
        grid.SetItems(items);
        return grid;
    }

    // Vorschläge beim Tippen

    private Control Suggestions(string query, List<JellyfinItem> shown)
    {
        Control? list = null;
        if (shown.Count > 0)
        {
            var rows = Ui.Column(0);
            foreach (var item in shown.Take(7))
            {
                rows.Children.Add(new SquishButton(new SuggestionRow(Client, item, query), () =>
                {
                    App.Searches.Add(item.SeriesName ?? item.Title);
                    Open(item);
                }, 1).Named(item.Title, showsTip: false));
                rows.Children.Add(new Border { Height = 1, Background = Theme.Outline.Brush(0.3) });
            }
            rows.Children.Add(new SquishButton(Ui.Label(Symbols.Search, $"Alle Treffer für „{query}“", 15, FontWeight.ExtraBold).Align(HorizontalAlignment.Center).Margin(0, 12, 0, 2), ShowAll, 1));
            list = new ThemedPanel(rows).Within(720).Margin(Metrics.Edge, 0, Metrics.Edge, 0);
        }
        else if (_finished != query && _failure is null && !App.Catalog.IsOn && App.Addons.IsEmpty) list = new BusyRing().Margin(0, 40, 0, 0);
        var folded = SearchRanking.Matches(App.Titles.Genres.Select(genre => new JellyfinItem { Id = genre, Name = genre }), query, 12);
        var wish = _finished == query && App.Wishes.IsConnected
            ? new ThemedButton($"Nicht dabei? „{query}“ wünschen", false, () => Open(new WishListPage(Client, query)), Symbols.Plus).Margin(Metrics.Edge, 0, Metrics.Edge, 0) : null;
        return Ui.Column(24, list, GlobalRow(query), AddonRow(query), wish, Genres(folded.Select(genre => genre.Title).ToList(), "Genres"), _people.Count == 0 || App.SearchScope is not null ? null : new CastRow(Client, _people, "Personen"))
            .Margin(0, 8, 0, 40);
    }

    private void ShowAll()
    {
        if (Query.Length == 0) return;
        App.Searches.Add(Query);
        _showsAll = true;
        Show();
    }

    private async void Search()
    {
        var run = ++_run;
        var query = Query;
        _failure = null;
        _typing.Cancel();
        _typing = new CancellationTokenSource();
        if (query.Length == 0)
        {
            (_hits, _people, _finished) = ([], [], "");
            Show();
            return;
        }
        // Die eigene Titelliste antwortet sofort, der Server ergänzt danach Folgen und Neues.
        var known = await App.Titles.Matches(query);
        if (run != _run) return;
        // Kennt die Liste nichts Passendes, bleiben die alten Treffer stehen, bis der Server antwortet.
        if (known.Count > 0 || !query.StartsWith(_finished, StringComparison.CurrentCultureIgnoreCase)) _hits = known;
        Show();
        // Den Server erst fragen, wenn kurz nichts mehr getippt wurde.
        await Task.Delay(250);
        if (run != _run) return;
        SearchGlobally(query, _typing.Token);
        SearchAddons(query, run);
        var people = Client.People(query);
        var lists = Task.WhenAll(Lists("BoxSet"), Lists("Playlist"));
        async Task<List<JellyfinItem>> Lists(string type)
        {
            try { return await Client.Lists(type, query, 12); }
            catch (Exception) { return []; }
        }
        try
        {
            var titles = await Client.Find(query);
            var hits = SearchRanking.Ranked([.. titles, .. known, .. (await lists).SelectMany(list => list)], query);
            var correction = hits.Count == 0 ? await App.Titles.Correction(query) : null;
            List<JellyfinPerson> found = [];
            try { found = await people; }
            catch (JellyfinException) { }
            if (run != _run) return;
            (_hits, _people, _correction, _finished) = (hits, found, correction, query);
        }
        catch (Exception error)
        {
            if (run != _run) return;
            _failure = Formats.ErrorText(error);
        }
        Show();
    }

    private sealed class SuggestionRow(JellyfinClient client, JellyfinItem item, string query) : View
    {
        protected override Control Build()
        {
            var kind = item.Kind switch
            {
                ItemKind.Series => "Serie", ItemKind.Episode => string.Join(" · ", new[] { item.SeriesName, item.EpisodeLabel }.OfType<string>()),
                ItemKind.Collection => item.IsPlaylist ? "Playlist" : "Sammlung", _ => "Film",
            };
            var details = string.Join(" · ", new[] { kind, item.ProductionYear?.ToString() }.OfType<string>());
            var poster = new Border
            {
                Width = 46, Height = 66, CornerRadius = new CornerRadius(7), ClipToBounds = true, BorderBrush = Theme.Outline.Brush(), BorderThickness = new Thickness(2),
                Child = new RemoteImage(client.ImageUrl(item, ImageShape.Poster, 400), 400),
            };
            return Ui.Columns("Auto,*,Auto", 16, poster,
                Ui.Column(3, Highlighted(), Ui.Text(details, 13, FontWeight.SemiBold, 0.75, lines: 1)).Align(vertical: VerticalAlignment.Center),
                Ui.Icon(Symbols.ChevronRight, 22)).Margin(0, 8, 0, 8);
        }

        /// <summary>Markiert die getippten Buchstaben wie mit einem Textmarker.</summary>
        private TextBlock Highlighted()
        {
            var text = Ui.Text(null, 16.5, FontWeight.ExtraBold, lines: 2);
            var start = System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                item.Title, query, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace);
            if (start < 0 || start + query.Length > item.Title.Length)
            {
                text.Text = item.Title;
                return text;
            }
            text.Inlines =
            [
                new Run(item.Title[..start]),
                new Run(item.Title.Substring(start, query.Length)) { Background = Colors.Accent.Brush, Foreground = Colors.Accent.Text.Brush() },
                new Run(item.Title[(start + query.Length)..]),
            ];
            return text;
        }
    }
}
