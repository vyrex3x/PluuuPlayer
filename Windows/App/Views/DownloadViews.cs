using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Views;

/// <summary>Alles, was auf dem PC liegt oder gerade geladen wird.</summary>
public sealed class DownloadsPage(JellyfinClient client) : Page(client)
{
    private Vector _offset;

    public override string Title => "Downloads";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        App.Downloads.Changed += Refresh;
        Refresh();
        _ = App.Downloads.SyncPositions();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        App.Downloads.Changed -= Refresh;
    }

    protected override Control Build()
    {
        var all = App.Downloads.All;
        if (all.Count == 0)
            return new MascotMessage("Noch nichts geladen", "Klicke bei einem Film oder einer Folge auf den Pfeil nach unten. Danach kannst du sie hier auch ohne Internet schauen.");
        List<Control?> rows = [new ThemedPanel(Ui.Columns("Auto,*,Auto", 12, Ui.Icon(Symbols.Drive),
            Ui.Text($"{Formats.FileSize(App.Downloads.UsedBytes)} belegt · {Formats.FileSize(App.Downloads.FreeBytes)} frei", 15, FontWeight.Bold),
            new SquishButton(Ui.Text("Ordner öffnen", 14, FontWeight.Bold), OpenFolder)))];
        foreach (var (title, items) in Groups(all))
        {
            rows.Add(new SectionTitle(title).Margin(0, 10, 0, 0));
            rows.AddRange(items.Select(download => new DownloadRow(Client, download)));
        }
        var scroll = Ui.Scroll(Ui.Column(16, rows).Within(1000).Margin(Metrics.Edge, 8, Metrics.Edge, 40));
        var offset = _offset;
        scroll.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            scroll.Offset = offset;
            scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        return scroll;
    }

    private void OpenFolder()
    {
        if (TopLevel.GetTopLevel(this) is { } window) window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Folders.Create(App.Settings.Downloads)));
    }

    /// <summary>Erst was noch lädt, dann Filme, dann jede Serie für sich.</summary>
    private static IEnumerable<(string Title, List<Download> Items)> Groups(List<Download> all)
    {
        var open = all.Where(download => download.State != DownloadState.Finished).ToList();
        if (open.Count > 0) yield return ("Wird geladen", open);
        var done = all.Where(download => download.State == DownloadState.Finished).ToList();
        var movies = done.Where(download => download.Item.Kind != ItemKind.Episode).OrderByDescending(download => download.AddedAt).ToList();
        if (movies.Count > 0) yield return ("Filme", movies);
        foreach (var series in done.Where(download => download.Item.Kind == ItemKind.Episode).GroupBy(download => download.Item.SeriesName ?? "Serie").OrderBy(group => group.Key))
            yield return (series.Key, series.OrderBy(download => download.Item.ParentIndexNumber).ThenBy(download => download.Item.IndexNumber).ToList());
    }
}

