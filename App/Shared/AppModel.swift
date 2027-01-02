import Foundation
import JellyfinKit
import Observation
import TrackerKit
import UIKit

struct PlayRequest: Identifiable {
    let id = UUID()
    let item: JellyfinItem
    let fromBeginning: Bool
    /// Gewählte Fassung. nil überlässt die Wahl der App.
    var versionID: String?
    /// Der Server prüft die Quelle erst beim Öffnen. Das kann Minuten dauern.
    var isPatient = false
}

/// Öffnet die Auswahl „Quelle wählen". Die Fassungen laden dabei schon.
struct SourceRequest: Identifiable {
    enum Purpose { case play, download }

    let id = UUID()
    var purpose = Purpose.play
    let item: JellyfinItem
    let fromBeginning: Bool
    let versions: Task<[JellyfinMediaSource], Error>
    /// Der Titel soll auf diesem Gerät laufen statt hier.
    var device: RemoteDevice?
    /// Er läuft dort schon, und nur die Quelle wechselt.
    var isRunning = false
    /// Sobald der Auftrag an das Gerät hinausgeht.
    var started: (() -> Void)?

    /// Fassung, die dort gerade läuft.
    var playing: String? { isRunning ? device?.playState?.mediaSourceId : nil }
}

/// QR-Code eines Fernsehers, der gerade mit der Kamera geöffnet wurde.
struct HandoverRequest: Identifiable {
    let id = UUID()
    let handover: Handover
}

/// Eine Sendung aus dem Programm, die gerade groß gezeigt wird.
struct ProgramRequest: Identifiable {
    let channel: JellyfinItem
    let program: LiveProgram
    var id: String { program.id }
}

/// Nimmt eine Antwort entgegen, auf die nur kurz gewartet wird.
@MainActor
private final class Answer {
    var versions: [JellyfinMediaSource]?
}

/// Zustand der ganzen App: Anmeldung, Einstellungen und der eine Player.
@MainActor
@Observable
final class AppModel {
    private(set) var client: JellyfinClient?
    private(set) var serverName = ""
    /// Steigt, sobald sich der Fortschritt auf dem Server geändert hat. Ansichten laden dann neu.
    private(set) var libraryVersion = 0
    var playRequest: PlayRequest?
    /// Was geschieht, sobald der Player ganz zu ist. Zwei Fenster zugleich kann iOS nicht wechseln.
    @ObservationIgnored var afterPlayer: (() -> Void)?
    var sourceRequest: SourceRequest?
    var programRequest: ProgramRequest?
    var character: AnimeCharacter?
    /// Fragt nach, bevor eine ganze Staffel oder Serie ihren Stand verliert.
    var markRequest: MarkRequest?
    /// Ein Fernseher möchte sich mit diesem Handy bei einem Dienst anmelden.
    var handover: HandoverRequest?
    /// Ob das Gerät gerade über Mobilfunk oder einen Hotspot im Netz ist.
    let network = NetworkWatch()
    /// Neuer Titel für den Player, der schon offen ist.
    private(set) var switchRequest: PlayRequest?
    /// Sender, auf den gerade umgeschaltet wurde. Sein Name steht kurz im Bild.
    private(set) var zapped: JellyfinItem?
    /// Kurze Meldung außerhalb des Players.
    private(set) var message: String?
    /// Geöffneter Bereich und, auf dem iPhone, die Kategorie in der Mediathek. nil zeigt die Ordner des Servers.
    var area = AppArea.home
    var hubCategory: Category? = .movies
    /// Bereich, in dem die Suche sucht. nil: überall.
    var searchScope: Category?
    @ObservationIgnored private var categories: [Category: CategoryModel] = [:]
    @ObservationIgnored private var liveModel: LiveModel?
    @ObservationIgnored private var recordingCenter: RecordingCenter?
    /// Startet erst, wenn das Auswahlfenster ganz zu ist. Zwei Fenster zugleich kann iOS nicht wechseln.
    private var chosenRequest: PlayRequest?
    private var isPreparing = false
    /// Steigt mit jedem Start, Stopp und Abmelden. Was noch auf den Server wartet, gilt danach nicht mehr.
    @ObservationIgnored private var turns = 0
    @ObservationIgnored private var zaps = 0

