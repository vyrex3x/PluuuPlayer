using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Views;

namespace PluuuPlayer.Player;

/// <summary>Fläche, in die libmpv direkt zeichnet. Nur so kommen HDR und das Decodieren im Grafikchip ungebremst an.</summary>
internal sealed class VideoHost : NativeControlHost
{
    public event Action<nint>? Created;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        Created?.Invoke(handle.Handle);
        return handle;
    }
}

/// <summary>Der Einschlaf-Timer. Er gilt über mehrere Folgen hinweg, bis er abläuft oder der Player zugeht.</summary>
internal sealed class SleepClock
{
    public static SleepClock Shared { get; } = new();
    public SleepTimer? Current { get; private set; }
    public event Action? Changed;

    public void Set(SleepTimer? timer)
    {
        Current = timer;
        Changed?.Invoke();
    }

    private static readonly SleepTimer?[] Steps = [null, .. SleepTimer.Minutes.Select(minutes => SleepTimer.In(minutes, DateTimeOffset.MinValue)), new SleepTimer(null)];
    private int _step;

    /// <summary>Weiter zur nächsten Dauer, für die Taste T.</summary>
    public string Next()
    {
        _step = Current is null ? 1 : (_step + 1) % (SleepTimer.Minutes.Length + 2);
        Set(_step == 0 ? null : _step <= SleepTimer.Minutes.Length ? SleepTimer.In(SleepTimer.Minutes[_step - 1], DateTimeOffset.Now) : new SleepTimer(null));
        return "Einschlaf-Timer: " + (Current?.Title(DateTimeOffset.Now) ?? "Aus");
    }
}

/// <summary>Mitschnitte von Sendern auf diesem PC.</summary>
internal static class LocalRecordings
{
    public static string NewFile(JellyfinItem? channel)
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppModel.Shared.Settings.Downloads, "Aufnahmen")).FullName;
        var name = string.Concat($"{channel?.Title ?? "Sender"} {DateTime.Now:yyyy-MM-dd HH.mm.ss}".Select(letter => Path.GetInvalidFileNameChars().Contains(letter) ? '-' : letter));
        return Path.Combine(folder, name + ".mkv");
    }
}