internal sealed class DownloadRow(JellyfinClient client, Download download) : View
{
    private TextBlock? _status;
    private Decorator? _bar;
    private Download _download = download;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AppModel.Shared.Downloads.Progressed += Progressed;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AppModel.Shared.Downloads.Progressed -= Progressed;
    }

    private void Progressed(Download now)
    {
        if (now.Id != _download.Id) return;
        _download = now;
        if (_status is not null) _status.Text = Status;
        if (_bar is not null) _bar.Child = new ProgressLine(now.Progress, 6);
    }

    private string Title
    {
        get
        {
            var item = _download.Item;
            if (item.Kind != ItemKind.Episode) return item.Title;
            // Fertige Folgen stehen schon unter dem Namen ihrer Serie.
            var name = string.Join(" · ", new[] { item.EpisodeLabel, item.Title }.OfType<string>());
            return _download.State == DownloadState.Finished || item.SeriesName is null ? name : $"{item.SeriesName}\n{name}";
        }
    }

    private string Status => _download.State switch
    {
        DownloadState.Waiting => "Wird vorbereitet …",
        DownloadState.Loading => _download.Expected > 0
            ? $"{(int)(_download.Progress * 100)} % von {Formats.FileSize(_download.Expected)}" : Formats.FileSize(_download.Received),
        DownloadState.Paused => $"Angehalten bei {(int)(_download.Progress * 100)} %",
        DownloadState.Failed => _download.Message ?? "Fehlgeschlagen",
        _ => string.Join(" · ", new[] { Formats.FileSize(_download.Expected), _download.SourceName }.OfType<string>()),
    };

    protected override Control Build()
    {
        var isDone = _download.State == DownloadState.Finished;
        var picture = new Border
        {
            Width = 148, Height = 83, CornerRadius = new CornerRadius(8), ClipToBounds = true,
            Child = Ui.Layers(new RemoteImage(AppModel.Shared.Downloads.Image(_download.Id, true) ?? client.ImageUrl(_download.Item, ImageShape.Landscape, 640), 640), isDone ? new PlayBadge() : null),
        };
        _status = Ui.Text(Status, 13, FontWeight.SemiBold, 0.75, lines: 3);
        _bar = _download.State is DownloadState.Loading or DownloadState.Paused ? new Decorator { Child = new ProgressLine(_download.Progress, 6), Margin = new Thickness(0, 4, 0, 0) } : null;
        var play = new SquishButton(Ui.Columns("Auto,*", 16, picture,
            Ui.Column(4, Ui.Text(Title, 16, FontWeight.ExtraBold, lines: 2), _status, _bar).Align(vertical: VerticalAlignment.Center)),
            () => AppModel.Shared.Play(_download.Item), 1) { IsEnabled = isDone }.Named(Title, showsTip: false);

        var center = AppModel.Shared.Downloads;
        Control Tool(string symbol, string name, Action action) => new SquishButton(Ui.Icon(symbol, 26).Center().Margin(7, 7, 7, 7), action).Named(name);
        var tools = Ui.Row(2,
            _download.State switch
            {
                DownloadState.Loading => Tool(Symbols.PauseCircle, "Anhalten", () => center.Pause(_download.Id)),
                DownloadState.Paused => Tool(Symbols.PlayCircle, "Fortsetzen", () => center.Resume(_download.Id)),
                DownloadState.Failed => Tool(Symbols.Retry, "Noch mal versuchen", () => center.Resume(_download.Id)),
                _ => null,
            },
            Tool(Symbols.Trash, _download.IsActive ? "Abbrechen" : "Löschen", () => DownloadMenu.AskRemove(this, _download)));
        var box = new Border
        {
            Background = Colors.Surface.Brush, Padding = new Thickness(10, 10, 10, Theme.Spec.Frame == FrameKind.Drip ? 20 : 10), Child = Ui.Columns("*,Auto", 8, play, tools),
        };
        TextElement.SetForeground(box, Colors.Surface.Text.Brush());
        return new ThemedFrame(box);
    }
}

internal static class DownloadMenu
{
    public static void AskRemove(Control owner, Download download)
    {
        void Remove() => AppModel.Shared.Downloads.Remove(download.Id);
        if (download.State == DownloadState.Finished && MainWindow.Of(owner) is { } window)
            window.Ask("Download löschen?", $"„{download.Item.Title}“ wird von diesem PC gelöscht. Auf dem Server bleibt der Titel.", "Löschen", Remove);
        else Remove();
    }

