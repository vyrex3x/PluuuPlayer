import JellyfinKit
import SwiftUI

/// Fragt vor dem Abspielen, welche Fassung laufen soll, etwa 4K mit Dolby Vision oder 1080p.
struct SourcePicker: View {
    let client: JellyfinClient
    let request: SourceRequest

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    @Environment(\.dismiss) private var dismiss
    @State private var versions: [JellyfinMediaSource]?
    @State private var resolution: String?
    @State private var failure: String?
    @State private var attempt = 0
    /// Add-ons brauchen oft viele Sekunden, deshalb nur auf Wunsch.
    @State private var isAsking = false
    @State private var hasAsked = false
    @State private var note: String?

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 22) {
                    header
                    if let failure {
                        FailureView(message: failure) {
                            self.failure = nil
                            attempt += 1
                        }
                    } else if let versions {
                        if resolutions.count > 1 { filter }
                        list(versions.filter { resolution == nil || VersionInfo($0).resolution == resolution })
                        if let note { Label(note, systemImage: "info.circle").font(.callout.bold()) }
                        if !hasAsked, request.purpose == .play, request.device == nil, app.addons.hasSources, !versions.contains(where: { AddonLibrary.ownsFile($0.id) }) {
                            Button { askAddons() } label: { Label(isAsking ? "Add-ons werden gefragt …" : "Auch in Add-ons suchen", systemImage: "magnifyingglass") }
                                .buttonStyle(.themed).disabled(isAsking)
                        }
                    } else {
                        HStack(spacing: 12) {
                            ProgressView()
                            Text("Quellen werden geladen …").font(.headline)
                            Spacer(minLength: 0)
                        }
                        .themedPanel()
                    }
                }
                .padding()
            }
            .background { backdrop }
            .navigationTitle(request.purpose == .play ? "Quelle wählen" : "Fassung laden")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            // Am Apple TV schließt die Zurück-Taste der Fernbedienung.
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button { dismiss() } label: { Image(systemName: "xmark") }.accessibilityLabel("Schließen")
                }
            }
            #endif
        }
        .task(id: attempt) { await load() }
    }

    private func load() async {
        do {
            let found = try await attempt == 0 ? request.versions.value : client.files(of: request.item)
            // Kam die Antwort erst spät und gibt es doch nur eine Fassung, ist nichts zu wählen.
            if found.count < 2, !request.isRunning, request.purpose == .download || app.settings.values.sourceChoice != .always {
                app.choose(found.first, for: request)
            } else {
                withAnimation { versions = found }
            }
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
        }
    }

    private func askAddons() {
        isAsking = true
        Task {
            do {
                let found = try await client.addonFiles(of: request.item)
                withAnimation { versions = (versions ?? []) + found }
            } catch { if !error.isCancellation { note = error.localizedDescription } }
            (isAsking, hasAsked) = (false, true)
        }
    }

    // MARK: - Aufbau

    private var backdrop: some View {
        ZStack {
            ThemedBackground()
            RemoteImage(url: client.backdropURL(for: request.item, width: 800)
                ?? client.imageURL(for: request.item, shape: .poster, width: 800))
                .blur(radius: 50)
                .opacity(0.45)
                .ignoresSafeArea()
        }
    }

    private var header: some View {
        VStack(spacing: 6) {
            Text(request.item.seriesName ?? request.item.title)
                .font(.system(.largeTitle, weight: .black))
                .lineLimit(2)
                .minimumScaleFactor(0.6)
            if let episode = request.item.episodeLabel {
                Text("\(episode) · \(request.item.title)").font(.system(.headline, weight: .heavy))
            }
            if let device = request.device { Text("Auf \(device.name)").font(.callout.bold()).opacity(0.85) }
        }
        .multilineTextAlignment(.center)
        .themedLettering()
        .padding(.vertical, 18)
    }

    private var resolutions: [String] {
        var seen = Set<String>()
        return (versions ?? []).compactMap { VersionInfo($0).resolution }.filter { seen.insert($0).inserted }
    }

    private var filter: some View {
        FlowLayout {
            Button("Alle") { withAnimation { resolution = nil } }
                .buttonStyle(ThemedButtonStyle(isProminent: resolution == nil))
            ForEach(resolutions, id: \.self) { value in
                Button(value) { withAnimation { resolution = value } }
                    .buttonStyle(ThemedButtonStyle(isProminent: resolution == value))
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func symbol(_ version: JellyfinMediaSource) -> String {
        if request.purpose == .download { return "arrow.down.circle.fill" }
        return version.id != nil && version.id == request.playing ? "checkmark.circle.fill" : "play.circle.fill"
    }

    private func list(_ shown: [JellyfinMediaSource]) -> some View {
        LazyVStack(spacing: 16) {
            ForEach(shown, id: \.self) { version in
                Button { app.choose(version, for: request) } label: {
                    HStack(spacing: 12) {
                        VersionRow(version: version)
                        Image(systemName: symbol(version)).font(.title.weight(.bold))
                            .foregroundStyle(theme.palette.accent.color)
                    }
                    .themedPanel()
                    .contentShape(Rectangle())
                }
                .buttonStyle(SquishButtonStyle())
            }
        }
    }
}

/// Eine Fassung mit Namen, Format, Sprachen und Größe.
struct VersionRow: View {
    let version: JellyfinMediaSource

    var body: some View {
        let info = VersionInfo(version)
        VStack(alignment: .leading, spacing: 7) {
            Text(info.title).font(.system(.headline, weight: .heavy))
            ForEach(Array(info.details.prefix(6).enumerated()), id: \.offset) { _, line in
                Text(line).font(.caption.weight(.medium)).opacity(0.8).lineLimit(2)
            }
            if !info.badges.isEmpty {
                FlowLayout(spacing: 6) { ForEach(info.badges, id: \.self) { Sticker($0) } }
            }
            if let facts = facts(info) { Text(facts).font(.caption.weight(.bold)) }
        }
        .multilineTextAlignment(.leading)
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    private func facts(_ info: VersionInfo) -> String? {
        let size = info.sizeInGigabytes.map { $0.formatted(.number.precision(.fractionLength(0 ... 2))) + " GB" }
        let parts = [info.codec, size].compactMap { $0 }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }
}
