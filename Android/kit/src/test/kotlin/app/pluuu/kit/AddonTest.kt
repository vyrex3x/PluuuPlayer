package app.pluuu.kit

import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import okio.Buffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

/** Add-ons im Format von Stremio und Plugins im Format von Nuvio. Dieselben Prüfungen gibt es in C#. */
class AddonTest {
    private val manifest = """{"id":"demo","name":"Demo","version":"1.0","types":["movie","series"],"idPrefixes":["tt"],
        "resources":["catalog","meta",{"name":"stream","types":["movie","series"],"idPrefixes":["tt"]},"subtitles"],
        "catalogs":[{"type":"movie","id":"top","name":"Beliebt","extra":[{"name":"search"},{"name":"skip"}]},{"type":"movie","id":"finden","name":"Suche","extra":[{"name":"search","isRequired":true}]}]}"""

    /** Jellyfin und Add-on in einem, denn beide laufen über denselben nachgespielten Anschluss. */
    private val answers = mutableMapOf(
        "GET /a/manifest.json" to manifest,
        "GET /a/catalog/movie/top.json" to """{"metas":[{"id":"tt1","type":"movie","name":"Film","poster":"https://bild.example/1.jpg","releaseInfo":"2024","imdbRating":"8.1"},{"id":"tt1","type":"movie","name":"Film"},{"name":"ohne Kennung"}]}""",
        "GET /a/meta/movie/tt1.json" to """{"meta":{"id":"tt1","type":"movie","name":"Film","runtime":"2h 16min","background":"https://bild.example/b.jpg","trailers":[{"source":"abcdefghijk","type":"Trailer"}]}}""",
        "GET /a/meta/series/tt10.json" to """{"meta":{"id":"tt10","type":"series","name":"Serie","poster":"https://bild.example/p.jpg","videos":[
            {"id":"tt10:2:1","season":2,"episode":1,"name":"Drei","released":"2020-01-03T00:00:00Z"},{"id":"tt10:1:1","season":1,"episode":1,"title":"Eins","released":"2020-01-01T00:00:00Z"},
            {"id":"tt10:1:2","season":1,"episode":2,"name":"Zwei","released":"2020-01-02T00:00:00Z"},{"id":"tt10:0:1","season":0,"episode":1,"name":"Extra"},{"id":"tt10:2:2","season":2,"episode":2,"name":"Später","released":"2099-01-01T00:00:00Z"}]}}""",
        "GET /a/stream/movie/tt1.json" to """{"streams":[{"infoHash":"abc"},{"name":"Demo\n4K","title":"Film.2160p.German.mkv","url":"https://datei.example/4k.mkv","behaviorHints":{"proxyHeaders":{"request":{"Referer":"https://demo.example","Böse":"a","X-Zwei":"a\nb"}},"videoSize":"5000000000"}},
            {"name":"Demo 1080p","url":"https://datei.example/hd.mkv"},{"name":"Browser","externalUrl":"https://seite.example"}]}""",
        "GET /a/stream/series/tt10%3A1%3A1.json" to """{"streams":[{"url":"https://datei.example/s.mkv"}]}""",
        "GET /a/subtitles/movie/tt1.json" to """{"subtitles":[{"id":"1","url":"https://text.example/a.srt","lang":"ger"},{"id":"2","url":"https://text.example/b.srt","lang":"deu"},{"id":"3","url":"https://text.example/c.srt","lang":"ger"},{"id":"4","url":"https://text.example/d.srt","lang":"fra"}]}""",
    )
    private val broken = mutableSetOf<String>()
    private val asked = CopyOnWriteArrayList<String>()
    private val http = OkHttpClient.Builder().addInterceptor { chain ->
        val request = chain.request()
        val key = "${request.method} ${request.url.encodedPath}"
        asked += "$key ${request.url.encodedQuery.orEmpty()} ${request.headers["Authorization"].takeIf { request.url.host != "server" }.orEmpty()} ${request.body?.let { Buffer().also(it::writeTo).readUtf8() }.orEmpty()}"
        Response.Builder().request(request).protocol(Protocol.HTTP_1_1).code(if (key in broken) 502 else if (key in answers || request.url.host == "server") 200 else 404).message("-").body((answers[key] ?: "{}").toResponseBody()).build()
    }.build()
    private val addons = AddonLibrary(http, QuickEngine(http, stepTime = 1500)).apply { installed = listOf(InstalledAddon("https://addon.example/a/manifest.json", manifest)) }
    private val client = JellyfinClient("http://server", ClientInfo("Pluuu", "Test", "probe", "1"), Credentials("u", "Theo", "GEHEIM"), http).also { it.addons = addons }
    private val profile = DeviceProfile(listOf("h264"), listOf("aac"))

