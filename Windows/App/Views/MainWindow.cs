using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using PluuuPlayer.Core;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Player;

namespace PluuuPlayer.Views;

/// <summary>Das eine Fenster der App: Anmeldung oder Mediathek, darüber Auswahlfenster und der Player.</summary>
public sealed class MainWindow : Window
{
    /// <summary>Höhe der Titelleiste, die in den Hintergrund der App übergeht.</summary>
    public const double TitleBar = 40;

    public sealed record Placement { public double Width { get; init; } = 1240; public double Height { get; init; } = 800; public bool IsMaximized { get; init; } }

    private readonly AppModel _app = AppModel.Shared;
    private readonly Panel _root = new();
    private readonly Panel _library = new();
    private readonly Panel _sheets = new();
    private readonly Panel _stage = new();
    private readonly Backdrop _backdrop = new();
    private readonly DispatcherTimer _power;
    private PlayerView? _player;
    private Shell? _shell;
    private int _remotePlayOrder;
    /// <summary>So lange nach der letzten Eingabe bewegt sich noch etwas. Danach sieht niemand hin, und der PC spart Strom.</summary>
    private static readonly TimeSpan Attention = TimeSpan.FromMinutes(3);
    private DateTime _touched = DateTime.UtcNow;

    public MainWindow()
    {
        var placement = Preferences.Load<Placement>("fenster");
        (Width, Height, MinWidth, MinHeight) = (placement.Width, placement.Height, 480, 420);
        if (placement.IsMaximized) WindowState = WindowState.Maximized;
        Title = "Pluuu Player";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://PluuuPlayer/Assets/Pluuu.ico")));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = TitleBar;

        var grip = new Border { Height = TitleBar, Background = Brushes.Transparent, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else BeginMoveDrag(e);
        };
        _library.Children.Add(_backdrop);
        _library.Children.Add(grip);
        _library.Children.Add(_stage);
        _library.Children.Add(_sheets);
        // Mit der Tabulatortaste bleibt man im Auswahlfenster.
        KeyboardNavigation.SetTabNavigation(_sheets, KeyboardNavigationMode.Cycle);
        _root.Children.Add(_library);
        Content = _root;

        Opened += (_, _) =>
        {
            _ = _app.Updates.Look();
            // Auf kleinen oder stark vergrößerten Bildschirmen soll nichts über den Rand hinausragen.
            if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen) return;
            var space = screen.WorkingArea.Size.ToSize(screen.Scaling);
            if (Width <= space.Width && Height + TitleBar <= space.Height) return;
            (Width, Height) = (Math.Min(Width, space.Width * 0.92), Math.Min(Height, space.Height * 0.92));
            Position = screen.WorkingArea.CenterRect(new PixelRect(PixelSize.FromSize(new Size(Width, Height), screen.Scaling))).Position;
        };
        ApplyDesign();
        UpdateBackdrop();
        ShowSession();
        _app.DesignChanged += ApplyDesign;
        _app.SessionChanged += ShowSession;
        _app.PlayRequested += OpenPlayer;
        _app.Connect.Ordered += Obey;
        _app.Party.Said += Tell;
        _app.Told += Tell;
        _app.Catalog.Started += search => ShowSheet(new CatalogSearchSheet(search, CloseSheet, () =>
        {
            CloseSheet();
            _ = _app.Catalog.Play(search.Item, search.Target.Season, search.Target.Episode);
        }));
        _app.Updates.Offered += version =>
        {
            // Einen laufenden Film stört die Frage nicht. In den Einstellungen steht die neue Version trotzdem.
            if (_player is null) Ask($"Version {version} ist da", "Die App lädt sie und startet dann neu. Deine Einstellungen bleiben.", "Aktualisieren", () => _ = _app.Updates.Install());
        };
        _app.Updates.Restarting += Close;
        _app.SourceRequested += request => ShowSheet(new SourcePicker(_app.Client!, request, CloseSheet));

