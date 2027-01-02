#if canImport(JavaScriptCore)
import Foundation
import JavaScriptCore

/// Der Motor für Plugins: JavaScriptCore, das jedes Apple-Gerät mitbringt. Jeder Lauf bekommt seinen eigenen, danach bleibt nichts übrig.
public final class ScriptEngine: PluginEngine {
    /// Weiterleitungen folgt die App selbst, um jede Adresse zu prüfen.
    private final class NoRedirect: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        func urlSession(_: URLSession, task _: URLSessionTask, willPerformHTTPRedirection _: HTTPURLResponse, newRequest _: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) { completionHandler(nil) }
    }

    private let runtime: String
    private let session: URLSession

    /// - Parameter runtime: Die gemeinsame Umgebung, gebaut aus Windows/Plugins/laufzeit.js.
    public init(runtime: String) {
        self.runtime = runtime
        let configuration = URLSessionConfiguration.ephemeral
        // Ohne gemeinsame Cookies: Kein Plugin sieht, was ein anderes angefangen hat.
        configuration.httpShouldSetCookies = false
        configuration.httpCookieAcceptPolicy = .never
        configuration.httpCookieStorage = nil
        configuration.urlCache = nil
        configuration.timeoutIntervalForRequest = 15
        session = URLSession(configuration: configuration, delegate: NoRedirect(), delegateQueue: nil)
    }

    public func run(_ code: String, ask: String, mayGoHome: Bool) async throws -> Data {
        let run = Run(session: session, mayGoHome: mayGoHome)
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { run.start($0, runtime: runtime, code: code, ask: ask) }
        } onCancel: { run.finish(.failure(CancellationError())) }
    }

    /// Ein einzelner Lauf. Alles am Skript geschieht auf einer eigenen Warteschlange.
    private final class Run: @unchecked Sendable {
        private let queue = DispatchQueue(label: "Plugin"), lock = NSLock()
        private let session: URLSession
        private let mayGoHome: Bool
        private var waiting: CheckedContinuation<Data, Error>?
        private var result: Result<Data, Error>?
        private var context: JSContext?
        private var tasks: [Task<Void, Never>] = []
        private var requests = 0

        init(session: URLSession, mayGoHome: Bool) { (self.session, self.mayGoHome) = (session, mayGoHome) }

        private var isOver: Bool {
            lock.lock()
            defer { lock.unlock() }
            return result != nil
        }

        /// Nur das erste Ergebnis zählt. Auch ein endloses Skript hält danach niemanden mehr auf.
        func finish(_ result: Result<Data, Error>) {
            lock.lock()
            guard self.result == nil else { return lock.unlock() }
            self.result = result
            let waiting = waiting, tasks = tasks
            (self.waiting, self.tasks) = (nil, [])
            lock.unlock()
            tasks.forEach { $0.cancel() }
            waiting?.resume(with: result)
            queue.async { self.context = nil }
        }

        private func keep(_ task: Task<Void, Never>) {
            lock.lock()
            let isOver = result != nil
            if !isOver { tasks.append(task) }
            lock.unlock()
            if isOver { task.cancel() }
        }

        func start(_ continuation: CheckedContinuation<Data, Error>, runtime: String, code: String, ask: String) {
            lock.lock()
            if let result {
                lock.unlock()
                return continuation.resume(with: result)
            }
            waiting = continuation
            lock.unlock()
            queue.async {
                guard !self.isOver, let context = JSContext() else { return self.finish(.failure(AddonError("Das Plugin lässt sich nicht starten."))) }
                self.context = context
                context.exceptionHandler = { [weak self] _, error in self?.finish(.failure(AddonError(error?.toString() ?? "Das Skript ist kaputt."))) }
                let host: @convention(block) (String, Double, String) -> Void = { [weak self] kind, id, text in self?.obey(kind, id, text) }
                context.setObject(host, forKeyedSubscript: "__host" as NSString)
                context.evaluateScript(runtime)
                context.objectForKeyedSubscript("__run")?.call(withArguments: [code, ask])
            }
        }

        private func deliver(_ kind: String, _ id: Double, _ text: String) {
            queue.async {
                guard !self.isOver else { return }
                self.context?.objectForKeyedSubscript("__deliver")?.call(withArguments: [kind, id, text])
            }
        }

        private func obey(_ kind: String, _ id: Double, _ text: String) {
            switch kind {
            case "fetch":
                requests += 1
                guard requests <= 200 else { return deliver("fetchfail", id, "Zu viele Anfragen") }
                keep(Task {
                    do { deliver("fetch", id, try await fetch(text)) } catch { deliver("fetchfail", id, "\(type(of: error))") }
                })
            case "timer":
                let pause = min(max(Double(text) ?? 0, 0), 60_000)
                keep(Task {
                    guard (try? await Task.sleep(nanoseconds: UInt64(pause * 1_000_000))) != nil else { return }
                    deliver("timer", id, "")
                })
            case "done": finish(.success(Data(text.utf8)))
            case "fail": finish(.failure(AddonError(text)))
            default: break
            }
        }

        private static let mostBytes = 12_000_000
        private static let browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36"

        private func fetch(_ text: String) async throws -> String {
            let ask = try Loose(json: Data(text.utf8))
            guard let first = ask.text("url").flatMap({ URL(string: $0) ?? $0.addingPercentEncoding(withAllowedCharacters: .urlFragmentAllowed).flatMap(URL.init(string:)) }) else { throw URLError(.badURL) }
            var url = first, method = ask.text("method") ?? "GET"
            var body = (ask["text"].value as? String).map { Data($0.utf8) } ?? ask.text("data").flatMap { Data(base64Encoded: $0) }
            let headers = (ask["headers"].value as? [String: Any] ?? [:]).compactMapValues { Loose($0).text }.filter { $0.value.rangeOfCharacter(from: .controlCharacters) == nil }
            for hop in 0 ... 10 {
                guard let host = url.host, ["http", "https"].contains(url.scheme?.lowercased() ?? ""), mayGoHome || !AddonLibrary.isNear(host) else { throw URLError(.noPermissionsToReadFile) }
                var request = URLRequest(url: url)
                request.httpMethod = method
                if method != "GET", method != "HEAD" { request.httpBody = body }
                request.setValue(Self.browser, forHTTPHeaderField: "User-Agent")
                for (name, value) in headers where !["host", "content-length", "accept-encoding", "connection"].contains(name.lowercased()) {
                    // Nach einem Sprung zu einem anderen Rechner gehen Zugangsdaten nicht mit.
                    if hop > 0, host != first.host, ["authorization", "cookie"].contains(name.lowercased()) { continue }
                    request.setValue(value, forHTTPHeaderField: name)
                }
                let (stream, answer) = try await session.bytes(for: request)
                guard let http = answer as? HTTPURLResponse else { throw URLError(.badServerResponse) }
                if ask.flag("follows"), hop < 10, [301, 302, 303, 307, 308].contains(http.statusCode), let next = http.value(forHTTPHeaderField: "Location").flatMap({ URL(string: $0, relativeTo: url)?.absoluteURL }) {
                    stream.task.cancel()
                    url = next
                    if http.statusCode == 303 || (http.statusCode < 303 && method == "POST") { (method, body) = ("GET", nil) }
                    continue
                }
                // Ein Film statt einer Seite. Niemand braucht ihn im Arbeitsspeicher.
                guard http.expectedContentLength < Self.mostBytes else { throw URLError(.dataLengthExceedsMaximum) }
                var data = Data()
                data.reserveCapacity(Int(max(http.expectedContentLength, 65536)))
                for try await byte in stream {
                    data.append(byte)
                    if data.count > Self.mostBytes { throw URLError(.dataLengthExceedsMaximum) }
                }
                let kind = http.mimeType?.lowercased() ?? ""
                let isText = kind.isEmpty || kind.hasPrefix("text/") || ["json", "xml", "javascript", "urlencoded", "mpegurl"].contains { kind.contains($0) }
                var list: [String: String] = [:]
                for (name, value) in http.allHeaderFields { list["\(name)".lowercased()] = "\(value)" }
                var found: [String: Any] = [
                    "status": http.statusCode, "statusText": HTTPURLResponse.localizedString(forStatusCode: http.statusCode), "url": url.absoluteString, "redirected": hop > 0, "headers": list,
                    "cookies": Self.cookies(list["set-cookie"]),
                ]
                if isText {
                    let isLatin = ["iso-8859-1", "windows-1252", "latin1"].contains(http.textEncodingName?.lowercased() ?? "")
                    found["text"] = isLatin ? String(data: data, encoding: .windowsCP1252) ?? "" : String(decoding: data, as: UTF8.self)
                } else { found["data"] = data.base64EncodedString() }
                return String(decoding: try JSONSerialization.data(withJSONObject: found), as: UTF8.self)
            }
            throw URLError(.httpTooManyRedirects)
        }

        /// Apple fasst mehrere Cookies in einer Zeile zusammen. Getrennt wird am Komma vor dem nächsten Namen, denn im Datum steht auch eins.
        private static func cookies(_ text: String?) -> [String] {
            guard let text else { return [] }
            return text.replacingOccurrences(of: ",\\s*(?=[^;,\\s]+=)", with: "\n", options: .regularExpression).components(separatedBy: "\n")
        }
    }
}
#endif
