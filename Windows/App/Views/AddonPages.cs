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

/// <summary>Überschrift und darunter eine Reihe aus einem Add-on.</summary>
internal sealed class AddonRowView : StackPanel
{
    public AddonRowView(JellyfinClient client, string title, IReadOnlyList<JellyfinItem> items, Action? more = null)
    {
        Spacing = 4;
        const double width = Metrics.PosterWidth;
        Children.Add(Ui.Row(14, new SectionTitle(title), more is null ? null : new SquishButton(Ui.Row(4, Ui.Text("Alle", 14, FontWeight.Bold), Ui.Icon(Symbols.ChevronRight, 18)), more)
            .Named($"Alle anzeigen: {title}", showsTip: false).Align(vertical: VerticalAlignment.Center)).Margin(Metrics.Edge, 0, Metrics.Edge, 0));
        Children.Add(new ScrollRow(new CardStrip(items.Count, new Size(width, ItemCard.HeightOf(ImageShape.Poster, width)),
            (index, order) => new ItemCard(client, items[index], ImageShape.Poster, width) { Order = order ?? 0, Enters = order is not null }), arrowOffset: ItemCard.CaptionHeight));
    }
}

/// <summary>Eine ganze Liste als Raster. Lädt beim Scrollen nach.</summary>
public sealed class AddonListPage : Page
{
    private readonly AddonShelf _shelf;
    private readonly PosterGrid _grid;
    private readonly Panel _state = new();
    private readonly List<JellyfinItem> _items;
    private ScrollViewer? _scroll;
    private bool _isLoading, _isFinished;
    private string? _failure;

    public override string Title => _shelf.Title;

    public AddonListPage(JellyfinClient client, AddonShelf shelf) : base(client)
    {
        (_shelf, _items) = (shelf, [.. shelf.Items]);
        _isFinished = shelf.Catalog?.Takes.Contains("skip") != true;
        _grid = new PosterGrid(client) { Margin = new Thickness(Metrics.Edge, 6) };
        _grid.SetItems([.. _items]);
        _grid.NearEnd += LoadMore;
    }

    protected override Control Build()
    {
        _scroll ??= Ui.Scroll(Ui.Column(20, _grid, _state).Margin(0, 0, 0, 40));
        (_scroll.Parent as Panel)?.Children.Remove(_scroll);
        ShowState();
        return Ui.Layers(_scroll);
    }

    private void ShowState()
    {
        _state.Children.Clear();
        if (_failure is not null) _state.Children.Add(new FailureView(_failure, LoadMore));
        else if (!_isFinished) _state.Children.Add(new BusyRing(36).Margin(0, 40, 0, 40));
    }

    private async void LoadMore()
    {
        if (_isLoading || _isFinished || _shelf is not { Addon: { } addon, Catalog: { } catalog }) return;
        (_isLoading, _failure) = (true, null);
        try
        {
            var known = _items.Select(item => item.Id).ToHashSet();
            var fresh = (await App.Addons.Titles(addon, catalog, _items.Count)).Where(item => known.Add(item.Id)).ToList();
            // Manche Add-ons beachten die Stelle nicht und schicken immer wieder den Anfang.
            _isFinished = fresh.Count == 0;
            _items.AddRange(fresh);
            _grid.SetItems([.. _items]);
        }
        catch (AddonException error) { _failure = error.Message; }
        _isLoading = false;
        ShowState();
    }
}

/// <summary>Alle Add-ons, und das Feld für ein neues.</summary>
public sealed class AddonsPage(JellyfinClient client) : Page(client)
{
    private readonly TextBox _address = new TextBox { PlaceholderText = "https://…/manifest.json", MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center }.Named("Adresse des Add-ons", showsTip: false);
    private string? _problem, _done;
    private bool _isLoading, _isPrepared;