        Activated += (_, _) => UpdateBackdrop();
        Deactivated += (_, _) => UpdateBackdrop();
        _power = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => UpdateBackdrop());
        _power.Start();
        foreach (Avalonia.Interactivity.RoutedEvent input in new Avalonia.Interactivity.RoutedEvent[] { PointerMovedEvent, PointerPressedEvent, PointerWheelChangedEvent, KeyDownEvent })
            AddHandler(input, (EventHandler<Avalonia.Interactivity.RoutedEventArgs>)((_, _) => Touch()), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        if (Leaks.IsAlone) Exercise();
        AddHandler(KeyDownEvent, HandleKey, Avalonia.Interactivity.RoutingStrategies.Bubble);
        // Bei offenem Player zuerst hier: Ein verdecktes Textfeld darunter würde sonst die Pfeiltasten verschlucken.
        AddHandler(KeyDownEvent, (_, e) => { if (_player is not null) e.Handled = _player.HandleKey(e); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            // Die Daumentaste der Maus geht zurück, wie im Browser.
            if (_player is null && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed) e.Handled = GoBack();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void Tell(string text)
    {
        if (_player is not null) _app.Playback.Say(text);
        else _shell?.Say(text);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void ApplyDesign()
    {
        this.Themed(_app.Theme);
        SetValue(Look.MascotProperty, _app.Mascot);
        FontFamily = _app.Theme.Spec.FontFamily;
        Foreground = _app.Theme.Colors.Background.Text.Brush();
        Background = _app.Theme.Colors.Background.Brush;
    }

    private void Touch()
    {
        var wasAway = DateTime.UtcNow - _touched > Attention;
        _touched = DateTime.UtcNow;
        if (wasAway) UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        Animate.IsReduced = SystemState.SavesPower || SystemState.ReducesMotion;
        var isStill = _player is not null || !IsActive || WindowState == WindowState.Minimized || Animate.IsReduced || DateTime.UtcNow - _touched > Attention;
        _backdrop.IsStill = isStill;
        _library.SetValue(Look.IsStillProperty, isStill);
    }

    private void ShowSession()
    {
        _remotePlayOrder++;
        _sheets.Children.Clear();
        _stage.Children.Clear();
        _shell = _app.Client is { } client ? new Shell(client) : null;
        _stage.Children.Add(_shell is null ? new LoginView() : _shell);
    }

    // Auswahlfenster

    public void ShowSheet(Control sheet)
    {
        _sheets.Children.Clear();
        var shade = new Border { Background = Colors.Black.Brush(0.5) };
        shade.PointerPressed += (_, _) => CloseSheet();
        _sheets.Children.Add(shade.Entering(y: 0));
        _sheets.Children.Add(sheet.Popping());
    }

    public void CloseSheet() => _sheets.Children.Clear();

    public static MainWindow? Of(Control control) => TopLevel.GetTopLevel(control) as MainWindow;

    /// <summary>Kurze Rückfrage mit einem Knopf zum Bestätigen.</summary>
    public void Ask(string title, string? message, string confirm, Action action) => ShowSheet(new Dialog(title, message, confirm, () =>
    {
        CloseSheet();
        action();
    }, CloseSheet));

    // Player

    private void OpenPlayer(PlayRequest request)
    {
        _remotePlayOrder++;
        if (_app.Client is not { } client) return;
        CloseSheet();
        // Läuft schon etwas, wechselt der Player nur den Titel. So bleiben Vollbild und Fenster, wie sie sind.
        if (_player is not null)
        {
            _player.Play(request);
            return;
        }
        _player = new PlayerView(this, client, request, ClosePlayer);
        _root.Children.Add(_player);
        _library.IsVisible = false;
        UpdateBackdrop();
    }

    private async void ClosePlayer()
    {
        _remotePlayOrder++;
        if (_player is null) return;
        var player = _player;
        _player = null;
        var closing = player.Close();
        player.IsVisible = false;
        _library.IsVisible = true;
        UpdateBackdrop();
        Activate();
        Ui.TakeKeys(_stage);
        // Erst wenn libmpv fertig ist, darf seine Videofläche verschwinden.
        await closing;
        _root.Children.Remove(player);
    }

    /// <summary>Führt aus, was ein anderes Gerät möchte.</summary>
    private async void Obey(RemoteOrder order)
    {
        var playback = _app.Playback;
        switch (order)
        {
            case RemoteOrder.Play play when _app.Client is { } client:
                var pending = ++_remotePlayOrder;
                try
                {
                    var item = await client.Item(play.ItemIds[Math.Clamp(play.StartIndex, 0, play.ItemIds.Count - 1)]);
                    if (pending != _remotePlayOrder || !ReferenceEquals(client, _app.Client) || !_app.Settings.AllowsControl) return;
                    _app.PlayHere(item, play.StartSeconds, play.MediaSourceId);
                }
                catch (Exception error) when (error is JellyfinException or OperationCanceledException) { return; }
                BringToFront();
                break;
            case RemoteOrder.Playstate { Command: "Stop" }:
                ClosePlayer();
                break;
            case RemoteOrder.Playstate state when _player is not null:
                switch (state.Command)
                {
                    case "PlayPause": playback.TogglePause(); break;
                    case "Pause": playback.SetPaused(true); break;
                    case "Unpause": playback.SetPaused(false); break;
                    case "Seek" when state.Seconds is { } seconds: playback.SeekTo(seconds); break;
                    case "NextTrack": _player.PlayNext(); break;
                    case "PreviousTrack": playback.SeekTo(0); break;
                    case "Rewind": playback.Skip(-_app.PlayerLook.SkipSeconds); break;
                    case "FastForward": playback.Skip(_app.PlayerLook.SkipSeconds); break;
                }
                break;
            case RemoteOrder.General general:
                switch (general.Name)
                {
                    case "SetVolume" when general.Arguments.TryGetValue("Volume", out var text) && double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var volume): playback.SetVolume(volume); break;
                    case "VolumeUp": _player?.ChangeVolume(5); break;
                    case "VolumeDown": _player?.ChangeVolume(-5); break;
                    case "ToggleMute": playback.ToggleMute(); break;
                    case "Mute" when !playback.IsMuted: playback.ToggleMute(); break;
                    case "Unmute" when playback.IsMuted: playback.ToggleMute(); break;
                    case "SetAudioStreamIndex" when Index() is { } index: playback.SelectAudioStream(index); break;
                    case "SetSubtitleStreamIndex" when Index() is { } index: playback.SelectSubtitleStream(index); break;
                    case "ToggleFullscreen": _player?.ToggleFullScreen(); break;
                    // Wie CH+ auf einer Fernbedienung: ein Programmplatz höher, also in der Liste eins weiter runter.
                    case "ChannelUp": _player?.Zap(1); break;
                    case "ChannelDown": _player?.Zap(-1); break;
                    case "DisplayMessage" when general.Arguments.GetValueOrDefault("Header") == PluuuOrder.Header:
                        if (PluuuOrder.Read(general.Arguments.GetValueOrDefault("Text") ?? "") is { } wish) await Obey(wish);
                        break;
                    case "DisplayMessage" when general.Arguments.GetValueOrDefault("Header") == RemoteReport.Header:
                        if (RemoteReport.Read(general.Arguments.GetValueOrDefault("Text") ?? "") is { } report) _app.Connect.Receive(report);
                        break;
                    case "DisplayMessage" when general.Arguments.TryGetValue("Text", out var message): playback.Say(message); break;
                    case "Back" when _player is not null: ClosePlayer(); break;
                    case "Back": _remotePlayOrder++; GoBack(); break;
                    case "GoHome": ClosePlayer(); _shell?.Open(Area.Home); break;
                    case "GoToSearch": ClosePlayer(); _shell?.Open(Area.Search); break;
                    case "GoToSettings": ClosePlayer(); _shell?.Open(Area.Settings); break;
                }
                int? Index() => general.Arguments.TryGetValue("Index", out var number) && int.TryParse(number, out var value) ? value : null;
                break;
        }
    }

    private async Task Obey(PluuuOrder order)
    {
        var playback = _app.Playback;
        switch (order)
        {
            case PluuuOrder.Layout { Wanted: var layout }:
                _app.Settings = _app.Settings with { Shape = _app.Settings.Shape with { Layout = layout } };
                playback.Say($"Lautsprecher: {layout.Title()}");
                break;
            case PluuuOrder.Quality { Wanted: var quality }:
                _app.Settings = _app.Settings with { Quality = quality };
                if (_player is not null) await playback.SetQuality(quality);
                playback.Say($"Qualität: {quality.Title()}");
                break;
            case PluuuOrder.Upscaling { Id: var id } when Enum.GetNames<Upscaling>().Contains(id):
                var upscaling = Enum.Parse<Upscaling>(id);
                _app.Settings = _app.Settings with { Upscaling = upscaling };
                if (_player is not null) playback.SetUpscaling(upscaling);
                playback.Say($"Hochskalierung: {upscaling.Title()}");
                break;
            case PluuuOrder.Audio { Id: var id } when _player is not null: playback.SelectReported(id, isAudio: true); break;
            case PluuuOrder.Subtitles { Id: var id } when _player is not null: playback.SelectReported(id, isAudio: false); break;
            case PluuuOrder.Report { Device: var asker } when _player is not null && _app.Client is { } client && playback.Report(client.Info.DeviceId) is { } report:
                try { if ((await client.Devices()).FirstOrDefault(device => device.DeviceId == asker) is { } device) await client.Answer(device, report); }
                catch (Exception error) when (error is JellyfinException or OperationCanceledException or HttpRequestException) { }
                break;
        }
    }

    /// <summary>Für die Suche nach Lecks: öffnet und schließt alles mehrmals von selbst.</summary>
    private async void Exercise()
    {
        await Task.Delay(4000);
        if (_shell is not { } shell || _app.Client is not { } client) return;
        var movie = (await client.Titles(new TitleQuery(["Movie"], Sort: TitleSort.Rating), limit: 4))[0];
        async Task Repeat(string name, Action open, Action close, int wait)
        {
            for (var i = 0; i < 6; i++)
            {
                open();
                await Task.Delay(wait);
                close();
                await Task.Delay(700);
            }
            shell.Open(Area.Home);
            await Task.Delay(1500);
            await Task.Run(() => Leaks.Write(name));
        }
        await Task.Run(() => Leaks.Write("Anfang"));
        await Repeat("Filmseite", () => shell.Push(new DetailPage(client, movie)), () => shell.GoBack(), 900);
        await Repeat("Aussehen", () => shell.Push(new DesignPage(client)), () => shell.GoBack(), 900);
        // Dreimal, denn beim ersten Mal lädt Windows noch Grafik und Ton dazu.
        foreach (var name in new[] { "Player", "Player zweite Runde", "Player dritte Runde" }) await Repeat(name, () => _app.PlayHere(movie, 0, null), ClosePlayer, 1500);
        await Task.Run(() => Leaks.Write("Fertig"));
    }

    // Tastatur

    private bool GoBack()
    {
        if (_sheets.Children.Count > 0)
        {
            CloseSheet();
            return true;
        }
        return _shell?.GoBack() == true;
    }

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (_player is not null) return;
        var isTyping = e.Source is TextBox;
        e.Handled = (e.Key, e.KeyModifiers) switch
        {
            (Key.Escape, KeyModifiers.None) => GoBack(),
            (Key.Left, KeyModifiers.Alt) or (Key.BrowserBack, _) => GoBack(),
            (Key.Back, KeyModifiers.None) when !isTyping => GoBack(),
            (Key.F, KeyModifiers.Control) => _shell?.Open(Area.Search) == true,
            (Key.F5, _) => Reload(),
            (Key.F11, _) => ToggleFullScreen(),
            ( >= Key.D1 and <= Key.D9, KeyModifiers.Control) => _shell?.OpenAt(e.Key - Key.D1) == true,
            _ => false,
        };
    }

    private bool Reload()
    {
        _app.NotifyLibraryChanged();
        return true;
    }

    private WindowState _before = WindowState.Normal;

    public bool ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _before;
        else (_before, WindowState) = (WindowState, WindowState.FullScreen);
        return true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_player?.IsMini != true && WindowState != WindowState.Minimized)
        {
            var isMaximized = WindowState != WindowState.Normal;
            var known = Preferences.Load<Placement>("fenster");
            Preferences.Save("fenster", isMaximized ? known with { IsMaximized = true } : new Placement { Width = Width, Height = Height });
        }
        base.OnClosing(e);
        if (_player is null || _isLeaving) return;
        // Erst dem Server und den Trackern die letzte Stelle melden, dann beenden. Länger als zwei Sekunden wartet niemand gern.
        e.Cancel = _isLeaving = true;
        ClosePlayer();
        Hide();
        Leave();

        async void Leave()
        {
            await Task.WhenAny(Task.WhenAll(_app.Playback.Reported, _app.Trackers.Reported), Task.Delay(2000));
            Close();
        }
    }

    private bool _isLeaving;
}

/// <summary>Fragt Windows nach Stromsparmodus und reduzierter Bewegung.</summary>
internal static partial class SystemState
{
    private struct PowerStatus { public byte Line; public byte Battery; public byte Percent; public byte Saver; public int Life; public int Full; }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    private static partial int GetSystemPowerStatus(out PowerStatus status);

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    public static bool SavesPower => GetSystemPowerStatus(out var status) != 0 && status.Saver == 1;
    /// <summary>„Animationseffekte" in den Windows-Einstellungen ausgeschaltet.</summary>
    public static bool ReducesMotion => SystemParametersInfo(0x1042, 0, out var isAnimated, 0) != 0 && isAnimated == 0;
}
