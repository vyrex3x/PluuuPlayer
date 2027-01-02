import JellyfinKit
import SwiftUI
import TrackerKit
import UIKit

struct RootView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.scenePhase) private var phase
    @State private var wasAway = false

    var body: some View {
        @Bindable var app = app
        Group {
            if let client = app.client {
                main(client)
            } else {
                LoginView()
            }
        }
        .panel(item: $app.sourceRequest, onDismiss: { app.startChosenSource() }) { request in
            if let client = app.client { SourcePicker(client: client, request: request) }
        }
        .panel(item: $app.catalogSearch, onDismiss: { app.catalogClosed() }) { CatalogSearchView(search: $0) }
        .panel(item: $app.programRequest, onDismiss: { app.startChosenSource() }) { request in
            if let client = app.client { ProgramSheet(client: client, request: request) }
        }
        .panel(item: $app.character, onDismiss: { app.startChosenSource() }) { CharacterSheet(character: $0) }
        .alert(
            app.markRequest?.question ?? "", isPresented: Binding { app.markRequest != nil } set: { if !$0 { app.markRequest = nil } }, presenting: app.markRequest
        ) { request in
            Button(request.isPlayed ? "Gesehen" : "Ungesehen") { app.mark(request) }
            Button("Abbrechen", role: .cancel) {}
        } message: { Text($0.message) }
        #if os(iOS)
        .sheet(item: $app.handover, onDismiss: { app.startChosenSource() }) { HandoverSheet(handover: $0.handover) }
        .onOpenURL { link in
            if let handover = Handover(link: link) { app.handover = HandoverRequest(handover: handover) }
        }
        #endif
        .onChange(of: phase) { _, phase in
            if phase == .background { wasAway = true }
            guard phase == .active, wasAway else { return }
            wasAway = false
            app.woke()
        }
        .fullScreenCover(item: $app.playRequest, onDismiss: {
            let next = app.afterPlayer
            app.afterPlayer = nil
            next?()
        }) { request in
            if let client = app.client, let playback = app.playback {
                PlayerScreen(request: request, client: client, playback: playback)
            } else {
                VStack(spacing: 20) {
                    Text("Der Player konnte auf diesem Gerät nicht gestartet werden.")
                    Button("Schließen") { app.playRequest = nil }.buttonStyle(.themedProminent)
                }
            }
        }
    }
}

extension RootView {
    private static var isTelevision: Bool { UIDevice.current.userInterfaceIdiom == .tv }

    @ViewBuilder
    private func main(_ client: JellyfinClient) -> some View {
        #if DEBUG
        switch Demo.screen {
        case .detail: NavigationStack { ItemDetailView(client: client, item: Demo.movie) }
        case .series: NavigationStack { ItemDetailView(client: client, item: Demo.series) }
        case .characters: NavigationStack { ItemDetailView(client: client, item: Demo.anime) }
        case .character: CharacterSheet(character: Demo.characters[0])
        case .remote: NavigationStack { RemoteView(client: client, device: nil) }
        case .recordings: NavigationStack { RecordingsView(client: client) }
        case .wishes: NavigationStack { WishesView(client: client).navigationDestination(for: WishItem.self) { WishDetailView(client: client, item: $0) } }
        case .wish: NavigationStack { WishDetailView(client: client, item: Demo.wishes[2]) }
        case .wishConnect: NavigationStack { WishConnectView() }
        case .addons: NavigationStack { AddonsView() }
        case .plugins: NavigationStack { PluginsView(url: Demo.repoURL) }
        case .keyboard: DemoKeyboard()
        case .panelEpisodes, .panelChapters, .panelInfo, .panelCharacters, .panelSource, .panelChannels, .panelGuide:
            if let playback = app.playback { DemoPanel(playback: playback, client: client) }
        case .program: ProgramSheet(client: client, request: Demo.program)
        case .together where !Self.isTelevision: NavigationStack { TogetherView(client: client).navigationTitle("Verbinden") }
        case .search: NavigationStack { SearchView(client: client, term: "Ne") }
        case .design: NavigationStack { DesignView() }
        case .player: NavigationStack { PlayerDesignView() }
        case .figure: NavigationStack { MascotDesignView() }
        case .sources: SourcePicker(client: client, request: Demo.sourceRequest(client))
        case .remoteSource:
            SourcePicker(client: client, request: Demo.sourceRequest(client, device: app.connect.target))
        case .folder: NavigationStack { ItemGrid(client: client, parent: Demo.folder).navigationTitle(Demo.folder.title) }
        case .playlist: NavigationStack { ItemGrid(client: client, parent: Demo.playlist).navigationTitle(Demo.playlist.title) }
        case .trackers: NavigationStack { TrackersView() }
        case .trackerCode: NavigationStack { TrackerView(service: .trakt) }
        case .trackerPhone: NavigationStack { TrackerView(service: .aniList) }
        case .loginCode: LoginView(demo: client)
        // Auf dem iPhone haben die Einstellungen keinen eigenen Bereich.
        case .settings where !Self.isTelevision: NavigationStack { SettingsView().navigationTitle("Einstellungen") }
        case .controls, .menu: demoPlayer
        case .motion: Color.clear.themedPage()
        default: MainView(client: client)
        }
        #else
        MainView(client: client)
        #endif
    }
}

