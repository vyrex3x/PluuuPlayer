#if DEBUG
import Foundation
import JellyfinKit
import TrackerKit
import UIKit

/// Beispielinhalte für Screenshots ohne echten Server. Nur in Debug-Builds enthalten.
/// Start im Simulator mit den Argumenten `-demo home` (weitere Ansichten siehe `Screen`).
enum Demo {
    enum Screen: String {
        case login, home, libraries, detail, series, search, design, player, sources, trackers, settings, controls, menu
        case movies, series2, anime, live, guide, folders, downloads, motion, figure, discover
        case characters, character, together, remote, remoteSource, recordings, program
        case trackerCode, trackerPhone, loginCode
        case wishes, wish, wishConnect, panelEpisodes, panelChapters, panelInfo, panelCharacters, panelSource
        case panelChannels, panelGuide, keyboard, favorites, folder, playlist, addons, plugins

        var area: AppArea {
            switch self {
            case .libraries, .movies, .series2, .anime, .live, .guide, .folders, .favorites: .libraries
            case .settings: .settings
            case .discover: .discover
            case .together: .together
            #if os(iOS)
            case .downloads: .downloads
            #endif
            default: .home
            }
        }

        var category: Category? {
            switch self {
            case .series2: .series
            case .anime: .anime
            case .live, .guide: .live
            case .folders: nil
            case .favorites: .favorites
            default: .movies
            }
        }
    }

    /// Startargumente der Form `-name wert` legt iOS in den UserDefaults ab.
    static let screen = UserDefaults.standard.string(forKey: "demo").flatMap(Screen.init)

    /// `-style anime` zeigt die Beispielinhalte in einem anderen Stil.
    static let style = UserDefaults.standard.string(forKey: "style").flatMap(AppStyle.init)

    static let protocols: [AnyClass] = [DemoServer.self]

    static func startServer(info: ClientInfo) -> JellyfinClient {
        URLProtocol.registerClass(DemoServer.self)
        return JellyfinClient(
            baseURL: URL(string: "https://\(DemoServer.host)")!,
            info: info,
            credentials: Credentials(userId: "demo", userName: "Demo", accessToken: "demo")
        )
    }

    static func sourceRequest(_ client: JellyfinClient, device: RemoteDevice? = nil) -> SourceRequest {
        SourceRequest(item: movie, fromBeginning: false, versions: Task { try await client.playbackPlan(itemId: "m1").versions }, device: device)
    }

    static var folder: JellyfinItem { try! JellyfinItem(demoJSON: DemoServer.libraries[0].json) }
    static var playlist: JellyfinItem { try! JellyfinItem(demoJSON: DemoServer.playlists[0].json) }
    static var anime: JellyfinItem { try! JellyfinItem(demoJSON: DemoServer.anime[0].json) }

    static var program: ProgramRequest {
        let channel = try! JellyfinItem(demoJSON: DemoServer.channels[2].json)
        return ProgramRequest(channel: channel, program: try! JellyfinClient.demoProgram(DemoServer.programs(on: "c2")[5]))
    }

    /// Ausgedachte Figuren mit deutschen Texten, Beliebtheit, Stimmen und einem Spoiler.
    static let characters: [AnimeCharacter] = figures.enumerated().map { place, figure in
        var figure = figure
        figure.favourites = 16614 - place * 900
        figure.voices = figure.voice.map { [.init(name: $0, language: "Japanisch", image: DemoServer.picture("s1")), .init(name: "Clara Beispiel", language: "Deutsch", image: DemoServer.picture("s2"))] } ?? []
        figure.story = figure.about.map { [.init($0), .init("Am Ende erfährt man, wer das Nordtor geöffnet hat.", isSpoiler: true)] } ?? []
        return figure
    }

