import Foundation

public struct ExternalSubtitle: Hashable, Sendable {
    public let url: URL
    public let title: String?
    public let language: String?
    public let format: String?
    public let isForced: Bool
    public let isHearingImpaired: Bool

    public init(url: URL, title: String?, language: String?, format: String?, isForced: Bool, isHearingImpaired: Bool) {
        self.url = url
        self.title = title
        self.language = language
        self.format = format
        self.isForced = isForced
        self.isHearingImpaired = isHearingImpaired
    }
}

/// Ein möglicher Weg vom Film zum Player.
public struct StreamCandidate: Hashable, Sendable {
    public enum Method: String, Sendable {
        /// Die App öffnet eine Online-Quelle selbst, ohne Umweg über den Server.
        case remote
        /// Der Server schickt die Originaldatei.
        case server
        /// Der Server wandelt den Film um.
        case transcode
        /// Die Datei liegt schon auf dem Gerät.
        case local

        var reportName: String { self == .transcode ? "Transcode" : "DirectPlay" }
    }

    public let method: Method
    public let url: URL
    public let headers: [String: String]

    public init(method: Method, url: URL, headers: [String: String] = [:]) {
        self.method = method
        self.url = url
        self.headers = headers
    }

    /// Playlist statt einer einzelnen Datei, etwa bei Internet-Sendern.
    public var isPlaylist: Bool { url.path.lowercased().hasSuffix(".m3u8") }
}

/// Ergebnis einer kurzen Probe: Lässt sich aus der Mitte der Datei lesen? Nur dann kann man spulen.
public enum RangeSupport: Sendable {
    case supported, unsupported, unreachable
}

/// Alles, was der Player zum Starten braucht.
public struct PlaybackPlan: Sendable {
    public let itemId: String
    public let source: JellyfinMediaSource
    /// Alle Fassungen des Titels, etwa 4K und 1080p.
    public let versions: [JellyfinMediaSource]
    public let playSessionId: String?
    public let candidates: [StreamCandidate]
    public let externalSubtitles: [ExternalSubtitle]
    /// Der Server soll umwandeln, weil es kleiner sein soll. Das Original ist dann nur die Notlösung.
    public var prefersTranscode = false
    /// Gewünscht war eine umgewandelte Fassung, der Server bietet aber keine an.
    public var lacksTranscode = false

    public init(
        itemId: String, source: JellyfinMediaSource, versions: [JellyfinMediaSource], playSessionId: String? = nil,
        candidates: [StreamCandidate], externalSubtitles: [ExternalSubtitle] = []
    ) {
        self.itemId = itemId
        self.source = source
        self.versions = versions
        self.playSessionId = playSessionId
        self.candidates = candidates
        self.externalSubtitles = externalSubtitles
    }

    /// Was über die Qualität zu sagen ist, sobald der Titel läuft.
    /// - Parameter isAsked: Jemand hat sie gerade umgestellt und will wissen, was daraus wurde.
    public func qualityNote(_ quality: StreamQuality, method: StreamCandidate.Method, isAsked: Bool) -> String? {
        if method == .transcode { return isAsked && quality != .original ? "Dein Server verkleinert jetzt auf \(quality.title)." : nil }
        if lacksTranscode { return "Der Server kann diesen Titel nicht verkleinern. Es läuft das Original." }
        if prefersTranscode, method != .local { return "Der Server konnte gerade nicht verkleinern. Es läuft das Original." }
        guard isAsked else { return nil }
        return quality == .original ? "Es läuft das Original." : "Diese Datei ist schon klein genug. Es läuft das Original."
    }

    /// Bringt die Wege in die Reihenfolge, in der sie versucht werden. Das Original gewinnt, solange man darin
    /// spulen kann. Sonst ist die umgewandelte Fassung besser, denn darin gehen Spulen und Tonspur-Wechsel.
    public func ordered(by support: [StreamCandidate: RangeSupport]) -> [StreamCandidate] {
        // Ein Sender lässt sich nie ab der Mitte lesen. Hier gilt die Reihenfolge des Plans.
        if source.isLive { return candidates }
        func rank(_ candidate: StreamCandidate) -> Int {
            if candidate.method == .local { return 0 }
            if candidate.method == .transcode { return prefersTranscode ? -1 : 1 }
            switch support[candidate] ?? .unreachable {
            case .supported: return 0
            case .unsupported: return 2
            case .unreachable: return 3
            }
        }
        return candidates.enumerated()
            .sorted { (rank($0.element), $0.offset) < (rank($1.element), $1.offset) }
            .map(\.element)
    }
}

/// Auswahl für den Server, wenn er den Film umwandelt. Dann wechselt nur er die Tonspur.
public struct TranscodeSelection: Hashable, Sendable {
    public var audioIndex: Int?
    public var subtitleIndex: Int?

    public init(audioIndex: Int? = nil, subtitleIndex: Int? = nil) {
        self.audioIndex = audioIndex
        self.subtitleIndex = subtitleIndex
    }
}

