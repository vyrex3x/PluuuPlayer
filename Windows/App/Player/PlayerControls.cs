using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Views;

namespace PluuuPlayer.Player;

/// <summary>Bedienung mit der Maus. Bewegen blendet sie ein, nach drei Sekunden Ruhe verschwindet sie samt Mauszeiger.</summary>
internal sealed class PlayerControls : View
{
    private readonly PlayerView _player;
    private readonly PlaybackController _playback;
    private readonly DispatcherTimer _hide;
    private DispatcherTimer? _click;
    private Panel? _bars;
    private Border? _shade;
    private TransportButtons? _transport;
    private Scrubber? _scrubber;
    private LiveBar? _live;
    private Decorator? _formats;
    private Decorator? _notice;
    private Decorator? _failure;
    private Decorator? _menu;
    private Decorator? _song;
    private Decorator? _skip;
    private Decorator? _stats;
    private readonly DispatcherTimer _second;
    private (SkipPart Part, DateTime Since)? _offered;
    private string _shownSkip = "", _shownStats = "";
    private BusyRing? _busy;
    private TextBlock? _title;
    private TextBlock? _subtitle;
    private Slider? _volume;
    private Decorator? _tools;
    private bool _isVisible = true;
    private Point _lastPointer;
    private string _shownFormats = "";
    private string _shownTools = "";
    private bool _wasLive;
    private bool _isCompact;

