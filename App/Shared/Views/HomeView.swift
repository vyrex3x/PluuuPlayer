import JellyfinKit
import SwiftUI
import TrackerKit

struct HomeView: View {
    let client: JellyfinClient

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    @State private var rows: [Shelf]?
    @State private var isComplete = false
    @State private var failure: String?
    @State private var showsMascotDesign = false

    /// Oben steht, was bei Trakt, Simkl oder WeTrakr angefangen ist, falls eingeschaltet.
    private var shelves: [Shelf] { app.resume.arranged(rows ?? []) + (app.catalog.isOn ? [favorites].compactMap { $0 } : []) }

    /// Nur mit „Entdecken“ steht hier auch, was ein Herz hat.
    @State private var favorites: Shelf?

    private func loadFavorites() async {
        guard app.catalog.isOn else { return }
        let filter = TitleFilter(onlyFavorites: true)
        async let movies = client.titles(TitleQuery(types: ["Movie"], filter: filter), limit: 40)
        async let series = client.titles(TitleQuery(types: ["Series"], filter: filter), limit: 40)
        guard let found = try? await movies + series else { return }
        favorites = found.isEmpty ? nil : Shelf(id: "favoriten", kind: .named("Favoriten"), items: found)
    }

    /// Reihen aus dem Katalog. Steht eine davon schon als Mediathek auf dem Server, reicht die.
    private var catalogRows: [CatalogShelf] {
        guard app.catalog.isOn, rows != nil else { return [] }
        let known = (rows ?? []).map { shelf in
            switch shelf.kind {
            case .latest(let name), .library(let name), .named(let name): TitleText.plain(name)
            default: ""
            }
        }
        return app.catalog.shelves.filter { shelf in !known.contains { $0.hasSuffix(TitleText.plain(shelf.title)) } }
    }

    private struct ResumeState: Hashable {
        let version: Int
        let services: [TrackerService]
    }

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 30) {
                #if os(iOS)
                MascotCorner(size: 88) { showsMascotDesign = true }.padding(.horizontal).padding(.bottom, -16)
                CategoryTiles()
                #endif
                ForEach(shelves) { ShelfRow(client: client, shelf: $0) }
                ForEach(catalogRows) { shelf in CatalogRowView(title: shelf.title, items: shelf.items, list: CatalogList(title: shelf.title, row: shelf.id)) }
                if rows != nil { ForEach(app.addons.shelves) { AddonRowView(client: client, shelf: $0) } }
                if rows != nil, !isComplete {
                    ProgressView().frame(maxWidth: .infinity).padding()
                }
            }
            .padding(.vertical)
            #if os(tvOS)
            // Ganz links steht der Knopf der Leiste, aufgeklappt reicht sie bis hierher. Daneben ist noch Platz, so rücken die Filme nicht nach unten.
            .overlay(alignment: .topLeading) { MascotCorner(size: 130).offset(x: 320, y: -128) }
            #endif
        }
        .themedPage()
        .overlay {
            if let failure, rows == nil {
                FailureView(message: failure) { Task { await load() } }
            } else if rows == nil {
                BusyMascot()
            } else if isComplete, shelves.isEmpty, catalogRows.isEmpty, app.addons.shelves.isEmpty {
                MascotMessage(title: theme.style.spec.words.empty, message: "Auf dem Server gibt es noch keine Filme oder Serien.")
            }
        }
        .task(id: app.libraryVersion) { await load() }
        .task(id: app.catalog.isOn) { await app.catalog.load() }
        .task(id: app.libraryVersion) { await app.addons.load() }
        .task(id: app.catalog.isOn ? app.libraryVersion : -1) { await loadFavorites() }
        .task(id: ResumeState(version: app.libraryVersion, services: app.resume.services)) {
            await app.resume.load(client, version: app.libraryVersion)
        }
        #if os(iOS)
        .navigationDestination(isPresented: $showsMascotDesign) { MascotDesignView() }
        .refreshable {
            await load()
            await app.resume.load(client, version: app.libraryVersion, isForced: true)
            await app.addons.load(isForced: true)
        }
        #endif
    }

    private var cacheKey: String { client.cacheKey("start") }

    private func load() async {
        failure = nil
        // Die Seite vom letzten Mal steht sofort da. Im Hintergrund holt die App den neuen Stand.
        if rows == nil, let saved: [Shelf] = await DiskCache.load(cacheKey), rows == nil {
            rows = saved
            isComplete = true
        }
        do {
            async let resume = client.resumeItems()
            async let nextUp = client.nextUp()
            let libraries = try await client.libraries().filter(\.isVideoLibrary)
            let top = [
                Shelf(id: "resume", kind: .resume, items: try await resume, isWide: true),
                Shelf(id: "nextUp", kind: .nextUp, items: try await nextUp, isWide: true),
            ].filter { !$0.items.isEmpty }

            // Beim ersten Öffnen erscheint jede Reihe, sobald sie da ist. Beim Auffrischen bleibt die alte
            // Seite stehen, bis alles geladen ist, damit nichts springt.
            let isFirstLoad = rows == nil
            if isFirstLoad { rows = top }

            var loaded: [Int: Shelf] = [:]
            await withTaskGroup(of: (Int, Shelf).self) { group in
                for (index, library) in libraries.enumerated() {
                    group.addTask { [client] in (index, await Self.row(for: library, client: client)) }
                }
                for await (index, row) in group where !row.items.isEmpty {
                    loaded[index] = row
                    if isFirstLoad { rows = top + loaded.sorted { $0.key < $1.key }.map(\.value) }
                }
            }
            try Task.checkCancellation()
            let complete = top + loaded.sorted { $0.key < $1.key }.map(\.value)
            rows = complete
            isComplete = true
            DiskCache.save(complete, cacheKey)
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
        }
    }

    /// Mediatheken aus Plugins kennen oft kein „Neu hinzugefügt". Dann zeigt die Reihe ihre ersten Titel.
    private nonisolated static func row(for library: JellyfinItem, client: JellyfinClient) async -> Shelf {
        if let latest = try? await client.latest(in: library.id), !latest.isEmpty {
            return Shelf(id: library.id, kind: .latest(library.title), items: latest)
        }
        let titles = (try? await client.titles(in: library, limit: 20))?.items ?? []
        return Shelf(id: library.id, kind: .library(library.title), items: titles)
    }
}

extension JellyfinItem {
    /// Musik, Bücher und Live-TV zeigt die App nicht an. Gemischte Mediatheken haben keinen Typ.
    var isVideoLibrary: Bool {
        switch collectionType ?? "" {
        case "", "unknown", "movies", "tvshows", "homevideos", "musicvideos", "boxsets", "folders": true
        default: false
        }
    }
}