    private suspend fun film() = addons.titles(addons.installed[0], addons.installed[0].manifest.catalogs[0])[0]
    private suspend fun show(): JellyfinItem {
        answers["GET /a/catalog/movie/top.json"] = """{"metas":[{"id":"tt10","type":"series","name":"Serie"}]}"""
        return client.item(film().id)
    }

    private inline fun <reified T : Exception> problem(work: () -> Unit): String {
        try {
            work()
        } catch (error: Exception) {
            assertTrue("$error", error is T)
            return error.message.orEmpty()
        }
        fail("Das hätte nicht klappen dürfen.")
        return ""
    }

    @Test
    fun findsTheAddress() {
        for ((input, expected) in listOf(
            "stremio://a.example/x/manifest.json" to "https://a.example/x/manifest.json", " a.example/x/ " to "https://a.example/x/manifest.json", "https://a.example/x/configure" to "https://a.example/x/manifest.json",
            "http://192.168.1.5:7000/manifest.json" to "http://192.168.1.5:7000/manifest.json", "https://github.com/wer/was" to "https://raw.githubusercontent.com/wer/was/HEAD/manifest.json",
            "github.com/wer/was/blob/main/manifest.json" to "https://raw.githubusercontent.com/wer/was/main/manifest.json",
        )) assertEquals(expected, AddonLibrary.locate(input))
        for (bad in listOf("http://a.example/manifest.json", "zwei worte", "ftp://a.example/manifest.json")) problem<AddonException> { AddonLibrary.locate(bad) }
    }

    @Test
    fun readsTheManifest() {
        val known = addons.installed[0].manifest
        assertTrue(known.serves("stream", "movie", "tt1"))
        assertFalse(known.serves("stream", "movie", "kitsu:1"))
        assertFalse(known.serves("meta", "tv", "tt1"))
        assertEquals(listOf("top"), known.catalogs.filter { it.isOpen }.map { it.id })
        assertEquals("Beliebt · Filme", known.catalogs[0].title)
        problem<AddonException> { InstalledAddon("https://a.example/manifest.json", """{"name":"x"}""") }
    }

    @Test
    fun asksToConfigureFirst() = runBlocking {
        answers["GET /b/manifest.json"] = """{"id":"b","name":"B","resources":["stream"],"behaviorHints":{"configurationRequired":true}}"""
        assertTrue("einstellen" in problem<AddonException> { addons.lookFor("https://addon.example/b/manifest.json") })
        answers["GET /c/manifest.json"] = "<html>"
        problem<AddonException> { addons.lookFor("https://addon.example/c/manifest.json") }
        assertEquals("Demo", addons.lookFor("https://addon.example/a/manifest.json").first!!.manifest.name)
    }

    @Test
    fun titlesLookLikeJellyfin() = runBlocking {
        val film = film()
        assertEquals(listOf("Film", 2024, 8.1, ItemKind.Movie), listOf(film.title, film.productionYear, film.communityRating, film.kind))
        assertEquals("https://bild.example/1.jpg", client.imageUrl(film, ImageShape.Poster, 400))
        assertEquals("tt1", film.providerIds!!["Imdb"])
        val whole = client.item(film.id)
        assertEquals(film.id, whole.id)
        assertEquals(8160.0, whole.runtimeSeconds!!, 0.1)
        assertEquals("https://bild.example/b.jpg", client.backdropUrl(whole, 1920))
        assertEquals("https://www.youtube.com/watch?v=abcdefghijk", whole.remoteTrailers!![0].url)
        assertTrue(client.similar(film.id).isEmpty())
        assertTrue(client.skipParts(whole).isEmpty())
    }

