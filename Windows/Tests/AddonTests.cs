using System.Net;
using PluuuPlayer.JellyfinKit;
using Xunit;

namespace PluuuPlayer.Tests;

/// <summary>Add-ons im Format von Stremio. Dieselben Prüfungen gibt es in Kotlin und Swift.</summary>
public class AddonTests
{
    private const string Manifest = """
        {"id":"demo","name":"Demo","version":"1.0","types":["movie","series"],"idPrefixes":["tt"],
         "resources":["catalog","meta",{"name":"stream","types":["movie","series"],"idPrefixes":["tt"]},"subtitles"],
         "catalogs":[{"type":"movie","id":"top","name":"Beliebt","extra":[{"name":"search"},{"name":"skip"}]},{"type":"movie","id":"finden","name":"Suche","extra":[{"name":"search","isRequired":true}]}]}
        """;
    private const string Series = """
        {"meta":{"id":"tt10","type":"series","name":"Serie","poster":"https://bild.example/p.jpg","videos":[
         {"id":"tt10:2:1","season":2,"episode":1,"name":"Drei","released":"2020-01-03T00:00:00Z"},{"id":"tt10:1:1","season":1,"episode":1,"title":"Eins","released":"2020-01-01T00:00:00Z"},
         {"id":"tt10:1:2","season":1,"episode":2,"name":"Zwei","released":"2020-01-02T00:00:00Z"},{"id":"tt10:0:1","season":0,"episode":1,"name":"Extra"},{"id":"tt10:2:2","season":2,"episode":2,"name":"Später","released":"2099-01-01T00:00:00Z"}]}}
        """;

    /// <summary>Jellyfin und Add-on in einem, denn beide laufen über denselben nachgespielten Anschluss.</summary>
    private static (FakeServer Server, JellyfinClient Client, AddonLibrary Addons) Start()
    {
        var server = new FakeServer();
        server.Answer("GET /a/manifest.json", Manifest);
        server.Answer("GET /a/catalog/movie/top.json", """{"metas":[{"id":"tt1","type":"movie","name":"Film","poster":"https://bild.example/1.jpg","releaseInfo":"2024","imdbRating":"8.1"},{"id":"tt1","type":"movie","name":"Film"},{"name":"ohne Kennung"}]}""");
        server.Answer("GET /a/meta/movie/tt1.json", """{"meta":{"id":"tt1","type":"movie","name":"Film","runtime":"2h 16min","background":"https://bild.example/b.jpg","trailers":[{"source":"abcdefghijk","type":"Trailer"}]}}""");
        server.Answer("GET /a/meta/series/tt10.json", Series);
        server.Answer("GET /a/stream/movie/tt1.json", """
            {"streams":[{"infoHash":"abc"},{"name":"Demo\n4K","title":"Film.2160p.German.mkv","url":"https://datei.example/4k.mkv","behaviorHints":{"proxyHeaders":{"request":{"Referer":"https://demo.example","Böse":"a","X-Zwei":"a\nb"}},"videoSize":"5000000000"}},
             {"name":"Demo 1080p","url":"https://datei.example/hd.mkv"},{"name":"Browser","externalUrl":"https://seite.example"}]}
            """);
        server.Answer("GET /a/stream/series/tt10%3A1%3A1.json", """{"streams":[{"url":"https://datei.example/s.mkv"}]}""");
        server.Answer("GET /a/subtitles/movie/tt1.json", """{"subtitles":[{"id":"1","url":"https://text.example/a.srt","lang":"ger"},{"id":"2","url":"https://text.example/b.srt","lang":"deu"},{"id":"3","url":"https://text.example/c.srt","lang":"ger"},{"id":"4","url":"https://text.example/d.srt","lang":"fra"}]}""");
        var addons = new AddonLibrary(new HttpClient(server, disposeHandler: false)) { Installed = [new InstalledAddon("https://addon.example/a/manifest.json", Manifest)] };
        var client = server.Client().SignedIn(new Credentials("u", "Theo", "GEHEIM"));
        client.Addons = addons;
        return (server, client, addons);
    }

    private static Task<PlaybackPlan> Plan(JellyfinClient client, string id, string? file = null) => client.PlaybackPlan(id, file, cancel: TestContext.Current.CancellationToken);

    private static async Task<JellyfinItem> Film(AddonLibrary addons) => (await addons.Titles(addons.Installed[0], addons.Installed[0].Manifest.Catalogs[0]))[0];

    [Theory]
    [InlineData("stremio://a.example/x/manifest.json", "https://a.example/x/manifest.json")]
    [InlineData(" a.example/x/ ", "https://a.example/x/manifest.json")]
    [InlineData("https://a.example/x/configure", "https://a.example/x/manifest.json")]
    [InlineData("http://192.168.1.5:7000/manifest.json", "http://192.168.1.5:7000/manifest.json")]
    public void FindsTheAddress(string input, string expected) => Assert.Equal(expected, AddonLibrary.Locate(input));

