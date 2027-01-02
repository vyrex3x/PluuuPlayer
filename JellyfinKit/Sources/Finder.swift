import Foundation

/// Bringt Titel und Eingaben auf dieselbe Form, damit „Naruto: Shippūden“ und „naruto shippuden“ gleich sind.
public enum TitleText {
    public static func words(_ text: String) -> [String] {
        var text = text.precomposedStringWithCompatibilityMapping.lowercased().replacingOccurrences(of: "ß", with: "ss")
        text = text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
        // Apostrophe trennen kein Wort: „Schindler's“ ist dasselbe wie „Schindlers“.
        text.removeAll { "'’‘`´".contains($0) }
        return text.split { !$0.isLetter && !$0.isNumber }.map(String.init)
    }

    public static func plain(_ text: String) -> String { words(text).joined(separator: " ") }
}

/// Eine Eingabe wie „Naruto S2E3“, „Naruto 1x02“, „Naruto Folge 27“ oder „Naruto Staffel 1 Folge 2“, in Titel und Folge zerlegt.
public struct EpisodeTerm: Equatable, Sendable {
    public let title: String
    public let season: Int?
    /// Ohne Staffel ist es die durchgezählte Nummer, wie bei Anime üblich.
    public let number: Int

    public init(title: String, season: Int?, number: Int) { (self.title, self.season, self.number) = (title, season, number) }

    public init?(_ text: String) {
        let text = TitleText.plain(text)
        func match(_ pattern: String) -> [String]? {
            guard let regex = try? NSRegularExpression(pattern: "^\(pattern)$"),
                  let found = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) else { return nil }
            return (1 ..< found.numberOfRanges).map { Range(found.range(at: $0), in: text).map { String(text[$0]) } ?? "" }
        }
        let withSeason = ["(.+?) s0*(\\d{1,2}) ?e0*(\\d{1,4})", "(.+?) 0*(\\d{1,2})x0*(\\d{1,4})", "(.+?) (?:staffel|season) 0*(\\d{1,2}) (?:folge|episode|ep) 0*(\\d{1,4})"]
        for pattern in withSeason {
            if let parts = match(pattern), let season = Int(parts[1]), let number = Int(parts[2]), number > 0 {
                self.init(title: parts[0], season: season, number: number)
                return
            }
        }
        // „Blade Runner 2049“ und „1917“ sind Titel. Eine Zahl allein zählt deshalb nur bis drei Stellen als Folge.
        for pattern in ["(.+?) (?:folge|episode|ep) 0*(\\d{1,4})", "(.+?) 0*(\\d{1,3})"] {
            if let parts = match(pattern), let number = Int(parts[1]), number > 0 {
                self.init(title: parts[0], season: nil, number: number)
                return
            }
        }
        return nil
    }
}

/// Durchgezählte Nummern der Folgen einer Serie, wie sie bei Anime üblich sind.
public enum EpisodeCount {
    /// Kennung der Folge und ihre Nummer. Fehlt vorher eine Folge, ist ab dort nichts mehr sicher, dann bleibt es leer. Geraten wird nicht.
    public static func numbers(_ episodes: [JellyfinItem]) -> [String: Int] {
        let seasons = Dictionary(grouping: episodes.filter { ($0.parentIndexNumber ?? 1) > 0 && ($0.indexNumber ?? 0) > 0 }) { $0.parentIndexNumber ?? 1 }
        var found: [String: Int] = [:], before = 0, expected = 1
        for (season, items) in seasons.sorted(by: { $0.key < $1.key }) {
            guard season == expected else { break }
            let known = Set(items.compactMap(\.indexNumber)).sorted()
            // Manche Server zählen auch in der zweiten Staffel einfach weiter.
            let offset = known.first == before + 1 ? 0 : before
            var complete = 0
            while complete < known.count, known[complete] + offset == before + complete + 1 { complete += 1 }
            for item in items {
                if let number = item.indexNumber, number + offset <= before + complete { found[item.id] = number + offset }
            }
            guard complete == known.count else { break }
            before += complete
            expected += 1
        }
        return found
    }
}

extension JellyfinItem {
    /// Ob es wirklich derselbe Film oder dieselbe Serie ist. Kennungen entscheiden, ohne sie Titel und Jahr. Nur ähnlich reicht nicht.
    public func isSameTitle(as other: JellyfinItem) -> Bool {
        guard kind == other.kind else { return false }
        func ids(_ item: JellyfinItem) -> [String: String] {
            var found: [String: String] = [:]
            for (name, value) in item.providerIds ?? [:] { if let value, !value.isEmpty { found[name.lowercased()] = value.lowercased() } }
            return found.filter { ["imdb", "tmdb", "tvdb", "anidb", "anilist"].contains($0.key) }
        }
        let own = ids(self), their = ids(other), shared = Set(own.keys).intersection(their.keys)
        if !shared.isEmpty { return shared.contains { own[$0] == their[$0] } }
        let names = Set([name, originalTitle].compactMap { $0 }.map(TitleText.plain).filter { !$0.isEmpty })
        let others = Set([other.name, other.originalTitle].compactMap { $0 }.map(TitleText.plain))
        guard !names.isDisjoint(with: others) else { return false }
        // Gleichnamige Filme gibt es viele, dort muss das Jahr stimmen.
        if let year = productionYear, let their = other.productionYear { return abs(year - their) <= (kind == .movie ? 0 : 1) }
        return kind != .movie
    }
}

