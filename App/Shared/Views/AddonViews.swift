import JellyfinKit
import SwiftUI
import TrackerKit

/// Überschrift und darunter eine Reihe aus einem Add-on.
struct AddonRowView: View {
    let client: JellyfinClient
    let shelf: AddonShelf

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(spacing: 10) {
                SectionTitle(shelf.title)
                if shelf.catalog != nil {
                    NavigationLink(value: shelf) {
                        HStack(spacing: 3) {
                            Text("Alle")
                            Image(systemName: "chevron.right")
                        }
                        .font(.subheadline.weight(.heavy))
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(SquishButtonStyle())
                    .accessibilityLabel("Alle anzeigen: \(shelf.title)")
                }
            }
            .padding(.horizontal)
            ScrollView(.horizontal) {
                LazyHStack(alignment: .top, spacing: Metrics.spacing) {
                    ForEach(Array(shelf.items.enumerated()), id: \.element.id) { index, item in ItemCard(client: client, item: item, width: Metrics.posterWidth, order: index) }
                }
                .padding(.horizontal)
                .padding(.vertical, 4)
            }
            .scrollIndicators(.hidden)
            .scrollClipDisabled()
        }
        #if os(tvOS)
        .focusSection()
        #endif
    }
}

/// Eine ganze Liste als Raster. Lädt beim Scrollen nach.
struct AddonListView: View {
    let client: JellyfinClient
    let shelf: AddonShelf

    @Environment(AppModel.self) private var app
    @State private var items: [JellyfinItem] = []
    @State private var isFinished = false
    @State private var isLoading = false
    @State private var failure: String?

    var body: some View {
        ScrollView {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: Metrics.posterWidth * 0.85), spacing: Metrics.spacing)], spacing: Metrics.spacing) {
                ForEach(items) { item in
                    ItemCard(client: client, item: item).onAppear { if items.suffix(12).contains(where: { $0.id == item.id }) { Task { await loadMore() } } }
                }
            }
            .padding()
            if isLoading { ProgressView().padding() }
            if let failure { FailureView(message: failure) { Task { await loadMore() } } }
        }
        .themedPage()
        .navigationTitle(shelf.title)
        .onAppear { if items.isEmpty { items = shelf.items } }
    }

    private func loadMore() async {
        guard !isLoading, !isFinished else { return }
        (isLoading, failure) = (true, nil)
        defer { isLoading = false }
        do {
            let known = Set(items.map(\.id)), fresh = try await app.addons.titles(shelf, skip: items.count).filter { !known.contains($0.id) }
            // Manche Add-ons beachten die Stelle nicht und schicken immer wieder den Anfang.
            isFinished = fresh.isEmpty
            items += fresh
        } catch { if !error.isCancellation { failure = error.localizedDescription } }
    }
}

/// Alle Add-ons und Plugins, und das Feld für neue.
struct AddonsView: View {
    @Environment(AppModel.self) private var app
    @State private var address = ""
    @State private var problem: String?
    @State private var done: String?
    @State private var isLoading = false