    [Theory]
    [InlineData("http://a.example/manifest.json")]
    [InlineData("zwei worte")]
    [InlineData("ftp://a.example/manifest.json")]
    public void RefusesOtherAddresses(string input) => Assert.Throws<AddonException>(() => AddonLibrary.Locate(input));

    [Fact]
    public void ReadsTheManifest()
    {
        var manifest = new InstalledAddon("https://a.example/manifest.json", Manifest).Manifest;
        Assert.True(manifest.Serves("stream", "movie", "tt1"));
        Assert.False(manifest.Serves("stream", "movie", "kitsu:1"));
        Assert.False(manifest.Serves("meta", "tv", "tt1"));
        Assert.Equal(["top"], manifest.Catalogs.Where(list => list.IsOpen).Select(list => list.Id));
        Assert.Equal("Beliebt · Filme", AddonLibrary.Title(manifest.Catalogs[0]));
        Assert.Throws<AddonException>(() => new InstalledAddon("https://a.example/manifest.json", """{"name":"x"}""").Manifest);
    }

    [Fact]
    public async Task AsksToConfigureFirst()
    {
        var (server, _, addons) = Start();
        server.Answer("GET /b/manifest.json", """{"id":"b","name":"B","resources":["stream"],"behaviorHints":{"configurationRequired":true}}""");
        Assert.Contains("einstellen", (await Assert.ThrowsAsync<AddonException>(() => addons.Look("https://addon.example/b/manifest.json"))).Message);
        server.Answer("GET /c/manifest.json", "<html>", HttpStatusCode.OK);
        await Assert.ThrowsAsync<AddonException>(() => addons.Look("https://addon.example/c/manifest.json"));
    }

    [Fact]
    public async Task TitlesLookLikeJellyfin()
    {
        var (_, client, addons) = Start();
        var film = await Film(addons);
        Assert.Equal(("Film", 2024, 8.1, ItemKind.Movie), (film.Title, film.ProductionYear, film.CommunityRating, film.Kind));
        Assert.Equal("https://bild.example/1.jpg", client.ImageUrl(film, ImageShape.Poster, 400));
        Assert.Equal("tt1", film.ProviderIds!["Imdb"]);
        var whole = await client.Item(film.Id);
        Assert.Equal(film.Id, whole.Id);
        Assert.Equal(8160, whole.RuntimeSeconds);
        Assert.Equal("https://bild.example/b.jpg", client.BackdropUrl(whole, 1920));
        Assert.Equal("https://www.youtube.com/watch?v=abcdefghijk", whole.RemoteTrailers![0].Url);
        Assert.Empty(await client.Similar(film.Id));
        Assert.Empty(await client.Bonus(film.Id));
        Assert.Empty(await client.SkipParts(whole));
    }

    [Fact]
    public async Task PlaysDirectLinksOnly()
    {
        var (server, client, addons) = Start();
        var film = await Film(addons);
        var files = await client.Files(film);
        Assert.Equal(["Demo 4K", "Demo 1080p"], files.Select(file => new VersionInfo(file).Title));
        Assert.Equal(("4K", 5d), (new VersionInfo(files[0]).Resolution, new VersionInfo(files[0]).SizeInGigabytes));
        var plan = await Plan(client, film.Id, files[1].Id);
        Assert.Equal("https://datei.example/hd.mkv", Assert.Single(plan.Candidates).Url);
        Assert.Equal(2, plan.Versions.Count);
        // Von drei deutschen Untertiteln die ersten zwei, Französisch hat niemand verlangt.
        Assert.Equal(["https://text.example/a.srt", "https://text.example/b.srt"], plan.ExternalSubtitles.Select(text => text.Url));
        var first = (await Plan(client, film.Id)).Candidates[0];
        Assert.Equal(StreamMethod.Remote, first.Method);
        Assert.Equal(new Dictionary<string, string> { ["Referer"] = "https://demo.example" }, first.Headers);
        // Nichts davon ging an Jellyfin, und das Token an niemanden.
        Assert.Equal(0, server.Count("PlaybackInfo"));
        Assert.Equal(0, server.Count("GEHEIM"));
    }

    [Fact]
    public async Task SaysWhyNothingPlays()
    {
        var (server, client, addons) = Start();
        var film = await Film(addons);
        server.Answer("GET /a/stream/movie/tt1.json", """{"streams":[{"infoHash":"abc"}]}""");
        Assert.Contains("Torrents", (await Assert.ThrowsAsync<JellyfinException>(() => client.Files(film))).Message);
        (server, client, addons) = Start();
        server.Answer("GET /a/stream/movie/tt1.json", "", HttpStatusCode.BadGateway);
        Assert.Contains("antworten nicht", (await Assert.ThrowsAsync<JellyfinException>(() => client.Files(film))).Message);
        addons.Installed = [];
        Assert.Contains("kein Add-on mit Quellen", (await Assert.ThrowsAsync<JellyfinException>(() => client.Files(film))).Message);
    }

