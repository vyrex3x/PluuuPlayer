import AetherEngine
import AVFoundation
import Combine
import Foundation
import JellyfinKit
import MediaPlayer
import TrackerKit
import UIKit
#if os(tvOS)
import AVKit
#endif

/// Was der Player über geladene Titel wissen muss.
@MainActor
protocol OfflineLibrary: AnyObject {
    func plan(for item: JellyfinItem) -> PlaybackPlan?
    /// Stelle, die der Server noch nicht kennt.
    func position(of item: JellyfinItem) -> Double?
    /// - Returns: Kennung dieses Standes für `markSynced`.
    func remember(_ position: Double, of duration: Double, for item: JellyfinItem, client: JellyfinClient) -> String?
    func markSynced(_ itemId: String, client: JellyfinClient, revision: String?)
    func episode(after item: JellyfinItem) -> JellyfinItem?
}

/// Verbindet Jellyfin mit der Player-Engine: startet Titel, meldet den Fortschritt und räumt auf.
/// Es gibt eine Instanz für die gesamte Laufzeit der App, so wie AetherEngine es verlangt.
@MainActor
final class PlaybackController: ObservableObject {
    let engine: AetherEngine
    var onProgressSaved: (() -> Void)?
    /// Start, Pause und Stopp für die Tracker, mit dem Fortschritt in Prozent.
    var onTracking: ((TrackingEvent, JellyfinItem, Double, JellyfinClient) -> Void)?
    private var lastTracked = TrackingEvent.stop
    var wishes: ((PlayerWish) -> Bool)?
    var startsPaused = false
    /// Ob der Film nach dem letzten Befehl der App stehen müsste. Weicht der Player davon ab, war es das Kontrollzentrum oder ein Kopfhörer.
    private var expectsPause = false
    private var soon: Task<Void, Never>?
    /// Geladene Titel spielt die App ohne Server. Diese Anbindung liefert Datei, Stelle und nächste Folge.
    var offline: OfflineLibrary?
    private var liveRetries = 0
    private var revivedAt = Date.distantPast
    /// Sender, den der Server für uns geöffnet hat, der aber noch nicht läuft. Läuft er, gibt ihn der Server mit der letzten Meldung frei.
    private var openChannel: String?
    /// Fertig, sobald der Server die letzte Stelle kennt und der alte Sender wieder frei ist.
    private var released: Task<Void, Never>?

    @Published private(set) var item: JellyfinItem?
    @Published private(set) var plan: PlaybackPlan?
    /// Alles, was der Server zum laufenden Titel weiß. Kommt kurz nach dem Start.
    @Published private(set) var details: JellyfinItem?
    /// Alle Quellen des Titels. Ist eine gewählt, nennt der Server beim Abspielen nur noch diese, die ganze Liste steht dann in den Angaben zum Titel.
    var versions: [JellyfinMediaSource] {
        let offered = plan?.versions ?? [], all = details?.mediaSources ?? []
        return !AddonLibrary.ownsFile(plan?.source.id) && all.count > offered.count ? all : offered
    }
    /// Kapitel vom Server, sonst aus der Datei. Gibt es keine, stehen hier feste Abschnitte.
    @Published private(set) var chapters: [Chapter] = []
    @Published private(set) var hasChapters = false
    private var fileChapters: [(start: Double, name: String?, image: URL?)] = []
    /// Der Weg, über den der Film gerade läuft.
    @Published private(set) var active: StreamCandidate?
    @Published private(set) var selection = TranscodeSelection()
    @Published private(set) var failure: String?
    /// Kurzer Hinweis über dem Bild, zum Beispiel wenn Spulen nicht geht.
    @Published private(set) var notice: String?
    @Published private(set) var isFinished = false
    @Published private(set) var upscaling = Upscaling.off
    /// Erkennt Anime auch an der Mediathek oder über AniList, siehe `CharacterCenter.recognize`.
    var recognize: @MainActor (JellyfinItem, JellyfinClient) async -> JellyfinItem = { await $1.recognized($0) }
    /// Dann gibt es im Player den Knopf „Charaktere“.
    @Published private(set) var isAnime = false
    /// Warum das gewählte Hochskalieren zurückgenommen wurde.
    @Published private(set) var upscalingProblem: String?
    private var upscalingGuard: Task<Void, Never>?
    @Published private(set) var audioOutput = AudioOutput()
    /// Wohin der Ton geht. Danach richtet sich, ob TrueHD und DTS ohne Verlust hinausgehen.
    @Published private(set) var audioRoute = AudioRoute(kind: .other, channels: 0)
    private var audioPlan: AudioPlan { shape.adjust(audioOutput).plan(for: audioRoute) }
    /// Lautsprecher, Stimmen und Nachtmodus.
    @Published private(set) var shape = AudioShape()
    @Published private(set) var passthrough = Passthrough.off
    /// Intro, Rückblick und Abspann, vom Server oder aus den Namen der Kapitel.
    private var parts: [SkipPart] = []
    private var serverParts: [SkipPart] = []
    private var skipped: Set<SkipPart> = []
    private var skipWatch: Task<Void, Never>?
    /// Der Teil, den man gerade überspringen kann.
    @Published private(set) var skippable: SkipPart?
    /// Hinter dem Abspann kommt die nächste Folge.
    var onNextWanted: ((SkipPart) -> Void)?
    private var routeChanges: AnyCancellable?
    @Published private(set) var quality = StreamQuality.original
    @Published private(set) var buffer = BufferSize.normal
    /// Lautstärke in der App von 0 bis 100. Die des Geräts darf iOS keiner App überlassen.
    @Published private(set) var volume = 100
    @Published private(set) var isMuted = false
    /// Die Engine verrät ihr Tempo nicht. Sie setzt es bei jedem neuen Titel auf 1 zurück, `open` auch hier.
    @Published private(set) var speed: Float = 1
    #if os(iOS)
    @Published private(set) var isPictureInPicturePossible = false
    private let pictureInPicture: PictureInPictureSession
    #endif

    private var settings = PlayerSettings.Values()
    private var client: JellyfinClient?
    /// Zählt jeden Start und Stopp mit. So erkennt ein laufender Start, dass er überholt ist.
    private var generation = 0
    private var hasReportedStart = false
    private var progressTask: Task<Void, Never>?
    private let reports = ReportLine()
    private var subscriptions: Set<AnyCancellable> = []
    private var noticeTask: Task<Void, Never>?
    /// Beim Durchprobieren der Quellen sind einzelne Fehler normal und werden nicht gezeigt.
    private var isOpening = false

    init() throws {
        let engine = try AetherEngine()
        #if os(tvOS)
        // Erst danach nennt der Apple TV, wie viele Kanäle am Ausgang ankommen. Eingeschaltet wird der Ton erst mit dem Film, das übernimmt die Engine.
        Task.detached {
            let session = AVAudioSession.sharedInstance()
            try? session.setCategory(.playback, mode: .moviePlayback, policy: .default)
            try? session.setSupportsMultichannelContent(true)
        }
        #endif
        // Die App zeigt die Videofläche selbst an, ohne AVPlayerViewController. Tonsitzung und
        // Sperrbildschirm muss deshalb die Engine übernehmen.
        engine.nativeAudioSessionActivationEnabled = true
        engine.deactivatesAudioSessionOnStop = true
        engine.ownsVideoNowPlayingSession = true
        engine.ownsVideoNowPlayingCommands = true
        engine.ownsSoftwareNowPlaying = true
        self.engine = engine
        #if os(iOS)
        pictureInPicture = PictureInPictureSession(engine: engine)
        pictureInPicture.canStartAutomaticallyFromInline = true
        // Der Player bleibt unter dem Bild-in-Bild-Fenster geöffnet, es gibt nichts wiederherzustellen.
        pictureInPicture.onRestoreUserInterface = { done in done(true) }
        pictureInPicture.$isPossible.assign(to: &$isPictureInPicturePossible)
        #endif
        engine.$state.dropFirst()
            .sink { [weak self] state in self?.stateChanged(state) }
            .store(in: &subscriptions)
        engine.seekEvents
            .sink { [weak self] event in
                if case .rejected(.sourceNotSeekable) = event.outcome { self?.showSeekNotice() }
            }
            .store(in: &subscriptions)
        // Beide melden sich kurz vor der Änderung, deshalb zählt der mitgelieferte Wert.
        engine.$mediaChapters
            .sink { [weak self] found in
                self?.fileChapters = found.map { ($0.startSeconds, $0.name, nil) }
                self?.updateChapters()
            }
            .store(in: &subscriptions)
        engine.$hasFirstFrameReadyForDisplay.removeDuplicates()
            .sink { [weak self] _ in self?.updateChapters() }
            .store(in: &subscriptions)
        routeChanges = NotificationCenter.default.publisher(for: AVAudioSession.routeChangeNotification)
            .debounce(for: .seconds(1), scheduler: DispatchQueue.main)
            .sink { [weak self] _ in self?.audioRouteMayHaveChanged() }
        engine.liveSourceReset
            .sink { [weak self] in self?.reviveChannel() }
            .store(in: &subscriptions)
    }