struct PlaybackReport: Encodable {
    let itemId: String
    let mediaSourceId: String?
    let playSessionId: String?
    let liveStreamId: String?
    let playMethod: String
    let positionTicks: Int64
    let isPaused: Bool
    let volumeLevel: Int
    let isMuted: Bool
    let canSeek = true
}

extension JellyfinClient {
    /// Alle Fassungen eines Titels, wie sie auf seiner Seite stehen. Beim Abspielen nennt der Server manchmal nur eine: immer, wenn schon eine gewählt ist, und bei
    /// manchen Plugins für Online-Quellen auch sonst, vor allem bei Folgen.
    public func versions(of itemId: String) async throws -> [JellyfinMediaSource] {
        // Auch hier suchen Plugins ihre Quellen erst jetzt.
        func listed() async -> [JellyfinMediaSource] {
            let item: JellyfinItem? = try? await send("GET", "/Items/\(itemId)", query: userQuery, timeout: 90)
            return item?.mediaSources ?? []
        }
        let first = await listed()
        if first.count > 1 { return first }
        try Task.checkCancellation()
        let offered = try await playbackPlan(itemId: itemId).versions
        // Eine Datei auf dem Server ist wirklich nur eine.
        guard offered.count < 2, (offered.first ?? first.first)?.protocol != "File" else { return offered.count < first.count ? first : offered }
        // Hat die Suche des Plugins beim ersten Mal nicht geklappt, holt es sie beim Abspielen nach, nennt dort aber nur eine. Alle stehen erst danach auf der Seite.
        try Task.checkCancellation()
        let again = await listed()
        return again.count > 1 ? again : offered.isEmpty ? first : offered
    }

    public func playbackPlan(
        itemId: String, mediaSourceId: String? = nil, like previous: JellyfinMediaSource? = nil,
        selection: TranscodeSelection = TranscodeSelection(), options: StreamOptions = StreamOptions()
    ) async throws -> PlaybackPlan {
        // Nur ohne das Original nennt der Server eine Adresse für die umgewandelte Fassung.
        let isDirect = options.quality == .original && !options.forcesTranscode
        struct Body: Encodable {
            let userId: String?
            let mediaSourceId: String?
            let audioStreamIndex: Int?
            let subtitleStreamIndex: Int?
            let alwaysBurnInSubtitleWhenTranscoding: Bool
            let maxStreamingBitrate: Int
            let enableDirectPlay: Bool
            let enableDirectStream: Bool
            let enableTranscoding = true
            let autoOpenLiveStream = true
            let deviceProfile: DeviceProfile
        }
        let response: PlaybackInfoResponse = try await send(
            "POST", "/Items/\(itemId)/PlaybackInfo", query: userQuery,
            // Plugins suchen Online-Quellen erst jetzt, das kann dauern.
            timeout: 90,
            body: Body(
                userId: credentials?.userId,
                mediaSourceId: mediaSourceId,
                audioStreamIndex: selection.audioIndex,
                subtitleStreamIndex: selection.subtitleIndex,
                alwaysBurnInSubtitleWhenTranscoding: selection.subtitleIndex != nil,
                maxStreamingBitrate: options.quality.limits.bitrate,
                enableDirectPlay: isDirect,
                enableDirectStream: isDirect,
                deviceProfile: DeviceProfile(options)
            )
        )
        return try plan(itemId: itemId, mediaSourceId: mediaSourceId, like: previous, response: response, options: options)
    }

    func plan(
        itemId: String, mediaSourceId: String? = nil, like previous: JellyfinMediaSource? = nil,
        response: PlaybackInfoResponse, options: StreamOptions = StreamOptions()
    ) throws -> PlaybackPlan {
        let sources = response.mediaSources ?? []
        guard let source = sources.first(where: { mediaSourceId != nil && $0.id == mediaSourceId })
            ?? previous.flatMap({ VersionInfo.closest(to: $0, in: sources) })
            ?? sources.first(where: { $0.supportsDirectPlay == true }) ?? sources.first
        else {
            throw JellyfinError.notPlayable(response.errorCode)
        }

        let own = ["Authorization": authorizationHeader]
        let remote = remoteCandidate(source)
        // Auch wenn der Server „kein Direct Play" meldet: Der Player kann mehr, als der Server annimmt.
        let server = StreamCandidate(
            method: .server,
            url: url("/Videos/\(itemId)/stream", query: [
                URLQueryItem(name: "static", value: "true"),
                URLQueryItem(name: "mediaSourceId", value: source.id),
                URLQueryItem(name: "playSessionId", value: response.playSessionId),
                URLQueryItem(name: "deviceId", value: info.deviceId),
                URLQueryItem(name: "tag", value: source.eTag),
                URLQueryItem(name: "liveStreamId", value: source.liveStreamId),
            ].filter { $0.value != nil }),
            headers: own
        )
        let transcode = source.transcodingUrl.flatMap { url(serverPath: $0) }.map { StreamCandidate(method: .transcode, url: $0, headers: own) }
        let ways: [StreamCandidate?] = if AddonLibrary.ownsFile(source.id) {
            // Eine Quelle aus einem Add-on kennt der Server nicht.
            [remote]
        } else if !source.isLive {
            [remote, server, transcode]
        } else if remote?.isPlaylist == true {
            // Playlisten reicht der Server nur ohne ihren Inhalt durch.
            [remote, transcode, server]
        } else {
            // Sender, die nicht als Playlist kommen, holt der Server nur einmal ab und verteilt sie. Viele Anbieter
            // erlauben keine zweite Verbindung, deshalb ist der direkte Weg dort nur die Notlösung.
            [server, transcode, remote]
        }
        var candidates = ways.compactMap { $0 }
        let wantsTranscode = options.forcesTranscode || !options.quality.fits(source)
        if wantsTranscode, let transcode { candidates = [transcode] + candidates.filter { $0 != transcode } }

        var plan = PlaybackPlan(
            itemId: itemId,
            source: source,
            versions: sources,
            playSessionId: response.playSessionId,
            candidates: candidates,
            externalSubtitles: source.subtitleStreams.compactMap(externalSubtitle)
        )
        plan.prefersTranscode = wantsTranscode && transcode != nil
        plan.lacksTranscode = wantsTranscode && transcode == nil
        return plan
    }

