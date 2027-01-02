using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PluuuPlayer.JellyfinKit;

public sealed class AddonException(string message) : Exception(message);

/// <summary>Eine Liste, die ein Add-on anbietet.</summary>
/// <param name="Needs">Angaben, ohne die es keine Antwort gibt, zum Beispiel der Suchtext.</param>
public sealed record AddonCatalog(string Type, string Id, string Name, IReadOnlyList<string> Takes, IReadOnlyList<string> Needs)
{
    public bool Searches => Takes.Contains("search");
    /// <summary>Lässt sich ohne weitere Angaben zeigen.</summary>
    public bool IsOpen => Needs.Count == 0;
}

/// <summary>Was ein Add-on über sich sagt, im offenen Format von Stremio. Unbekanntes und Fehlendes stört nicht.</summary>
public sealed class AddonManifest
{
    private sealed record Resource(string Name, IReadOnlyList<string>? Types, IReadOnlyList<string>? Prefixes);

    public string Id { get; }
    public string Name { get; }
    public string? Version { get; }
    public string? About { get; }
    public string? Logo { get; }
    public IReadOnlyList<AddonCatalog> Catalogs { get; }
    /// <summary>Hat eine eigene Seite zum Einstellen im Browser.</summary>
    public bool CanConfigure { get; }
    /// <summary>Läuft erst, nachdem jemand es dort eingestellt hat. Danach hat es eine neue Adresse.</summary>
    public bool MustConfigure { get; }
    private readonly List<Resource> _resources = [];

    public AddonManifest(JsonNode? json)
    {
        if (json is not JsonObject || json.Text("id") is not { } id || json.Text("name") is not { } name || json["resources"] is not JsonArray resources)
            throw new AddonException("Unter dieser Adresse gibt es kein Add-on.");
        (Id, Name, Version, About, Logo) = (id, name, json.Text("version"), json.Text("description"), json.Web("logo"));
        var (types, prefixes) = (json.Texts("types"), json.Texts("idPrefixes"));
        foreach (var entry in resources)
        {
            var title = entry is JsonObject ? entry.Text("name") : entry.AsText();
            if (title is not null) _resources.Add(new Resource(title, entry.Texts("types") ?? types, entry.Texts("idPrefixes") ?? prefixes));
        }
        Catalogs = json.Each("catalogs").Where(entry => entry.Text("type") is not null && entry.Text("id") is not null).Select(entry =>
        {
            // Ältere Add-ons nennen die Angaben in zwei eigenen Listen.
            var extra = entry.Each("extra").Where(part => part.Text("name") is not null).ToList();
            return new AddonCatalog(entry.Text("type")!, entry.Text("id")!, entry.Text("name") ?? Name,
                [.. extra.Select(part => part.Text("name")!), .. entry.Texts("extraSupported") ?? []],
                [.. extra.Where(part => part.Flag("isRequired")).Select(part => part.Text("name")!), .. entry.Texts("extraRequired") ?? []]);
        }).ToList();
        CanConfigure = json["behaviorHints"].Flag("configurable");
        MustConfigure = json["behaviorHints"].Flag("configurationRequired");
    }

    /// <summary>Ob es zu diesem Titel überhaupt etwas weiß.</summary>
    public bool Serves(string resource, string type, string id) => _resources.Any(entry => entry.Name == resource
        && (entry.Types is null || entry.Types.Contains(type)) && (entry.Prefixes is not { Count: > 0 } prefixes || prefixes.Any(prefix => id.StartsWith(prefix, StringComparison.Ordinal))));

    /// <summary>Wofür es gut ist, in Worten.</summary>
    public string Offers => string.Join(", ", new[]
    {
        Catalogs.Count > 0 ? "Listen" : null, Has("meta") ? "Beschreibungen" : null, Has("stream") ? "Quellen" : null, Has("subtitles") ? "Untertitel" : null,
    }.OfType<string>());

    public bool Has(string resource) => _resources.Any(entry => entry.Name == resource);
}

/// <summary>Ein eingetragenes Add-on. In der Adresse können Zugangsdaten stecken, deshalb gehört das nur verschlüsselt auf die Festplatte und nie in Protokolle.</summary>
public sealed record InstalledAddon(string Url, string Json, bool IsOn = true, bool OnHome = true)
{
    private AddonManifest? _manifest;
    [System.Text.Json.Serialization.JsonIgnore] public AddonManifest Manifest => _manifest ??= new AddonManifest(JsonNode.Parse(Json));
    /// <summary>Nur der Rechner, nie die ganze Adresse.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Host => new Uri(Url).Host;
    /// <summary>Seite zum Einstellen.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string ConfigureUrl => Url[..^"manifest.json".Length] + "configure";
}

/// <summary>Was die App sich zu einem Titel aus einem Add-on merkt.</summary>
public sealed record AddonMark(double Position, double Length, bool IsPlayed, DateTimeOffset Date, bool IsFavorite, JellyfinItem Item);