    var body: some View {
        Form {
            Section {
                AppTextField("Adresse des Add-ons", text: $address) { add(address) }
                    .autocorrectionDisabled()
                    #if os(iOS)
                    .textInputAutocapitalization(.never)
                    .keyboardType(.URL)
                    #endif
                if let problem { Label(problem, systemImage: "exclamationmark.triangle.fill") }
                if let done { Label(done, systemImage: "checkmark.circle.fill") }
                Button(isLoading ? "Wird geprüft …" : "Hinzufügen") { add(address) }.disabled(isLoading)
                #if os(tvOS)
                // Lange Adressen tippt am Fernseher niemand gern. Das geht am Handy.
                PhoneEntry { await enter($0) }
                #endif
            } header: {
                ListNote("Hinzufügen")
            } footer: {
                ListNote("""
                Füge die Adresse eines Add-ons für Stremio oder eines Verzeichnisses mit Plugins für Nuvio ein. Sie endet auf „manifest.json“, auch „stremio://“ und Seiten bei GitHub gehen. \
                Was sie liefern, bestimmt, wer sie anbietet. Nimm nur welche, denen du vertraust.
                """)
            }
            .themedRows()

            if !app.addons.installed.isEmpty {
                Section {
                    ForEach(app.addons.installed) { addon in
                        NavigationLink { AddonView(url: addon.url) } label: { row(addon.manifest.name, addon.isOn ? addon.manifest.offers : "Ausgeschaltet", "puzzlepiece.extension.fill") }
                    }
                } header: {
                    ListNote("Deine Add-ons")
                } footer: {
                    ListNote("Weiter oben heißt: Seine Listen und Quellen stehen zuerst.")
                }
                .themedRows()
            }

            if !app.addons.repos.isEmpty {
                Section {
                    ForEach(app.addons.repos) { repo in
                        NavigationLink { PluginsView(url: repo.url) } label: { row(repo.name, "\(repo.plugins.filter(\.isOn).count) von \(repo.plugins.count) eingeschaltet", "wand.and.stars") }
                    }
                } header: {
                    ListNote("Deine Plugins")
                } footer: {
                    ListNote("Plugins sind kleine Skripte. Sie laufen abgeschottet auf diesem Gerät und suchen nur nach Quellen. An deine Anmeldung und deine Dateien kommen sie nicht.")
                }
                .themedRows()
            }

            let free = AddonCenter.suggestions.filter { known in !app.addons.installed.contains { $0.url == known.url } }
            if !free.isEmpty {
                Section {
                    ForEach(free, id: \.url) { known in Button { add(known.url) } label: { row(known.name, known.about, "plus.circle.fill") } }
                } header: {
                    ListNote("Vorschläge")
                } footer: {
                    ListNote("Beide kommen vom Team hinter Stremio selbst. Quellen zum Abspielen bringen sie nicht mit.")
                }
                .themedRows()
            }
        }
        .themedPage()
        .navigationTitle("Add-ons und Plugins")
    }

    private func row(_ title: String, _ note: String, _ symbol: String) -> some View {
        Label {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.headline)
                Text(note).font(.caption).opacity(0.75)
            }
        } icon: { Image(systemName: symbol) }
    }

    /// - Returns: Was nicht stimmt. nil: eingetragen.
    private func enter(_ text: String) async -> String? {
        (isLoading, problem, done) = (true, nil, nil)
        defer { isLoading = false }
        do { done = "„\(try await app.addons.add(text))“ ist eingetragen." } catch { problem = error.localizedDescription }
        return problem
    }

    private func add(_ text: String) {
        guard !isLoading, !text.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        Task { if await enter(text) == nil { address = "" } }
    }
}

#if os(tvOS)
/// QR-Code zu einer Seite, auf der man die Adresse am Handy einfügt.
private struct PhoneEntry: View {
    let accept: @MainActor @Sendable (String) async -> String?

    @Environment(AppModel.self) private var app
    @State private var page: (address: String, code: String)?

    var body: some View {
        HStack(spacing: 50) {
            if let page {
                QRCode(text: "http://\(page.address)/?code=\(page.code)", label: "QR-Code zum Eintragen am Handy", size: 300)
                VStack(alignment: .leading, spacing: 14) {
                    Text("Am bequemsten geht es am Handy: Scanne den Code mit der Kamera und füge die Adresse dort ein.").font(.headline)
                    Text("Oder öffne am Handy \(page.address) und gib \(page.code) ein. Handy und Apple TV müssen im selben WLAN sein.").font(.callout)
                }
            } else { Text("Die Seite für dein Handy wird vorbereitet …") }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 16)
        .task {
            let own = SignInPage(service: "Add-ons", deviceName: app.clientInfo.device, signIn: nil, appLink: "", asks: "Adresse des Add-ons einfügen, zum Beispiel https://…/manifest.json") { await accept($0) }
            guard let server = await SignInServer.start(own) else { return }
            page = (server.address, own.code)
            // Läuft, solange die Seite offen ist.
            while !Task.isCancelled { try? await Task.sleep(for: .seconds(3600)) }
            server.stop()
        }
    }
}
#endif

/// Ein einzelnes Add-on: an, aus, Reihenfolge, entfernen.
struct AddonView: View {
    let url: String

    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var asksRemove = false

    var body: some View {
        Form {
            if let place = app.addons.installed.firstIndex(where: { $0.url == url }) {
                let addon = app.addons.installed[place]
                content(addon, place)
                    .confirmationDialog("„\(addon.manifest.name)“ entfernen?", isPresented: $asksRemove, titleVisibility: .visible) {
                        Button("Entfernen", role: .destructive) {
                            app.addons.remove(addon)
                            dismiss()
                        }
                    }
            }
        }
        .themedPage()
        .navigationTitle("Add-on")
    }

