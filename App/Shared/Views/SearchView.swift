import JellyfinKit
import SwiftUI

/// Merkt sich die letzten Suchbegriffe auf diesem Gerät.
@MainActor
@Observable
final class SearchHistory {
    private static let key = "recentSearches"

    private(set) var terms = UserDefaults.standard.stringArray(forKey: SearchHistory.key) ?? []

    func add(_ term: String) {
        guard term.count > 1 else { return }
        let others = terms.filter { $0.localizedCaseInsensitiveCompare(term) != .orderedSame }
        terms = Array(([term] + others).prefix(8))
        UserDefaults.standard.set(terms, forKey: Self.key)
    }

    func clear() {
        terms = []
        UserDefaults.standard.removeObject(forKey: Self.key)
    }
}

/// Das Suchfeld des Systems, außer man möchte die Tastatur der App.
private struct SystemSearch: ViewModifier {
    let isOn: Bool
    let prompt: String
    @Binding var text: String

    func body(content: Content) -> some View {
        if !isOn {
            content
        } else {
            #if os(iOS)
            content.searchable(text: $text, placement: .navigationBarDrawer(displayMode: .always), prompt: prompt)
            #else
            content.searchable(text: $text, prompt: prompt)
            #endif
        }
    }
}

/// Suche in drei Stufen: ohne Eingabe Ideen, beim Tippen Vorschläge, nach dem Absenden alle Treffer.
struct SearchView: View {
    let client: JellyfinClient
    @State var term = ""

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    @State private var hits: [JellyfinItem] = []
    /// Eingabe, zu der `hits` gehört.
    @State private var finishedQuery = ""
    @State private var showsAllHits = false
    @State private var ideas: [JellyfinItem] = []
    @State private var people: [JellyfinPerson] = []
    /// Ähnlicher Titel, falls es zur Eingabe nichts gibt.
    @State private var correction: String?
    @State private var failure: String?
    // Treffer aus dem Katalog, nur mit „Erweiterte Suche & Entdecken“
    @State private var global: CatalogPage?
    @State private var globalFailure: String?
    @State private var globalFor = ""

    // Treffer aus Add-ons, nur wenn welche eingetragen sind
    @State private var added: [JellyfinItem] = []
    @State private var addedFor = ""

    private static let prompt = "Filme, Serien, Schauspieler, Genres"
    private var usesOwnKeyboard: Bool { app.settings.values.usesOwnKeyboard && AppTextField.isOffered }
    /// Was der Katalog kennt und nicht schon als Treffer aus der Bibliothek dasteht.
    private var globalItems: [CatalogItem] {
        guard app.catalog.isOn, let global, globalFor == query else { return [] }
        let ids = Set(hits.map(\.id))
        let numbers = Set(hits.compactMap { hit in (hit.providerIds ?? [:]).first { $0.key.lowercased() == "tmdb" }.flatMap { $0.value }.map { "\(hit.kind == .movie ? "movie" : "tv")-\($0)" } })
        return global.items.filter { item in
            // Serien bleiben auch dann stehen, wenn Jellyfin sie kennt: Dort gibt es oft nur einzelne Folgen, hier alle.
            guard !item.isMovie || (!ids.contains(item.itemId ?? "") && !numbers.contains(item.id)) else { return false }
            return switch app.searchScope {
            case .movies: item.isMovie && item.isAnime != true
            case .series: !item.isMovie && item.isAnime != true
            case .anime: item.isAnime == true
            default: true
            }
        }
    }

    private func searchGlobally() async {
        let query = query
        guard app.catalog.isOn, !query.isEmpty else { return }
        try? await Task.sleep(for: .milliseconds(350))
        guard !Task.isCancelled else { return }
        do {
            let found = try await app.catalog.search(query)
            guard !Task.isCancelled else { return }
            (global, globalFailure, globalFor) = (found, nil, query)
        } catch {
            guard !Task.isCancelled, !error.isCancellation else { return }
            (global, globalFailure, globalFor) = (nil, error.localizedDescription, query)
        }
    }

    @ViewBuilder
    private var globalRow: some View {
        if app.catalog.isOn, !query.isEmpty {
            if globalFor != query {
                ProgressView().frame(maxWidth: .infinity)
            } else if let globalFailure {
                Label(globalFailure, systemImage: "info.circle").font(.callout.weight(.bold))
            } else if !globalItems.isEmpty {
                CatalogRowView(
                    title: "Weltweit gefunden", items: globalItems, list: global?.hasMore == true || globalItems.count > 12 ? CatalogList(title: "„\(query)“", term: query) : nil, place: global?.episode
                )
                .padding(.horizontal, -16)
            }
        }
    }