    let clientInfo: ClientInfo
    let settings = PlayerSettings()
    let design = DesignStore()
    let searches = SearchHistory()
    let titles = TitleIndex()
    let trackers = TrackerCenter()
    @ObservationIgnored private(set) lazy var discover = DiscoverCenter(trackers: trackers, titles: titles)
    @ObservationIgnored private(set) lazy var resume = ResumeCenter(trackers: trackers, discover: discover)
    let songs = SongCenter()
    let characters: CharacterCenter
    let wishes = WishCenter()
    let catalog = CatalogCenter()
    let updates = UpdateCenter()
    let addons = AddonCenter()
    /// Suche nach einer Quelle, die gerade zu sehen ist.
    var catalogSearch: CatalogSearch?
    let party: PartyCenter
    let connect: ConnectCenter
    /// nil nur, wenn die Player-Engine auf diesem Gerät nicht startet.
    let playback: PlaybackController?
    #if os(iOS)
    let downloads = DownloadCenter.shared
    #endif

    init() {
        let clientInfo = Self.makeClientInfo()
        self.clientInfo = clientInfo
        let playback = try? PlaybackController()
        self.playback = playback
        characters = CharacterCenter(version: clientInfo.version)
        party = PartyCenter(player: playback)
        connect = ConnectCenter(party: party)
        if let saved = SessionStore.load() {
            client = watched(JellyfinClient(baseURL: saved.baseURL, info: clientInfo, credentials: saved.credentials))
            serverName = saved.serverName
        }
        addons.language = { [settings] in settings.values.subtitleLanguage }
        wishes.client = { [weak self] in self?.client }
        catalog.client = { [weak self] in self?.client }
        catalog.found = { [weak self] in self?.playFound($0, isChecked: $1) }
        catalog.restart()
        playback?.recognize = { [characters] in await characters.recognize($0, client: $1) }
        updates.say = { [weak self] in self?.say($0) }
        playback?.onProgressSaved = { [weak self] in self?.libraryChanged() }
        playback?.onTracking = { [trackers] event, item, progress, client in
            trackers.report(event, item: item, progress: progress, client: client)
        }
        playback?.onNextWanted = { [weak self] in self?.leaveCredits($0) }
        settings.changed = { [weak self] _ in
            guard let self else { return }
            self.playback?.adopt(self.playbackValues)
        }
        party.opened = { [weak self] in self?.playHere($0, from: $1) }
        party.said = { [weak self] in self?.say($0) }
        connect.ordered = { [weak self] in self?.obey($0) }
        #if os(iOS)
        playback?.offline = downloads
        downloads.client = { [weak self] in self?.client }
        downloads.settings = { [settings] in settings.values }
        #endif
        #if DEBUG
        if let screen = Demo.screen {
            client = screen == .login ? nil : Demo.startServer(info: clientInfo)
            serverName = "Wohnzimmer"
            area = screen.area
            hubCategory = screen.category
            if screen == .controls || screen == .menu { playback?.showDemo(Demo.movie, chapters: Demo.chapters, client: client) }
            if let style = Demo.style {
                design.theme = .standard(for: style)
                design.player.apply(nil, app: style)
            }
            Demo.prepare(self)
            return
        }
        #endif
        openConnection()
        downloadsNeedAccount()
    }

    // MARK: - Verbinden

    /// Leitung zum Server, über die andere Geräte und die Watch Party diese App erreichen.
    func openConnection() { connect.open(client, allowsControl: settings.values.allowsControl) }

    /// Zurück aus dem Hintergrund.
    func woke() {
        connect.woke()
        party.woke()
    }

    func say(_ text: String) {
        if playRequest != nil {
            playback?.say(text)
            return
        }
        message = text
        Task {
            try? await Task.sleep(for: .seconds(5))
            if message == text { message = nil }
        }
    }

