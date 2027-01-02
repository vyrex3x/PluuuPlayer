using PluuuPlayer.JellyfinKit;

namespace PluuuPlayer.Core;

/// <summary>Eine Reihe aus Add-ons. Ohne <paramref name="Catalog"/> ist sie schon vollständig.</summary>
public sealed record AddonShelf(string Id, string Title, List<JellyfinItem> Items, InstalledAddon? Addon = null, AddonCatalog? Catalog = null);

/// <summary>Add-ons im Format von Stremio. Jedes Konto hat seine eigenen. Ohne Add-on fragt hier niemand irgendetwas.</summary>
public sealed class AddonCenter
{
    private sealed record Mine(List<InstalledAddon> Installed, Dictionary<string, AddonMark> Marks, List<PluginRepo>? Repos = null);
    private sealed record Saved(Dictionary<string, Mine> Accounts);
    private const string File = "addons";
    private static readonly Lock Writing = new();

    /// <summary>Zwei Add-ons, die das Team von Stremio selbst betreibt. Nur als Vorschlag, eingetragen ist nichts.</summary>
    public static readonly (string Name, string About, string Url)[] Suggestions =
    [
        ("Cinemeta", "Listen, Suche und Beschreibungen für Filme und Serien", "https://v3-cinemeta.strem.io/manifest.json"),
        ("OpenSubtitles", "Untertitel in vielen Sprachen", "https://opensubtitles-v3.strem.io/manifest.json"),
    ];

    private readonly Func<string> _language;
    private string? _account;
    private AddonLibrary _library = new();
    private DateTime _loadedAt;
    private int _run;

    public AddonCenter(Func<string> language) => _language = language;

    public event Action? Changed;
    public IReadOnlyList<InstalledAddon> Installed => _library.Installed;
    public IReadOnlyList<PluginRepo> Repos => _library.Repos;
    /// <summary>Was ein Plugin zuletzt gemeldet hat.</summary>
    public string? Report(Plugin plugin) => _library.Reports.GetValueOrDefault(plugin.File);
    public bool IsEmpty => _library.Installed.Count == 0;
    public bool HasSources => _library.HasSources;
    public List<AddonShelf> Shelves { get; private set; } = [];
    private AddonShelf? _started, _favorites;

    private static Saved All => Vault.Load<Saved>(File) ?? new Saved([]);

    /// <summary>Beginnt für ein Konto von vorn. Vom vorigen bleibt nichts übrig.</summary>
    public void Attach(JellyfinClient? client)
    {
        var account = client?.Credentials is { } credentials ? $"{client.BaseUrl.AbsoluteUri.TrimEnd('/')}|{credentials.UserId}" : null;
        var library = new AddonLibrary();
        (_account, _library, _loadedAt, Shelves, _started, _favorites) = (account, library, default, [], null, null);
        _run++;
        if (client is not null) client.Addons = library;
        if (account is null) return;
        if (All.Accounts.GetValueOrDefault(account) is { } mine)
        {
            library.Installed = mine.Installed.Where(IsReadable).ToList();
            library.Repos = mine.Repos ?? [];
            library.Restore(mine.Marks);
        }
        library.MarksChanged += () => Save(account, library);
        Speak();
    }

    private static bool IsReadable(InstalledAddon addon)
    {
        try { return addon.Manifest.Name.Length > 0; }
        catch (Exception error) when (error is AddonException or System.Text.Json.JsonException) { return false; }
    }

    private void Speak() => _library.Languages = new[] { _language().ToUpperInvariant(), "DE", "EN" }.Where(language => language.Length > 0).ToList();

    private static void Save(string account, AddonLibrary library)
    {
        lock (Writing)
        {
            var all = All.Accounts;
            all[account] = new Mine([.. library.Installed], library.Copy(), [.. library.Repos]);
            Vault.Save(File, new Saved(all));
        }
    }

    private void Change(IEnumerable<InstalledAddon> installed)
    {
        if (_account is not { } account) return;
        _library.Installed = installed.ToList();
        Save(account, _library);
        _loadedAt = default;
        _run++;
        Shelves = [];
        Changed?.Invoke();
        _ = Load();
    }

    // Eintragen und verwalten