    private func searchAddons() async {
        let query = query
        guard !app.addons.isEmpty, !query.isEmpty else { return }
        try? await Task.sleep(for: .milliseconds(450))
        guard !Task.isCancelled else { return }
        let found = await app.addons.search(query)
        if !Task.isCancelled { (added, addedFor) = (found, query) }
    }

    private var addedItems: [JellyfinItem] {
        guard !app.addons.isEmpty, addedFor == query else { return [] }
        return added.filter { item in
            switch app.searchScope {
            case .movies: item.kind == .movie && !item.isAnime
            case .series: item.kind == .series && !item.isAnime
            case .anime: item.isAnime
            default: true
            }
        }
    }

    @ViewBuilder
    private var addonRow: some View {
        if !app.addons.isEmpty, !query.isEmpty {
            if addedFor != query {
                if !app.catalog.isOn || globalFor == query { ProgressView().frame(maxWidth: .infinity) }
            } else if !addedItems.isEmpty {
                AddonRowView(client: client, shelf: AddonShelf(id: "suche", title: "Aus deinen Add-ons", items: addedItems)).padding(.horizontal, -16)
            }
        }
    }

    /// Treffer im gewählten Bereich. nil zeigt alles.
    private var shown: [JellyfinItem] {
        guard let scope = app.searchScope else { return hits }
        let anime = Set((hits + app.titles.items).filter(\.isAnime).map(\.id))
        return hits.filter { scope.includes($0, anime: anime) }
    }
    private var query: String { term.trimmingCharacters(in: .whitespaces) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 26) {
                if usesOwnKeyboard {
                    HStack(spacing: 10) {
                        Image(systemName: "magnifyingglass").accessibilityHidden(true)
                        AppTextField(Self.prompt, text: $term, submit: showAll)
                    }
                    .themedPanel()
                }
                scopes
                if query.isEmpty {
                    recentSearches
                    genreChips(app.titles.genres, title: "Stöbern")
                    ideaGrid
                } else if showsAllHits {
                    grid(shown)
                    globalRow
                    addonRow
                } else {
                    suggestions
                    globalRow
                    addonRow
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding()
        }
        .themedPage()
        .overlay {
            if let failure, !query.isEmpty, hits.isEmpty {
                FailureView(message: failure) { Task { await search() } }
            } else if !query.isEmpty, finishedQuery == query, shown.isEmpty, people.isEmpty || app.searchScope != nil, !app.catalog.isOn || (globalFor == query && globalFailure == nil && globalItems.isEmpty),
                      app.addons.isEmpty || (addedFor == query && addedItems.isEmpty) {
                MascotMessage(title: theme.style.spec.words.empty, message: app.searchScope.map { "Zu „\(query)“ gibt es unter „\($0.title)“ nichts." } ?? "Zu „\(query)“ gibt es auf dem Server nichts.") {
                    if let correction {
                        Button("Meintest du „\(correction)“?") { term = correction }.buttonStyle(.themedProminent)
                    }
                    if app.searchScope != nil, !hits.isEmpty {
                        Button("Überall suchen") { app.searchScope = nil }.buttonStyle(.themedProminent)
                    }
                    if app.wishes.isConnected {
                        NavigationLink(value: WishList.search(query)) { Label("„\(query)“ wünschen", systemImage: "plus") }.buttonStyle(ThemedButtonStyle(isProminent: correction == nil))
                    }
                }
            }
        }
        .modifier(SystemSearch(isOn: !usesOwnKeyboard, prompt: Self.prompt, text: $term))
        .onSubmit(of: .search) { showAll() }
        .onChange(of: term) { showsAllHits = false }
        .task(id: query) { await search() }
        .task(id: query) { await searchGlobally() }
        .task(id: query) { await searchAddons() }
        .task { await app.titles.open(client) }
        .task { if ideas.isEmpty { ideas = await loadIdeas() } }
        #if os(iOS)
        .navigationTitle("Suche")
        .scrollDismissesKeyboard(.immediately)
        #endif
    }

    private var scopes: some View {
        FlowLayout(spacing: 10 * Metrics.gapScale) {
            ForEach([Category?.none, .movies, .series, .anime], id: \.self) { scope in
                Button(scope?.title ?? "Alles") { app.searchScope = scope }
                    .buttonStyle(ThemedButtonStyle(isProminent: app.searchScope == scope))
                    .accessibilityLabel("In \(scope?.title ?? "allem") suchen")
                    .accessibilityAddTraits(app.searchScope == scope ? .isSelected : [])
            }
        }
    }