    private static let figures = [
        AnimeCharacter(
            id: 1, name: "Rin Asagiri", nativeName: "朝霧 凛", image: DemoServer.picture("rin"), isMain: true, voice: "Mei Sakamoto",
            facts: [.init(label: "Beruf", value: "Klingenträgerin"), .init(label: "Rang", value: "Wächterin des Nordtors")],
            powers: "Atemtechnik: Nebelklinge. Rin löst ihr Schwert in feinen Nebel auf und setzt es an jeder Stelle wieder zusammen, die sie sehen kann.",
            about: "Rin wuchs in einem Grenzdorf auf und bewacht seit dem Fall des Nordtors die Straße in die Hauptstadt."
        ),
        AnimeCharacter(
            id: 2, name: "Kaito Mori", nativeName: "森 海斗", image: DemoServer.picture("kaito"), isMain: true, voice: "Daichi Ueda", facts: [.init(label: "Art", value: "Halbgeist")],
            powers: "Kaito hört Schritte, bevor sie gemacht werden, und weicht Angriffen deshalb mit geschlossenen Augen aus.", about: "Ein wortkarger Bote."
        ),
        AnimeCharacter(
            id: 3, name: "Oma Tsuru", nativeName: "鶴", image: DemoServer.picture("tsuru"), isMain: false, voice: nil, facts: [], powers: nil,
            about: "Sie führt das Teehaus am Fluss und kennt jedes Gerücht im Tal."
        ),
        AnimeCharacter(
            id: 4, name: "Hauptmann Genji", nativeName: "源次", image: DemoServer.picture("genji"), isMain: false, voice: nil, facts: [],
            powers: "Waffe: Donnerlanze. Ein Wurf entlädt sich wie ein Blitz und trifft alles in einer Linie.", about: nil
        ),
    ]

    static var episode: JellyfinItem { try! JellyfinItem(demoJSON: DemoServer.panelEpisode.json) }

    static let chapters = [
        Chapter(start: 0, title: "Vorspann", image: DemoServer.picture("k1")), Chapter(start: 1260, title: "Das Signal", image: DemoServer.picture("k2")),
        Chapter(start: 3480, title: "Kapitel 3", image: DemoServer.picture("k3")), Chapter(start: 6120, title: "Morgengrauen", image: DemoServer.picture("k4")),
    ]

    /// Zustände, die sonst erst durch andere Geräte entstehen.
    @MainActor
    static func prepare(_ app: AppModel) {
        app.characters.showDemo(characters)
        if screen != .wishConnect { app.wishes.showDemo(wishes) }
        if screen == .addons || screen == .plugins { prepareAddons(app) }
        if screen == .panelChannels || screen == .panelGuide {
            app.playback?.showDemo(try! JellyfinItem(demoJSON: DemoServer.channels[0].json))
        } else if panelTab != nil { app.playback?.showDemo(screen == .panelEpisodes ? episode : movie, chapters: chapters, client: app.client) }
        guard screen == .remote || screen == .remoteSource || screen == .together, let devices = try? JellyfinClient.demoDevices(DemoServer.devices) else { return }
        app.connect.showDemo(devices, target: screen == .together ? nil : devices[0], report: report)
        if screen == .together { app.party.showDemo(code: "K7M2P", members: ["Nela", "Theo", "Jonas"]) }
    }

    static let repoURL = "https://demo.example/plugins/manifest.json"