/// <summary>
/// Die Add-ons eines Kontos. Nach außen antworten sie wie ein kleiner Jellyfin-Server: <see cref="JellyfinClient"/> schickt Fragen nach Titeln,
/// deren Kennung mit „addon-“ beginnt, hierher statt ins Netz. Deshalb laufen sie durch dieselben Seiten und denselben Player wie alles andere.
/// </summary>
public sealed partial class AddonLibrary(HttpClient? http = null)
{
    public const string ItemPrefix = "addon-";
    /// <summary>Kennung einer Quelle aus einem Add-on.</summary>
    public const string FilePrefix = "addonfile-";

    public static bool Owns(string? id) => id?.StartsWith(ItemPrefix, StringComparison.Ordinal) == true;
    public static bool OwnsFile(string? id) => id?.StartsWith(FilePrefix, StringComparison.Ordinal) == true;

    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) })
    { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 20_000_000 };

    private readonly HttpClient _http = http ?? Shared;
    private readonly Lock _lock = new();

    /// <summary>Eingetragen, in der Reihenfolge des Nutzers.</summary>
    public IReadOnlyList<InstalledAddon> Installed { get; set; } = [];
    public Dictionary<string, AddonMark> Marks { get; private set; } = [];
    /// <summary>Stelle, gesehen oder gemerkt hat sich geändert. Kommt von irgendeinem Thread.</summary>
    public event Action? MarksChanged;
    /// <summary>Sprachen für Untertitel, die wichtigste zuerst.</summary>
    public IReadOnlyList<string> Languages { get; set; } = ["DE", "EN"];

    public Dictionary<string, AddonMark> Copy() { lock (_lock) return new(Marks); }
    public void Restore(Dictionary<string, AddonMark> marks) { lock (_lock) Marks = new(marks); }

    private IEnumerable<InstalledAddon> Active => Installed.Where(addon => addon.IsOn);
    public bool HasSources => Active.Any(addon => addon.Manifest.Has("stream")) || Repos.Any(repo => repo.Plugins.Any(plugin => plugin.IsOn));

    // Adressen

    /// <summary>Macht aus einer Eingabe die Adresse der Beschreibung. Auch „stremio://…“ und die Seite zum Einstellen gehen.</summary>
    public static string Locate(string input)
    {
        var text = input.Trim();
        if (text.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text["stremio://".Length..];
        if (!text.Contains("://")) text = "https://" + text;
        text = Unwrapped(text.Split('?', '#')[0].TrimEnd('/'));
        if (text.EndsWith("/configure", StringComparison.OrdinalIgnoreCase)) text = text[..^"/configure".Length];
        if (!text.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase)) text += "/manifest.json";
        if (text.Contains(' ') || !Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Host.Length == 0)
            throw new AddonException("Das ist keine gültige Adresse.");
        // Im Heimnetz gibt es selten ein Zertifikat. Draußen könnte sonst jemand mitlesen, was in der Adresse steht.
        if (url.Scheme == "http" && !IsNear(url.Host)) throw new AddonException("Die Adresse muss mit https:// beginnen.");
        return text;
    }

    public static bool IsNear(string host)
    {
        host = host.Trim('[', ']').ToLowerInvariant();
        if (host == "localhost" || host.EndsWith(".local", StringComparison.Ordinal)) return true;
        if (!IPAddress.TryParse(host, out var address)) return false;
        var bytes = address.GetAddressBytes();
        // Auch die Adressen von Tailscale (100.64 bis 100.127).
        return IPAddress.IsLoopback(address) || bytes.Length == 4 && (bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }

    /// <summary>Holt die Beschreibung eines Add-ons, um es einzutragen oder aufzufrischen.</summary>
    public async Task<InstalledAddon> Look(string input)
    {
        var url = Locate(input);
        return Checked(new InstalledAddon(url, (await Load(url, 15)).ToJsonString()));
    }

    private static InstalledAddon Checked(InstalledAddon found)
    {
        if (found.Manifest.MustConfigure) throw new AddonException($"„{found.Manifest.Name}“ musst du erst auf seiner Seite einstellen. Danach bekommst du dort eine neue Adresse.");
        return found;
    }

    // Listen

    /// <summary>Listen für die Startseite.</summary>
    public IReadOnlyList<(InstalledAddon Addon, AddonCatalog Catalog)> Rows =>
        Active.Where(addon => addon.OnHome).SelectMany(addon => addon.Manifest.Catalogs.Where(list => list.IsOpen).Select(list => (addon, list))).ToList();

    public static string Title(AddonCatalog list) => TypeTitle(list.Type) is { } type && !list.Name.Contains(type, StringComparison.OrdinalIgnoreCase) ? $"{list.Name} · {type}" : list.Name;

    private static string? TypeTitle(string type) => type switch { "movie" => "Filme", "series" => "Serien", "anime" => "Anime", "tv" => "Fernsehen", "channel" => "Kanäle", _ => null };

    /// <param name="skip">So viele Titel sind schon da.</param>
    public async Task<List<JellyfinItem>> Titles(InstalledAddon addon, AddonCatalog list, string? search = null, int skip = 0)
    {
        if (skip > 0 && !list.Takes.Contains("skip")) return [];
        var extra = string.Join('&', new[] { search is null ? null : $"search={Uri.EscapeDataString(search)}", skip == 0 ? null : $"skip={skip}" }.OfType<string>());
        var answer = await Ask(addon, "catalog", list.Type, list.Id, extra, 10);
        List<JellyfinItem> found = [];
        foreach (var meta in answer.Each("metas"))
        {
            if (meta.Text("id") is null || meta.Text("name") is null) continue;
            var item = Describe(meta, meta.Text("type") ?? list.Type);
            lock (_lock) _previews[item.Id] = item;
            found.Add(Marked(item));
        }
        return found.DistinctBy(item => item.Id).ToList();
    }

    /// <summary>Fragt alle Add-ons, die suchen können, und mischt ihre Treffer.</summary>
    public async Task<List<JellyfinItem>> Search(string term)
    {
        var lists = Active.SelectMany(addon => addon.Manifest.Catalogs.Where(list => list.Searches && list.Needs.All(need => need == "search")).Select(list => (addon, list))).Take(24).ToList();
        var answers = await Task.WhenAll(lists.Select(async entry =>
        {
            try { return await Titles(entry.addon, entry.list, term); }
            catch (AddonException) { return []; }
        }));
        List<JellyfinItem> found = [];
        for (var place = 0; place < 20; place++) found.AddRange(answers.Where(answer => place < answer.Count).Select(answer => answer[place]));
        return found.DistinctBy(item => item.Id).Take(60).ToList();
    }

    /// <summary>Angefangenes, und nach einer gesehenen Folge die nächste.</summary>
    public async Task<List<JellyfinItem>> Continue()
    {
        List<AddonMark> marks;
        lock (_lock) marks = [.. Marks.Values.Where(mark => mark.IsPlayed || mark.Position > 0).OrderByDescending(mark => mark.Date)];
        var latest = marks.DistinctBy(mark => mark.Item.SeriesId ?? mark.Item.Id).Where(mark => !mark.IsPlayed || mark.Item.SeriesId is not null).Take(20);
        var found = await Task.WhenAll(latest.Select(async mark =>
        {
            if (!mark.IsPlayed) return Marked(mark.Item);
            try { return (await EpisodesOf(Key.Read(mark.Item.Id)!)).SkipWhile(episode => episode.Id != mark.Item.Id).Skip(1).FirstOrDefault(episode => episode.UserData?.Played != true); }
            catch (Exception error) when (error is AddonException or JellyfinException) { return null; }
        }));
        return found.OfType<JellyfinItem>().ToList();
    }

    public List<JellyfinItem> Favorites { get { lock (_lock) return Marks.Values.Where(mark => mark.IsFavorite).OrderByDescending(mark => mark.Date).Select(mark => Marked(mark.Item)).ToList(); } }

    // Kennungen

    /// <summary>Alles, was ein Add-on braucht, um einen Titel wiederzufinden. Steckt in der Kennung selbst, damit sie nach einem Neustart noch gilt.</summary>
    private sealed record Key(string Type, string Meta, string? Video = null, int? Season = null)
    {
        public string Id => ItemPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\n', Type, Meta, Video, Season))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static Key? Read(string? id)
        {
            if (!Owns(id)) return null;
            try
            {
                var text = id![ItemPrefix.Length..].Replace('-', '+').Replace('_', '/');
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(text + new string('=', (4 - text.Length % 4) % 4))).Split('\n');
                return parts.Length != 4 ? null : new Key(parts[0], parts[1], parts[2].Length == 0 ? null : parts[2], int.TryParse(parts[3], out var season) ? season : null);
            }
            catch (FormatException) { return null; }
        }
    }

    // Angaben zu Titeln

    private readonly Dictionary<string, JellyfinItem> _previews = [];

    [GeneratedRegex(@"^tt\d+$")]
    private static partial Regex Imdb();
    [GeneratedRegex(@"\d{4}")]
    private static partial Regex YearOf();

    /// <summary>„136 min“, „2h 16min“ oder „2 Std. 16 Min.“ in Sekunden.</summary>
    internal static double? Length(string? text)
    {
        if (text is null) return null;
        var hours = Regex.Match(text, @"(\d+)\s*(?:h|std)", RegexOptions.IgnoreCase);
        var minutes = Regex.Match(hours.Success ? text[(hours.Index + hours.Length)..] : text, @"\d+");
        var total = (hours.Success ? int.Parse(hours.Groups[1].Value) * 60 : 0) + (minutes.Success && minutes.Length < 5 ? int.Parse(minutes.Value) : 0);
        return total > 0 ? total * 60 : null;
    }

    private static string Kind(JsonNode? meta, string type) => type switch
    {
        "movie" => "Movie", "series" => "Series",
        "anime" or "channel" => meta?["videos"] is JsonArray { Count: 0 } ? "Movie" : "Series",
        "tv" => "Video", _ => meta?["videos"] is JsonArray { Count: > 1 } ? "Series" : "Movie",
    };

    private static JellyfinItem Describe(JsonNode meta, string type)
    {
        var id = meta.Text("id")!;
        Dictionary<string, string?> numbers = [];
        if (meta.Text("imdb_id") is { } imdb && Imdb().IsMatch(imdb)) numbers["Imdb"] = imdb;
        else if (Imdb().IsMatch(id)) numbers["Imdb"] = id;
        if ((id.StartsWith("tmdb:", StringComparison.Ordinal) ? id.Split(':')[^1] : meta.Text("moviedb_id")) is { } tmdb && tmdb.All(char.IsAsciiDigit)) numbers["Tmdb"] = tmdb;
        var (poster, background) = (meta.Web("poster"), meta.Web("background"));
        Dictionary<string, string> pictures = [];
        if (poster is not null) pictures[meta.Text("posterShape") == "landscape" ? "Thumb" : "Primary"] = poster;
        if (poster is not null) pictures["Primary"] = poster;
        return new JellyfinItem
        {
            Id = new Key(type, id).Id, Name = meta.Text("name"), Type = Kind(meta, type), Overview = meta.Text("description"), Genres = (meta.Texts("genres") ?? meta.Texts("genre"))?.ToList(),
            Tags = type == "anime" || id.StartsWith("kitsu:", StringComparison.Ordinal) ? ["Anime"] : null,
            ProductionYear = YearOf().Match(meta.Text("releaseInfo") ?? meta.Text("year") ?? meta.Text("released") ?? "") is { Success: true } year ? int.Parse(year.Value) : null,
            CommunityRating = double.TryParse(meta.Text("imdbRating"), System.Globalization.CultureInfo.InvariantCulture, out var rating) && rating > 0 ? rating : null,
            RunTimeTicks = Length(meta.Text("runtime")) is { } seconds ? Ticks.From(seconds) : null,
            ImageTags = pictures, BackdropImageTags = background is null ? null : [background], ProviderIds = numbers,
            RemoteTrailers = meta.Each("trailers").Select(trailer => trailer.Text("source")).OfType<string>().Where(source => Regex.IsMatch(source, "^[A-Za-z0-9_-]{6,20}$")).Take(1)
                .Select(source => new RemoteTrailer($"https://www.youtube.com/watch?v={source}", null)).ToList(),
        };
    }

    /// <summary>Die ausführliche Beschreibung vom ersten Add-on, das den Titel kennt.</summary>
    private async Task<JsonNode?> Meta(Key key)
    {
        AddonException? failure = null;
        foreach (var addon in Active.Where(addon => addon.Manifest.Serves("meta", key.Type, key.Meta)))
        {
            try { if ((await Ask(addon, "meta", key.Type, key.Meta, "", 30))["meta"] is JsonObject meta && meta.Text("id") is not null && meta.Text("name") is not null) return meta; }
            catch (AddonException error) { failure = error; }
        }
        if (failure is not null && !Known(key)) throw failure;
        return null;
    }

    private bool Known(Key key) { lock (_lock) return _previews.ContainsKey(key.Id) || Marks.ContainsKey(key.Id); }

    private async Task<JellyfinItem> Whole(Key key)
    {
        if (key.Video is not null)
        {
            if ((await EpisodesOf(key)).FirstOrDefault(episode => episode.Id == key.Id) is { } episode) return episode;
            lock (_lock) if (Marks.TryGetValue(key.Id, out var mark)) return mark.Item;
            throw JellyfinException.Http(404);
        }
        var title = key with { Season = null };
        // Die Kennung bleibt, wie sie in der Liste stand, auch wenn das Add-on sie in der Beschreibung anders schreibt.
        if (await Meta(title) is { } meta) return Marked(Describe(meta, key.Type) with { Id = title.Id });
        JellyfinItem? known;
        lock (_lock) known = _previews.GetValueOrDefault(title.Id) ?? Marks.GetValueOrDefault(title.Id)?.Item;
        if (known is not null) return Marked(known);
        throw new JellyfinException("Keines deiner Add-ons kennt diesen Titel noch.");
    }

    /// <summary>Alle schon erschienenen Folgen, der Reihe nach. Extras stehen am Ende.</summary>
    private async Task<List<JellyfinItem>> EpisodesOf(Key key)
    {
        var title = new Key(key.Type, key.Meta);
        if (await Meta(title) is not { } meta) return [];
        var series = Describe(meta, key.Type);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        List<JellyfinItem> found = [];
        var place = 0;
        foreach (var video in meta.Each("videos"))
        {
            place++;
            if (video.Text("id") is not { } id || video.Text("released") is { Length: >= 10 } date && string.CompareOrdinal(date[..10], today) > 0) continue;
            var season = video.Number("season") ?? 1;
            found.Add(new JellyfinItem
            {
                Id = new Key(key.Type, key.Meta, id).Id, Type = "Episode", Name = video.Text("name") ?? video.Text("title") ?? $"Folge {video.Number("episode") ?? place}",
                IndexNumber = video.Number("episode") ?? video.Number("number") ?? place, ParentIndexNumber = season, Overview = video.Text("overview") ?? video.Text("description"),
                SeriesId = title.Id, SeriesName = series.Name, SeasonId = (title with { Season = season }).Id, RunTimeTicks = Length(video.Text("runtime")) is { } seconds ? Ticks.From(seconds) : series.RunTimeTicks,
                ImageTags = video.Web("thumbnail") is { } picture ? new() { ["Primary"] = picture } : null, SeriesPrimaryImageTag = series.ImageTags?.GetValueOrDefault("Primary"),
                ParentBackdropItemId = series.BackdropImageTags is null ? null : title.Id, ParentBackdropImageTags = series.BackdropImageTags,
                ProductionYear = video.Text("released") is { Length: >= 4 } aired && int.TryParse(aired[..4], out var year) ? year : null, Tags = series.Tags,
            });
        }
        return found.OrderBy(episode => episode.ParentIndexNumber == 0 ? int.MaxValue : episode.ParentIndexNumber).ThenBy(episode => episode.IndexNumber).Select(Marked).ToList();
    }

    private static List<JellyfinItem> SeasonsOf(Key key, List<JellyfinItem> episodes) => episodes.GroupBy(episode => episode.ParentIndexNumber!.Value).Select(season => new JellyfinItem
    {
        Id = (new Key(key.Type, key.Meta) with { Season = season.Key }).Id, Type = "Season", Name = season.Key == 0 ? "Extras" : $"Staffel {season.Key}", IndexNumber = season.Key,
        SeriesId = new Key(key.Type, key.Meta).Id, SeriesName = season.First().SeriesName,
    }).ToList();

    // Gesehen und gemerkt

    private JellyfinItem Marked(JellyfinItem item)
    {
        AddonMark? mark;
        lock (_lock) mark = Marks.GetValueOrDefault(item.Id);
        return item with
        {
            UserData = mark is null ? new UserData(0, null, false, null, IsFavorite: false)
                : new UserData(Ticks.From(mark.Position), mark.Position > 0 && mark.Length > 0 ? mark.Position / mark.Length * 100 : null, mark.IsPlayed, null, mark.Date, mark.IsFavorite),
        };
    }

    private readonly Dictionary<string, double> _lengths = [];

    /// <summary>Wie lang der Film wirklich ist. Das weiß erst der Player, und nur so steht fest, ab wann er als gesehen gilt.</summary>
    public void Measured(string itemId, double seconds)
    {
        if (Owns(itemId) && seconds > 0) lock (_lock) _lengths[itemId] = seconds;
    }

    private async Task Change(string id, Func<AddonMark, AddonMark> change)
    {
        AddonMark? known;
        lock (_lock) known = Marks.GetValueOrDefault(id);
        if (known is null)
        {
            if (Key.Read(id) is not { } key) throw JellyfinException.Http(404);
            known = new AddonMark(0, 0, false, default, false, (await Whole(key)) with { UserData = null, Overview = null });
        }
        lock (_lock)
        {
            var next = change(Marks.GetValueOrDefault(id) ?? known) with { Date = DateTimeOffset.UtcNow };
            if (next is { Position: 0, IsPlayed: false, IsFavorite: false }) Marks.Remove(id);
            else Marks[id] = next;
            // Ganz Altes fällt weg. Gemerktes bleibt.
            foreach (var old in Marks.Where(mark => !mark.Value.IsFavorite).OrderByDescending(mark => mark.Value.Date).Skip(3000).Select(mark => mark.Key).ToList()) Marks.Remove(old);
        }
        MarksChanged?.Invoke();
    }

    private Task Watched(string id, double position)
    {
        double length;
        lock (_lock) length = _lengths.GetValueOrDefault(id);
        if (length > 0 && position / length > 0.92) return Change(id, mark => mark with { Position = 0, Length = length, IsPlayed = true });
        // Nur kurz hineingeschaut.
        return position < 30 ? Task.CompletedTask : Change(id, mark => mark with { Position = position, Length = length, IsPlayed = false });
    }

    private async Task Played(Key key, bool isPlayed)
    {
        List<string> ids = [key.Id];
        if (key.Video is null && (await EpisodesOf(key)).Where(episode => key.Season is null || episode.ParentIndexNumber == key.Season).ToList() is { Count: > 0 } episodes) ids = [.. episodes.Select(episode => episode.Id)];
        foreach (var id in ids) await Change(id, mark => mark with { Position = 0, IsPlayed = isPlayed });
    }

    // Quellen

    /// <summary>Welche Quellen zusammen gefunden wurden, je Kennung. So gilt eine Auswahl auch bei Titeln aus Jellyfin.</summary>
    private readonly Dictionary<string, List<JellyfinMediaSource>> _files = [];

    /// <summary>Fragt alle Add-ons zugleich. Wer länger als zwanzig Sekunden braucht, fehlt.</summary>
    private async Task<List<JellyfinMediaSource>> Sources(string type, string video, double? length, JsonNode? included, Func<Task<PluginAsk?>> ask)
    {
        var failures = 0;
        var torrents = 0;
        var subtitles = Subtitles(type, video);
        var plugins = Repos.Any(repo => repo.Plugins.Any(plugin => plugin.IsOn)) ? Plugged() : Task.FromResult<List<(string, List<JsonNode>)>>([]);
        async Task<List<(string, List<JsonNode>)>> Plugged()
        {
            try { return await ask() is { } wanted ? await AskPlugins(wanted) : []; }
            catch (Exception error) when (error is AddonException or JellyfinException) { return []; }
        }
        var asked = Active.Where(addon => addon.Manifest.Serves("stream", type, video)).ToList();
        var answers = await Task.WhenAll(asked.Select(async addon =>
        {
            try { return (addon.Manifest.Name, Streams: (await Ask(addon, "stream", type, video, "", 5, 20)).Each("streams").ToList()); }
            catch (AddonException)
            {
                Interlocked.Increment(ref failures);
                return (addon.Manifest.Name, Streams: []);
            }
        }));
        List<JellyfinMediaSource> found = [];
        foreach (var (name, streams) in answers.Append(("Direkt", included.Each("streams").ToList())).Concat(await plugins))
            foreach (var stream in streams)
            {
                if (stream.Web("url") is not { } url)
                {
                    if (stream.Text("infoHash") is not null) torrents++;
                    continue;
                }
                found.Add(File(stream, url, name, $"{video}\n{found.Count}", length));
            }
        if (found.Count == 0)
            throw JellyfinException.NotPlayable(torrents > 0 ? "deine Add-ons liefern dafür nur Torrents, Pluuu braucht direkte Links" : asked.Count == 0 && (await plugins).Count == 0 ? "du hast dafür kein Add-on mit Quellen"
                : asked.Count > 0 && failures == asked.Count ? "deine Add-ons antworten nicht" : "deine Add-ons haben dafür keine Quelle");
        var texts = await subtitles;
        found = found.Select(source => source with { MediaStreams = [.. source.MediaStreams ?? [], .. texts] }).ToList();
        lock (_lock)
        {
            if (_files.Count > 4000) _files.Clear();
            foreach (var source in found) _files[source.Id!] = found;
        }
        return found;
    }

    private static JellyfinMediaSource File(JsonNode stream, string url, string addon, string place, double? length)
    {
        var hints = stream["behaviorHints"];
        static List<string> Lines(string? text) => (text ?? "").Split('\n', '\r').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
        // Der Name ist oft auf mehrere kurze Zeilen verteilt, etwa „Anbieter“ und „4K“.
        var lines = new List<string> { string.Join(" ", Lines(stream.Text("name"))) is { Length: > 0 } name ? name : addon };
        lines.AddRange(Lines(stream.Text("title")).Concat(Lines(stream.Text("description"))).Distinct());
        if (hints.Text("filename") is { } file && !lines.Any(line => line.Contains(file, StringComparison.OrdinalIgnoreCase))) lines.Add(file);
        if (!lines.Any(line => line.Contains(addon, StringComparison.OrdinalIgnoreCase))) lines.Add(addon);
        Dictionary<string, string?> headers = [];
        if (hints?["proxyHeaders"]?["request"] is JsonObject wanted)
            foreach (var (header, _) in wanted)
                // Ein Zeilenumbruch könnte weitere Kopfzeilen einschmuggeln.
                if (wanted.Text(header) is { } value && Regex.IsMatch(header, "^[A-Za-z0-9-]+$") && !value.Any(char.IsControl)) headers[header] = value;
        return new JellyfinMediaSource
        {
            Id = FilePrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{url}\n{place}")))[..24].ToLowerInvariant(), Name = string.Join('\n', lines), Path = url, Protocol = "Http", IsRemote = true,
            SupportsDirectPlay = true, SupportsTranscoding = false, RequiredHttpHeaders = headers, Size = hints.Long("videoSize"), RunTimeTicks = length is { } seconds ? Ticks.From(seconds) : null,
            MediaStreams = Texts(stream.Each("subtitles"), 10),
        };
    }

    private static List<JellyfinStream> Texts(IEnumerable<JsonNode> entries, int limit) => entries.Where(entry => entry.Web("url") is not null).Take(limit).Select(entry =>
    {
        var url = entry.Web("url")!;
        var format = System.IO.Path.GetExtension(url.Split('?')[0]).TrimStart('.').ToLowerInvariant();
        return new JellyfinStream { Type = "Subtitle", IsExternal = true, DeliveryUrl = url, Language = entry.Text("lang"), Codec = format is "vtt" or "ass" or "ssa" ? format : "srt", Title = "Add-on" };
    }).ToList();

    /// <summary>Untertitel aus Add-ons. Sie nennen oft hundert, die App nimmt je Sprache die ersten zwei. Auf sie wartet der Film nicht lange.</summary>
    private async Task<List<JellyfinStream>> Subtitles(string type, string video)
    {
        var answers = await Task.WhenAll(Active.Where(addon => addon.Manifest.Serves("subtitles", type, video)).Select(async addon =>
        {
            try { return (await Ask(addon, "subtitles", type, video, "", 30, 5)).Each("subtitles").ToList(); }
            catch (AddonException) { return []; }
        }));
        var all = answers.SelectMany(answer => answer).ToList();
        return Languages.Distinct().Take(3).SelectMany(language => Texts(all.Where(entry => VersionInfo.LanguageCode(entry.Text("lang")) == language), 2)).ToList();
    }

    /// <summary>Quellen aus Add-ons zu einem Titel aus Jellyfin, erkannt an seiner Nummer bei IMDb.</summary>
    /// <param name="series">Bei einer Folge ihre Serie.</param>
    public async Task<List<JellyfinMediaSource>> Sources(JellyfinItem item, JellyfinItem? series = null)
    {
        static string? Number(JellyfinItem? item) => (item?.ProviderIds ?? []).FirstOrDefault(id => id.Key.Equals("Imdb", StringComparison.OrdinalIgnoreCase)).Value is { } id && Imdb().IsMatch(id) ? id : null;
        // Plugins suchen nach der Nummer bei TMDB. Kennt Jellyfin sie nicht, hilft vielleicht ein Add-on.
        async Task<string?> Tmdb(JellyfinItem? known, string type, string number) =>
            (known?.ProviderIds ?? []).FirstOrDefault(id => id.Key.Equals("Tmdb", StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } found ? found : (await Meta(new Key(type, number))).Text("moviedb_id");
        if (item.Kind == ItemKind.Movie && Number(item) is { } movie)
            return await Sources("movie", movie, item.RuntimeSeconds, null, async () => await Tmdb(item, "movie", movie) is { } id ? new PluginAsk(id, true, null, null) : null);
        if (item is { Kind: ItemKind.Episode, ParentIndexNumber: { } season, IndexNumber: { } episode } && Number(series) is { } show) 
            return await Sources("series", $"{show}:{season}:{episode}", item.RuntimeSeconds, null, async () => await Tmdb(series, "series", show) is { } id ? new PluginAsk(id, false, season, episode) : null);
        throw JellyfinException.NotPlayable("Jellyfin kennt zu diesem Titel keine Nummer bei IMDb");
    }

    private static string? Tmdb(Key key, JsonNode? meta) => (key.Meta.StartsWith("tmdb:", StringComparison.Ordinal) ? key.Meta.Split(':')[^1] : meta.Text("moviedb_id")) is { } id && id.All(char.IsAsciiDigit) ? id : null;

    private async Task<List<JellyfinMediaSource>> Sources(Key key)
    {
        if (key.Video is { } video)
        {
            var series = await Meta(new Key(key.Type, key.Meta));
            var entry = series.Each("videos").FirstOrDefault(entry => entry.Text("id") == video);
            return await Sources(key.Type, video, null, entry, () => Task.FromResult(Tmdb(key, series) is { } show && entry.Number("season") is { } season && (entry.Number("episode") ?? entry.Number("number")) is { } number
                ? new PluginAsk(show, false, season, number) : null));
        }
        var meta = await Meta(key);
        // Manche Filme haben eine eigene Kennung für die Quellen.
        var id = meta?["behaviorHints"].Text("defaultVideoId") ?? key.Meta;
        return await Sources(key.Type, id, Length(meta.Text("runtime")), meta.Each("videos").FirstOrDefault(entry => entry.Text("id") == id) ?? meta,
            () => Task.FromResult(key.Type == "movie" && Tmdb(key, meta) is { } movie ? new PluginAsk(movie, true, null, null) : null));
    }

    // Antworten wie von Jellyfin

    /// <summary>Beantwortet eine Anfrage, die zu einem Add-on gehört. null: Sie gehört dem Server.</summary>
    public async Task<string?> Respond(string method, string path, IReadOnlyList<(string Name, string? Value)> query, string? body)
    {
        string? Asked(string name) => query.FirstOrDefault(part => part.Name == name).Value;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var id = parts.FirstOrDefault(Owns) ?? new[] { "seriesId", "parentId", "ids" }.Select(Asked).FirstOrDefault(Owns);
        JsonNode? sent = null;
        if (body is not null && (path.EndsWith("/PlaybackInfo", StringComparison.Ordinal) || path.StartsWith("/Sessions/Playing", StringComparison.Ordinal)))
        {
            sent = JsonNode.Parse(body);
            if (id is null && Owns(sent.Text("ItemId"))) id = sent.Text("ItemId");
            if (path.EndsWith("/PlaybackInfo", StringComparison.Ordinal) && OwnsFile(sent.Text("MediaSourceId")))
            {
                List<JellyfinMediaSource>? known;
                lock (_lock) known = _files.GetValueOrDefault(sent.Text("MediaSourceId")!);
                if (known is not null) return Text(new { MediaSources = known, PlaySessionId = "addon" });
                // Die Auswahl stammt von vor dem Neustart. Dann zählt der Titel.
                if (id is null) throw JellyfinException.NotPlayable("diese Quelle ist abgelaufen");
            }
        }
        if (Key.Read(id) is not { } key) return null;
        try
        {
            switch (parts)
            {
                case ["Items", _, "PlaybackInfo"]: return Text(new { MediaSources = await Sources(key), PlaySessionId = "addon" });
                case ["Items", _]: return Text(await Whole(key));
                case ["Items", _, "Ancestors"] or ["Items", _, "SpecialFeatures"] or ["Items", _, "LocalTrailers"]: return "[]";
                case ["Shows", _, "Seasons"]: return Page(SeasonsOf(key, await EpisodesOf(key)));
                case ["Shows", _, "Episodes"]:
                    IEnumerable<JellyfinItem> episodes = await EpisodesOf(key);
                    var season = Key.Read(Asked("seasonId"))?.Season ?? (int.TryParse(Asked("season"), out var number) ? number : null);
                    if (season is not null) episodes = episodes.Where(episode => episode.ParentIndexNumber == season);
                    if (Asked("startItemId") is { } start) episodes = episodes.SkipWhile(episode => episode.Id != start);
                    return Page(episodes.Take(int.TryParse(Asked("limit"), out var limit) ? limit : int.MaxValue));
                case ["Shows", "NextUp"]:
                    var all = await EpisodesOf(key);
                    return Page((all.FirstOrDefault(episode => episode.ResumeSeconds > 0) ?? all.Skip(all.FindLastIndex(episode => episode.UserData?.Played == true) + 1).FirstOrDefault()) is { } next ? [next] : []);
                case ["Items"] when Asked("ids") is { } ids: return Page((await Task.WhenAll(ids.Split(',').Select(Key.Read).OfType<Key>().Select(Whole))));
                case ["Items"]: return Page(await EpisodesOf(key));
                case ["Sessions", "Playing", "Progress" or "Stopped"]:
                    await Watched(key.Id, Ticks.Seconds(sent?["PositionTicks"]?.GetValue<long>() ?? 0));
                    return "{}";
                case ["Sessions", ..]: return "{}";
                case ["UserPlayedItems", _]:
                    await Played(key, method == "POST");
                    return "{}";
                case ["UserFavoriteItems", _]:
                    await Change(key.Id, mark => mark with { IsFavorite = method == "POST" });
                    return "{}";
                default: return method == "GET" ? Page([]) : "{}";
            }
        }
        catch (AddonException error) { throw new JellyfinException(error.Message); }
    }

    private static string Text(object value) => JsonSerializer.Serialize(value, value.GetType(), JellyfinJson.Options);
    private static string Page(IEnumerable<JellyfinItem> items) => Text(new { Items = items.ToList() });

    // Anfragen

    private readonly Dictionary<string, (DateTime Until, JsonNode Answer)> _known = [];

    /// <param name="minutes">So lange gilt die Antwort auch ohne neue Frage.</param>
    private async Task<JsonNode> Ask(InstalledAddon addon, string resource, string type, string id, string extra, int minutes, int timeout = 20)
    {
        var url = $"{addon.Url[..^"/manifest.json".Length]}/{resource}/{Uri.EscapeDataString(type)}/{Uri.EscapeDataString(id)}{(extra.Length == 0 ? "" : "/" + extra)}.json";
        lock (_lock) if (_known.TryGetValue(url, out var known) && known.Until > DateTime.UtcNow) return known.Answer;
        var answer = await Load(url, timeout);
        lock (_lock)
        {
            if (_known.Count > 300) _known.Clear();
            _known[url] = (DateTime.UtcNow.AddMinutes(minutes), answer);
        }
        return answer;
    }

    /// <summary>Das Token von Jellyfin geht hier nie mit.</summary>
    private async Task<JsonNode> Load(string url, int timeout)
    {
        try { return JsonNode.Parse(await Bytes(url, timeout)) is { } found and not JsonValue ? found : throw new AddonException("Unter dieser Adresse gibt es kein Add-on."); }
        catch (JsonException) { throw new AddonException("Unter dieser Adresse gibt es kein Add-on."); }
    }

    private async Task<byte[]> Bytes(string url, int timeout)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", "PluuuPlayer");
            using var response = await _http.SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode) throw new AddonException($"Das Add-on meldet einen Fehler (HTTP {(int)response.StatusCode}).");
            return await response.Content.ReadAsByteArrayAsync(limit.Token);
        }
        catch (OperationCanceledException) { throw new AddonException("Das Add-on antwortet nicht."); }
        catch (HttpRequestException) { throw new AddonException("Keine Verbindung zum Add-on."); }
    }
}

