using System.Text.Json;
using Avalonia.Threading;
using PluuuPlayer.Core;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Trackers;

namespace PluuuPlayer.Player;

/// <summary>Was der Player über geladene Titel wissen muss.</summary>
public interface IOfflineLibrary
{
    PlaybackPlan? Plan(JellyfinItem item);
    /// <summary>Stelle, die der Server noch nicht kennt.</summary>
    double? Position(JellyfinItem item, JellyfinClient? client = null);
    string? Remember(double position, double duration, JellyfinItem item, JellyfinClient? client = null);
    void MarkSynced(string itemId, JellyfinClient client, string? revision);
    JellyfinItem? EpisodeAfter(JellyfinItem item);
}

/// <summary>Eine Ton- oder Untertitelspur, wie libmpv sie in der Datei findet.</summary>
public sealed record Track(int Id, string Type, string? Title, string? Lang, string? Codec, string? Profile, int Channels, bool IsSelected, bool IsForced, bool IsHearingImpaired, int StreamIndex = -1)
{
    public bool IsAtmos => Profile?.Contains("Atmos", StringComparison.OrdinalIgnoreCase) == true;
    private bool IsDtsx => Profile?.Contains("DTS:X", StringComparison.OrdinalIgnoreCase) == true;

    public string FormatName => MediaBadges.AudioName(Codec ?? "", Profile, IsAtmos, IsDtsx);
    public bool IsLossless => LosslessAudio.IsLossless(Codec ?? "", Profile);

    private string LanguageTitle => Formats.Language(Lang) ?? (string.IsNullOrEmpty(Title) ? "Unbekannt" : Title);

    public string DisplayTitle => string.Join(" · ", new[]
    {
        LanguageTitle,
        Type == "audio" ? FormatName : SubtitleCodec,
        Type == "audio" ? MediaBadges.ChannelLayout(Channels) ?? (Channels > 0 ? $"{Channels} Kanäle" : null) : null,
        Type == "audio" && IsLossless ? "Lossless" : null,
        IsForced ? "Erzwungen" : null,
        IsHearingImpaired ? "Für Hörgeschädigte" : null,
        // Der Name aus der Datei hilft, wenn es mehrere Spuren in derselben Sprache gibt.
        !string.IsNullOrEmpty(Title) && Title != LanguageTitle && Title.Length < 60 ? Title : null,
    }.OfType<string>());

    private string? SubtitleCodec => Codec switch
    {
        "subrip" or "srt" => "SRT", "hdmv_pgs_subtitle" => "PGS", "dvd_subtitle" => "DVD", "dvb_subtitle" => "DVB", null => null, _ => Codec.ToUpperInvariant(),
    };
}

/// <summary>Was jemand am Player bedient. Bei einer Watch Party gilt das für alle und geht deshalb erst an die Gruppe.</summary>
public abstract record PlayerWish
{
    public sealed record Pause(bool IsPaused) : PlayerWish;
    public sealed record Seek(double Seconds) : PlayerWish;
    public sealed record Speed : PlayerWish;
}

/// <summary>Verbindet Jellyfin mit libmpv: startet Titel, meldet den Fortschritt und räumt auf. Läuft auf dem Thread der Oberfläche.</summary>
public sealed class PlaybackController
{
    /// <summary>Alles außer der laufenden Zeit.</summary>
    public event Action? Changed;
    public event Action? TimeChanged;
    public event Action? ProgressSaved;
    /// <summary>Der Player ist zu, es läuft nichts mehr.</summary>
    public event Action? Stopped;
    /// <summary>Start, Pause und Stopp für die Tracker, mit dem Fortschritt in Prozent.</summary>
    public event Action<TrackingEvent, JellyfinItem, double, JellyfinClient>? Tracking;

    public JellyfinItem? Item { get; private set; }
    public PlaybackPlan? Plan { get; private set; }
    /// <summary>Alles, was der Server zum laufenden Titel weiß. Kommt kurz nach dem Start.</summary>
    public JellyfinItem? Details { get; private set; }
    public event Action? DetailsLoaded;
    /// <summary>Ob der laufende Titel ein Anime ist. Bei Folgen weiß das oft nur die Serie, deshalb steht es erst nach einem Moment fest.</summary>
    public bool IsAnime { get; private set; }

    private async void FindAnime(JellyfinItem item, JellyfinClient client)
    {
        IsAnime = item.Kind != ItemKind.Channel && AppModel.Shared.IsAnime(item);
        if (IsAnime || item.Kind == ItemKind.Channel) return;
        try
        {
            var whole = await AppModel.Shared.Characters.Recognize(await client.Item(item.SeriesId ?? item.Id), client);
            if (Item?.Id != item.Id || !AppModel.Shared.IsAnime(whole)) return;
            IsAnime = true;
            Changed?.Invoke();
        }
        catch (Exception error) when (error is JellyfinException or OperationCanceledException) { }
    }
    /// <summary>Alle Quellen des Titels. Ist eine gewählt, nennt der Server beim Abspielen nur noch diese, die ganze Liste steht dann in den Angaben zum Titel.</summary>
    public IReadOnlyList<JellyfinMediaSource> Versions => AddonLibrary.OwnsFile(Plan?.Source.Id) ? Plan!.Versions : Details?.MediaSources is { } all && all.Count > (Plan?.Versions.Count ?? 0) ? all : Plan?.Versions ?? [];
    /// <summary>Kapitel vom Server, sonst aus der Datei. Gibt es keine, stehen hier feste Abschnitte.</summary>
    public IReadOnlyList<Chapter> Chapters { get; private set; } = [];
    public bool HasChapters { get; private set; }
    /// <summary>Der Weg, über den der Film gerade läuft.</summary>
    public StreamCandidate? Active { get; private set; }
    public TranscodeSelection Selection { get; private set; } = new();
    public string? Failure { get; private set; }
    /// <summary>Kurzer Hinweis über dem Bild, zum Beispiel wenn Spulen nicht geht.</summary>
    public string? Notice { get; private set; }
    public bool IsFinished { get; private set; }
    public Upscaling Upscaling { get; private set; }
    public bool PassesAudioThrough { get; private set; }
    /// <summary>Dolby Atmos geht gerade von selbst unverändert an das Ausgabegerät.</summary>
    public bool PassesAtmos => _atmosCodec is not null;
    private string? _atmosCodec;
    /// <summary>Datei, in die diese App den Sender gerade mitschneidet.</summary>
    public string? Recording { get; private set; }
    public DtsOutput Dts { get; private set; }
    /// <summary>Lautsprecher, Upmix, Stimmen und Nachtmodus.</summary>
    public AudioShape Shape => _settings.Shape;
    /// <summary>Intro, Rückblick und Abspann, vom Server oder aus den Namen der Kapitel.</summary>
    public IReadOnlyList<SkipPart> Parts { get; private set; } = [];
    private List<SkipPart> _serverParts = [];
    private readonly HashSet<SkipPart> _skipped = [];
    /// <summary>Hinter dem Abspann kommt die nächste Folge.</summary>
    public event Action<SkipPart>? NextWanted;
    public StreamQuality Quality { get; private set; }
    public BufferSize Buffer { get; private set; } = BufferSize.Normal;
    public double Speed { get; private set; } = 1;
    public double Volume { get; private set; } = 100;
    public bool IsMuted { get; private set; }
    public bool IsPaused { get; private set; }
    public bool HasPicture { get; private set; }
    public bool IsSeeking { get; private set; }
    public bool IsBuffering { get; private set; }
    public bool IsSeekable { get; private set; } = true;
    public double Position { get; private set; }
    public IReadOnlyList<Track> AudioTracks { get; private set; } = [];
    public IReadOnlyList<Track> SubtitleTracks { get; private set; } = [];

    /// <summary>Geladene Titel spielt die App ohne Server.</summary>
    public IOfflineLibrary? Offline { get; set; }

    /// <summary>true: Die Watch Party kümmert sich darum, der Player macht selbst nichts.</summary>
    public Func<PlayerWish, bool>? Wishes { get; set; }
    /// <summary>Der nächste Titel bleibt am Anfang stehen, bis alle so weit sind.</summary>
    public bool StartsPaused { get; set; }

    private Mpv? _mpv;
    private PlayerSettings _settings = new();
    /// <summary>Der Server prüft die Quelle erst beim Öffnen. Eine Probe vorab würde diese Prüfung starten und gleich wieder abbrechen.</summary>
    private bool _isPatient;
    private JellyfinClient? _client;
    /// <summary>Zählt jeden Start und Stopp mit. So erkennt ein laufender Start, dass er überholt ist.</summary>
    private int _generation;
    private bool _hasReportedStart;
    private bool _isOpening;
    private int _retries;
    private DateTime _retriedAt;
    private double _engineDuration;
    private List<(double, string?, string?)> _fileChapters = [];
    private double _cacheEnd;
    /// <summary>Ein geöffneter Sender, den der Server noch nicht als laufend kennt. Den muss die App selbst wieder freigeben.</summary>
    private string? _openChannel;
    /// <summary>Läuft gerade die Umrechnung von DTS in Dolby Digital, und für welche Spur.</summary>
    private int? _dolbyTrack;
    /// <summary>Das Ausgabegerät nimmt kein Dolby Digital an. Gilt, bis die App oder die Einstellung neu startet.</summary>
    private bool _isDolbyRefused;
    private AudioOutput.Support _output = AudioOutput.Support.None;
    private DispatcherTimer? _progress;
    private TrackingEvent _lastTracked = TrackingEvent.Stop;
    private TaskCompletionSource<string?>? _loading;
    private string? _outputGamma;
    private string? _outputFormat;
    private int _outputChannels;
    private (int Width, int Height) _videoSize;
    private (int Width, int Height) _screenSize;
    /// <summary>Der Grafikchip kam mit der Hochskalierung nicht hinterher.</summary>
    private bool _isTooSlow;
    private (DateTime Since, double Dropped) _drops;
    private string? _dolbyVision;
    private string? _sourceGamma;
    /// <summary>Zahlen für die Anzeige über dem Film. Sie ändern sich ständig, deshalb meldet der Player sie nicht eigens.</summary>
    private readonly Dictionary<string, string> _numbers = [];
    private static readonly string[] Numbers = ["video-bitrate", "audio-bitrate", "cache-speed", "container-fps", "hwdec-current", "video-format", "demuxer-cache-duration"];
    /// <summary>Der Ton wird gerade für die gewählten Lautsprecher umgerechnet.</summary>
    private bool _convertsSound;
    private string _filters = "";
    private double _lost;