    @Test
    fun playsDirectLinksOnly() = runBlocking {
        val film = film()
        val files = client.files(film, profile)
        assertEquals(listOf("Demo 4K", "Demo 1080p"), files.map { VersionInfo(it).title })
        assertEquals("4K" to 5.0, VersionInfo(files[0]).resolution to VersionInfo(files[0]).sizeInGigabytes)
        val plan = client.playbackPlan(film.id, profile, files[1].id)
        assertEquals(listOf("https://datei.example/hd.mkv"), plan.candidates.map { it.url })
        assertEquals(2, plan.versions.size)
        // Von drei deutschen Untertiteln die ersten zwei, Französisch hat niemand verlangt.
        assertEquals(listOf("https://text.example/a.srt", "https://text.example/b.srt"), plan.externalSubtitles.map { it.url })
        assertEquals(mapOf("Referer" to "https://demo.example"), client.playbackPlan(film.id, profile).candidates[0].headers)
        // Nichts davon ging an Jellyfin, und das Token an niemanden.
        assertTrue(asked.none { "PlaybackInfo" in it || "GEHEIM" in it })
    }

    @Test
    fun saysWhyNothingPlays() = runBlocking {
        val film = film()
        broken += "GET /a/stream/movie/tt1.json"
        assertTrue("antworten nicht" in problem<JellyfinException> { client.files(film, profile) })
        broken.clear()
        answers["GET /a/stream/movie/tt1.json"] = """{"streams":[{"infoHash":"abc"}]}"""
        assertTrue("Torrents" in problem<JellyfinException> { client.files(film, profile) })
        addons.installed = emptyList()
        assertTrue("kein Add-on mit Quellen" in problem<JellyfinException> { client.files(film, profile) })
    }

    @Test
    fun seriesHaveSeasonsAndANextEpisode() = runBlocking {
        val show = show()
        assertEquals(ItemKind.Series, show.kind)
        val seasons = client.seasons(show.id)
        assertEquals(listOf(1, 2, 0), seasons.map { it.indexNumber })
        val first = client.episodes(show.id, seasons[0].id)
        assertEquals(listOf("Eins", "Zwei"), first.map { it.title })
        // Noch nicht Erschienenes fehlt.
        assertEquals(listOf("Eins", "Zwei", "Drei", "Extra"), client.allEpisodes(show.id).map { it.title })
        assertEquals("Drei", client.nextEpisode(first[1])!!.title)
        assertEquals("https://datei.example/s.mkv", client.playbackPlan(first[0].id, profile).candidates[0].url)
        assertEquals("Eins", client.episodeToPlay(show.id)!!.title)
    }

    @Test
    fun remembersWhereItWas() = runBlocking {
        val show = show()
        val first = client.allEpisodes(show.id)[0]
        suspend fun watch(seconds: Double) {
            addons.measured(first.id, 1000.0)
            client.reportStop(client.playbackPlan(first.id, profile), StreamMethod.Remote, seconds)
        }
        watch(10.0)
        assertTrue(addons.marks.isEmpty())
        watch(400.0)
        assertEquals(listOf(400.0), addons.started().map { it.resumeSeconds })
        assertEquals(40.0, client.item(first.id).userData!!.playedPercentage!!, 0.01)
        // Gesehen: Dann kommt die nächste Folge.
        watch(950.0)
        assertTrue(client.item(first.id).isPlayed)
        assertEquals(listOf("Zwei"), addons.started().map { it.title })
        assertEquals("Zwei", client.episodeToPlay(show.id)!!.title)
        client.setPlayed(true, show.id)
        assertTrue(addons.started().isEmpty())
        client.setPlayed(false, show.id)
        assertTrue(addons.marks.isEmpty())
        client.setFavorite(true, show.id)
        assertEquals(listOf(show.id), addons.favorites.map { it.id })
        assertTrue(asked.none { "/Sessions/Playing" in it })
    }