    private func obey(_ order: RemoteOrder) {
        guard let client, let playback else { return }
        let isWatching = playRequest != nil
        switch order {
        case .play(let ids, let start, let version, let index):
            turns += 1
            let turn = turns
            Task {
                guard let item = try? await client.item(ids[min(max(index, 0), ids.count - 1)]), turn == turns else { return }
                playHere(item, from: start ?? 0, version: version)
            }
        case .playstate(let command, let seconds):
            if command == "Stop" { turns += 1 }
            guard isWatching else { return }
            switch command {
            case "PlayPause": playback.togglePause()
            case "Pause": playback.setPaused(true)
            case "Unpause": playback.setPaused(false)
            case "Stop": playRequest = nil
            case "Seek": if let seconds { playback.seek(to: seconds) }
            case "NextTrack": playNext()
            case "PreviousTrack": playback.seek(to: 0)
            case "Rewind": playback.skip(-Double(design.player.skipSeconds))
            case "FastForward": playback.skip(Double(design.player.skipSeconds))
            default: break
            }
        case .general(let name, let arguments):
            let index = arguments["index"].flatMap(Int.init)
            switch name {
            case "SetVolume": if let volume = arguments["volume"].flatMap(Int.init) { playback.setVolume(volume) }
            case "VolumeUp": playback.setVolume(playback.volume + 5)
            case "VolumeDown": playback.setVolume(playback.volume - 5)
            case "ToggleMute": playback.setMuted(!playback.isMuted)
            case "Mute": playback.setMuted(true)
            case "Unmute": playback.setMuted(false)
            case "SetAudioStreamIndex": if let index { playback.selectStream(index, isAudio: true) }
            case "SetSubtitleStreamIndex": if let index { playback.selectStream(index, isAudio: false) }
            // Wie CH+ auf einer Fernbedienung: ein Programmplatz höher, also in der Liste eins weiter runter.
            case "ChannelUp": zap(1)
            case "ChannelDown": zap(-1)
            case "DisplayMessage":
                guard let text = arguments["text"] else { return }
                if arguments["header"] == Handover.header {
                    trackers.receive(text)
                } else if arguments["header"] == PluuuOrder.header {
                    if let wish = PluuuOrder.read(text) { obey(wish, client, playback) }
                } else if arguments["header"] == RemoteReport.header {
                    if let report = RemoteReport.read(text) { connect.receive(report) }
                } else {
                    say(text)
                }
            case "Back":
                turns += 1
                playRequest = nil
            case "GoHome": show(.home)
            case "GoToSearch": show(.search)
            case "GoToSettings": if hasCategoryTabs { show(.settings) }
            default: break
            }
        }
    }

    private func obey(_ order: PluuuOrder, _ client: JellyfinClient, _ playback: PlaybackController) {
        let isWatching = playRequest != nil
        switch order {
        case .layout(let layout):
            settings.values.shape.layout = layout
            say("Lautsprecher: \(layout.title)")
        case .quality(let quality):
            watchQuality = quality
            if isWatching { Task { await playback.setQuality(quality) } }
            say("Qualität: \(quality.title)")
        case .upscaling(let id):
            guard let wanted = Upscaling(rawValue: id) else { return }
            say("Hochskalieren: \(wanted.title)")
            guard isWatching, wanted != .off else {
                settings.values.upscaling = wanted
                if isWatching { Task { await playback.setUpscaling(wanted) } }
                return
            }
            Task {
                await playback.setUpscaling(wanted)
                // Erst merken, wenn der Film damit wirklich läuft. Sonst hinge jeder weitere Film beim Start.
                try? await Task.sleep(for: .seconds(25))
                if playback.upscaling == wanted, playback.upscalingProblem == nil { settings.values.upscaling = wanted }
            }
        case .audio(let id): if isWatching { playback.selectReported(id, isAudio: true) }
        case .subtitles(let id): if isWatching { playback.selectReported(id, isAudio: false) }
        case .report(let asker):
            guard isWatching, let report = playback.report(for: client.info.deviceId) else { return }
            Task {
                guard let device = try? await client.devices().first(where: { $0.deviceId == asker }) else { return }
                try? await client.answer(report, to: device)
            }
        }
    }

    private func show(_ area: AppArea) {
        turns += 1
        closeSheets()
        playRequest = nil
        self.area = area
    }