/// <summary>Nachsichtiges Lesen: Add-ons schreiben Zahlen mal als Text und lassen vieles weg.</summary>
internal static class LooseJson
{
    public static string? AsText(this JsonNode? node) => node is JsonValue value && value.GetValueKind() is var kind
        ? kind == JsonValueKind.String ? value.GetValue<string>() is { Length: > 0 } text ? text : null : kind == JsonValueKind.Number ? value.ToJsonString() : null : null;

    private static JsonNode? Child(JsonNode? node, string name) => node is JsonObject known && known.TryGetPropertyValue(name, out var value) ? value : null;

    public static string? Text(this JsonNode? node, string name) => Child(node, name).AsText();
    public static int? Number(this JsonNode? node, string name) => int.TryParse(node.Text(name), out var number) ? number : null;
    public static long? Long(this JsonNode? node, string name) => long.TryParse(node.Text(name), out var number) ? number : null;
    public static bool Flag(this JsonNode? node, string name) => Child(node, name) is JsonValue value && value.GetValueKind() == JsonValueKind.True;
    public static IReadOnlyList<string>? Texts(this JsonNode? node, string name) => Child(node, name) is JsonArray list ? list.Select(AsText).OfType<string>().ToList() : null;
    public static IEnumerable<JsonNode> Each(this JsonNode? node, string name) => Child(node, name) is JsonArray list ? list.Where(entry => entry is JsonObject).Select(entry => entry!) : [];
    /// <summary>Nur Adressen im Netz, nichts anderes.</summary>
    public static string? Web(this JsonNode? node, string name) => node.Text(name) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? text : null;
}
