using System.Text;
using System.Text.RegularExpressions;

namespace PluuuPlayer.JellyfinKit;

/// <summary>Bringt Titel und Eingaben auf dieselbe Form, damit „Naruto: Shippūden“ und „naruto shippuden“ gleich sind.</summary>
public static class TitleText
{
    public static string[] Words(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var character in SearchRanking.Folded(text.Normalize(NormalizationForm.FormKC)).Replace("ß", "ss"))
        {
            // Apostrophe trennen kein Wort: „Schindler's“ ist dasselbe wie „Schindlers“.
            if ("'’‘`´".Contains(character)) continue;
            plain.Append(char.IsLetterOrDigit(character) ? character : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string Plain(string text) => string.Join(' ', Words(text));
}

/// <summary>Eine Eingabe wie „Naruto S2E3“, „Naruto 1x02“, „Naruto Folge 27“ oder „Naruto Staffel 1 Folge 2“, in Titel und Folge zerlegt.</summary>
/// <param name="Season">Ohne Staffel ist es die durchgezählte Nummer, wie bei Anime üblich.</param>
public sealed partial record EpisodeTerm(string Title, int? Season, int Number)
{
    public static EpisodeTerm? Read(string text)
    {
        text = TitleText.Plain(text);
        foreach (var pattern in new[] { @"^(.+?) s0*(\d{1,2}) ?e0*(\d{1,4})$", @"^(.+?) 0*(\d{1,2})x0*(\d{1,4})$", @"^(.+?) (?:staffel|season) 0*(\d{1,2}) (?:folge|episode|ep) 0*(\d{1,4})$" })
            if (Regex.Match(text, pattern) is { Success: true } found && int.Parse(found.Groups[3].Value) is > 0 and var number)
                return new EpisodeTerm(found.Groups[1].Value, int.Parse(found.Groups[2].Value), number);
        // „Blade Runner 2049“ und „1917“ sind Titel. Eine Zahl allein zählt deshalb nur bis drei Stellen als Folge.
        foreach (var pattern in new[] { @"^(.+?) (?:folge|episode|ep) 0*(\d{1,4})$", @"^(.+?) 0*(\d{1,3})$" })
            if (Regex.Match(text, pattern) is { Success: true } found && int.Parse(found.Groups[2].Value) is > 0 and var number)
                return new EpisodeTerm(found.Groups[1].Value, null, number);
        return null;
    }
}

/// <summary>Durchgezählte Nummern der Folgen einer Serie, wie sie bei Anime üblich sind.</summary>
public static class EpisodeCount
{
    /// <summary>Kennung der Folge und ihre Nummer. Fehlt vorher eine Folge, ist ab dort nichts mehr sicher, dann bleibt es leer. Geraten wird nicht.</summary>
    public static Dictionary<string, int> Numbers(IEnumerable<JellyfinItem> episodes)
    {
        Dictionary<string, int> found = [];
        int before = 0, expected = 1;
        foreach (var season in episodes.Where(item => (item.ParentIndexNumber ?? 1) > 0 && item.IndexNumber > 0).GroupBy(item => item.ParentIndexNumber ?? 1).OrderBy(group => group.Key))
        {
            if (season.Key != expected) break;
            var known = season.Select(item => item.IndexNumber!.Value).Distinct().Order().ToList();
            // Manche Server zählen auch in der zweiten Staffel einfach weiter.
            var offset = known[0] == before + 1 ? 0 : before;
            var complete = 0;
            while (complete < known.Count && known[complete] + offset == before + complete + 1) complete++;
            foreach (var item in season)
                if (item.IndexNumber!.Value + offset <= before + complete) found[item.Id] = item.IndexNumber.Value + offset;
            if (complete < known.Count) break;
            before += complete;
            expected++;
        }
        return found;
    }
}

public static class SameTitle
{
    private static readonly string[] Databases = ["imdb", "tmdb", "tvdb", "anidb", "anilist"];

    /// <summary>Ob es wirklich derselbe Film oder dieselbe Serie ist. Kennungen entscheiden, ohne sie Titel und Jahr. Nur ähnlich reicht nicht.</summary>
    public static bool IsSameTitle(this JellyfinItem item, JellyfinItem other)
    {
        if (item.Kind != other.Kind) return false;
        static Dictionary<string, string> Ids(JellyfinItem item)
        {
            Dictionary<string, string> found = [];
            foreach (var (name, value) in item.ProviderIds ?? [])
                if (!string.IsNullOrEmpty(value) && Databases.Contains(name.ToLowerInvariant())) found[name.ToLowerInvariant()] = value.ToLowerInvariant();
            return found;
        }
        static List<string> Names(JellyfinItem item) => new[] { item.Name, item.OriginalTitle }.OfType<string>().Select(TitleText.Plain).Where(name => name.Length > 0).ToList();
        Dictionary<string, string> own = Ids(item), their = Ids(other);
        var shared = own.Keys.Where(their.ContainsKey).ToList();
        if (shared.Count > 0) return shared.Any(name => own[name] == their[name]);
        if (!Names(item).Intersect(Names(other)).Any()) return false;
        // Gleichnamige Filme gibt es viele, dort muss das Jahr stimmen.
        if (item.ProductionYear is { } year && other.ProductionYear is { } otherYear) return Math.Abs(year - otherYear) <= (item.Kind == ItemKind.Movie ? 0 : 1);
        return item.Kind != ItemKind.Movie;
    }
}

public sealed partial class JellyfinClient
{
    /// <summary>Alle Dateien und Quellen eines Titels. Hat er selbst keine, sucht die App denselben Titel in den anderen Mediatheken.</summary>
    public async Task<IReadOnlyList<JellyfinMediaSource>> Files(JellyfinItem item)
    {
        JellyfinException? failure = null;
        try
        {
            if (await Versions(item.Id) is { Count: > 0 } own) return own;
        }
        catch (JellyfinException error) when (error.IsNotPlayable) { failure = error; }
        if (AddonLibrary.Owns(item.Id)) return failure is null ? [] : throw failure;
        List<JellyfinMediaSource> found = [];
        foreach (var other in (await Twins(item)).Take(4))
        {
            try { found.AddRange((await Versions(other.Id)).Select(version => version with { Owner = other })); }
            catch (JellyfinException) { }
        }
        // Liegt nirgends eine Datei, helfen vielleicht die Add-ons.
        if (found.Count == 0 && Addons?.HasSources == true && await Try(() => AddonFiles(item)) is { } extra) found = extra;
        return found.Count == 0 && failure is not null ? throw failure : found;
    }

    /// <summary>Quellen aus Add-ons zu einem Titel aus Jellyfin.</summary>
    public async Task<List<JellyfinMediaSource>> AddonFiles(JellyfinItem item) => Addons is not { } addons ? []
        : await addons.Sources(item.ProviderIds is null ? await Item(item.Id) : item, item is { Kind: ItemKind.Episode, SeriesId: { } series } ? await Item(series) : null);

    /// <summary>Derselbe Film oder dieselbe Folge, wenn sie auf dem Server noch einmal vorkommt.</summary>
    private async Task<List<JellyfinItem>> Twins(JellyfinItem item)
    {
        if (item.Kind == ItemKind.Movie) return (await Candidates(await Try(() => Item(item.Id)) ?? item)).Where(other => other.Id != item.Id).ToList();
        if (item is not { Kind: ItemKind.Episode, SeriesId: { } seriesId } || await Try(() => Item(seriesId)) is not { } series) return [];
        var own = await Try(() => AllEpisodes(seriesId)) ?? [];
        int? number = EpisodeCount.Numbers(own).TryGetValue(item.Id, out var counted) ? counted : null;
        List<JellyfinItem> found = [];
        foreach (var other in (await Candidates(series)).Where(other => other.Id != seriesId).Take(3).Prepend(series))
        {
            var all = other.Id == seriesId ? own : await Try(() => AllEpisodes(other.Id)) ?? [];
            var same = all.Where(episode => episode.Id != item.Id && episode.IndexNumber == item.IndexNumber && (episode.ParentIndexNumber ?? 1) == (item.ParentIndexNumber ?? 1)).ToList();
            found.AddRange(same);
            // Andere Staffeln, aber dieselbe durchgezählte Nummer. Das gilt nur bei Anime.
            if (same.Count > 0 || number is null || !series.IsAnime && !other.IsAnime) continue;
            var numbers = EpisodeCount.Numbers(all);
            found.AddRange(all.Where(episode => episode.Id != item.Id && numbers.TryGetValue(episode.Id, out var known) && known == number));
        }
        return found;
    }

    private async Task<List<JellyfinItem>> Candidates(JellyfinItem item)
    {
        List<JellyfinItem> found = [];
        foreach (var title in new[] { item.Name, item.OriginalTitle }.OfType<string>().DistinctBy(TitleText.Plain))
            found.AddRange(await Try(() => Lookup(title, item.Kind == ItemKind.Movie)) ?? []);
        return found.Where(other => other.IsSameTitle(item)).DistinctBy(other => other.Id).ToList();
    }

    /// <summary>Sucht Titel und, wenn die Eingabe eine Folge nennt, genau diese Folge.</summary>
    public async Task<List<JellyfinItem>> Find(string term)
    {
        string[] types = ["Movie", "Series", "Episode"];
        var episodes = EpisodesFor(term);
        var found = (await Items(types: types, searchTerm: term)).Items;
        // Der Server sucht den Text am Stück. Mit anderen Zeichen oder in anderer Reihenfolge hilft das längste Wort.
        var words = TitleText.Words(term);
        if (found.Count == 0 && words.MaxBy(word => word.Length) is { Length: > 2 } longest)
            found = (await Items(types: types, searchTerm: longest)).Items.Where(item => SearchRanking.Fits(item, words)).ToList();
        return [.. await episodes, .. found];
    }

    private async Task<List<JellyfinItem>> EpisodesFor(string term)
    {
        if (EpisodeTerm.Read(term) is not { } wanted) return [];
        var words = TitleText.Words(wanted.Title);
        // „Naruto 27“ meint zuerst „Naruto“, dann erst „Naruto Shippuden“.
        var series = SearchRanking.Ranked((await Try(() => Lookup(wanted.Title, isMovie: false)) ?? []).Where(show => SearchRanking.Fits(show, words)), wanted.Title)
            .OrderBy(show => TitleText.Plain(show.Title) != wanted.Title).ToList();
        List<JellyfinItem> found = [];
        foreach (var show in series.Take(3))
        {
            if (wanted.Season is { } season)
            {
                if (await Try(() => Episode(show.Id, season, wanted.Number)) is { } episode) found.Add(episode);
                continue;
            }
            var all = await Try(() => AllEpisodes(show.Id)) ?? [];
            var numbers = EpisodeCount.Numbers(all);
            found.AddRange(all.Where(episode => numbers.TryGetValue(episode.Id, out var known) && known == wanted.Number).Take(1));
        }
        return [.. found, .. series];
    }

    private static async Task<T?> Try<T>(Func<Task<T>> work) where T : class?
    {
        try { return await work(); }
        catch (Exception error) when (error is JellyfinException or HttpRequestException or TaskCanceledException) { return null; }
    }
}
