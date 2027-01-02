using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PluuuPlayer.JellyfinKit;

public class JellyfinException(string message, bool isUnauthorized = false, int status = 0) : Exception(message)
{
    public bool IsUnauthorized { get; } = isUnauthorized;
    /// <summary>Fehlernummer des Servers, 0 ohne Antwort.</summary>
    public int Status { get; } = status;

    public static JellyfinException InvalidAddress => new("Das ist keine gültige Serveradresse.");
    public static JellyfinException ServerNotFound => new("Unter dieser Adresse antwortet kein Jellyfin-Server.");
    public static JellyfinException NotJellyfin => new("Der Server antwortet, ist aber kein Jellyfin-Server.");
    public static JellyfinException Unauthorized => new("Anmeldung abgelehnt. Prüfe Benutzername und Passwort.", isUnauthorized: true);
    public static JellyfinException Unexpected => new("Der Server hat unerwartet geantwortet.");
    public static JellyfinException Http(int status) => new(status == 403
        ? "Dein Benutzer darf das auf diesem Server nicht. Der Verwalter kann es in Jellyfin freischalten." : $"Der Server meldet einen Fehler (HTTP {status}).", status: status);
    public static JellyfinException NotPlayable(string? reason = null) =>
        new($"Dieser Titel lässt sich nicht abspielen{(reason is null ? "" : $" ({reason})")}.") { IsNotPlayable = true };
    /// <summary>Der Server hat geantwortet, kennt aber keine Datei dazu.</summary>
    public bool IsNotPlayable { get; private init; }
}

public sealed record ClientInfo(string Client, string Device, string DeviceId, string Version);

public enum ImageShape { Poster, Landscape }

public sealed partial class JellyfinClient(Uri baseUrl, ClientInfo info, Credentials? credentials = null, HttpClient? http = null)
{
    private static readonly HttpClient Shared = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly HttpClient _http = http ?? Shared;

    public Uri BaseUrl { get; } = baseUrl;
    public ClientInfo Info { get; } = info;
    public Credentials? Credentials { get; } = credentials;

    /// <summary>Der Server hat das Token abgelehnt. Kommt von irgendeinem Thread. Ob die Anmeldung wirklich vorbei ist, sagt <see cref="IsSignedOut"/>.</summary>
    public Action? Refused { get; set; }

    /// <summary>Beantwortet alles zu Titeln aus Add-ons, ohne den Server zu fragen.</summary>
    public AddonLibrary? Addons { get; set; }

    /// <summary>Ob der Server dieses Token gar nicht mehr annimmt. Einzelne Adressen lehnen manchmal ab, obwohl die Anmeldung noch gilt.</summary>
    public async Task<bool> IsSignedOut()
    {
        if (Credentials is not { } credentials) return false;
        // Eine Kopie ohne Refused, sonst löste die Nachfrage gleich die nächste aus.
        try { await SignedIn(credentials).SendWithoutResult(HttpMethod.Get, "/Users/Me"); }
        catch (JellyfinException error) { return error.IsUnauthorized; }
        return false;
    }

    public JellyfinClient SignedIn(Credentials credentials) => new(BaseUrl, Info, credentials, _http);

    // Server finden

