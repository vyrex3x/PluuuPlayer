using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PluuuPlayer.JellyfinKit;

/// <summary>Ein Plugin im Format von Nuvio: ein kleines Skript, das zu einem Titel Links sucht.</summary>
/// <param name="File">Ganze Adresse des Skripts.</param>
public sealed record Plugin(string Id, string Name, string? About, string? Version, string File, string? Logo, IReadOnlyList<string> Types, IReadOnlyList<string> Languages, bool IsOn);

/// <summary>Ein Verzeichnis mit Plugins, so wie jemand es bei GitHub oder anderswo anbietet.</summary>
public sealed record PluginRepo(string Url, string Name, string? Version, IReadOnlyList<Plugin> Plugins)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Host => new Uri(Url).Host;

    /// <summary>null: Das ist gar kein Verzeichnis für Plugins.</summary>
    public static PluginRepo? Read(string url, JsonNode? json)
    {
        var entries = json is JsonArray bare ? bare.OfType<JsonNode>().ToList() : json.Each("scrapers").ToList();
        if (entries.Count == 0) return null;
        List<Plugin> found = [];
        foreach (var entry in entries)
        {
            if (entry.Text("id") is not { } id || entry.Text("filename") is not { } file || found.Any(other => other.Id == id)) continue;
            // Skripte kommen nur über eine verschlüsselte Verbindung, sonst könnte sie jemand unterwegs austauschen.
            if (!Uri.TryCreate(new Uri(url), file, out var address) || address.Scheme != "https" && !(address.Scheme == "http" && AddonLibrary.IsNear(address.Host))) continue;
            found.Add(new Plugin(id, entry.Text("name") ?? id, entry.Text("description"), entry.Text("version"), address.AbsoluteUri, entry.Web("logo"),
                entry.Texts("supportedTypes") ?? ["movie", "tv"], entry.Texts("contentLanguage") ?? [], entry is not JsonObject known || known["enabled"] is null || entry.Flag("enabled")));
        }
        return found.Count == 0 ? null : new PluginRepo(url, json.Text("name") ?? new Uri(url).Host, json.Text("version"), found);
    }

    /// <summary>Neue Angaben, aber die eigene Auswahl bleibt.</summary>
    public PluginRepo Keeping(PluginRepo old) => this with { Plugins = Plugins.Select(plugin => plugin with { IsOn = old.Plugins.FirstOrDefault(other => other.Id == plugin.Id)?.IsOn ?? plugin.IsOn }).ToList() };
}

public sealed partial class AddonLibrary
{
    /// <summary>Wonach Plugins suchen. Sie kennen Titel nur unter der Nummer bei TMDB.</summary>
    private sealed record PluginAsk(string Tmdb, bool IsMovie, int? Season, int? Episode);

    public IReadOnlyList<PluginRepo> Repos { get; set; } = [];
    public IPluginEngine Engine { get; init; } = new JintEngine();
    private readonly Dictionary<string, string> _scripts = [];
    /// <summary>Was ein Plugin zuletzt gemeldet hat, je Adresse des Skripts.</summary>
    public IReadOnlyDictionary<string, string> Reports => _reports;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _reports = [];