    /// Die Qualität wurde gerade umgestellt. Sobald es läuft, steht da, was daraus wurde.
    private var asksAboutQuality = false

    /// Der Server prüft die Quelle erst, wenn sie jemand öffnet.
    @ObservationIgnored private var isPatient = false

    // MARK: - Starten und stoppen

    func start(
        _ item: JellyfinItem, version: String? = nil, client: JellyfinClient, settings: PlayerSettings.Values,
        fromBeginning: Bool, isPatient: Bool = false
    ) async {
        // Die nächste Folge läuft möglichst in derselben Qualität und Sprache weiter.
        let previous = item.seriesId != nil && item.seriesId == self.item?.seriesId ? plan?.source : nil
        track(.stop)
        finishReporting()
        // Ab hier gilt nur noch dieser Start, auch wenn ein früherer noch auf den Server wartet.
        generation += 1
        let current = generation
        isFinished = false
        upscalingProblem = nil
        pausedAt = nil
        audioDelay = 0
        setSubtitleDelay(0)
        EngineNotes.shared.start()
        self.client = client
        self.item = item
        self.settings = settings
        self.isPatient = isPatient
        loadDetails(of: item, client: client)
        findAnime(item, client: client)
        audioOutput = settings.audioOutput
        (shape, passthrough) = (settings.shape, settings.passthrough)
        learnRoute()
        quality = settings.quality
        buffer = settings.buffer
        liveRetries = 0
        let local = version == nil ? offline?.plan(for: item) : nil
        // Ohne Verbindung würde die Frage nach dem Genre der Serie nur aufhalten.
        upscaling = settings.upscaling
        if local == nil {
            let preferred = await preferredUpscaling(for: item, client: client, settings: settings)
            guard current == generation, !Task.isCancelled else { return }
            upscaling = preferred
        }
        let resume = (local == nil ? nil : offline?.position(of: item)) ?? item.resumeSeconds
        await open(
            version: version, like: previous, selection: TranscodeSelection(), at: fromBeginning ? 0 : resume, local: local
        )
    }

    /// Bei Folgen weiß oft nur die Serie, ob es ein Anime ist.
    private func findAnime(_ item: JellyfinItem, client: JellyfinClient) {
        isAnime = item.kind != .channel && item.isAnime
        guard !isAnime, item.kind != .channel else { return }
        Task { [weak self, recognize] in
            guard let whole = try? await client.item(item.seriesId ?? item.id), await recognize(whole, client).isAnime, let self, self.item?.id == item.id else { return }
            self.isAnime = true
        }
    }