extension JellyfinClient {
    /// Alle Dateien und Quellen eines Titels. Hat er selbst keine, sucht die App denselben Titel in den anderen Mediatheken.
    public func files(of item: JellyfinItem) async throws -> [JellyfinMediaSource] {
        do {
            let own = try await versions(of: item.id)
            if !own.isEmpty { return own }
        } catch JellyfinError.notPlayable(let reason) {
            let other = AddonLibrary.owns(item.id) ? [] : await filesElsewhere(of: item)
            if other.isEmpty { throw JellyfinError.notPlayable(reason) }
            return other
        }
        return AddonLibrary.owns(item.id) ? [] : await filesElsewhere(of: item)
    }

    /// Quellen aus Add-ons zu einem Titel aus Jellyfin.
    public func addonFiles(of item: JellyfinItem) async throws -> [JellyfinMediaSource] {
        guard let addons else { return [] }
        let whole = item.providerIds == nil ? try await self.item(item.id) : item
        guard item.kind == .episode, let seriesId = item.seriesId else { return try await addons.sources(for: whole) }
        return try await addons.sources(for: whole, series: self.item(seriesId))
    }

    private func filesElsewhere(of item: JellyfinItem) async -> [JellyfinMediaSource] {
        var found: [JellyfinMediaSource] = []
        for other in await twins(of: item).prefix(4) {
            for var version in (try? await versions(of: other.id)) ?? [] {
                version.owner = other
                found.append(version)
            }
        }
        // Liegt nirgends eine Datei, helfen vielleicht die Add-ons.
        if found.isEmpty, addons?.hasSources == true { return (try? await addonFiles(of: item)) ?? [] }
        return found
    }

    /// Derselbe Film oder dieselbe Folge, wenn sie auf dem Server noch einmal vorkommt.
    func twins(of item: JellyfinItem) async -> [JellyfinItem] {
        switch item.kind {
        case .movie:
            let whole = (try? await self.item(item.id)) ?? item
            return await candidates(whole).filter { $0.id != item.id }
        case .episode:
            guard let seriesId = item.seriesId, let series = try? await self.item(seriesId) else { return [] }
            let own = (try? await allEpisodes(of: seriesId)) ?? []
            let number = EpisodeCount.numbers(own)[item.id]
            var found: [JellyfinItem] = []
            for other in [series] + (await candidates(series)).filter({ $0.id != seriesId }).prefix(3) {
                let all = other.id == seriesId ? own : (try? await allEpisodes(of: other.id)) ?? []
                let same = all.filter { $0.id != item.id && $0.indexNumber == item.indexNumber && ($0.parentIndexNumber ?? 1) == (item.parentIndexNumber ?? 1) }
                if !same.isEmpty { found += same; continue }
                // Andere Staffeln, aber dieselbe durchgezählte Nummer. Das gilt nur bei Anime.
                guard let number, series.isAnime || other.isAnime else { continue }
                let numbers = EpisodeCount.numbers(all)
                found += all.filter { $0.id != item.id && numbers[$0.id] == number }
            }
            return found
        default: return []
        }
    }

    private func candidates(_ item: JellyfinItem) async -> [JellyfinItem] {
        var known: Set<String> = [], found: [JellyfinItem] = []
        for title in [item.name, item.originalTitle].compactMap({ $0 }) where known.insert(TitleText.plain(title)).inserted {
            found += (try? await lookup(title, isMovie: item.kind == .movie)) ?? []
        }
        known = []
        return found.filter { $0.isSameTitle(as: item) && known.insert($0.id).inserted }
    }

    /// Sucht Titel und, wenn die Eingabe eine Folge nennt, genau diese Folge.
    public func find(_ term: String, types: [String] = ["Movie", "Series", "Episode"]) async throws -> [JellyfinItem] {
        async let episodes = episodes(matching: term)
        var found = try await items(types: types, searchTerm: term).items
        // Der Server sucht den Text am Stück. Mit anderen Zeichen oder in anderer Reihenfolge hilft das längste Wort.
        let words = TitleText.words(term)
        if found.isEmpty, let longest = words.max(by: { $0.count < $1.count }), longest.count > 2 {
            let wider = try await items(types: types, searchTerm: words.count > 1 ? longest : words[0]).items
            found = wider.filter { SearchRanking.fits($0, words) }
        }
        return await (types.contains("Episode") ? episodes : []) + found
    }

    private func episodes(matching term: String) async -> [JellyfinItem] {
        guard let wanted = EpisodeTerm(term) else { return [] }
        let words = TitleText.words(wanted.title)
        var series = ((try? await lookup(wanted.title, isMovie: false)) ?? []).filter { SearchRanking.fits($0, words) }
        // „Naruto 27“ meint zuerst „Naruto“, dann erst „Naruto Shippuden“.
        series = SearchRanking.ranked(series, for: wanted.title).sorted { a, b in TitleText.plain(a.title) == TitleText.plain(wanted.title) && TitleText.plain(b.title) != TitleText.plain(wanted.title) }
        var found: [JellyfinItem] = []
        for show in series.prefix(3) {
            if let season = wanted.season {
                if let episode = try? await episode(wanted.number, season: season, of: show.id) { found.append(episode) }
            } else if let all = try? await allEpisodes(of: show.id) {
                let numbers = EpisodeCount.numbers(all)
                found += all.filter { numbers[$0.id] == wanted.number }.prefix(1)
            }
        }
        return found + series
    }
}