    @MainActor
    private static func prepareAddons(_ app: AppModel) {
        let manifest = #"{"id":"demo","name":"Filmklassiker","version":"1.4.0","description":"Freie Filme aus Archiven.","types":["movie"],"resources":["catalog","meta","stream","subtitles"],"catalogs":[{"type":"movie","id":"alt","name":"Klassiker"}],"behaviorHints":{"configurable":true}}"#
        func plugin(_ id: String, _ name: String, _ about: String, isOn: Bool = true) -> String {
            #"{"id":"\#(id)","name":"\#(name)","about":"\#(about)","file":"https://demo.example/plugins/\#(id).js","types":["movie","tv"],"languages":["de"],"isOn":\#(isOn)}"#
        }
        let list = #"{"url":"\#(repoURL)","name":"Demo-Plugins","version":"1.0","plugins":[\#(plugin("archiv", "Filmarchiv", "Sucht in freien Archiven")),\#(plugin("museum", "Kinemathek", "Alte Wochenschauen", isOn: false))]}"#
        // Liest eine Seite, rechnet, wartet und fragt im Netz, so wie echte Plugins. Kommen „2 Quellen“ heraus, läuft der Motor ganz.
        let script = """
        const cheerio = require('cheerio'), CryptoJS = require('crypto-js');
        module.exports.getStreams = async (id) => {
          await new Promise((done) => setTimeout(done, 30));
          const link = cheerio.load('<a href="/film/' + id + '">Film</a>')('a');
          const found = CryptoJS.MD5('a').toString() === '0cc175b9c0f1b6a831c399e269772661' ? [{ name: link.text(), url: new URL(link.attr('href'), 'https://demo.example').href }] : [];
          const answer = await fetch('https://v3-cinemeta.strem.io/manifest.json').then((page) => page.json()).catch(() => null);
          return answer && answer.id ? [...found, { name: answer.name, url: 'https://demo.example/netz' }] : found;
        };
        """
        guard let addon = try? InstalledAddon(url: "https://demo.example/a/manifest.json", json: Data(manifest.utf8)), let repo = try? JSONDecoder().decode(PluginRepo.self, from: Data(list.utf8)),
              let item = try? JellyfinItem(demoJSON: #"{"Id":"x","Name":"Film","Type":"Movie","ProviderIds":{"Imdb":"tt1","Tmdb":"603"}}"#) else { return }
        app.addons.showDemo(addon, repo, script: script, item, [AddonShelf(id: "demo", title: "Klassiker · Filme", items: [movie, anime])])
    }

    private static var report: RemoteReport {
        var report = RemoteReport(device: "d1", item: "m4")
        report.labels = ["4K", "Dolby Vision", "Blu-ray Remux", "TrueHD Atmos 7.1", "Lossless", "62 MBit/s"]
        (report.picture, report.sound) = ("3840 × 2160 · HEVC · Dolby Vision · 23,976 Bilder/s", "TrueHD Atmos 7.1 → PCM 7.1 · vom Gerät umgewandelt")
        (report.file, report.way) = ("Blu-ray Remux · MKV · 62 MBit/s im Schnitt", "Original, direkt")
        report.audio = [RemoteChoice("0", "Deutsch · TrueHD Atmos · 7.1 · Lossless", isOn: true), RemoteChoice("1", "Englisch · DTS-HD MA · 5.1 · Lossless")]
        report.subtitles = [RemoteChoice("-1", "Aus", isOn: true), RemoteChoice("0", "Deutsch · Erzwungen")]
        report.chapters = chapters.map { .init(start: $0.start, title: $0.title) }
        (report.quality, report.layout) = ("Original", "Automatic")
        report.upscaling = Upscaling.allCases.map { RemoteChoice($0.rawValue, $0.title, isOn: $0 == .fullHD) }
        report.upscalingStatus = "1920×1080 → 3840×2160"
        return report
    }

    static var panelTab: PlayerTab? {
        switch screen {
        case .panelEpisodes: .episodes
        case .panelChapters: .chapters
        case .panelInfo: .info
        case .panelCharacters: .characters
        case .panelSource: .source
        case .panelChannels: .channels
        case .panelGuide: .guide
        default: nil
        }
    }

    /// Wünsche in jedem Zustand.
    static let wishes: [WishItem] = {
        func wish(_ id: Int, _ title: String, _ year: Int, _ state: WishState, isMovie: Bool = true, progress: Double? = nil) -> WishItem {
            var item = WishItem(tmdbId: id, isMovie: isMovie, title: title)
            (item.year, item.rating, item.state, item.progress, item.minutesLeft) = (year, 8.1, state, progress, progress == nil ? nil : 14)
            (item.poster, item.backdrop) = (DemoServer.picture("w\(id)"), DemoServer.picture("w\(id)"))
            item.overview = "Vier Freunde brechen zu einem Gipfel auf, den keine Karte kennt."
            return item
        }
        var series = wish(3, "Hafenviertel", 2024, .partly, isMovie: false)
        series.seasons = [WishSeason(number: 1, episodes: 8, state: .available), WishSeason(number: 2, episodes: 8, state: .pending), WishSeason(number: 3, episodes: 6, state: .none)]
        return [wish(1, "Die leise Maschine", 2026, .loading, progress: 0.62), wish(2, "Mitternachtsmarkt", 2024, .pending), series, wish(4, "Der gläserne Berg", 2026, .none), wish(5, "Papierdrachen", 2022, .available)]
    }()

    static var series: JellyfinItem { try! JellyfinItem(demoJSON: DemoServer.series[0].json) }

    #if os(iOS)
    /// Downloads in jedem Zustand.
    static var downloads: [Download] {
        func item(_ title: DemoTitle) -> JellyfinItem { try! JellyfinItem(demoJSON: title.json) }
        let gigabyte: Int64 = 1_000_000_000
        return [
            Download(item: item(DemoServer.movies[3]), sourceName: "4K kompakt", state: .loading, received: 47 * gigabyte / 10, expected: 113 * gigabyte / 10),
            Download(item: item(DemoServer.episode("x4", "Springtide", "Hafenviertel", 5, played: 0)), state: .paused, received: 6 * gigabyte / 10, expected: 14 * gigabyte / 10),
            Download(item: movie, sourceName: "Full HD", state: .finished, received: 64 * gigabyte / 10, expected: 64 * gigabyte / 10),
            Download(item: item(DemoServer.episode("x0", "Flut", "Hafenviertel", 1, played: 0)), sourceName: "1080p", state: .finished, received: 13 * gigabyte / 10, expected: 13 * gigabyte / 10),
            Download(item: item(DemoServer.episode("x1", "Strandgut", "Hafenviertel", 2, played: 0)), sourceName: "1080p", state: .finished, received: 12 * gigabyte / 10, expected: 12 * gigabyte / 10),
        ]
    }
    #endif

    static var movie: JellyfinItem {
        // Der eigene Beispieltext ist immer lesbar. Ein Fehler hier soll sofort auffallen.
        try! JellyfinItem(demoJSON: DemoServer.movies[0].json)
    }
}

private struct DemoTitle {
    let id: String
    let name: String
    let year: Int
    var type = "Movie"
    var extra = ""
    var hasImages = true