    // Videofläche

    /// <summary>Rechner ohne Tonausgang, etwa in der Cloud, prüfen mit <c>PLUUU_TON=null</c>. Gilt nur mit eigenem Datenordner.</summary>
    private static readonly string Output = Folders.IsTest && Environment.GetEnvironmentVariable("PLUUU_TON") is { Length: > 0 } wanted ? wanted : "wasapi";

    /// <summary>Startet libmpv in der Videofläche des Fensters.</summary>
    public void Attach(nint window)
    {
        _ = Detach();
        var mpv = new Mpv(
        [
            ("wid", window.ToString()), ("config", "no"), ("terminal", "no"), ("osc", "no"), ("osd-level", "0"), ("load-scripts", "no"), ("ytdl", "no"),
            ("input-default-bindings", "no"), ("input-vo-keyboard", "no"), ("input-cursor", "no"), ("input-media-keys", "yes"),
            // gpu-next beherrscht HDR10 und rechnet Dolby Vision um.
            ("vo", "gpu-next"), ("gpu-api", "d3d11"), ("hwdec", "auto-safe"), ("target-colorspace-hint", "auto"),
            ("idle", "yes"), ("keep-open", "yes"), ("force-window", "no"), ("ao", Output), ("audio-channels", "auto-safe"), ("volume-max", "100"),
            ("cache", "yes"), ("demuxer-cache-dir", Folders.Create(Path.Combine(Folders.Cache, "Vorrat"))), ("demuxer-max-bytes", "200MiB"), ("demuxer-max-back-bytes", "100MiB"), ("network-timeout", "30"),
            // Ohne Prüfung des Zertifikats könnte jemand im selben Netz das Token mitlesen.
            ("tls-verify", "yes"), ("user-agent", $"PluuuPlayer/{AppInfo.Version}"),
            ("subs-fallback", "no"), ("sub-auto", "no"), ("sub-font", "Segoe UI"), ("sub-bold", "yes"), ("sub-ass-override", "no"),
            ("screenshot-directory", Folders.Cache), ("media-controls", "yes"),
        ]);
        _mpv = mpv;
        // Am Ende eines Films hält libmpv von selbst an. Der nächste Player beginnt trotzdem ohne Pause.
        (IsPaused, IsMuted, IsSeeking, IsBuffering, IsSeekable) = (false, false, false, false, true);
        mpv.PropertyChanged += (name, value) => Dispatcher.UIThread.Post(() => { if (_mpv == mpv) PropertyChanged(name, value); });
        mpv.FileLoaded += () =>
        {
            // Hier nachgefragt statt zugehört: Haben zwei Folgen dieselben Kapitel, meldet libmpv beim Wechsel keine Änderung.
            var chapters = mpv.Get("chapter-list");
            Dispatcher.UIThread.Post(() =>
            {
                if (_mpv != mpv) return;
                ReadFileChapters(chapters);
                ReadChapters();
                _loading?.TrySetResult(null);
            });
        };
        mpv.FileEnded += error => Dispatcher.UIThread.Post(() => { if (_mpv == mpv) FileEnded(error); });
        mpv.PlaybackRestarted += () => Dispatcher.UIThread.Post(() =>
        {
            if (_mpv != mpv || _isOpening && _loading is { Task.IsCompleted: false }) return;
            HasPicture = true;
            FitAudio(mpv);
            Changed?.Invoke();
        });
        if (AppInfo.IsVerbose) mpv.Logged += Console.WriteLine;
        // Erst zuhören, dann fragen. Andersherum ginge der erste Stand manchmal verloren.
        foreach (var name in new[] { "time-pos", "duration", "demuxer-cache-time", "volume", "speed", "frame-drop-count" }) mpv.ObserveNumber(name);
        foreach (var name in new[] { "pause", "mute", "seeking", "paused-for-cache", "eof-reached", "seekable" }) mpv.ObserveFlag(name);
        foreach (var name in new[] { "track-list", "video-target-params/gamma", "video-params/gamma", "audio-out-params/format", "audio-out-params/channel-count", "video-params/w", "video-params/h", "osd-width", "osd-height" })
            mpv.ObserveText(name);
        foreach (var name in Numbers) mpv.ObserveText(name);
    }

    /// <summary>Geänderte Einstellungen gelten auch für den laufenden Film.</summary>
    public void Adopt(PlayerSettings settings)
    {
        var isNew = settings.Shape != _settings.Shape;
        _settings = settings;
        if (isNew && Item is not null && _mpv is { } mpv) ApplyAudio(mpv);
        if (Item is not null) Changed?.Invoke();
    }

    /// <summary>Fertig, sobald libmpv die Videofläche losgelassen hat.</summary>
    public Task Detach()
    {
        var old = _mpv;
        _mpv = null;
        old?.Dispose();
        return old?.Ended ?? Task.CompletedTask;
    }

    // Starten und stoppen

    public async Task Start(JellyfinItem item, string? version, JellyfinClient client, PlayerSettings settings, bool fromBeginning, bool isPatient = false)
    {
        // Die nächste Folge läuft möglichst in derselben Qualität und Sprache weiter.
        var previous = item.SeriesId is not null && item.SeriesId == Item?.SeriesId ? Plan?.Source : null;
        Track(TrackingEvent.Stop);
        FinishReporting();
        var current = ++_generation;
        (Quality, Buffer, Dts) = (settings.Quality, settings.Buffer, settings.Dts);
        (_client, Item, _settings, _retries, _isPatient) = (client, item, settings, 0, isPatient);
        (Position, _engineDuration, HasPicture, IsFinished, Failure, _isTooSlow, _drops) = (0, 0, false, false, null, false, default);
        PassesAudioThrough = settings.PassesAudioThrough;
        (Details, Chapters, HasChapters, _fileChapters) = (null, [], false, []);
        (Parts, _serverParts) = ([], []);
        _skipped.Clear();
        _pausedAt = 0;
        SetDelays(0, 0);
        LoadDetails(item, client);
        FindAnime(item, client);
        LoadParts(item, client);
        if ((settings.DetectsAtmos || settings.Shape.Layout == AudioLayout.Atmos) && !settings.PassesAudioThrough) _output = await AudioOutput.Ask();
        if (current != _generation) return;
        var local = version is null ? Offline?.Plan(item) : null;
        // Ohne Verbindung würde die Frage nach dem Genre der Serie nur aufhalten.
        Upscaling = local is null ? await PreferredUpscaling(item, client, settings) : settings.Upscaling;
        if (current != _generation) return;
        var resume = (local is null ? null : Offline?.Position(item, client)) ?? item.ResumeSeconds;
        await Open(version, previous, new TranscodeSelection(), fromBeginning ? 0 : resume, local);
    }