    /// <summary>Trägt ein Add-on oder ein Verzeichnis mit Plugins ein.</summary>
    /// <returns>Sein Name.</returns>
    public async Task<string> Add(string address)
    {
        var library = _library;
        var (addon, repo) = await library.LookFor(address);
        if (library != _library) throw new AddonException("Das Konto hat inzwischen gewechselt.");
        if (repo is not null)
        {
            Update(repo);
            return repo.Name;
        }
        var found = addon!;
        // Dieselbe Adresse noch einmal frischt nur auf. Mit anderer Einstellung darf dasselbe Add-on mehrmals da sein.
        if (Installed.Any(other => other.Url == found.Url)) Change(Installed.Select(other => other.Url == found.Url ? other with { Json = found.Json } : other));
        else Change(Installed.Append(found));
        return found.Manifest.Name;
    }

    public void Update(PluginRepo repo) => Change(Repos.Any(other => other.Url == repo.Url) ? Repos.Select(other => other.Url == repo.Url ? repo : other) : Repos.Append(repo));
    public void Remove(PluginRepo repo) => Change(Repos.Where(other => other.Url != repo.Url));

    private void Change(IEnumerable<PluginRepo> repos)
    {
        if (_account is not { } account) return;
        _library.Repos = repos.ToList();
        Save(account, _library);
        Changed?.Invoke();
    }

    public void Update(InstalledAddon addon) => Change(Installed.Select(other => other.Url == addon.Url ? addon : other));
    public void Remove(InstalledAddon addon) => Change(Installed.Where(other => other.Url != addon.Url));

    /// <summary>Weiter vorn heißt: Seine Reihen und Quellen stehen oben.</summary>
    public void Move(InstalledAddon addon, int step)
    {
        var list = Installed.ToList();
        var from = list.FindIndex(other => other.Url == addon.Url);
        var to = from + step;
        if (from < 0 || to < 0 || to >= list.Count) return;
        (list[from], list[to]) = (list[to], list[from]);
        Change(list);
    }

    // Reihen

    /// <summary>Alle Reihen für die Startseite. Die Listen nach einer halben Stunde neu, Angefangenes jedes Mal.</summary>
    public async Task Load(bool isForced = false)
    {
        Speak();
        if (IsEmpty && _library.Marks.Count == 0) return;
        var (run, library) = (++_run, _library);
        try
        {
            var started = await library.Continue();
            if (run != _run) return;
            _started = started.Count == 0 ? null : new AddonShelf("weiter", "Weiterschauen aus Add-ons", started);
            _favorites = library.Favorites is { Count: > 0 } loved ? new AddonShelf("gemerkt", "Favoriten aus Add-ons", loved) : null;
            Changed?.Invoke();
            if (!isForced && DateTime.UtcNow - _loadedAt < TimeSpan.FromMinutes(30)) return;
            // Manche Add-ons bringen hundert Listen mit.
            var rows = library.Rows.Take(40).ToList();
            var found = await Task.WhenAll(rows.Select(async row =>
            {
                try { return new AddonShelf($"{row.Addon.Url} {row.Catalog.Type} {row.Catalog.Id}", AddonLibrary.Title(row.Catalog), await library.Titles(row.Addon, row.Catalog), row.Addon, row.Catalog); }
                catch (AddonException) { return null; }
            }));
            if (run != _run) return;
            var full = found.OfType<AddonShelf>().Where(shelf => shelf.Items.Count > 0).ToList();
            // Ohne Netz bleibt stehen, was schon da war.
            if (full.Count > 0 || rows.Count == 0) Shelves = full;
            if (found.All(shelf => shelf is not null)) _loadedAt = DateTime.UtcNow;
            Changed?.Invoke();
        }
        catch (Exception error) when (error is JellyfinException or OperationCanceledException) { }
    }

    public IEnumerable<AddonShelf> Rows => new[] { _started, _favorites }.OfType<AddonShelf>().Concat(Shelves);

    public Task<List<JellyfinItem>> Search(string term) => _library.Search(term);
    public Task<List<JellyfinItem>> Titles(InstalledAddon addon, AddonCatalog list, int skip) => _library.Titles(addon, list, skip: skip);
}
