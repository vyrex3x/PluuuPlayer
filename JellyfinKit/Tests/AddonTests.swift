import Foundation
import XCTest
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import JellyfinKit

/// Add-ons im Format von Stremio. Dieselben Prüfungen gibt es in C# und Kotlin, dort auch mit dem Motor für Plugins.
final class AddonTests: XCTestCase {
    private final class Fake: URLProtocol {
        nonisolated(unsafe) static var answers: [String: String] = [:]
        nonisolated(unsafe) static var broken: Set<String> = []
        nonisolated(unsafe) static var asked: [String] = []
        private static let lock = NSLock()

        override class func canInit(with _: URLRequest) -> Bool { true }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
        override func stopLoading() {}

        override func startLoading() {
            let body = request.httpBody ?? request.httpBodyStream.map { stream in
                stream.open()
                defer { stream.close() }
                var data = Data(), buffer = [UInt8](repeating: 0, count: 4096)
                while case let count = stream.read(&buffer, maxLength: buffer.count), count > 0 { data.append(buffer, count: count) }
                return data
            }
            guard let url = request.url, let parts = URLComponents(url: url, resolvingAgainstBaseURL: false) else { return }
            let key = "\(request.httpMethod ?? "GET") \(parts.percentEncodedPath)", isServer = url.host == "server"
            let (text, isBroken): (String?, Bool) = Self.lock.withLock {
                Self.asked.append("\(key) \(isServer ? "" : request.value(forHTTPHeaderField: "Authorization") ?? "") \(body.map { String(decoding: $0, as: UTF8.self) } ?? "")")
                return (Self.answers[key], Self.broken.contains(key))
            }
            let response = HTTPURLResponse(url: url, statusCode: isBroken ? 502 : text == nil && !isServer ? 404 : 200, httpVersion: "HTTP/1.1", headerFields: nil)!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data((text ?? "{}").utf8))
            client?.urlProtocolDidFinishLoading(self)
        }
    }

    /// Spielt den Motor: Er gibt zurück, wonach gefragt wurde.
    private struct Echo: PluginEngine {
        func run(_ code: String, ask: String, mayGoHome _: Bool) async throws -> Data {
            if code.contains("kaputt") { throw AddonError("kaputt") }
            if code.contains("endlos") { try await Task.sleep(nanoseconds: 60_000_000_000) }
            let ask = try Loose(json: Data(ask.utf8))
            let title = [ask.text("id"), ask.text("type"), ask.text("season"), ask.text("episode")].compactMap { $0 }.joined(separator: " ")
            return Data(#"[{"name":"A","quality":"1080p","title":"\#(title)","size":"1.5 GB","url":"https://datei.example/a.mkv","headers":{"Referer":"https://a.example"}}]"#.utf8)
        }
    }

    private static let manifest = """
    {"id":"demo","name":"Demo","version":"1.0","types":["movie","series"],"idPrefixes":["tt"],
     "resources":["catalog","meta",{"name":"stream","types":["movie","series"],"idPrefixes":["tt"]},"subtitles"],
     "catalogs":[{"type":"movie","id":"top","name":"Beliebt","extra":[{"name":"search"},{"name":"skip"}]},{"type":"movie","id":"finden","name":"Suche","extra":[{"name":"search","isRequired":true}]}]}
    """
    private var addons: AddonLibrary!
    private var client: JellyfinClient!

    override func setUpWithError() throws {
        (Fake.broken, Fake.asked) = ([], [])
        Fake.answers = [
            "GET /a/manifest.json": Self.manifest,
            "GET /a/catalog/movie/top.json": #"{"metas":[{"id":"tt1","type":"movie","name":"Film","poster":"https://bild.example/1.jpg","releaseInfo":"2024","imdbRating":"8.1"},{"id":"tt1","type":"movie","name":"Film"},{"name":"ohne Kennung"}]}"#,
            "GET /a/meta/movie/tt1.json": #"{"meta":{"id":"tt1","type":"movie","name":"Film","runtime":"2h 16min","background":"https://bild.example/b.jpg","trailers":[{"source":"abcdefghijk","type":"Trailer"}]}}"#,
            "GET /a/meta/series/tt10.json": """
            {"meta":{"id":"tt10","type":"series","name":"Serie","poster":"https://bild.example/p.jpg","videos":[
             {"id":"tt10:2:1","season":2,"episode":1,"name":"Drei","released":"2020-01-03T00:00:00Z"},{"id":"tt10:1:1","season":1,"episode":1,"title":"Eins","released":"2020-01-01T00:00:00Z"},
             {"id":"tt10:1:2","season":1,"episode":2,"name":"Zwei","released":"2020-01-02T00:00:00Z"},{"id":"tt10:0:1","season":0,"episode":1,"name":"Extra"},{"id":"tt10:2:2","season":2,"episode":2,"name":"Später","released":"2099-01-01T00:00:00Z"}]}}
            """,
            "GET /a/stream/movie/tt1.json": #"""
            {"streams":[{"infoHash":"abc"},{"name":"Demo\n4K","title":"Film.2160p.German.mkv","url":"https://datei.example/4k.mkv","behaviorHints":{"proxyHeaders":{"request":{"Referer":"https://demo.example","Böse":"a","X-Zwei":"a\nb"}},"videoSize":"5000000000"}},
             {"name":"Demo 1080p","url":"https://datei.example/hd.mkv"},{"name":"Browser","externalUrl":"https://seite.example"}]}
            """#,
            "GET /a/stream/series/tt10%3A1%3A1.json": #"{"streams":[{"url":"https://datei.example/s.mkv"}]}"#,
            "GET /a/subtitles/movie/tt1.json": #"{"subtitles":[{"id":"1","url":"https://text.example/a.srt","lang":"ger"},{"id":"2","url":"https://text.example/b.srt","lang":"deu"},{"id":"3","url":"https://text.example/c.srt","lang":"ger"},{"id":"4","url":"https://text.example/d.srt","lang":"fra"}]}"#,
        ]
        let settings = URLSessionConfiguration.ephemeral
        settings.protocolClasses = [Fake.self]
        let session = URLSession(configuration: settings)
        addons = AddonLibrary(session: session, engine: Echo())
        addons.installed = [try InstalledAddon(url: "https://addon.example/a/manifest.json", json: Data(Self.manifest.utf8))]
        client = JellyfinClient(baseURL: URL(string: "http://server")!, info: ClientInfo(client: "Pluuu", device: "Test", deviceId: "probe", version: "1"), credentials: Credentials(userId: "u", userName: "Theo", accessToken: "GEHEIM"), session: session)
        client.addons = addons
    }

    private func film() async throws -> JellyfinItem { try await addons.titles(addons.installed[0], addons.installed[0].manifest.catalogs[0])[0] }
    private func show() async throws -> JellyfinItem {
        Fake.answers["GET /a/catalog/movie/top.json"] = #"{"metas":[{"id":"tt10","type":"series","name":"Serie"}]}"#
        return try await client.item(film().id)
    }

    private func problem(_ work: () async throws -> Void) async -> String {
        do { try await work() } catch { return error.localizedDescription }
        XCTFail("Das hätte nicht klappen dürfen.")
        return ""
    }

    func testFindsTheAddress() throws {
        for (input, expected) in [
            "stremio://a.example/x/manifest.json": "https://a.example/x/manifest.json", " a.example/x/ ": "https://a.example/x/manifest.json", "https://a.example/x/configure": "https://a.example/x/manifest.json",
            "http://192.168.1.5:7000/manifest.json": "http://192.168.1.5:7000/manifest.json", "https://github.com/wer/was": "https://raw.githubusercontent.com/wer/was/HEAD/manifest.json",
            "github.com/wer/was/blob/main/manifest.json": "https://raw.githubusercontent.com/wer/was/main/manifest.json",
        ] { XCTAssertEqual(try AddonLibrary.locate(input), expected) }
        for bad in ["http://a.example/manifest.json", "zwei worte", "ftp://a.example/manifest.json"] { XCTAssertThrowsError(try AddonLibrary.locate(bad)) }
    }

    func testReadsTheManifest() throws {
        let manifest = addons.installed[0].manifest
        XCTAssertTrue(manifest.serves("stream", type: "movie", id: "tt1"))
        XCTAssertFalse(manifest.serves("stream", type: "movie", id: "kitsu:1"))
        XCTAssertFalse(manifest.serves("meta", type: "tv", id: "tt1"))
        XCTAssertEqual(manifest.catalogs.filter(\.isOpen).map(\.id), ["top"])
        XCTAssertEqual(manifest.catalogs[0].title, "Beliebt · Filme")
        XCTAssertEqual(manifest.offers, "Listen, Beschreibungen, Quellen, Untertitel")
        // So kommt es aus dem Schlüsselbund zurück.
        XCTAssertEqual(try JSONDecoder().decode(InstalledAddon.self, from: JSONEncoder().encode(addons.installed[0])), addons.installed[0])
    }

    func testAsksToConfigureFirst() async throws {
        Fake.answers["GET /b/manifest.json"] = #"{"id":"b","name":"B","resources":["stream"],"behaviorHints":{"configurationRequired":true}}"#
        let text = await problem { _ = try await addons.look(for: "https://addon.example/b/manifest.json") }
        XCTAssertTrue(text.contains("einstellen"), text)
        Fake.answers["GET /c/manifest.json"] = "<html>"
        _ = await problem { _ = try await addons.look(for: "https://addon.example/c/manifest.json") }
    }

    func testTitlesLookLikeJellyfin() async throws {
        let film = try await film()
        XCTAssertEqual(film.title, "Film")
        XCTAssertEqual(film.productionYear, 2024)
        XCTAssertEqual(film.communityRating, 8.1)
        XCTAssertEqual(film.kind, .movie)
        XCTAssertEqual(client.imageURL(for: film, shape: .poster, width: 400)?.absoluteString, "https://bild.example/1.jpg")
        XCTAssertEqual(film.providerIds?["Imdb"], "tt1")
        let whole = try await client.item(film.id)
        XCTAssertEqual(whole.id, film.id)
        XCTAssertEqual(whole.runtimeSeconds, 8160)
        XCTAssertEqual(client.backdropURL(for: whole, width: 1920)?.absoluteString, "https://bild.example/b.jpg")
        XCTAssertEqual(whole.remoteTrailers?.first?.url, "https://www.youtube.com/watch?v=abcdefghijk")
        let similar = try await client.similar(to: film.id)
        XCTAssertTrue(similar.isEmpty)
    }

    func testPlaysDirectLinksOnly() async throws {
        let film = try await film(), files = try await client.files(of: film)
        XCTAssertEqual(files.map { VersionInfo($0).title }, ["Demo 4K", "Demo 1080p"])
        XCTAssertEqual(VersionInfo(files[0]).resolution, "4K")
        XCTAssertEqual(VersionInfo(files[0]).sizeInGigabytes, 5)
        let plan = try await client.playbackPlan(itemId: film.id, mediaSourceId: files[1].id)
        XCTAssertEqual(plan.candidates.map(\.url.absoluteString), ["https://datei.example/hd.mkv"])
        XCTAssertEqual(plan.versions.count, 2)
        // Von drei deutschen Untertiteln die ersten zwei, Französisch hat niemand verlangt.
        XCTAssertEqual(plan.externalSubtitles.map(\.url.absoluteString), ["https://text.example/a.srt", "https://text.example/b.srt"])
        let first = try await client.playbackPlan(itemId: film.id).candidates[0]
        XCTAssertEqual(first.headers, ["Referer": "https://demo.example"])
        // Nichts davon ging an Jellyfin, und das Token an niemanden.
        XCTAssertFalse(Fake.asked.contains { $0.contains("PlaybackInfo") || $0.contains("GEHEIM") })
    }

    func testSaysWhyNothingPlays() async throws {
        let film = try await film()
        Fake.broken = ["GET /a/stream/movie/tt1.json"]
        var text = await problem { _ = try await client.files(of: film) }
        XCTAssertTrue(text.contains("antworten nicht"), text)
        Fake.broken = []
        Fake.answers["GET /a/stream/movie/tt1.json"] = #"{"streams":[{"infoHash":"abc"}]}"#
        text = await problem { _ = try await client.files(of: film) }
        XCTAssertTrue(text.contains("Torrents"), text)
        addons.installed = []
        text = await problem { _ = try await client.files(of: film) }
        XCTAssertTrue(text.contains("kein Add-on mit Quellen"), text)
    }

    func testSeriesHaveSeasonsAndANextEpisode() async throws {
        let show = try await show(), seasons = try await client.seasons(of: show.id)
        XCTAssertEqual(show.kind, .series)
        XCTAssertEqual(seasons.map(\.indexNumber), [1, 2, 0])
        let first = try await client.episodes(of: show.id, seasonId: seasons[0].id)
        XCTAssertEqual(first.map(\.title), ["Eins", "Zwei"])
        // Noch nicht Erschienenes fehlt.
        let all = try await client.allEpisodes(of: show.id)
        XCTAssertEqual(all.map(\.title), ["Eins", "Zwei", "Drei", "Extra"])
        let next = try await client.nextEpisode(after: first[1]), plan = try await client.playbackPlan(itemId: first[0].id), start = try await client.episodeToPlay(of: show.id)
        XCTAssertEqual(next?.title, "Drei")
        XCTAssertEqual(plan.candidates[0].url.absoluteString, "https://datei.example/s.mkv")
        XCTAssertEqual(start?.title, "Eins")
    }

    func testRemembersWhereItWas() async throws {
        let show = try await show(), first = try await client.allEpisodes(of: show.id)[0]
        func watch(_ seconds: Double) async throws {
            addons.measured(first.id, seconds: 1000)
            try await client.reportStop(client.playbackPlan(itemId: first.id), method: .remote, seconds: seconds)
        }
        try await watch(10)
        XCTAssertTrue(addons.marks.isEmpty)
        try await watch(400)
        var started = await addons.started()
        XCTAssertEqual(started.map(\.resumeSeconds), [400])
        // Gesehen: Dann kommt die nächste Folge.
        try await watch(950)
        let seen = try await client.item(first.id)
        XCTAssertEqual(seen.userData?.played, true)
        started = await addons.started()
        XCTAssertEqual(started.map(\.title), ["Zwei"])
        try await client.setPlayed(true, itemId: show.id)
        started = await addons.started()
        XCTAssertTrue(started.isEmpty)
        try await client.setPlayed(false, itemId: show.id)
        XCTAssertTrue(addons.marks.isEmpty)
        try await client.setFavorite(true, itemId: show.id)
        XCTAssertEqual(addons.favorites.map(\.id), [show.id])
        let saved = try JSONDecoder().decode([String: AddonMark].self, from: JSONEncoder().encode(addons.marks))
        XCTAssertEqual(saved[show.id]?.item.title, "Serie")
        XCTAssertFalse(Fake.asked.contains { $0.contains("/Sessions/Playing") })
    }

    func testHelpsTitlesFromJellyfin() async throws {
        Fake.answers["GET /Items/m1"] = #"{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt1"}}"#
        Fake.answers["POST /Items/m1/PlaybackInfo"] = #"{"MediaSources":[]}"#
        Fake.answers["GET /Items"] = #"{"Items":[]}"#
        // Jellyfin hat keine Datei, also kommen die Quellen der Add-ons.
        let files = try await client.files(of: client.item("m1"))
        XCTAssertEqual(files.count, 2)
        let plan = try await client.playbackPlan(itemId: "m1", mediaSourceId: files[0].id)
        XCTAssertEqual(plan.candidates.map(\.url.absoluteString), ["https://datei.example/4k.mkv"])
        // Die Stelle merkt sich Jellyfin, aber ohne die Kennung der fremden Quelle.
        try await client.reportStop(plan, method: .remote, seconds: 100)
        XCTAssertEqual(Fake.asked.filter { $0.contains("POST /Sessions/Playing/Stopped") && $0.contains(#""ItemId":"m1""#) }.count, 1)
        XCTAssertFalse(Fake.asked.contains { $0.contains("addonfile-") })
    }

    func testSurvivesAnAddonThatIsGone() async throws {
        let film = try await film()
        Fake.broken = ["GET /a/meta/movie/tt1.json"]
        // Die Kurzfassung aus der Liste reicht.
        let known = try await client.item(film.id)
        XCTAssertEqual(known.title, "Film")
        // Was sich nicht lesen lässt, gehört uns nicht.
        let answer = try await addons.respond("GET", "/Items/addon-kaputt!", query: [], body: nil)
        XCTAssertNil(answer)
        for (text, seconds) in ["136 min": 8160, "2h 16min": 8160, "2 Std.": 7200] { XCTAssertEqual(AddonLibrary.length(text), Double(seconds), text) }
        XCTAssertNil(AddonLibrary.length("unbekannt"))
    }

    func testPluginsAddTheirSources() async throws {
        Fake.answers["GET /x/manifest.json"] = """
        {"name":"Sammlung","scrapers":[{"id":"a","name":"A","filename":"providers/a.js","supportedTypes":["movie","tv"],"enabled":true,"contentLanguage":["de"]},{"id":"k","name":"K","filename":"k.js"},
         {"id":"b","name":"B","filename":"providers/b.js","supportedTypes":["tv"],"enabled":false},{"id":"c","filename":"http://unsicher.example/c.js"},{"id":"d","filename":"d.js","disabledPlatforms":["ios"]},{"name":"ohne Kennung"}]}
        """
        Fake.answers["GET /x/providers/a.js"] = "gut"
        Fake.answers["GET /x/k.js"] = "kaputt"
        Fake.answers["GET /Items/m1"] = #"{"Id":"m1","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt5","Tmdb":"603"}}"#
        Fake.answers["GET /Items/e1"] = #"{"Id":"e1","Name":"Folge","Type":"Episode","SeriesId":"s1","ParentIndexNumber":2,"IndexNumber":3,"ProviderIds":{}}"#
        Fake.answers["GET /Items/s1"] = #"{"Id":"s1","Name":"Serie","Type":"Series","ProviderIds":{"Imdb":"tt2","Tmdb":"99"}}"#
        addons.installed = []
        guard case .plugins(var repo) = try await addons.look(for: "https://addon.example/x/manifest.json") else { return XCTFail("Das ist ein Verzeichnis mit Plugins.") }
        XCTAssertEqual(repo.plugins.map(\.id), ["a", "k", "b", "d"])
        XCTAssertEqual(repo.plugins.map(\.isOn), [true, true, false, false])
        addons.repos = [repo]
        let files = try await client.addonFiles(of: client.item("m1"))
        XCTAssertEqual(files.count, 1)
        XCTAssertEqual(VersionInfo(files[0]).title, "A 1080p")
        XCTAssertEqual(VersionInfo(files[0]).sizeInGigabytes, 1.5)
        XCTAssertTrue(files[0].name?.contains("603 movie") == true)
        let episode = try await client.addonFiles(of: client.item("e1"))
        XCTAssertTrue(episode[0].name?.contains("99 tv 2 3") == true, episode[0].name ?? "")
        let plan = try await client.playbackPlan(itemId: "m1", mediaSourceId: files[0].id)
        XCTAssertEqual(plan.candidates[0].headers["Referer"], "https://a.example")
        XCTAssertEqual(addons.reports["https://addon.example/x/providers/a.js"], "Zuletzt 1 Quelle")
        XCTAssertEqual(addons.reports["https://addon.example/x/k.js"], "Fehler: kaputt")
        // Wer neu lädt, behält seine Schalter.
        for place in repo.plugins.indices { repo.plugins[place].isOn.toggle() }
        addons.repos = [repo]
        guard case .plugins(let fresh) = try await addons.look(for: "https://addon.example/x/manifest.json") else { return XCTFail("Das ist ein Verzeichnis mit Plugins.") }
        XCTAssertEqual(fresh.plugins.map(\.isOn), [false, false, true, true])
        // Wer zu lange braucht, fehlt.
        let started = Date()
        let late = try? await AddonLibrary.within(0.3) { try await Echo().run("endlos", ask: "{}", mayGoHome: false) }
        XCTAssertNil(late)
        XCTAssertLessThan(Date().timeIntervalSince(started), 5)
    }
}