    /// Beschreibung, Rollen und Kapitel. Listen liefern das nicht mit, und der Film soll nicht darauf warten.
    private func loadDetails(of item: JellyfinItem, client: JellyfinClient) {
        (details, chapters, hasChapters, fileChapters) = (nil, [], false, [])
        (parts, serverParts, skipped, skippable) = ([], [], [], nil)
        guard item.kind != .channel else { return }
        Task {
            let found = await client.skipParts(of: item)
            guard self.item?.id == item.id else { return }
            serverParts = found
            updateParts()
        }
        skipWatch?.cancel()
        skipWatch = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(500))
                guard !Task.isCancelled, let self else { return }
                self.watchParts()
            }
        }
        Task {
            guard let found = try? await client.item(item.id), self.item?.id == item.id else { return }
            details = found
            updateChapters()
        }
    }

    private func updateChapters() {
        guard item != nil, !isLive else {
            if !chapters.isEmpty { (chapters, hasChapters) = ([], false) }
            return
        }
        var found = details.flatMap { client?.chapters(of: $0, duration: duration) } ?? []
        if found.isEmpty { found = Chapters.tidy(fileChapters, duration: duration) }
        let isReal = !found.isEmpty
        if !isReal { found = Chapters.sections(duration: duration) }
        if found != chapters { chapters = found }
        if isReal != hasChapters { hasChapters = isReal }
        updateParts()
    }

    // MARK: - Intro und Abspann

    private func updateParts() { parts = !serverParts.isEmpty ? serverParts : hasChapters ? SkipParts.from(chapters: chapters, duration: duration) : [] }

    private func mode(of kind: SkipKind) -> SkipMode { kind.isAtEnd ? settings.outro : settings.intro }

    private func watchParts() {
        prepareNext()
        var part: SkipPart?
        if item != nil, !isFinished, !isOpening, engine.hasFirstFrameReadyForDisplay { part = SkipParts.current(parts, at: engine.clock.currentTime) }
        if let found = part, mode(of: found.kind) == .off { part = nil }
        if part != skippable { skippable = part }
        // In der Watch Party springt niemand von selbst.
        guard let part, wishes == nil, engine.state == .playing, !engine.isSeeking, mode(of: part.kind) == .automatic, !skipped.contains(part) else { return }
        jumpOver(part)
    }

    private func leadsOn(_ part: SkipPart) -> Bool { part.kind == .outro && duration > 0 && part.end > duration - 20 && item?.kind == .episode && settings.playsNextEpisode }

    func skipLabel(_ part: SkipPart) -> String { leadsOn(part) ? "Nächste Folge" : part.kind.label }

    func jumpOver(_ part: SkipPart) {
        skipped.insert(part)
        if leadsOn(part), let onNextWanted { return onNextWanted(part) }
        if mode(of: part.kind) == .automatic { say(part.kind.label.replacingOccurrences(of: "überspringen", with: "übersprungen")) }
        seek(to: part.end)
    }

    /// Geänderte Einstellungen gelten auch für den laufenden Film.
    func adopt(_ values: PlayerSettings.Values) {
        settings = values
        if item != nil, values.shape != shape { Task { await setShape(values.shape) } }
    }

    /// Wo auf der Zeitleiste Kapitel beginnen, von 0 bis 1.
    var chapterMarks: [Double] { hasChapters && duration > 0 ? chapters.map { $0.start / duration } : [] }

    func chapterTitle(at seconds: Double) -> String? {
        let number = hasChapters ? Chapters.current(chapters, at: seconds) : -1
        return chapters.indices.contains(number) ? chapters[number].title : nil
    }

    /// Wechselt auf eine andere Fassung des Films und bleibt an derselben Stelle.
    func selectVersion(_ id: String?) async {
        guard id != plan?.source.id else { return }
        await open(version: id, selection: TranscodeSelection(), at: reportedPosition)
    }

    /// Wechselt Tonspur oder Untertitel, wenn der Server den Film umwandelt.
    func select(_ newValue: TranscodeSelection) async {
        guard newValue != selection else { return }
        await open(version: currentVersion, selection: newValue, at: reportedPosition)
    }

    /// Wechselt zwischen Original und einer kleineren Fassung und bleibt an derselben Stelle.
    func setQuality(_ newValue: StreamQuality) async {
        guard newValue != quality else { return }
        quality = newValue
        asksAboutQuality = true
        guard item != nil, active?.method != .local else { return }
        await open(version: currentVersion, selection: TranscodeSelection(), at: reportedPosition)
    }

    /// Ein geöffneter Sender bekommt vom Server jedes Mal eine neue Kennung. Danach darf niemand ein zweites Mal fragen.
    private var currentVersion: String? { isLive ? nil : plan?.source.id }

    /// Öffnet den Film und probiert dabei alle Wege der Reihe nach, bis einer läuft.
    private func open(
        version: String?, like previous: JellyfinMediaSource? = nil, selection: TranscodeSelection, at position: Double,
        local: PlaybackPlan? = nil
    ) async {
        guard let item, let client else { return }
        generation += 1
        let current = generation
        let isChannel = item.kind == .channel
        finishReporting()
        openedAt = position
        self.selection = selection
        failure = nil
        notice = nil
        isFinished = false
        speed = 1
        expectsPause = startsPaused
        isOpening = true
        defer { if current == generation { isOpening = false } }

        do {
            if isChannel {
                // Der Anschluss vom letzten Sender muss erst frei sein. Viele Anbieter erlauben nur einen zur selben Zeit.
                if active != nil { engine.stop() }
                if let released { await wait(for: released, seconds: 4) }
                guard current == generation, !Task.isCancelled else { return }
            }
            active = nil
            func request(_ version: String?, like previous: JellyfinMediaSource?, _ options: StreamOptions) async throws -> PlaybackPlan? {
                try await requestPlan(of: item, client: client, version: version, like: previous, selection: selection, options: options, current: current)
            }
            // Die nächste Folge hat die App schon vorbereitet, während die letzte noch lief.
            let ready = local == nil && version == nil && selection == TranscodeSelection() ? await takePreparation(for: item, like: previous) : nil
            guard current == generation, !Task.isCancelled else { return }
            let answer: PlaybackPlan? = if let known = local ?? ready?.plan { known } else { try await request(version, like: previous, StreamOptions(quality: quality)) }
            guard let plan = answer else { return }
            if isPatient, let first = plan.candidates.first(where: { $0.method != .transcode && $0.method != .local }) {
                // Die Engine wartet nicht lange genug. Deshalb hält die App selbst die Leitung, bis der Server die Quelle geprüft hat.
                say("Der Server prüft die Quelle. Das kann ein paar Minuten dauern …")
                await StreamProbe.wake(first)
                guard current == generation, !Task.isCancelled else { return }
                isPatient = false
            }
            var support: [StreamCandidate: RangeSupport] = [:]
            if let ready { support = ready.support } else if !plan.source.isLive { support = await StreamProbe.support(for: plan.candidates) }
            guard current == generation, !Task.isCancelled else { return }
            self.plan = plan
            engine.setNowPlayingInfo(nowPlayingInfo(for: item))
            upscalingGuard?.cancel()
            // „Bis 720p“ ist fast immer an und betrifft wenige Filme. Dort zählt erst die Zeit nach dem Öffnen, eine langsame Quelle ist kein Hänger.
            if upscaling != .lowResolution {
                guardUpscaling(upscaling, at: position, loadingPatience: 30)
            } else if let height = plan.source.videoStream?.height, height <= 720 {
                guardUpscaling(upscaling, at: position, loadingPatience: nil)
            }

            var candidates = plan.ordered(by: support)
            // Eine Auswahl für den Server gilt nur in dessen umgewandelter Fassung.
            if selection != TranscodeSelection(), candidates.contains(where: { $0.method == .transcode }) {
                candidates.removeAll { $0.method != .transcode }
            }
            var lastError: Error = JellyfinError.notPlayable("keine der Quellen hat geantwortet")
            for candidate in candidates {
                switch await attempt(candidate, of: plan, at: position, client: client, current: current) {
                case .running:
                    if !isChannel, let note = plan.qualityNote(quality, method: candidate.method, isAsked: asksAboutQuality) { say(note) }
                    asksAboutQuality = false
                    return
                case .overtaken: return
                case .failed(let error): lastError = error
                }
            }
            // Vielleicht ist die vorbereitete Quelle inzwischen abgelaufen. Dann noch einmal ganz frisch.
            if ready != nil { return await open(version: nil, like: previous, selection: selection, at: position) }
            // Letzter Ausweg: Der Server soll den Titel in das Format umwandeln, das überall läuft.
            if local == nil {
                await releaseChannel()?.value
                guard current == generation, !Task.isCancelled else { return }
                let options = StreamOptions(quality: quality, forcesTranscode: true)
                guard let other = try await request(isChannel ? nil : plan.source.id, like: nil, options) else { return }
                if let way = other.candidates.first(where: { $0.method == .transcode }) {
                    self.plan = other
                    switch await attempt(way, of: other, at: position, client: client, current: current) {
                    case .running, .overtaken: return
                    case .failed: break
                    }
                }
            }
            failure = isChannel
                ? "Dieser Sender liefert gerade kein Bild. Probier einen anderen oder versuch es später noch einmal." : lastError.localizedDescription
        } catch {
            guard current == generation, !error.isCancellation else { return }
            failure = isChannel && Self.isBusy(error)
                ? "Der Server konnte den Sender nicht öffnen. Vielleicht läuft über diesen Anschluss schon ein anderer Sender, oder der Anbieter antwortet nicht."
                : error.localizedDescription
        }
        releaseChannel()
    }

    /// Fragt den Server nach den Wegen zum Titel. nil, wenn inzwischen etwas anderes laufen soll.
    private func requestPlan(
        of item: JellyfinItem, client: JellyfinClient, version: String?, like previous: JellyfinMediaSource?,
        selection: TranscodeSelection, options: StreamOptions, current: Int
    ) async throws -> PlaybackPlan? {
        let isChannel = item.kind == .channel
        var hasRetried = false
        while true {
            let request = Task {
                try await client.playbackPlan(itemId: item.id, mediaSourceId: version, like: previous, selection: selection, options: options)
            }
            do {
                // Auch wer schon weitergeschaltet hat, wartet bei einem Sender die Antwort ab. Sonst bliebe er auf dem Server belegt.
                let plan = try await withTaskCancellationHandler { try await request.value } onCancel: { if !isChannel { request.cancel() } }
                if current == generation {
                    openChannel = plan.source.liveStreamId
                    return plan
                }
                if let id = plan.source.liveStreamId { Task { try? await client.closeLiveStream(id) } }
                return nil
            } catch {
                guard isChannel, !hasRetried, Self.isBusy(error) else { throw error }
                // Der Anschluss braucht manchmal einen Moment, bis er wieder frei ist.
                hasRetried = true
                try? await Task.sleep(for: .milliseconds(1500))
                guard current == generation, !Task.isCancelled else { return nil }
            }
        }
    }

    private static func isBusy(_ error: Error) -> Bool {
        if case .http(let status) = error as? JellyfinError { return status >= 409 }
        return false
    }

    private enum Outcome { case running, failed(Error), overtaken }

    /// Probiert einen Weg.
    private func attempt(
        _ candidate: StreamCandidate, of plan: PlaybackPlan, at position: Double, client: JellyfinClient, current: Int
    ) async -> Outcome {
        let options = loadOptions(for: plan, candidate: candidate)
        let start = position > 5 && !plan.source.isLive ? position : nil
        let choosesAudio = candidate.method != .transcode && !plan.source.isLive
        let known = choosesAudio ? plan.source.audioStreams.compactMap { AudioTrack($0) } : []
        let audio = AudioTrack.better(than: nil, language: settings.audioLanguage, in: known, isLossless: audioPlan.isLossless)
        let loading = Task { [engine] in
            _ = try await engine.load(url: candidate.url, startPosition: start, options: options, audioSourceStreamIndex: audio.map { Int32($0) })
        }
        // Ein Sender, der nichts schickt, soll nicht ewig aufhalten. Beim Umwandeln braucht der Server für das erste Stück länger.
        let seconds: Double? = plan.source.isLive ? candidate.method == .transcode ? 40 : 15 : nil
        let limit = Task { () -> Bool in
            guard let seconds, (try? await Task.sleep(for: .seconds(seconds))) != nil else { return false }
            loading.cancel()
            return true
        }
        do {
            try await withTaskCancellationHandler { try await loading.value } onCancel: { loading.cancel() }
            limit.cancel()
            guard current == generation else { return .overtaken }
            active = candidate
            UIApplication.shared.isIdleTimerDisabled = true
            startReporting(plan, method: candidate.method, client: client)
            if choosesAudio { checkAudio(expected: known.first { $0.id == audio }) }
            return .running
        } catch {
            limit.cancel()
            let isLate = await limit.value
            // Ohne Zeitablauf heißt ein Abbruch: Etwas anderes hat übernommen.
            guard current == generation, !Task.isCancelled, isLate || !error.isCancellation else { return .overtaken }
            return .failed(error)
        }
    }

    /// Gibt einen Sender frei, der geöffnet wurde, aber nie lief.
    @discardableResult
    private func releaseChannel() -> Task<Void, Never>? {
        guard let id = openChannel, let client else { return nil }
        openChannel = nil
        // Eine eigene Aufgabe, denn die Ansicht kann schon zu sein, und dann ginge die Meldung nie hinaus.
        let task = Task<Void, Never> { try? await client.closeLiveStream(id) }
        released = task
        return task
    }

    func stop() {
        track(.stop)
        generation += 1
        finishReporting()
        engine.stop()
        UIApplication.shared.isIdleTimerDisabled = false
        item = nil
        plan = nil
        (details, chapters, hasChapters, fileChapters) = (nil, [], false, [])
        skipWatch?.cancel()
        preparation?.task.cancel()
        (preparation, upcoming) = (nil, nil)
        upscalingGuard?.cancel()
        (parts, serverParts, skippable) = ([], [], nil)
        active = nil
        failure = nil
        notice = nil
        isFinished = false
    }

    /// Ein Sender ist abgerissen. Erst holt die Engine ihn selbst zurück, danach öffnet die App ihn neu.
    private func reviveChannel() {
        guard isLive, !isOpening else { return }
        // Lief er zwischendurch wieder eine Weile, zählt das als neuer Versuch.
        if -revivedAt.timeIntervalSinceNow > 180 { liveRetries = 0 }
        guard liveRetries < 4 else {
            failure = "Der Sender liefert kein Bild mehr. Versuch es später noch einmal."
            return
        }
        liveRetries += 1
        revivedAt = .now
        let current = generation, wait = liveRetries
        Task {
            try? await Task.sleep(for: .seconds(wait))
            guard current == generation else { return }
            if !engine.retryLiveSourceRecovery() {
                await open(version: nil, selection: selection, at: 0)
            }
        }
    }

    #if DEBUG
    /// Zeigt nur den Titel an, für Screenshots der Bedienung.
    func showDemo(_ item: JellyfinItem) { self.item = item }

    func showDemo(_ item: JellyfinItem, chapters: [Chapter], client: JellyfinClient?) {
        (self.item, details, self.chapters, hasChapters) = (item, item, chapters, true)
        guard let client else { return }
        Task { plan = try? await client.playbackPlan(itemId: "m1") }
    }
    #endif

    /// Was beim zufälligen Abspielen noch kommt.
    var mix: Mix?

    // MARK: - Zeit verschieben und Pause

    /// Ton und Untertitel gegen das Bild, in Sekunden. Plus: später. Gilt für diesen Titel.
    @Published private(set) var audioDelay = 0.0
    @Published private(set) var subtitleDelay = 0.0

    func setAudioDelay(_ seconds: Double) {
        audioDelay = (min(max(seconds, -5), 5) * 100).rounded() / 100
        engine.setAudioDelay(audioDelay)
    }

    func setSubtitleDelay(_ seconds: Double) {
        subtitleDelay = (min(max(seconds, -60), 60) * 100).rounded() / 100
        engine.setSoftwareSubtitleDelay(subtitleDelay)
    }

    /// Öffnet den Titel an derselben Stelle neu, zum Beispiel weil der Server einen Untertitel dazubekommen hat.
    func reload() async { await open(version: currentVersion, selection: selection, at: reportedPosition) }

    /// Stelle, zu der gerade gesprungen wird.
    var seekTarget: Double? { engine.isSeeking ? pendingSeek : nil }

    private var pausedAt: Date?

    /// Nach einer längeren Pause ein Stück zurück, damit man wieder hineinfindet. In der Watch Party bestimmt das die Gruppe.
    private func notePause(_ state: PlaybackState) {
        if state == .paused {
            if pausedAt == nil { pausedAt = .now }
            return
        }
        guard state == .playing, let since = pausedAt else { return }
        pausedAt = nil
        guard -since.timeIntervalSinceNow > 20, settings.rewindsAfterPause > 0, wishes == nil, !isLive, !isFinished, !isOpening else { return }
        applySeek(max(reportedPosition - Double(settings.rewindsAfterPause), 0))
    }

    func nextEpisode() async -> JellyfinItem? {
        guard let item, let client else { return nil }
        if let mix, mix.contains(item.id) { return mix.item(after: item.id) }
        if let upcoming, upcoming.after == item.id { return upcoming.item }
        if let next = try? await client.nextEpisode(after: item) { return next }
        return offline?.episode(after: item)
    }

    // MARK: - Nächste Folge vorbereiten

    /// Wege zur nächsten Folge, geholt und geprüft, während die laufende noch spielt.
    private struct Preparation {
        typealias Result = (plan: PlaybackPlan, support: [StreamCandidate: RangeSupport])
        let item: String
        let like: String?
        let quality: StreamQuality
        let since = Date.now
        let task: Task<Result?, Never>

        /// Adressen von Online-Quellen gelten nicht ewig.
        var isFresh: Bool { -since.timeIntervalSinceNow < 900 }
    }

    private var upcoming: (after: String, item: JellyfinItem)?
    private var preparation: Preparation?
    private var searchesNext = false
    private var searchedNext = Date.distantPast

    /// Läuft zweimal in der Sekunde mit. Kurz nach dem Start sucht es die nächste Folge, in den letzten zehn Minuten auch ihre Quelle.
    private func prepareNext() {
        guard let item, let client, item.kind == .episode || mix?.contains(item.id) == true, !isOpening, !isFinished, engine.state == .playing, active?.method != .local else { return }
        let left = duration - engine.clock.currentTime
        guard duration > 0 else { return }
        let next = mix?.contains(item.id) == true ? mix?.item(after: item.id) : upcoming?.after == item.id ? upcoming?.item : nil
        guard let next else {
            guard !searchesNext, mix?.contains(item.id) != true, -searchedNext.timeIntervalSinceNow > 60 else { return }
            (searchesNext, searchedNext) = (true, .now)
            Task {
                let found = try? await client.nextEpisode(after: item)
                searchesNext = false
                if let found, self.item?.id == item.id { upcoming = (item.id, found) }
            }
            return
        }
        guard left < 600, offline?.plan(for: next) == nil else { return }
        let like = next.seriesId != nil && next.seriesId == item.seriesId ? plan?.source : nil
        if let preparation, preparation.item == next.id, preparation.like == like?.id, preparation.quality == quality, preparation.isFresh { return }
        preparation?.task.cancel()
        let quality = self.quality
        preparation = Preparation(item: next.id, like: like?.id, quality: quality, task: Task {
            guard let plan = try? await client.playbackPlan(itemId: next.id, like: like, options: StreamOptions(quality: quality)), !plan.source.isLive, !Task.isCancelled else { return nil }
            let support = await StreamProbe.support(for: plan.candidates)
            return (plan: plan, support: support)
        })
    }

    /// Jede Vorbereitung gilt nur einmal.
    private func takePreparation(for item: JellyfinItem, like previous: JellyfinMediaSource?) async -> Preparation.Result? {
        guard let known = preparation else { return nil }
        preparation = nil
        guard known.item == item.id, known.like == previous?.id, known.quality == quality, known.isFresh else {
            known.task.cancel()
            return nil
        }
        return await known.task.value
    }

    // MARK: - Steuerung

    /// Länge des Films. Kennt die Engine sie nicht, gilt die Angabe des Servers.
    var duration: Double {
        if engine.duration > 0 { return engine.duration }
        return plan?.source.runTimeTicks.map(Ticks.seconds) ?? item?.runtimeSeconds ?? 0
    }

    func skip(_ seconds: Double) {
        // Schnelle Sprünge hintereinander sollen sich addieren, auch wenn der letzte noch läuft.
        let now = reportedPosition
        seek(to: (engine.isSeeking ? pendingSeek ?? now : now) + seconds)
    }

    func seek(to seconds: Double) {
        let target = clamped(seconds)
        if wishes?(.seek(target)) == true { return }
        applySeek(target)
    }

    private func clamped(_ seconds: Double) -> Double { min(max(seconds, 0), duration > 0 ? duration : .greatestFiniteMagnitude) }

    func togglePause() {
        if wishes?(.pause(engine.state == .playing)) == true { return }
        engine.togglePlayPause()
    }

    func setPaused(_ isPaused: Bool) {
        if wishes?(.pause(isPaused)) == true { return }
        applyPause(isPaused)
    }

    func applyPause(_ isPaused: Bool) {
        expectsPause = isPaused
        if isPaused { engine.pause() } else { engine.play() }
    }

    func applySpeed(_ factor: Double) { engine.setRate(min(speed * Float(factor), engine.maxSupportedRate)) }

    func applySeek(_ seconds: Double) {
        let target = clamped(seconds)
        pendingSeek = target
        openedAt = target
        Task {
            await engine.seek(to: target)
            reportSoon()
        }
    }

    private var pendingSeek: Double?
    /// Stelle, an der der Film geöffnet wurde. Gilt, bis der Player selbst eine kennt.
    private var openedAt = 0.0

    private func showSeekNotice() {
        say("Diese Quelle erlaubt kein Spulen. Versuch es im Menü mit einer anderen Version.")
    }

    func say(_ text: String) {
        notice = text
        noticeTask?.cancel()
        noticeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(4))
            if !Task.isCancelled { self?.notice = nil }
        }
    }

    func setVolume(_ newValue: Int) {
        volume = min(max(newValue, 0), 100)
        isMuted = false
        applyVolume()
    }

    func setMuted(_ newValue: Bool) {
        isMuted = newValue
        applyVolume()
    }

    private func applyVolume() {
        engine.volume = isMuted ? 0 : Float(volume) / 100
        reportSoon()
    }

    /// Tonspur oder Untertitel nach der Nummer beim Server. So nennt sie, wer die App von einem anderen Gerät steuert.
    func selectStream(_ index: Int, isAudio: Bool) {
        if isTranscoding {
            var choice = selection
            if isAudio { choice.audioIndex = index } else { choice.subtitleIndex = index < 0 ? nil : index }
            Task { await select(choice) }
        } else if isAudio {
            if engine.audioTracks.contains(where: { $0.id == index }) { engine.selectAudioTrack(index: index) }
        } else if index < 0 {
            engine.clearSubtitle()
        } else if engine.subtitleTracks.contains(where: { $0.id == index }) {
            engine.selectSubtitleTrack(index: index)
        }
    }

    /// Alles über den laufenden Film für die Fernbedienung auf einem anderen Gerät.
    /// - Parameter device: Kennung dieses Geräts.
    func report(for device: String) -> RemoteReport? {
        guard let item, engine.hasFirstFrameReadyForDisplay else { return nil }
        let facts = Dictionary(facts.map { ($0.name, $0.value) }) { first, _ in first }
        var report = RemoteReport(device: device, item: item.id)
        report.labels = formatLabels
        (report.picture, report.sound, report.file, report.way) = (facts["Bild"], facts["Ton"], facts["Datei"], sourceTitle)
        var subtitles: [RemoteChoice]
        if isTranscoding {
            // Wandelt der Server um, kennt nur er die Spuren. Ihre Nummern tragen dann ein „s“.
            let sounds = plan?.source.audioStreams ?? []
            let active = selection.audioIndex ?? (sounds.first { $0.isDefault == true } ?? sounds.first)?.index
            report.audio = sounds.map { RemoteChoice("s\($0.index ?? 0)", $0.displayName(fallback: "Tonspur"), isOn: $0.index == active) }
            subtitles = (plan?.source.subtitleStreams ?? []).map { RemoteChoice("s\($0.index ?? 0)", $0.displayName(fallback: "Untertitel"), isOn: $0.index == selection.subtitleIndex) }
        } else {
            report.audio = engine.audioTracks.map { RemoteChoice("\($0.id)", $0.audioTitle, isOn: $0.id == engine.activeAudioTrackIndex) }
            subtitles = engine.subtitleTracks.map { RemoteChoice("\($0.id)", $0.subtitleTitle, isOn: engine.isSubtitleActive && $0.id == engine.activeSubtitleTrackIndex) }
        }
        if !subtitles.isEmpty { subtitles.insert(RemoteChoice(isTranscoding ? "s-1" : "-1", "Aus", isOn: !subtitles.contains { $0.isOn }), at: 0) }
        report.subtitles = subtitles
        if !isLive { report.chapters = chapters.map { .init(start: $0.start, title: $0.title) } }
        (report.quality, report.layout) = (quality.remoteName, shape.layout.rawValue)
        report.upscaling = Upscaling.allCases.map { RemoteChoice($0.rawValue, $0.title, isOn: $0 == upscaling) }
        report.upscalingStatus = upscaling == .off && upscalingProblem == nil ? nil : upscalingStatus
        return report
    }

    /// Eine Spur aus `report(for:)`. Die Nummern sind hier dieselben wie beim Server.
    func selectReported(_ id: String, isAudio: Bool) {
        if let index = Int(id.hasPrefix("s") ? String(id.dropFirst()) : id) { selectStream(index, isAudio: isAudio) }
    }

    func setSpeed(_ newValue: Float) {
        if wishes?(.speed) == true { return say("In der Watch Party läuft es bei allen gleich schnell.") }
        speed = min(newValue, engine.maxSupportedRate)
        engine.setRate(speed)
    }

    /// Was das Hochskalieren gerade bewirkt.
    var upscalingStatus: String {
        if let upscalingProblem { return upscalingProblem }
        guard let status = engine.activeUpscale else {
            return "Nicht aktiv. HDR und Dolby Vision bleiben immer unverändert, ebenso Videos, die schon so groß wie das Display sind."
        }
        if status.disabledReason != nil { return "Abgeschaltet, weil das Gerät nicht hinterherkam." }
        func size(_ size: CGSize) -> String { "\(Int(size.width))×\(Int(size.height))" }
        return "\(size(status.sourceSize)) → \(size(status.targetSize))" + (status.degraded ? " (vereinfacht)" : "")
    }

    func setUpscaling(_ newValue: Upscaling) async {
        guard newValue != upscaling else { return }
        upscalingProblem = nil
        guardUpscaling(newValue, at: reportedPosition, loadingPatience: StartWatch.patience)
        await change(\.upscaling, to: newValue) { newValue.apply(to: &$0) }
    }

    /// Zum Hochrechnen wechselt die Engine auf einen anderen Weg. Kommt der Film dort nicht in Gang, läuft er ohne weiter, statt ewig zu laden.
    private func guardUpscaling(_ wanted: Upscaling, at position: Double, loadingPatience: Int?) {
        upscalingGuard?.cancel()
        guard item != nil, !isLive, !isTranscoding, wanted != .off else { return }
        let title = item?.id, current = generation
        upscalingGuard = Task { [weak self] in
            var watch = StartWatch(loadingPatience: loadingPatience), answer = StartWatch.Answer.wait
            while answer == .wait {
                try? await Task.sleep(for: .seconds(1))
                // Ein neuer Start bringt seine eigene Wache mit.
                guard !Task.isCancelled, let self, self.item?.id == title, self.generation == current else { return }
                // Was der Server umwandelt, rechnet die Engine nicht hoch.
                if self.isTranscoding { return }
                let phase = self.engine.playbackPhase
                answer = watch.next(.init(
                    isLoaded: self.active != nil, hasPicture: self.engine.hasFirstFrameReadyForDisplay, isPaused: phase == .paused, isPlaying: phase == .playing,
                    hasFailed: self.failure != nil, time: self.engine.clock.currentTime
                ))
            }
            guard answer == .giveUp, let self, self.upscaling != .off else { return }
            self.upscalingProblem = "Mit „\(self.upscaling.title)“ kam der Film nicht in Gang, deshalb läuft er ohne. "
                + "Stand: \(self.engine.playbackPhase), Weg \(self.engine.playbackBackend), Bild \(self.engine.hasFirstFrameReadyForDisplay ? "ja" : "nein"). \(EngineNotes.shared.last)"
            // Immer ganz aus: Auch die vorige Stufe kann die sein, die hängt.
            self.upscaling = .off
            let version = self.currentVersion, choice = self.selection
            // Geladene Filme bleiben auf dem Gerät, sonst bräuchte der Rückweg den Server.
            let local = self.plan.flatMap { $0.candidates.first?.method == .local ? $0 : nil }
            // Eine eigene Aufgabe: Das Öffnen beendet diese Wache.
            Task {
                await self.open(version: version, selection: choice, at: max(position, 0), local: local)
                self.say("Dieses Hochskalieren klappt bei diesem Film nicht. Er läuft jetzt ohne weiter.")
            }
        }
    }

    func setAudioOutput(_ newValue: AudioOutput) async {
        learnRoute()
        let plan = shape.adjust(newValue).plan(for: audioRoute)
        await change(\.audioOutput, to: newValue) { plan.apply(to: &$0) }
    }

    /// Andere Lautsprecher, lautere Stimmen oder Nachtmodus. Die Engine öffnet den Film dafür an derselben Stelle neu, das dauert keine halbe Sekunde.
    func setShape(_ newValue: AudioShape) async {
        guard newValue != shape else { return }
        shape = newValue
        guard active != nil, !isTranscoding else { return }
        let plan = audioPlan
        do {
            try await engine.reloadAtCurrentPosition {
                plan.apply(to: &$0)
                $0.audioShaping = newValue.shaping
            }
        } catch {
            // Bei einem Sender ohne Zwischenspeicher geht das nicht. Dann gilt es ab dem nächsten Titel.
            if !error.isCancellation { say("Das gilt ab dem nächsten Titel.") }
        }
    }

    func setPassthrough(_ newValue: Passthrough) async { await change(\.passthrough, to: newValue) { newValue.apply(to: &$0) } }

    func setBuffer(_ newValue: BufferSize) async {
        // Bei Sendern und bei umgewandelten Filmen bestimmt der Server, wie weit es im Voraus geht. Dann gilt die Wahl ab dem nächsten Titel.
        guard !isLive, !isTranscoding, active != nil else {
            buffer = newValue
            return
        }
        await change(\.buffer, to: newValue) { newValue.apply(to: &$0) }
    }

    /// Ändert eine Einstellung im laufenden Film. Die Engine öffnet ihn dafür an derselben Stelle neu.
    private func change<Value: Equatable>(
        _ setting: ReferenceWritableKeyPath<PlaybackController, Value>,
        to newValue: Value,
        apply: (inout LoadOptions) -> Void
    ) async {
        let previous = self[keyPath: setting]
        guard newValue != previous else { return }
        self[keyPath: setting] = newValue
        let current = generation
        do {
            try await engine.reloadAtCurrentPosition(applying: apply)
        } catch {
            // Bei einem Abbruch hat schon die nächste Änderung übernommen. Auch wenn der Film inzwischen neu geöffnet wurde, gilt nur noch das.
            if !error.isCancellation, current == generation, self[keyPath: setting] == newValue { self[keyPath: setting] = previous }
        }
    }

    // MARK: - Ton

    /// Bei Online-Quellen kennt der Server die Spuren oft nicht oder falsch. Dann zeigt erst die Datei selbst, welche die beste ist.
    private func checkAudio(expected: AudioTrack?) {
        guard let active = engine.activeAudioTrackIndex else { return }
        let tracks = engine.audioTracks.map(audioTrack), language = settings.audioLanguage, isLossless = audioPlan.isLossless
        let isAsExpected = expected.map { expected in tracks.contains { $0.id == active && $0.matches(expected) } } ?? true
        let wanted = isAsExpected ? AudioTrack.better(than: active, language: language, in: tracks, isLossless: isLossless)
            : AudioTrack.best(language: language, in: tracks, isLossless: isLossless)
        if let wanted, wanted != active { engine.selectAudioTrack(index: wanted) }
    }

    private func audioTrack(_ track: TrackInfo) -> AudioTrack {
        AudioTrack(
            id: track.id, language: track.language, codec: track.codec, profile: track.profile, channels: track.channels, isDefault: track.isDefault,
            isAtmos: track.isAtmos || track.profile?.contains("Atmos") == true || plan?.source.hasAtmos(track: track.id, codec: track.codec) == true,
            isDTSX: track.isDTSX, isSpecial: track.isCommentary || track.isVisualImpaired
        )
    }

    /// Am selben Ausgang zählt die höchste Zahl an Kanälen, die der Apple TV je genannt hat. Solange kein Ton läuft, nennt er manchmal zu wenige.
    private func learnRoute() {
        let route = AudioRoute.current
        if route.kind != audioRoute.kind || route.channels > audioRoute.channels { audioRoute = route }
    }

    /// Ein anderer Ausgang, oder der Apple TV kennt ihn erst jetzt genau. Wird der Ton danach anders umgewandelt, öffnet die Engine den Film an derselben Stelle neu.
    private func audioRouteMayHaveChanged() {
        let before = audioPlan
        learnRoute()
        let plan = audioPlan
        // Was unverändert hinausgeht, betrifft das nicht.
        guard plan != before, active != nil, !isTranscoding, !isLive, engine.activeAudioDecoder?.contains("→") == true else { return }
        Task { try? await engine.reloadAtCurrentPosition { plan.apply(to: &$0) } }
    }

    // MARK: - Was gerade läuft

    var isTranscoding: Bool { active?.method == .transcode }
    var isLive: Bool { item?.kind == .channel || plan?.source.isLive == true }

    private var activeAudioTrack: TrackInfo? {
        engine.audioTracks.first { $0.id == engine.activeAudioTrackIndex } ?? engine.audioTracks.first
    }

    /// Ob gerade verlustfreier Ton ausgegeben wird. nil, solange kein Ton läuft.
    var losslessState: LosslessAudio.State? {
        guard let pipeline = engine.activeAudioDecoder, let track = activeAudioTrack else { return nil }
        return LosslessAudio.state(codec: track.codec, profile: track.profile, pipeline: pipeline)
    }

    var audioFormat: AudioFormat? {
        guard let track = activeAudioTrack else { return nil }
        return AudioFormat(
            codec: track.codec, profile: track.profile,
            // Bei Online-Quellen sieht die Engine nicht nach, dafür müsste sie die Datei ein zweites Mal öffnen. Der Server weiß es meistens.
            isAtmos: track.isAtmos || track.trueHDAtmos == .atmos || !isTranscoding && plan?.source.hasAtmos(track: track.id, codec: track.codec) == true,
            isDTSX: track.isDTSX,
            pipeline: engine.activeAudioDecoder ?? ""
        )
    }

    /// Bildformat auf dem Display. Kann es das Format der Datei nicht zeigen, stehen beide da.
    var videoFormatLabel: String {
        let output = engine.videoFormat.title
        let source = plan?.source.videoStream?.videoRangeType.map(MediaBadges.dynamicRange) ?? []
        guard !isTranscoding, let best = source.first, !source.contains(output) else { return output }
        return "\(best) → \(output)"
    }

    private var pictureSize: (width: Int, height: Int) {
        // Was der Server verkleinert, kommt als Playlist. Dort nennt die Engine keine oder noch die alte Größe.
        if isTranscoding, let size = quality.size(of: plan?.source) { return size }
        let known = (Int(engine.sourceVideoWidth), Int(engine.sourceVideoHeight)), stream = plan?.source.videoStream
        return known.0 > 0 ? known : (stream?.width ?? 0, stream?.height ?? 0)
    }

    /// Kurze Angaben für den Player, zum Beispiel ["4K", "Dolby Vision", "Blu-ray Remux", "Dolby Atmos", "Lossless", "62 MBit/s"].
    var formatLabels: [String] {
        guard engine.hasFirstFrameReadyForDisplay else { return [] }
        let isLossless = LosslessAudio.isShown(losslessState, pipeline: engine.activeAudioDecoder ?? ""), size = pictureSize
        let source = isTranscoding ? nil : plan?.source
        let measured = engine.liveTelemetry?.averageBitrateMbps.map { $0 * 1_000_000 }
        // Verkleinert der Server, stehen beide Größen da: „4K → 1080p“.
        let arriving = MediaBadges.resolution(width: size.width, height: size.height), stream = plan?.source.videoStream
        let original = isTranscoding ? MediaBadges.resolution(width: stream?.width ?? 0, height: stream?.height ?? 0) : nil
        let resolution = original != nil && arriving != nil && original != arriving ? "\(original!) → \(arriving!)" : arriving
        let way = !isTranscoding || isLive ? nil : quality == .original ? "Umgewandelt" : "Verkleinert"
        let limit = isTranscoding && quality != .original ? quality.title.components(separatedBy: " · ").last.map { "bis \($0)" } : nil
        let release = source.flatMap { VersionInfo($0).release }
        let labels: [String?] = [resolution, way, videoFormatLabel, release, audioFormat?.label, isLossless ? "Lossless" : nil, limit ?? MediaBadges.megabits(source?.totalBitrate ?? measured)]
        return labels.compactMap { $0 }
    }

    struct Fact: Identifiable, Equatable {
        let name: String
        let value: String
        var id: String { name }
    }

    /// Alles für die ausführliche Anzeige über dem Film.
    var facts: [Fact] {
        guard engine.hasFirstFrameReadyForDisplay else { return [] }
        let source = plan?.source, stream = source?.videoStream, now = engine.liveTelemetry, size = pictureSize
        var facts: [Fact] = []
        func add(_ name: String, _ parts: String?...) {
            let text = parts.compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
            if !text.isEmpty { facts.append(Fact(name: name, value: text)) }
        }
        func rate(_ megabits: Double?) -> String? { MediaBadges.megabits(megabits.map { $0 * 1_000_000 }) }

        let release = source.flatMap { VersionInfo($0).release }
        var picture: String?, frames: String?, sound: String?, arriving: String?, ahead: String?, loaded: String?, lost: String?
        if size.width > 0 { picture = "\(size.width) × \(size.height)" }
        if let rate = stream?.averageFrameRate ?? now?.observedFps, rate > 0 { frames = rate.formatted(.number.precision(.fractionLength(0 ... 3))) + " Bilder/s" }
        if let pipeline = engine.activeAudioDecoder { sound = pipeline.contains("→") ? "vom Gerät umgewandelt" : "unverändert" }
        if let speed = rate(now?.networkThroughputMbps) { arriving = speed + " kommen an" }
        // Der Player selbst hält nur wenige Sekunden. Der große Vorrat liegt auf dem Gerät, und den zählt die Uhr der Engine mit.
        if let seconds = [now?.forwardBufferSeconds, engine.clock.bufferedPosition - engine.clock.currentTime].compactMap({ $0 }).max(), seconds >= 0 { ahead = "\(Int(seconds)) Sekunden im Voraus" }
        if let bytes = now?.cachedBytes, bytes > 0 { loaded = "\(bytes / 1_000_000) MB geladen" }
        if let count = now?.droppedFrameCount, count > 0 { lost = "\(count) Bilder verloren" }

        add("Bild", picture, isTranscoding ? nil : stream?.codec?.uppercased(), videoFormatLabel, frames)
        add("Ton", audioFormat?.label, activeAudioTrack.flatMap { MediaBadges.channelLayout($0.channels) }, sound)
        add("Datei", release, source?.container?.split(separator: ",").first?.uppercased(), MediaBadges.megabits(source?.totalBitrate).map { $0 + " im Schnitt" })
        add("Jetzt", rate(now?.instantBitrateMbps))
        add("Netz", arriving, ahead)
        add("Puffer", loaded)
        add("Weg", sourceTitle, engine.activeVideoDecoder, lost)
        return facts
    }

    var sourceTitle: String {
        switch active?.method {
        case .remote: "Original, direkt"
        case .server: "Original vom Server"
        case .transcode: quality == .original || isLive ? "Vom Server umgewandelt" : "Vom Server verkleinert auf \(quality.title)"
        case .local: "Auf diesem Gerät"
        case nil: "–"
        }
    }

    #if os(iOS)
    func startPictureInPicture() {
        pictureInPicture.start()
    }
    #endif

    // MARK: - Optionen für die Engine

    private func loadOptions(for plan: PlaybackPlan, candidate: StreamCandidate) -> LoadOptions {
        var options = LoadOptions()
        options.autoplay = !startsPaused
        options.httpHeaders = candidate.headers
        options.nativeRemoteHLS = candidate.method == .transcode || (isLive && candidate.isPlaylist)
        if isLive {
            options.isLive = true
            // So weit lässt sich beim Fernsehen zurückspulen.
            options.dvrWindowSeconds = 600
        }
        audioPlan.apply(to: &options)
        options.audioShaping = shape.shaping
        options.audioDelaySeconds = audioDelay
        #if os(tvOS)
        passthrough.apply(to: &options)
        #endif
        buffer.apply(to: &options)
        options.confirmAtmos = true
        options.preferredAudioLanguages = settings.audioLanguage.isEmpty ? [] : [settings.audioLanguage]
        options.preferredSubtitleLanguages = settings.subtitleLanguage.isEmpty ? [] : [settings.subtitleLanguage]
        options.externalSubtitles = plan.externalSubtitles.map { [client] in
            ExternalSubtitleTrack(
                url: $0.url,
                name: $0.title,
                language: $0.language,
                isForced: $0.isForced,
                isHearingImpaired: $0.isHearingImpaired,
                httpHeaders: Self.headers(for: $0.url, client: client),
                formatHint: $0.format
            )
        }
        upscaling.apply(to: &options)
        #if os(tvOS)
        options.matchContentEnabled = Self.isMatchContentEnabled
        // Atmos ist wichtiger als Hochrechnen. Beides zugleich kann der Apple TV nicht immer.
        options.upscaleYieldsToAtmos = true
        #endif
        return options
    }

    #if os(tvOS)
    /// Systemeinstellung "Inhalt anpassen": Darf der Fernseher in den Bildmodus des Films wechseln?
    private static var isMatchContentEnabled: Bool {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        return scenes.first?.windows.first?.avDisplayManager.isDisplayCriteriaMatchingEnabled ?? true
    }
    #endif

    /// Das Jellyfin-Token geht nur an den eigenen Server, nie an fremde Untertitel-Quellen.
    private static func headers(for url: URL, client: JellyfinClient?) -> [String: String] {
        guard let client, url.host() == client.baseURL.host(), url.port == client.baseURL.port else { return [:] }
        return ["Authorization": client.authorizationHeader]
    }

    private func preferredUpscaling(
        for item: JellyfinItem, client: JellyfinClient, settings: PlayerSettings.Values
    ) async -> Upscaling {
        guard settings.detectsAnime, settings.upscaling != .off else { return settings.upscaling }
        if let known = knownAnime[item.seriesId ?? item.id] { return known && !settings.upscaling.isAnime ? .anime : settings.upscaling }
        var whole = item
        // Folgen tragen ihr Genre meist nur an der Serie.
        if item.kind == .episode, let seriesId = item.seriesId, let series = try? await client.item(seriesId) { whole = series }
        let isAnime = item.isAnime ? true : await client.recognized(whole).isAnime
        if item.kind != .episode || whole.id != item.id { knownAnime[item.seriesId ?? item.id] = isAnime }
        return isAnime && !settings.upscaling.isAnime ? .anime : settings.upscaling
    }

    /// Erspart bei der nächsten Folge die Frage, ob die Serie ein Anime ist.
    private var knownAnime: [String: Bool] = [:]

    private func nowPlayingInfo(for item: JellyfinItem) -> [String: Any] {
        var info: [String: Any] = [MPMediaItemPropertyTitle: item.title]
        if let series = item.seriesName { info[MPMediaItemPropertyArtist] = series }
        return info
    }

    /// Meldet nur echte Wechsel. Spulen, Nachladen und ein Wechsel der Version zählen nicht.
    private func track(_ event: TrackingEvent) {
        guard event != lastTracked, let item, let client, item.kind != .channel else { return }
        lastTracked = event
        let position = reportedPosition
        onTracking?(event, item, duration > 0 ? position / duration * 100 : 0, client)
    }

    // MARK: - Fortschritt melden

    /// Stelle für Server und Tracker. Schließt man den Film, bevor er läuft, bleibt so die gemerkte Stelle erhalten.
    private var reportedPosition: Double {
        if engine.state == .ended { return duration }
        let now = engine.clock.currentTime
        return now > 0 ? now : openedAt
    }

    private func startReporting(_ plan: PlaybackPlan, method: StreamCandidate.Method, client: JellyfinClient) {
        hasReportedStart = true
        openChannel = nil
        progressTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(10))
                guard !Task.isCancelled, let self else { return }
                self.reportProgress()
            }
        }
        reports.send { [weak self] in
            guard let start = self?.reportedPosition else { return }
            try await client.reportStart(plan, method: method, seconds: start)
            // Der Start sagt immer „läuft“. Wer vorher schon angehalten hat, meldet es gleich hinterher.
            if let self, engine.state == .paused { reportProgress() }
        }
    }

    private func reportProgress() {
        guard hasReportedStart, let plan, let client, let method = active?.method else { return }
        reports.update { [weak self] in
            guard let self, hasReportedStart, self.plan?.playSessionId == plan.playSessionId else { return }
            client.addons?.measured(plan.itemId, seconds: duration)
            try await client.reportProgress(plan, method: method, seconds: reportedPosition, isPaused: engine.state == .paused, volume: volume, isMuted: isMuted)
        }
    }

    /// Meldet Pause, Sprung und Lautstärke gleich. Sonst sähe man auf der Fernbedienung am anderen Gerät bis zu zehn Sekunden den alten Stand. Eine Pause kommt
    /// kurz danach noch einmal: Jellyfin zählt selbst jede Sekunde weiter, und trifft das genau auf die Pause, steht dort bis zur nächsten Meldung wieder „läuft“.
    private func reportSoon() {
        guard hasReportedStart else { return }
        soon?.cancel()
        soon = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(300))
            if !Task.isCancelled { self?.reportProgress() }
            try? await Task.sleep(for: .milliseconds(1500))
            if !Task.isCancelled, let self, engine.state == .paused { reportProgress() }
        }
    }

    /// Kontrollzentrum, Kopfhörer und Bild-in-Bild steuern die Engine direkt. Bei einer Watch Party soll das trotzdem für alle gelten.
    private func passOn(_ state: PlaybackState) {
        guard wishes != nil, !isOpening, state == .paused && !expectsPause || state == .playing && expectsPause else { return }
        let current = generation
        Task {
            // Beim Springen wechselt der Zustand manchmal kurz hin und her. Das ist kein Tastendruck.
            try? await Task.sleep(for: .milliseconds(500))
            guard current == generation, engine.state == state, !engine.isSeeking, UIApplication.shared.applicationState != .background,
                  expectsPause == (state == .playing) else { return }
            if state == .playing { applyPause(true) } else { expectsPause = true }
            _ = wishes?(.pause(state == .paused))
        }
    }

    /// Meldet dem Server die letzte Position. Muss vor `engine.stop()` laufen, danach ist sie weg.
    private func finishReporting() {
        progressTask?.cancel()
        progressTask = nil
        soon?.cancel()
        if !hasReportedStart { releaseChannel() }
        guard hasReportedStart, let plan, let client, let method = active?.method else { return }
        hasReportedStart = false
        let position = reportedPosition
        client.addons?.measured(plan.itemId, seconds: duration)
        let revision = method == .local ? item.flatMap { offline?.remember(position, of: duration, for: $0, client: client) } : nil
        let sent = reports.send { try await client.reportStop(plan, method: method, seconds: position) }
        released = Task { [weak self] in
            let isKnown = await sent.value
            if isKnown, method == .local { self?.offline?.markSynced(plan.itemId, client: client, revision: revision) }
            if plan.source.isLive { return }
            self?.onProgressSaved?()
        }
    }

    private func stateChanged(_ state: PlaybackState) {
        passOn(state)
        notePause(state)
        if state == .playing || state == .paused { reportSoon() }
        if state == .playing { audioRouteMayHaveChanged() }
        switch state {
        case .playing: track(.start)
        case .paused: if lastTracked == .start { track(.pause) }
        case .ended:
            track(.stop)
            isFinished = true
        case .error(let message): if !isOpening { failure = message }
        default: break
        }
    }
}