/// <summary>
/// Vollflächiger Player. Über einer Videofläche kann Windows nichts anderes im selben Fenster zeichnen. Die Bedienung
/// liegt deshalb in einem zweiten, durchsichtigen Fenster, das genau über dem Video mitwandert.
/// </summary>
public sealed class PlayerView : Panel
{
    private readonly MainWindow _window;
    private readonly JellyfinClient _client;
    private readonly PlaybackController _playback = AppModel.Shared.Playback;
    private readonly Action _close;
    private readonly VideoHost _video = new();
    private readonly Window _overlay;
    private readonly PlayerControls _controls;
    private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Colors.White.Brush(0.75), IsHitTestVisible = false };
    private bool _isClosed;
    private bool _isStartingNext;
    private int _zaps;

    public PlayerView(MainWindow window, JellyfinClient client, PlayRequest request, Action close)
    {
        (_window, _client, _close) = (window, client, close);
        Leaks.Watch(this);
        Background = Brushes.Black;
        // Oberhalb des Videos bleibt die Titelleiste mit den Fensterknöpfen frei.
        var grip = new Border { Height = MainWindow.TitleBar, Background = Brushes.Black, VerticalAlignment = VerticalAlignment.Top, Child = _title.Center() };
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else _window.BeginMoveDrag(e);
        };
        Children.Add(grip);
        Children.Add(_video);

        _controls = new PlayerControls(this, _playback);
        _overlay = new Window
        {
            Title = "Pluuu Player Bedienung", Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent], ShowInTaskbar = false,
            ShowActivated = false, WindowDecorations = WindowDecorations.None, CanResize = false, Content = _controls, WindowStartupLocation = WindowStartupLocation.Manual,
        };
        _overlay.KeyDown += (_, e) => e.Handled = HandleKey(e);
        ApplyLook();

        _video.Created += handle =>
        {
            _playback.Attach(handle);
            _playback.ApplyLook(AppModel.Shared.PlayerLook);
            _playback.SetVolume(AppModel.Shared.Settings.Volume);
            _ = _playback.Start(request.Item, request.VersionId, client, AppModel.Shared.PlaybackSettings, request.FromBeginning, request.IsPatient);
        };
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_isClosed) return;
            Follow();
            _overlay.Show(_window);
            Follow();
            _overlay.Activate();
            // Sonst gehen die Tasten weiter an das, was vorher ausgewählt war, etwa an das versteckte Suchfeld.
            Ui.TakeKeys(_controls);
        }, DispatcherPriority.Loaded);
        _video.LayoutUpdated += (_, _) => Follow();
        _window.PositionChanged += WindowMoved;
        _playback.Changed += PlaybackChanged;
        _playback.NextWanted += LeaveCredits;
        AppModel.Shared.DesignChanged += ApplyLook;
        _there = new StillThere(AppModel.Shared.Settings.AsksAfter);
        _sleep = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (SleepClock.Shared.Current?.IsOver(DateTimeOffset.Now) != true) return;
            SleepClock.Shared.Set(null);
            FallAsleep();
        });
        _sleep.Start();
        Arrange();
    }

    private readonly StillThere _there;
    private readonly DispatcherTimer _sleep;

    /// <summary>Jemand bedient den Player.</summary>
    public void Seen() => _there.Seen();

    private void FallAsleep()
    {
        if (!_playback.IsPaused) _playback.ApplyPause(true);
        _controls.Ask("Gute Nacht!", "Der Einschlaf-Timer hat den Film angehalten.", ("Weiterschauen", () => _playback.SetPaused(false)), ("Schließen", _close));
    }

    private async Task StartNext(JellyfinItem next) => await _playback.Start(AppModel.Shared.Resume.Apply(next), null, _client, AppModel.Shared.PlaybackSettings, fromBeginning: AppModel.Shared.Mix?.Contains(next.Id) == true);

    private void ApplyLook()
    {
        var look = AppModel.Shared.PlayerLook;
        _controls.Themed(look.ThemeFor(AppModel.Shared.Theme), look.ControlColor);
        _controls.Look = look;
        _playback.ApplyLook(look);
    }

    private void Arrange() => _video.Margin = new Thickness(0, _window.WindowState == WindowState.FullScreen ? 0 : MainWindow.TitleBar, 0, 0);

    private void WindowMoved(object? sender, PixelPointEventArgs e) => Follow();

    /// <summary>Hält das Fenster mit der Bedienung genau über dem Video.</summary>
    private void Follow()
    {
        Arrange();
        if (_isClosed || !_video.IsArrangeValid || TopLevel.GetTopLevel(_video) is null || _window.WindowState == WindowState.Minimized) return;
        var corner = _video.PointToScreen(default);
        if (_overlay.Position != corner) _overlay.Position = corner;
        if (_overlay.Width != _video.Bounds.Width) _overlay.Width = _video.Bounds.Width;
        if (_overlay.Height != _video.Bounds.Height) _overlay.Height = _video.Bounds.Height;
    }

    private async void PlaybackChanged()
    {
        _title.Text = _playback.Item is not { } item ? "" : item.SeriesName is { } series ? $"{series} – {item.Title}" : item.Title;
        if (!_playback.IsFinished || _isStartingNext || _isClosed) return;
        _isStartingNext = true;
        // In der Watch Party geht es für alle zugleich weiter.
        if (AppModel.Shared.Party.Next())
        {
            await Task.Delay(3000);
            _isStartingNext = false;
            return;
        }
        var next = AppModel.Shared.Settings.PlaysNextEpisode || AppModel.Shared.Mix?.After(_playback.Item?.Id ?? "") is not null ? await _playback.NextEpisode() : null;
        // Wurde der Player inzwischen geschlossen oder zurückgespult, darf die nächste Folge nicht mehr starten.
        if (!_isClosed && _playback.IsFinished)
        {
            if (next is null)
            {
                // Kennt Jellyfin die nächste Folge noch nicht, sucht der Server sie jetzt.
                var follow = AppModel.Shared.Settings.PlaysNextEpisode && SleepClock.Shared.Current is null && !_there.AsksBeforeNext() ? await AppModel.Shared.Catalog.After(_playback.Item?.Id) : null;
                if (_isClosed || !_playback.IsFinished) return;
                _close();
                if (follow is not null) _ = follow();
            }
            else if (SleepClock.Shared.Current is { Until: null })
            {
                SleepClock.Shared.Set(null);
                _controls.Ask("Gute Nacht!", "Der Einschlaf-Timer hat hier angehalten.", ("Nächste Folge", () => _ = StartNext(next)), ("Schließen", _close));
            }
            else if (_there.AsksBeforeNext())
            {
                _controls.Ask("Schaust du noch?", $"Als Nächstes kommt „{next.Title}“.", ("Ja, weiter", () =>
                {
                    _there.Seen();
                    _ = StartNext(next);
                }), ("Schließen", _close));
            }
            else await StartNext(next);
        }
        _isStartingNext = false;
    }

    /// <summary>Wechselt im offenen Player auf einen anderen Titel.</summary>
    public void Play(PlayRequest request) => _ = _playback.Start(request.Item, request.VersionId, _client, AppModel.Shared.PlaybackSettings, request.FromBeginning, request.IsPatient);

    private EpisodeBook? _book;

    /// <summary>Staffeln und Folgen der laufenden Serie. Bleiben da, solange der Player offen ist.</summary>
    public async Task<EpisodeBook> Book(string seriesId)
    {
        if (_book?.SeriesId != seriesId) _book = new EpisodeBook(_client, seriesId);
        var book = _book;
        await book.Open();
        return book;
    }

    /// <summary>Wechselt im Player zu einer Folge, in der Watch Party für alle.</summary>
    public void PlayEpisode(JellyfinItem episode)
    {
        if (episode.Id == _playback.Item?.Id) return;
        episode = AppModel.Shared.Resume.Apply(episode);
        if (AppModel.Shared.Party.IsActive) AppModel.Shared.Party.Play(episode, episode.ResumeSeconds);
        else Play(new PlayRequest(episode, FromBeginning: false));
    }

    /// <summary>Nächster oder voriger Sender, in der Reihenfolge der Senderliste.</summary>
    /// <param name="step">1: eins weiter runter, -1: eins hoch.</param>
    public async void Zap(int step)
    {
        if (_playback.Item is not { Kind: ItemKind.Channel } channel) return;
        var model = AppModel.Shared.Live(_client);
        var zap = ++_zaps;
        // Ein anderes Gerät kann einen Sender öffnen, bevor hier je eine Liste geladen wurde. Der Tastendruck gilt dann, sobald sie da ist.
        if (!model.Knows(channel.Id) && (model.IsLoading || model.Channels is not { Count: > 0 }) && (!await model.WaitFor(channel.Id) || zap != _zaps || _isClosed || _playback.Item?.Id != channel.Id)) return;
        if (model.Neighbor(channel.Id, step) is not { } next) return;
        Play(new PlayRequest(model.WithProgram(next), FromBeginning: true));
        _playback.Say(string.Join("  ", new[] { next.ChannelNumber, next.Title }.OfType<string>()) + (model.Current(next.Id) is { } program ? $" · {program.Title}" : ""));
        _controls.Touch();
    }

    private ChannelRecorder? _recorder;
    private ChannelRecorder Recorder => _recorder ??= new ChannelRecorder(AppModel.Shared.Recordings(_client), () => _isClosed ? null : _playback.Item?.Id, StartRecording);

    private bool StartRecording(JellyfinItem channel)
    {
        _playback.StartRecording(LocalRecordings.NewFile(channel));
        return _playback.Recording is not null;
    }

    /// <summary>Schneidet ohne den Server mit.</summary>
    public void RecordHere()
    {
        if (_playback.Item is { Kind: ItemKind.Channel } channel && Recorder.RecordHere(channel) is { } failure) _playback.Say(failure);
    }

    /// <summary>Lässt den Server aufnehmen. Darf er nicht, schneidet dieser PC mit.</summary>
    public async void ToggleRecording()
    {
        if (_playback.Item is not { Kind: ItemKind.Channel } item) return;
        if (_playback.Recording is { } file)
        {
            _playback.StopRecording();
            _playback.Say($"Gespeichert: {Path.GetFileName(file)}");
            return;
        }
        if (await Recorder.Toggle(AppModel.Shared.Live(_client).WithProgram(item)) is { } result) _playback.Say(result);
        _controls.Update();
    }

    /// <summary>Ein anderes Gerät macht an dieser Stelle weiter, hier ist Schluss.</summary>
    public void HandOver(RemoteDevice device)
    {
        if (_playback.Item is not { } item) return;
        var (position, version, connect) = (_playback.IsLive ? 0 : _playback.Position, _playback.IsLive || AddonLibrary.OwnsFile(_playback.Plan?.Source.Id) ? null : _playback.Plan?.Source.Id, AppModel.Shared.Connect);
        _close();
        connect.Choose(device);
        connect.Play(item, position, version);
    }

    /// <summary>Statt des Abspanns die nächste Folge. Gibt es keine mehr, geht es ans Ende.</summary>
    private async void LeaveCredits(SkipPart part)
    {
        var item = _playback.Item;
        // Von selbst übersprungen gilt am Ende dasselbe wie sonst: Einschlaf-Timer und die Frage, ob noch jemand zuschaut.
        var waits = !AppModel.Shared.Party.IsActive && (SleepClock.Shared.Current is { Until: null } || AppModel.Shared.Settings.Outro == SkipMode.Automatic);
        if (!waits && await _playback.NextEpisode() is not null) PlayNext();
        else if (!_isClosed && ReferenceEquals(item, _playback.Item)) _playback.SeekTo(part.End);
    }

    /// <summary>Schaltet auf einen Sender aus der Liste im Player.</summary>
    public void Tune(JellyfinItem channel)
    {
        if (channel.Id == _playback.Item?.Id) return;
        _zaps++;
        Play(new PlayRequest(AppModel.Shared.Live(_client).WithProgram(channel), FromBeginning: true));
        _controls.Touch();
    }

    public async void PlayNext()
    {
        if (_isStartingNext || AppModel.Shared.Party.Next()) return;
        _isStartingNext = true;
        var item = _playback.Item;
        // Wer inzwischen etwas anderes gewählt hat, will die nächste Folge nicht mehr.
        if (await _playback.NextEpisode() is { } next && !_isClosed && ReferenceEquals(item, _playback.Item)) await StartNext(next);
        _isStartingNext = false;
    }

    public void RequestClose() => _close();

    /// <summary>Fertig, sobald libmpv das Fenster losgelassen hat.</summary>
    public async Task Close()
    {
        if (_isClosed) return;
        _isClosed = true;
        _sleep.Stop();
        SleepClock.Shared.Set(null);
        if (IsMini) ToggleMini();
        if (_window.WindowState == WindowState.FullScreen) _window.ToggleFullScreen();
        _window.PositionChanged -= WindowMoved;
        _playback.Changed -= PlaybackChanged;
        _playback.NextWanted -= LeaveCredits;
        AppModel.Shared.DesignChanged -= ApplyLook;
        AppModel.Shared.Settings = AppModel.Shared.Settings with { Volume = _playback.Volume };
        _playback.Stop();
        // Avalonia löst den Inhalt beim Schließen nicht heraus. Ohne das hier liefe er unsichtbar weiter und bliebe für immer im Speicher.
        _overlay.Content = null;
        _overlay.Close();
        await _playback.Detach();
    }

    // Fenster

    public bool IsFullScreen => _window.WindowState == WindowState.FullScreen;

    public void ToggleFullScreen()
    {
        if (IsMini) ToggleMini();
        _window.ToggleFullScreen();
        Dispatcher.UIThread.Post(Follow, DispatcherPriority.Loaded);
        _controls.Update();
    }

    private (PixelPoint Position, Size Size, WindowState State)? _before;
    public bool IsMini => _before is not null;

    /// <summary>Kleines Fenster, das über allen anderen bleibt. Das Gegenstück zu Bild-in-Bild auf dem iPhone.</summary>
    public void ToggleMini()
    {
        if (_before is { } before)
        {
            _before = null;
            (_window.Topmost, _window.MinWidth, _window.MinHeight) = (false, 480, 420);
            (_window.Width, _window.Height, _window.Position) = (before.Size.Width, before.Size.Height, before.Position);
            _window.WindowState = before.State;
        }
        else
        {
            if (IsFullScreen) _window.ToggleFullScreen();
            var state = _window.WindowState;
            _window.WindowState = WindowState.Normal;
            _before = (_window.Position, _window.ClientSize, state);
            (_window.MinWidth, _window.MinHeight, _window.Width, _window.Height, _window.Topmost) = (320, 220, 480, 310, true);
            if (_window.Screens.ScreenFromWindow(_window) is { } screen)
                _window.Position = screen.WorkingArea.BottomRight - PixelPoint.FromPoint(new Point(504, 334), screen.Scaling);
        }
        _controls.Update();
    }

    // Tastatur

    public bool HandleKey(KeyEventArgs e)
    {
        Seen();
        var skip = AppModel.Shared.PlayerLook.SkipSeconds;
        var isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return false;
        switch (e.Key)
        {
            case Key.Space or Key.K or Key.MediaPlayPause: _playback.TogglePause(); break;
            case Key.Left: _playback.Skip(isShift ? -60 : -skip); break;
            case Key.Right: _playback.Skip(isShift ? 60 : skip); break;
            // Beim Fernsehen schalten die Pfeile um, wie auf einer Fernbedienung. Lauter und leiser geht mit dem Mausrad.
            case Key.Up or Key.PageUp when _playback.IsLive: Zap(-1); break;
            case Key.Down or Key.PageDown when _playback.IsLive: Zap(1); break;
            case Key.PageUp: _playback.SkipChapter(-1); break;
            case Key.PageDown: _playback.SkipChapter(1); break;
            case Key.Up: ChangeVolume(5); break;
            case Key.Down: ChangeVolume(-5); break;
            case Key.M: _playback.ToggleMute(); break;
            case Key.F or Key.F11: ToggleFullScreen(); break;
            case Key.P: ToggleMini(); break;
            case Key.N or Key.MediaNextTrack: PlayNext(); break;
            case Key.A: _controls.CycleAudio(); break;
            case Key.U: _controls.CycleSubtitles(); break;
            case Key.L: _controls.FindSong(); break;
            case Key.D: _controls.CycleStats(); break;
            case Key.T when !_playback.IsLive: _playback.Say(SleepClock.Shared.Next()); break;
            case Key.S or Key.Enter: if (!_controls.JumpOver()) return false; break;
            case Key.E when _playback.IsLive: _controls.ToggleMenu(PlayerTab.Channels); break;
            case Key.I when _playback.IsLive: _controls.ToggleMenu(PlayerTab.Guide); break;
            case Key.E when !_playback.IsLive: _controls.ToggleMenu(PlayerTab.Episodes); break;
            case Key.C when !_playback.IsLive: _controls.ToggleMenu(PlayerTab.Chapters); break;
            case Key.I when !_playback.IsLive: _controls.ToggleMenu(PlayerTab.Info); break;
            case Key.Q when !_playback.IsLive: _controls.ToggleMenu(PlayerTab.Source); break;
            case Key.R when _playback.IsLive: ToggleRecording(); break;
            case Key.OemPlus or Key.Add: _playback.SetSpeed(Math.Min(_playback.Speed + 0.25, 3)); break;
            case Key.OemMinus or Key.Subtract: _playback.SetSpeed(Math.Max(_playback.Speed - 0.25, 0.25)); break;
            case >= Key.D0 and <= Key.D9: _playback.SeekTo(_playback.Duration * (e.Key - Key.D0) / 10); break;
            case >= Key.NumPad0 and <= Key.NumPad9: _playback.SeekTo(_playback.Duration * (e.Key - Key.NumPad0) / 10); break;
            case Key.Escape:
                if (_controls.CloseQuestion() || _controls.CloseMenu() || _controls.CloseSong()) break;
                if (IsMini) ToggleMini();
                else if (IsFullScreen) ToggleFullScreen();
                else _close();
                return true;
            default: return false;
        }
        _controls.Touch();
        return true;
    }

    public void ChangeVolume(double change) => _playback.SetVolume(_playback.Volume + change);
}
