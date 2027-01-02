import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

public enum JellyfinError: LocalizedError, Equatable {
    case invalidAddress
    case serverNotFound
    case notJellyfin
    case unauthorized
    case http(Int)
    case notPlayable(String?)

    public var errorDescription: String? {
        switch self {
        case .invalidAddress: "Das ist keine gültige Serveradresse."
        case .serverNotFound: "Unter dieser Adresse antwortet kein Jellyfin-Server."
        case .notJellyfin: "Der Server antwortet, ist aber kein Jellyfin-Server."
        case .unauthorized: "Anmeldung abgelehnt. Prüfe Benutzername und Passwort."
        case .http(403): "Dein Benutzer darf das auf diesem Server nicht. Der Verwalter kann es in Jellyfin freischalten."
        case .http(let status): "Der Server meldet einen Fehler (HTTP \(status))."
        case .notPlayable(let reason): "Dieser Titel lässt sich nicht abspielen\(reason.map { " (\($0))" } ?? "")."
        }
    }
}

public struct ClientInfo: Sendable {
    public let client: String
    public let device: String
    public let deviceId: String
    public let version: String

    public init(client: String, device: String, deviceId: String, version: String) {
        self.client = client
        self.device = device
        self.deviceId = deviceId
        self.version = version
    }
}

public struct JellyfinClient: Sendable {
    public let baseURL: URL
    public let info: ClientInfo
    public let credentials: Credentials?
    let session: URLSession
    /// Der Server hat das Token abgelehnt. Kommt von irgendeinem Thread. Ob die Anmeldung wirklich vorbei ist, sagt `isSignedOut`.
    public var refused: (@Sendable () -> Void)?
    /// Beantwortet alles zu Titeln aus Add-ons, ohne den Server zu fragen.
    public var addons: AddonLibrary?

    public init(baseURL: URL, info: ClientInfo, credentials: Credentials? = nil, session: URLSession = .shared) {
        self.baseURL = baseURL
        self.info = info
        self.credentials = credentials
        self.session = session
    }

    public func signedIn(as credentials: Credentials) -> JellyfinClient {
        JellyfinClient(baseURL: baseURL, info: info, credentials: credentials, session: session)
    }

    /// Ob der Server dieses Token gar nicht mehr annimmt. Einzelne Adressen lehnen manchmal ab, obwohl die Anmeldung noch gilt.
    public func isSignedOut() async -> Bool {
        guard credentials != nil else { return false }
        var quiet = self
        quiet.refused = nil
        do { _ = try await quiet.data("GET", "/Users/Me") } catch { return error as? JellyfinError == .unauthorized }
        return false
    }

    // MARK: - Server finden

    /// Macht aus einer Eingabe wie "192.168.1.5:8096" die Adressen, die der Reihe nach probiert werden.
    public static func candidateURLs(from input: String) -> [URL] {
        var text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        // Aus dem Browser kopierte Adressen enden oft auf /web/#/home.
        if let range = text.range(of: "(?<!/)/web(/.*)?$", options: [.regularExpression, .caseInsensitive]) {
            text.removeSubrange(range)
        }
        while text.hasSuffix("/") { text.removeLast() }
        guard !text.isEmpty, !text.contains(" ") else { return [] }

        if text.contains("://") {
            return [URL(string: text)].compactMap { $0 }
        }

        let parts = text.split(separator: "/", maxSplits: 1)
        let host = String(parts[0])
        let path = parts.count > 1 ? "/" + parts[1] : ""
        let addresses = host.contains(":")
            ? ["http://\(text)", "https://\(text)"]
            : ["https://\(text)", "http://\(text)", "http://\(host):8096\(path)"]
        return addresses.compactMap { URL(string: $0) }
    }