    private static async Task<JellyfinItem> Show(JellyfinClient client, FakeServer server, AddonLibrary addons)
    {
        server.Answer("GET /a/catalog/movie/top.json", """{"metas":[{"id":"tt10","type":"series","name":"Serie"}]}""");
        return await client.Item((await Film(addons)).Id);
    }

    [Fact]
    public async Task SeriesHaveSeasonsAndANextEpisode()
    {
        var (server, client, addons) = Start();
        var show = await Show(client, server, addons);
        Assert.Equal(ItemKind.Series, show.Kind);
        var seasons = await client.Seasons(show.Id);
        Assert.Equal([1, 2, 0], seasons.Select(season => season.IndexNumber!.Value));
        var first = await client.Episodes(show.Id, seasons[0].Id);
        Assert.Equal(["Eins", "Zwei"], first.Select(episode => episode.Title));
        // Noch nicht Erschienenes fehlt.
        Assert.Equal(["Eins", "Zwei", "Drei", "Extra"], (await client.AllEpisodes(show.Id)).Select(episode => episode.Title));
        Assert.Equal("Drei", (await client.NextEpisode(first[1]))!.Title);
        Assert.Equal("https://datei.example/s.mkv", (await Plan(client, first[0].Id)).Candidates[0].Url);
        Assert.Equal("Eins", (await client.EpisodeToPlay(show.Id))!.Title);
    }

    [Fact]
    public async Task RemembersWhereItWas()
    {
        var (server, client, addons) = Start();
        var show = await Show(client, server, addons);
        var episodes = await client.AllEpisodes(show.Id);
        async Task Watch(JellyfinItem item, double seconds)
        {
            addons.Measured(item.Id, 1000);
            await client.ReportStop(await Plan(client, item.Id), StreamMethod.Remote, seconds);
        }
        await Watch(episodes[0], 10);
        Assert.Empty(addons.Marks);
        await Watch(episodes[0], 400);
        Assert.Equal(400, Assert.Single(await addons.Continue()).ResumeSeconds);
        Assert.Equal(40, (await client.Item(episodes[0].Id)).UserData!.PlayedPercentage);
        // Gesehen: Dann kommt die nächste Folge.
        await Watch(episodes[0], 950);
        Assert.True((await client.Item(episodes[0].Id)).UserData!.Played);
        Assert.Equal("Zwei", Assert.Single(await addons.Continue()).Title);
        Assert.Equal("Zwei", (await client.EpisodeToPlay(show.Id))!.Title);
        await client.SetPlayed(true, show.Id);
        Assert.Empty(await addons.Continue());
        await client.SetPlayed(false, show.Id);
        Assert.Empty(addons.Marks);
        await client.SetFavorite(true, show.Id);
        Assert.Equal(show.Id, Assert.Single(addons.Favorites).Id);
        Assert.Equal(0, server.Count("/Sessions/Playing"));
    }

    [Fact]
    public async Task HelpsTitlesFromJellyfin()
    {
        var (server, client, _) = Start();
        server.Answer("GET /Items/m1", """{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt1"}}""");
        server.Answer("POST /Items/m1/PlaybackInfo", """{"MediaSources":[]}""");
        server.Answer("GET /Items", """{"Items":[]}""");
        var film = await client.Item("m1");
        // Jellyfin hat keine Datei, also kommen die Quellen der Add-ons.
        var files = await client.Files(film);
        Assert.Equal(2, files.Count);
        var plan = await Plan(client, "m1", files[0].Id);
        Assert.Equal("https://datei.example/4k.mkv", Assert.Single(plan.Candidates).Url);
        // Die Stelle merkt sich Jellyfin, aber ohne die Kennung der fremden Quelle.
        await client.ReportStop(plan, StreamMethod.Remote, 100);
        Assert.Equal(1, server.Count("POST /Sessions/Playing/Stopped", "\"ItemId\":\"m1\""));
        Assert.Equal(0, server.Count("addonfile-"));
    }

    [Fact]
    public async Task SurvivesAnAddonThatIsGone()
    {
        var (server, client, addons) = Start();
        var film = await Film(addons);
        server.Answer("GET /a/meta/movie/tt1.json", "", HttpStatusCode.InternalServerError);
        // Die Kurzfassung aus der Liste reicht.
        Assert.Equal("Film", (await client.Item(film.Id)).Title);
// Was sich nicht lesen lässt, gehört uns nicht.
        Assert.Null(await addons.Respond("GET", "/Items/addon-kaputt!", [], null));
    }

    [Theory]
    [InlineData("136 min", 8160)]
    [InlineData("2h 16min", 8160)]
    [InlineData("2 Std.", 7200)]
    [InlineData("unbekannt", null)]
    public void ReadsLengths(string text, int? seconds) => Assert.Equal(seconds, AddonLibrary.Length(text) is { } length ? (int)length : null);
}