    @ViewBuilder
    private func content(_ addon: InstalledAddon, _ place: Int) -> some View {
        let manifest = addon.manifest
        Section {
            LabeledContent("Liefert", value: manifest.offers)
            LabeledContent("Kommt von", value: addon.host)
            if let version = manifest.version { LabeledContent("Version", value: version) }
        } header: {
            ListNote(manifest.name)
        } footer: {
            if let about = manifest.about { ListNote(about) }
        }
        .themedRows()
        Section {
            Toggle("Eingeschaltet", isOn: Binding { addon.isOn } set: { change(addon, \.isOn, $0) })
            if manifest.catalogs.contains(where: \.isOpen) { Toggle("Listen auf der Startseite", isOn: Binding { addon.onHome } set: { change(addon, \.onHome, $0) }) }
            if place > 0 { Button("Weiter nach oben") { app.addons.move(addon, by: -1) } }
            if place < app.addons.installed.count - 1 { Button("Weiter nach unten") { app.addons.move(addon, by: 1) } }
        }
        .themedRows()
        Section {
            #if os(iOS)
            if manifest.canConfigure, let page = addon.configureURL { Link("Im Browser einstellen", destination: page) }
            #endif
            RenewButton(url: url)
            Button("Entfernen", role: .destructive) { asksRemove = true }
        } footer: {
            if manifest.canConfigure { ListNote("Nach dem Einstellen bekommst du auf der Seite eine neue Adresse. Trag sie als neues Add-on ein und entferne dieses.") }
        }
        .themedRows()
    }

    private func change(_ addon: InstalledAddon, _ path: WritableKeyPath<InstalledAddon, Bool>, _ value: Bool) {
        var addon = addon
        addon[keyPath: path] = value
        app.addons.update(addon)
    }
}

/// Holt die Beschreibung noch einmal.
private struct RenewButton: View {
    let url: String

    @Environment(AppModel.self) private var app
    @State private var message: String?

    var body: some View {
        Button {
            message = "Wird geprüft …"
            Task {
                do {
                    _ = try await app.addons.add(url)
                    message = "Auf dem neuesten Stand"
                } catch { message = error.localizedDescription }
            }
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                Text("Nach Änderungen suchen")
                if let message { Text(message).font(.caption).opacity(0.75) }
            }
        }
    }
}

/// Ein Verzeichnis mit Plugins, jedes mit eigenem Schalter.
struct PluginsView: View {
    let url: String

    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var asksRemove = false

    var body: some View {
        Form {
            if let repo = app.addons.repos.first(where: { $0.url == url }) {
                Section {
                    LabeledContent("Kommt von", value: repo.host)
                    RenewButton(url: url)
                    let isAnyOn = repo.plugins.contains(where: \.isOn)
                    Button(isAnyOn ? "Alle ausschalten" : "Alle einschalten") { set(repo) { _ in !isAnyOn } }
                } header: {
                    ListNote(repo.name)
                } footer: {
                    ListNote("""
                    Jedes eingeschaltete Plugin sucht beim Abspielen mit, höchstens 25 Sekunden lang. Weniger Plugins heißt schnellerer Start. \
                    Plugins brauchen die Nummer des Titels bei TMDB, die liefert zum Beispiel Cinemeta.
                    """)
                }
                .themedRows()
                Section {
                    ForEach(repo.plugins) { plugin in
                        Toggle(isOn: Binding { plugin.isOn } set: { value in set(repo) { $0.id == plugin.id ? value : $0.isOn } }) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(plugin.name)
                                let note = self.note(plugin)
                                if !note.isEmpty { Text(note).font(.caption).opacity(0.75).lineLimit(3) }
                            }
                        }
                    }
                } header: { ListNote("Plugins") }
                .themedRows()
                Section { Button("Entfernen", role: .destructive) { asksRemove = true } }
                    .themedRows()
                    .confirmationDialog("„\(repo.name)“ entfernen?", isPresented: $asksRemove, titleVisibility: .visible) {
                        Button("Entfernen", role: .destructive) {
                            app.addons.remove(repo)
                            dismiss()
                        }
                    }
            }
        }
        .themedPage()
        .navigationTitle("Plugins")
        .task { await app.addons.load() }
    }

    private func note(_ plugin: Plugin) -> String {
        [plugin.languages.map { $0.uppercased() }.joined(separator: ", "), plugin.about, app.addons.reports[plugin.file]].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
    }

    private func set(_ repo: PluginRepo, _ choose: (Plugin) -> Bool) {
        var repo = repo
        for place in repo.plugins.indices { repo.plugins[place].isOn = choose(repo.plugins[place]) }
        app.addons.update(repo)
    }
}