    /// Sucht den Server und liefert einen Client mit der endgültigen Adresse, also nach Weiterleitungen.
    public static func discover(
        _ input: String,
        info: ClientInfo,
        session: URLSession = .shared
    ) async throws -> (client: JellyfinClient, server: PublicSystemInfo) {
        let candidates = candidateURLs(from: input)
        guard !candidates.isEmpty else { throw JellyfinError.invalidAddress }

        var failure = JellyfinError.serverNotFound
        for candidate in candidates {
            try Task.checkCancellation()
            let client = JellyfinClient(baseURL: candidate, info: info, session: session)
            var request = client.request("GET", publicInfoPath)
            request.timeoutInterval = 8
            guard let (data, response) = try? await session.data(for: request),
                  let http = response as? HTTPURLResponse, http.statusCode == 200 else { continue }
            guard let server = try? JellyfinJSON.decoder().decode(PublicSystemInfo.self, from: data),
                  server.id != nil else {
                failure = .notJellyfin
                continue
            }
            let finalURL = response.url.flatMap(baseURL(fromPublicInfoURL:)) ?? candidate
            return (JellyfinClient(baseURL: finalURL, info: info, session: session), server)
        }
        try Task.checkCancellation()
        throw failure
    }

    private static let publicInfoPath = "/System/Info/Public"

    static func baseURL(fromPublicInfoURL url: URL) -> URL? {
        let text = url.absoluteString
        guard let range = text.range(of: publicInfoPath, options: [.caseInsensitive, .backwards]) else { return nil }
        return URL(string: String(text[..<range.lowerBound]))
    }

    // MARK: - Anmelden

    public func signIn(userName: String, password: String) async throws -> JellyfinClient {
        struct Body: Encodable {
            let username: String
            let pw: String
        }
        let result: AuthenticationResult = try await send(
            "POST", "/Users/AuthenticateByName", body: Body(username: userName, pw: password)
        )
        return signedIn(with: result)
    }

    public func isQuickConnectEnabled() async -> Bool {
        (try? await send("GET", "/QuickConnect/Enabled")) ?? false
    }

    /// Seite im Browser, auf der man eine Anmeldung bestätigt. Der Code steht dort schon im Feld.
    public func quickConnectPage(code: String) -> URL? {
        var address = baseURL.absoluteString
        while address.hasSuffix("/") { address.removeLast() }
        return URL(string: "\(address)/web/#/quickconnect?code=\(code)")
    }

    public func startQuickConnect() async throws -> QuickConnectState {
        try await send("POST", "/QuickConnect/Initiate")
    }

    public func quickConnectState(secret: String) async throws -> QuickConnectState {
        try await send("GET", "/QuickConnect/Connect", query: [URLQueryItem(name: "secret", value: secret)])
    }

    public func signIn(quickConnectSecret secret: String) async throws -> JellyfinClient {
        struct Body: Encodable { let secret: String }
        let result: AuthenticationResult = try await send(
            "POST", "/Users/AuthenticateWithQuickConnect", body: Body(secret: secret)
        )
        return signedIn(with: result)
    }

    public func signOut() async throws {
        try await sendWithoutResult("POST", "/Sessions/Logout")
    }

    private func signedIn(with result: AuthenticationResult) -> JellyfinClient {
        signedIn(as: Credentials(
            userId: result.user.id,
            userName: result.user.name ?? "",
            accessToken: result.accessToken
        ))
    }

    // MARK: - Mediathek