#if DEBUG
private struct DemoPanel: View {
    let playback: PlaybackController
    let client: JellyfinClient
    @State private var book = EpisodeBook()

    var body: some View { PlayerPanel(playback: playback, engine: playback.engine, client: client, book: book, chosen: Demo.panelTab) }
}

private struct DemoKeyboard: View {
    @State private var text = "nord"

    var body: some View { AppKeyboard(title: "Film oder Serie suchen", text: $text, isSecret: false) {} }
}

extension RootView {
    /// Bedienung des Players ohne laufenden Film.
    @ViewBuilder
    private var demoPlayer: some View {
        if let playback = app.playback {
            Group {
                if Demo.screen == .menu {
                    TrackPicker(playback: playback, engine: playback.engine)
                } else {
                    PlayerControls(playback: playback, engine: playback.engine, look: app.design.player, close: {})
                        .background { LinearGradient(colors: [.teal, .indigo, .black], startPoint: .top, endPoint: .bottom).ignoresSafeArea() }
                }
            }
        }
    }
}
#endif

private extension View {
    /// Am Apple TV steht der Name des Bereichs schon in der Leiste.
    @ViewBuilder
    func areaTitle(_ title: String) -> some View {
        #if os(tvOS)
        self
        #else
        navigationTitle(title)
        #endif
    }
}

enum AppArea: Hashable {
    case home, category(Category), libraries, discover, together, downloads, search, settings
}

/// Auf dem iPhone fünf Bereiche unten, die Einstellungen öffnet dort das Zahnrad oben rechts. Auf iPad und Apple TV ist Platz für jede Kategorie als eigenen Bereich.
struct MainView: View {
    let client: JellyfinClient

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var widthClass
    #endif

    private var symbols: TabSymbols { theme.style.spec.tabs }

    private var isWide: Bool {
        #if os(tvOS)
        true
        #else
        UIDevice.current.userInterfaceIdiom == .pad && widthClass == .regular
        #endif
    }

    var body: some View {
        @Bindable var app = app
        TabView(selection: $app.area) {
            Tab("Start", systemImage: symbols.home, value: AppArea.home) {
                page { HomeView(client: client).areaTitle("Start") }
            }
            if isWide {
                ForEach(Category.allCases) { category in
                    Tab(category.title, systemImage: category.symbol, value: AppArea.category(category)) {
                        page { CategoryPage(client: client, category: category).areaTitle(category.title) }
                    }
                }
            }
            Tab(isWide ? "Ordner" : "Mediathek", systemImage: symbols.libraries, value: AppArea.libraries) {
                page {
                    if isWide {
                        LibrariesView(client: client).areaTitle("Ordner")
                    } else {
                        LibraryHub(client: client).smallTitle("Mediathek")
                    }
                }
            }
            Tab("Erkunden", systemImage: "safari.fill", value: AppArea.discover) {
                page { DiscoverView(client: client).areaTitle("Erkunden") }
            }
            if isWide {
                Tab("Verbinden", systemImage: "airplayvideo", value: AppArea.together) {
                    page(showsBar: false) { TogetherView(client: client).areaTitle("Verbinden") }
                }
            }
            #if os(iOS)
            Tab("Downloads", systemImage: "arrow.down.circle.fill", value: AppArea.downloads) {
                page { DownloadsView(client: client).navigationTitle("Downloads") }
            }
            .badge(app.downloads.activeCount)
            #endif
            Tab("Suche", systemImage: symbols.search, value: AppArea.search) {
                page { SearchView(client: client) }
            }
            if isWide {
                Tab("Einstellungen", systemImage: symbols.settings, value: AppArea.settings) {
                    NavigationStack {
                        SettingsView().areaTitle("Einstellungen")
                            #if os(tvOS)
                            // Ohne das verlässt die Zurück-Taste hier die App. In den Unterseiten geht sie wie überall eine Seite zurück.
                            .onExitCommand { app.area = .home }
                            #endif
                    }
                }
            }
        }
        // Am Apple TV und auf dem iPad stehen die Bereiche links an der Seite.
        .tabViewStyle(.sidebarAdaptable)
        #if os(iOS)
        .task { await app.downloads.syncPositions() }
        #endif
        .task { await app.updates.look() }
        .onChange(of: isWide, initial: true) { _, isWide in
            app.hasCategoryTabs = isWide
            #if DEBUG
            if isWide, let screen = Demo.screen, [.movies, .series2, .anime, .live, .guide, .favorites].contains(screen), let category = screen.category {
                app.open(category)
            }
            #endif
            // Wird das Fenster auf dem iPad schmal, gibt es die einzelnen Kategorien unten nicht mehr.
            if !isWide, case .category(let category) = app.area { app.open(category) }
            if !isWide, app.area == .settings || app.area == .together { app.area = .home }
        }
    }