    private func closeSheets() { (sourceRequest, programRequest, character, handover, catalogSearch) = (nil, nil, nil, nil, nil) }

    // MARK: - Abspielen ohne Umweg

    /// Spielt hier ab, ohne zu fragen, zum Beispiel weil ein anderes Gerät es so möchte.
    func playHere(_ item: JellyfinItem, from seconds: Double, version: String? = nil) {
        var item = item
        var state = item.userData ?? JellyfinItem.UserData()
        state.playbackPositionTicks = Ticks.from(seconds: seconds)
        item.userData = state
        present(PlayRequest(item: item, fromBeginning: seconds < 1, versionID: version))
    }

    private func present(_ request: PlayRequest) {
        turns += 1
        if playRequest != nil {
            switchRequest = request
        } else if sourceRequest != nil || programRequest != nil || character != nil || handover != nil || catalogSearch != nil {
            // Zwei Fenster zugleich kann iOS nicht wechseln. Der Player kommt, sobald das andere zu ist.
            chosenRequest = request
            closeSheets()
        } else {
            playRequest = request
        }
    }

    func playNext() {
        if party.next() { return }
        let turn = turns
        Task {
            guard let next = await playback?.nextEpisode(), turn == turns, playRequest != nil else { return }
            // Zufällig ausgewählte Titel beginnen vorn, die nächste Folge an der gemerkten Stelle.
            present(PlayRequest(item: resume.apply(to: next), fromBeginning: playback?.mix?.contains(next.id) == true))
        }
    }

    /// Statt des Abspanns die nächste Folge. Gibt es keine mehr, geht es ans Ende.
    private func leaveCredits(_ part: SkipPart) {
        let item = playback?.item?.id
        // Von selbst übersprungen gilt am Ende dasselbe wie sonst: Einschlaf-Timer und die Frage, ob noch jemand zuschaut.
        if !party.isActive, sleep.map({ $0.until == nil }) == true || settings.values.outro == .automatic {
            playback?.seek(to: part.end)
            return
        }
        Task {
            if await playback?.nextEpisode() != nil { playNext() } else if playback?.item?.id == item { playback?.seek(to: part.end) }
        }
    }

    /// Schaltet auf einen Sender aus der Liste im Player.
    func tune(_ channel: JellyfinItem) {
        guard let client, channel.id != playback?.item?.id else { return }
        zaps += 1
        zapped = nil
        needProgram(on: channel)
        present(PlayRequest(item: live(for: client).withProgram(channel), fromBeginning: true))
    }

    /// Wechselt im Player zu einer Folge, in der Watch Party für alle.
    func playEpisode(_ episode: JellyfinItem) {
        guard episode.id != playback?.item?.id else { return }
        let item = resume.apply(to: episode)
        if party.isActive { party.play(item, from: item.resumeSeconds) } else { present(PlayRequest(item: item, fromBeginning: false)) }
    }

    /// Nächster oder voriger Sender, in der Reihenfolge der Senderliste. 1: eins weiter runter, -1: eins hoch.
    func zap(_ step: Int) {
        guard let client, let channel = playback?.item, channel.kind == .channel else { return }
        let live = self.live(for: client)
        zaps += 1
        if live.channels?.contains(where: { $0.id == channel.id }) != true, live.isLoading || live.channels?.isEmpty != false {
            // Ein anderes Gerät kann einen Sender öffnen, bevor hier je eine Liste geladen wurde. Der Tastendruck gilt dann, sobald sie da ist, falls noch derselbe
            // Sender läuft.
            let wish = zaps
            Task {
                await live.waitForList(with: channel.id)
                guard live.channels?.contains(where: { $0.id == channel.id }) == true, wish == zaps, playRequest != nil, playback?.item?.id == channel.id else { return }
                zap(step)
            }
            return
        }
        guard let next = live.neighbor(of: zapped?.id ?? channel.id, step) else { return live.open() }
        needProgram(on: next)
        zapped = next
        present(PlayRequest(item: live.withProgram(next), fromBeginning: true))
        Task {
            try? await Task.sleep(for: .seconds(5))
            if zapped?.id == next.id { zapped = nil }
        }
    }