    [GeneratedRegex("(?<!/)/web(/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex BrowserPath();

    /// <summary>Macht aus einer Eingabe wie "192.168.1.5:8096" die Adressen, die der Reihe nach probiert werden.</summary>
    public static List<Uri> CandidateUrls(string input)
    {
        // Aus dem Browser kopierte Adressen enden oft auf /web/#/home.
        var text = BrowserPath().Replace(input.Trim(), "").TrimEnd('/');
        if (text.Length == 0 || text.Contains(' ')) return [];
        string[] addresses;
        if (text.Contains("://")) addresses = [text];
        else
        {
            var parts = text.Split('/', 2);
            var path = parts.Length > 1 ? "/" + parts[1] : "";
            addresses = parts[0].Contains(':')
                ? [$"http://{text}", $"https://{text}"]
                : [$"https://{text}", $"http://{text}", $"http://{parts[0]}:8096{path}"];
        }
        return addresses.Select(address => Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" ? url : null)
            .OfType<Uri>().ToList();
    }

    /// <summary>Sucht den Server und liefert einen Client mit der endgültigen Adresse, also nach Weiterleitungen.</summary>
    public static async Task<(JellyfinClient Client, PublicSystemInfo Server)> Discover(
        string input, ClientInfo info, HttpClient? http = null, CancellationToken cancel = default)
    {
        var candidates = CandidateUrls(input);
        if (candidates.Count == 0) throw JellyfinException.InvalidAddress;
        var failure = JellyfinException.ServerNotFound;
        foreach (var candidate in candidates)
        {
            var client = new JellyfinClient(candidate, info, http: http);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = client.Request(HttpMethod.Get, PublicInfoPath);
                using var response = await client._http.SendAsync(request, timeout.Token);
                if (response.StatusCode != HttpStatusCode.OK) continue;
                failure = JellyfinException.NotJellyfin;
                var server = await response.Content.ReadFromJsonAsync<PublicSystemInfo>(JellyfinJson.Options, timeout.Token);
                if (server?.Id is null) continue;
                var finalUrl = response.RequestMessage?.RequestUri is { } url ? BaseUrlFromPublicInfo(url) : null;
                return (new JellyfinClient(finalUrl ?? candidate, info, http: http), server);
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or IOException or NotSupportedException
                || error is OperationCanceledException && !cancel.IsCancellationRequested) { }
        }
        cancel.ThrowIfCancellationRequested();
        throw failure;
    }

    private const string PublicInfoPath = "/System/Info/Public";

    internal static Uri? BaseUrlFromPublicInfo(Uri url)
    {
        var text = url.AbsoluteUri;
        var index = text.LastIndexOf(PublicInfoPath, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : new Uri(text[..index]);
    }

    // Anmelden

    public async Task<JellyfinClient> SignIn(string userName, string password, CancellationToken cancel = default) =>
        SignedIn(await Send<AuthenticationResult>(HttpMethod.Post, "/Users/AuthenticateByName", body: new { Username = userName, Pw = password }, cancel: cancel));

    public async Task<bool> IsQuickConnectEnabled(CancellationToken cancel = default)
    {
        try { return await Send<bool>(HttpMethod.Get, "/QuickConnect/Enabled", cancel: cancel); }
        catch (Exception error) when (error is not OperationCanceledException) { return false; }
    }

    public Task<QuickConnectState> StartQuickConnect(CancellationToken cancel = default) =>
        Send<QuickConnectState>(HttpMethod.Post, "/QuickConnect/Initiate", cancel: cancel);

    public Task<QuickConnectState> QuickConnectState(string secret, CancellationToken cancel = default) =>
        Send<QuickConnectState>(HttpMethod.Get, "/QuickConnect/Connect", [("secret", secret)], cancel: cancel);

    public async Task<JellyfinClient> SignIn(string quickConnectSecret, CancellationToken cancel = default) =>
        SignedIn(await Send<AuthenticationResult>(HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", body: new { Secret = quickConnectSecret }, cancel: cancel));

    public Task SignOut() => SendWithoutResult(HttpMethod.Post, "/Sessions/Logout");

    private JellyfinClient SignedIn(AuthenticationResult result) =>
        SignedIn(new Credentials(result.User.Id, result.User.Name ?? "", result.AccessToken));

    // Mediathek

    public async Task<List<JellyfinItem>> Libraries() => (await Page("/UserViews", [])).Items;

    public async Task<List<JellyfinItem>> ResumeItems(string[]? types = null, int limit = 20) =>
        (await Page("/UserItems/Resume", [.. Lean, ("limit", $"{limit}"), ("mediaTypes", "Video"), ("enableTotalRecordCount", "false"), .. Types(types)])).Items;

    public async Task<List<JellyfinItem>> NextUp(int limit = 20) =>
        (await Page("/Shows/NextUp", [.. Lean, ("enableTotalRecordCount", "false"), ("limit", $"{limit}"), ("enableResumable", "false")])).Items;

    public Task<List<JellyfinItem>> Latest(string libraryId, int limit = 20) =>
        Send<List<JellyfinItem>>(HttpMethod.Get, "/Items/Latest", [.. UserQuery, .. Lean, ("parentId", libraryId), ("limit", $"{limit}")]);

    public Task<ItemsPage> Items(
        string? parentId = null, string[]? types = null, string? searchTerm = null, bool recursive = true, int startIndex = 0, int limit = 60)
    {
        List<(string, string?)> query =
        [
            .. Lean, ("recursive", recursive ? "true" : "false"), ("sortBy", "SortName"), ("sortOrder", "Ascending"),
            ("startIndex", $"{startIndex}"), ("limit", $"{limit}"), .. Types(types),
        ];
        if (parentId is not null) query.Add(("parentId", parentId));
        if (searchTerm is not null) query.AddRange([("searchTerm", searchTerm), ("fields", "OriginalTitle"), ("fields", "Genres"), ("fields", "Tags"), ("fields", "ProviderIds")]);
        return Page("/Items", query);
    }

    /// <summary>Titel einer Mediathek oder Sammlung, seitenweise.</summary>
    public async Task<ItemsPage> Titles(JellyfinItem library, int startIndex = 0, int limit = 60)
    {
        string[] types = library.CollectionType switch { "movies" => ["Movie"], "tvshows" => ["Series"], _ => [] };
        if (types.Length > 0)
        {
            var page = await Items(library.Id, types, startIndex: startIndex, limit: limit);
            if (page.Items.Count > 0 || page.TotalRecordCount > 0) return page;
        }
        // Mediatheken aus Plugins finden ihre Titel oft nur ohne Typfilter und ohne Unterordner.
        return await Items(library.Id, recursive: false, startIndex: startIndex, limit: limit);
    }

    /// <summary>
    /// Titel aus dem ganzen Server, zum Beispiel alle Filme eines Genres. Seitenweise und ohne Gesamtzahl, denn
    /// das Zählen dauert auf großen Servern länger als das Suchen.
    /// </summary>
    public async Task<List<JellyfinItem>> Titles(TitleQuery query, int startIndex = 0, int limit = 60)
    {
        List<(string, string?)> items =
        [
            .. Lean, ("recursive", query.IsDeep ? "true" : "false"), ("startIndex", $"{startIndex}"), ("limit", $"{limit}"), ("enableTotalRecordCount", "false"),
            ("fields", "Genres"), ("fields", "Tags"), ("fields", "ProviderIds"), .. query.SortParameters, .. Types(query.Types),
        ];
        if (query.ParentId is { } parentId) items.Add(("parentId", parentId));
        if (query.Genre is { } genre) items.Add(("genres", genre));
        if (query.Tag is { } tag) items.Add(("tags", tag));
        if (query.Ids is { } ids) items.Add(("ids", string.Join(',', ids)));
        items.AddRange(query.Filter?.Parameters(isStarted: query.Ids is not null) ?? []);
        return (await Page("/Items", items)).Items;
    }

    public async Task<List<string>> Genres(string[] types) =>
        (await Page("/Genres", [("sortBy", "SortName"), ("enableImages", "false"), ("enableTotalRecordCount", "false"), .. Types(types)]))
        .Items.Select(item => item.Name).OfType<string>().ToList();

    /// <summary>Alle Filme und Serien in Kurzform, damit die Suche ohne Wartezeit Vorschläge machen kann.</summary>
    public async Task<List<JellyfinItem>> TitleIndex(int limit = 4000) => (await Page("/Items",
    [
        ("recursive", "true"), .. Types(["Movie", "Series"]), ("enableUserData", "false"), ("enableTotalRecordCount", "false"),
        ("enableImageTypes", "Primary"), ("imageTypeLimit", "1"), ("fields", "ProviderIds"), ("fields", "OriginalTitle"), ("fields", "Genres"), ("limit", $"{limit}"),
    ])).Items;

    /// <summary>Treffer samt ihren Kennungen, um einen Titel aus einem anderen Katalog sicher wiederzuerkennen.</summary>
    public async Task<List<JellyfinItem>> Lookup(string title, bool isMovie, int limit = 24) => (await Page("/Items",
    [
        .. Lean, ("recursive", "true"), ("searchTerm", title), .. Types([isMovie ? "Movie" : "Series"]), ("enableTotalRecordCount", "false"), ("fields", "ProviderIds"), ("fields", "OriginalTitle"), ("fields", "Genres"), ("fields", "Tags"), ("limit", $"{limit}"),
    ])).Items;

    public async Task<List<JellyfinPerson>> People(string term, int limit = 8) =>
        (await Page("/Persons", [("searchTerm", term), ("limit", $"{limit}")]))
        .Items.Select(item => new JellyfinPerson(item.Id, item.Name, null, null, item.ImageTag("Primary"))).ToList();

    // Downloads

    private sealed record UserResponse(UserPolicy? Policy);
    private sealed record UserPolicy(bool? EnableContentDownloading);

    /// <summary>Ob der Verwalter des Servers diesem Benutzer Downloads erlaubt.</summary>
    public async Task<bool> AllowsDownloads() =>
        (await Send<UserResponse>(HttpMethod.Get, "/Users/Me")).Policy?.EnableContentDownloading ?? true;

    /// <summary>Vorschläge des Servers, passend zu dem, was der Benutzer schaut.</summary>
    public async Task<List<JellyfinItem>> Suggestions(int limit = 12) =>
        (await Page("/Items/Suggestions", [("enableTotalRecordCount", "false"), ("type", "Movie"), ("type", "Series"), ("limit", $"{limit}")])).Items;

    public Task<JellyfinItem> Item(string id) => Send<JellyfinItem>(HttpMethod.Get, $"/Items/{id}", UserQuery);

    /// <summary>Kennzeichnet einen Titel als Anime, wenn er in einer Mediathek mit „Anime“ im Namen liegt. Manche Server tragen gar kein Genre ein.</summary>
    public async Task<JellyfinItem> Recognized(JellyfinItem item)
    {
        if (item.IsAnime || item.Kind is not (ItemKind.Movie or ItemKind.Series)) return item;
        try
        {
            var above = await Send<List<JellyfinItem>>(HttpMethod.Get, $"/Items/{item.Id}/Ancestors", UserQuery);
            return above.Any(folder => folder.Title.Contains("anime", StringComparison.OrdinalIgnoreCase)) ? item.AsAnime() : item;
        }
        catch (JellyfinException) { return item; }
    }

    public async Task<List<JellyfinItem>> Similar(string itemId, int limit = 16) =>
        (await Page($"/Items/{itemId}/Similar", [("limit", $"{limit}")])).Items.Where(item => item.Id != itemId).ToList();

    public async Task<List<JellyfinItem>> Titles(JellyfinPerson person) => (await Page("/Items",
        [("personIds", person.Id), ("recursive", "true"), .. Types(["Movie", "Series"]), ("sortBy", "PremiereDate"), ("sortOrder", "Descending"), ("limit", "100")])).Items;

    public async Task<List<JellyfinItem>> Seasons(string seriesId) => (await Page($"/Shows/{seriesId}/Seasons", [])).Items;

    public async Task<List<JellyfinItem>> Episodes(string seriesId, string seasonId) =>
        (await Page($"/Shows/{seriesId}/Episodes", [("seasonId", seasonId), ("fields", "Overview")])).Items;

    /// <summary>Alle Folgen einer Serie ohne den Umweg über Staffeln, sortiert. Manche Plugins liefern keine Staffeln.</summary>
    public async Task<List<JellyfinItem>> AllEpisodes(string seriesId) => (await Page("/Items",
        [("parentId", seriesId), ("recursive", "true"), .. Types(["Episode"]), ("sortBy", "ParentIndexNumber"), ("sortBy", "IndexNumber"), ("fields", "Overview")])).Items;

    /// <summary>Eine bestimmte Folge einer Serie. Manche Plugins kennen keine Staffeln, dann hilft die ganze Liste.</summary>
    public async Task<JellyfinItem?> Episode(string seriesId, int season, int number)
    {
        bool IsWanted(JellyfinItem item) => item.IndexNumber == number && (item.ParentIndexNumber ?? 1) == season;
        var found = (await Page($"/Shows/{seriesId}/Episodes", [("season", $"{season}"), ("fields", "Overview")])).Items.FirstOrDefault(IsWanted);
        return found ?? (await AllEpisodes(seriesId)).FirstOrDefault(IsWanted);
    }

    public async Task<JellyfinItem?> NextEpisode(JellyfinItem item) => item is not { Kind: ItemKind.Episode, SeriesId: { } seriesId } ? null
        : (await Page($"/Shows/{seriesId}/Episodes", [("startItemId", item.Id), ("limit", "2"), ("isMissing", "false")]))
            .Items.FirstOrDefault(next => next.Id != item.Id);

    /// <summary>Was „Abspielen“ bei einer ganzen Serie meint: die nächste offene Folge, sonst die erste.</summary>
    public async Task<JellyfinItem?> EpisodeToPlay(string seriesId)
    {
        if ((await Page("/Shows/NextUp", [("seriesId", seriesId), ("limit", "1"), ("enableTotalRecordCount", "false")])).Items is [var next, ..]) return next;
        var all = await AllEpisodes(seriesId);
        return all.FirstOrDefault(episode => episode.ParentIndexNumber > 0) ?? all.FirstOrDefault();
    }

    /// <summary>Die Folgen nach dieser, der Reihe nach.</summary>
    public async Task<List<JellyfinItem>> EpisodesAfter(JellyfinItem item, int limit) => item.SeriesId is not { } seriesId ? []
        : (await Page($"/Shows/{seriesId}/Episodes", [("startItemId", item.Id), ("limit", $"{limit + 1}"), ("isMissing", "false")])).Items.Where(next => next.Id != item.Id).ToList();

    /// <summary>Was schon gesehen oder angefangen ist. Höchstens hundert Titel je Anfrage, denn die Kennungen stehen in der Adresse.</summary>
    public async Task<Dictionary<string, UserData?>> States(IEnumerable<string> ids)
    {
        Dictionary<string, UserData?> states = [];
        foreach (var part in ids.Chunk(100))
            foreach (var item in (await Page("/Items", [("ids", string.Join(',', part)), ("enableTotalRecordCount", "false"), ("enableImages", "false")])).Items) states[item.Id] = item.UserData;
        return states;
    }

    public Task SetPlayed(bool played, string itemId) =>
        SendWithoutResult(played ? HttpMethod.Post : HttpMethod.Delete, $"/UserPlayedItems/{itemId}", UserQuery);

    // Bilder

    /// <summary>Bestes Bild für eine Kachel. Weicht auf Bilder der Serie aus, wenn der Titel selbst keines hat.</summary>
    public string? ImageUrl(JellyfinItem item, ImageShape shape, int width)
    {
        string? Own(string type) => item.ImageTag(type) is { } tag ? ImageUrl(item.Id, type, tag, width) : null;
        if (shape == ImageShape.Poster)
            return item is { Kind: ItemKind.Episode, SeriesId: { } seriesId, SeriesPrimaryImageTag: { } seriesTag }
                ? ImageUrl(seriesId, "Primary", seriesTag, width) : Own("Primary");
        return (item.Kind == ItemKind.Episode ? Own("Primary") : null) ?? Own("Thumb") ?? BackdropUrl(item, width) ?? Own("Primary");
    }

    public string? ImageUrl(JellyfinPerson person, int width) =>
        person.PrimaryImageTag is { } tag ? ImageUrl(person.Id, "Primary", tag, width) : null;

    public string? BackdropUrl(JellyfinItem item, int width) =>
        item.BackdropImageTags?.FirstOrDefault() is { } tag ? ImageUrl(item.Id, "Backdrop", tag, width)
        : item is { ParentBackdropItemId: { } parent, ParentBackdropImageTags: [var parentTag, ..] } ? ImageUrl(parent, "Backdrop", parentTag, width)
        : null;

    // Qualität 80: kaum sichtbarer Unterschied zu 90, aber deutlich weniger Daten.
    private sealed record RemoteImage(string? Url, string? ThumbnailUrl);
    private sealed record RemoteImages(List<RemoteImage>? Images);

    /// <summary>Filmdatenbanken, deren Bilder jeder ohne Anmeldung laden kann.</summary>
    private static readonly string[] PublicImageHosts =
        ["image.tmdb.org", "artworks.thetvdb.com", "s4.anilist.co", "cdn.myanimelist.net", "m.media-amazon.com", "assets.fanart.tv"];

    /// <summary>
    /// Adresse des Posters bei einer Filmdatenbank, zum Weitergeben an andere. Nie die Adresse des eigenen Servers oder eine mit
    /// Zugangsdaten: Es zählen nur bekannte Datenbanken und Adressen ohne Zusätze.
    /// </summary>
    public async Task<string?> PublicPoster(string itemId)
    {
        var found = await Send<RemoteImages>(HttpMethod.Get, $"/Items/{itemId}/RemoteImages", [("type", "Primary"), ("limit", "5")]);
        return (found.Images ?? []).SelectMany(image => new[] { image.ThumbnailUrl, image.Url }).FirstOrDefault(IsPublic);

        static bool IsPublic(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps
            && address.IsDefaultPort && address.UserInfo.Length == 0 && address.Query.Length == 0 && PublicImageHosts.Contains(address.Host);
    }

    private string ImageUrl(string itemId, string type, string tag, int width) => AddonLibrary.Owns(itemId) ? tag : // Dort steht gleich die Adresse des Bildes.
        Url($"/Items/{itemId}/Images/{type}", [("tag", tag), ("maxWidth", $"{width}"), ("quality", "80")]);

    // Anfragen

    /// <summary>Nur Bilder, die eine Kachel zeigen kann. Das hält die Antworten klein.</summary>
    private static readonly (string, string?)[] Lean =
        [("imageTypeLimit", "1"), ("enableImageTypes", "Primary"), ("enableImageTypes", "Thumb"), ("enableImageTypes", "Backdrop")];

    private (string, string?)[] UserQuery => Credentials is null ? [] : [("userId", Credentials.UserId)];

    private static IEnumerable<(string, string?)> Types(string[]? types) => (types ?? []).Select(type => ("includeItemTypes", (string?)type));

    private Task<ItemsPage> Page(string path, IEnumerable<(string, string?)> query) =>
        Send<ItemsPage>(HttpMethod.Get, path, [.. UserQuery, .. query]);

    /// <summary>Wert des Authorization-Headers. Der Player schickt ihn mit, damit kein Token in URLs steht.</summary>
    public string AuthorizationHeader
    {
        get
        {
            List<(string Name, string Value)> fields =
                [("Client", Info.Client), ("Device", Info.Device), ("DeviceId", Info.DeviceId), ("Version", Info.Version)];
            if (Credentials is not null) fields.Add(("Token", Credentials.AccessToken));
            // Nur ASCII: Gerätenamen wie "Jürgens PC" sind im Header sonst ungültig.
            return "MediaBrowser " + string.Join(", ", fields.Select(part => $"{part.Name}=\"{Uri.EscapeDataString(part.Value)}\""));
        }
    }

    internal string Url(string path, IEnumerable<(string Name, string? Value)>? query = null)
    {
        var parameters = string.Join("&", (query ?? []).Where(item => item.Value is not null)
            .Select(item => $"{Uri.EscapeDataString(item.Name)}={Uri.EscapeDataString(item.Value!)}"));
        return BaseUrl.AbsoluteUri.TrimEnd('/') + path + (parameters.Length > 0 ? "?" + parameters : "");
    }

    /// <summary>Löst Adressen auf, die der Server relativ zu sich selbst angibt.</summary>
    internal string ServerUrl(string path) =>
        path.Contains("://") ? path : BaseUrl.AbsoluteUri.TrimEnd('/') + (path.StartsWith('/') ? "" : "/") + path;

    /// <summary>Ob eine Adresse zum eigenen Server gehört. Nur dorthin darf das Token.</summary>
    public bool Owns(Uri url) => string.Equals(url.Host, BaseUrl.Host, StringComparison.OrdinalIgnoreCase) && url.Port == BaseUrl.Port;

    private HttpRequestMessage Request(HttpMethod method, string path, IEnumerable<(string, string?)>? query = null)
    {
        var request = new HttpRequestMessage(method, Url(path, query));
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("Authorization", AuthorizationHeader);
        return request;
    }

    internal async Task<T> Send<T>(
        HttpMethod method, string path, IEnumerable<(string, string?)>? query = null, object? body = null, int timeout = 30, CancellationToken cancel = default)
    {
        using var response = await Perform(method, path, query, body, timeout, cancel);
        try { return await response.Content.ReadFromJsonAsync<T>(JellyfinJson.Options, cancel) ?? throw JellyfinException.Unexpected; }
        // Zum Beispiel die Anmeldeseite eines Proxys statt einer Antwort von Jellyfin.
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException) { throw JellyfinException.Unexpected; }
    }

    internal async Task SendWithoutResult(HttpMethod method, string path, IEnumerable<(string, string?)>? query = null, object? body = null) =>
        (await Perform(method, path, query, body, 30, default)).Dispose();

    internal async Task<byte[]> Bytes(string path, IEnumerable<(string, string?)>? query = null)
    {
        using var response = await Perform(HttpMethod.Get, path, query, null, 20, default);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private async Task<HttpResponseMessage> Perform(
        HttpMethod method, string path, IEnumerable<(string, string?)>? query, object? body, int timeout, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(timeout));
        var content = body is null ? null : JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), JellyfinJson.Options);
        if (Addons is { } addons && await addons.Respond(method.Method, path, query?.ToList() ?? [], content is null ? null : System.Text.Encoding.UTF8.GetString(content)).WaitAsync(cancel) is { } answer)
            return new HttpResponseMessage { Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json") };
        using var request = Request(method, path, query);
        if (content is not null)
        {
            // Mit fester Länge. In Stücken gesendet („chunked") kommen Anfragen durch manchen Proxy nicht an.
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new("application/json");
        }
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, limit.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new JellyfinException("Der Server antwortet nicht."); }
        catch (HttpRequestException) { throw new JellyfinException("Keine Verbindung zum Server."); }
        if (response.IsSuccessStatusCode) return response;
        response.Dispose();
        if (response.StatusCode == HttpStatusCode.Unauthorized && Credentials is not null) Refused?.Invoke();
        throw response.StatusCode == HttpStatusCode.Unauthorized ? JellyfinException.Unauthorized : JellyfinException.Http((int)response.StatusCode);
    }
}