    /// <summary>Alle Plugins bekommen zusammen so viel Zeit. Was dann noch fehlt, fehlt.</summary>
    internal TimeSpan PluginTime { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>Holt ein Add-on oder ein Verzeichnis mit Plugins. Was es ist, sagt die Antwort.</summary>
    public async Task<(InstalledAddon? Addon, PluginRepo? Repo)> LookFor(string input)
    {
        var url = Locate(input);
        var json = await Load(url, 15);
        if (PluginRepo.Read(url, json) is { } repo) return (null, Repos.FirstOrDefault(other => other.Url == url) is { } old ? repo.Keeping(old) : repo);
        return (Checked(new InstalledAddon(url, json.ToJsonString())), null);
    }

    /// <summary>„github.com/name/verzeichnis“ meint die Datei darin.</summary>
    private static string Unwrapped(string text) => Regex.Match(text, @"^https://(?:www\.)?github\.com/([^/]+)/([^/?#]+)(?:/(?:blob|tree|raw)/(?:refs/heads/)?([^/?#]+)(/[^?#]*)?)?/?$") is { Success: true } found
        ? $"https://raw.githubusercontent.com/{found.Groups[1].Value}/{Regex.Replace(found.Groups[2].Value, @"\.git$", "")}/{(found.Groups[3].Success ? found.Groups[3].Value : "HEAD")}{found.Groups[4].Value.TrimEnd('/')}" : text;

    private async Task<List<(string Name, List<JsonNode> Streams)>> AskPlugins(PluginAsk ask)
    {
        var type = ask.IsMovie ? "movie" : "tv";
        var wanted = Repos.SelectMany(repo => repo.Plugins.Where(plugin => plugin.IsOn && plugin.Types.Contains(type)).Select(plugin => (repo, plugin))).ToList();
        if (wanted.Count == 0) return [];
        using var time = new CancellationTokenSource(PluginTime);
        using var gate = new SemaphoreSlim(5);
        var answers = await Task.WhenAll(wanted.Select(async entry =>
        {
            var (_, plugin) = entry;
            try
            {
                await gate.WaitAsync(time.Token);
                try
                {
                    var question = new JsonObject { ["id"] = ask.Tmdb, ["type"] = type, ["season"] = ask.Season, ["episode"] = ask.Episode, ["plugin"] = plugin.Id };
                    var found = (await Engine.Run(await Script(plugin), question.ToJsonString(), IsNear(new Uri(plugin.File).Host), time.Token)).OfType<JsonObject>().Select(Stream).ToList();
                    _reports[plugin.File] = found.Count == 1 ? "Zuletzt 1 Quelle" : $"Zuletzt {found.Count} Quellen";
                    return (plugin.Name, found);
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) { _reports[plugin.File] = "Hat zu lange gebraucht"; }
            catch (AddonException error) { _reports[plugin.File] = $"Fehler: {(error.Message.Length > 120 ? error.Message[..120] : error.Message)}"; }
            return (plugin.Name, []);
        }));
        return [.. answers];
    }

    private async Task<string> Script(Plugin plugin)
    {
        lock (_lock) if (_scripts.TryGetValue(plugin.File, out var known)) return known;
        var code = System.Text.Encoding.UTF8.GetString(await Bytes(plugin.File, 15));
        lock (_lock) _scripts[plugin.File] = code;
        return code;
    }

    /// <summary>Bringt den Fund eines Plugins in die Form eines Add-ons.</summary>
    private static JsonNode Stream(JsonObject found)
    {
        var (name, title, quality, size) = (found.Text("name"), found.Text("title") ?? found.Text("description"), found.Text("quality"), found.Text("size"));
        if (quality is not null && name?.Contains(quality, StringComparison.OrdinalIgnoreCase) != true) name = $"{name} {quality}".Trim();
        return new JsonObject
        {
            ["name"] = name, ["title"] = string.Join('\n', new[] { title, size }.OfType<string>()), ["url"] = found.Text("url"), ["infoHash"] = found.Text("infoHash"), ["subtitles"] = found["subtitles"]?.DeepClone(),
            ["behaviorHints"] = new JsonObject { ["proxyHeaders"] = new JsonObject { ["request"] = found["headers"]?.DeepClone() }, ["videoSize"] = Bytes(size) },
        };
    }

    /// <summary>„2.5 GB“ in Bytes.</summary>
    internal static long? Bytes(string? text) => Regex.Match(text ?? "", @"(\d+(?:[.,]\d+)?)\s*([KMGT])i?B", RegexOptions.IgnoreCase) is { Success: true } found
        ? (long)(double.Parse(found.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * Math.Pow(1000, "KMGT".IndexOf(char.ToUpperInvariant(found.Groups[2].Value[0])) + 1)) : null;
}