    private var images: String {
        hasImages ? #","ImageTags":{"Primary":"1","Thumb":"1"},"BackdropImageTags":["1"]"# : ""
    }

    var json: String {
        """
        {"Id":"\(id)","Name":"\(name)","Type":"\(type)","ProductionYear":\(year)\(images)\(extra)}
        """
    }
}

/// Beantwortet Anfragen an den Beispielserver direkt in der App.
private final class DemoServer: URLProtocol {
    static let host = "demo.invalid"

    static let movies = [
        DemoTitle(id: "m1", name: "Nordlicht", year: 2025, extra: """
        ,"RunTimeTicks":79200000000,"OfficialRating":"FSK-12","CommunityRating":8.1,
        "Overview":"Eine Funkerin auf einer abgelegenen Polarstation empfängt ein Signal, das es nicht geben dürfte. \
        Während der Winter die Station einschließt, muss sie entscheiden, wem sie davon erzählt.",
        "UserData":{"PlaybackPositionTicks":25200000000,"PlayedPercentage":32},"RemoteTrailers":[{"Url":"https://demo.invalid/trailer"}],
        "Trickplay":{"a":{"320":{"Width":320,"Height":180,"TileWidth":4,"TileHeight":4,"ThumbnailCount":792,"Interval":10000}}},
        "People":[{"Id":"p1","Name":"Mara Lindqvist","Role":"Signe","Type":"Actor","PrimaryImageTag":"1"},
         {"Id":"p2","Name":"Jonas Feld","Role":"Der Techniker","Type":"Actor"},
         {"Id":"p3","Name":"Ada Okoro","Role":"Dr. Hale","Type":"Actor","PrimaryImageTag":"1"},
         {"Id":"p4","Name":"Theo Brandt","Role":"Stimme im Funk","Type":"Actor","PrimaryImageTag":"1"}],
        "MediaSources":[{"Id":"s1","MediaStreams":[
          {"Type":"Video","Codec":"hevc","Width":3840,"Height":1600,"VideoRangeType":"DOVIWithHDR10Plus"},
          {"Type":"Audio","Codec":"truehd","Profile":"Dolby TrueHD + Dolby Atmos","Channels":8,"IsDefault":true}]}]
        """),
        DemoTitle(id: "m2", name: "Der letzte Zug", year: 2024),
        DemoTitle(id: "m3", name: "Salzwind", year: 2023, extra: #","UserData":{"Played":true}"#),
        DemoTitle(id: "m4", name: "Neonregen", year: 2026),
        DemoTitle(id: "m5", name: "Stille Wasser", year: 2022),
        DemoTitle(id: "m6", name: "Kometenjahr", year: 2025),
        DemoTitle(id: "m7", name: "Das Uhrwerk", year: 2021),
        DemoTitle(id: "m8", name: "Föhnsturm", year: 2024),
    ]

    static let series = [
        DemoTitle(id: "t1", name: "Hafenviertel", year: 2024, type: "Series", extra: """
        ,"CommunityRating":7.9,"OfficialRating":"FSK-16","Overview":"Zwischen Kränen und Containern sucht eine \
        Zöllnerin nach einer verschwundenen Ladung. Doch im Hafen schuldet jeder jemandem einen Gefallen."
        """),
        DemoTitle(id: "t2", name: "Orbit Neun", year: 2025, type: "Series"),
        DemoTitle(id: "t3", name: "Die Kartografin", year: 2023, type: "Series"),
        DemoTitle(id: "t4", name: "Waldgrenze", year: 2026, type: "Series"),
        DemoTitle(id: "t5", name: "Funkstille", year: 2022, type: "Series"),
    ]

    static let anime = [
        ("a1", "Klingen im Nebel", 2025), ("a2", "Sternenpostamt", 2024), ("a3", "Mecha Garten", 2026),
        ("a4", "Die letzte Teezeremonie", 2023), ("a5", "Fuchsfeuer", 2025), ("a6", "Turbo Ramen", 2022),
    ].map { DemoTitle(id: $0.0, name: $0.1, year: $0.2, type: "Series", extra: #","Genres":["Anime"]"#) }

    static let channels = ["Nordfunk 1", "Kanal Blau", "Kino Eins", "Sport Direkt", "Kinderwelle", "Doku Plus", "Nachtmusik", "Küste TV", "Regional 3", "Serienzeit"]
        .enumerated().map { index, name in
            DemoTitle(id: "c\(index)", name: name, year: 2026, type: "TvChannel", extra: ",\"ChannelNumber\":\"\(index + 1)\"", hasImages: false)
        }

    /// Sendungen von gestern bis morgen. Jeder Sender hat andere Längen, der vorletzte gar kein Programm.
    static func programs(on channel: String) -> [String] {
        guard let number = Int(channel.dropFirst()), number != 8 else { return [] }
        let names = ["Abendnachrichten", "Küstenwache Ost", "Salzwind", "Handball: Finale", "Pluuu und die Sterne", "Unter dem Eis", "Klaviernacht", "Wetter", "Spätfilm: Neonregen"]
        let lengths = [15, 45, 90, 105, 25, 50, 60, 10, 110]
        var start = -12 - number * 7
        return (0 ..< 12).map { index in
            let pick = (number + index) % names.count
            defer { start += lengths[pick] }
            return program("\(channel)-\(index)", names[pick], start: start, minutes: lengths[pick], channel: channel)
        }
    }

    static func program(_ id: String, _ name: String, start: Int, minutes: Int, channel: String) -> String {
        let begin = Date.now.addingTimeInterval(Double(start) * 60)
        let end = begin.addingTimeInterval(Double(minutes) * 60)
        return """
        {"Id":"\(id)","ChannelId":"\(channel)","Name":"\(name)","StartDate":"\(begin.formatted(.iso8601))","EndDate":"\(end.formatted(.iso8601))","ImageTags":{"Primary":"1"},"IsSeries":\(name.hasPrefix("Küsten"))}
        """
    }

    static func picture(_ id: String) -> URL? { URL(string: "https://\(host)/Items/\(id)/Images/Primary") }

    static let devices = """
    [{"Id":"d1","DeviceId":"d1","DeviceName":"Fernseher im Wohnzimmer","Client":"Pluuu Player","ApplicationVersion":"0.15.2","SupportsRemoteControl":true,"SupportedCommands":["SetVolume","MoveUp","MoveDown"],
      "NowPlayingItem":{"Id":"m4","Name":"Neonregen","Type":"Movie","ProductionYear":2026,"RunTimeTicks":66000000000,"ImageTags":{"Primary":"1"}},"PlayState":{"PositionTicks":19800000000,"IsPaused":false,"VolumeLevel":62}},
     {"Id":"d2","DeviceId":"d2","DeviceName":"Arbeits-PC","Client":"Pluuu Player","SupportsRemoteControl":true,"SupportedCommands":["SetVolume"]},
     {"Id":"d3","DeviceId":"d3","DeviceName":"Theos Handy","Client":"Pluuu Player","SupportsRemoteControl":true}]
    """

    static let panelEpisode = DemoTitle(id: "x3", name: "Ebbe", year: 2025, type: "Episode", extra: #","SeriesId":"t1","SeriesName":"Hafenviertel","SeasonId":"s1","ParentIndexNumber":1,"IndexNumber":4,"RunTimeTicks":27600000000"#)

    static func episode(_ id: String, _ name: String, _ series: String, _ number: Int, played: Int) -> DemoTitle {
        DemoTitle(id: id, name: name, year: 2025, type: "Episode", extra: """
        ,"SeriesName":"\(series)","ParentIndexNumber":1,"IndexNumber":\(number),"RunTimeTicks":27600000000,"UserData":{"PlayedPercentage":\(played)}
        """)
    }

    static let playlists = [
        DemoTitle(id: "pl1", name: "Filmabend am Freitag", year: 2025, type: "Playlist", extra: #","MediaType":"Video""#),
        DemoTitle(id: "pl2", name: "Für die Zugfahrt", year: 2025, type: "Playlist", extra: #","MediaType":"Video""#),
    ]
    static let collections = [DemoTitle(id: "bs1", name: "Neon-Sammlung", year: 2026, type: "BoxSet"), DemoTitle(id: "bs2", name: "Nordlicht-Reihe", year: 2025, type: "BoxSet")]

    static let libraries = [
        DemoTitle(id: "l1", name: "Filme", year: 2025, type: "CollectionFolder", extra: #","CollectionType":"movies""#),
        DemoTitle(id: "l2", name: "Serien", year: 2025, type: "CollectionFolder", extra: #","CollectionType":"tvshows""#),
        // Ohne eigenes Bild, wie bei Mediatheken aus Plugins.
        DemoTitle(id: "l3", name: "Beliebte Filme", year: 2025, type: "CollectionFolder", hasImages: false),
        DemoTitle(id: "l4", name: "Neue Serien", year: 2025, type: "CollectionFolder", hasImages: false),
        DemoTitle(id: "l5", name: "Familienabend", year: 2025, type: "CollectionFolder", hasImages: false),
    ]

    override class func canInit(with request: URLRequest) -> Bool { request.url?.host() == host }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        guard let url = request.url,
              let response = HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil) else { return }
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Self.answer(to: url))
        client?.urlProtocolDidFinishLoading(self)
    }

    private static func answer(to url: URL) -> Data {
        let path = url.pathComponents.dropFirst()
        if path.contains("Trickplay") { return picture(for: path.last ?? "", isPoster: false) }
        if path.last == "LocalTrailers" || path.last == "SpecialFeatures" {
            let extras = path.contains("m1") ? [path.last == "LocalTrailers" ? DemoTitle(id: "b1", name: "Trailer 1", year: 2025, type: "Trailer") : DemoTitle(id: "b2", name: "Hinter den Kulissen", year: 2025, type: "Video")] : []
            return Data("[\(extras.map(\.json).joined(separator: ","))]".utf8)
        }
        if path.contains("Images") { return picture(for: path.dropFirst().first ?? "", isPoster: path.last == "Primary") }

        func page(_ titles: [DemoTitle]) -> Data {
            Data("{\"Items\":[\(titles.map(\.json).joined(separator: ","))],\"TotalRecordCount\":\(titles.count)}".utf8)
        }
        if path.last == "Similar" { return page(Array(movies.dropFirst(3))) }
        let query = url.query() ?? ""
        switch path.joined(separator: "/") {
        case "UserViews":
            return page(libraries)
        case "UserItems/Resume":
            return page([movies[0], episode("e1", "Ebbe", "Hafenviertel", 4, played: 61), movies[3]])
        case "Shows/NextUp":
            return page([
                episode("e2", "Andocken", "Orbit Neun", 2, played: 0),
                episode("e3", "Weiße Flecken", "Die Kartografin", 6, played: 0),
            ])
        case "Items/Latest":
            let isSeries = url.query()?.contains("parentId=l2") == true
            return Data("[\((isSeries ? series : movies).map(\.json).joined(separator: ","))]".utf8)
        case "Items/m1/PlaybackInfo":
            return Data(#"""
            {"PlaySessionId":"p","MediaSources":[
             {"Id":"a","Size":24800000000,"Name":"4K Fassung\nNordlicht.2025.2160p.German.DL.DV.HDR10+.HEVC\n🗣️ 🇩🇪 🇬🇧"},
             {"Id":"b","Size":11300000000,"Name":"4K kompakt\nNordlicht.2025.2160p.German.HDR10.HEVC.Atmos\n🗣️ 🇩🇪"},
             {"Id":"c","Size":6400000000,"Name":"Full HD\nNordlicht.2025.1080p.German.DL.H.264.DTS\n🗣️ 🇩🇪 🇬🇧"},
             {"Id":"d","Size":2100000000,"Name":"Für unterwegs\nNordlicht.2025.720p.English.H.264\n🗣️ 🇬🇧"}]}
            """#.utf8)
        // Beim Abspielen einer Folge nennt der Server nur eine Quelle, die anderen stehen auf ihrer Seite.
        case "Items/e1":
            return Data(DemoTitle(id: "e1", name: "Ebbe", year: 2025, type: "Episode", extra: #"""
            ,"SeriesName":"Hafenviertel","ParentIndexNumber":1,"IndexNumber":4,"RunTimeTicks":27600000000,"UserData":{"PlayedPercentage":61,"PlaybackPositionTicks":16800000000},"MediaSources":[
             {"Id":"e1","Size":4100000000,"Name":"Ebbe WEB\nHafenviertel.S01E04.1080p.German.DDP5.1.Atmos\n🗣️ 🇩🇪"},
             {"Id":"e1b","Size":9800000000,"Name":"Ebbe UHD\nHafenviertel.S01E04.2160p.German.DL.DV\n🗣️ 🇩🇪 🇬🇧"},
             {"Id":"e1c","Size":1900000000,"Name":"Ebbe OmU\nHafenviertel.S01E04.720p.English\n🗣️ 🇬🇧"}]
            """#).json.utf8)
        case "Items/e1/PlaybackInfo":
            return Data(#"{"PlaySessionId":"p","MediaSources":[{"Id":"e1","Name":"Ebbe WEB"}]}"#.utf8)
        case "Users/Me":
            return Data(#"{"Policy":{"EnableContentDownloading":true}}"#.utf8)
        case "Genres":
            return page(["Abenteuer", "Drama", "Familie", "Komödie", "Krimi", "Science-Fiction"].map { DemoTitle(id: $0, name: $0, year: 2025, type: "Genre", hasImages: false) })
        case "Persons":
            return page([DemoTitle(id: "p1", name: "Nela Brandt", year: 1990, type: "Person"), DemoTitle(id: "p4", name: "Theo Nebel", year: 1984, type: "Person")])
        case "LiveTv/Channels":
            return page(channels)
        case "LiveTv/GuideInfo":
            return Data(#"{"EndDate":"\#(Date.now.addingTimeInterval(9 * 86400).formatted(.iso8601))"}"#.utf8)
        case "LiveTv/Timers":
            func timer(_ id: String, _ name: String, _ channel: String, _ start: Double, _ minutes: Double, _ status: String) -> String {
                let begin = Date.now.addingTimeInterval(start * 60)
                return """
                {"Id":"\(id)","Name":"\(name)","ChannelId":"c0","ChannelName":"\(channel)","ProgramId":"c1-4","Status":"\(status)",
                 "StartDate":"\(begin.formatted(.iso8601))","EndDate":"\(begin.addingTimeInterval(minutes * 60).formatted(.iso8601))"}
                """
            }
            return Data("{\"Items\":[\(timer("r1", "Handball: Finale", "Nordfunk 1", -20, 105, "InProgress")),\(timer("r2", "Spätfilm: Neonregen", "Kino Eins", 640, 110, "New"))]}".utf8)
        case "LiveTv/Recordings":
            return page([movies[2], episode("r3", "Folge 12", "Küstenwache Ost", 12, played: 0)])
        case "LiveTv/Programs":
            let wanted = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "channelIds" }?.value ?? "c0"
            return Data("{\"Items\":[\(wanted.split(separator: ",").flatMap { programs(on: String($0)) }.joined(separator: ","))]}".utf8)
        case "Items/Filters":
            return Data(#"{"Genres":["Drama","Krimi","Science-Fiction"],"OfficialRatings":["FSK-6","FSK-12","FSK-16"],"Years":[2026,2025,2024,2019,2012,1998]}"#.utf8)
        case "Playlists/pl1/Items", "Playlists/pl2/Items":
            return page([movies[1], movies[4], movies[0]])
        case "Items" where query.contains("includeItemTypes=Playlist"):
            return page(query.contains("searchTerm") ? [] : playlists)
        case "Items" where query.contains("includeItemTypes=BoxSet"):
            return page(query.contains("searchTerm") ? [collections[0]] : collections)
        case "Items" where query.contains("IsFavorite"):
            func liked(_ titles: ArraySlice<DemoTitle>) -> [DemoTitle] { titles.map { DemoTitle(id: $0.id, name: $0.name, year: $0.year, type: $0.type, extra: #","UserData":{"IsFavorite":true}"#) } }
            return page(query.contains("types=Movie") || query.contains("Types=Movie") ? liked(movies[1 ... 4]) : query.contains("Types=Series") ? liked(series[0 ... 1]) : [])
        case "Items" where query.contains("genres=Anime"):
            return page(anime)
        case "Items" where query.contains("tags=anime"):
            return page([])
        case "Items" where query.contains("includeItemTypes=Series") && !query.contains("Movie"):
            return page(series)
        case "Items/Suggestions":
            return page(Array(series.prefix(3) + movies.suffix(3)))
        case "Shows/t1/Seasons":
            return page([
                DemoTitle(id: "s1", name: "Staffel 1", year: 2024, type: "Season", extra: #","IndexNumber":1"#),
                DemoTitle(id: "s2", name: "Staffel 2", year: 2025, type: "Season", extra: #","IndexNumber":2"#),
            ])
        case "Shows/t1/Episodes":
            let names = ["Flut", "Strandgut", "Lotsen", "Ebbe", "Springtide", "Anker"]
            return page(names.enumerated().map { index, name in
                episode("x\(index)", name, "Hafenviertel", index + 1, played: index == 3 ? 61 : 0)
            })
        case "Items/t1":
            return Data(series[0].json.utf8)
        case "Items/a1":
            return Data(anime[0].json.utf8)
        case "Items" where url.query()?.contains("searchTerm") == true:
            return page([movies[3], series[0], movies[0], movies[4]])
        case "Items" where url.query()?.contains("parentId=l4") == true:
            return page(series)
        case "Items" where url.query()?.contains("parentId=l5") == true:
            return page(Array(movies.reversed()))
        case "Items/m1":
            return Data(movies[0].json.utf8)
        default:
            return page(movies)
        }
    }

    /// Farbverlauf statt Filmplakat. Die Farbe hängt am Titel und bleibt deshalb immer gleich.
    private static func picture(for id: String, isPoster: Bool) -> Data {
        let hue = CGFloat(id.unicodeScalars.reduce(0) { $0 * 31 + Int($1.value) } % 360) / 360
        let size = isPoster ? CGSize(width: 400, height: 600) : CGSize(width: 1280, height: 720)
        return UIGraphicsImageRenderer(size: size).pngData { context in
            let colors = [
                UIColor(hue: hue, saturation: 0.55, brightness: 0.75, alpha: 1).cgColor,
                UIColor(hue: (hue + 0.12).truncatingRemainder(dividingBy: 1), saturation: 0.8, brightness: 0.25, alpha: 1).cgColor,
            ]
            guard let gradient = CGGradient(colorsSpace: nil, colors: colors as CFArray, locations: nil) else { return }
            context.cgContext.drawLinearGradient(
                gradient, start: .zero, end: CGPoint(x: size.width, y: size.height), options: []
            )
        }
    }
}

extension CharacterCenter {
    func showDemo(_ characters: [AnimeCharacter]) { remember(characters, for: Demo.anime) }
}
extension WishCenter {
    /// Beispielwünsche für Screenshots.
    func showDemo(_ items: [WishItem]) { showDemo(queue: [items[0]], requests: Array(items[0 ... 2]), row: WishRow(id: "angesagt", title: "Gerade angesagt", items: Array(items[1...])) { _ in WishPage(items: items, hasMore: false) }) }
}
#endif