    public PlayerControls(PlayerView player, PlaybackController playback)
    {
        (_player, _playback) = (player, playback);
        _hide = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Hide());
        // Die Zahlen ändern sich dauernd. Einmal in der Sekunde reicht zum Lesen.
        _second = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => ShowStats());
    }

    public PlayerLook Look { get; set { if (field == value) return; field = value; Refresh(); } } = new();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _playback.Changed += Update;
        _playback.TimeChanged += UpdateTime;
        AppModel.Shared.Party.Changed += Update;
        if (AppModel.Shared.Client is { } client) AppModel.Shared.Recordings(client).Changed += Update;
        AppModel.Shared.Songs.Changed += ShowSong;
        _hide.Start();
        _second.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _playback.Changed -= Update;
        _playback.TimeChanged -= UpdateTime;
        AppModel.Shared.Party.Changed -= Update;
        if (AppModel.Shared.Client is { } client) AppModel.Shared.Recordings(client).Changed -= Update;
        AppModel.Shared.Songs.Changed -= ShowSong;
        AppModel.Shared.Songs.Close();
        _hide.Stop();
        _second.Stop();
        _click?.Stop();
    }

    // Ein- und ausblenden

    /// <summary>Jede Bedienung startet die Ausblendezeit neu.</summary>
    public void Touch()
    {
        _hide.Stop();
        _hide.Start();
        if (!_isVisible) SetVisible(true);
    }

    private void Hide()
    {
        if (!_isVisible || _playback.IsPaused || !_playback.HasPicture || _menu?.Child is not null || _playback.Failure is not null) return;
        SetVisible(false);
    }

    private void SetVisible(bool isVisible)
    {
        _isVisible = isVisible;
        if (_bars is null || _shade is null) return;
        _bars.Opacity = isVisible ? 1 : 0;
        _shade.Opacity = isVisible ? 1 : 0;
        _bars.IsHitTestVisible = isVisible;
        _playback.LiftSubtitles(isVisible && !_isCompact);
        ShowStats();
        if (TopLevel.GetTopLevel(this) is { } window) window.Cursor = isVisible ? Cursor.Default : new Cursor(StandardCursorType.None);
        Update();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Im kleinen Fenster bleibt nur das Wichtigste stehen.
        var isCompact = e.NewSize.Width < 640;
        if (_isCompact == isCompact) return;
        _isCompact = isCompact;
        Refresh();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        // Windows meldet auch dann eine Bewegung, wenn nur das Fenster unter der Maus wechselt.
        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _lastPointer.X) + Math.Abs(position.Y - _lastPointer.Y) < 3) return;
        _lastPointer = position;
        _player.Seen();
        Touch();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Handled || _menu?.Child is not null) return;
        _player.ChangeVolume(e.Delta.Y * 5);
        Touch();
        e.Handled = true;
    }

    /// <summary>Ein Klick ins Bild hält an, ein Doppelklick wechselt ins Vollbild.</summary>
    private void PictureClicked(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this).Properties;
        if (point.PointerUpdateKind == PointerUpdateKind.XButton1Pressed) { _player.RequestClose(); return; }
        if (!point.IsLeftButtonPressed) return;
        if (CloseMenu()) return;
        _click?.Stop();
        if (e.ClickCount >= 2)
        {
            _player.ToggleFullScreen();
            return;
        }
        _click = new DispatcherTimer(TimeSpan.FromMilliseconds(260), DispatcherPriority.Input, (_, _) =>
        {
            _click?.Stop();
            _playback.TogglePause();
            Touch();
        });
        _click.Start();
    }

    // Aufbau

    protected override Control Build()
    {
        Transitions Fade() => [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200) }];
        _shade = new Border { Background = Avalonia.Media.Colors.Black.Brush(Look.Dimming), IsHitTestVisible = false, Transitions = Fade() };
        var picture = new Border { Background = Brushes.Transparent };
        picture.PointerPressed += PictureClicked;

        _transport = new TransportButtons(Look, !_playback.IsPaused, seconds => { Touch(); _playback.Skip(seconds); }, () => { Touch(); _playback.TogglePause(); });
        Control transport = _isCompact ? new LayoutTransformControl { Child = _transport, LayoutTransform = new ScaleTransform(0.6, 0.6) }.Center() : _transport.Center();
        _title = Ui.Text("", _isCompact ? 15 : 20, FontWeight.ExtraBold, lines: 1);
        _subtitle = Ui.Text("", 14, FontWeight.Bold, 0.8, lines: 1);
        _tools = new Decorator();
        _formats = new Decorator { Margin = new Thickness(6, 0, 0, 0) };
        (_shownFormats, _shownTools) = ("", "");
        var top = Ui.Column(12, Ui.Columns("Auto,*,Auto", 14, Tool(Symbols.Close, "Schließen", _player.RequestClose),
            Ui.Column(1, _title, _subtitle).Align(vertical: VerticalAlignment.Center), _tools), _formats).Align(vertical: VerticalAlignment.Top);

        _wasLive = _playback.IsLive;
        _live = _wasLive ? new LiveBar(_playback) : null;
        _scrubber = _wasLive ? null : new Scrubber(_playback, Look, Touch);
        _volumeIcon = new Decorator();
        _volume = new Slider { Minimum = 0, Maximum = 100, Width = 130, Value = _playback.Volume, Focusable = false, VerticalAlignment = VerticalAlignment.Center }.Named("Lautstärke", showsTip: false);
        _volume.ValueChanged += (_, e) =>
        {
            if (Math.Abs(e.NewValue - _playback.Volume) < 0.5) return;
            _playback.SetVolume(e.NewValue);
            Touch();
        };
        _shortcuts = new Decorator { VerticalAlignment = VerticalAlignment.Center };
        var bottom = Ui.Column(2, _live is null ? _scrubber : _live, _isCompact ? null : Ui.Columns("Auto,Auto,*,Auto", 4, _volumeIcon, _volume, new Panel(), _shortcuts)).Align(vertical: VerticalAlignment.Bottom);

        _bars = Ui.Layers(top, transport, bottom);
        _bars.Margin = _isCompact ? new Thickness(8, 4, 12, 0) : new Thickness(22, 16, 22, 12);
        _bars.Transitions = Fade();
        _busy = new BusyRing(64) { Brush = Look.ControlColor.Brush(), IsHitTestVisible = false };
        _notice = new Decorator { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(40, 0, 40, 130) };
        _failure = new Decorator();
        _question = new Decorator { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        _menu = new Decorator { HorizontalAlignment = HorizontalAlignment.Right };
        _song = new Decorator { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(_isCompact ? 10 : 28, 0, 28, _isCompact ? 60 : 130) };
        _skip = new Decorator { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(28, 0, _isCompact ? 12 : 30, _isCompact ? 60 : 140) };
        _stats = new Decorator { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        (_shownSkip, _shownStats) = ("", "");
        ShowSong();
        ShowSkip();
        ShowStats();
        _shownVolume = null;
        Dispatcher.UIThread.Post(() => SetVisible(_isVisible));
        return Ui.Layers(_shade, picture, _busy, _stats, _bars, _notice, _song, _skip, _menu, _question, _failure);
    }

    /// <summary>Knöpfe mit Text unten rechts: Folgen, Kapitel und Ton, beim Fernsehen Sender und Programm.</summary>
    private Decorator? _shortcuts;
    private Decorator? _volumeIcon;
    private string? _shownVolume;

    private Control Shortcuts()
    {
        SquishButton Shortcut(string symbol, string title, PlayerTab tab) =>
            new SquishButton(Ui.Label(symbol, title, 14.5, FontWeight.ExtraBold).Margin(12, 8, 12, 8), () => ToggleMenu(tab), 1.05) { Focusable = false }.Named(title, showsTip: false);
        return _playback.IsLive ? Ui.Row(4, Shortcut(Symbols.List, "Sender", PlayerTab.Channels), Shortcut(Symbols.Calendar, "Programm", PlayerTab.Guide))
            : Ui.Row(4, _playback.Item?.Kind == ItemKind.Episode ? Shortcut(Symbols.List, "Folgen", PlayerTab.Episodes) : null, Shortcut(Symbols.FilmStack, "Kapitel", PlayerTab.Chapters),
                Shortcut(Symbols.Volume, "Ton und Bild", PlayerTab.Tracks));
    }

    /// <summary>Der Knopf zum Überspringen bleibt zehn Sekunden von selbst stehen, danach nur mit der Bedienung.</summary>
    private void ShowSkip()
    {
        if (_skip is null) return;
        var part = _playback.Skippable;
        if (part != _offered?.Part) _offered = part is null ? null : (part, DateTime.UtcNow);
        var isShown = _offered is { } offer && (_isVisible || DateTime.UtcNow - offer.Since < TimeSpan.FromSeconds(10));
        var text = isShown ? _playback.SkipLabel(part!) : "";
        if (text == _shownSkip) return;
        _shownSkip = text;
        _skip.Child = text.Length == 0 ? null : new ThemedButton(text, true, () => _playback.JumpOver(part!), Symbols.Next) { Focusable = false };
    }

    /// <summary>Überspringt mit der Eingabetaste. false, wenn es gerade nichts zu überspringen gibt.</summary>
    public bool JumpOver()
    {
        if (_playback.Skippable is not { } part) return false;
        _playback.JumpOver(part);
        return true;
    }

    /// <summary>Wechselt zwischen aus, klein und ausführlich.</summary>
    public void CycleStats()
    {
        AppModel.Shared.Settings = AppModel.Shared.Settings with { Stats = AppModel.Shared.Settings.Stats.Next() };
        ShowStats();
        Say("Anzeige: " + AppModel.Shared.Settings.Stats.Title());
        Update();
    }

    private void ShowStats()
    {
        if (_stats is null) return;
        _stats.Margin = _isCompact ? new Thickness(10, _isVisible ? 60 : 8, 10, 0) : new Thickness(28, _isVisible ? 130 : 22, 28, 0);
        var mode = AppModel.Shared.Settings.Stats;
        var facts = mode == StatsMode.Off || _isCompact && mode == StatsMode.Full ? [] : _playback.Facts();
        var state = $"{mode}{string.Join("|", facts)}{string.Join("|", _playback.FormatLabels)}";
        if (state == _shownStats) return;
        _shownStats = state;
        if (facts.Count == 0)
        {
            _stats.Child = null;
            return;
        }
        TextBlock Line(string text, double size, FontWeight weight, double opacity = 1)
        {
            var line = Ui.Text(text, size, weight, opacity);
            line.Foreground = Brushes.White;
            return line;
        }
        Control content = mode == StatsMode.Small
            ? Ui.Column(2, Line(string.Join(" · ", _playback.FormatLabels), 13.5, FontWeight.Bold), facts.Where(fact => fact.Name == "Netz").Select(fact => Line(fact.Value, 12, FontWeight.SemiBold, 0.85)).FirstOrDefault())
            : Ui.Column(3, facts.Select(fact =>
            {
                var name = Line(fact.Name, 12.5, FontWeight.Black);
                (name.Width, name.Foreground) = (48, Theme.Colors.Highlight.Brush);
                return Ui.Columns("Auto,*", 10, name, Line(fact.Value, 12.5, FontWeight.SemiBold));
            }));
        _stats.Child = new Border { Background = Avalonia.Media.Colors.Black.Brush(0.62), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 9), MaxWidth = 520, Child = content }.Named("Anzeige", showsTip: false);
    }

    private SquishButton Tool(string symbol, string name, Action action)
    {
        var size = 24 * (_isCompact ? 0.85 : Look.ButtonSize.Scale());
        return new SquishButton(Ui.Icon(symbol, size).Center().Margin(10, 10, 10, 10), () =>
        {
            Touch();
            action();
        }, 1.1) { Focusable = false }.Named(name);
    }

    private bool _fills;

    /// <summary>Gibt den Film an der jetzigen Stelle an ein anderes Gerät weiter.</summary>
    private SquishButton? CastButton()
    {
        if (_isCompact || AddonLibrary.Owns(_playback.Item?.Id)) return null;
        SquishButton? button = null;
        button = Tool(Symbols.Cast, "Auf einem anderen Gerät weiterschauen", async () =>
        {
            var connect = AppModel.Shared.Connect;
            await connect.Look();
            if (button is null || !IsShown) return;
            var menu = new ContextMenu();
            foreach (var device in connect.Devices ?? [])
            {
                var entry = new MenuItem { Header = device.Name, Icon = Ui.Icon(DeviceRow.Symbol(device), 18) };
                entry.Click += (_, _) => _player.HandOver(device);
                menu.Items.Add(entry);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Kein anderes Gerät gefunden. Öffne die App dort.", IsEnabled = false });
            menu.Open(button);
        });
        return button;
    }

    public void Update()
    {
        if (_bars is null) return;
        // Beim Wechsel zwischen Film und Sender sieht die untere Leiste anders aus.
        if (_wasLive != _playback.IsLive)
        {
            Refresh();
            return;
        }
        var item = _playback.Item;
        _title!.Text = item?.Title ?? "";
        _subtitle!.Text = (_playback.IsLive && item is not null ? AppModel.Shared.ProgramOn(item)?.Title : null) ?? (item?.SeriesName is null ? "" : string.Join(" · ", new[] { item.SeriesName, item.EpisodeLabel }.OfType<string>()));
        _subtitle.IsVisible = _subtitle.Text.Length > 0;
        _transport!.Set(!_playback.IsPaused, _playback.IsBusy);
        _busy!.IsVisible = !_isVisible && _playback.IsBusy;

        var party = AppModel.Shared.Party;
        var labels = Look.ShowsFormats && !_isCompact ? _playback.FormatLabels : [];
        if (party.IsActive) labels = [.. labels, $"Watch Party {party.Code} · {party.Members.Count} dabei", .. party.IsWaiting ? new[] { "Warte auf die anderen …" } : []];
        if (string.Join("|", labels) is var formats && formats != _shownFormats)
        {
            _shownFormats = formats;
            _formats!.Child = Ui.Flow(8, labels.Select(label => new Sticker(label)));
        }

        var isEpisode = item?.Kind == ItemKind.Episode;
        var isRecording = _playback.IsLive && item is not null && (_playback.Recording is not null || AppModel.Shared.Client is { } own && AppModel.Shared.Recordings(own).Running(item.Id) is not null);
        var stats = AppModel.Shared.Settings.Stats;
        var tools = $"{isEpisode}{_fills}{_player.IsMini}{_player.IsFullScreen}{_playback.IsLive}{isRecording}{stats}{_playback.IsAnime}";
        if (tools != _shownTools)
        {
            _shownTools = tools;
            if (_shortcuts is not null) _shortcuts.Child = Shortcuts();
            _tools!.Child = Ui.Row(2,
                isEpisode && !_isCompact ? Tool(Symbols.Next, "Nächste Folge", _player.PlayNext) : null,
                _playback.IsLive ? Tool(Symbols.ChevronUp, "Voriger Sender", () => _player.Zap(-1)) : null,
                _playback.IsLive ? Tool(Symbols.ChevronDown, "Nächster Sender", () => _player.Zap(1)) : null,
                _playback.IsLive ? Tool(isRecording ? Symbols.RecordStop : Symbols.Record, isRecording ? "Aufnahme beenden" : "Aufnehmen", _player.ToggleRecording) : CastButton(),
                _isCompact ? null : Tool(_fills ? Symbols.Fit : Symbols.Fill, _fills ? "Ganzes Bild zeigen" : "Bildschirm füllen", () =>
                {
                    _playback.SetFill(_fills = !_fills);
                    Update();
                }),
                Tool(Symbols.MiniPlayer, _player.IsMini ? "Großes Fenster" : "Kleines Fenster im Vordergrund", _player.ToggleMini),
                _isCompact ? null : Tool(Symbols.Info, $"Anzeige: {stats.Title()}", CycleStats),
                _isCompact ? null : Tool(Symbols.Music, "Welches Lied läuft?", FindSong),
                _isCompact || _playback.IsLive ? null : Tool(Symbols.List, isEpisode ? "Folgen, Kapitel und Info" : "Kapitel, Info und Quelle", () => ToggleMenu(isEpisode ? PlayerTab.Episodes : PlayerTab.Chapters)),
                _isCompact || _playback.IsLive || !_playback.IsAnime ? null : Tool(Symbols.People, "Charaktere ansehen", () => ToggleMenu(PlayerTab.Characters)),
                _isCompact ? null : Tool(Symbols.Subtitles, "Sprache, Untertitel und Bild", () => ToggleMenu(PlayerTab.Tracks)),
                Tool(_player.IsFullScreen ? Symbols.FullscreenExit : Symbols.Fullscreen, _player.IsFullScreen ? "Vollbild verlassen" : "Vollbild", _player.ToggleFullScreen));
        }

        var volume = _playback.IsMuted || _playback.Volume < 1 ? Symbols.Muted : _playback.Volume < 50 ? Symbols.VolumeLow : Symbols.Volume;
        if (volume != _shownVolume)
        {
            _shownVolume = volume;
            _volumeIcon!.Child = Tool(volume, _playback.IsMuted ? "Ton an" : "Stumm", _playback.ToggleMute);
        }
        if (Math.Abs(_volume!.Value - _playback.Volume) > 0.5) _volume.Value = _playback.Volume;

        ShowNotice();
        if (_playback.Failure is null) _failure!.Child = null;
        else if (_failure!.Child is null)
        {
            _failure.Child = new Border
            {
                Background = Avalonia.Media.Colors.Black.Brush(0.85),
                Child = new MascotMessage(Theme.Spec.Words.Error, _playback.Failure, new ThemedButton("Schließen", true, _player.RequestClose)),
            };
            Touch();
        }
        if (_menu?.Child is PlayerPanel panel) panel.Update();
        ShowSkip();
        _scrubber?.ShowChapters();
        UpdateTime();
    }

    private void UpdateTime()
    {
        ShowSkip();
        if (!_isVisible) return;
        _scrubber?.Update();
        _live?.Update();
    }

    // Lied

    /// <summary>Hört kurz hin und zeigt links unten, welches Lied gerade läuft.</summary>
    public void FindSong()
    {
        Touch();
        _ = AppModel.Shared.Songs.Listen(_playback);
    }

    public bool CloseSong()
    {
        if (AppModel.Shared.Songs.State == SongState.Idle) return false;
        AppModel.Shared.Songs.Close();
        return true;
    }

    private void ShowSong()
    {
        if (_song is not null) _song.Child = AppModel.Shared.Songs.State == SongState.Idle ? null : new SongCard(AppModel.Shared.Songs, FindSong);
    }

    // Menü

    /// <summary>Öffnet das Seitenfenster. Ist es schon offen, wechselt es den Reiter oder schließt sich.</summary>
    public void ToggleMenu(PlayerTab tab)
    {
        if (_menu is null || _isCompact || AppModel.Shared.Client is not { } client) return;
        if (_menu.Child is PlayerPanel open && open.Tab != tab) open.Choose(tab);
        else if (!CloseMenu()) _menu.Child = new PlayerPanel(_player, _playback, client, tab, () => CloseMenu());
        Touch();
    }

    public bool CloseMenu()
    {
        if (_menu?.Child is null) return false;
        _menu.Child = null;
        Touch();
        return true;
    }

    public void CycleAudio()
    {
        var tracks = _playback.AudioTracks;
        if (tracks.Count < 2) return;
        var next = tracks[(tracks.ToList().FindIndex(track => track.IsSelected) + 1) % tracks.Count];
        _playback.SelectAudio(next);
        Say("Ton: " + next.DisplayTitle);
    }

    public void CycleSubtitles()
    {
        var tracks = _playback.SubtitleTracks;
        var index = tracks.ToList().FindIndex(track => track.IsSelected) + 1;
        var next = index < tracks.Count ? tracks[index] : null;
        _playback.SelectSubtitle(next);
        Say("Untertitel: " + (next?.DisplayTitle ?? "Aus"));
    }

    private string? _said;
    private string? _shownNotice;

    /// <summary>Kurze Bestätigung nach einem Tastendruck.</summary>
    private void Say(string text)
    {
        _said = text;
        ShowNotice();
        DispatcherTimer.RunOnce(() =>
        {
            if (_said != text) return;
            _said = null;
            ShowNotice();
        }, TimeSpan.FromSeconds(2));
    }

    private Decorator? _question;

    /// <summary>Fragt mitten im Bild. Geschlossen wird mit einem der Knöpfe.</summary>
    public void Ask(string title, string message, params (string Title, Action Choose)[] choices)
    {
        if (_question is null) return;
        _question.Child = new ThemedPanel(Ui.Column(14, Ui.Text(title, 24, FontWeight.Black), Ui.Text(message, 15), Ui.Flow(12, choices.Select((choice, index) => new ThemedButton(choice.Title, index == 0, () =>
        {
            CloseQuestion();
            choice.Choose();
        }) { Focusable = false }))));
        Touch();
    }

    public bool CloseQuestion()
    {
        if (_question?.Child is null) return false;
        _question.Child = null;
        return true;
    }

    private void ShowNotice()
    {
        var text = _playback.Notice ?? _said;
        if (_notice is null || _shownNotice == text && _notice.Child is null == (text is null)) return;
        _shownNotice = text;
        _notice.Child = text is null ? null : new ThemedPanel(Ui.Text(text, 16, FontWeight.Bold));
    }
}

