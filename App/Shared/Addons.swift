import Foundation
import JellyfinKit
import Observation

/// Eine Reihe aus Add-ons. Ohne `catalog` ist sie schon vollständig.
struct AddonShelf: Hashable, Identifiable, Sendable {
    let id: String
    let title: String
    let items: [JellyfinItem]
    var addon: InstalledAddon?
    var catalog: AddonCatalog?
}

/// Add-ons im Format von Stremio und Plugins im Format von Nuvio. Jedes Konto hat seine eigenen. Ohne sie fragt hier niemand irgendetwas.
@MainActor
@Observable
final class AddonCenter {
    private struct Mine: Codable {
        var installed: [InstalledAddon] = []
        var repos: [PluginRepo] = []
    }

    private nonisolated static let key = "addons", marksKey = "addonMarks"
    private nonisolated static let writing = DispatchQueue(label: "Add-ons sichern")
    /// Zwei Add-ons, die das Team von Stremio selbst betreibt. Nur als Vorschlag, eingetragen ist nichts.
    static let suggestions = [
        (name: "Cinemeta", about: "Listen, Suche und Beschreibungen für Filme und Serien", url: "https://v3-cinemeta.strem.io/manifest.json"),
        (name: "OpenSubtitles", about: "Untertitel in vielen Sprachen", url: "https://opensubtitles-v3.strem.io/manifest.json"),
    ]

    private(set) var installed: [InstalledAddon] = []
    private(set) var repos: [PluginRepo] = []
    private var lists: [AddonShelf] = []
    private var started: [JellyfinItem] = []
    private var favorites: [JellyfinItem] = []
    /// Steigt, sobald Plugins gelaufen sind. Ihre letzten Meldungen stehen in der Bibliothek.
    private(set) var reports: [String: String] = [:]

    @ObservationIgnored var language: () -> String = { "" }
    @ObservationIgnored private var account: String?
    @ObservationIgnored private(set) var library = AddonLibrary()
    @ObservationIgnored private var loadedAt = Date.distantPast
    @ObservationIgnored private var run = 0

    var isEmpty: Bool { installed.isEmpty }
    var hasSources: Bool { installed.contains { $0.isOn && $0.manifest.has("stream") } || repos.contains { $0.plugins.contains(where: \.isOn) } }
    var names: String { (installed.map(\.manifest.name) + repos.map(\.name)).joined(separator: ", ") }
    var shelves: [AddonShelf] {
        [
            started.isEmpty ? nil : AddonShelf(id: "weiter", title: "Weiterschauen aus Add-ons", items: started),
            favorites.isEmpty ? nil : AddonShelf(id: "gemerkt", title: "Favoriten aus Add-ons", items: favorites),
        ].compactMap { $0 } + lists
    }