    /// <summary>Beschreibung, Rollen und Kapitel. Listen liefern das nicht mit, und der Film soll nicht darauf warten.</summary>
    private async void LoadDetails(JellyfinItem item, JellyfinClient client)
    {
        if (item.Kind == ItemKind.Channel) return;
        try
        {
            var details = await client.Item(item.Id);
            if (Item?.Id != item.Id) return;
            Details = details;
        }
        // Ohne Verbindung reicht, was schon bekannt ist.
        catch (Exception error) when (error is JellyfinException or OperationCanceledException) { return; }
        ReadChapters();
        DetailsLoaded?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Intro und Abspann, wie der Server sie kennt.</summary>
    private async void LoadParts(JellyfinItem item, JellyfinClient client)
    {
        if (item.Kind == ItemKind.Channel) return;
        List<SkipPart> found;
        try { found = await client.SkipParts(item); }
        catch (Exception error) when (error is JellyfinException or HttpRequestException or OperationCanceledException) { return; }
        if (Item?.Id != item.Id) return;
        _serverParts = found;
        ReadParts();
    }

    private void ReadParts() => Parts = _serverParts.Count > 0 ? _serverParts : HasChapters ? SkipParts.FromChapters(Chapters, Duration) : [];

    private SkipMode Mode(SkipKind kind) => kind is SkipKind.Outro or SkipKind.Preview ? _settings.Outro : _settings.Intro;

    /// <summary>Der Teil, den man gerade überspringen kann.</summary>
    public SkipPart? Skippable => HasPicture && !IsFinished && SkipParts.Current(Parts, Position) is { } part && Mode(part.Kind) != SkipMode.Off ? part : null;

    private bool LeadsOn(SkipPart part) => part.Kind == SkipKind.Outro && Duration > 0 && part.End > Duration - 20 && Item?.Kind == ItemKind.Episode && _settings.PlaysNextEpisode;

    public string SkipLabel(SkipPart part) => LeadsOn(part) ? "Nächste Folge" : part.Kind.Label();

    public void JumpOver(SkipPart part)
    {
        _skipped.Add(part);
        if (LeadsOn(part) && NextWanted is { } wanted)
        {
            wanted(part);
            return;
        }
        if (Mode(part.Kind) == SkipMode.Automatic) Say(part.Kind.Label().Replace("überspringen", "übersprungen"));
        SeekTo(part.End);
    }

    private void ReadChapters()
    {
        if (IsLive || Item is null || _client is not { } client)
        {
            (Chapters, HasChapters) = ([], false);
            return;
        }
        var found = Details is null ? [] : client.Chapters(Details, Duration);
        if (found.Count == 0) found = JellyfinKit.Chapters.Tidy(_fileChapters, Duration);
        HasChapters = found.Count > 0;
        if (!HasChapters) found = JellyfinKit.Chapters.Sections(Duration);
        if (!found.SequenceEqual(Chapters)) Chapters = found;
        ReadParts();
    }

    /// <summary>Ein Kapitel weiter oder zurück.</summary>
    public void SkipChapter(int direction)
    {
        if (JellyfinKit.Chapters.Step(Chapters, Position, direction) is not { } start) return;
        SeekTo(start);
        if (HasChapters && JellyfinKit.Chapters.Current(Chapters, start) is >= 0 and var number) Say(Chapters[number].Title);
    }

    /// <summary>Wechselt auf eine andere Fassung des Films und bleibt an derselben Stelle.</summary>
    public Task SelectVersion(string? id) => id == Plan?.Source.Id ? Task.CompletedTask : Open(id, null, new TranscodeSelection(), Position);

    /// <summary>Die Qualität wurde gerade umgestellt. Sobald es läuft, steht da, was daraus wurde.</summary>
    private bool _asksAboutQuality;

    /// <summary>Wechselt zwischen Original und einer kleineren Fassung und bleibt an derselben Stelle.</summary>
    public Task SetQuality(StreamQuality quality)
    {
        if (quality == Quality) return Task.CompletedTask;
        Quality = quality;
        _asksAboutQuality = true;
        return Active?.Method == StreamMethod.Local ? Task.CompletedTask : Open(IsLive ? null : Plan?.Source.Id, null, new TranscodeSelection(), Position);
    }

    /// <summary>Wechselt Tonspur oder Untertitel, wenn der Server den Film umwandelt.</summary>
    public Task Select(TranscodeSelection selection) => selection == Selection ? Task.CompletedTask : Open(Plan?.Source.Id, null, selection, Position);

    /// <summary>Öffnet den Film und probiert dabei alle Wege der Reihe nach, bis einer läuft.</summary>
    private async Task Open(string? version, JellyfinMediaSource? like, TranscodeSelection selection, double position, PlaybackPlan? local = null)
    {
        if (Item is not { } item || _client is not { } client || _mpv is not { } mpv) return;
        var current = ++_generation;
        StopRecording();
        FinishReporting();
        _loading?.TrySetCanceled();
        // Schließt man den Film, bevor er läuft, bleibt die gemerkte Stelle auf dem Server so erhalten.
        Position = position;
        (Selection, Failure, Notice, IsFinished, Speed, HasPicture, _isOpening) = (selection, null, null, false, 1, false, true);
        (AudioTracks, SubtitleTracks, _outputFormat, _outputGamma, _dolbyVision) = ([], [], null, null, null);
        Changed?.Invoke();
        try
        {
            // Der Anschluss vom letzten Sender muss erst frei sein. Viele Anbieter erlauben nur einen zur selben Zeit.
            if (item.Kind == ItemKind.Channel) await Task.WhenAny(Reported, Task.Delay(4000));
            if (current != _generation) return;
            // Die nächste Folge hat die App schon vorbereitet, während die letzte noch lief.
            var ready = local is null && version is null && selection == new TranscodeSelection() ? await TakePreparation(item, like) : null;
            if (current != _generation) return;
            var plan = local ?? ready?.Plan ?? await RequestPlan(client, item, version, like, selection, new StreamOptions(Quality), current);
            if (plan is null) return;
            var support = ready is not null ? ready.Support : plan.Source.IsLive || _isPatient ? [] : await StreamProbe.Support(plan.Candidates);
            if (current != _generation) return;
            Plan = plan;
            var candidates = plan.Ordered(support);
            // Eine Auswahl für den Server gilt nur in dessen umgewandelter Fassung.
            if (selection != new TranscodeSelection() && candidates.Any(way => way.Method == StreamMethod.Transcode))
                candidates.RemoveAll(way => way.Method != StreamMethod.Transcode);

            foreach (var candidate in candidates)
            {
                if (await Attempt(mpv, plan, candidate, position, client, current) is not { } isRunning) return;
                if (!isRunning) continue;
                if (item.Kind != ItemKind.Channel && plan.QualityNote(Quality, candidate.Method, _asksAboutQuality) is { } note) Say(note);
                _asksAboutQuality = false;
                return;
            }
            // Vielleicht ist die vorbereitete Quelle inzwischen abgelaufen. Dann noch einmal ganz frisch.
            if (ready is not null)
            {
                await Open(null, like, selection, position);
                return;
            }
            // Letzter Ausweg: Der Server soll den Titel in das Format umwandeln, das überall läuft.
            if (local is null)
            {
                await ReleaseChannel();
                if (current != _generation) return;
                var other = await RequestPlan(client, item, item.Kind == ItemKind.Channel ? null : plan.Source.Id, null, selection, new StreamOptions(Quality, ForcesTranscode: true), current);
                if (other is null) return;
                if (other.Candidates.FirstOrDefault(way => way.Method == StreamMethod.Transcode) is { } way)
                {
                    Plan = other;
                    if (await Attempt(mpv, other, way, position, client, current) is not { } isRunning || isRunning) return;
                }
            }
            Failure = IsLive ? "Dieser Sender liefert gerade kein Bild. Probier einen anderen oder versuch es später noch einmal."
                : JellyfinException.NotPlayable("Keine der Quellen hat geantwortet").Message;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (current != _generation) return;
            Failure = item.Kind == ItemKind.Channel && error is JellyfinException { Status: >= 409 }
                ? "Der Server konnte den Sender nicht öffnen. Vielleicht läuft über diesen Anschluss schon ein anderer Sender, oder der Anbieter antwortet nicht." : Formats.ErrorText(error);
        }
        await ReleaseChannel();
        if (current != _generation) return;
        _isOpening = false;
        Changed?.Invoke();
    }

    /// <summary>Fragt den Server nach den Wegen zum Titel. null, wenn inzwischen etwas anderes laufen soll.</summary>
    private async Task<PlaybackPlan?> RequestPlan(
        JellyfinClient client, JellyfinItem item, string? version, JellyfinMediaSource? like, TranscodeSelection selection, StreamOptions options, int current)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var plan = await client.PlaybackPlan(item.Id, version, like, selection, options);
                if (current == _generation)
                {
                    _openChannel = plan.Source.LiveStreamId;
                    return plan;
                }
                // Wer schon weitergeschaltet hat, darf den alten Sender nicht belegt lassen.
                if (plan.Source.LiveStreamId is { } id) await Quietly(client.CloseLiveStream(id));
                return null;
            }
            // Der Anschluss braucht manchmal einen Moment, bis er wieder frei ist.
            catch (JellyfinException error) when (item.Kind == ItemKind.Channel && error.Status >= 409 && attempt == 0)
            {
                await Task.Delay(1500);
                if (current != _generation) return null;
            }
        }
    }

    /// <summary>Probiert einen Weg. null, wenn inzwischen etwas anderes laufen soll.</summary>
    private async Task<bool?> Attempt(Mpv mpv, PlaybackPlan plan, StreamCandidate candidate, double position, JellyfinClient client, int current)
    {
        Prepare(mpv, plan, candidate, position);
        var loading = _loading = new TaskCompletionSource<string?>();
        mpv.Command("loadfile", candidate.Url, "replace");
        // Ein Sender, der nichts schickt, soll nicht ewig aufhalten. Beim Umwandeln braucht der Server für das erste Stück länger.
        if (plan.Source.IsLive && await Task.WhenAny(loading.Task, Task.Delay(TimeSpan.FromSeconds(candidate.Method == StreamMethod.Transcode ? 40 : 15))) != loading.Task)
        {
            if (current != _generation) return null;
            loading.TrySetResult("Keine Antwort");
            mpv.Command("stop");
        }
        var error = await loading.Task;
        if (current != _generation) return null;
        if (error is not null) return false;
        Active = candidate;
        _isOpening = false;
        AddExternalSubtitles(mpv, plan, client, current);
        StartReporting(plan, candidate.Method, client);
        Track(TrackingEvent.Start);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Gibt einen Sender frei, der geöffnet wurde, aber nie lief. Läuft er, erledigt das die Meldung zum Schluss.</summary>
    private Task ReleaseChannel()
    {
        if (_openChannel is not { } id || _client is not { } client) return Task.CompletedTask;
        _openChannel = null;
        return Quietly(client.CloseLiveStream(id));
    }

    private static async Task Quietly(Task request)
    {
        try { await request; }
        catch (Exception error) when (error is JellyfinException or HttpRequestException or OperationCanceledException) { }
    }

    private void Prepare(Mpv mpv, PlaybackPlan plan, StreamCandidate candidate, double position)
    {
        var isLive = plan.Source.IsLive;
        mpv.Command("change-list", "http-header-fields", "clr", "");
        foreach (var (name, value) in candidate.Headers) mpv.Command("change-list", "http-header-fields", "append", $"{name}: {value}");
        mpv.Set("start", position > 5 && !isLive ? position.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "none");
        mpv.Set("force-media-title", Item?.SeriesName is { } series ? $"{series} – {Item.Title}" : Item?.Title ?? "");
        // Beim Fernsehen lässt sich so weit zurückspulen, wie der Zwischenspeicher reicht, etwa zehn Minuten.
        mpv.Set("demuxer-max-back-bytes", isLive ? "600MiB" : "100MiB");
        // Der Puffer: so viel lädt der Player voraus, und so viele Sekunden müssen da sein, bevor es losgeht oder nach einem Aussetzer weitergeht.
        var startSeconds = Buffer.Limits().StartSeconds;
        var (megabytes, seconds, usesDisk) = Need(plan, candidate.Method);
        mpv.Set("demuxer-max-bytes", $"{megabytes}MiB");
        mpv.Set("cache-on-disk", usesDisk);
        // Auf der Festplatte zählt libmpv keine Megabyte, dort begrenzt nur die Zeit. 0: ohne Grenze.
        mpv.Set("cache-secs", seconds > 0 ? seconds : 3_600_000);
        _isOnDisk = usesDisk;
        mpv.Set("cache-pause-initial", candidate.Method != StreamMethod.Local);
        // Einem Sender fehlt die Zukunft, er kann nur wenig vorhalten.
        mpv.Set("cache-pause-wait", isLive ? Math.Min(startSeconds, 4) : startSeconds);
        mpv.Set("force-seekable", isLive);
        mpv.Set("network-timeout", _isPatient ? 600 : 30);
        mpv.Set("alang", Codes(_settings.AudioLanguage));
        mpv.Set("slang", Codes(_settings.SubtitleLanguage));
        // Bei Dateien auf dem Server sind die Spuren sicher bekannt, da läuft gleich die beste. Sonst entscheidet sich das, sobald die Datei offen ist.
        var known = candidate.Method == StreamMethod.Transcode || plan.Source.Protocol != "File" ? [] : plan.Source.AudioStreams.Where(stream => stream.IsExternal != true).ToList();
        var better = AudioTrack.Better(null, _settings.AudioLanguage, known.Select((stream, index) => new AudioTrack(
            index + 1, stream.Language, stream.Codec?.ToLowerInvariant() ?? "", stream.AudioSpatialFormat == "DolbyAtmos" ? "Atmos" : stream.Profile, stream.Channels ?? 0, stream.IsDefault == true,
            AudioTrack.IsSpecialName(stream.Title) || AudioTrack.IsSpecialName(stream.DisplayTitle))).ToList());
        mpv.Set("aid", better?.ToString() ?? "auto");
        _choosesAudio = better is null && candidate.Method != StreamMethod.Transcode && !isLive;
        mpv.Set("sid", "auto");
        mpv.Set("speed", 1);
        mpv.Set("pause", StartsPaused);
        (_dolbyTrack, _filters) = (null, "");
        mpv.Set("af", "");
        ApplyAudio(mpv);
        ApplyUpscaling(mpv);

        // Dateien nennen Deutsch mal "de", mal "ger", mal "deu".
        static string Codes(string language) => language switch
        {
            "" => "", "de" => "de,ger,deu,german,deutsch", "en" => "en,eng", "fr" => "fr,fre,fra", "es" => "es,spa", "it" => "it,ita", "ja" => "ja,jpn",
            "ko" => "ko,kor", "tr" => "tr,tur", "pl" => "pl,pol", "ru" => "ru,rus", _ => language,
        };
    }

    /// <summary>Lädt Untertitel-Dateien selbst. So geht das Token nur an den eigenen Server und nie an fremde Quellen.</summary>
    private async void AddExternalSubtitles(Mpv mpv, PlaybackPlan plan, JellyfinClient client, int current)
    {
        var number = 0;
        foreach (var subtitle in plan.ExternalSubtitles)
        {
            var file = subtitle.Url.Contains("://") ? await ExternalFiles.Fetch(client, subtitle, number++) : subtitle.Url;
            if (current != _generation) return;
            if (file is null) continue;
            var matches = _settings.SubtitleLanguage.Length > 0 && !SubtitleTracks.Any(track => track.IsSelected)
                && string.Equals(VersionInfo.LanguageCode(subtitle.Language), _settings.SubtitleLanguage, StringComparison.OrdinalIgnoreCase);
            mpv.Command("sub-add", file, matches ? "select" : "auto", subtitle.Title ?? "", subtitle.Language ?? "");
        }
    }

    public void Stop()
    {
        Track(TrackingEvent.Stop);
        _generation++;
        StopRecording();
        FinishReporting();
        _loading?.TrySetCanceled();
        _mpv?.Command("stop");
        (Item, Plan, Active, Failure, Notice, IsFinished, _isOpening) = (null, null, null, null, null, false, false);
        (Details, Chapters, HasChapters, _fileChapters) = (null, [], false, []);
        (_preparation, _upcoming) = (null, null);
        Stopped?.Invoke();
    }

    private void FileEnded(string? error)
    {
        if (_loading is { Task.IsCompleted: false } loading)
        {
            loading.TrySetResult(error ?? "Leere Datei");
            return;
        }
        if (_isOpening || Item is null) return;
        Interrupted();
    }

    /// <summary>Der Film ist zu Ende oder die Verbindung ist abgerissen.</summary>
    private void Interrupted()
    {
        var isCut = !IsLive && Duration > 0 && Position < Duration - Math.Max(60, Duration * 0.05);
        if (!IsLive && !isCut)
        {
            Track(TrackingEvent.Stop);
            Position = Duration;
            IsFinished = true;
            Changed?.Invoke();
            return;
        }
        if (_retries >= 4)
        {
            Failure = IsLive ? "Der Sender liefert kein Bild mehr. Versuch es später noch einmal." : "Die Verbindung zur Quelle ist abgerissen.";
            Changed?.Invoke();
            return;
        }
        _retriedAt = DateTime.UtcNow;
        var (current, at) = (_generation, IsLive ? 0 : Position);
        DispatcherTimer.RunOnce(() =>
        {
            if (current == _generation) _ = Open(IsLive ? null : Plan?.Source.Id, null, Selection, at);
        }, TimeSpan.FromSeconds(++_retries));
    }

    /// <summary>
    /// Speichert die letzten Sekunden samt Ton aus dem Zwischenspeicher in eine Datei, für die Liederkennung. Öffnet dafür keine zweite Verbindung.
    /// </summary>
    public async Task<bool> SaveSound(string file, double seconds)
    {
        if (_mpv is not { } mpv || !HasPicture || ActiveAudio is null) return false;
        string At(double time) => Math.Max(time, 0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        // Kurz nach dem Start oder dem Spulen ist hinter der Stelle noch nichts da. Dann zählt, was als Nächstes kommt.
        var end = Position;
        var start = end - seconds;
        File.Delete(file);
        var isDone = await mpv.Run("dump-cache", At(start), At(end), file);
        if (isDone && new FileInfo(file) is { Exists: true, Length: > 20_000 }) return true;
        File.Delete(file);
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        return _mpv == mpv && await mpv.Run("dump-cache", At(Position - seconds), At(Position), file) && File.Exists(file);
    }

    /// <summary>Schneidet einen Sender in eine Datei auf diesem PC mit, ohne ihn ein zweites Mal zu öffnen.</summary>
    public void StartRecording(string file)
    {
        if (_mpv is not { } mpv || !IsLive || !HasPicture) return;
        mpv.Set("stream-record", file);
        Recording = file;
        Changed?.Invoke();
    }

    public void StopRecording()
    {
        if (Recording is null) return;
        _mpv?.Set("stream-record", "");
        Recording = null;
        Changed?.Invoke();
    }

    // Nächste Folge vorbereiten

    private sealed record Ready(PlaybackPlan Plan, Dictionary<StreamCandidate, RangeSupport> Support);

    /// <summary>Wege zur nächsten Folge, geholt und geprüft, während die laufende noch spielt.</summary>
    private sealed record Preparation(string Item, string? Like, StreamQuality Quality, DateTime Since, Task<Ready?> Result)
    {
        /// <summary>Adressen von Online-Quellen gelten nicht ewig.</summary>
        public bool IsFresh => DateTime.UtcNow - Since < TimeSpan.FromMinutes(15);
    }

    private (string After, JellyfinItem Item)? _upcoming;
    private Preparation? _preparation;
    private DateTime _searchedNext;

    /// <summary>Läuft mit der Uhr des Films mit. Kurz nach dem Start sucht es die nächste Folge, in den letzten zehn Minuten auch ihre Quelle.</summary>
    private void PrepareNext()
    {
        if (Item is not { } item || _client is not { } client || IsPaused || IsFinished || Duration <= 0 || Active is null or { Method: StreamMethod.Local }) return;
        var mix = AppModel.Shared.Mix is { } known && known.Contains(item.Id) ? known : null;
        if (item.Kind != ItemKind.Episode && mix is null) return;
        var next = mix is not null ? mix.After(item.Id) : _upcoming is { } upcoming && upcoming.After == item.Id ? upcoming.Item : null;
        if (next is null)
        {
            if (mix is null && DateTime.UtcNow - _searchedNext > TimeSpan.FromMinutes(1)) SearchNext(item, client);
            return;
        }
        if (Duration - Position > 600 || Offline?.Plan(next) is not null) return;
        var like = next.SeriesId is not null && next.SeriesId == item.SeriesId ? Plan?.Source : null;
        if (_preparation is { IsFresh: true } ready && ready.Item == next.Id && ready.Like == like?.Id && ready.Quality == Quality) return;
        _preparation = new Preparation(next.Id, like?.Id, Quality, DateTime.UtcNow, Prepare(client, next, like, Quality));
    }

    private async void SearchNext(JellyfinItem item, JellyfinClient client)
    {
        _searchedNext = DateTime.UtcNow;
        try { if (await client.NextEpisode(item) is { } found && Item?.Id == item.Id) _upcoming = (item.Id, found); }
        catch (Exception error) when (error is JellyfinException or HttpRequestException or OperationCanceledException) { /* In einer Minute noch einmal. */ }
    }

    private static async Task<Ready?> Prepare(JellyfinClient client, JellyfinItem next, JellyfinMediaSource? like, StreamQuality quality)
    {
        try
        {
            var plan = await client.PlaybackPlan(next.Id, null, like, new TranscodeSelection(), new StreamOptions(quality));
            return plan.Source.IsLive ? null : new Ready(plan, await StreamProbe.Support(plan.Candidates));
        }
        // Dann fragt die App erst beim Umschalten.
        catch (Exception error) when (error is JellyfinException or HttpRequestException or OperationCanceledException) { return null; }
    }

    /// <summary>Jede Vorbereitung gilt nur einmal.</summary>
    private async Task<Ready?> TakePreparation(JellyfinItem item, JellyfinMediaSource? like)
    {
        var known = _preparation;
        _preparation = null;
        return known is { IsFresh: true } && known.Item == item.Id && known.Like == like?.Id && known.Quality == Quality ? await known.Result : null;
    }

    public async Task<JellyfinItem?> NextEpisode()
    {
        if (Item is not { } item || _client is not { } client) return null;
        if (AppModel.Shared.Mix is { } mix && mix.Contains(item.Id)) return mix.After(item.Id);
        if (_upcoming is { } known && known.After == item.Id) return known.Item;
        try { return await client.NextEpisode(item); }
        catch (JellyfinException) { return Offline?.EpisodeAfter(item); }
    }

    // Steuerung

    /// <summary>Länge des Films. Kennt der Player sie nicht, gilt die Angabe des Servers.</summary>
    public double Duration => _engineDuration > 0 ? _engineDuration
        : Plan?.Source.RunTimeTicks is { } ticks ? Ticks.Seconds(ticks) : Item?.RuntimeSeconds ?? 0;

    public bool IsBusy => Failure is null && (!HasPicture || IsBuffering || IsSeeking);

    public void TogglePause() => SetPaused(!IsPaused);

    public void SetPaused(bool isPaused)
    {
        if (Wishes?.Invoke(new PlayerWish.Pause(isPaused)) != true) ApplyPause(isPaused);
    }

    /// <summary>Hält an oder spielt weiter, ohne die Watch Party zu fragen.</summary>
    public void ApplyPause(bool isPaused)
    {
        // Am Ende stehen geblieben: noch einmal von vorn.
        if (!isPaused && IsFinished) ApplySeek(0);
        _mpv?.Set("pause", isPaused);
    }

    private long _pausedAt;

    /// <summary>Nach einer längeren Pause ein Stück zurück, damit man wieder hineinfindet. In der Watch Party bestimmt das die Gruppe.</summary>
    private void NotePause(bool isPaused)
    {
        var since = _pausedAt;
        _pausedAt = isPaused ? Environment.TickCount64 : 0;
        if (isPaused || since == 0 || Environment.TickCount64 - since < 20_000 || _settings.RewindsAfterPause == 0 || IsLive || IsFinished || !IsSeekable || AppModel.Shared.Party.IsActive) return;
        ApplySeek(Math.Max(Position - _settings.RewindsAfterPause, 0));
    }

    /// <summary>Verschiebt Ton oder Untertitel gegen das Bild, in Sekunden. Gilt für diesen Titel.</summary>
    public double AudioDelay { get; private set; }
    public double SubtitleDelay { get; private set; }

    public void SetDelays(double audio, double subtitles)
    {
        (AudioDelay, SubtitleDelay) = (Math.Round(Math.Clamp(audio, -10, 10), 2), Math.Round(Math.Clamp(subtitles, -60, 60), 2));
        _mpv?.Set("audio-delay", AudioDelay);
        _mpv?.Set("sub-delay", SubtitleDelay);
        Changed?.Invoke();
    }

    /// <summary>Öffnet den Titel an derselben Stelle neu, zum Beispiel weil der Server einen Untertitel dazubekommen hat.</summary>
    public Task Reload() => Open(Plan?.Source.Id, null, Selection, Position);

    public void Skip(double seconds)
    {
        if (!CheckSeekable()) return;
        if (Wishes?.Invoke(new PlayerWish.Seek(Math.Max(Position + seconds, 0))) == true) return;
        // Schnelle Sprünge hintereinander zählt libmpv selbst zusammen.
        _mpv?.Command("seek", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "relative+exact");
        Position = Math.Clamp(Position + seconds, 0, Duration > 0 && !IsLive ? Duration : double.MaxValue);
        ReportSoon();
        TimeChanged?.Invoke();
    }

    /// <param name="isExact">false: nächstes Schlüsselbild, viel schneller. Für das Ziehen an der Zeitleiste.</param>
    public void SeekTo(double seconds, bool isExact = true)
    {
        if (!CheckSeekable()) return;
        // Beim Ziehen an der Zeitleiste springt die Gruppe erst mit, wenn man loslässt.
        if (!isExact && Wishes is not null) return;
        if (Wishes?.Invoke(new PlayerWish.Seek(Math.Max(seconds, 0))) != true) ApplySeek(seconds, isExact);
    }

    /// <summary>Springt, ohne die Watch Party zu fragen.</summary>
    public void ApplySeek(double seconds, bool isExact = true)
    {
        var target = Math.Clamp(seconds, 0, Duration > 0 && !IsLive ? Duration : double.MaxValue);
        IsFinished = false;
        _mpv?.Command("seek", target.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), isExact ? "absolute+exact" : "absolute+keyframes");
        Position = target;
        // Liegt die Stelle schon im Zwischenspeicher, springt libmpv, ohne es eigens zu melden.
        ReportSoon();
        TimeChanged?.Invoke();
    }

    private bool CheckSeekable()
    {
        if (IsSeekable || !HasPicture) return true;
        Say("Diese Quelle erlaubt kein Spulen. Versuch es im Menü mit einer anderen Version.");
        return false;
    }

    /// <summary>Kurzer Hinweis über dem Bild, der von selbst verschwindet.</summary>
    public void Say(string text)
    {
        Notice = text;
        Changed?.Invoke();
        DispatcherTimer.RunOnce(() =>
        {
            if (Notice != text) return;
            Notice = null;
            Changed?.Invoke();
        }, TimeSpan.FromSeconds(5));
    }

    public void SetSpeed(double speed)
    {
        if (Wishes?.Invoke(new PlayerWish.Speed()) == true) Say("In der Watch Party läuft es bei allen gleich schnell.");
        else ApplySpeed(speed);
    }

    public void ApplySpeed(double speed) => _mpv?.Set("speed", Math.Clamp(speed, 0.25, 4));
    public void SetVolume(double volume)
    {
        _mpv?.Set("volume", Math.Clamp(volume, 0, 100));
        if (volume > 0 && IsMuted) _mpv?.Set("mute", false);
    }

    public void ToggleMute() => _mpv?.Set("mute", !IsMuted);
    public void SelectAudio(Track track) => _mpv?.Set("aid", track.Id.ToString());

    /// <summary>Nur beim Öffnen. Später gilt, was jemand selbst gewählt hat.</summary>
    private bool _choosesAudio;

    /// <summary>Bei Online-Quellen kennt der Server die Spuren oft nicht. Dann zeigt erst die Datei, ob es in derselben Sprache eine bessere gibt.</summary>
    private void ChooseAudio()
    {
        if (!_choosesAudio || ActiveAudio is not { } active) return;
        _choosesAudio = false;
        var better = AudioTrack.Better(active.Id, _settings.AudioLanguage, AudioTracks.Select(track => new AudioTrack(
            track.Id, track.Lang, track.Codec ?? "", track.Profile, track.Channels, false, AudioTrack.IsSpecialName(track.Title))).ToList());
        if (AudioTracks.FirstOrDefault(track => track.Id == better) is { } best) SelectAudio(best);
    }
    public void SelectSubtitle(Track? track) => _mpv?.Set("sid", track?.Id.ToString() ?? "no");
    /// <summary>Tonspur nach ihrer Nummer beim Server, so wie andere Geräte sie nennen.</summary>
    public void SelectAudioStream(int index)
    {
        if (IsTranscoding) _ = Select(Selection with { AudioIndex = index });
        else if (AudioTracks.FirstOrDefault(track => track.StreamIndex == index) is { } track) SelectAudio(track);
    }

    public void SelectSubtitleStream(int index)
    {
        if (IsTranscoding) _ = Select(Selection with { SubtitleIndex = index < 0 ? null : index });
        else if (index < 0 || SubtitleTracks.Any(track => track.StreamIndex == index)) SelectSubtitle(SubtitleTracks.FirstOrDefault(track => track.StreamIndex == index));
    }

    /// <summary>Alles über den laufenden Film für die Fernbedienung auf einem anderen Gerät.</summary>
    /// <param name="device">Kennung dieses Geräts.</param>
    public RemoteReport? Report(string device)
    {
        if (Item is not { } item || !HasPicture) return null;
        var facts = Facts().ToDictionary(fact => fact.Name, fact => fact.Value);
        // Wandelt der Server um, kennt nur er die Spuren. Ihre Nummern tragen dann ein „s“.
        var (sounds, texts) = (Plan?.Source.AudioStreams ?? [], Plan?.Source.SubtitleStreams ?? []);
        var sound = Selection.AudioIndex ?? (sounds.FirstOrDefault(stream => stream.IsDefault == true) ?? sounds.FirstOrDefault())?.Index;
        static List<RemoteChoice> Served(IEnumerable<JellyfinStream> streams, int? active) =>
            streams.Select(stream => new RemoteChoice($"s{stream.Index}", stream.DisplayTitle ?? Formats.Language(stream.Language) ?? $"Spur {stream.Index}", stream.Index == active)).ToList();
        static List<RemoteChoice> Own(IEnumerable<Track> tracks) => tracks.Select(track => new RemoteChoice($"{track.Id}", track.DisplayTitle, track.IsSelected)).ToList();
        var subtitles = IsTranscoding ? Served(texts, Selection.SubtitleIndex) : Own(SubtitleTracks);
        if (subtitles.Count > 0) subtitles.Insert(0, new RemoteChoice(IsTranscoding ? "s-1" : "-1", "Aus", subtitles.All(choice => !choice.IsOn)));
        return new RemoteReport
        {
            Device = device, Item = item.Id, Labels = FormatLabels, Picture = facts.GetValueOrDefault("Bild"), Sound = facts.GetValueOrDefault("Ton"), File = facts.GetValueOrDefault("Datei"),
            Way = UsesUpscaling ? $"{SourceTitle} · hochgerechnet ({Upscaling.Title()})" : SourceTitle, Audio = IsTranscoding ? Served(sounds, sound) : Own(AudioTracks), Subtitles = subtitles,
            Chapters = IsLive ? [] : Chapters.Select(chapter => new RemoteReport.Part(chapter.Start, chapter.Title)).ToList(), Quality = $"{Quality}", Layout = $"{Shape.Layout}",
            // Ohne passende Karte bringt das Verfahren des Treibers nichts, dann steht es gar nicht erst zur Wahl.
            Upscaling = Enum.GetValues<Upscaling>().Where(kind => kind == Upscaling || (kind != Upscaling.Nvidia || Graphics.HasNvidia) && (kind != Upscaling.Intel || Graphics.HasIntel))
                .Select(kind => new RemoteChoice($"{kind}", kind.Title(), kind == Upscaling)).ToList(),
            UpscalingStatus = UpscalingStatus,
        };
    }

    /// <summary>Eine Spur aus <see cref="Report"/>.</summary>
    public void SelectReported(string id, bool isAudio)
    {
        if (!int.TryParse(id.TrimStart('s'), out var number)) return;
        if (id.StartsWith('s'))
        {
            if (isAudio) SelectAudioStream(number); else SelectSubtitleStream(number);
        }
        else if (!isAudio) SelectSubtitle(number < 0 ? null : SubtitleTracks.FirstOrDefault(track => track.Id == number));
        else if (AudioTracks.FirstOrDefault(track => track.Id == number) is { } track) SelectAudio(track);
    }

    /// <summary>Hebt die Untertitel über die Leiste, solange sie zu sehen ist.</summary>
    public void LiftSubtitles(bool isLifted) => _mpv?.Set("sub-pos", isLifted ? 84 : 100);
    public void SetFill(bool fills) => _mpv?.Set("panscan", fills ? 1 : 0);

    public void SetUpscaling(Upscaling upscaling)
    {
        (Upscaling, _isTooSlow, _drops) = (upscaling, false, default);
        if (_mpv is { } mpv) ApplyUpscaling(mpv);
        Changed?.Invoke();
    }

    public void SetPassthrough(bool isOn)
    {
        PassesAudioThrough = isOn;
        if (_mpv is { } mpv) ApplyAudio(mpv);
        Changed?.Invoke();
    }

    /// <summary>Untertitel im eingestellten Aussehen. Farben und Lage aus ASS-Dateien bleiben unverändert.</summary>
    public void ApplyLook(PlayerLook look)
    {
        if (_mpv is not { } mpv) return;
        mpv.Set("sub-font-size", 40);
        mpv.Set("sub-scale", look.SubtitleSize);
        mpv.Set("sub-color", $"#{look.SubtitleColor.Hex:X6}");
        mpv.Set("sub-border-style", look.HasSubtitleBox ? "opaque-box" : "outline-and-shadow");
        mpv.Set("sub-back-color", look.HasSubtitleBox ? "#A6000000" : "#80000000");
        mpv.Set("sub-outline-color", look.HasSubtitleBox ? "#A6000000" : "#FF000000");
        mpv.Set("sub-outline-size", look.HasSubtitleBox ? 4 : 2);
        mpv.Set("sub-shadow-offset", look.HasSubtitleBox ? 0 : 1);
        mpv.Set("sub-margin-y", 40);
    }

    public void SetDts(DtsOutput output)
    {
        (Dts, _isDolbyRefused) = (output, false);
        if (_mpv is { } mpv) ApplyAudio(mpv);
        Changed?.Invoke();
    }

    /// <summary>Gilt sofort für das Vorausladen, die Sekunden vor dem Start ab dem nächsten Titel.</summary>
    public void SetBuffer(BufferSize size)
    {
        Buffer = size;
        if (Plan is { } plan && Active is { } active && Item is not null)
        {
            var (megabytes, seconds, usesDisk) = Need(plan, active.Method);
            // Wo der Vorrat liegt, steht fest, sobald der Film offen ist. Wechselt das, öffnet er sich an derselben Stelle neu.
            if (usesDisk != _isOnDisk && !IsLive) _ = Open(plan.Source.Id, null, Selection, Position);
            else
            {
                _mpv?.Set("demuxer-max-bytes", $"{megabytes}MiB");
                _mpv?.Set("cache-secs", seconds > 0 ? seconds : 3_600_000);
            }
        }
        Changed?.Invoke();
    }

    private bool _isOnDisk;

    private (long Megabytes, int Seconds, bool UsesDisk) Need(PlaybackPlan plan, StreamMethod method)
    {
        if (plan.Source.IsLive || method is StreamMethod.Local or StreamMethod.Transcode) return (Buffer.Limits().Megabytes, 0, false);
        long free = 0;
        try { free = new DriveInfo(Path.GetPathRoot(Folders.Cache)!).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { /* Dann bleibt alles im Arbeitsspeicher. */ }
        return Buffer.Need(plan.Source.TotalBitrate, Duration, free);
    }

    private void ApplyAudio(Mpv mpv)
    {
        // Ein Receiver bekommt den Ton unverändert. Kann das Gerät ein Format nicht, decodiert libmpv es selbst.
        (_atmosCodec, _convertsSound) = (WantedAtmos, ConvertsSound);
        // Bei „auto-safe“ entscheidet Windows. Eine feste Auswahl rechnet libmpv auf genau diese Lautsprecher um.
        mpv.Set("audio-channels", Shape.Speakers);
        mpv.Set("audio-spdif", _atmosCodec is { } codec ? codec : !PassesAudioThrough || _convertsSound ? "" : Dts == DtsOutput.Automatic ? "ac3,eac3,dts-hd,truehd" : "ac3,eac3,truehd");
        ApplyDolby(mpv, isForced: true);
    }

    /// <summary>Welche Tonspur läuft, steht erst nach dem Öffnen fest, und sie kann jederzeit wechseln.</summary>
    private void FitAudio(Mpv mpv)
    {
        ChooseAudio();
        ApplyAtmos(mpv);
        ApplyDolby(mpv);
    }

    private void ApplyAtmos(Mpv mpv)
    {
        // Auch von Dolby Digital Plus zu TrueHD muss libmpv neu Bescheid wissen, sonst reicht es weiter nur das alte Format durch.
        if (WantedAtmos != _atmosCodec || ConvertsSound != _convertsSound) ApplyAudio(mpv);
        else ApplyFilters(mpv);
    }

    /// <summary>Solange die Tonspur nicht feststeht, zählt sie als Raumklang.</summary>
    private bool ConvertsSound => Shape.NeedsPcm(ActiveAudio?.Channels ?? 6);

    private string? WantedAtmos => PassesAudioThrough || ConvertsSound || !_settings.DetectsAtmos && Shape.Layout != AudioLayout.Atmos ? null : _output.Atmos(ActiveAudio);

    /// <summary>Upmix, Stimmen und Nachtmodus, zum Schluss die Umrechnung in Dolby Digital.</summary>
    private void ApplyFilters(Mpv mpv)
    {
        var filters = string.Join(",", new[] { ActiveAudio is { } track ? Shape.Filters(track.Channels) : "", _dolbyTrack is null ? "" : "lavcac3enc=bitrate=640" }.Where(filter => filter.Length > 0));
        if (filters == _filters) return;
        _filters = filters;
        mpv.Set("af", filters);
    }

    private static bool IsDts(Track track) => track.Codec is "dts" or "dca";

    /// <summary>Rechnet DTS in Dolby Digital 5.1 um, wenn es so eingestellt ist. Das versteht fast jeder Fernseher und jede Soundbar.</summary>
    private void ApplyDolby(Mpv mpv, bool isForced = false)
    {
        // Nimmt das Ausgabegerät kein Dolby Digital an, schaltet libmpv die Tonspur ganz ab. Dann geht es mit PCM weiter.
        if (_dolbyTrack is { } lost && AudioTracks.Count > 0 && ActiveAudio is null)
        {
            RefuseDolby(mpv, lost);
            return;
        }
        var wanted = Dts == DtsOutput.DolbyDigital && Shape.Layout is not (AudioLayout.Stereo or AudioLayout.Surround71) && !_isDolbyRefused && ActiveAudio is { Channels: > 2 } track && IsDts(track) ? track.Id : (int?)null;
        if (!isForced && wanted == _dolbyTrack) return;
        var isNew = wanted is not null && wanted != _dolbyTrack;
        _dolbyTrack = wanted;
        // Fest gewählte Lautsprecher bekommt das Gerät direkt, sonst rechnet Windows sie wieder auf seine Einstellung um.
        mpv.Set("audio-exclusive", PassesAudioThrough && !_convertsSound || PassesAtmos || wanted is not null || Shape.Layout is AudioLayout.Surround51 or AudioLayout.Surround71);
        ApplyFilters(mpv);
        if (!isNew) return;
        CheckLater(_generation);

        void CheckLater(int current) => DispatcherTimer.RunOnce(() =>
        {
            if (current != _generation || _mpv != mpv || _dolbyTrack != wanted || IsPassedThrough) return;
            // Solange nichts läuft, lässt sich noch nichts sagen.
            if (IsPaused || IsBusy) CheckLater(current);
            else RefuseDolby(mpv, wanted!.Value);
        }, TimeSpan.FromSeconds(5));
    }

    private void RefuseDolby(Mpv mpv, int track)
    {
        (_isDolbyRefused, _dolbyTrack) = (true, null);
        ApplyFilters(mpv);
        mpv.Set("audio-exclusive", PassesAudioThrough);
        mpv.Set("aid", track.ToString());
        Say("Dein Ausgabegerät nimmt kein Dolby Digital an. Der Ton läuft als PCM.");
    }

    /// <summary>Lohnt sich nur, wenn das Video kleiner ist als die Fläche, auf der es läuft.</summary>
    private bool IsSmallerThanScreen => _videoSize.Height > 0 && _videoSize.Width < _screenSize.Width * 0.95 && _videoSize.Height < _screenSize.Height * 0.95;

    private bool UsesUpscaling => !_isTooSlow && IsSmallerThanScreen && _sourceGamma is not ("pq" or "hlg") && Upscaling switch
    {
        Upscaling.Off => false,
        Upscaling.LowResolution => _videoSize.Height is > 0 and <= 720 && _videoSize.Width <= 1280,
        // Die Verfahren im Treiber nehmen auch 1440p an.
        Upscaling.Nvidia or Upscaling.Intel when Driver is not null => _videoSize.Height is > 0 and <= 1440 && _videoSize.Width <= 2560,
        _ => _videoSize.Height is > 0 and <= 1088 && _videoSize.Width <= 1920,
    };

    /// <summary>Hochrechnen im Treiber der Grafikkarte, falls die passende steckt.</summary>
    private string? Driver => Upscaling == Upscaling.Nvidia && Graphics.HasNvidia ? "nvidia" : Upscaling == Upscaling.Intel && Graphics.HasIntel ? "intel" : null;

    private bool? _appliedUpscaling;
    private (Upscaling, string) _appliedKind;

    private void ApplyUpscaling(Mpv mpv, bool isForced = true)
    {
        var isOn = UsesUpscaling;
        // Der Treiber rechnet in festen Schritten. So baut sich der Weg nicht bei jeder kleinen Änderung des Fensters neu auf.
        var needed = isOn ? Math.Min((double)_screenSize.Width / _videoSize.Width, (double)_screenSize.Height / _videoSize.Height) : 1;
        var driver = isOn && Driver is { } name ? $"d3d11vpp=scaling-mode={name}:scale={(needed <= 1.5 ? "1.5" : needed <= 2 ? "2" : needed <= 3 ? "3" : "4")}" : "";
        if (!isForced && _appliedUpscaling == isOn && _appliedKind == (Upscaling, driver)) return;
        if (_appliedKind.Item2 != driver || isForced) mpv.Set("vf", driver);
        (_appliedUpscaling, _appliedKind) = (isOn, (Upscaling, driver));
        var folder = Path.Combine(AppContext.BaseDirectory, "Shader");
        string[] chosen = !isOn ? [] : Upscaling switch
        {
            Upscaling.Anime => ["Anime4K_Clamp_Highlights", "Anime4K_Restore_CNN_S", "Anime4K_Upscale_CNN_x2_S"], Upscaling.Sharp => ["Pluuu_Schaerfe"], _ => [],
        };
        var shaders = chosen.Select(shader => Path.Combine(folder, shader + ".glsl"));
        mpv.Set("glsl-shaders", string.Join(";", shaders));
        // Ohne Hochskalierung zählt Tempo: Auch ein kleiner Grafikchip soll 4K ohne Ruckeln schaffen.
        mpv.Set("scale", !isOn ? "bicubic" : Upscaling == Upscaling.Sharp ? "ewa_lanczos4sharpest" : "ewa_lanczossharp");
        mpv.Set("cscale", "bilinear");
        mpv.Set("dscale", "bilinear");
        mpv.Set("correct-downscaling", false);
        mpv.Set("linear-downscaling", false);
        mpv.Set("sigmoid-upscaling", isOn);
        mpv.Set("deband", false);
        mpv.Set("hdr-compute-peak", false);
    }

    // Was gerade läuft

    public bool IsTranscoding => Active?.Method == StreamMethod.Transcode;
    public bool IsLive => Item?.Kind == ItemKind.Channel || Plan?.Source.IsLive == true;
    /// <summary>Bis hierhin ist der Film schon geladen.</summary>
    public double Buffered => Math.Max(_cacheEnd, Position);
    /// <summary>Wie weit das Bild beim Fernsehen hinter der laufenden Sendung liegt.</summary>
    public double BehindLive => IsLive && _cacheEnd > 0 ? Math.Max(_cacheEnd - Position, 0) : 0;
    public void SeekToLive() => _mpv?.Command("seek", Math.Max(_cacheEnd - 3, 0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), "absolute+keyframes");

    private Track? ActiveAudio => AudioTracks.FirstOrDefault(track => track.IsSelected);
    private bool IsPassedThrough => _outputFormat?.StartsWith("spdif", StringComparison.Ordinal) == true;

    /// <summary>"Dolby Atmos" beim Durchreichen, sonst zum Beispiel "DTS-HD MA → PCM 7.1".</summary>
    public string? AudioFormat
    {
        get
        {
            if (ActiveAudio is not { Codec: { } codec } track) return null;
            var isSurroundFormat = codec is "truehd" or "eac3" or "ac3" or "dts" or "dca";
            if (_dolbyTrack == track.Id && IsPassedThrough) return $"{track.FormatName} → Dolby Digital 5.1";
            // Auch bei gewöhnlichem Ton zeigen, wenn er auf andere Lautsprecher verteilt wird.
            var isMoved = _outputChannels > 0 && track.Channels > 0 && _outputChannels != track.Channels;
            return IsPassedThrough || !isSurroundFormat && !isMoved || _outputChannels == 0 ? string.Join(" ", new[] { track.FormatName, MediaBadges.ChannelLayout(track.Channels) }.OfType<string>())
                : $"{track.FormatName} → PCM {MediaBadges.ChannelLayout(_outputChannels) ?? $"{_outputChannels}.0"}";
        }
    }

    /// <summary>Bildformat auf dem Bildschirm. Kann er das Format der Datei nicht zeigen, stehen beide da.</summary>
    public string VideoFormat
    {
        get
        {
            var output = _outputGamma switch { "pq" => "HDR10", "hlg" => "HLG", _ => "SDR" };
            var source = _dolbyVision ?? MediaBadges.DynamicRange(Plan?.Source.VideoStream?.VideoRangeType ?? "").FirstOrDefault()
                ?? _sourceGamma switch { "pq" => "HDR10", "hlg" => "HLG", _ => null };
            return IsTranscoding || source is null || source == output ? output : $"{source} → {output}";
        }
    }

    public string LosslessStatus
    {
        get
        {
            if (IsTranscoding) return "Der Server wandelt diesen Titel um. Der Originalton ist dabei nicht möglich.";
            if (ActiveAudio is not { } track) return "";
            if (_convertsSound && Shape != new AudioShape()) return "Der Ton wird für deine Auswahl umgerechnet und geht als PCM hinaus.";
            if (_dolbyTrack is not null && IsPassedThrough) return "DTS wird in Dolby Digital 5.1 umgerechnet, mit 640 kbit/s.";
            if (IsPassedThrough) return track.IsAtmos ? "Dolby Atmos geht unverändert an dein Ausgabegerät, mit allen Höhenkanälen." : "Der Ton geht unverändert an deinen Receiver, samt Atmos oder DTS:X.";
            if (track.IsAtmos) return "Diese Tonspur hat Dolby Atmos. Dein Ausgabegerät nimmt es am PC nicht unverändert an, deshalb läuft sie als mehrkanaliger Ton ohne Höhenkanäle.";
            return track.IsLossless ? "Lossless ist aktiv: Die Tonspur wird ohne Verlust ausgegeben."
                : "Diese Tonspur liegt schon in der Datei komprimiert vor.";
        }
    }

    /// <summary>Steckt die passende Karte nicht, steht das immer da, auch wenn der PC zu langsam war.</summary>
    private string? MissingCard => Driver is not null ? null : Upscaling switch
    {
        Upscaling.Nvidia => $" Für RTX Video braucht es eine NVIDIA-Karte der RTX-Reihe, hier steckt {GraphicsName}.",
        Upscaling.Intel => $" Dafür braucht es eine Grafik von Intel, hier steckt {GraphicsName}.", _ => null,
    };
    private string DriverNote => MissingCard is { } missing ? missing + " Deshalb läuft das normale Verfahren." : Upscaling switch
    {
        Upscaling.Nvidia => " Das macht deine NVIDIA-Karte. In der NVIDIA App muss dafür unter „Video“ die Super-Auflösung eingeschaltet sein.",
        Upscaling.Intel => " Das macht deine Grafik von Intel.", _ => "",
    };
    private static string GraphicsName => Graphics.Names.Count > 0 ? string.Join(" und ", Graphics.Names) : "eine andere";

    public string UpscalingStatus => UsesUpscaling ? $"{_videoSize.Width}×{_videoSize.Height} wird auf {_screenSize.Width}×{_screenSize.Height} hochgerechnet.{DriverNote}"
        : _isTooSlow && Upscaling != Upscaling.Off ? $"Abgeschaltet, weil der PC nicht hinterherkam.{MissingCard}"
        : "Nicht aktiv. HDR und Dolby Vision bleiben immer unverändert, ebenso Videos, die schon groß genug sind.";

    public string SourceTitle => Active?.Method switch
    {
        StreamMethod.Remote => "Original, direkt", StreamMethod.Server => "Original vom Server", StreamMethod.Transcode => Quality == StreamQuality.Original || IsLive ? "Vom Server umgewandelt" : $"Vom Server verkleinert auf {Quality.Title()}",
        StreamMethod.Local => "Auf diesem PC", _ => "–",
    };

    private bool IsSmaller => IsTranscoding && !IsLive && Quality != StreamQuality.Original;

    /// <summary>Verkleinert der Server, stehen beide Größen da: „4K → 1080p“.</summary>
    private string? PictureLabel
    {
        get
        {
            var arriving = MediaBadges.Resolution(_videoSize.Width, _videoSize.Height);
            var original = IsTranscoding && Plan?.Source.VideoStream is { } stream ? MediaBadges.Resolution(stream.Width ?? 0, stream.Height ?? 0) : null;
            return original is not null && arriving is not null && original != arriving ? $"{original} → {arriving}" : arriving;
        }
    }

    /// <summary>Kurze Angaben für den Player, zum Beispiel ["4K", "Dolby Vision", "Blu-ray Remux", "Dolby Atmos", "62 MBit/s"].</summary>
    public IReadOnlyList<string> FormatLabels => !HasPicture ? [] : new[]
    {
        PictureLabel, IsSmaller ? "Verkleinert" : IsTranscoding && !IsLive ? "Umgewandelt" : null, VideoFormat, IsTranscoding || Plan is null ? null : new VersionInfo(Plan.Source).Release, AudioFormat,
        ActiveAudio?.IsLossless == true && !IsTranscoding ? "Lossless" : null, IsSmaller ? $"bis {Quality.Title().Split(" · ")[^1]}" : MediaBadges.Megabits(IsTranscoding ? Rate : Plan?.Source.TotalBitrate ?? Rate),
    }.OfType<string>().ToList();

    private double Number(string name) => _numbers.GetValueOrDefault(name) is { } text && double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
    /// <summary>Datenrate von Bild und Ton an dieser Stelle, in Bit je Sekunde.</summary>
    private double Rate => Number("video-bitrate") + Number("audio-bitrate");

    private static readonly System.Globalization.CultureInfo German = System.Globalization.CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Alles für die ausführliche Anzeige über dem Film.</summary>
    public IReadOnlyList<(string Name, string Value)> Facts()
    {
        if (!HasPicture) return [];
        var source = Plan?.Source;
        var (rate, lost) = (Number("container-fps"), _lost);
        var chip = _numbers.GetValueOrDefault("hwdec-current");
        var codec = _numbers.GetValueOrDefault("video-format") switch { "hevc" => "HEVC", "h264" => "H.264", "av1" => "AV1", "mpeg2video" => "MPEG-2", "vc1" => "VC-1", { Length: > 0 } other => other.ToUpperInvariant(), _ => null };
        string Words(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
        return new (string Name, string Value)[]
        {
            ("Bild", Words(_videoSize.Width > 0 ? $"{_videoSize.Width} × {_videoSize.Height}" : null, codec, VideoFormat, rate > 0 ? $"{rate.ToString("0.###", German)} Bilder/s" : null)),
            ("Ton", Words(AudioFormat, IsPassedThrough ? "unverändert an den Ausgang" : _filters.Length > 0 ? "vom PC umgerechnet" : null)),
            ("Datei", Words(source is null ? null : new VersionInfo(source).Release, source?.Container?.Split(',')[0].ToUpperInvariant(), MediaBadges.Megabits(source?.TotalBitrate) is { } average ? $"{average} im Schnitt" : null)),
            ("Jetzt", Words(MediaBadges.Megabits(Rate))),
            ("Netz", Words(MediaBadges.Megabits(Number("cache-speed") * 8) is { } speed ? $"{speed} kommen an" : null, $"{Math.Max(Number("demuxer-cache-duration"), 0).ToString("0", German)} Sekunden im Voraus")),
            ("Weg", Words(SourceTitle, chip is null or "" or "no" ? "Prozessor" : "Grafikchip", UsesUpscaling ? $"hochgerechnet ({Upscaling.Title()})" : null, lost > 0 ? $"{lost:0} Bilder verloren" : null)),
        }.Where(fact => fact.Value.Length > 0).ToList();
    }

    // Meldungen von libmpv

    private void PropertyChanged(string name, object? value)
    {
        switch (name)
        {
            case "time-pos":
                if (value is not double time || IsSeeking || _isOpening) return;
                Position = time;
                // Läuft es wieder eine Weile, darf die nächste Störung von vorn zählen.
                if (_retries > 0 && DateTime.UtcNow - _retriedAt > TimeSpan.FromMinutes(1)) _retries = 0;
                // In der Watch Party springt niemand von selbst.
                if (Wishes is null && !IsPaused && Skippable is { } part && Mode(part.Kind) == SkipMode.Automatic && !_skipped.Contains(part)) JumpOver(part);
                PrepareNext();
                TimeChanged?.Invoke();
                return;
            case "video-bitrate" or "audio-bitrate" or "cache-speed" or "container-fps" or "hwdec-current" or "video-format" or "demuxer-cache-duration":
                _numbers[name] = value as string ?? "";
                return;
            case "duration":
                _engineDuration = value as double? ?? 0;
                ReadChapters();
                break;
            case "frame-drop-count":
                _lost = value as double? ?? 0;
                WatchDrops(_lost);
                return;
            case "demuxer-cache-time": _cacheEnd = value as double? ?? 0; return;
            case "volume": Volume = value as double? ?? Volume; ReportSoon(); break;
            case "speed": Speed = value as double? ?? 1; break;
            case "mute": IsMuted = value is true; ReportSoon(); break;
            case "seeking":
                if (IsSeeking && value is not true) ReportSoon();
                IsSeeking = value is true;
                break;
            case "paused-for-cache": IsBuffering = value is true; break;
            case "seekable": if (value is bool isSeekable) IsSeekable = isSeekable; break;
            case "pause":
                var wasPaused = IsPaused;
                IsPaused = value is true;
                if (wasPaused != IsPaused && !_isOpening && !IsFinished && Active is not null) Track(IsPaused ? TrackingEvent.Pause : TrackingEvent.Start);
                if (wasPaused != IsPaused)
                {
                    ReportSoon();
                    if (!_isOpening && Active is not null) NotePause(IsPaused);
                }
                break;
            case "eof-reached": if (value is true && !_isOpening && Item is not null) Interrupted(); return;
            case "track-list":
                ReadTracks(value as string);
                // Erst wenn der Film läuft. Wechselt die Ausgabe, während libmpv sie gerade öffnet, wartet es für immer auf den Ton.
                if (HasPicture && _mpv is { } player) FitAudio(player);
                break;
            case "video-target-params/gamma":
                _outputGamma = value as string;
                UpscalingMayChange();
                break;
            case "video-params/gamma":
                _sourceGamma = value as string;
                UpscalingMayChange();
                break;
            case "osd-width" or "osd-height":
                var edge = int.TryParse(value as string, out var length) ? length : 0;
                _screenSize = name == "osd-width" ? (edge, _screenSize.Height) : (_screenSize.Width, edge);
                UpscalingMayChange();
                break;
            case "video-params/w" or "video-params/h":
                var size = int.TryParse(value as string, out var number) ? number : 0;
                _videoSize = name.EndsWith('w') ? (size, _videoSize.Height) : (_videoSize.Width, size);
                UpscalingMayChange();
                break;
            case "audio-out-params/format": _outputFormat = value as string; break;
            case "audio-out-params/channel-count": _outputChannels = int.TryParse(value as string, out var channels) ? channels : 0; break;
        }
        Changed?.Invoke();
    }

    /// <summary>Fallen beim Hochrechnen dauernd Bilder aus, ist ein flüssiges Bild wichtiger als ein scharfes.</summary>
    private void WatchDrops(double dropped)
    {
        if (!UsesUpscaling || !HasPicture || IsSeeking) return;
        var now = DateTime.UtcNow;
        if (dropped < _drops.Dropped || now - _drops.Since > TimeSpan.FromSeconds(5))
        {
            _drops = (now, dropped);
            return;
        }
        if (dropped - _drops.Dropped < 15) return;
        _isTooSlow = true;
        UpscalingMayChange();
        Changed?.Invoke();
    }

    private void UpscalingMayChange()
    {
        if (_mpv is { } mpv) ApplyUpscaling(mpv, isForced: false);
    }

    private void ReadFileChapters(string? json)
    {
        _fileChapters = [];
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var entry in document.RootElement.EnumerateArray())
                if (entry.TryGetProperty("time", out var time) && time.TryGetDouble(out var start))
                    _fileChapters.Add((start, entry.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() : null, null));
        }
        // Kaputte Namen in der Datei sollen den Film nicht aufhalten.
        catch (Exception error) when (error is JsonException or InvalidOperationException) { _fileChapters = []; }
    }

    private void ReadTracks(string? json)
    {
        if (string.IsNullOrEmpty(json)) return;
        List<Track> tracks = [];
        using var document = JsonDocument.Parse(json);
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            string? Text(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            bool Flag(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            int Number(string name) => entry.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
            if (Text("type") == "video" && Flag("selected") && Number("dolby-vision-profile") > 0) _dolbyVision = "Dolby Vision";
            tracks.Add(new Track(
                Number("id"), Text("type") ?? "", Text("title"), Text("lang"), Text("codec"), Text("codec-profile"), Number("demux-channel-count"),
                Flag("selected"), Flag("forced"), Flag("hearing-impaired"), entry.TryGetProperty("ff-index", out var place) && place.TryGetInt32(out var index) ? index : -1));
        }
        AudioTracks = tracks.Where(track => track.Type == "audio").ToList();
        SubtitleTracks = tracks.Where(track => track.Type == "sub").ToList();
    }

    // Fortschritt melden

    private static async Task<Upscaling> PreferredUpscaling(JellyfinItem item, JellyfinClient client, PlayerSettings settings)
    {
        if (!settings.DetectsAnime || settings.Upscaling == Upscaling.Off) return settings.Upscaling;
        var isAnime = item.IsAnime;
        // Folgen tragen ihr Genre meist nur an der Serie.
        if (!isAnime && item is { Kind: ItemKind.Episode, SeriesId: { } seriesId })
        {
            try { isAnime = (await client.Recognized(await client.Item(seriesId))).IsAnime; }
            catch (JellyfinException) { }
        }
        else if (!isAnime) isAnime = (await client.Recognized(item)).IsAnime;
        return isAnime ? Upscaling.Anime : settings.Upscaling;
    }

    /// <summary>Meldet nur echte Wechsel. Spulen, Nachladen und ein Wechsel der Version zählen nicht.</summary>
    private void Track(TrackingEvent next)
    {
        if (next == _lastTracked || Item is not { } item || _client is not { } client || item.Kind == ItemKind.Channel) return;
        _lastTracked = next;
        Tracking?.Invoke(next, item, Duration > 0 ? Position / Duration * 100 : 0, client);
    }

    /// <summary>Meldet den Stand sofort. So sieht ein anderes Gerät, das diese App steuert, gleich, was geschehen ist.</summary>
    private void ReportNow()
    {
        if (!_hasReportedStart || Plan is not { } plan) return;
        _client?.Addons?.Measured(plan.ItemId, Duration);
        _reports.Update(() => !_hasReportedStart || !ReferenceEquals(plan, Plan) || Active is not { } active || _client is not { } client ? Task.CompletedTask
            : client.ReportProgress(plan, active.Method, Position, new PlayerState(IsPaused, (int)Volume, IsMuted)));
    }

    private readonly ReportLine _reports = new();

    private DispatcherTimer? _soon;

    /// <summary>
    /// Beim Ziehen am Lautstärkeregler reicht eine Meldung zum Schluss. Eine Pause meldet die App kurz danach noch einmal: Jellyfin zählt selbst jede Sekunde
    /// weiter, und trifft das genau auf die Pause, steht dort bis zur nächsten Meldung wieder „läuft“.
    /// </summary>
    private void ReportSoon(bool isRepeat = false)
    {
        if (!_hasReportedStart) return;
        _soon?.Stop();
        _soon = new DispatcherTimer(TimeSpan.FromMilliseconds(isRepeat ? 1500 : 400), DispatcherPriority.Background, (_, _) =>
        {
            _soon?.Stop();
            ReportNow();
            if (IsPaused && !isRepeat) ReportSoon(isRepeat: true);
        });
        _soon.Start();
    }

    private void StartReporting(PlaybackPlan plan, StreamMethod method, JellyfinClient client)
    {
        // Ab jetzt gibt der Server den Sender mit der letzten Meldung selbst frei.
        (_hasReportedStart, _openChannel) = (true, null);
        _ = _reports.Send(async () =>
        {
            await client.ReportStart(plan, method, Position);
            // Der Start sagt immer „läuft“. Wer vorher schon angehalten hat, meldet es gleich hinterher.
            if (IsPaused) ReportNow();
        });
        _progress = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background,
            (_, _) => ReportNow());
        _progress.Start();
    }

    /// <summary>Fertig, sobald der Server die letzte Stelle kennt.</summary>
    public Task Reported { get; private set; } = Task.CompletedTask;

    /// <summary>Meldet dem Server die letzte Position.</summary>
    private void FinishReporting()
    {
        _progress?.Stop();
        _progress = null;
        if (!_hasReportedStart && _openChannel is not null) Reported = ReleaseChannel();
        if (!_hasReportedStart || Plan is not { } plan || _client is not { } client || Active is not { } active) return;
        _hasReportedStart = false;
        var position = IsFinished ? Duration : Position;
        client.Addons?.Measured(plan.ItemId, Duration);
        var revision = active.Method == StreamMethod.Local && Item is { } item ? Offline?.Remember(position, Duration, item, client) : null;
        Reported = Send();

        async Task Send()
        {
            var isKnown = await _reports.Send(() => client.ReportStop(plan, active.Method, position));
            if (isKnown && active.Method == StreamMethod.Local) Offline?.MarkSynced(plan.ItemId, client, revision);
            if (!plan.Source.IsLive) ProgressSaved?.Invoke();
        }
    }
}

/// <summary>Holt Untertitel-Dateien in einen Zwischenspeicher.</summary>
internal static class ExternalFiles
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly string Folder = Folders.Create(Path.Combine(Folders.Cache, "Untertitel"));

    public static async Task<string?> Fetch(JellyfinClient client, ExternalSubtitle subtitle, int number)
    {
        if (await Load(client, subtitle.Url) is not { } data) return null;
        var file = Path.Combine(Folder, $"{number}.{Extension(subtitle.Format)}");
        try { await File.WriteAllBytesAsync(file, data); }
        catch (IOException) { return null; }
        return file;
    }

    /// <summary>Das Token bekommt nur der eigene Server.</summary>
    public static async Task<byte[]?> Load(JellyfinClient client, string url)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (client.Owns(request.RequestUri!)) request.Headers.TryAddWithoutValidation("Authorization", client.AuthorizationHeader);
            using var response = await Http.SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync() : null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or UriFormatException) { return null; }
    }

    /// <summary>Der Server nennt das Format. Nur bekannte Endungen, denn daraus wird ein Dateiname.</summary>
    public static string Extension(string? format) => format switch
    {
        "ass" or "ssa" or "vtt" or "sub" or "sup" => format, "webvtt" => "vtt", "pgssub" => "sup", _ => "srt",
    };
}
