import Foundation

/// Kleine Seite, die der Apple TV selbst im Heimnetz anbietet, solange er auf eine Anmeldung wartet. Das Handy öffnet sie im Browser, eine App braucht es dafür nicht.
/// AniList und MyAnimeList kennen nämlich keinen Code zum Eintippen wie Trakt. Der Weg: Diese Seite schickt das Handy über `TrackerService.page` zum Dienst, und die bringt die
/// Antwort hierher zurück. Klappt das nicht, nimmt sie bei AniList auch einen kopierten Text an. Dieselbe Seite gibt es in Kotlin.
public actor SignInPage {
    /// Steht auf dem Fernseher. So nimmt die Seite nur an, wer davor sitzt.
    public nonisolated let code: String
    private let service: String
    private let deviceName: String
    /// Anmeldeseite des Dienstes, die zu `TrackerService.page` zurückkehrt.
    private let authorize: String?
    /// Adresse dieses Geräts samt Anschluss, zum Beispiel „192.168.1.20:8765“. Steht erst fest, wenn die Seite erreichbar ist.
    private var address: String?
    /// Anmeldeseite, die mit einem Text zum Kopieren endet. nil: gibt es bei diesem Dienst nicht.
    private let signIn: String?
    /// Öffnet stattdessen Pluuu Player auf dem Handy.
    private let appLink: String
    /// Prüft den Text und meldet, was nicht stimmt. nil: angenommen.
    private let accept: @Sendable (String) async -> String?
    /// Statt einer Anmeldung nur ein Feld für einen Text, zum Beispiel die Adresse eines Add-ons. Darin steht, was gefragt ist.
    private let asks: String?
    private var tries = 0

    public init(service: String, deviceName: String, authorize: String? = nil, signIn: String?, appLink: String, code: String? = nil, asks: String? = nil, accept: @escaping @Sendable (String) async -> String?) {
        self.code = code ?? String(format: "%04d", Int.random(in: 0 ..< 10_000))
        self.service = service
        self.deviceName = deviceName
        self.authorize = authorize
        self.signIn = signIn
        self.appLink = appLink
        self.asks = asks
        self.accept = accept
    }

    public func opened(at address: String) { self.address = address }

    /// Der Weg über die Seite im Internet. Hinter dem „#“, damit GitHub nichts davon erfährt.
    private var way: String? {
        guard let authorize, let address, let next = authorize.addingPercentEncoding(withAllowedCharacters: .alphanumerics) else { return nil }
        return "\(TrackerService.page)#an=\(address)&code=\(code)&weiter=\(next)"
    }

    /// Ob eine Anfrage schon ganz da ist. Kommt mehr als 16 KB, ist es keine von dieser Seite.
    public static func isComplete(_ data: Data) -> Bool {
        guard data.count < 16_384 else { return true }
        guard let end = data.range(of: Data("\r\n\r\n".utf8)) else { return false }
        let head = String(decoding: data[..<end.lowerBound], as: UTF8.self).lowercased()
        let wanted = head.components(separatedBy: "\r\n").first { $0.hasPrefix("content-length:") }.flatMap { Int($0.dropFirst(15).trimmingCharacters(in: .whitespaces)) } ?? 0
        return data.count - (end.upperBound - data.startIndex) >= wanted
    }

    /// Antwort auf eine Anfrage, fertig zum Verschicken.
    public func respond(to request: Data) async -> Data {
        let text = String(decoding: request, as: UTF8.self)
        let parts = text.range(of: "\r\n\r\n").map { (String(text[..<$0.lowerBound]), String(text[$0.upperBound...])) } ?? (text, "")
        let line = parts.0.components(separatedBy: "\r\n").first?.split(separator: " ").map(String.init) ?? []
        guard line.count >= 2 else { return Self.answer(400, page("<p>Hier ist nichts.</p>")) }
        let target = line[1].split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false).map(String.init), isPost = line[0] == "POST"
        guard target[0] == "/" else { return Self.answer(404, page("<p>Hier ist nichts.</p>")) }
        let values = Self.form(isPost ? parts.1 : target.count > 1 ? target[1] : "")
        let given = (values["code"] ?? "").filter(\.isNumber)
        if tries >= 8 { return Self.answer(200, page("<p>Zu viele Versuche. Brich die Anmeldung am Fernseher ab und starte sie neu.</p>")) }
        if given.isEmpty { return Self.answer(200, askForCode("")) }
        if given != code {
            tries += 1
            return Self.answer(200, askForCode("Dieser Code steht nicht auf dem Fernseher."))
        }
        // So kommt es aus dem QR-Code: gleich weiter zum Dienst.
        if values["los"] != nil, let way { return Self.answer(302, "", next: way) }
        guard let sent = values["text"], !sent.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return Self.answer(200, steps("")) }
        var problem: String? = "Das ist nicht der ganze Text. Kopiere alles, was \(service) anzeigt."
        let isCallback = sent.range(of: "(^|&)code=", options: .regularExpression) != nil && sent.contains("state=")
        if let text = asks != nil ? sent.trimmingCharacters(in: .whitespacesAndNewlines) : isCallback ? sent : Self.token(in: sent) { problem = await accept(text) }
        if let problem { return Self.answer(200, steps(problem)) }
        if asks != nil { return Self.answer(200, page("<h2>Fertig</h2><p>Auf „\(Self.safe(deviceName))“ eingetragen. Du kannst diese Seite schließen oder noch etwas hinzufügen.</p>" + field)) }
        return Self.answer(200, page("<h2>Fertig</h2><p>„\(Self.safe(deviceName))“ ist jetzt bei \(service) angemeldet. Du kannst diese Seite schließen.</p>"))
    }

    /// Das Token aus dem eingesetzten Text. Manche kopieren die ganze Adresse mit.
    /// - Returns: nil, wenn es nicht der ganze Text ist.
    public static func token(in text: String) -> String? {
        var token = text
        if let start = text.range(of: "access_token=") { token = String(text[start.upperBound...].prefix { $0 != "&" && !$0.isWhitespace }) }
        token = token.filter { !$0.isWhitespace }
        return token.range(of: "^[A-Za-z0-9_.\\-]{8,6000}$", options: .regularExpression) == nil ? nil : token
    }

    private func askForCode(_ problem: String) -> String {
        page("<p>Gib den Code ein, der auf dem Fernseher steht.</p>\(note(problem))<form><input name=code inputmode=numeric maxlength=4 autofocus autocomplete=off><button>Weiter</button></form>")
    }

    private var field: String {
        "<form method=post><input type=hidden name=code value=\(code)><textarea name=text rows=4 placeholder=\"\(Self.safe(asks ?? ""))\"></textarea><button>An den Fernseher schicken</button></form>"
    }

    private func steps(_ problem: String) -> String {
        if asks != nil { return page(note(problem) + field) }
        let app = "<a class=second href=\"\(Self.safe(appLink))\">In Pluuu Player öffnen</a>"
        let main = way.map { "<p>Melde dich an, danach ist der Apple TV von selbst verbunden.</p><a href=\"\(Self.safe($0))\">Bei \(service) anmelden</a>" } ?? ""
        guard let signIn else { return page("\(note(problem))\(main)<p class=small>Oder mit Pluuu Player auf diesem Handy, angemeldet am selben Jellyfin-Server:</p>\(app)") }
        return page("""
        \(note(problem))\(main)<details><summary>Klappt das nicht?</summary><ol><li>Melde dich bei \(service) an.<a href="\(Self.safe(signIn))" target=_blank>Bei \(service) anmelden</a></li><li>\(service) zeigt dir danach einen langen Text. Kopiere ihn ganz.</li>\
        <li>Komm hierher zurück und setz ihn ein:<form method=post><input type=hidden name=code value=\(code)><textarea name=text rows=4 placeholder="Text einsetzen"></textarea><button>An den Fernseher schicken</button></form></li></ol>\
        <p class=small>Hast du Pluuu Player auf diesem Handy, geht es auch ohne Kopieren:</p>\(app)</details>
        """)
    }

    private func note(_ text: String) -> String { text.isEmpty ? "" : "<p class=bad>\(Self.safe(text))</p>" }

    private func page(_ content: String) -> String {
        """
        <!doctype html><html lang=de><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>Pluuu Player</title><style>
        body{font:17px system-ui,sans-serif;background:#5b2ee0;color:#fff;margin:0;padding:28px 22px;max-width:520px;margin:auto}h1{font-size:26px}li{margin:0 0 22px}
        a,button{display:block;box-sizing:border-box;width:100%;margin-top:12px;padding:15px;border:0;border-radius:14px;background:#ffd23f;color:#1b1033;font:700 17px system-ui;text-align:center;text-decoration:none}
        a.second{background:#7a55ee;color:#fff}input,textarea{box-sizing:border-box;width:100%;margin-top:12px;padding:13px;border:0;border-radius:12px;font:17px system-ui}.bad{background:#fff;color:#a3122b;padding:12px;border-radius:12px;font-weight:700}.small{opacity:.85;font-size:15px}details{margin-top:28px}summary{font-weight:700}
        </style><h1>\(service) auf „\(Self.safe(deviceName))“</h1>\(content)</html>
        """
    }

    private static func answer(_ status: Int, _ page: String, next: String? = nil) -> Data {
        let body = Data(page.utf8)
        return Data("HTTP/1.1 \(status) OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: \(body.count)\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n\(next.map { "Location: \($0)\r\n" } ?? "")Connection: close\r\n\r\n".utf8) + body
    }

    private static func safe(_ text: String) -> String {
        [("&", "&amp;"), ("<", "&lt;"), (">", "&gt;"), ("\"", "&quot;")].reduce(text) { $0.replacingOccurrences(of: $1.0, with: $1.1) }
    }

    private static func form(_ text: String) -> [String: String] {
        var values: [String: String] = [:]
        for part in text.split(separator: "&") {
            let pair = part.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            guard pair.count == 2 else { continue }
            values[String(pair[0])] = String(pair[1]).replacingOccurrences(of: "+", with: " ").removingPercentEncoding ?? ""
        }
        return values
    }
}