    /// Lässt den Film auf einem anderen Gerät weiterlaufen, an derselben Stelle.
    func handOver(to device: RemoteDevice) {
        guard let item = playback?.item, let position = playback?.position else { return }
        let source = playback?.plan?.source.id, version = item.kind == .channel || AddonLibrary.ownsFile(source) ? nil : source
        connect.choose(device)
        connect.play(item, from: item.kind == .channel ? 0 : position, version: version)
        playRequest = nil
    }

    // MARK: - Kategorien

    func model(for category: Category, client: JellyfinClient) -> CategoryModel {
        if let known = categories[category] { return known }
        let model = CategoryModel(category: category, client: client)
        categories[category] = model
        return model
    }

    func live(for client: JellyfinClient) -> LiveModel {
        if let liveModel { return liveModel }
        let model = LiveModel(client: client)
        liveModel = model
        return model
    }

    func recordings(for client: JellyfinClient) -> RecordingCenter {
        if let recordingCenter { return recordingCenter }
        let center = RecordingCenter(client: client)
        recordingCenter = center
        return center
    }

    /// Was auf einem Sender gerade läuft, auch wenn er schon seit Stunden an ist.
    func program(on channel: JellyfinItem, at now: Date = .now) -> LiveProgram? {
        if let known = liveModel?.current(on: channel.id, at: now) { return known }
        guard let program = channel.currentProgram, program.end.map({ $0 > now }) ?? true else { return nil }
        return program
    }

    func nextProgram(on channel: JellyfinItem, after now: Date = .now) -> LiveProgram? { liveModel?.next(on: channel.id, after: now) }

    /// Holt das Programm für den Sender, der im Player läuft.
    func needProgram(on channel: JellyfinItem) {
        guard let client, channel.kind == .channel else { return }
        live(for: client).need([channel.id], from: .now, to: .now.addingTimeInterval(10800))
    }

    /// Öffnet eine Kategorie: auf dem iPhone in der Mediathek, auf großen Bildschirmen als eigenen Bereich.
    func open(_ category: Category) {
        hubCategory = category
        area = hasCategoryTabs ? .category(category) : .libraries
    }

    var hasCategoryTabs = false

    func search(in category: Category) {
        searchScope = category
        area = .search
    }

    private func forgetLibrary() {
        turns += 1
        categories = [:]
        liveModel = nil
        recordingCenter = nil
        titles.close()
        resume.forget()
        catalogSearch = nil
        area = .home
        searchScope = nil
    }

    // MARK: - Anmeldung

    func signedIn(_ client: JellyfinClient, serverName: String) {
        guard let credentials = client.credentials else { return }
        forgetLibrary()
        let session = SavedSession(baseURL: client.baseURL, serverName: serverName, credentials: credentials)
        SessionStore.save(session)
        SessionStore.remember(session)
        self.serverName = serverName
        self.client = watched(client)
        catalog.restart()
        openConnection()
        downloadsNeedAccount()
    }

    private var session: SavedSession? {
        guard let client, let credentials = client.credentials else { return nil }
        return SavedSession(baseURL: client.baseURL, serverName: serverName, credentials: credentials)
    }

    /// Meldet ein gemerktes Konto an.
    func use(_ account: SavedSession) {
        signedIn(JellyfinClient(baseURL: account.baseURL, info: clientInfo, credentials: account.credentials), serverName: account.serverName)
    }

    /// Zur Auswahl der Konten. Dieses bleibt gemerkt und auf dem Server angemeldet.
    func changeAccount() {
        // Wer sich vor dieser Fassung angemeldet hat, steht noch nicht in der Liste.
        if let session { SessionStore.remember(session) }
        leave()
        Task { await party.leave() }
    }

    func signOut() {
        let oldClient = client
        if let session { SessionStore.forget(session) }
        leave()
        Task {
            await party.leave()
            try? await oldClient?.signOut()
        }
    }

    private func leave() {
        playback?.mix = nil
        SessionStore.delete()
        DiskCache.clear()
        forgetLibrary()
        wishes.forget()
        client = nil
        _ = addons.attach(to: nil)
        catalog.restart()
        serverName = ""
        openConnection()
        downloadsNeedAccount()
    }