    // MARK: - Ohne Eingabe

    /// Manche Server haben noch keine persönlichen Vorschläge. Dann zeigt die App die am besten bewerteten Titel.
    private func loadIdeas() async -> [JellyfinItem] {
        if let found = try? await client.suggestions(), !found.isEmpty { return found }
        return (try? await client.titles(TitleQuery(types: ["Movie", "Series"], sort: .rating), limit: 12)) ?? []
    }

    @ViewBuilder
    private func genreChips(_ genres: [String], title: String) -> some View {
        if !genres.isEmpty {
            SectionTitle(title)
            ScrollView(.horizontal) {
                HStack(spacing: 10 * Metrics.gapScale) {
                    ForEach(genres, id: \.self) { genre in
                        NavigationLink(genre, value: GenreLink(name: genre)).buttonStyle(.themed)
                    }
                }
                .padding(.vertical, 6 + Metrics.ringInset)
            }
            .scrollIndicators(.hidden)
            .scrollClipDisabled()
        }
    }

    @ViewBuilder
    private var recentSearches: some View {
        if !app.searches.terms.isEmpty {
            HStack {
                SectionTitle(theme.style.spec.words.recent)
                Spacer()
                Button("Löschen") { withAnimation { app.searches.clear() } }.font(.callout.bold())
            }
            FlowLayout {
                ForEach(app.searches.terms, id: \.self) { recent in
                    Button { term = recent } label: { Label(recent, systemImage: "clock.arrow.circlepath") }
                        .buttonStyle(.themed)
                }
            }
        }
    }

    @ViewBuilder
    private var ideaGrid: some View {
        if !ideas.isEmpty {
            SectionTitle(theme.style.spec.words.ideas)
            grid(ideas)
        }
    }

    private func grid(_ items: [JellyfinItem]) -> some View {
        LazyVGrid(
            columns: [GridItem(.adaptive(minimum: Metrics.posterWidth * 0.85), spacing: Metrics.spacing)],
            spacing: Metrics.spacing
        ) {
            ForEach(items) { ItemCard(client: client, item: $0) }
        }
    }

    // MARK: - Vorschläge beim Tippen

    @ViewBuilder
    private var suggestions: some View {
        if !shown.isEmpty {
            VStack(spacing: 0) {
                ForEach(shown.prefix(7)) { item in
                    NavigationLink(value: item) { SuggestionRow(client: client, item: item, query: query) }
                        .buttonStyle(SquishButtonStyle())
                        .simultaneousGesture(TapGesture().onEnded { app.searches.add(item.seriesName ?? item.title) })
                    Rectangle().fill(theme.outline).frame(height: 1).opacity(0.3)
                }
                Button(action: showAll) {
                    Label("Alle Treffer für „\(query)“", systemImage: "magnifyingglass")
                        .font(.system(.callout, weight: .heavy))
                        .frame(maxWidth: .infinity, minHeight: 44)
                        .contentShape(Rectangle())
                }
                .buttonStyle(SquishButtonStyle())
            }
            .themedPanel()
        } else if finishedQuery != query, failure == nil, !app.catalog.isOn, app.addons.isEmpty {
            ProgressView().frame(maxWidth: .infinity).padding(.top, 40)
        }
        genreChips(app.titles.genres.filter { $0.localizedStandardContains(query) }, title: "Genres")
        if !people.isEmpty, app.searchScope == nil { CastRow(client: client, people: people, title: "Personen") }
    }

    private func showAll() {
        guard !query.isEmpty else { return }
        app.searches.add(query)
        showsAllHits = true
    }