/// Merkt sich, was die Engine zuletzt über das Hochrechnen gesagt hat. Zeilen mit Adressen bleiben draußen.
final class EngineNotes: @unchecked Sendable {
    static let shared = EngineNotes()
    private let lock = NSLock()
    private var lines: [String] = []

    var last: String { lock.withLock { lines.suffix(3).joined(separator: " | ") } }

    func start() {
        lock.withLock { lines = [] }
        guard EngineLog.structuredHandler == nil else { return }
        EngineLog.structuredHandler = { [weak self] line, _, _ in
            guard let self, line.contains("[Upscale]") || line.contains("[SWHost]") || line.contains("VideoToolbox"), !line.contains("://") else { return }
            self.lock.withLock {
                self.lines.append(String(line.prefix(160)))
                if self.lines.count > 12 { self.lines.removeFirst() }
            }
        }
    }
}

extension PlaybackController: PartyPlayer {
    var itemId: String? { item?.id }
    var position: Double { reportedPosition }
    var isPaused: Bool { engine.state == .paused }
    var hasFailed: Bool { !isOpening && failure != nil }

    var isReady: Bool {
        guard active != nil, !isOpening, failure == nil, !engine.isSeeking else { return false }
        return switch engine.playbackPhase {
        case .playing, .paused: true
        default: false
        }
    }
}