    /// Geladenes gehört einem Konto. Nach einem Wechsel zählt nur noch das neue.
    private func downloadsNeedAccount() {
        #if os(iOS)
        downloads.sessionChanged()
        #endif
    }

    // MARK: - Abgelaufene Anmeldung

    @ObservationIgnored private var isCheckingSession = false
    /// Warum man wieder bei der Anmeldung steht. Nur für das nächste Öffnen der Seite.
    @ObservationIgnored private var loginNotice: String?

    func takeLoginNotice() -> String? {
        defer { loginNotice = nil }
        return loginNotice
    }

    private func watched(_ client: JellyfinClient) -> JellyfinClient {
        var client = client
        client.refused = { [weak self] in Task { @MainActor in self?.checkSession() } }
        client.addons = addons.attach(to: client)
        return client
    }

    /// Lehnt der Server das Token überall ab, geht es zurück zur Anmeldung.
    private func checkSession() {
        guard let client, !isCheckingSession else { return }
        isCheckingSession = true
        Task {
            let isOver = await client.isSignedOut()
            isCheckingSession = false
            guard isOver, let session, session.credentials.accessToken == client.credentials?.accessToken else { return }
            SessionStore.forget(session)
            loginNotice = "Deine Anmeldung gilt nicht mehr. Melde dich bitte neu an."
            playRequest = nil
            closeSheets()
            leave()
            await party.leave()
        }
    }

    /// Hält den Film von selbst an. Gilt über mehrere Folgen hinweg, bis er abläuft oder der Player zugeht.
    var sleep: SleepTimer?
    @ObservationIgnored var there = StillThere(limit: 0)

    /// Spielt eine ganze Serie oder Mediathek in zufälliger Reihenfolge.
    func shuffle(in parentId: String?, types: [String]) {
        guard let client else { return }
        let turn = turns
        Task {
            do {
                let found = try await client.shuffled(in: parentId, types: types)
                guard turn == turns else { return }
                guard let first = found.first else { return say("Hier gibt es nichts zum Abspielen.") }
                play(first, fromBeginning: true)
                playback?.mix = Mix(found)
            } catch {
                if !error.isCancellation { say(error.localizedDescription) }
            }
        }
    }

    // MARK: - Entdecken

    /// Beim Entdecken gehört deutscher Ton dazu, solange niemand eine andere Sprache gewählt hat.
    var playbackValues: PlayerSettings.Values {
        var values = settings.values
        if catalog.isOn, values.audioLanguage.isEmpty { values.audioLanguage = "de" }
        values.quality = watchQuality
        return values
    }

    /// Qualität, die gerade gilt: im Mobilfunk die für unterwegs, falls eine eingestellt ist.
    var watchQuality: StreamQuality {
        get { usesMobileQuality ? settings.values.mobileQuality ?? settings.values.quality : settings.values.quality }
        set { if usesMobileQuality { settings.values.mobileQuality = newValue } else { settings.values.quality = newValue } }
    }

    private var usesMobileQuality: Bool { network.isMobile && settings.values.mobileQuality != nil }

    /// Sucht eine Quelle zu einem Titel aus dem Katalog und zeigt dabei, wie weit der Server ist.
    func playFromCatalog(_ item: CatalogItem, season: Int? = nil, episode: Int? = nil) {
        catalog.play(item, season: season, episode: episode)
        catalogSearch = catalog.current
    }

    func playFromCatalog(_ item: CatalogItem, _ episode: CatalogEpisode) { playFromCatalog(item, season: episode.season, episode: episode.episode) }

    /// Wer das Fenster schließt, wartet nicht mehr.
    func catalogClosed() {
        // Bei „Noch einmal versuchen“ wechselt nur der Inhalt des Fensters.
        if catalogSearch == nil { catalog.current?.cancel() }
        startChosenSource()
    }

    /// Spielt, was die Servererweiterung gefunden hat, ohne noch einmal nachzufragen.
    private func playFound(_ item: JellyfinItem, isChecked: Bool) {
        libraryChanged()
        playback?.mix = nil
        if connect.target != nil || party.isActive {
            catalogSearch = nil
            return play(item)
        }
        present(PlayRequest(item: resume.apply(to: item), fromBeginning: false, isPatient: !isChecked))
    }

