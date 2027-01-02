using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Views;

/// <summary>Kurze Rückfrage in der Mitte des Fensters.</summary>
internal sealed class Dialog : View
{
    private readonly (string Title, string? Message, string Confirm, Action Accept, Action Cancel) _dialog;

    public Dialog(string title, string? message, string confirm, Action accept, Action cancel)
    {
        _dialog = (title, message, confirm, accept, cancel);
        this.Center();
        MaxWidth = 460;
        Margin = new Thickness(24);
    }

    protected override Control Build()
    {
        var accept = new ThemedButton(_dialog.Confirm, true, _dialog.Accept).FocusWhenShown();
        return new ThemedPanel(Ui.Column(16,
            Ui.Text(_dialog.Title, 21, FontWeight.Black), _dialog.Message is null ? null : Ui.Text(_dialog.Message, 15),
            Ui.Flow(12, accept, new ThemedButton("Abbrechen", false, _dialog.Cancel)).Margin(0, 6, 0, 4)), 24);
    }
}

/// <summary>Fragt vor dem Abspielen, welche Fassung laufen soll, etwa 4K mit Dolby Vision oder 1080p.</summary>
internal sealed class SourcePicker : View
{
    private readonly JellyfinClient _client;
    private readonly SourceRequest _request;
    private readonly Action _close;
    private IReadOnlyList<JellyfinMediaSource>? _versions;
    private string? _resolution;
    private string? _failure;

    public SourcePicker(JellyfinClient client, SourceRequest request, Action close)
    {
        (_client, _request, _close) = (client, request, close);
        MaxWidth = 760;
        Margin = new Thickness(24, MainWindow.TitleBar + 8, 24, 24);
        VerticalAlignment = VerticalAlignment.Center;
        Load(request.Versions);
    }

    /// <param name="versions">Beim ersten Mal lädt die Anfrage sie schon.</param>
    private async void Load(Task<IReadOnlyList<JellyfinMediaSource>> versions)
    {
        try
        {
            var found = await versions;
            // Kam die Antwort erst spät und gibt es doch nur eine Fassung, ist nichts zu wählen.
            if (found.Count < 2 && !_request.IsRunning && (_request.IsDownload || AppModel.Shared.Settings.SourceChoice != SourceChoice.Always) && IsShown)
            {
                Choose(found.FirstOrDefault());
                return;
            }
            _versions = found;
        }
        catch (Exception error) { _failure = Formats.ErrorText(error); }
        Refresh();
    }

    private void Choose(JellyfinMediaSource? version)
    {
        _close();
        // Läuft diese Quelle dort schon, soll der Film nicht neu beginnen.
        if (_request.IsRunning && (version is null || version.Id == Playing)) return;
        AppModel.Shared.Choose(version, _request);
    }

    private bool _isAsking, _hasAsked;
    private string? _addonNote;

    /// <summary>Nur auf Wunsch, denn Add-ons brauchen oft viele Sekunden.</summary>
    private bool CanAskAddons => !_hasAsked && !_request.IsDownload && _request.Device is null && AppModel.Shared.Addons.HasSources && _versions?.Any(version => AddonLibrary.OwnsFile(version.Id)) != true;

    private async void AskAddons()
    {
        _isAsking = true;
        Refresh();
        try { _versions = [.. _versions ?? [], .. await _client.AddonFiles(_request.Item)]; }
        catch (JellyfinException error) { _addonNote = error.Message; }
        (_isAsking, _hasAsked) = (false, true);
        Refresh();
    }

    private string? Playing => _request.IsRunning ? _request.Device?.PlayState?.MediaSourceId : null;