    public func libraries() async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/UserViews", query: userQuery)
        return page.items
    }

    public func resumeItems(types: [String] = [], limit: Int = 20) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/UserItems/Resume", query: userQuery + Self.lean + [
            URLQueryItem(name: "limit", value: String(limit)),
            URLQueryItem(name: "mediaTypes", value: "Video"),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
        ] + types.map { URLQueryItem(name: "includeItemTypes", value: $0) })
        return page.items
    }

    public func nextUp(limit: Int = 20) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Shows/NextUp", query: userQuery + Self.lean + [
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
            URLQueryItem(name: "limit", value: String(limit)),
            URLQueryItem(name: "enableResumable", value: "false"),
        ])
        return page.items
    }

    public func latest(in libraryId: String, limit: Int = 20) async throws -> [JellyfinItem] {
        try await send("GET", "/Items/Latest", query: userQuery + Self.lean + [
            URLQueryItem(name: "parentId", value: libraryId),
            URLQueryItem(name: "limit", value: String(limit)),
        ])
    }

    public func items(
        in parentId: String? = nil,
        types: [String] = [],
        searchTerm: String? = nil,
        recursive: Bool = true,
        startIndex: Int = 0,
        limit: Int = 60
    ) async throws -> ItemsPage {
        var query = userQuery + Self.lean + [
            URLQueryItem(name: "recursive", value: String(recursive)),
            URLQueryItem(name: "sortBy", value: "SortName"),
            URLQueryItem(name: "sortOrder", value: "Ascending"),
            URLQueryItem(name: "startIndex", value: String(startIndex)),
            URLQueryItem(name: "limit", value: String(limit)),
        ]
        if searchTerm != nil { query += ["OriginalTitle", "Genres", "Tags", "ProviderIds"].map { URLQueryItem(name: "fields", value: $0) } }
        query += types.map { URLQueryItem(name: "includeItemTypes", value: $0) }
        if let parentId { query.append(URLQueryItem(name: "parentId", value: parentId)) }
        if let searchTerm { query.append(URLQueryItem(name: "searchTerm", value: searchTerm)) }
        return try await send("GET", "/Items", query: query)
    }

    /// Titel einer Mediathek oder Sammlung, seitenweise.
    public func titles(
        in library: JellyfinItem, startIndex: Int = 0, limit: Int = 60
    ) async throws -> ItemsPage {
        let types: [String] = switch library.collectionType ?? "" {
        case "movies": ["Movie"]
        case "tvshows": ["Series"]
        default: []
        }
        if !types.isEmpty {
            let page = try await items(in: library.id, types: types, startIndex: startIndex, limit: limit)
            if !page.items.isEmpty || (page.totalRecordCount ?? 0) > 0 { return page }
        }
        // Mediatheken aus Plugins finden ihre Titel oft nur ohne Typfilter und ohne Unterordner.
        return try await items(in: library.id, recursive: false, startIndex: startIndex, limit: limit)
    }

    /// Titel aus dem ganzen Server, zum Beispiel alle Filme eines Genres. Seitenweise und ohne Gesamtzahl, denn
    /// das Zählen dauert auf großen Servern länger als das Suchen.
    public func titles(_ query: TitleQuery, startIndex: Int = 0, limit: Int = 60) async throws -> [JellyfinItem] {
        var items = userQuery + Self.lean + [
            URLQueryItem(name: "recursive", value: String(query.isDeep)),
            URLQueryItem(name: "startIndex", value: String(startIndex)),
            URLQueryItem(name: "limit", value: String(limit)),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
            URLQueryItem(name: "fields", value: "Genres"),
            URLQueryItem(name: "fields", value: "Tags"),
            URLQueryItem(name: "fields", value: "ProviderIds"),
        ]
        items += query.sort.parameters(isReversed: query.isReversed)
        items += query.filter.parameters(isStarted: query.ids != nil)
        if let ids = query.ids { items.append(URLQueryItem(name: "ids", value: ids.joined(separator: ","))) }
        items += query.types.map { URLQueryItem(name: "includeItemTypes", value: $0) }
        if let parentId = query.parentId { items.append(URLQueryItem(name: "parentId", value: parentId)) }
        if let genre = query.genre { items.append(URLQueryItem(name: "genres", value: genre)) }
        if let tag = query.tag { items.append(URLQueryItem(name: "tags", value: tag)) }
        let page: ItemsPage = try await send("GET", "/Items", query: items)
        return page.items
    }

    public func genres(types: [String]) async throws -> [String] {
        let page: ItemsPage = try await send("GET", "/Genres", query: userQuery + [
            URLQueryItem(name: "sortBy", value: "SortName"),
            URLQueryItem(name: "enableImages", value: "false"),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
        ] + types.map { URLQueryItem(name: "includeItemTypes", value: $0) })
        return page.items.compactMap(\.name)
    }

    /// Alle Filme und Serien in Kurzform, damit die Suche ohne Wartezeit Vorschläge machen kann.
    public func titleIndex(limit: Int = 4000) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items", query: userQuery + [
            URLQueryItem(name: "recursive", value: "true"),
            URLQueryItem(name: "includeItemTypes", value: "Movie"),
            URLQueryItem(name: "includeItemTypes", value: "Series"),
            URLQueryItem(name: "enableUserData", value: "false"),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
            URLQueryItem(name: "enableImageTypes", value: "Primary"),
            URLQueryItem(name: "imageTypeLimit", value: "1"),
            URLQueryItem(name: "fields", value: "ProviderIds"),
            URLQueryItem(name: "fields", value: "OriginalTitle"),
            URLQueryItem(name: "fields", value: "Genres"),
            URLQueryItem(name: "limit", value: String(limit)),
        ])
        return page.items
    }

    /// Sucht einen bestimmten Titel, mit den Kennungen, an denen man ihn sicher erkennt.
    public func lookup(_ title: String, isMovie: Bool, limit: Int = 24) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items", query: userQuery + [
            URLQueryItem(name: "recursive", value: "true"),
            URLQueryItem(name: "includeItemTypes", value: isMovie ? "Movie" : "Series"),
            URLQueryItem(name: "searchTerm", value: title),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
            URLQueryItem(name: "enableImageTypes", value: "Primary"),
            URLQueryItem(name: "enableImageTypes", value: "Backdrop"),
            URLQueryItem(name: "imageTypeLimit", value: "1"),
            URLQueryItem(name: "fields", value: "ProviderIds"),
            URLQueryItem(name: "fields", value: "OriginalTitle"),
            URLQueryItem(name: "fields", value: "Genres"),
            URLQueryItem(name: "fields", value: "Tags"),
            URLQueryItem(name: "limit", value: String(limit)),
        ])
        return page.items
    }

    public func people(matching term: String, limit: Int = 8) async throws -> [JellyfinPerson] {
        let page: ItemsPage = try await send("GET", "/Persons", query: userQuery + [
            URLQueryItem(name: "searchTerm", value: term),
            URLQueryItem(name: "limit", value: String(limit)),
        ])
        return page.items.map {
            JellyfinPerson(id: $0.id, name: $0.name, role: nil, type: nil, primaryImageTag: $0.imageTag("Primary"))
        }
    }

    // MARK: - Downloads

    /// Ob der Verwalter des Servers diesem Benutzer Downloads erlaubt.
    public func allowsDownloads() async throws -> Bool {
        struct User: Decodable {
            struct Policy: Decodable { let enableContentDownloading: Bool? }
            let policy: Policy?
        }
        let user: User = try await send("GET", "/Users/Me")
        return user.policy?.enableContentDownloading ?? true
    }

    /// Vorschläge des Servers, passend zu dem, was der Benutzer schaut.
    public func suggestions(limit: Int = 12) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items/Suggestions", query: userQuery + [
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
            URLQueryItem(name: "type", value: "Movie"),
            URLQueryItem(name: "type", value: "Series"),
            URLQueryItem(name: "limit", value: String(limit)),
        ])
        return page.items
    }

    public func item(_ id: String) async throws -> JellyfinItem {
        try await send("GET", "/Items/\(id)", query: userQuery)
    }

    /// Kennzeichnet einen Titel als Anime, wenn er in einer Mediathek mit „Anime“ im Namen liegt. Manche Server tragen gar kein Genre ein.
    public func recognized(_ item: JellyfinItem) async -> JellyfinItem {
        guard !item.isAnime, item.kind == .movie || item.kind == .series else { return item }
        guard let above: [JellyfinItem] = try? await send("GET", "/Items/\(item.id)/Ancestors", query: userQuery) else { return item }
        return above.contains { $0.title.localizedCaseInsensitiveContains("anime") } ? item.asAnime() : item
    }

    public func similar(to itemId: String, limit: Int = 16) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items/\(itemId)/Similar", query: userQuery + [
            URLQueryItem(name: "limit", value: String(limit)),
        ])
        return page.items.filter { $0.id != itemId }
    }

    public func titles(with person: JellyfinPerson) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items", query: userQuery + [
            URLQueryItem(name: "personIds", value: person.id),
            URLQueryItem(name: "recursive", value: "true"),
            URLQueryItem(name: "includeItemTypes", value: "Movie"),
            URLQueryItem(name: "includeItemTypes", value: "Series"),
            URLQueryItem(name: "sortBy", value: "PremiereDate"),
            URLQueryItem(name: "sortOrder", value: "Descending"),
            URLQueryItem(name: "limit", value: "100"),
        ])
        return page.items
    }

    public func seasons(of seriesId: String) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Shows/\(seriesId)/Seasons", query: userQuery)
        return page.items
    }

    public func episodes(of seriesId: String, seasonId: String) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Shows/\(seriesId)/Episodes", query: userQuery + [
            URLQueryItem(name: "seasonId", value: seasonId),
            URLQueryItem(name: "fields", value: "Overview"),
        ])
        return page.items
    }

    /// Alle Folgen einer Serie ohne den Umweg über Staffeln, sortiert. Manche Plugins liefern keine Staffeln.
    public func allEpisodes(of seriesId: String) async throws -> [JellyfinItem] {
        let page: ItemsPage = try await send("GET", "/Items", query: userQuery + [
            URLQueryItem(name: "parentId", value: seriesId),
            URLQueryItem(name: "recursive", value: "true"),
            URLQueryItem(name: "includeItemTypes", value: "Episode"),
            URLQueryItem(name: "sortBy", value: "ParentIndexNumber"),
            URLQueryItem(name: "sortBy", value: "IndexNumber"),
            URLQueryItem(name: "fields", value: "Overview"),
        ])
        return page.items
    }

    /// Eine bestimmte Folge einer Serie. Manche Plugins kennen keine Staffeln, dann hilft die ganze Liste.
    public func episode(_ number: Int, season: Int, of seriesId: String) async throws -> JellyfinItem? {
        func isWanted(_ item: JellyfinItem) -> Bool { item.indexNumber == number && (item.parentIndexNumber ?? 1) == season }
        let page: ItemsPage = try await send("GET", "/Shows/\(seriesId)/Episodes", query: userQuery + [
            URLQueryItem(name: "season", value: String(season)),
            URLQueryItem(name: "fields", value: "Overview"),
        ])
        if let found = page.items.first(where: isWanted) { return found }
        return try await allEpisodes(of: seriesId).first(where: isWanted)
    }

    public func nextEpisode(after item: JellyfinItem) async throws -> JellyfinItem? {
        guard item.kind == .episode, let seriesId = item.seriesId else { return nil }
        let page: ItemsPage = try await send("GET", "/Shows/\(seriesId)/Episodes", query: userQuery + [
            URLQueryItem(name: "startItemId", value: item.id),
            URLQueryItem(name: "limit", value: "2"),
            URLQueryItem(name: "isMissing", value: "false"),
        ])
        return page.items.first { $0.id != item.id }
    }

    /// Was „Abspielen“ bei einer ganzen Serie meint: die nächste offene Folge, sonst die erste.
    public func episodeToPlay(of seriesId: String) async throws -> JellyfinItem? {
        let page: ItemsPage = try await send("GET", "/Shows/NextUp", query: userQuery + [
            URLQueryItem(name: "seriesId", value: seriesId),
            URLQueryItem(name: "limit", value: "1"),
            URLQueryItem(name: "enableTotalRecordCount", value: "false"),
        ])
        if let next = page.items.first { return next }
        let all = try await allEpisodes(of: seriesId)
        return all.first { ($0.parentIndexNumber ?? 0) > 0 } ?? all.first
    }

    /// Die Folgen nach dieser, der Reihe nach.
    public func episodes(after item: JellyfinItem, limit: Int) async throws -> [JellyfinItem] {
        guard let seriesId = item.seriesId else { return [] }
        let page: ItemsPage = try await send("GET", "/Shows/\(seriesId)/Episodes", query: userQuery + [
            URLQueryItem(name: "startItemId", value: item.id),
            URLQueryItem(name: "limit", value: String(limit + 1)),
            URLQueryItem(name: "isMissing", value: "false"),
        ])
        return page.items.filter { $0.id != item.id }
    }

    /// Was schon gesehen oder angefangen ist. Höchstens hundert Titel je Anfrage, denn die Kennungen stehen in der Adresse.
    public func states(of ids: [String]) async throws -> [String: JellyfinItem.UserData] {
        var states: [String: JellyfinItem.UserData] = [:]
        for start in stride(from: 0, to: ids.count, by: 100) {
            let page: ItemsPage = try await send("GET", "/Items", query: userQuery + [
                URLQueryItem(name: "ids", value: ids[start ..< min(start + 100, ids.count)].joined(separator: ",")),
                URLQueryItem(name: "enableTotalRecordCount", value: "false"),
                URLQueryItem(name: "enableImages", value: "false"),
            ])
            for item in page.items { states[item.id] = item.userData }
        }
        return states
    }

    public func setPlayed(_ played: Bool, itemId: String) async throws {
        try await sendWithoutResult(played ? "POST" : "DELETE", "/UserPlayedItems/\(itemId)", query: userQuery)
    }

    // MARK: - Bilder

    public enum ImageShape: Sendable {
        case poster, landscape
    }

    /// Bestes Bild für eine Kachel. Weicht auf Bilder der Serie aus, wenn der Titel selbst keines hat.
    public func imageURL(for item: JellyfinItem, shape: ImageShape, width: Int) -> URL? {
        switch shape {
        case .poster:
            if item.kind == .episode, let seriesId = item.seriesId, let tag = item.seriesPrimaryImageTag {
                return imageURL(itemId: seriesId, type: "Primary", tag: tag, width: width)
            }
            return item.imageTag("Primary").map { imageURL(itemId: item.id, type: "Primary", tag: $0, width: width) }
        case .landscape:
            if item.kind == .episode, let tag = item.imageTag("Primary") {
                return imageURL(itemId: item.id, type: "Primary", tag: tag, width: width)
            }
            if let tag = item.imageTag("Thumb") {
                return imageURL(itemId: item.id, type: "Thumb", tag: tag, width: width)
            }
            if let backdrop = backdropURL(for: item, width: width) { return backdrop }
            return item.imageTag("Primary").map { imageURL(itemId: item.id, type: "Primary", tag: $0, width: width) }
        }
    }

    public func imageURL(for person: JellyfinPerson, width: Int) -> URL? {
        person.primaryImageTag.map { imageURL(itemId: person.id, type: "Primary", tag: $0, width: width) }
    }

    /// Bild einer Sendung aus der Programmliste, falls der Anbieter eins mitschickt.
    public func imageURL(for program: LiveProgram, width: Int) -> URL? {
        for type in ["Primary", "Thumb"] {
            if let tag = program.imageTag(type) { return imageURL(itemId: program.id, type: type, tag: tag, width: width) }
        }
        return nil
    }

    public func backdropURL(for item: JellyfinItem, width: Int) -> URL? {
        if let tag = item.backdropImageTags?.first {
            return imageURL(itemId: item.id, type: "Backdrop", tag: tag, width: width)
        }
        if let parent = item.parentBackdropItemId, let tag = item.parentBackdropImageTags?.first {
            return imageURL(itemId: parent, type: "Backdrop", tag: tag, width: width)
        }
        return nil
    }

    func imageURL(itemId: String, type: String, tag: String, width: Int) -> URL {
        // Bei Add-ons steht dort gleich die Adresse des Bildes.
        if AddonLibrary.owns(itemId), let picture = URL(string: tag) { return picture }
        return url("/Items/\(itemId)/Images/\(type)", query: [
            URLQueryItem(name: "tag", value: tag),
            URLQueryItem(name: "maxWidth", value: String(width)),
            // Kaum sichtbarer Unterschied zu 90, aber deutlich weniger Daten.
            URLQueryItem(name: "quality", value: "80"),
        ])
    }

    // MARK: - Anfragen

    /// Nur Bilder, die eine Kachel zeigen kann. Das hält die Antworten klein.
    private static let lean = [
        URLQueryItem(name: "imageTypeLimit", value: "1"),
        URLQueryItem(name: "enableImageTypes", value: "Primary"),
        URLQueryItem(name: "enableImageTypes", value: "Thumb"),
        URLQueryItem(name: "enableImageTypes", value: "Backdrop"),
    ]

    var userQuery: [URLQueryItem] {
        credentials.map { [URLQueryItem(name: "userId", value: $0.userId)] } ?? []
    }

    /// Wert des Authorization-Headers. Der Player schickt ihn mit, damit kein Token in URLs steht.
    public var authorizationHeader: String {
        var fields = [
            ("Client", info.client),
            ("Device", info.device),
            ("DeviceId", info.deviceId),
            ("Version", info.version),
        ]
        if let credentials { fields.append(("Token", credentials.accessToken)) }
        return "MediaBrowser " + fields
            .map { "\($0.0)=\"\(Self.headerEncoded($0.1))\"" }
            .joined(separator: ", ")
    }

    private static func headerEncoded(_ value: String) -> String {
        // Nur ASCII: Gerätenamen wie "Jürgens iPhone" sind im Header sonst ungültig.
        let allowed = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? ""
    }

    func url(_ path: String, query: [URLQueryItem] = []) -> URL {
        guard var components = URLComponents(url: baseURL, resolvingAgainstBaseURL: false) else { return baseURL }
        var basePath = components.percentEncodedPath
        while basePath.hasSuffix("/") { basePath.removeLast() }
        components.percentEncodedPath = basePath + path
        if !query.isEmpty {
            components.queryItems = query
            // URLComponents lässt "+" stehen, der Server liest es aber als Leerzeichen.
            components.percentEncodedQuery = components.percentEncodedQuery?.replacingOccurrences(of: "+", with: "%2B")
        }
        return components.url ?? baseURL
    }

    /// Löst Adressen auf, die der Server relativ zu sich selbst angibt.
    func url(serverPath: String) -> URL? {
        if serverPath.contains("://") { return URL(string: serverPath) }
        var base = baseURL.absoluteString
        while base.hasSuffix("/") { base.removeLast() }
        return URL(string: base + (serverPath.hasPrefix("/") ? "" : "/") + serverPath)
    }

    func request(_ method: String, _ path: String, query: [URLQueryItem] = []) -> URLRequest {
        var request = URLRequest(url: url(path, query: query))
        request.httpMethod = method
        request.timeoutInterval = 30
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.setValue(authorizationHeader, forHTTPHeaderField: "Authorization")
        return request
    }

    func send<Response: Decodable>(
        _ method: String, _ path: String, query: [URLQueryItem] = [], timeout: TimeInterval = 30
    ) async throws -> Response {
        var request = request(method, path, query: query)
        request.timeoutInterval = timeout
        return try JellyfinJSON.decoder().decode(Response.self, from: await perform(request))
    }

    func send<Response: Decodable, Body: Encodable>(
        _ method: String, _ path: String, query: [URLQueryItem] = [], timeout: TimeInterval = 30, body: Body
    ) async throws -> Response {
        var urlRequest = request(method, path, query: query)
        urlRequest.timeoutInterval = timeout
        let data = try await perform(urlRequest, body: body)
        return try JellyfinJSON.decoder().decode(Response.self, from: data)
    }

    func sendWithoutResult(_ method: String, _ path: String, query: [URLQueryItem] = []) async throws {
        _ = try await perform(request(method, path, query: query))
    }

    func sendWithoutResult<Body: Encodable>(_ method: String, _ path: String, body: Body) async throws {
        _ = try await perform(request(method, path), body: body)
    }

    /// Antwort, wie sie kommt.
    func data(_ method: String, _ path: String, query: [URLQueryItem] = []) async throws -> Data { try await perform(request(method, path, query: query)) }

    func post(_ path: String, json: Data) async throws {
        var request = request("POST", path)
        request.httpBody = json
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        _ = try await perform(request)
    }

    /// Schlüssel genau so, wie sie hier stehen.
    func post(_ path: String, _ body: [String: Any]) async throws { try await post(path, json: JSONSerialization.data(withJSONObject: body)) }

    private func perform<Body: Encodable>(_ request: URLRequest, body: Body) async throws -> Data {
        var request = request
        request.httpBody = try JellyfinJSON.encoder().encode(body)
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        return try await perform(request)
    }

    private func perform(_ request: URLRequest) async throws -> Data {
        if let addons, let url = request.url, let whole = URLComponents(url: url, resolvingAgainstBaseURL: false) {
            var base = URLComponents(url: baseURL, resolvingAgainstBaseURL: false)?.percentEncodedPath ?? ""
            while base.hasSuffix("/") { base.removeLast() }
            let path = String(whole.percentEncodedPath.dropFirst(base.count))
            if let answer = try await addons.respond(request.httpMethod ?? "GET", path, query: whole.queryItems ?? [], body: request.httpBody) { return answer }
        }
        let (data, response) = try await session.data(for: request)
        switch (response as? HTTPURLResponse)?.statusCode ?? 0 {
        case 200 ..< 300: return data
        case 401:
            if credentials != nil { refused?() }
            throw JellyfinError.unauthorized
        case let status: throw JellyfinError.http(status)
        }
    }
}