    /// Spielt eine Liste der Reihe nach.
    func playAll(_ items: [JellyfinItem]) {
        guard let first = items.first else { return }
        play(first, fromBeginning: true)
        playback?.mix = Mix(items)
    }

    // MARK: - Gesehen und Favoriten

    func setPlayed(_ isPlayed: Bool, _ item: JellyfinItem) {
        let request = MarkRequest(title: item.title, ids: [item.id], isPlayed: isPlayed)
        if item.kind == .series || item.kind == .season { markRequest = request } else { mark(request) }
    }

    func mark(_ request: MarkRequest) {
        change { client in for id in request.ids { try await client.setPlayed(request.isPlayed, itemId: id) } }
    }

    func setFavorite(_ isFavorite: Bool, _ item: JellyfinItem) {
        change { try await $0.setFavorite(isFavorite, itemId: item.id) }
    }

    private func change(_ work: @escaping (JellyfinClient) async throws -> Void) {
        guard let client else { return }
        Task {
            do { try await work(client) } catch {
                if !error.isCancellation { say("Das hat nicht geklappt: \(error.localizedDescription)") }
            }
            // Auch nach einem Fehler: Ein Teil der Folgen kann schon markiert sein.
            if client.credentials == self.client?.credentials { libraryChanged() }
        }
    }

    func play(_ item: JellyfinItem, fromBeginning: Bool = false) {
        // Wer selbst etwas auswählt, will die zufällige Reihenfolge nicht mehr.
        playback?.mix = nil
        let item = resume.apply(to: item)
        // Andere Geräte fragen den Server nach dem Titel, und der kennt ihn nicht.
        if AddonLibrary.owns(item.id), connect.target != nil || party.isActive { return say("Titel aus Add-ons laufen nur auf diesem Gerät. Trenne dafür erst die Verbindung.") }
        // Verbunden mit einem anderen Gerät läuft der Titel dort, in einer Watch Party bei allen zugleich.
        let start = fromBeginning ? 0 : item.resumeSeconds
        if let device = connect.target { return play(item, on: device, fromBeginning: fromBeginning) }
        if party.isActive, item.kind != .channel { return party.play(item, from: start) }
        // Sender haben nur eine Quelle, und Geladenes braucht keine.
        var asks = settings.values.sourceChoice != .never && item.kind != .channel
        #if os(iOS)
        if downloads.isFinished(item.id) { asks = false }
        #endif
        guard asks else {
            present(PlayRequest(item: item, fromBeginning: fromBeginning))
            return
        }
        findVersions(of: item, purpose: .play, always: settings.values.sourceChoice == .always, fromBeginning: fromBeginning)
    }

    /// Spielt auf dem verbundenen Gerät ab. Gibt es mehrere Quellen, lässt sich vorher eine auswählen, genau wie hier.
    func play(_ item: JellyfinItem, on device: RemoteDevice, fromBeginning: Bool = false, started: (() -> Void)? = nil) {
        guard settings.values.sourceChoice != .never, item.kind != .channel else {
            connect.play(item, from: fromBeginning ? 0 : item.resumeSeconds)
            started?()
            return
        }
        findVersions(of: item, purpose: .play, always: settings.values.sourceChoice == .always, fromBeginning: fromBeginning, device: device, started: started)
    }

    /// Andere Quelle für das, was auf dem verbundenen Gerät gerade läuft. Es geht dort an derselben Stelle weiter.
    func changeSource(on device: RemoteDevice) {
        guard let item = device.nowPlayingItem else { return }
        findVersions(of: item, purpose: .play, always: true, device: device, isRunning: true)
    }

    #if os(iOS)
    func download(_ item: JellyfinItem) {
        guard settings.values.downloadQuality == .ask else { return downloads.add(item) }
        findVersions(of: item, purpose: .download, always: false)
    }
    #endif