    @Test
    fun helpsTitlesFromJellyfin() = runBlocking {
        answers["GET /Items/m1"] = """{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt1"}}"""
        answers["POST /Items/m1/PlaybackInfo"] = """{"MediaSources":[]}"""
        answers["GET /Items"] = """{"Items":[]}"""
        // Jellyfin hat keine Datei, also kommen die Quellen der Add-ons.
        val files = client.files(client.item("m1"), profile)
        assertEquals(2, files.size)
        val plan = client.playbackPlan("m1", profile, files[0].id)
        assertEquals(listOf("https://datei.example/4k.mkv"), plan.candidates.map { it.url })
        // Die Stelle merkt sich Jellyfin, aber ohne die Kennung der fremden Quelle.
        client.reportStop(plan, StreamMethod.Remote, 100.0)
        assertEquals(1, asked.count { "POST /Sessions/Playing/Stopped" in it && "\"ItemId\":\"m1\"" in it })
        assertTrue(asked.none { "addonfile-" in it })
    }

    @Test
    fun survivesAnAddonThatIsGone() = runBlocking {
        val film = film()
        broken += "GET /a/meta/movie/tt1.json"
        // Die Kurzfassung aus der Liste reicht.
        assertEquals("Film", client.item(film.id).title)
        // Was sich nicht lesen lässt, gehört uns nicht.
        assertNull(addons.respond("GET", "/Items/addon-kaputt!", emptyList(), null))
        for ((text, seconds) in listOf("136 min" to 8160.0, "2h 16min" to 8160.0, "2 Std." to 7200.0, "unbekannt" to null)) assertEquals(seconds, AddonLibrary.length(text))
    }

    // Plugins, im echten Motor

    private val ask = """{"id":"603","type":"movie","season":null,"episode":null,"plugin":"demo"}"""
    private suspend fun run(code: String, mayGoHome: Boolean = false) = withTimeout(20_000) { addons.engine.run(code, ask, mayGoHome) }

    @Test
    fun readsAPageLikeRealPlugins() = runBlocking {
        answers["GET /film/603"] = "<div class='a'><a href='/d/1' data-q='1080p'>Der &amp; Film</a><a>nichts</a></div>"
        answers["POST /api"] = """{"url":"https://datei.example/1.mkv"}"""
        val stream = run(
            """
            var cheerio = require('cheerio-without-node-native');
            function getStreams(tmdbId, mediaType, season, episode) {
              return fetch('https://seite.example/film/' + tmdbId, { headers: { Referer: 'https://seite.example/' } }).then(function (page) { return page.text(); }).then(function (html) {
                var $ = cheerio.load(html), link = $('.a a[href]').first();
                return fetch(new URL('/api?n=1', 'https://seite.example/x/y').href, { method: 'POST', body: new URLSearchParams({ weg: link.attr('href') }) }).then(function (answer) { return answer.json(); })
                  .then(function (data) { return [{ name: 'Demo', title: link.text(), url: data.url, quality: link.data('q'), headers: { Referer: 'https://seite.example/' } }]; });
              });
            }
            """,
        ).single()
        assertEquals(listOf("Der & Film", "https://datei.example/1.mkv", "1080p"), listOf(stream.string("title"), stream.string("url"), stream.string("quality")))
        assertEquals(1, asked.count { "POST /api" in it && "weg=%2Fd%2F1" in it })
    }

    @Test
    fun offersWhatPluginsExpect() = runBlocking {
        for ((code, expected) in listOf(
            "new URL('../b?x=1#y', 'https://a.example:443/c/d/e').href" to "https://a.example/c/b?x=1#y", "new URLSearchParams('a=1&b=zwei+drei').get('b')" to "zwei drei", "atob(btoa('Hallo'))" to "Hallo",
            "new TextDecoder().decode(new TextEncoder().encode('Grüße 😀'))" to "Grüße 😀", "Buffer.from('SGFsbG8=', 'base64').toString()" to "Hallo", "require('crypto-js').MD5('a').toString()" to "0cc175b9c0f1b6a831c399e269772661",
            "(() => { const C = require('crypto-js'); return C.AES.decrypt(C.AES.encrypt('geheim', 'wort').toString(), 'wort').toString(C.enc.Utf8); })()" to "geheim",
            "new Promise((done) => setTimeout(() => done('fertig'), 30))" to "fertig", "typeof __host" to "undefined", "SCRAPER_ID" to "demo",
        )) assertEquals(code, expected, run("module.exports.getStreams = async () => [{ url: 'x', title: String(await ($code)) }];").single().string("title"))
    }

