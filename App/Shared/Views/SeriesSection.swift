import JellyfinKit
import SwiftUI

/// Staffeln einer Serie mit ihren Folgen. Antippen spielt die Folge ab, das Info-Zeichen öffnet ihre Seite.
struct SeriesSection: View {
    let client: JellyfinClient
    let series: JellyfinItem

    @Environment(AppModel.self) private var app
    @State private var seasons: [Season] = []
    @State private var selection: String?
    @State private var episodes: [String: [JellyfinItem]] = [:]
    @State private var isSearching = true
    @State private var failure: String?
    /// Staffeln, deren Folgen nicht ankamen. Beim nächsten Öffnen fragt die App noch einmal.
    @State private var missed: [String: String] = [:]

    private struct Season: Identifiable, Hashable {
        let id: String
        let number: Int?
        let name: String

        var title: String {
            switch number {
            case 0?: "Extras"
            case let number?: "Staffel \(number)"
            case nil: name
            }
        }
    }

    private var selected: Season? { seasons.first { $0.id == selection } }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if let selected {
                SectionTitle(heading(selected))
                if seasons.count > 1 { seasonButtons }
                if let shown = episodes[selected.id], !shown.isEmpty { playedButton(selected, shown) }
                #if os(iOS)
                if let shown = episodes[selected.id], !AddonLibrary.owns(selected.id) { SeasonDownloadButton(title: selected.title, episodes: shown) }
                #endif
                if let shown = episodes[selected.id] {
                    LazyVStack(spacing: 14) {
                        ForEach(shown) { EpisodeRow(client: client, episode: $0) }
                    }
                } else if let problem = missed[selected.id] {
                    FailureView(message: problem) { Task { await loadEpisodes() } }.frame(maxWidth: .infinity)
                } else {
                    ProgressView().frame(maxWidth: .infinity).padding()
                }
            } else if isSearching {
                VStack(spacing: 10) {
                    ProgressView()
                    Text("Staffeln werden gesucht …").font(.callout.bold())
                }
                .frame(maxWidth: .infinity)
                .padding()
            } else {
                MascotMessage(title: "Keine Folgen gefunden", message: failure ?? "Der Server kennt zu dieser Serie noch keine Folgen.") {
                    Button("Noch mal suchen") { Task { await load() } }.buttonStyle(.themedProminent)
                }
                .frame(maxWidth: .infinity)
            }
        }
        .task(id: app.libraryVersion) { await load() }
        .task(id: selection) { await loadEpisodes() }
    }

    private func heading(_ season: Season) -> String {
        guard let count = episodes[season.id]?.count else { return season.title }
        return "\(season.title) · \(count) \(count == 1 ? "Folge" : "Folgen")"
    }

    private func playedButton(_ season: Season, _ shown: [JellyfinItem]) -> some View {
        let isPlayed = shown.allSatisfy { $0.userData?.played == true }
        return Button {
            // Selbst geordnete Staffeln kennt der Server nicht, dort zählt jede Folge einzeln.
            let ids = season.id.hasPrefix("nummer-") ? shown.map(\.id) : [season.id]
            app.markRequest = MarkRequest(title: "\(series.title), \(season.title)", ids: ids, isPlayed: !isPlayed)
        } label: { Label(isPlayed ? "Staffel ist gesehen" : "Staffel als gesehen markieren", systemImage: isPlayed ? "eye.fill" : "eye") }
            .buttonStyle(.themed)
    }

    private var seasonButtons: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 12 * Metrics.gapScale) {
                ForEach(seasons) { season in
                    Button(season.title) { selection = season.id }
                        .buttonStyle(ThemedButtonStyle(isProminent: season.id == selection))
                        .accessibilityAddTraits(season.id == selection ? .isSelected : [])
                }
            }
            .padding(.vertical, 6)
        }
        .scrollIndicators(.hidden)
        .scrollClipDisabled()
    }

    // MARK: - Laden

    private func load() async {
        isSearching = true
        failure = nil
        defer { isSearching = false }
        do {
            // Plugins legen Staffeln oft erst an, wenn eine Serie zum ersten Mal geöffnet wird.
            for delay in [0, 2, 4, 6] {
                if delay > 0 { try await Task.sleep(for: .seconds(delay)) }
                if try await findSeasons() { break }
            }
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
            return
        }
        guard !seasons.isEmpty else { return }
        if selected == nil {
            selection = (seasons.first { ($0.number ?? 1) > 0 } ?? seasons.first)?.id
        } else {
            await loadEpisodes(isRefresh: true)
        }
    }

    private func findSeasons() async throws -> Bool {
        let found = try await client.seasons(of: series.id)
        if !found.isEmpty {
            seasons = found.map { Season(id: $0.id, number: $0.indexNumber, name: $0.title) }
            if selection == nil {
                // Dort weitermachen, wo noch etwas offen ist.
                let open = found.first { $0.userData?.played != true && ($0.indexNumber ?? 0) > 0 }
                selection = (open ?? found.first { ($0.indexNumber ?? 0) > 0 } ?? found.first)?.id
            }
            return true
        }
        // Ohne Staffeln: Folgen direkt holen und selbst nach Staffelnummer ordnen.
        let all = try await client.allEpisodes(of: series.id)
        guard !all.isEmpty else { return false }
        let groups = Dictionary(grouping: all) { $0.parentIndexNumber ?? 1 }
        seasons = groups.keys.sorted().map { Season(id: "nummer-\($0)", number: $0, name: "Staffel \($0)") }
        for (number, items) in groups { episodes["nummer-\(number)"] = items }
        return true
    }

    private func loadEpisodes(isRefresh: Bool = false) async {
        guard let season = selected, !season.id.hasPrefix("nummer-") else { return }
        guard isRefresh || episodes[season.id] == nil else { return }
        missed[season.id] = nil
        do {
            var found = try await client.episodes(of: series.id, seasonId: season.id)
            if found.isEmpty {
                found = try await client.allEpisodes(of: series.id).filter { $0.parentIndexNumber == season.number }
            }
            episodes[season.id] = found
        } catch {
            if !error.isCancellation { missed[season.id] = error.localizedDescription }
        }
    }
}