/// <summary>Statt der Zeitleiste bei Sendern: was läuft und ob man gerade zeitversetzt schaut.</summary>
internal sealed class LiveBar(PlaybackController playback) : View
{
    private readonly TextBlock _after = Ui.Text("", 13.5, FontWeight.Bold, 0.9, lines: 1);
    private readonly TextBlock _start = Ui.Text("", 14, FontWeight.Bold);
    private readonly TextBlock _end = Ui.Text("", 14, FontWeight.Bold);
    private readonly TextBlock _state = new() { FontSize = 13.5, FontWeight = FontWeight.Black, Foreground = Brushes.White };
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 7) };
    private SquishButton? _button;
    private SeekTrack? _track;
    private bool _isBehind;
    private int _minute = -1;
    private LiveModel? _model;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (AppModel.Shared.Client is { } client) _model = AppModel.Shared.Live(client);
        if (_model is not null) _model.ProgramsChanged += Show;
        Need();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_model is not null) _model.ProgramsChanged -= Show;
    }

    /// <summary>Auch wer lange auf einem Sender bleibt, soll sehen, was danach kommt.</summary>
    private void Need()
    {
        if (playback.Item is { Kind: ItemKind.Channel } channel) _model?.Need([channel.Id], DateTimeOffset.Now, DateTimeOffset.Now.AddHours(3));
    }

    public void Update()
    {
        var isBehind = playback.BehindLive > 15;
        if (isBehind == _isBehind && _minute == DateTime.Now.Minute) return;
        (_isBehind, _minute) = (isBehind, DateTime.Now.Minute);
        Need();
        Show();
    }

    /// <summary>Baut die Leiste nur einmal. Danach ändern sich nur die Texte, sonst verlören Vorleseprogramme und die Maus jedes Mal den Knopf.</summary>
    protected override Control Build()
    {
        foreach (Control part in new Control[] { _after, _start, _end, _pill }) (part.Parent as Panel)?.Children.Remove(part);
        (_state.Parent as Panel)?.Children.Remove(_state);
        if (_button is not null) _button.Content = null;
        _pill.Child = Ui.Row(8, new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Brushes.White }, _state);
        _button = new SquishButton(_pill, playback.SeekToLive) { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        _track = new SeekTrack(BarStyle.Line) { Height = 40, IsHitTestVisible = false };
        Show();
        return Ui.Column(0, _after, Ui.Columns("Auto,Auto,*,Auto", 14, _button, _start, _track, _end));
    }

    private void Show()
    {
        if (_button is null || _track is null) return;
        _state.Text = _isBehind ? "Zurück zu Live" : "LIVE";
        _button.Named(_state.Text, showsTip: false);
        _pill.Background = _isBehind ? Avalonia.Media.Colors.White.Brush(0.25) : Color.FromRgb(230, 40, 40).Brush();
        var next = playback.Item is { } item ? _model?.Next(item.Id) : null;
        _after.IsVisible = next is not null;
        _after.Text = next is null ? "" : $"Danach um {Formats.Clock(next.Start)}: {next.Title}";
        var program = playback.Item is { } channel ? AppModel.Shared.ProgramOn(channel) : null;
        _start.IsVisible = _track.IsVisible = _end.IsVisible = program is not null;
        if (program is null) return;
        (_start.Text, _end.Text, _track.Fraction) = (Formats.Clock(program.Start), Formats.Clock(program.End), program.Progress(DateTimeOffset.Now) ?? 0);
    }
}