    @Test
    fun stopsWhatNeverEnds() = runBlocking {
        val start = System.currentTimeMillis()
        problem<AddonException> { run("module.exports.getStreams = () => { while (true) {} };") }
        problem<Exception> { withTimeout(1000) { addons.engine.run("module.exports.getStreams = () => new Promise(() => {});", ask, false) } }
        assertEquals("kaputt", problem<AddonException> { run("module.exports.getStreams = () => { throw new Error('kaputt'); };") })
        problem<AddonException> { run("das ist kein Skript") }
        problem<AddonException> { run("const f = () => f() + 1; module.exports.getStreams = f;") }
        assertTrue(System.currentTimeMillis() - start < 15_000)
    }

    @Test
    fun staysOutOfTheHomeNetwork() = runBlocking {
        answers["GET /admin"] = "x"
        val code = "module.exports.getStreams = () => fetch('http://192.168.1.1/admin').then(() => [{ url: 'drin' }], () => []);"
        assertEquals(0, run(code).size)
        assertTrue(asked.none { "/admin" in it })
        // Ein eigenes Plugin aus dem Heimnetz darf das.
        assertEquals(1, run(code, mayGoHome = true).size)
    }

    @Test
    fun pluginsAddTheirSources() = runBlocking {
        answers["GET /x/manifest.json"] = """{"name":"Sammlung","scrapers":[{"id":"a","name":"A","filename":"providers/a.js","supportedTypes":["movie","tv"],"enabled":true,"contentLanguage":["de"]},
            {"id":"b","name":"B","filename":"providers/b.js","supportedTypes":["tv"],"enabled":false},{"id":"c","filename":"http://unsicher.example/c.js"},{"id":"d","filename":"d.js","disabledPlatforms":["android"]},{"name":"ohne Kennung"}]}"""
        answers["GET /x/providers/a.js"] =
            "module.exports.getStreams = async (id, type, season, episode) => [{ name: 'A', quality: '1080p', title: [id, type, season, episode].join(' '), size: '1.5 GB', url: 'https://datei.example/a.mkv', headers: { Referer: 'https://a.example' } }];"
        answers["GET /Items/m1"] = """{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt5","Tmdb":"603"}}"""
        answers["GET /Items/e1"] = """{"Id":"e1","Name":"Folge","Type":"Episode","SeriesId":"s1","ParentIndexNumber":2,"IndexNumber":3,"ProviderIds":{}}"""
        answers["GET /Items/s1"] = """{"Id":"s1","Name":"Serie","Type":"Series","ProviderIds":{"Imdb":"tt2","Tmdb":"99"}}"""
        addons.installed = emptyList()
        val repo = addons.lookFor("https://addon.example/x/manifest.json").second!!
        assertEquals(listOf("a" to true, "b" to false, "d" to false), repo.plugins.map { it.id to it.isOn })
        addons.repos = listOf(repo)
        val file = client.addonFiles(client.item("m1")).single()
        assertEquals(listOf("A 1080p", "1080p", 1.5), VersionInfo(file).let { listOf(it.title, it.resolution, it.sizeInGigabytes) })
        assertTrue("603 movie" in file.name!!)
        assertTrue("99 tv 2 3" in client.addonFiles(client.item("e1")).single().name!!)
        assertEquals("https://a.example", client.playbackPlan("m1", profile, file.id).candidates[0].headers["Referer"])
        assertEquals("Zuletzt 1 Quelle", addons.reports["https://addon.example/x/providers/a.js"])
        // Wer neu lädt, behält seine Schalter.
        addons.repos = listOf(repo.copy(plugins = repo.plugins.map { it.copy(isOn = !it.isOn) }))
        assertEquals(listOf(false, true, true), addons.lookFor("https://addon.example/x/manifest.json").second!!.plugins.map { it.isOn })
    }
}