    public override string Title => "Add-ons und Plugins";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Addons.Changed += Refresh;
        if (_isPrepared) return;
        _isPrepared = true;
        _address.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Add(_address.Text);
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Addons.Changed -= Refresh;
    }

    private async void Add(string? address)
    {
        if (_isLoading || string.IsNullOrWhiteSpace(address)) return;
        (_isLoading, _problem, _done) = (true, null, null);
        Refresh();
        try
        {
            _done = $"„{await App.Addons.Add(address)}“ ist eingetragen.";
            _address.Text = "";
        }
        catch (AddonException error) { _problem = error.Message; }
        _isLoading = false;
        Refresh();
    }

    protected override Control Build()
    {
        (_address.Parent as Decorator)?.Child = null;
        var installed = App.Addons.Installed;
        var open = AddonCenter.Suggestions.Where(known => installed.All(addon => addon.Url != known.Url)).ToList();
        return Ui.Scroll(Form.Page(
            Form.Section("Hinzufügen", "Füge die Adresse eines Add-ons für Stremio oder eines Verzeichnisses mit Plugins für Nuvio ein. Sie endet auf „manifest.json“, auch „stremio://“ und Seiten bei GitHub gehen. "
                + "Was sie liefern, bestimmt, wer sie anbietet. Nimm nur welche, denen du vertraust.",
                new Border { Child = _address },
                _problem is null ? null : Form.Message(Symbols.Warning, _problem),
                _done is null ? null : Form.Message(Symbols.CheckCircle, _done),
                new ThemedButton(_isLoading ? "Wird geprüft …" : "Hinzufügen", true, () => Add(_address.Text), Symbols.Plus) { IsEnabled = !_isLoading }.Margin(0, 8, 0, 10)),
            installed.Count == 0 ? null : Form.Section("Deine Add-ons", "Weiter oben heißt: Seine Listen und Quellen stehen zuerst.",
                installed.Select(addon => (Control?)new AddonLine(addon, () => Open(new AddonPage(Client, addon.Url))))),
            App.Addons.Repos.Count == 0 ? null : Form.Section("Deine Plugins", "Plugins sind kleine Skripte. Sie laufen abgeschottet auf diesem Gerät und suchen nur nach Quellen. An deine Anmeldung und deine Dateien kommen sie nicht.",
                App.Addons.Repos.Select(repo => (Control?)Form.Link(Symbols.Wand, repo.Name, () => Open(new PluginsPage(Client, repo.Url)), note: $"{repo.Plugins.Count(plugin => plugin.IsOn)} von {repo.Plugins.Count} eingeschaltet"))),
            open.Count == 0 ? null : Form.Section("Vorschläge", "Beide kommen vom Team hinter Stremio selbst. Quellen zum Abspielen bringen sie nicht mit.",
                open.Select(known => (Control?)Form.Link(Symbols.Plus, known.Name, () => Add(known.Url), note: known.About)))));
    }
}

/// <summary>Ein Add-on in der Liste, mit seinem Bild.</summary>
internal sealed class AddonLine(InstalledAddon addon, Action open) : View
{
    protected override Control Build()
    {
        var manifest = addon.Manifest;
        var logo = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Colors.Surface.Text.Brush(0.1),
            Child = manifest.Logo is { } picture ? new RemoteImage(picture, 120, showsFigure: false) : Ui.Icon(Symbols.Plus, 22).Center(),
        };
        return new SquishButton(Ui.Columns("Auto,*,Auto", 14, logo, Ui.Column(2, Ui.Text(manifest.Name, 15, FontWeight.Bold, lines: 1),
            Ui.Text(addon.IsOn ? manifest.Offers : "Ausgeschaltet", 12.5, FontWeight.SemiBold, 0.75, lines: 1)).Align(vertical: VerticalAlignment.Center), Ui.Icon(Symbols.ChevronRight, 20)).Margin(0, 6, 0, 6), open, 1)
            .Named(manifest.Name, showsTip: false);
    }
}

/// <summary>Ein einzelnes Add-on: an, aus, Reihenfolge, entfernen.</summary>
public sealed class AddonPage(JellyfinClient client, string url) : Page(client)
{
    private string? _message;