/// <summary>Zeigt das erkannte Lied, oder dass die App gerade hinhört.</summary>
internal sealed class SongCard(SongCenter songs, Action again) : View
{
    protected override Control Build()
    {
        var close = new SquishButton(Ui.Icon(Symbols.Close, 20).Center().Margin(8, 8, 8, 8), songs.Close) { Focusable = false, VerticalAlignment = VerticalAlignment.Top }.Named("Lied schließen");
        Control content;
        switch (songs.State)
        {
            case SongState.Listening:
                content = Ui.Row(14, new BusyRing(30), Ui.Text("Ich höre kurz hin …", 16, FontWeight.Bold));
                break;
            case SongState.Found when songs.Song is { } song:
                var facts = string.Join(" · ", new[] { song.Album, song.Year?.ToString() }.OfType<string>());
                var copy = new ThemedButton("Kopieren", symbol: Symbols.Copy) { Focusable = false };
                copy.Click += async (_, _) =>
                {
                    if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(song.Line);
                    copy.Content = Ui.Label(Symbols.Check, "Kopiert", 15, FontWeight.ExtraBold);
                };
                content = Ui.Columns("Auto,*", 16,
                    song.Artwork is null ? Ui.Icon(Symbols.Music, 54) : new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = new RemoteImage(song.Artwork, 400) }.Sized(96, 96),
                    Ui.Column(4, Ui.Text(song.Title, 19, FontWeight.Black, lines: 2), Ui.Text(song.Artist, 15.5, FontWeight.Bold, lines: 1),
                        facts.Length == 0 ? null : Ui.Text(facts, 13, FontWeight.SemiBold, 0.8, lines: 1),
                        Ui.Flow(10, song.Link is { } link ? new ThemedButton("Anhören", true, () => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(link)), Symbols.OpenOutside) { Focusable = false } : null, copy)
                            .Margin(0, 8, 0, 0)));
                break;
            default:
                content = Ui.Column(12, Form.Message(Symbols.Music, songs.Failure ?? ""), new ThemedButton("Noch einmal", true, again) { Focusable = false });
                break;
        }
        content.MaxWidth = 460;
        return new ThemedPanel(Ui.Columns("*,Auto", 12, content, close));
    }
}

