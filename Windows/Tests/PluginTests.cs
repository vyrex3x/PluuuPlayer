using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using PluuuPlayer.JellyfinKit;
using Xunit;

namespace PluuuPlayer.Tests;

/// <summary>Plugins im Format von Nuvio, im echten Motor. Dieselben Prüfungen gibt es in Kotlin.</summary>
public class PluginTests
{
    private const string Ask = """{"id":"603","type":"movie","season":null,"episode":null,"plugin":"demo"}""";

    private static async Task<JsonArray> Run(string code, FakeServer? server = null, string ask = Ask, double seconds = 20, bool mayGoHome = false)
    {
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        return await new JintEngine(server ?? new FakeServer()).Run(code, ask, mayGoHome, time.Token);
    }

    private static async Task<string> Value(string expression) =>
        (await Run($"module.exports.getStreams = async () => [{{ url: 'x', title: String(await ({expression})) }}];"))[0]!["title"]!.GetValue<string>();

    [Fact]
    public async Task ReadsAPageLikeRealPlugins()
    {
        var server = new FakeServer();
        server.Answer("GET /film/603", "<div class='a'><a href='/d/1' data-q='1080p'>Der &amp; Film</a><a>nichts</a></div>");
        server.Answer("POST /api", """{"url":"https://datei.example/1.mkv"}""");
        var found = await Run("""
            var cheerio = require('cheerio-without-node-native');
            function getStreams(tmdbId, mediaType, season, episode) {
              return fetch('https://seite.example/film/' + tmdbId, { headers: { Referer: 'https://seite.example/' } }).then(function (page) { return page.text(); }).then(function (html) {
                var $ = cheerio.load(html), link = $('.a a[href]').first();
                return fetch(new URL('/api?n=1', 'https://seite.example/x/y').href, { method: 'POST', body: new URLSearchParams({ weg: link.attr('href') }) }).then(function (answer) { return answer.json(); })
                  .then(function (data) { return [{ name: 'Demo', title: link.text(), url: data.url, quality: link.data('q'), size: 1.5, headers: { Referer: 'https://seite.example/' } }]; });
              });
            }
            """, server);
        var stream = Assert.Single(found)!;
        Assert.Equal(("Der & Film", "https://datei.example/1.mkv", "1080p", "https://seite.example/"),
            (stream["title"]!.GetValue<string>(), stream["url"]!.GetValue<string>(), stream["quality"]!.GetValue<string>(), stream["headers"]!["Referer"]!.GetValue<string>()));
        Assert.Equal(1, server.Count("POST /api", "weg=%2Fd%2F1"));
    }

    [Theory]
    [InlineData("new URL('../b?x=1#y', 'https://a.example:443/c/d/e').href", "https://a.example/c/b?x=1#y")]
    [InlineData("new URL('//b.example/z', 'https://a.example').host", "b.example")]
    [InlineData("new URLSearchParams('a=1&b=zwei+drei').get('b')", "zwei drei")]
    [InlineData("atob(btoa('Hallo'))", "Hallo")]
    [InlineData("new TextDecoder().decode(new TextEncoder().encode('Grüße 😀'))", "Grüße 😀")]
    [InlineData("Buffer.from('SGFsbG8=', 'base64').toString()", "Hallo")]
    [InlineData("require('crypto-js').MD5('a').toString()", "0cc175b9c0f1b6a831c399e269772661")]
    [InlineData("(() => { const C = require('crypto-js'); return C.AES.decrypt(C.AES.encrypt('geheim', 'wort').toString(), 'wort').toString(C.enc.Utf8); })()", "geheim")]
    [InlineData("new Promise((done) => setTimeout(() => done('fertig'), 30))", "fertig")]
    [InlineData("typeof __host + typeof System + typeof importNamespace", "undefinedundefinedundefined")]
    [InlineData("SCRAPER_ID", "demo")]
    public async Task OffersWhatPluginsExpect(string expression, string expected) => Assert.Equal(expected, await Value(expression));

    [Fact]
    public async Task AxiosWorksAndReportsErrors()
    {
        var server = new FakeServer();
        server.Answer("GET /gut", """{"a":1}""");
        server.Answer("GET /weg", "", HttpStatusCode.NotFound);
        var found = await Run("""
            const axios = require('axios');
            module.exports = { async getStreams() {
              const api = axios.create({ baseURL: 'https://a.example', headers: { 'X-A': 'b' } });
              const good = await api.get('/gut', { params: { q: 'x y' } });
              let bad = 0; try { await api.get('/weg'); } catch (error) { bad = error.response.status; }
              return [{ url: 'u', title: good.data.a + ' ' + bad }];
            } };
            """, server);
        Assert.Equal("1 404", found[0]!["title"]!.GetValue<string>());
        Assert.Equal(1, server.Count("/gut", "q=x%20y") + server.Count("/gut", "q=x+y"));
    }