private struct EpisodeRow: View {
    let client: JellyfinClient
    let episode: JellyfinItem

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme

    var body: some View {
        HStack(spacing: 12) {
            Button { app.play(episode) } label: {
                HStack(spacing: 14) {
                    thumbnail
                    VStack(alignment: .leading, spacing: 4) {
                        Text(title).font(.system(.subheadline, weight: .heavy)).lineLimit(2)
                        if let details { Text(details).font(.caption.weight(.semibold)).opacity(0.75) }
                        if let overview = episode.overview, !overview.isEmpty {
                            Text(overview).font(.caption).opacity(0.85).lineLimit(2)
                        }
                    }
                    .multilineTextAlignment(.leading)
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .contextMenu { ItemMenu(app: app, item: episode) }
            .accessibilityLabel("\(title) abspielen")
            VStack(spacing: 6) {
                NavigationLink(value: episode) {
                    Image(systemName: "info.circle").font(.title3.weight(.bold))
                        .frame(minWidth: 40, minHeight: Metrics.infoHeight).contentShape(Rectangle())
                }
                .accessibilityLabel("Infos zu \(title)")
                #if os(iOS)
                if !AddonLibrary.owns(episode.id) { DownloadButton(item: episode, isCompact: true) }
                #endif
            }
        }
        .buttonStyle(SquishButtonStyle())
        .foregroundStyle(theme.palette.surface.text)
        .padding(10)
        .background(theme.palette.surface.color)
        .themedFrame(cornerRadius: 14)
    }

    private var title: String { episode.indexNumber.map { "\($0). \(episode.title)" } ?? episode.title }

    private var details: String? {
        let progress = episode.userData?.playedPercentage ?? 0
        let state = episode.userData?.played == true ? "Gesehen" : progress > 1 ? "\(Int(progress)) % gesehen" : nil
        let parts = [episode.runtimeSeconds.map(\.shortDuration), state].compactMap { $0 }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    private var thumbnail: some View {
        RemoteImage(url: client.imageURL(for: episode, shape: .landscape, width: 400))
            .frame(width: Metrics.episodeWidth, height: Metrics.episodeWidth * 9 / 16)
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .overlay {
                Image(systemName: "play.fill").font(.callout.weight(.black)).foregroundStyle(theme.palette.accent.text)
                    .padding(9).background(theme.palette.accent.color, in: Circle())
            }
            .overlay(alignment: .bottom) {
                if let percentage = episode.userData?.playedPercentage, percentage > 0, percentage < 100 {
                    ThemedProgress(value: percentage / 100).padding(6)
                }
            }
    }
}