    /// Holt die Fassungen und fragt nur nach, wenn es etwas zu wählen gibt.
    private func findVersions(
        of item: JellyfinItem, purpose: SourceRequest.Purpose, always: Bool, fromBeginning: Bool = false,
        device: RemoteDevice? = nil, isRunning: Bool = false, started: (() -> Void)? = nil
    ) {
        guard let client, !isPreparing else { return }
        isPreparing = true
        if purpose == .play { turns += 1 }
        let turn = turns
        let versions = Task { try await client.files(of: item) }
        let answer = Answer()
        Task { answer.versions = try? await versions.value }
        Task {
            // Antwortet der Server sofort und gibt es nur eine Fassung, startet der Film ohne Umweg.
            for _ in 0 ..< 12 where answer.versions == nil { try? await Task.sleep(for: .milliseconds(50)) }
            isPreparing = false
            // Inzwischen kam ein neuerer Wunsch oder die Abmeldung.
            guard purpose == .download || turn == turns else { return }
            let request = SourceRequest(
                purpose: purpose, item: item, fromBeginning: fromBeginning, versions: versions, device: device, isRunning: isRunning, started: started
            )
            guard let found = answer.versions, found.count < 2, !always else {
                sourceRequest = request
                return
            }
            #if os(iOS)
            if purpose == .download { return downloads.add(found.first?.owner ?? item, version: found.first) }
            #endif
            if device != nil { return send(found.first, for: request) }
            let owner = found.first?.owner
            playRequest = PlayRequest(item: owner ?? item, fromBeginning: fromBeginning, versionID: owner == nil && !AddonLibrary.ownsFile(found.first?.id) ? nil : found.first?.id, isPatient: catalog.isOn && found.first?.isUnchecked == true && !AddonLibrary.ownsFile(found.first?.id))
        }
    }

    func choose(_ version: JellyfinMediaSource?, for request: SourceRequest) {
        #if os(iOS)
        if request.purpose == .download {
            downloads.add(version?.owner ?? request.item, version: version)
            sourceRequest = nil
            return
        }
        #endif
        if request.device != nil {
            sourceRequest = nil
            return send(version, for: request)
        }
        chosenRequest = PlayRequest(item: version?.owner ?? request.item, fromBeginning: request.fromBeginning, versionID: version?.id, isPatient: catalog.isOn && version?.isUnchecked == true && !AddonLibrary.ownsFile(version?.id))
        sourceRequest = nil
    }

    /// Bestellt den Titel auf dem anderen Gerät.
    private func send(_ version: JellyfinMediaSource?, for request: SourceRequest) {
        // Wer inzwischen ein anderes Gerät gewählt oder die Verbindung getrennt hat, meint diesen Auftrag nicht mehr.
        guard let device = request.device, connect.target?.isSame(as: device) == true else { return }
        if AddonLibrary.ownsFile(version?.id) { return say("Quellen aus Add-ons laufen nur auf diesem Gerät.") }
        // Läuft diese Quelle dort schon, soll der Film nicht neu beginnen.
        if request.isRunning, version == nil || version?.id == request.playing { return }
        let start = request.isRunning ? connect.position() : request.fromBeginning ? 0 : request.item.resumeSeconds
        connect.play(version?.owner ?? request.item, from: start, version: version?.id)
        request.started?()
    }

    func startChosenSource() {
        guard let chosenRequest else { return }
        playRequest = chosenRequest
        self.chosenRequest = nil
    }

    func libraryChanged() {
        libraryVersion += 1
    }

    private static func makeClientInfo() -> ClientInfo {
        let defaults = UserDefaults.standard
        let deviceId = defaults.string(forKey: "deviceId") ?? UUID().uuidString
        defaults.set(deviceId, forKey: "deviceId")
        return ClientInfo(
            client: "Pluuu Player",
            device: UIDevice.current.name,
            deviceId: deviceId,
            version: Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0"
        )
    }
}

/// Ganze Staffel oder Serie als gesehen oder ungesehen markieren.
struct MarkRequest: Identifiable {
    let id = UUID()
    let title: String
    let ids: [String]
    let isPlayed: Bool

    var question: String { isPlayed ? "Als gesehen markieren?" : "Als ungesehen markieren?" }
    var message: String { "Das gilt für alle Folgen: \(title). Gemerkte Stellen gehen dabei verloren." }
}
