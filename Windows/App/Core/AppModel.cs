using Avalonia.Threading;
using PluuuPlayer.Design;
using PluuuPlayer.JellyfinKit;
using PluuuPlayer.Player;

namespace PluuuPlayer.Core;

/// <param name="IsPatient">Der Server prüft die Quelle erst beim Öffnen. Das kann Minuten dauern.</param>
public sealed record PlayRequest(JellyfinItem Item, bool FromBeginning, string? VersionId = null, bool IsPatient = false);

/// <summary>Öffnet die Auswahl „Quelle wählen". Die Fassungen laden dabei schon.</summary>
public sealed record SourceRequest(JellyfinItem Item, bool FromBeginning, bool IsDownload, Task<IReadOnlyList<JellyfinMediaSource>> Versions)
{
    /// <summary>Der Titel soll auf diesem Gerät laufen statt hier.</summary>
    public RemoteDevice? Device { get; init; }
    /// <summary>Er läuft dort schon, und nur die Quelle wechselt.</summary>
    public bool IsRunning { get; init; }
    /// <summary>Sobald der Auftrag an das Gerät hinausgeht.</summary>
    public Action? Started { get; init; }
}

/// <summary>Zustand der ganzen App: Anmeldung, Einstellungen und der eine Player.</summary>
public sealed class AppModel
{
    private sealed record SavedSession(Uri BaseUrl, string ServerName, Credentials Credentials);
    public sealed record DeviceIdentity { public string Id { get; init; } = Guid.NewGuid().ToString(); }

    public static AppModel Shared { get; } = new();

    public JellyfinClient? Client { get; private set; }
    public string ServerName { get; private set; } = "";
    /// <summary>Steigt, sobald sich der Fortschritt auf dem Server geändert hat. Ansichten laden dann neu.</summary>
    public int LibraryVersion { get; private set; }

    public event Action? SessionChanged;
    public event Action? LibraryChanged;
    public event Action? DesignChanged;
    public event Action<PlayRequest>? PlayRequested;
    public event Action<SourceRequest>? SourceRequested;

    public ClientInfo Info { get; }
    public TitleIndex Titles { get; } = new();
    public SearchHistory Searches { get; } = new();
    public TrackerCenter Trackers { get; } = new();
    public DiscoverCenter Discover { get; }
    public ResumeCenter Resume { get; }
    public SongCenter Songs { get; } = new();
    public CharacterCenter Characters { get; } = new();
    public PlaybackController Playback { get; } = new();
    public PresenceCenter Presence { get; }
    public PartyCenter Party { get; }
    public ConnectCenter Connect { get; }
    public DownloadCenter Downloads { get; }
    public WishCenter Wishes { get; }
    public CatalogCenter Catalog { get; }
    public UpdateCenter Updates { get; } = new();
    public AddonCenter Addons { get; }
    /// <summary>Kurzer Hinweis für den Nutzer.</summary>
    public event Action<string>? Told;

    private readonly Dictionary<Category, CategoryModel> _categories = [];
    private LiveModel? _live;
    private RecordingCenter? _recordings;
    private bool _isPreparing;

    private AppModel()
    {
        var device = Preferences.Load<DeviceIdentity>("geraet");
        Preferences.Save("geraet", device);
        Info = new ClientInfo("Pluuu Player", Environment.MachineName, device.Id, AppInfo.Version);
        if (Vault.Load<SavedSession>("anmeldung") is { } saved)
            (Client, ServerName) = (Watched(new JellyfinClient(saved.BaseUrl, Info, saved.Credentials)), saved.ServerName);
        Addons = new AddonCenter(() => Settings.SubtitleLanguage);
        Addons.Attach(Client);
        Discover = new DiscoverCenter(Trackers, Titles);
        Resume = new ResumeCenter(Trackers, Discover, Titles);
        Downloads = new DownloadCenter(() => Client, () => Settings);
        Playback.Offline = Downloads;
        Wishes = new WishCenter(() => Client);
        Catalog = new CatalogCenter(() => Client);
        Catalog.Found += (_, item, isChecked) => PlayFound(item, isChecked);
        SessionChanged += Catalog.Restart;
        Playback.ProgressSaved += NotifyLibraryChanged;
        Playback.Tracking += Trackers.Report;
        Presence = new PresenceCenter(Playback, () => Settings.Discord, () => Client);
        Presence.Apply();
        Party = new PartyCenter(Playback);
        Party.Opened += request => PlayRequested?.Invoke(request);
        Connect = new ConnectCenter(Party);
        Connect.Open(Client, Settings.AllowsControl);
    }

    // Einstellungen