    public static MenuFlyout For(Control owner, Download download)
    {
        var (menu, center) = (new MenuFlyout(), AppModel.Shared.Downloads);
        void Add(string title, string symbol, Action action)
        {
            var entry = new MenuItem { Header = title, Icon = Ui.Icon(symbol, 18) };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        switch (download.State)
        {
            case DownloadState.Loading: Add("Anhalten", Symbols.Pause, () => center.Pause(download.Id)); break;
            case DownloadState.Paused: Add("Fortsetzen", Symbols.Play, () => center.Resume(download.Id)); break;
            case DownloadState.Failed: Add("Noch mal versuchen", Symbols.Retry, () => center.Resume(download.Id)); break;
            case DownloadState.Finished: Add("Abspielen", Symbols.Play, () => AppModel.Shared.Play(download.Item)); break;
        }
        Add(download.IsActive ? "Abbrechen" : "Löschen", Symbols.Trash, () => AskRemove(owner, download));
        return menu;
    }
}

/// <summary>Lädt einen Titel und zeigt danach, wie weit er ist.</summary>
internal sealed class DownloadButton(JellyfinItem item, bool isCompact = false) : View
{
    private (DownloadState State, int Percent)? _shown;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AppModel.Shared.Downloads.Changed += Update;
        AppModel.Shared.Downloads.Progressed += Progressed;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AppModel.Shared.Downloads.Changed -= Update;
        AppModel.Shared.Downloads.Progressed -= Progressed;
    }

    private void Progressed(Download download) { if (download.Id == item.Id) Update(); }

    private static (DownloadState, int)? State(Download? download) => download is null ? null : (download.State, (int)(download.Progress * 100));

    private void Update()
    {
        if (_shown != State(AppModel.Shared.Downloads[item.Id])) Refresh();
    }

    protected override Control Build()
    {
        var download = AppModel.Shared.Downloads[item.Id];
        _shown = State(download);
        // Titel aus Add-ons gibt es nur als Stream.
        IsVisible = !AddonLibrary.Owns(item.Id);
        Control content = download?.State switch
        {
            null => Ui.Icon(Symbols.DownloadLine, isCompact ? 24 : 22),
            DownloadState.Waiting => new BusyRing(22),
            DownloadState.Loading => Ui.Text($"{(int)(download.Progress * 100)} %", 13, FontWeight.Black),
            DownloadState.Paused => Ui.Icon(Symbols.PauseCircle, isCompact ? 24 : 22),
            DownloadState.Failed => Ui.Icon(Symbols.WarningCircle, isCompact ? 24 : 22),
            _ => Ui.Icon(Symbols.CheckCircle, isCompact ? 24 : 22),
        };
        Action? start = download is null ? () => AppModel.Shared.Download(item) : null;
        Button button = isCompact ? new SquishButton(content.Center().Margin(8, 8, 8, 8), start) : new ThemedButton(content, false, start);
        if (download is not null) button.Flyout = DownloadMenu.For(this, download);
        return button.Named(download is null ? $"{item.Title} herunterladen" : "Download verwalten");
    }
}

/// <summary>Lädt alle Folgen einer Staffel, die noch fehlen.</summary>
internal sealed class SeasonDownloadButton(string title, IReadOnlyList<JellyfinItem> episodes) : View
{
    private int _shown = -1;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AppModel.Shared.Downloads.Changed += Update;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AppModel.Shared.Downloads.Changed -= Update;
    }

    private List<JellyfinItem> Missing => episodes.Where(episode => AppModel.Shared.Downloads[episode.Id] is null).ToList();
    private void Update() { if (_shown != Missing.Count) Refresh(); }

    protected override Control Build()
    {
        var missing = Missing;
        _shown = missing.Count;
        IsVisible = episodes.Count == 0 || !AddonLibrary.Owns(episodes[0].Id);
        return new ThemedButton("Staffel laden", false, () => MainWindow.Of(this)?.Ask(
            $"{title} laden?", $"Qualität: {AppModel.Shared.Settings.DownloadQuality.SeasonTitle()}. Das kannst du in den Einstellungen ändern.",
            missing.Count == 1 ? "1 Folge laden" : $"{missing.Count} Folgen laden", () =>
            {
                foreach (var episode in missing) AppModel.Shared.Downloads.Add(episode);
            }), Symbols.DownloadLine) { IsVisible = missing.Count > 0 };
    }
}
