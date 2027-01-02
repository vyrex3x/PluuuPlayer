import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

public struct AddonError: LocalizedError, Equatable, Sendable {
    public let text: String
    public init(_ text: String) { self.text = text }
    public var errorDescription: String? { text }
    static let none = AddonError("Unter dieser Adresse gibt es kein Add-on.")
}

/// Nachsichtiges Lesen: Add-ons schreiben Zahlen mal als Text und lassen vieles weg.
struct Loose: @unchecked Sendable {
    let value: Any?

    init(_ value: Any?) { self.value = value is NSNull ? nil : value }
    init(json: Data) throws {
        guard let found = try? JSONSerialization.jsonObject(with: json), found is [String: Any] || found is [Any] else { throw AddonError.none }
        value = found
    }

    subscript(_ name: String) -> Loose { Loose((value as? [String: Any])?[name]) }
    var isObject: Bool { value is [String: Any] }
    var list: [Any]? { value as? [Any] }
    var text: String? {
        if let text = value as? String { return text.isEmpty ? nil : text }
        return (value as? NSNumber)?.stringValue
    }

    func text(_ name: String) -> String? { self[name].text }
    func number(_ name: String) -> Int? { text(name).flatMap(Int.init) }
    func flag(_ name: String) -> Bool { (self[name].value as? Bool) == true }
    func texts(_ name: String) -> [String]? { self[name].list?.compactMap { Loose($0).text } }
    func each(_ name: String) -> [Loose] { self[name].list?.map(Loose.init).filter(\.isObject) ?? [] }
    /// Nur Adressen im Netz, nichts anderes.
    func web(_ name: String) -> String? {
        guard let text = text(name), let url = URL(string: text), ["http", "https"].contains(url.scheme?.lowercased() ?? ""), url.host?.isEmpty == false else { return nil }
        return text
    }
}

/// Eine Liste, die ein Add-on anbietet.
public struct AddonCatalog: Hashable, Sendable {
    public let type: String
    public let id: String
    public let name: String
    public let takes: [String]
    /// Angaben, ohne die es keine Antwort gibt, zum Beispiel der Suchtext.
    public let needs: [String]

    /// Lässt sich ohne weitere Angaben zeigen.
    public var isOpen: Bool { needs.isEmpty }
    public var title: String {
        guard let kind = ["movie": "Filme", "series": "Serien", "anime": "Anime", "tv": "Fernsehen", "channel": "Kanäle"][type], !name.localizedCaseInsensitiveContains(kind) else { return name }
        return "\(name) · \(kind)"
    }
}

/// Was ein Add-on über sich sagt, im offenen Format von Stremio. Unbekanntes und Fehlendes stört nicht.
public struct AddonManifest: Hashable, Sendable {
    private struct Resource: Hashable, Sendable {
        let name: String
        let types: [String]?
        let prefixes: [String]?
    }

    public let id: String
    public let name: String
    public let version: String?
    public let about: String?
    public let logo: String?
    public let catalogs: [AddonCatalog]
    /// Hat eine eigene Seite zum Einstellen im Browser.
    public let canConfigure: Bool
    /// Läuft erst, nachdem jemand es dort eingestellt hat. Danach hat es eine neue Adresse.
    public let mustConfigure: Bool
    private let resources: [Resource]

    init(_ json: Loose) throws {
        guard let id = json.text("id"), let name = json.text("name"), let list = json["resources"].list else { throw AddonError.none }
        (self.id, self.name, version, about, logo) = (id, name, json.text("version"), json.text("description"), json.web("logo"))
        let types = json.texts("types"), prefixes = json.texts("idPrefixes")
        resources = list.compactMap { entry in
            let entry = Loose(entry)
            return (entry.isObject ? entry.text("name") : entry.text).map { Resource(name: $0, types: entry.texts("types") ?? types, prefixes: entry.texts("idPrefixes") ?? prefixes) }
        }
        catalogs = json.each("catalogs").compactMap { entry in
            guard let type = entry.text("type"), let id = entry.text("id") else { return nil }
            // Ältere Add-ons nennen die Angaben in zwei eigenen Listen.
            let extra = entry.each("extra")
            return AddonCatalog(
                type: type, id: id, name: entry.text("name") ?? name, takes: extra.compactMap { $0.text("name") } + (entry.texts("extraSupported") ?? []),
                needs: extra.filter { $0.flag("isRequired") }.compactMap { $0.text("name") } + (entry.texts("extraRequired") ?? [])
            )
        }
        canConfigure = json["behaviorHints"].flag("configurable")
        mustConfigure = json["behaviorHints"].flag("configurationRequired")
    }

    /// Ob es zu diesem Titel überhaupt etwas weiß.
    public func serves(_ resource: String, type: String, id: String) -> Bool {
        resources.contains { entry in
            entry.name == resource && entry.types?.contains(type) != false && (entry.prefixes?.isEmpty != false || entry.prefixes!.contains { id.hasPrefix($0) })
        }
    }

    public func has(_ resource: String) -> Bool { resources.contains { $0.name == resource } }

    /// Wofür es gut ist, in Worten.
    public var offers: String {
        [catalogs.isEmpty ? nil : "Listen", has("meta") ? "Beschreibungen" : nil, has("stream") ? "Quellen" : nil, has("subtitles") ? "Untertitel" : nil].compactMap { $0 }.joined(separator: ", ")
    }
}