/// <summary>Auswahl von Ton, Untertiteln, Hochskalierung und Tempo während der Wiedergabe.</summary>
internal sealed class TrackPanel : View
{
    private static readonly double[] Speeds = [0.5, 0.75, 1, 1.25, 1.5, 2];

    private readonly PlaybackController _playback;
    private readonly Action _recordHere;
    private string _shown = "";
    private Vector _offset;

    public TrackPanel(PlaybackController playback, Action recordHere) => (_playback, _recordHere) = (playback, recordHere);

    private string State => string.Join("|", _playback.AudioTracks.Concat(_playback.SubtitleTracks).Select(track => $"{track.Type}{track.Id}{track.IsSelected}"))
        + _playback.Selection + _playback.Plan?.Source.Id + _playback.Speed + _playback.Upscaling + _playback.PassesAudioThrough + _playback.VideoFormat + _playback.AudioFormat
        + _playback.UpscalingStatus + _playback.IsTranscoding + _playback.IsSeekable + _playback.Quality + _playback.Dts + _playback.Buffer + _playback.Recording
        + _playback.Shape + AppModel.Shared.Settings.Intro + AppModel.Shared.Settings.Outro + AppModel.Shared.Settings.Stats + $"|{_playback.AudioDelay}|{_playback.SubtitleDelay}|{SleepClock.Shared.Current?.Title(DateTimeOffset.Now)}";