    public override string Title => "Add-on";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Addons.Changed += Refresh;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Addons.Changed -= Refresh;
    }

    private async void Renew(InstalledAddon addon)
    {
        _message = "Wird geprüft …";
        Refresh();
        try
        {
            await App.Addons.Add(addon.Url);
            _message = "Auf dem neuesten Stand";
        }
        catch (AddonException error) { _message = error.Message; }
        Refresh();
    }

    protected override Control Build()
    {
        var installed = App.Addons.Installed;
        var place = installed.ToList().FindIndex(other => other.Url == url);
        if (place < 0) return new EmptyView("Dieses Add-on ist nicht mehr eingetragen.");
        var addon = installed[place];
        var manifest = addon.Manifest;
        return Ui.Scroll(Form.Page(
            Form.Section(manifest.Name, manifest.About,
                Form.Value("Liefert", manifest.Offers), Form.Value("Kommt von", addon.Host), manifest.Version is null ? null : Form.Value("Version", manifest.Version)),
            Form.Section(null, null,
                Form.Toggle("Eingeschaltet", addon.IsOn, value => App.Addons.Update(addon with { IsOn = value })),
                manifest.Catalogs.Any(list => list.IsOpen) ? Form.Toggle("Listen auf der Startseite", addon.OnHome, value => App.Addons.Update(addon with { OnHome = value })) : null,
                place > 0 ? Form.Link(Symbols.ChevronUp, "Weiter nach oben", () => App.Addons.Move(addon, -1)) : null,
                place < installed.Count - 1 ? Form.Link(Symbols.ChevronDown, "Weiter nach unten", () => App.Addons.Move(addon, 1)) : null),
            Form.Section(null, manifest.CanConfigure ? "Nach dem Einstellen bekommst du auf der Seite eine neue Adresse. Trag sie als neues Add-on ein und entferne dieses." : null,
                manifest.CanConfigure ? Form.Link(Symbols.Sliders, "Im Browser einstellen", () => TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(addon.ConfigureUrl))) : null,
                Form.Link(Symbols.Retry, "Nach Änderungen suchen", () => Renew(addon), note: _message),
                Form.Link(Symbols.Close, "Entfernen", () => MainWindow.Of(this)?.Ask($"„{manifest.Name}“ entfernen?", "Seine Listen und Quellen verschwinden aus der App.", "Entfernen", () =>
                {
                    var shell = Shell.Of(this);
                    App.Addons.Remove(addon);
                    shell?.GoBack();
                }), isDestructive: true))));
    }
}

/// <summary>Ein Verzeichnis mit Plugins, jedes mit eigenem Schalter.</summary>
public sealed class PluginsPage(JellyfinClient client, string url) : Page(client)
{
    private string? _message;
    private ScrollViewer? _scroll;

    public override string Title => "Plugins";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Addons.Changed += Refresh;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Addons.Changed -= Refresh;
    }

    private async void Renew()
    {
        _message = "Wird geprüft …";
        Refresh();
        try
        {
            await App.Addons.Add(url);
            _message = "Auf dem neuesten Stand";
        }
        catch (AddonException error) { _message = error.Message; }
        Refresh();
    }

    protected override Control Build()
    {
        if (App.Addons.Repos.FirstOrDefault(other => other.Url == url) is not { } repo) return new EmptyView("Diese Plugins sind nicht mehr eingetragen.");
        void Set(Func<Plugin, bool> choose) => App.Addons.Update(repo with { Plugins = repo.Plugins.Select(plugin => plugin with { IsOn = choose(plugin) }).ToList() });
        var offset = _scroll?.Offset ?? default;
        var scroll = _scroll = Ui.Scroll(Form.Page(
            Form.Section(repo.Name, "Jedes eingeschaltete Plugin sucht beim Abspielen mit, höchstens 25 Sekunden lang. Weniger Plugins heißt schnellerer Start. Plugins brauchen die Nummer des Titels bei TMDB, die liefert zum Beispiel Cinemeta.",
                Form.Value("Kommt von", repo.Host),
                Form.Link(Symbols.Retry, "Nach Änderungen suchen", Renew, note: _message),
                repo.Plugins.Any(plugin => plugin.IsOn) ? Form.Link(Symbols.Close, "Alle ausschalten", () => Set(_ => false)) : Form.Link(Symbols.CheckCircle, "Alle einschalten", () => Set(_ => true))),
            Form.Section("Plugins", null, repo.Plugins.Select(plugin => (Control?)Ui.Column(0,
                Form.Toggle(plugin.Name, plugin.IsOn, value => Set(other => other.Id == plugin.Id ? value : other.IsOn)),
                string.Join(" · ", new[] { string.Join(", ", plugin.Languages.Select(language => language.ToUpperInvariant())), plugin.About, App.Addons.Report(plugin) }.Where(text => !string.IsNullOrEmpty(text))) is { Length: > 0 } note
                    ? Ui.Text(note, 12.5, FontWeight.SemiBold, 0.7, lines: 3).Margin(0, 0, 70, 8) : null))),
            Form.Section(null, null, Form.Link(Symbols.Close, "Entfernen", () => MainWindow.Of(this)?.Ask($"„{repo.Name}“ entfernen?", "Alle Plugins daraus verschwinden aus der App.", "Entfernen", () =>
            {
                var shell = Shell.Of(this);
                App.Addons.Remove(repo);
                shell?.GoBack();
            }), isDestructive: true))));
        // Ein Schalter baut die Seite neu, sie soll dabei nicht nach oben springen.
        scroll.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => scroll.Offset = offset, Avalonia.Threading.DispatcherPriority.Loaded);
        return scroll;
    }
}