    protected override Control Build()
    {
        var item = _request.Item;
        var header = Ui.Column(6,
            new Lettering(() => Ui.Text(item.SeriesName ?? item.Title, 32, FontWeight.Black, lines: 2)).Align(HorizontalAlignment.Center),
            item.EpisodeLabel is null ? null : new Lettering(() => Ui.Text($"{item.EpisodeLabel} · {item.Title}", 18, FontWeight.ExtraBold)).Align(HorizontalAlignment.Center),
            Ui.Text(_request.IsDownload ? "Welche Fassung laden?" : _request.Device is { } device ? $"Quelle wählen für „{device.Name}“" : "Quelle wählen", 15, FontWeight.Bold, 0.85).Align(HorizontalAlignment.Center));
        Control body;
        if (_failure is not null)
            body = new FailureView(_failure, () =>
            {
                _failure = null;
                Refresh();
                Load(_client.Files(_request.Item));
            });
        else if (_versions is null)
            body = new ThemedPanel(Ui.Row(14, new BusyRing(28), Ui.Text("Quellen werden geladen …", 16, FontWeight.Bold)));
        else
        {
            var resolutions = _versions.Select(version => new VersionInfo(version).Resolution).OfType<string>().Distinct().ToList();
            var shown = _versions.Where(version => _resolution is null || new VersionInfo(version).Resolution == _resolution);
            body = Ui.Column(18,
                resolutions.Count < 2 ? null : Ui.Flow(10, resolutions.Prepend(null).Select(value => new ThemedButton(value ?? "Alle", _resolution == value, () =>
                {
                    _resolution = value;
                    Refresh();
                }))),
                _addonNote is null ? null : Ui.Label(Symbols.Info, _addonNote),
                Ui.Column(16, shown.Select(version => new SquishButton(new ThemedPanel(Ui.Columns("*,Auto", 14, new VersionRow(version),
                    Ui.Icon(_request.IsDownload ? Symbols.Download : version.Id is { } id && id == Playing ? Symbols.Check : _request.Device is null ? Symbols.PlayCircleFill : Symbols.Cast, 38, Colors.Accent.Brush))), () => Choose(version), 1.01)
                    .Named(new VersionInfo(version).Title, showsTip: false))),
                CanAskAddons ? new ThemedButton(_isAsking ? "Add-ons werden gefragt …" : "Auch in Add-ons suchen", false, AskAddons, Symbols.Search) { IsEnabled = !_isAsking }.Align(HorizontalAlignment.Center) : null);
        }
        var picture = new RemoteImage(_client.BackdropUrl(item, 1920) ?? _client.ImageUrl(item, ImageShape.Poster, 400), showsFigure: false) { Opacity = 0.25 };
        var close = new SquishButton(Ui.Icon(Symbols.Close, 24).Center().Margin(10, 10, 10, 10), _close).Named("Schließen").Align(HorizontalAlignment.Right, VerticalAlignment.Top);
        return new Border
        {
            Background = Colors.Background.Brush, CornerRadius = new CornerRadius(20), ClipToBounds = true, BorderBrush = Theme.Outline.Brush(), BorderThickness = new Thickness(Theme.OutlineWidth),
            Child = Ui.Layers(new Border { Child = picture, ClipToBounds = true }, Ui.Scroll(Ui.Column(22, header, body).Margin(28, 26, 28, 32)), close.Margin(0, 8, 10, 0)),
        };
    }
}

/// <summary>Eine Fassung mit Namen, Format, Sprachen und Größe.</summary>
internal sealed class VersionRow : Decorator
{
    public VersionRow(JellyfinMediaSource version)
    {
        var info = new VersionInfo(version);
        var facts = string.Join(" · ", new[] { info.Codec, info.SizeInGigabytes is { } size ? $"{size:0.##} GB" : null }.OfType<string>());
        Child = Ui.Column(7,
        [
            Ui.Text(info.Title, 16, FontWeight.ExtraBold),
            .. info.Details.Take(6).Select(line => Ui.Text(line, 12.5, FontWeight.Medium, 0.8, lines: 2)),
            info.Badges.Count == 0 ? null : Ui.Flow(6, info.Badges.Select(badge => new Sticker(badge))),
            facts.Length == 0 ? null : Ui.Text(facts, 12.5, FontWeight.Bold),
        ]);
    }
}