    private nonisolated static func makeLibrary() -> AddonLibrary {
        #if canImport(JavaScriptCore)
        let runtime = Bundle.main.url(forResource: "plugin-laufzeit", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) }
        return AddonLibrary(engine: runtime.map(ScriptEngine.init), most: 500)
        #else
        return AddonLibrary(most: 500)
        #endif
    }

    /// Beginnt für ein Konto von vorn. Vom vorigen bleibt nichts übrig.
    func attach(to client: JellyfinClient?) -> AddonLibrary {
        let account = client.flatMap { client in client.credentials.map { "\(client.baseURL.absoluteString)|\($0.userId)" } }
        let library = Self.makeLibrary()
        run += 1
        (self.account, self.library, loadedAt, lists, started, favorites, reports) = (account, library, .distantPast, [], [], [], [:])
        if let account {
            let all: [String: Mine] = Keychain.load(Self.key) ?? [:], marks: [String: [String: AddonMark]] = Keychain.load(Self.marksKey) ?? [:]
            library.installed = all[account]?.installed ?? []
            library.repos = all[account]?.repos ?? []
            library.marks = marks[account] ?? [:]
            library.marksChanged = { [weak library] in
                guard let library else { return }
                Self.writing.async {
                    var all: [String: [String: AddonMark]] = Keychain.load(Self.marksKey) ?? [:]
                    all[account] = library.marks
                    Keychain.save(all, Self.marksKey)
                }
            }
        }
        (installed, repos) = (library.installed, library.repos)
        speak()
        return library
    }

    private func speak() { library.languages = [language().uppercased(), "DE", "EN"].filter { !$0.isEmpty } }

    private func change(_ installed: [InstalledAddon], _ repos: [PluginRepo]) {
        guard let account else { return }
        let isNew = installed != self.installed
        (self.installed, self.repos, library.installed, library.repos) = (installed, repos, installed, repos)
        Self.writing.async {
            var all: [String: Mine] = Keychain.load(Self.key) ?? [:]
            all[account] = Mine(installed: installed, repos: repos)
            Keychain.save(all, Self.key)
        }
        guard isNew else { return }
        (loadedAt, lists) = (.distantPast, [])
        Task { await load() }
    }

    // MARK: - Eintragen und verwalten

    /// Trägt ein Add-on oder ein Verzeichnis mit Plugins ein.
    /// - Returns: Sein Name.
    func add(_ address: String) async throws -> String {
        let library = library, found = try await library.look(for: address)
        guard library === self.library else { throw AddonError("Das Konto hat inzwischen gewechselt.") }
        switch found {
        case .plugins(let repo):
            update(repo)
            return repo.name
        case .addon(var addon):
            // Dieselbe Adresse noch einmal frischt nur auf. Mit anderer Einstellung darf dasselbe Add-on mehrmals da sein.
            if let known = installed.first(where: { $0.url == addon.url }) {
                (addon.isOn, addon.onHome) = (known.isOn, known.onHome)
                update(addon)
            } else { change(installed + [addon], repos) }
            return addon.manifest.name
        }
    }

    func update(_ addon: InstalledAddon) { change(installed.map { $0.url == addon.url ? addon : $0 }, repos) }
    func remove(_ addon: InstalledAddon) { change(installed.filter { $0.url != addon.url }, repos) }
    func update(_ repo: PluginRepo) { change(installed, repos.contains { $0.url == repo.url } ? repos.map { $0.url == repo.url ? repo : $0 } : repos + [repo]) }
    func remove(_ repo: PluginRepo) { change(installed, repos.filter { $0.url != repo.url }) }

    /// Weiter vorn heißt: Seine Reihen und Quellen stehen oben.
    func move(_ addon: InstalledAddon, by step: Int) {
        var all = installed
        guard let from = all.firstIndex(where: { $0.url == addon.url }), all.indices.contains(from + step) else { return }
        all.swapAt(from, from + step)
        change(all, repos)
    }

    // MARK: - Reihen

    /// Alle Reihen für die Startseite. Die Listen nach einer halben Stunde neu, Angefangenes jedes Mal.
    func load(isForced: Bool = false) async {
        speak()
        reports = library.reports
        guard !installed.isEmpty || !library.marks.isEmpty else { return }
        run += 1
        let run = run, library = library
        let going = await library.started()
        guard run == self.run else { return }
        (started, favorites) = (going, library.favorites)
        guard isForced || Date.now.timeIntervalSince(loadedAt) > 1800 else { return }
        // Manche Add-ons bringen hundert Listen mit.
        let rows = Array(library.rows.prefix(40))
        let found = await withTaskGroup(of: (Int, AddonShelf?).self) { group in
            for (place, row) in rows.enumerated() {
                group.addTask {
                    let items = try? await library.titles(row.addon, row.list)
                    return (place, items.map { AddonShelf(id: "\(row.addon.url) \(row.list.type) \(row.list.id)", title: row.list.title, items: $0, addon: row.addon, catalog: row.list) })
                }
            }
            var all: [Int: AddonShelf] = [:]
            for await (place, shelf) in group { all[place] = shelf }
            return all
        }
        guard run == self.run else { return }
        var seen: Set<String> = []
        let full = found.sorted { $0.key < $1.key }.map(\.value).filter { !$0.items.isEmpty && seen.insert($0.id).inserted }
        // Ohne Netz bleibt stehen, was schon da war.
        if !full.isEmpty || rows.isEmpty { lists = full }
        if found.count == rows.count { loadedAt = .now }
    }

    func search(_ term: String) async -> [JellyfinItem] { await library.search(term) }
    func titles(_ shelf: AddonShelf, skip: Int) async throws -> [JellyfinItem] {
        guard let addon = shelf.addon, let catalog = shelf.catalog else { return [] }
        return try await library.titles(addon, catalog, skip: skip)
    }

    #if DEBUG
    /// Beispielinhalte. Das Plugin läuft dabei wirklich, im Motor des Geräts.
    func showDemo(_ addon: InstalledAddon, _ repo: PluginRepo, script: String, _ item: JellyfinItem, _ shelves: [AddonShelf]) {
        // Die Beispielansichten melden sich nicht an, sonst fehlte hier der Motor.
        library = Self.makeLibrary()
        (installed, repos, library.installed, library.repos, lists, loadedAt) = ([addon], [repo], [], [repo], shelves, .now)
        for plugin in repo.plugins { library.remember(script, for: plugin.file) }
        Task {
            _ = try? await library.sources(for: item)
            reports = library.reports
            print("Plugins: \(reports)")
        }
    }
    #endif
}