/// Ein eingetragenes Add-on. In der Adresse können Zugangsdaten stecken, deshalb gehört das nur in den Schlüsselbund und nie in Protokolle.
public struct InstalledAddon: Codable, Hashable, Identifiable, Sendable {
    public let url: String
    public let json: Data
    public var isOn = true
    public var onHome = true
    public let manifest: AddonManifest
    public var id: String { url }

    enum CodingKeys: String, CodingKey { case url, json, isOn, onHome }

    public init(url: String, json: Data) throws {
        (self.url, self.json) = (url, json)
        manifest = try AddonManifest(Loose(json: json))
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        try self.init(url: values.decode(String.self, forKey: .url), json: values.decode(Data.self, forKey: .json))
        isOn = try values.decodeIfPresent(Bool.self, forKey: .isOn) ?? true
        onHome = try values.decodeIfPresent(Bool.self, forKey: .onHome) ?? true
    }

    /// Nur der Rechner, nie die ganze Adresse.
    public var host: String { URL(string: url)?.host ?? "" }
    /// Seite zum Einstellen.
    public var configureURL: URL? { URL(string: url.dropLast("manifest.json".count) + "configure") }
    var base: String { String(url.dropLast("/manifest.json".count)) }
}

/// Was die App sich zu einem Titel aus einem Add-on merkt.
public struct AddonMark: Codable, Sendable {
    public var position = 0.0
    public var length = 0.0
    public var isPlayed = false
    public var date = Date.distantPast
    public var isFavorite = false
    public var item: JellyfinItem
}

/// Die Add-ons eines Kontos. Nach außen antworten sie wie ein kleiner Jellyfin-Server: `JellyfinClient` schickt Fragen nach Titeln, deren Kennung mit „addon-“ beginnt, hierher
/// statt ins Netz. Deshalb laufen sie durch dieselben Seiten und denselben Player wie alles andere.
public final class AddonLibrary: @unchecked Sendable {
    static let itemPrefix = "addon-"
    static let filePrefix = "addonfile-"

    public static func owns(_ id: String?) -> Bool { id?.hasPrefix(itemPrefix) == true }
    /// Kennung einer Quelle aus einem Add-on.
    public static func ownsFile(_ id: String?) -> Bool { id?.hasPrefix(filePrefix) == true }

    private let session: URLSession
    let engine: PluginEngine?
    private let lock = NSLock()

    private func locked<Value>(_ work: () -> Value) -> Value {
        lock.lock()
        defer { lock.unlock() }
        return work()
    }

    private var _installed: [InstalledAddon] = [], _repos: [PluginRepo] = [], _languages = ["DE", "EN"], _marks: [String: AddonMark] = [:], _reports: [String: String] = [:]
    private var _marksChanged: (@Sendable () -> Void)?
    /// Eingetragen, in der Reihenfolge des Nutzers.
    public var installed: [InstalledAddon] { get { locked { _installed } } set { locked { _installed = newValue } } }
    public var repos: [PluginRepo] { get { locked { _repos } } set { locked { _repos = newValue } } }
    /// Sprachen für Untertitel, die wichtigste zuerst.
    public var languages: [String] { get { locked { _languages } } set { locked { _languages = newValue } } }
    public var marks: [String: AddonMark] { get { locked { _marks } } set { locked { _marks = newValue } } }
    /// Was ein Plugin zuletzt gemeldet hat, je Adresse des Skripts.
    public internal(set) var reports: [String: String] { get { locked { _reports } } set { locked { _reports = newValue } } }
    /// Stelle, gesehen oder gemerkt hat sich geändert. Kommt von irgendeinem Thread.
    public var marksChanged: (@Sendable () -> Void)? { get { locked { _marksChanged } } set { locked { _marksChanged = newValue } } }
    /// So viele Titel merkt sich das Gerät höchstens. Ein Apple TV hat dafür nur wenig Platz.
    public let most: Int

    public init(session: URLSession? = nil, engine: PluginEngine? = nil, most: Int = 2000) {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 25
        self.session = session ?? URLSession(configuration: configuration)
        self.engine = engine
        self.most = most
    }

    private var active: [InstalledAddon] { installed.filter(\.isOn) }
    private var hasPlugins: Bool { engine != nil && repos.contains { $0.plugins.contains(where: \.isOn) } }
    public var hasSources: Bool { active.contains { $0.manifest.has("stream") } || hasPlugins }

    // MARK: - Adressen