    [Fact]
    public async Task StopsWhatNeverEnds()
    {
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("module.exports.getStreams = () => { while (true) {} };", seconds: 2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("module.exports.getStreams = () => new Promise(() => {});", seconds: 1));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(12));
        Assert.Equal("kaputt", (await Assert.ThrowsAsync<AddonException>(() => Run("module.exports.getStreams = () => { throw new Error('kaputt'); };"))).Message);
        await Assert.ThrowsAsync<AddonException>(() => Run("das ist kein Skript"));
        await Assert.ThrowsAsync<AddonException>(() => Run("const f = () => f(); module.exports.getStreams = f;"));
    }

    [Fact]
    public async Task StaysOutOfTheHomeNetwork()
    {
        const string code = "module.exports.getStreams = () => fetch('http://192.168.1.1/admin').then(() => [{ url: 'drin' }], () => []);";
        var server = new FakeServer();
        Assert.Empty(await Run(code, server));
        Assert.Equal(0, server.Count("/admin"));
        // Ein eigenes Plugin aus dem Heimnetz darf das.
        Assert.Single(await Run(code, server, mayGoHome: true));
    }

    private const string Repo = """
        {"name":"Sammlung","scrapers":[{"id":"a","name":"A","filename":"providers/a.js","supportedTypes":["movie","tv"],"enabled":true,"contentLanguage":["de"]},
         {"id":"b","name":"B","filename":"providers/b.js","supportedTypes":["tv"],"enabled":false},{"id":"c","filename":"http://unsicher.example/c.js"},{"name":"ohne Kennung"}]}
        """;

    [Fact]
    public async Task PluginsAddTheirSources()
    {
        var server = new FakeServer();
        server.Answer("GET /x/manifest.json", Repo);
        server.Answer("GET /x/providers/a.js", "module.exports.getStreams = async (id, type, season, episode) => [{ name: 'A', quality: '1080p', title: [id, type, season, episode].join(' '), size: '1.5 GB', url: 'https://datei.example/a.mkv', headers: { Referer: 'https://a.example' } }];");
        server.Answer("GET /Items/m1", """{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt1","Tmdb":"603"}}""");
        server.Answer("GET /Items/e1", """{"Id":"e1","Name":"Folge","Type":"Episode","SeriesId":"s1","ParentIndexNumber":2,"IndexNumber":3,"ProviderIds":{}}""");
        server.Answer("GET /Items/s1", """{"Id":"s1","Name":"Serie","Type":"Series","ProviderIds":{"Imdb":"tt2","Tmdb":"99"}}""");
        var addons = new AddonLibrary(new HttpClient(server, disposeHandler: false)) { Engine = new JintEngine(server) };
        var (addon, repo) = await addons.LookFor("https://addon.example/x/manifest.json");
        Assert.Null(addon);
        Assert.Equal([("a", true), ("b", false)], repo!.Plugins.Select(plugin => (plugin.Id, plugin.IsOn)));
        addons.Repos = [repo];
        var client = server.Client();
        client.Addons = addons;
        var file = Assert.Single(await client.AddonFiles(await client.Item("m1")));
        Assert.Equal(("A 1080p", "1080p", 1.5), (new VersionInfo(file).Title, new VersionInfo(file).Resolution, new VersionInfo(file).SizeInGigabytes));
        Assert.Contains("603 movie", file.Name);
        Assert.Contains("99 tv 2 3", Assert.Single(await client.AddonFiles(await client.Item("e1"))).Name);
        Assert.Equal("https://a.example", (await client.PlaybackPlan("m1", file.Id, cancel: TestContext.Current.CancellationToken)).Candidates[0].Headers["Referer"]);
        Assert.Equal("Zuletzt 1 Quelle", addons.Reports["https://addon.example/x/providers/a.js"]);
        // Wer neu lädt, behält seine Schalter.
        addons.Repos = [repo with { Plugins = [.. repo.Plugins.Select(plugin => plugin with { IsOn = !plugin.IsOn })] }];
        Assert.Equal([false, true], (await addons.LookFor("https://addon.example/x/manifest.json")).Repo!.Plugins.Select(plugin => plugin.IsOn));
    }

    [Theory]
    [InlineData("https://github.com/wer/was", "https://raw.githubusercontent.com/wer/was/HEAD/manifest.json")]
    [InlineData("github.com/wer/was.git", "https://raw.githubusercontent.com/wer/was/HEAD/manifest.json")]
    [InlineData("https://github.com/wer/was/blob/main/manifest.json", "https://raw.githubusercontent.com/wer/was/main/manifest.json")]
    [InlineData("https://raw.githubusercontent.com/wer/was/refs/heads/main/manifest.json", "https://raw.githubusercontent.com/wer/was/refs/heads/main/manifest.json")]
    public void UnderstandsGitHub(string input, string expected) => Assert.Equal(expected, AddonLibrary.Locate(input));
}