    public PlayerSettings Settings
    {
        get;
        set
        {
            var allowsControl = field.AllowsControl;
            field = value;
            Preferences.Save("wiedergabe", value);
            Playback.Adopt(PlaybackSettings);
            Presence.Apply();
            if (allowsControl != value.AllowsControl) Connect.Open(Client, value.AllowsControl);
        }
    } = Preferences.Load<PlayerSettings>("wiedergabe");

    /// <summary>Beim Entdecken gehört deutscher Ton dazu, solange niemand eine andere Sprache gewählt hat.</summary>
    public PlayerSettings PlaybackSettings => Settings.AudioLanguage.Length == 0 && Catalog.IsOn ? Settings with { AudioLanguage = "de" } : Settings;

    public AppTheme Theme
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Preferences.Save("aussehen", value);
            DesignChanged?.Invoke();
        }
    } = Preferences.Load<AppTheme>("aussehen");

    public PlayerLook PlayerLook
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Preferences.Save("player", value);
            DesignChanged?.Invoke();
        }
    } = Preferences.Load<PlayerLook>("player");

    /// <summary>Die gestaltete Figur.</summary>
    public MascotLook Mascot
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Preferences.Save("figur", value);
            DesignChanged?.Invoke();
        }
    } = Preferences.Load<MascotLook>("figur");

    // Kategorien

    public CategoryModel Model(Category category, JellyfinClient client)
    {
        if (!_categories.TryGetValue(category, out var model)) _categories[category] = model = new CategoryModel(category, client);
        return model;
    }

    /// <summary>Am Titel selbst zu erkennen, oder weil er in einer Mediathek für Anime steht.</summary>
    public bool IsAnime(JellyfinItem item) => item.IsAnime || _categories.TryGetValue(Category.Anime, out var model) && model.Knows(item.Id);

    public LiveModel Live(JellyfinClient client) => _live ??= new LiveModel(client);
    public RecordingCenter Recordings(JellyfinClient client) => _recordings ??= new RecordingCenter(client);

    /// <summary>Was auf einem Sender gerade läuft. Während des Schauens wechselt die Sendung.</summary>
    public LiveProgram? ProgramOn(JellyfinItem channel) => _live?.Current(channel.Id) ?? (channel.CurrentProgram is { } known && known.End > DateTimeOffset.Now ? known : null);

    private void ForgetLibrary()
    {
        Resume.Forget();
        _categories.Clear();
        (_live, _recordings) = (null, null);
        Titles.Close();
    }

    // Anmeldung

    /// <summary>Das Passwort wird nie gespeichert, nur das Token des Servers.</summary>
    public void SignedIn(JellyfinClient client, string serverName)
    {
        if (client.Credentials is not { } credentials) return;
        ForgetLibrary();
        var session = new SavedSession(client.BaseUrl, serverName, credentials);
        Vault.Save("anmeldung", session);
        Vault.Save("konten", new SavedAccounts([session, .. Known.Where(other => !IsSame(other, session))]));
        (Client, ServerName) = (Watched(client), serverName);
        Addons.Attach(client);
        Downloads.SessionChanged();
        Connect.Open(client, Settings.AllowsControl);
        SessionChanged?.Invoke();
    }

    private sealed record SavedAccounts(List<SavedSession> Sessions);
    private static List<SavedSession> Known => Vault.Load<SavedAccounts>("konten")?.Sessions ?? [];
    private static bool IsSame(SavedSession one, SavedSession other) => one.BaseUrl == other.BaseUrl && one.Credentials.UserId == other.Credentials.UserId;

    /// <summary>Alle Konten, die schon einmal angemeldet waren. Zum Wechseln genügt ein Klick.</summary>
    public static IReadOnlyList<(string Name, string Server, Action Use, Action Forget)> Accounts => Known.Select(session => (session.Credentials.UserName, session.ServerName,
        (Action)(() => Shared.SignedIn(new JellyfinClient(session.BaseUrl, Shared.Info, session.Credentials), session.ServerName)),
        (Action)(() => Vault.Save("konten", new SavedAccounts([.. Known.Where(other => !IsSame(other, session))]))))).ToList();

    /// <summary>Zur Auswahl der Konten. Dieses bleibt gemerkt und auf dem Server angemeldet.</summary>
    public void ChangeAccount()
    {
        // Wer sich vor dieser Fassung angemeldet hat, steht noch nicht in der Liste.
        if (Client is { Credentials: { } credentials } client)
        {
            var session = new SavedSession(client.BaseUrl, ServerName, credentials);
            Vault.Save("konten", new SavedAccounts([session, .. Known.Where(other => !IsSame(other, session))]));
        }
        Leave();
    }

    public async void SignOut()
    {
        var old = Client;
        if (old?.Credentials is { } credentials) Vault.Save("konten", new SavedAccounts([.. Known.Where(other => other.BaseUrl != old.BaseUrl || other.Credentials.UserId != credentials.UserId)]));
        Leave();
        try { await (old?.SignOut() ?? Task.CompletedTask); }
        catch (JellyfinException) { }
    }

    private void Leave()
    {
        Vault.Delete("anmeldung");
        DiskCache.Clear();
        ForgetLibrary();
        Mix = null;
        Wishes.Forget();
        (Client, ServerName) = (null, "");
        Addons.Attach(null);
        Downloads.SessionChanged();
        _ = Party.Leave();
        Connect.Open(null, false);
        SessionChanged?.Invoke();
    }

    // Abgelaufene Anmeldung

    private bool _isCheckingSession;
    private string? _loginNotice;

    /// <summary>Warum man wieder bei der Anmeldung steht. Nur für das nächste Öffnen der Seite.</summary>
    public string? TakeLoginNotice()
    {
        var notice = _loginNotice;
        _loginNotice = null;
        return notice;
    }

    private JellyfinClient Watched(JellyfinClient client)
    {
        client.Refused = () => Dispatcher.UIThread.Post(CheckSession);
        return client;
    }

    /// <summary>Lehnt der Server das Token überall ab, geht es zurück zur Anmeldung.</summary>
    private async void CheckSession()
    {
        if (Client is not { Credentials: { } credentials } client || _isCheckingSession) return;
        _isCheckingSession = true;
        var isOver = await client.IsSignedOut();
        _isCheckingSession = false;
        if (!isOver || !ReferenceEquals(client, Client)) return;
        Vault.Save("konten", new SavedAccounts([.. Known.Where(other => other.BaseUrl != client.BaseUrl || other.Credentials.UserId != credentials.UserId)]));
        _loginNotice = "Deine Anmeldung gilt nicht mehr. Melde dich bitte neu an.";
        Leave();
    }

    /// <summary>Was beim zufälligen Abspielen noch kommt.</summary>
    public Mix? Mix { get; private set; }

    /// <summary>Spielt eine ganze Serie oder Mediathek in zufälliger Reihenfolge.</summary>
    /// <returns>null, oder warum es nicht ging.</returns>
    public async Task<string?> Shuffle(string? parentId, params string[] types)
    {
        if (Client is not { } client) return null;
        try
        {
            var found = await client.Shuffled(parentId, types);
            if (found.Count == 0) return "Hier gibt es nichts zum Abspielen.";
            if (!ReferenceEquals(client, Client)) return null;
            Mix = new Mix(found);
            Play(found[0], fromBeginning: true);
            return null;
        }
        catch (JellyfinException error) { return Formats.ErrorText(error); }
    }

    /// <summary>Spielt eine Liste der Reihe nach.</summary>
    public void PlayAll(IReadOnlyList<JellyfinItem> items)
    {
        if (items.Count == 0) return;
        Mix = new Mix([.. items]);
        Play(items[0], fromBeginning: true);
    }

    /// <summary>Bereich, in dem die Suche sucht. null: überall.</summary>
    public Category? SearchScope { get; set; }

    // Abspielen und laden

    public void Play(JellyfinItem item, bool fromBeginning = false)
    {
        // Wer selbst etwas auswählt, will die zufällige Reihenfolge nicht mehr.
        if (Mix is { } mix && !ReferenceEquals(mix.Items[0], item)) Mix = null;
        item = Resume.Apply(item);
        if (AddonLibrary.Owns(item.Id) && (Connect.Target is not null || Party.IsActive))
        {
            // Andere Geräte fragen den Server nach dem Titel, und der kennt ihn nicht.
            Told?.Invoke("Titel aus Add-ons laufen nur auf diesem Gerät. Trenne dafür erst die Verbindung.");
            return;
        }
        // Verbunden mit einem anderen Gerät läuft der Titel dort, in einer Watch Party bei allen zugleich.
        if (Connect.Target is { } device)
        {
            PlayOn(device, item, fromBeginning);
            return;
        }
        if (Party.IsActive && item.Kind != ItemKind.Channel)
        {
            Party.Play(item, fromBeginning ? 0 : item.ResumeSeconds);
            return;
        }
        // Sender haben nur eine Quelle, und Geladenes braucht keine.
        var asks = Settings.SourceChoice != SourceChoice.Never && item.Kind != ItemKind.Channel && !Downloads.IsFinished(item.Id);
        if (asks) FindVersions(item, fromBeginning, isDownload: false, isAlways: Settings.SourceChoice == SourceChoice.Always);
        else PlayRequested?.Invoke(new PlayRequest(item, fromBeginning));
    }

    /// <summary>Spielt, was die Servererweiterung gefunden hat, ohne noch einmal nachzufragen.</summary>
    private void PlayFound(JellyfinItem item, bool isChecked)
    {
        NotifyLibraryChanged();
        if (Connect.Target is not null || Party.IsActive)
        {
            Play(item);
            return;
        }
        Mix = null;
        PlayRequested?.Invoke(new PlayRequest(Resume.Apply(item), FromBeginning: false, IsPatient: !isChecked));
    }

    /// <summary>Spielt auf dem verbundenen Gerät ab. Gibt es mehrere Quellen, lässt sich vorher eine auswählen, genau wie hier.</summary>
    public void PlayOn(RemoteDevice device, JellyfinItem item, bool fromBeginning = false, Action? started = null)
    {
        if (Settings.SourceChoice != SourceChoice.Never && item.Kind != ItemKind.Channel)
        {
            FindVersions(item, fromBeginning, isDownload: false, isAlways: Settings.SourceChoice == SourceChoice.Always, device, started: started);
            return;
        }
        Connect.Play(item, fromBeginning ? 0 : item.ResumeSeconds);
        started?.Invoke();
    }

    /// <summary>Andere Quelle für das, was auf dem verbundenen Gerät gerade läuft. Es geht dort an derselben Stelle weiter.</summary>
    public void ChangeSource(RemoteDevice device)
    {
        if (device.NowPlayingItem is { } item) FindVersions(item, false, isDownload: false, isAlways: true, device, isRunning: true);
    }

    /// <summary>Spielt hier ab, ohne zu fragen, zum Beispiel weil ein anderes Gerät es so möchte.</summary>
    public void PlayHere(JellyfinItem item, double? startSeconds, string? version = null)
    {
        if (startSeconds is { } start) item = item with { UserData = (item.UserData ?? new UserData(null, null, null, null)) with { PlaybackPositionTicks = Ticks.From(start) } };
        PlayRequested?.Invoke(new PlayRequest(item, FromBeginning: startSeconds is null or < 1, version));
    }

    public void Download(JellyfinItem item)
    {
        if (Settings.DownloadQuality == DownloadQuality.Ask) FindVersions(item, false, isDownload: true, isAlways: false);
        else Downloads.Add(item);
    }

    /// <summary>Holt die Fassungen und fragt nur nach, wenn es etwas zu wählen gibt.</summary>
    private async void FindVersions(JellyfinItem item, bool fromBeginning, bool isDownload, bool isAlways, RemoteDevice? device = null, bool isRunning = false, Action? started = null)
    {
        if (Client is not { } client || _isPreparing) return;
        _isPreparing = true;
        var versions = client.Files(item);
        // Antwortet der Server sofort und gibt es nur eine Fassung, startet der Film ohne Umweg.
        await Task.WhenAny(versions, Task.Delay(600));
        _isPreparing = false;
        var request = new SourceRequest(item, fromBeginning, isDownload, versions) { Device = device, IsRunning = isRunning, Started = started };
        if (versions.IsCompletedSuccessfully && versions.Result.Count < 2 && !isAlways) Choose(versions.Result.FirstOrDefault(), request);
        else SourceRequested?.Invoke(request);
    }

    public void Choose(JellyfinMediaSource? version, SourceRequest request)
    {
        if (request.Device is { } device)
        {
            // Wer inzwischen ein anderes Gerät gewählt oder die Verbindung getrennt hat, meint diesen Auftrag nicht mehr.
            if (Connect.Target is not { } target || device.FindIn([target]) is null) return;
            if (AddonLibrary.OwnsFile(version?.Id))
            {
                Told?.Invoke("Quellen aus Add-ons laufen nur auf diesem Gerät.");
                return;
            }
            Connect.Play(version?.Owner ?? request.Item, request.IsRunning ? Connect.Position : request.FromBeginning ? 0 : request.Item.ResumeSeconds, version?.Id);
            request.Started?.Invoke();
        }
        else if (request.IsDownload) Downloads.Add(version?.Owner ?? request.Item, version);
        else PlayRequested?.Invoke(new PlayRequest(version?.Owner ?? request.Item, request.FromBeginning, version?.Id, IsPatient: Catalog.IsOn && version?.IsUnchecked == true && !AddonLibrary.OwnsFile(version.Id)));
    }

    public void NotifyLibraryChanged()
    {
        LibraryVersion++;
        LibraryChanged?.Invoke();
    }
}