    private func search() async {
        let query = self.query
        failure = nil
        guard !query.isEmpty else {
            hits = []
            people = []
            finishedQuery = ""
            return
        }
        // Die eigene Titelliste antwortet sofort, der Server ergänzt danach Folgen und Neues.
        let known = await app.titles.matches(query)
        guard !Task.isCancelled else { return }
        // Kennt die Liste nichts Passendes, bleiben die alten Treffer stehen, bis der Server antwortet.
        if !known.isEmpty || !query.lowercased().hasPrefix(finishedQuery.lowercased()) { hits = known }
        // Den Server erst fragen, wenn kurz nichts mehr getippt wurde.
        try? await Task.sleep(for: .milliseconds(250))
        guard !Task.isCancelled else { return }
        async let foundPeople = client.people(matching: query)
        async let foundCollections = try? client.lists("BoxSet", matching: query, limit: 12)
        async let foundPlaylists = try? client.lists("Playlist", matching: query, limit: 12)
        do {
            let found = try await client.find(query)
            guard !Task.isCancelled else { return }
            let lists = (await foundCollections ?? []) + (await foundPlaylists ?? [])
            guard !Task.isCancelled else { return }
            hits = SearchRanking.ranked(found + known + lists, for: query)
            people = (try? await foundPeople) ?? []
            correction = nil
            if hits.isEmpty { correction = await app.titles.correction(for: query) }
            guard !Task.isCancelled else { return }
            finishedQuery = query
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
        }
    }
}

private struct SuggestionRow: View {
    let client: JellyfinClient
    let item: JellyfinItem
    let query: String

    @Environment(\.theme) private var theme

    var body: some View {
        HStack(spacing: 14) {
            RemoteImage(url: client.imageURL(for: item, shape: .poster, width: 150))
                .frame(width: 44, height: 62)
                .clipShape(RoundedRectangle(cornerRadius: 7))
                .overlay { RoundedRectangle(cornerRadius: 7).stroke(theme.outline, lineWidth: 2) }
            VStack(alignment: .leading, spacing: 3) {
                Text(highlightedTitle).font(.system(.body, weight: .heavy)).lineLimit(2)
                Text(details).font(.caption.weight(.semibold)).opacity(0.75).lineLimit(1)
            }
            .multilineTextAlignment(.leading)
            Spacer(minLength: 0)
            Image(systemName: "chevron.right").font(.footnote.weight(.black)).opacity(0.6)
        }
        .padding(.vertical, 8)
        .contentShape(Rectangle())
    }

    /// Markiert die getippten Buchstaben wie mit einem Textmarker.
    private var highlightedTitle: AttributedString {
        var title = AttributedString(item.title)
        if let match = title.range(of: query, options: [.caseInsensitive, .diacriticInsensitive]) {
            title[match].backgroundColor = theme.palette.accent.color
            title[match].foregroundColor = theme.palette.accent.text
        }
        return title
    }

    private var details: String {
        let kind = switch item.kind {
        case .series: "Serie"
        case .episode: [item.seriesName, item.episodeLabel].compactMap { $0 }.joined(separator: " · ")
        case .collection: item.isPlaylist ? "Playlist" : "Sammlung"
        default: "Film"
        }
        return [kind, item.productionYear.map(String.init)].compactMap { $0 }.joined(separator: " · ")
    }
}

/// Führt zu allen Titeln eines Genres.
struct GenreLink: Hashable {
    let name: String
}

struct GenreView: View {
    let client: JellyfinClient
    let genre: String

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    @State private var items: [JellyfinItem] = []
    @State private var pager: TitlePager?
    @State private var isLoading = false
    @State private var failure: String?

    var body: some View {
        ScrollView {
            LazyVGrid(
                columns: [GridItem(.adaptive(minimum: Metrics.posterWidth * 0.85), spacing: Metrics.spacing)],
                spacing: Metrics.spacing
            ) {
                ForEach(items) { item in
                    ItemCard(client: client, item: item)
                        .onAppear { if item.id == items.last?.id { Task { await loadMore() } } }
                }
            }
            .padding()
        }
        .themedPage()
        .overlay {
            if let failure, items.isEmpty {
                FailureView(message: failure) { Task { await loadMore() } }
            } else if items.isEmpty, pager?.isFinished == true {
                MascotMessage(title: theme.style.spec.words.empty)
            } else if items.isEmpty {
                BusyMascot()
            }
        }
        .navigationTitle(genre)
        .task(id: app.libraryVersion) {
            // Nach dem Anschauen stimmen die Häkchen wieder.
            if items.isEmpty { await loadMore() } else if let states = try? await client.states(of: items.map(\.id)) { items.apply(states) }
        }
    }

    private func loadMore() async {
        guard !isLoading, pager?.isFinished != true else { return }
        isLoading = true
        failure = nil
        defer { isLoading = false }
        var next = pager ?? TitlePager([TitleQuery(types: ["Movie", "Series"], genre: genre, sort: .rating)])
        do {
            let page = try await next.next { [client] in try await client.titles($0, startIndex: $1, limit: $2) }
            items += page
            pager = next
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
        }
    }
}