    /// „Verbinden“ zeigt Party und Geräte schon selbst, dort würde die Leiste nur etwas verdecken.
    private func page(showsBar: Bool = true, @ViewBuilder content: () -> some View) -> some View {
        NavigationStack {
            content()
            #if os(iOS)
            .toolbar {
                if !isWide {
                    ToolbarItem(placement: .topBarTrailing) {
                        NavigationLink(value: AppRoute.together) { Image(systemName: "airplayvideo") }.accessibilityLabel("Verbinden")
                    }
                    ToolbarItem(placement: .topBarTrailing) {
                        NavigationLink { SettingsView().navigationTitle("Einstellungen") } label: { Image(systemName: symbols.settings) }
                            .accessibilityLabel("Einstellungen")
                    }
                }
            }
            #endif
            .navigationDestination(for: JellyfinItem.self) { item in
                switch item.kind {
                case .collection: ItemGrid(client: client, parent: item).navigationTitle(item.title)
                case .channel: ChannelView(client: client, channel: item)
                default: ItemDetailView(client: client, item: item)
                }
            }
            .navigationDestination(for: AppRoute.self) { route in
                switch route {
                case .together: TogetherView(client: client).navigationTitle("Verbinden")
                case .remote(let device): RemoteView(client: client, device: device)
                case .recordings: RecordingsView(client: client)
                case .wishes: WishesView(client: client)
                case .traktLibrary: TraktLibraryView(client: client)
                }
            }
            .navigationDestination(for: JellyfinPerson.self) { PersonView(client: client, person: $0) }
            .navigationDestination(for: GenreLink.self) { GenreView(client: client, genre: $0.name) }
            .navigationDestination(for: DiscoverList.self) { DiscoverListView(client: client, list: $0) }
            .navigationDestination(for: DiscoverItem.self) { DiscoverDetailView(client: client, item: $0) }
            .navigationDestination(for: CatalogLink.self) { CatalogDetailView(link: $0) }
            .navigationDestination(for: AddonShelf.self) { AddonListView(client: client, shelf: $0) }
            .navigationDestination(for: CatalogList.self) { CatalogListView(list: $0) }
            .navigationDestination(for: WishList.self) { WishListView(client: client, list: $0) }
            .navigationDestination(for: WishItem.self) { WishDetailView(client: client, item: $0) }
            .safeAreaInset(edge: .bottom, spacing: 0) { if TogetherBar.isNeeded(app, showsDevices: showsBar) { TogetherBar() } }
            .animation(.easeInOut(duration: 0.25), value: TogetherBar.isNeeded(app, showsDevices: showsBar))
        }
    }
}

private extension View {
    /// Kleiner Titel, damit darunter mehr Platz bleibt.
    func smallTitle(_ title: String) -> some View {
        #if os(iOS)
        navigationTitle(title).navigationBarTitleDisplayMode(.inline)
        #else
        navigationTitle(title)
        #endif
    }
}
