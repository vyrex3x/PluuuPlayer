import Foundation

/// Ein Plugin im Format von Nuvio: ein kleines Skript, das zu einem Titel Links sucht.
public struct Plugin: Codable, Hashable, Identifiable, Sendable {
    public let id: String
    public let name: String
    public let about: String?
    public let version: String?
    /// Ganze Adresse des Skripts.
    public let file: String
    public let types: [String]
    public let languages: [String]
    public var isOn: Bool
}

/// Ein Verzeichnis mit Plugins, so wie jemand es bei GitHub oder anderswo anbietet.
public struct PluginRepo: Codable, Hashable, Identifiable, Sendable {
    public let url: String
    public let name: String
    public let version: String?
    public var plugins: [Plugin]
    public var id: String { url }
    public var host: String { URL(string: url)?.host ?? "" }

    /// nil: Das ist gar kein Verzeichnis für Plugins.
    init?(url: String, json: Loose) {
        var seen: Set<String> = []
        let found = (json.list.map { $0.map(Loose.init).filter(\.isObject) } ?? json.each("scrapers")).compactMap { entry -> Plugin? in
            // Skripte kommen nur über eine verschlüsselte Verbindung, sonst könnte sie jemand unterwegs austauschen.
            guard let id = entry.text("id"), let name = entry.text("filename"), let file = URL(string: name, relativeTo: URL(string: url))?.absoluteURL, let host = file.host,
                  file.scheme == "https" || (file.scheme == "http" && AddonLibrary.isNear(host)), seen.insert(id).inserted else { return nil }
            return Plugin(
                id: id, name: entry.text("name") ?? id, about: entry.text("description"), version: entry.text("version"), file: file.absoluteString, types: entry.texts("supportedTypes") ?? ["movie", "tv"],
                languages: entry.texts("contentLanguage") ?? [], isOn: (entry["enabled"].value == nil || entry.flag("enabled")) && entry.texts("disabledPlatforms")?.contains("ios") != true
            )
        }
        guard !found.isEmpty else { return nil }
        (self.url, name, version, plugins) = (url, json.text("name") ?? URL(string: url)?.host ?? "Plugins", json.text("version"), found)
    }

    /// Neue Angaben, aber die eigene Auswahl bleibt.
    func keeping(_ old: PluginRepo) -> PluginRepo {
        var repo = self
        for place in plugins.indices { if let known = old.plugins.first(where: { $0.id == plugins[place].id }) { repo.plugins[place].isOn = known.isOn } }
        return repo
    }
}

/// Wonach Plugins suchen. Sie kennen Titel nur unter der Nummer bei TMDB.
struct PluginAsk: Sendable {
    let tmdb: String
    let isMovie: Bool
    var season: Int?
    var episode: Int?
}

/// Führt das Skript eines Plugins aus, abgeschottet von Dateien, App und Anmeldung. Es kann nur rechnen und im Netz fragen.
public protocol PluginEngine: Sendable {
    /// - Parameters:
    ///   - ask: Nach welchem Titel gesucht wird, als JSON.
    ///   - mayGoHome: Ob es Adressen im Heimnetz fragen darf. Nur, wenn es selbst von dort kommt.
    /// - Returns: Die Funde als JSON-Liste.
    func run(_ code: String, ask: String, mayGoHome: Bool) async throws -> Data
}

extension AddonLibrary {
    /// Alle Plugins bekommen zusammen so viel Zeit. Was dann noch fehlt, fehlt.
    static let pluginTime = 25.0

    func askPlugins(_ ask: PluginAsk) async -> [(name: String, streams: [Loose])] {
        guard let engine else { return [] }
        let type = ask.isMovie ? "movie" : "tv", end = Date().addingTimeInterval(Self.pluginTime)
        let wanted = repos.flatMap(\.plugins).filter { $0.isOn && $0.types.contains(type) }
        @Sendable func run(_ plugin: Plugin) async -> [Loose] {
            do {
                let code = try await script(plugin.file)
                var question: [String: Any] = ["id": ask.tmdb, "type": type, "plugin": plugin.id]
                (question["season"], question["episode"]) = (ask.season, ask.episode)
                let text = String(decoding: try JSONSerialization.data(withJSONObject: question), as: UTF8.self), isNear = Self.isNear(URL(string: plugin.file)?.host ?? "")
                let data = try await Self.within(end.timeIntervalSinceNow) { try await engine.run(code, ask: text, mayGoHome: isNear) }
                let found = ((try? JSONSerialization.jsonObject(with: data)) as? [Any] ?? []).map(Loose.init).filter(\.isObject).map(Self.stream)
                report(found.count == 1 ? "Zuletzt 1 Quelle" : "Zuletzt \(found.count) Quellen", for: plugin.file)
                return found
            } catch let error as AddonError {
                report("Fehler: \(error.text.prefix(120))", for: plugin.file)
            } catch { report("Hat zu lange gebraucht", for: plugin.file) }
            return []
        }
        // Höchstens fünf zugleich, sonst wird das Gerät zäh.
        return await withTaskGroup(of: (Int, [Loose]).self) { group in
            var next = 0, found: [Int: [Loose]] = [:]
            func start() {
                guard next < wanted.count else { return }
                let place = next
                next += 1
                group.addTask { (place, await run(wanted[place])) }
            }
            for _ in 0 ..< 5 { start() }
            for await (place, streams) in group {
                found[place] = streams
                start()
            }
            return wanted.indices.map { (wanted[$0].name, found[$0] ?? []) }
        }
    }

    static func within<Value: Sendable>(_ seconds: Double, _ work: @escaping @Sendable () async throws -> Value) async throws -> Value {
        guard seconds > 0 else { throw CancellationError() }
        return try await withThrowingTaskGroup(of: Value.self) { group in
            group.addTask(operation: work)
            group.addTask {
                try await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
                throw CancellationError()
            }
            defer { group.cancelAll() }
            guard let first = try await group.next() else { throw CancellationError() }
            return first
        }
    }

    /// Bringt den Fund eines Plugins in die Form eines Add-ons.
    private static func stream(_ found: Loose) -> Loose {
        let quality = found.text("quality"), size = found.text("size")
        var name = found.text("name")
        if let quality, name?.localizedCaseInsensitiveContains(quality) != true { name = [name, quality].compactMap { $0 }.joined(separator: " ") }
        var hints: [String: Any] = ["proxyHeaders": ["request": found["headers"].value as? [String: Any] ?? [:]]]
        hints["videoSize"] = bytes(size).map(String.init)
        var stream: [String: Any] = ["title": [found.text("title") ?? found.text("description"), size].compactMap { $0 }.joined(separator: "\n"), "behaviorHints": hints, "subtitles": found["subtitles"].list ?? []]
        (stream["name"], stream["url"], stream["infoHash"]) = (name, found.text("url"), found.text("infoHash"))
        return Loose(stream)
    }

    /// „2.5 GB“ in Bytes.
    static func bytes(_ text: String?) -> Int64? {
        guard let text, let place = text.range(of: "\\d+(?:[.,]\\d+)?\\s*[KMGT]i?B", options: [.regularExpression, .caseInsensitive]) else { return nil }
        let found = text[place], amount = found.prefix { $0.isNumber || $0 == "." || $0 == "," }.replacingOccurrences(of: ",", with: ".")
        guard let number = Double(amount), let unit = found.dropFirst(amount.count).first(where: { !$0.isWhitespace }), let step = ["K", "M", "G", "T"].firstIndex(of: unit.uppercased()) else { return nil }
        return Int64(number * pow(1000, Double(step + 1)))
    }
}