    private void Sleep(SleepTimer? timer)
    {
        SleepClock.Shared.Set(timer);
        Update();
    }

    private static void Reshape(Func<AudioShape, AudioShape> change)
    {
        var shape = change(AppModel.Shared.Settings.Shape);
        if (shape != AppModel.Shared.Settings.Shape) Save(known => known with { Shape = shape });
    }

    private static void Save(Func<PlayerSettings, PlayerSettings> change) => AppModel.Shared.Settings = change(AppModel.Shared.Settings);

    public void Update()
    {
        // Eine aufgeklappte Liste verschwände sonst, während jemand daraus auswählt.
        if (_shown != State && !this.GetVisualDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen)) Refresh();
    }

    private static Control Row(string title, bool isSelected, Action choose) =>
        new SquishButton(Ui.Columns("*,Auto", 12, Ui.Text(title, 15, isSelected ? FontWeight.Bold : FontWeight.Normal), isSelected ? Ui.Icon(Symbols.Check, 20) : null).Margin(0, 7, 0, 7), choose, 1)
        { Focusable = false }.Named(title, showsTip: false);

    protected override Control Build()
    {
        _shown = State;
        var plan = _playback.Plan;
        var isTranscoding = _playback.IsTranscoding;

        IEnumerable<Control?> audio, subtitles;
        if (isTranscoding)
        {
            // Der Server schickt nur eine Spur. Für eine andere muss er neu beginnen.
            var streams = plan?.Source.AudioStreams ?? [];
            var current = _playback.Selection.AudioIndex ?? (streams.FirstOrDefault(stream => stream.IsDefault == true) ?? streams.FirstOrDefault())?.Index;
            audio = streams.Select(stream => Row(TrackName(stream, "Tonspur"), stream.Index == current, () => _ = _playback.Select(_playback.Selection with { AudioIndex = stream.Index })));
            subtitles = (plan?.Source.SubtitleStreams ?? []).Select(stream => Row(TrackName(stream, "Untertitel"), stream.Index == _playback.Selection.SubtitleIndex,
                    () => _ = _playback.Select(_playback.Selection with { SubtitleIndex = stream.Index })))
                .Prepend(Row("Aus", _playback.Selection.SubtitleIndex is null, () => _ = _playback.Select(_playback.Selection with { SubtitleIndex = null })));
        }
        else
        {
            audio = _playback.AudioTracks.Count == 0 ? [Ui.Text("Der Film enthält keine Tonspur, die sich auswählen lässt.")]
                : _playback.AudioTracks.Select(track => Row(track.DisplayTitle, track.IsSelected, () => _playback.SelectAudio(track)));
            subtitles = _playback.SubtitleTracks.Select(track => Row(track.DisplayTitle, track.IsSelected, () => _playback.SelectSubtitle(track)))
                .Prepend(Row("Aus", !_playback.SubtitleTracks.Any(track => track.IsSelected), () => _playback.SelectSubtitle(null)));
        }

        var sections = Ui.Column(22,
            Form.Section("Sprache und Ton", null, audio),
            Form.Section("Untertitel", null, subtitles),
            isTranscoding ? null : Form.Section("Lautsprecher", "„Automatisch“ nimmt, was Windows für deinen Ausgang eingestellt hat. Mit einer festen Auswahl rechnet die App den Ton genau darauf um. Dolby Atmos geht nur unverändert an ein Gerät, das es annimmt.",
                Enum.GetValues<AudioLayout>().Select(value => Row(value.Title(), value == _playback.Shape.Layout, () => Reshape(shape => shape with { Layout = value })))),
            isTranscoding ? null : Form.Section("Klang", "Stereo zu verteilen lohnt sich nur mit mehr als zwei Lautsprechern. Der Nachtmodus macht Lautes leiser und Leises lauter.",
                Form.Toggle("Stereo auf alle Lautsprecher verteilen", _playback.Shape.Upmixes, value => Reshape(shape => shape with { Upmixes = value })),
                Form.Picker("Stimmen lauter", SettingTitles.DialogSteps, _playback.Shape.DialogDecibels, SettingTitles.DialogTitle, value => Reshape(shape => shape with { DialogDecibels = value })),
                Form.Toggle("Nachtmodus", _playback.Shape.IsNight, value => Reshape(shape => shape with { IsNight = value }))),
            _playback.Active?.Method == StreamMethod.Local ? null : Form.Section("Qualität",
                "Das Original kommt unverändert an. Alles andere rechnet der Server kleiner, das spart Daten und hilft bei langsamem Internet.",
                StreamQualities.All.Select(value => Row(value.GigabytesPerHour() is { } size ? $"{value.Title()} · höchstens {size:0.##} GB pro Stunde" : value.Title(), value == _playback.Quality, () =>
                {
                    Save(known => known with { Quality = value });
                    _ = _playback.SetQuality(value);
                }))),
            !_playback.IsLive ? null : Form.Section("Mitschnitt auf diesem PC", "Speichert den Sender, solange er hier läuft. Der Knopf „Aufnehmen“ lässt dagegen den Server aufnehmen, auch wenn der PC aus ist.",
                Row(_playback.Recording is null ? "Mitschnitt starten" : "Mitschnitt beenden", _playback.Recording is not null, () =>
                {
                    if (_playback.Recording is null) _recordHere();
                    else _playback.StopRecording();
                })),
            Form.Section("Tonqualität", _playback.LosslessStatus, Form.Toggle("Ton an Receiver durchreichen", _playback.PassesAudioThrough, value =>
            {
                if (value == _playback.PassesAudioThrough) return;
                _playback.SetPassthrough(value);
                Save(known => known with { PassesAudioThrough = value });
            })),
            _playback.AudioTracks.Any(track => track.Codec is "dts" or "dca") ? Form.Section("DTS umwandeln in", null, Enum.GetValues<DtsOutput>().Select(value => Row(value.Title(), value == _playback.Dts, () =>
            {
                Save(known => known with { Dts = value });
                _playback.SetDts(value);
            }))) : null,
            Form.Section("Puffer", "So viel lädt die App voraus. Ein großer Puffer überbrückt Aussetzer im Netz, der Film startet dann etwas später.",
                Enum.GetValues<BufferSize>().Select(value => Row(value.Title(), value == _playback.Buffer, () =>
                {
                    Save(known => known with { Buffer = value });
                    _playback.SetBuffer(value);
                }))),
            Form.Section("Hochskalierung", _playback.UpscalingStatus, Enum.GetValues<Upscaling>().Select(value => Row(value.Title(), value == _playback.Upscaling, () => _playback.SetUpscaling(value)))),
            _playback.IsLive ? null : Form.Section("Intro und Abspann", "Klappt, wenn dein Server die Stellen kennt (zum Beispiel mit dem Plugin „Intro Skipper“) oder die Kapitel passend heißen.",
                Form.Picker("Intro und Rückblick", AppModel.Shared.Settings.Intro, value => value.Title(), value => Save(known => known with { Intro = value })),
                Form.Picker("Abspann und Vorschau", AppModel.Shared.Settings.Outro, value => value.Title(), value => Save(known => known with { Outro = value }))),
            Form.Section("Anzeige über dem Film", null, Enum.GetValues<StatsMode>().Select(value => Row(value.Title(), value == AppModel.Shared.Settings.Stats, () => Save(known => known with { Stats = value })))),
            _playback.IsLive ? null : Form.Section("Einschlaf-Timer", "Hält den Film von selbst an, falls du einschläfst.",
                SleepTimer.Minutes.Select(minutes => Row($"In {minutes} Minuten", false, () => Sleep(SleepTimer.In(minutes, DateTimeOffset.Now))))
                    .Prepend(Row("Am Ende des Titels", _sleep.Current is { Until: null }, () => Sleep(new SleepTimer(null)))).Prepend(_sleep.Current is { Until: not null } timer ? Row(timer.Title(DateTimeOffset.Now), true, () => { }) : null).Prepend(Row("Aus", _sleep.Current is null, () => Sleep(null)))),
            _playback.IsLive ? null : Form.Section("Zeit verschieben", "Kommt der Ton oder der Untertitel zu früh, schieb ihn nach hinten (plus). Gilt für diesen Titel.",
                Shift("Ton", _playback.AudioDelay, 0.05, value => _playback.SetDelays(value, _playback.SubtitleDelay)), Shift("Untertitel", _playback.SubtitleDelay, 0.25, value => _playback.SetDelays(_playback.AudioDelay, value))),
            _playback.IsLive || _playback.Active?.Method == StreamMethod.Local ? null : Form.Section("Untertitel im Internet suchen", _search ?? "Dein Server sucht und lädt sie. Dafür braucht er ein Plugin wie „Open Subtitles“ und du das Recht, Untertitel zu verwalten.",
                _found is null ? new[] { ("Deutsch", "ger"), ("Englisch", "eng"), ("Japanisch", "jpn") }.Select(language => Row(language.Item1, false, () => Search(language.Item2)))
                    : _found.Take(15).Select(found => Row($"{found.Name}\n{found.Details}", false, () => Add(found))).Append(Row("Andere Sprache", false, () => { _found = null; _search = null; Refresh(); }))),
            Form.Section("Tempo", null, Speeds.Select(speed => Row($"{speed:0.##}×", Math.Abs(speed - _playback.Speed) < 0.01, () => _playback.SetSpeed(speed)))),
            Form.Section("Wiedergabe", null, Form.Value("Bild", _playback.VideoFormat), Form.Value("Ton", _playback.AudioFormat ?? "–"),
                Form.Value("Quelle", _playback.SourceTitle), Form.Value("Spulen", _playback.IsSeekable ? "Möglich" : "Nicht möglich"))).Margin(18, 8, 18, 28);

        var scroll = Ui.Scroll(sections);
        var offset = _offset;
        scroll.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            scroll.Offset = offset;
            scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        }, DispatcherPriority.Loaded);
        return scroll;
    }

    private static SleepClock _sleep => SleepClock.Shared;
    private string? _search;
    private List<RemoteSubtitle>? _found;

    private async void Search(string language)
    {
        if (_playback.Item is not { } item || AppModel.Shared.Client is not { } client) return;
        _search = "Der Server sucht …";
        Refresh();
        try
        {
            _found = await client.SearchSubtitles(item.Id, language);
            _search = _found.Count == 0 ? "Nichts gefunden." : "Klick einen an, dann lädt ihn der Server.";
        }
        catch (JellyfinException error) { _search = $"Das ging nicht: {Formats.ErrorText(error)} Vielleicht fehlt das Plugin oder das Recht dazu."; }
        Refresh();
    }

    private async void Add(RemoteSubtitle found)
    {
        if (_playback.Item is not { } item || AppModel.Shared.Client is not { } client) return;
        _search = "Der Untertitel wird geladen …";
        Refresh();
        try
        {
            await client.AddSubtitle(item.Id, found.Id);
            // Der Server liest den Ordner danach neu ein.
            await Task.Delay(3000);
            (_found, _search) = (null, "Geladen. Er steht jetzt oben unter „Untertitel“.");
            if (_playback.Item?.Id == item.Id) await _playback.Reload();
        }
        catch (JellyfinException error) { _search = $"Das ging nicht: {Formats.ErrorText(error)}"; }
        Refresh();
    }

    private static Control Shift(string title, double value, double step, Action<double> change)
    {
        ThemedButton Step(string text, double next) => new(text, false, () => change(next)) { Focusable = false };
        return Form.Row(title, Ui.Row(8, Step("−", value - step).Named($"{title} früher"), Ui.Text($"{value:+0.00;−0.00;0} s", 15, FontWeight.Bold).Align(vertical: VerticalAlignment.Center), Step("+", value + step).Named($"{title} später"),
            value == 0 ? null : Step("0", 0).Named($"{title} zurücksetzen, jetzt {value:+0.00;−0.00} s")));
    }

    private static string TrackName(JellyfinStream stream, string fallback) => !string.IsNullOrEmpty(stream.DisplayTitle) ? stream.DisplayTitle
        : string.Join(" · ", new[] { Formats.Language(stream.Language) ?? fallback, stream.Codec?.ToUpperInvariant() }.OfType<string>());
}