    /// Online-Quellen öffnet die App wie die Jellyfin-Weboberfläche direkt. Ältere Server reichen sie nur durch
    /// und verbieten dabei das Spulen. Das Jellyfin-Token geht nie an fremde Server.
    private func remoteCandidate(_ source: JellyfinMediaSource) -> StreamCandidate? {
        guard source.protocol == "Http", let path = source.path, let url = URL(string: path),
              let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme),
              let host = url.host?.lowercased(),
              // „localhost“ meint den Server selbst. Ein Add-on darf dagegen auf diesem Gerät laufen.
              AddonLibrary.ownsFile(source.id) || !["localhost", "127.0.0.1", "::1", "[::1]"].contains(host),
              // Einen geteilten Sender nennt der Server unter seiner inneren Adresse, von außen ist sie nicht zu erreichen.
              // Der Weg über den Server führt zum selben Strom.
              !path.lowercased().contains("/livetv/livestreamfiles/")
        else { return nil }
        var headers = (source.requiredHttpHeaders ?? [:]).compactMapValues { $0 }
        if host == baseURL.host?.lowercased(), url.port == baseURL.port {
            headers["Authorization"] = authorizationHeader
        }
        return StreamCandidate(method: .remote, url: url, headers: headers)
    }

    private func externalSubtitle(_ stream: JellyfinStream) -> ExternalSubtitle? {
        // Eingebettete Untertitel liest der Player selbst aus der Datei.
        guard stream.isExternal == true, let path = stream.deliveryUrl, let fileURL = url(serverPath: path) else {
            return nil
        }
        return ExternalSubtitle(
            url: fileURL,
            title: stream.title ?? stream.displayTitle,
            language: stream.language,
            format: stream.codec?.lowercased(),
            isForced: stream.isForced ?? false,
            isHearingImpaired: stream.isHearingImpaired ?? false
        )
    }

    // MARK: - Fortschritt melden

    public func reportStart(
        _ plan: PlaybackPlan, method: StreamCandidate.Method, seconds: Double
    ) async throws {
        try await sendWithoutResult("POST", "/Sessions/Playing", body: report(plan, method, seconds, isPaused: false))
    }

    public func reportProgress(
        _ plan: PlaybackPlan, method: StreamCandidate.Method, seconds: Double, isPaused: Bool, volume: Int = 100, isMuted: Bool = false
    ) async throws {
        try await sendWithoutResult(
            "POST", "/Sessions/Playing/Progress", body: report(plan, method, seconds, isPaused: isPaused, volume: volume, isMuted: isMuted)
        )
    }

    public func reportStop(
        _ plan: PlaybackPlan, method: StreamCandidate.Method, seconds: Double
    ) async throws {
        try await sendWithoutResult(
            "POST", "/Sessions/Playing/Stopped", body: report(plan, method, seconds, isPaused: true)
        )
    }

    /// Trägt nach, wie weit ein Film ohne Verbindung geschaut wurde.
    public func reportOffline(itemId: String, mediaSourceId: String?, seconds: Double) async throws {
        try await sendWithoutResult("POST", "/Sessions/Playing/Stopped", body: PlaybackReport(
            itemId: itemId, mediaSourceId: mediaSourceId, playSessionId: nil, liveStreamId: nil,
            playMethod: "DirectPlay", positionTicks: Ticks.from(seconds: seconds), isPaused: true, volumeLevel: 100, isMuted: false
        ))
    }

    private func report(
        _ plan: PlaybackPlan, _ method: StreamCandidate.Method, _ seconds: Double, isPaused: Bool, volume: Int = 100, isMuted: Bool = false
    ) -> PlaybackReport {
        PlaybackReport(
            itemId: plan.itemId,
            mediaSourceId: AddonLibrary.ownsFile(plan.source.id) ? nil : plan.source.id,
            playSessionId: plan.playSessionId,
            liveStreamId: plan.source.liveStreamId,
            playMethod: method.reportName,
            positionTicks: Ticks.from(seconds: seconds),
            isPaused: isPaused,
            volumeLevel: volume,
            isMuted: isMuted
        )
    }
}