    /// Macht aus einer Eingabe die Adresse der Beschreibung. Auch „stremio://…“, Seiten bei GitHub und die Seite zum Einstellen gehen.
    public static func locate(_ input: String) throws -> String {
        var text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.lowercased().hasPrefix("stremio://") { text = "https://" + text.dropFirst("stremio://".count) }
        if !text.contains("://") { text = "https://" + text }
        text = String(text.prefix { $0 != "?" && $0 != "#" })
        while text.hasSuffix("/") { text.removeLast() }
        text = unwrapped(text)
        if text.lowercased().hasSuffix("/configure") { text.removeLast("/configure".count) }
        if !text.lowercased().hasSuffix("/manifest.json") { text += "/manifest.json" }
        guard !text.contains(" "), let url = URL(string: text), let host = url.host, !host.isEmpty, let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme) else {
            throw AddonError("Das ist keine gültige Adresse.")
        }
        // Im Heimnetz gibt es selten ein Zertifikat. Draußen könnte sonst jemand mitlesen, was in der Adresse steht.
        guard scheme == "https" || isNear(host) else { throw AddonError("Die Adresse muss mit https:// beginnen.") }
        return text
    }

    /// „github.com/name/verzeichnis“ meint die Datei darin.
    private static func unwrapped(_ text: String) -> String {
        let parts = text.components(separatedBy: "/")
        guard parts.count >= 5, parts[0] == "https:", ["github.com", "www.github.com"].contains(parts[2]) else { return text }
        let name = parts[4].hasSuffix(".git") ? String(parts[4].dropLast(4)) : parts[4]
        var rest = Array(parts.dropFirst(5))
        if let first = rest.first {
            guard ["blob", "tree", "raw"].contains(first) else { return text }
            rest.removeFirst()
            if rest.starts(with: ["refs", "heads"]) { rest.removeFirst(2) }
        }
        return (["https://raw.githubusercontent.com", parts[3], name] + (rest.isEmpty ? ["HEAD"] : rest)).joined(separator: "/")
    }

    /// Ob das eine Adresse im Heimnetz ist, auch über Tailscale (100.64 bis 100.127).
    static func isNear(_ name: String) -> Bool {
        let host = name.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
        if host == "localhost" || host == "::1" || host.hasSuffix(".local") { return true }
        let parts = host.split(separator: ".", omittingEmptySubsequences: false).map { Int($0) ?? -1 }
        guard parts.count == 4, parts.allSatisfy({ 0 ... 255 ~= $0 }) else { return false }
        return parts[0] == 10 || parts[0] == 127 || (parts[0] == 172 && 16 ... 31 ~= parts[1]) || (parts[0] == 192 && parts[1] == 168) || (parts[0] == 100 && 64 ... 127 ~= parts[1])
    }

    public enum Found: Sendable { case addon(InstalledAddon), plugins(PluginRepo) }

    /// Holt ein Add-on oder ein Verzeichnis mit Plugins. Was es ist, sagt die Antwort.
    public func look(for input: String) async throws -> Found {
        let url = try Self.locate(input), data = try await load(url, timeout: 15)
        if let repo = try PluginRepo(url: url, json: Loose(json: data)) { return .plugins(repos.first { $0.url == url }.map(repo.keeping) ?? repo) }
        let addon = try InstalledAddon(url: url, json: data)
        if addon.manifest.mustConfigure { throw AddonError("„\(addon.manifest.name)“ musst du erst auf seiner Seite einstellen. Danach bekommst du dort eine neue Adresse.") }
        return .addon(addon)
    }

    // MARK: - Listen

    /// Listen für die Startseite.
    public var rows: [(addon: InstalledAddon, list: AddonCatalog)] { active.filter(\.onHome).flatMap { addon in addon.manifest.catalogs.filter(\.isOpen).map { (addon, $0) } } }

    /// - Parameter skip: So viele Titel sind schon da.
    public func titles(_ addon: InstalledAddon, _ list: AddonCatalog, search: String? = nil, skip: Int = 0) async throws -> [JellyfinItem] {
        if skip > 0, !list.takes.contains("skip") { return [] }
        let extra = [search.map { "search=\(Self.encoded($0))" }, skip == 0 ? nil : "skip=\(skip)"].compactMap { $0 }.joined(separator: "&")
        let answer = try await ask(addon, "catalog", list.type, list.id, extra, minutes: 10)
        var seen: Set<String> = [], found: [JellyfinItem] = []
        for meta in answer.each("metas") where meta.text("id") != nil && meta.text("name") != nil {
            guard let item = describe(meta, type: meta.text("type") ?? list.type), seen.insert(item.id).inserted else { continue }
            locked { previews[item.id] = item }
            found.append(marked(item))
        }
        return found
    }

    /// Fragt alle Add-ons, die suchen können, und mischt ihre Treffer.
    public func search(_ term: String) async -> [JellyfinItem] {
        let lists = active.flatMap { addon in addon.manifest.catalogs.filter { $0.takes.contains("search") && $0.needs.allSatisfy { $0 == "search" } }.map { (addon, $0) } }.prefix(24)
        let answers = await Self.all(Array(lists)) { addon, list in (try? await self.titles(addon, list, search: term)) ?? [] }
        var seen: Set<String> = [], found: [JellyfinItem] = []
        for place in 0 ..< 20 { for answer in answers where place < answer.count && seen.insert(answer[place].id).inserted { found.append(answer[place]) } }
        return Array(found.prefix(60))
    }

    /// Fragt alles zugleich, die Reihenfolge bleibt.
    static func all<Entry: Sendable, Value: Sendable>(_ entries: [Entry], _ work: @escaping @Sendable (Entry) async -> Value) async -> [Value] {
        await withTaskGroup(of: (Int, Value).self) { group in
            for (place, entry) in entries.enumerated() { group.addTask { (place, await work(entry)) } }
            var found: [Int: Value] = [:]
            for await (place, value) in group { found[place] = value }
            return found.sorted { $0.key < $1.key }.map(\.value)
        }
    }

    /// Angefangenes, und nach einer gesehenen Folge die nächste.
    public func started() async -> [JellyfinItem] {
        var seen: Set<String> = []
        let latest = marks.values.filter { $0.isPlayed || $0.position > 0 }.sorted { $0.date > $1.date }.filter { seen.insert($0.item.seriesId ?? $0.item.id).inserted }
            .filter { !$0.isPlayed || $0.item.seriesId != nil }.prefix(20)
        return await Self.all(Array(latest)) { mark -> JellyfinItem? in
            guard mark.isPlayed else { return self.marked(mark.item) }
            guard let key = Key(mark.item.id), let all = try? await self.episodes(of: key), let place = all.firstIndex(where: { $0.id == mark.item.id }) else { return nil }
            return all[(place + 1)...].first { $0.userData?.played != true }
        }.compactMap { $0 }
    }

    public var favorites: [JellyfinItem] { marks.values.filter(\.isFavorite).sorted { $0.date > $1.date }.map { marked($0.item) } }

    // MARK: - Kennungen

    /// Alles, was ein Add-on braucht, um einen Titel wiederzufinden. Steckt in der Kennung selbst, damit sie nach einem Neustart noch gilt.
    private struct Key: Sendable {
        let type: String
        let meta: String
        var video: String?
        var season: Int?

        init(type: String, meta: String, video: String? = nil, season: Int? = nil) { (self.type, self.meta, self.video, self.season) = (type, meta, video, season) }

        init?(_ id: String?) {
            guard let id, AddonLibrary.owns(id) else { return nil }
            var text = id.dropFirst(AddonLibrary.itemPrefix.count).replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
            while text.count % 4 != 0 { text += "=" }
            guard let data = Data(base64Encoded: text), let parts = String(data: data, encoding: .utf8)?.components(separatedBy: "\n"), parts.count == 4 else { return nil }
            self.init(type: parts[0], meta: parts[1], video: parts[2].isEmpty ? nil : parts[2], season: Int(parts[3]))
        }

        var title: Key { Key(type: type, meta: meta) }
        func inSeason(_ season: Int) -> Key { Key(type: type, meta: meta, season: season) }
        var id: String {
            let data = Data([type, meta, video ?? "", season.map(String.init) ?? ""].joined(separator: "\n").utf8)
            return AddonLibrary.itemPrefix + data.base64EncodedString().replacingOccurrences(of: "=", with: "").replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_")
        }
    }

    // MARK: - Angaben zu Titeln

    private var previews: [String: JellyfinItem] = [:]

    private static func matches(_ text: String?, _ pattern: String) -> Bool { text?.range(of: "^(?:\(pattern))$", options: .regularExpression) != nil }

    /// „136 min“, „2h 16min“ oder „2 Std. 16 Min.“ in Sekunden.
    static func length(_ text: String?) -> Double? {
        guard let text else { return nil }
        var rest = Substring(text), total = 0
        if let hours = text.range(of: "\\d{1,3}\\s*(?:h|std)", options: [.regularExpression, .caseInsensitive]) {
            total = (Int(text[hours].prefix { $0.isNumber }) ?? 0) * 60
            rest = text[hours.upperBound...]
        }
        if let minutes = rest.range(of: "\\d+", options: .regularExpression), rest[minutes].count < 5 { total += Int(rest[minutes]) ?? 0 }
        return total > 0 ? Double(total * 60) : nil
    }

    private static func item(_ fields: [String: Any?]) -> JellyfinItem? {
        guard let data = try? JSONSerialization.data(withJSONObject: fields.compactMapValues { $0 }) else { return nil }
        return try? JellyfinJSON.decoder().decode(JellyfinItem.self, from: data)
    }

    private func describe(_ meta: Loose, type: String, id: String? = nil) -> JellyfinItem? {
        guard let own = meta.text("id") else { return nil }
        let videos = meta["videos"].list
        let kind = switch type {
        case "movie": "Movie"
        case "series": "Series"
        case "anime", "channel": videos?.isEmpty == true ? "Movie" : "Series"
        case "tv": "Video"
        default: (videos?.count ?? 0) > 1 ? "Series" : "Movie"
        }
        var numbers: [String: String] = [:], pictures: [String: String] = [:]
        for number in [meta.text("imdb_id"), own] where numbers["Imdb"] == nil && Self.matches(number, "tt\\d+") { numbers["Imdb"] = number }
        numbers["Tmdb"] = tmdb(own, meta)
        if let poster = meta.web("poster") {
            pictures["Primary"] = poster
            if meta.text("posterShape") == "landscape" { pictures["Thumb"] = poster }
        }
        let released = meta.text("releaseInfo") ?? meta.text("year") ?? meta.text("released") ?? ""
        let trailer = meta.each("trailers").compactMap { $0.text("source") }.first { Self.matches($0, "[A-Za-z0-9_-]{6,20}") }
        return Self.item([
            "Id": id ?? Key(type: type, meta: own).id, "Name": meta.text("name"), "Type": kind, "Overview": meta.text("description"), "Genres": meta.texts("genres") ?? meta.texts("genre"),
            "Tags": type == "anime" || own.hasPrefix("kitsu:") ? ["Anime"] : nil, "ProductionYear": released.range(of: "\\d{4}", options: .regularExpression).flatMap { Int(released[$0]) },
            "CommunityRating": meta.text("imdbRating").flatMap(Double.init).flatMap { $0 > 0 ? $0 : nil }, "RunTimeTicks": Self.length(meta.text("runtime")).map { Ticks.from(seconds: $0) },
            "ImageTags": pictures, "BackdropImageTags": meta.web("background").map { [$0] }, "ProviderIds": numbers, "RemoteTrailers": trailer.map { [["Url": "https://www.youtube.com/watch?v=\($0)"]] },
        ])
    }

    /// Die ausführliche Beschreibung vom ersten Add-on, das den Titel kennt.
    private func meta(_ key: Key) async throws -> Loose {
        var failure: AddonError?
        for addon in active where addon.manifest.serves("meta", type: key.type, id: key.meta) {
            do {
                let meta = try await ask(addon, "meta", key.type, key.meta, "", minutes: 30)["meta"]
                if meta.text("id") != nil, meta.text("name") != nil { return meta }
            } catch let error as AddonError { failure = error }
        }
        if let failure, known(key) == nil { throw failure }
        return Loose(nil)
    }

    private func known(_ key: Key) -> JellyfinItem? { locked { previews[key.id] ?? _marks[key.id]?.item } }

    private func whole(_ key: Key) async throws -> JellyfinItem {
        if key.video != nil {
            if let episode = try await episodes(of: key).first(where: { $0.id == key.id }) ?? marks[key.id]?.item { return episode }
            throw JellyfinError.http(404)
        }
        let title = key.title, meta = try await meta(title)
        // Die Kennung bleibt, wie sie in der Liste stand, auch wenn das Add-on sie in der Beschreibung anders schreibt.
        if let item = describe(meta, type: key.type, id: title.id) ?? known(title) { return marked(item) }
        throw AddonError("Keines deiner Add-ons kennt diesen Titel noch.")
    }

    /// Alle schon erschienenen Folgen, der Reihe nach. Extras stehen am Ende.
    private func episodes(of key: Key) async throws -> [JellyfinItem] {
        let title = key.title, meta = try await meta(title)
        guard let series = describe(meta, type: key.type) else { return [] }
        let today = String(ISO8601DateFormatter().string(from: Date()).prefix(10)), backdrop = series.backdropImageTags
        var found: [JellyfinItem] = []
        for (place, video) in meta.each("videos").enumerated() {
            let released = video.text("released") ?? ""
            guard let id = video.text("id"), released.count < 10 || released.prefix(10) <= today else { continue }
            let season = video.number("season") ?? 1, number = video.number("episode") ?? video.number("number") ?? place + 1
            let item = Self.item([
                "Id": Key(type: key.type, meta: key.meta, video: id).id, "Type": "Episode", "Name": video.text("name") ?? video.text("title") ?? "Folge \(number)", "IndexNumber": number, "ParentIndexNumber": season,
                "Overview": video.text("overview") ?? video.text("description"), "SeriesId": title.id, "SeriesName": series.name, "SeasonId": title.inSeason(season).id,
                "RunTimeTicks": Self.length(video.text("runtime")).map { Ticks.from(seconds: $0) } ?? series.runTimeTicks, "ImageTags": video.web("thumbnail").map { ["Primary": $0] },
                "SeriesPrimaryImageTag": series.imageTag("Primary"), "ParentBackdropItemId": backdrop == nil ? nil : title.id, "ParentBackdropImageTags": backdrop, "ProductionYear": Int(released.prefix(4)), "Tags": series.tags,
            ])
            if let item { found.append(marked(item)) }
        }
        func rank(_ entry: (offset: Int, element: JellyfinItem)) -> (Int, Int, Int) {
            (entry.element.parentIndexNumber == 0 ? Int.max : entry.element.parentIndexNumber ?? 1, entry.element.indexNumber ?? 0, entry.offset)
        }
        return found.enumerated().sorted { rank($0) < rank($1) }.map(\.element)
    }

    private func seasons(of key: Key, _ episodes: [JellyfinItem]) -> [JellyfinItem] {
        var seen: Set<Int> = []
        return episodes.compactMap { episode in
            guard let season = episode.parentIndexNumber, seen.insert(season).inserted else { return nil }
            return Self.item(["Id": key.inSeason(season).id, "Type": "Season", "Name": season == 0 ? "Extras" : "Staffel \(season)", "IndexNumber": season, "SeriesId": key.title.id, "SeriesName": episode.seriesName])
        }
    }

    // MARK: - Gesehen und gemerkt

    private func marked(_ item: JellyfinItem) -> JellyfinItem {
        var item = item, state = JellyfinItem.UserData()
        (state.playbackPositionTicks, state.played, state.isFavorite) = (0, false, false)
        if let mark = marks[item.id] {
            (state.playbackPositionTicks, state.played, state.isFavorite) = (Ticks.from(seconds: mark.position), mark.isPlayed, mark.isFavorite)
            if mark.position > 0, mark.length > 0 { state.playedPercentage = mark.position / mark.length * 100 }
            state.lastPlayedDate = ISO8601DateFormatter().string(from: mark.date)
        }
        item.userData = state
        return item
    }

    private var lengths: [String: Double] = [:]

    /// Wie lang der Film wirklich ist. Das weiß erst der Player, und nur so steht fest, ab wann er als gesehen gilt.
    public func measured(_ itemId: String, seconds: Double) {
        if Self.owns(itemId), seconds > 0 { locked { lengths[itemId] = seconds } }
    }

    private func change(_ id: String, _ change: (inout AddonMark) -> Void) async throws {
        var known = marks[id]
        if known == nil {
            guard let key = Key(id) else { throw JellyfinError.http(404) }
            var item = try await whole(key)
            item.userData = nil
            known = AddonMark(item: item)
        }
        guard let known else { return }
        locked {
            var next = _marks[id] ?? known
            change(&next)
            next.date = Date()
            _marks[id] = next.position == 0 && !next.isPlayed && !next.isFavorite ? nil : next
            // Ganz Altes fällt weg. Gemerktes bleibt.
            if _marks.count > most { for old in _marks.filter({ !$0.value.isFavorite }).sorted(by: { $0.value.date > $1.value.date }).dropFirst(most * 9 / 10) { _marks[old.key] = nil } }
        }
        marksChanged?()
    }

    private func watched(_ id: String, _ position: Double) async throws {
        let length = locked { lengths[id] } ?? 0
        if length > 0, position / length > 0.92 {
            try await change(id) { ($0.position, $0.length, $0.isPlayed) = (0, length, true) }
        } else if position >= 30 {
            // Nur kurz hineingeschaut zählt nicht.
            try await change(id) { ($0.position, $0.length, $0.isPlayed) = (position, length, false) }
        }
    }

    private func played(_ key: Key, _ isPlayed: Bool) async throws {
        let all = key.video == nil ? try await episodes(of: key).filter { key.season == nil || $0.parentIndexNumber == key.season }.map(\.id) : []
        for id in all.isEmpty ? [key.id] : all { try await change(id) { ($0.position, $0.isPlayed) = (0, isPlayed) } }
    }

    // MARK: - Quellen

    /// Welche Quellen zusammen gefunden wurden, je Kennung. So gilt eine Auswahl auch bei Titeln aus Jellyfin.
    private var files: [String: [JellyfinMediaSource]] = [:]

    /// Fragt alle Add-ons und Plugins zugleich. Wer zu lange braucht, fehlt.
    private func sources(_ type: String, _ video: String, length: Double?, included: Loose, plugins: @escaping @Sendable () async -> PluginAsk?) async throws -> [JellyfinMediaSource] {
        let asked = active.filter { $0.manifest.serves("stream", type: type, id: video) }, hasPlugins = hasPlugins
        async let texts = subtitles(type, video)
        async let plugged: [(name: String, streams: [Loose])] = { if hasPlugins, let wanted = await plugins() { await self.askPlugins(wanted) } else { [] } }()
        let answers = await Self.all(asked) { addon -> (name: String, streams: [Loose]?) in
            (addon.manifest.name, try? await self.ask(addon, "stream", type, video, "", minutes: 5).each("streams"))
        }
        try Task.checkCancellation()
        let extra = await plugged
        var found: [[String: Any]] = [], torrents = 0
        for (name, streams) in answers.map({ ($0.name, $0.streams ?? []) }) + [("Direkt", included.each("streams"))] + extra.map({ ($0.name, $0.streams) }) {
            for stream in streams {
                if let url = stream.web("url") { found.append(Self.file(stream, url, name, place: "\(video)\n\(found.count)", length)) } else if stream.text("infoHash") != nil { torrents += 1 }
            }
        }
        guard !found.isEmpty else {
            throw JellyfinError.notPlayable(
                torrents > 0 ? "deine Add-ons liefern dafür nur Torrents, Pluuu braucht direkte Links" : asked.isEmpty && extra.isEmpty ? "du hast dafür kein Add-on mit Quellen"
                    : !asked.isEmpty && answers.allSatisfy { $0.streams == nil } ? "deine Add-ons antworten nicht" : "deine Add-ons haben dafür keine Quelle"
            )
        }
        let more = await texts
        for place in found.indices { found[place]["MediaStreams"] = (found[place]["MediaStreams"] as? [[String: Any]] ?? []) + more }
        let sources = try JellyfinJSON.decoder().decode([JellyfinMediaSource].self, from: JSONSerialization.data(withJSONObject: found))
        locked {
            if files.count > 4000 { files = [:] }
            for source in sources { if let id = source.id { files[id] = sources } }
        }
        return sources
    }

    /// Kurze Kennung aus einem langen Text (FNV, zweimal mit verschiedenem Anfang).
    private static func short(_ text: String) -> String {
        [UInt64(0xCBF2_9CE4_8422_2325), 0x9E37_79B9_7F4A_7C15].map { start in
            String(text.utf8.reduce(start) { ($0 ^ UInt64($1)) &* 0x100_0000_01B3 }, radix: 16)
        }.joined()
    }

    private static func file(_ stream: Loose, _ url: String, _ addon: String, place: String, _ length: Double?) -> [String: Any] {
        let hints = stream["behaviorHints"]
        func lines(_ text: String?) -> [String] { (text ?? "").components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty } }
        // Der Name ist oft auf mehrere kurze Zeilen verteilt, etwa „Anbieter“ und „4K“.
        let title = lines(stream.text("name")).joined(separator: " ")
        var name = [title.isEmpty ? addon : title]
        for line in lines(stream.text("title")) + lines(stream.text("description")) where !name.dropFirst().contains(line) { name.append(line) }
        for extra in [hints.text("filename"), addon].compactMap({ $0 }) where !name.contains(where: { $0.localizedCaseInsensitiveContains(extra) }) { name.append(extra) }
        var headers: [String: String] = [:]
        for (header, value) in hints["proxyHeaders"]["request"].value as? [String: Any] ?? [:] {
            // Ein Zeilenumbruch könnte weitere Kopfzeilen einschmuggeln.
            guard matches(header, "[A-Za-z0-9-]+"), let value = Loose(value).text, value.rangeOfCharacter(from: .controlCharacters) == nil else { continue }
            headers[header] = value
        }
        var found: [String: Any] = [
            "Id": filePrefix + short("\(url)\n\(place)"), "Name": name.joined(separator: "\n"), "Path": url, "Protocol": "Http", "IsRemote": true, "SupportsDirectPlay": true, "SupportsTranscoding": false,
            "RequiredHttpHeaders": headers, "MediaStreams": texts(stream.each("subtitles"), limit: 10),
        ]
        found["Size"] = hints.text("videoSize").flatMap(Int64.init)
        found["RunTimeTicks"] = length.map { Ticks.from(seconds: $0) }
        return found
    }

    private static func texts(_ entries: [Loose], limit: Int) -> [[String: Any]] {
        entries.filter { $0.web("url") != nil }.prefix(limit).map { entry in
            let url = entry.web("url")!, format = (url.prefix { $0 != "?" } as Substring).split(separator: ".").last.map { $0.lowercased() } ?? ""
            var found: [String: Any] = ["Type": "Subtitle", "IsExternal": true, "DeliveryUrl": url, "Codec": ["vtt", "ass", "ssa"].contains(format) ? format : "srt", "Title": "Add-on"]
            found["Language"] = entry.text("lang")
            return found
        }
    }

    /// Untertitel aus Add-ons. Sie nennen oft hundert, die App nimmt je Sprache die ersten zwei. Auf sie wartet der Film nicht lange.
    private func subtitles(_ type: String, _ video: String) async -> [[String: Any]] {
        let all = await Self.all(active.filter { $0.manifest.serves("subtitles", type: type, id: video) }) { addon in
            (try? await self.ask(addon, "subtitles", type, video, "", minutes: 30, timeout: 5).each("subtitles")) ?? []
        }.flatMap { $0 }
        var seen: Set<String> = []
        return languages.filter { seen.insert($0).inserted }.prefix(3).flatMap { language in Self.texts(all.filter { $0.text("lang").flatMap(VersionInfo.languageCode) == language }, limit: 2) }
    }

    /// Quellen aus Add-ons zu einem Titel aus Jellyfin, erkannt an seiner Nummer bei IMDb.
    /// - Parameter series: Bei einer Folge ihre Serie.
    public func sources(for item: JellyfinItem, series: JellyfinItem? = nil) async throws -> [JellyfinMediaSource] {
        @Sendable func number(_ item: JellyfinItem?, _ database: String) -> String? { (item?.providerIds ?? [:]).first { $0.key.lowercased() == database }?.value.flatMap { $0.isEmpty ? nil : $0 } }
        // Plugins suchen nach der Nummer bei TMDB. Kennt Jellyfin sie nicht, hilft vielleicht ein Add-on.
        @Sendable func tmdb(_ item: JellyfinItem?, _ type: String, _ id: String) async -> String? {
            if let known = number(item, "tmdb") { return known }
            return try? await self.meta(Key(type: type, meta: id)).text("moviedb_id")
        }
        if item.kind == .movie, let id = number(item, "imdb"), Self.matches(id, "tt\\d+") {
            return try await sources("movie", id, length: item.runtimeSeconds, included: Loose(nil)) { await tmdb(item, "movie", id).map { PluginAsk(tmdb: $0, isMovie: true) } }
        }
        if item.kind == .episode, let season = item.parentIndexNumber, let episode = item.indexNumber, let id = number(series, "imdb"), Self.matches(id, "tt\\d+") {
            return try await sources("series", "\(id):\(season):\(episode)", length: item.runtimeSeconds, included: Loose(nil)) {
                await tmdb(series, "series", id).map { PluginAsk(tmdb: $0, isMovie: false, season: season, episode: episode) }
            }
        }
        throw JellyfinError.notPlayable("Jellyfin kennt zu diesem Titel keine Nummer bei IMDb")
    }

    private func tmdb(_ id: String, _ meta: Loose) -> String? {
        let number = id.hasPrefix("tmdb:") ? id.components(separatedBy: ":").last : meta.text("moviedb_id")
        return Self.matches(number, "\\d+") ? number : nil
    }

    private func sources(_ key: Key) async throws -> [JellyfinMediaSource] {
        if let video = key.video {
            let series = try await meta(key.title), entry = series.each("videos").first { $0.text("id") == video } ?? Loose(nil)
            var ask: PluginAsk?
            if let show = tmdb(key.meta, series), let season = entry.number("season"), let number = entry.number("episode") ?? entry.number("number") { ask = PluginAsk(tmdb: show, isMovie: false, season: season, episode: number) }
            return try await sources(key.type, video, length: nil, included: entry) { [ask] in ask }
        }
        let meta = try await meta(key)
        // Manche Filme haben eine eigene Kennung für die Quellen.
        let id = meta["behaviorHints"].text("defaultVideoId") ?? key.meta
        let ask = key.type == "movie" ? tmdb(key.meta, meta).map { PluginAsk(tmdb: $0, isMovie: true) } : nil
        return try await sources(key.type, id, length: Self.length(meta.text("runtime")), included: meta.each("videos").first { $0.text("id") == id } ?? meta) { ask }
    }

    // MARK: - Antworten wie von Jellyfin

    private struct Page: Encodable { let items: [JellyfinItem] }
    private struct Sources: Encodable {
        let mediaSources: [JellyfinMediaSource]
        let playSessionId = "addon"
    }

    private func answer(_ value: some Encodable) throws -> Data { try JellyfinJSON.encoder().encode(value) }

    /// Beantwortet eine Anfrage, die zu einem Add-on gehört.
    /// - Returns: nil: Sie gehört dem Server.
    public func respond(_ method: String, _ path: String, query: [URLQueryItem], body: Data?) async throws -> Data? {
        func asked(_ name: String) -> String? { query.first { $0.name == name }?.value }
        let parts = path.split(separator: "/").map(String.init), isPlayback = path.hasSuffix("/PlaybackInfo")
        var id = parts.first(where: Self.owns) ?? ["seriesId", "parentId", "ids"].lazy.compactMap { asked($0) }.first(where: Self.owns)
        var sent = Loose(nil)
        if let body, isPlayback || path.hasPrefix("/Sessions/Playing") {
            sent = (try? Loose(json: body)) ?? sent
            if id == nil, let wanted = sent.text("ItemId"), Self.owns(wanted) { id = wanted }
            if isPlayback, let file = sent.text("MediaSourceId"), Self.ownsFile(file) {
                if let known = locked({ files[file] }) { return try answer(Sources(mediaSources: known)) }
                // Die Auswahl stammt von vor dem Neustart. Dann zählt der Titel.
                if id == nil { throw JellyfinError.notPlayable("diese Quelle ist abgelaufen") }
            }
        }
        guard let key = Key(id) else { return nil }
        let nothing = Data("{}".utf8)
        switch (parts.first ?? "", parts.count, parts.count > 2 ? parts[2] : "") {
        case ("Items", 3, "PlaybackInfo"): return try await answer(Sources(mediaSources: sources(key)))
        case ("Items", 3, "Ancestors"), ("Items", 3, "SpecialFeatures"), ("Items", 3, "LocalTrailers"): return Data("[]".utf8)
        case ("Items", 2, _): return try await answer(whole(key))
        case ("Items", 1, _):
            guard let ids = asked("ids") else { return try await answer(Page(items: episodes(of: key))) }
            var found: [JellyfinItem] = []
            for key in ids.split(separator: ",").compactMap({ Key(String($0)) }) { found.append(try await whole(key)) }
            return try answer(Page(items: found))
        case ("Shows", 3, "Seasons"): return try await answer(Page(items: seasons(of: key, episodes(of: key))))
        case ("Shows", 3, "Episodes"):
            var all = try await episodes(of: key)
            if let season = Key(asked("seasonId"))?.season ?? asked("season").flatMap(Int.init) { all = all.filter { $0.parentIndexNumber == season } }
            if let start = asked("startItemId") { all = Array(all.drop { $0.id != start }) }
            return try answer(Page(items: Array(all.prefix(asked("limit").flatMap(Int.init) ?? .max))))
        case ("Shows", _, _) where path == "/Shows/NextUp":
            let all = try await episodes(of: key)
            let next = all.first { $0.resumeSeconds > 0 } ?? all.dropFirst((all.lastIndex { $0.userData?.played == true } ?? -1) + 1).first
            return try answer(Page(items: [next].compactMap { $0 }))
        case ("Sessions", _, _):
            if ["Progress", "Stopped"].contains(parts.last) { try await watched(key.id, Ticks.seconds(sent.text("PositionTicks").flatMap(Int64.init) ?? 0)) }
            return nothing
        case ("UserPlayedItems", _, _):
            try await played(key, method == "POST")
            return nothing
        case ("UserFavoriteItems", _, _):
            try await change(key.id) { $0.isFavorite = method == "POST" }
            return nothing
        default: return method == "GET" ? try answer(Page(items: [])) : nothing
        }
    }

    // MARK: - Anfragen

    private var answers: [String: (until: Date, value: Loose)] = [:]

    static func encoded(_ text: String) -> String {
        text.addingPercentEncoding(withAllowedCharacters: CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")) ?? ""
    }

    /// - Parameter minutes: So lange gilt die Antwort auch ohne neue Frage.
    private func ask(_ addon: InstalledAddon, _ resource: String, _ type: String, _ id: String, _ extra: String, minutes: Double, timeout: TimeInterval = 20) async throws -> Loose {
        let url = "\(addon.base)/\(resource)/\(Self.encoded(type))/\(Self.encoded(id))\(extra.isEmpty ? "" : "/" + extra).json"
        if let known = locked({ answers[url] }), known.until > Date() { return known.value }
        let answer = try await Loose(json: load(url, timeout: timeout))
        locked {
            if answers.count > 300 { answers = [:] }
            answers[url] = (Date().addingTimeInterval(minutes * 60), answer)
        }
        return answer
    }

    /// Das Token von Jellyfin geht hier nie mit.
    func load(_ address: String, timeout: TimeInterval) async throws -> Data {
        guard let url = URL(string: address) else { throw AddonError("Das ist keine gültige Adresse.") }
        var request = URLRequest(url: url)
        request.timeoutInterval = timeout
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.setValue("PluuuPlayer", forHTTPHeaderField: "User-Agent")
        let data: Data, response: URLResponse
        do { (data, response) = try await session.data(for: request) } catch {
            if error is CancellationError || (error as? URLError)?.code == .cancelled { throw CancellationError() }
            throw AddonError((error as? URLError)?.code == .timedOut ? "Das Add-on antwortet nicht." : "Keine Verbindung zum Add-on.")
        }
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard 200 ..< 300 ~= status else { throw AddonError("Das Add-on meldet einen Fehler (HTTP \(status)).") }
        return data
    }

    var scripts: [String: String] = [:]
    func script(_ file: String) async throws -> String {
        if let known = locked({ scripts[file] }) { return known }
        let code = String(decoding: try await load(file, timeout: 15), as: UTF8.self)
        locked { scripts[file] = code }
        return code
    }

    /// Für Beispielinhalte: Dieses Skript muss niemand laden.
    public func remember(_ script: String, for file: String) { locked { scripts[file] = script } }

    func report(_ text: String, for file: String) { locked { _reports[file] = text } }
}
