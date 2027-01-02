import JellyfinKit
import SwiftUI
import UIKit

struct ItemDetailView: View {
    let client: JellyfinClient
    let item: JellyfinItem

    @Environment(AppModel.self) private var app
    @Environment(\.theme) private var theme
    @State private var details: JellyfinItem?
    @State private var similar: [JellyfinItem] = []
    @State private var bonus: [JellyfinItem] = []
    @State private var failure: String?

    /// Bis die vollständigen Daten da sind, reicht die Kurzfassung aus der Liste.
    private var shown: JellyfinItem { app.resume.apply(to: details ?? item) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                header
                VStack(alignment: .leading, spacing: 20) {
                    stickers
                    if shown.isPlayable { playButtons.entering(3) }
                    if shown.kind == .series {
                        FlowLayout(spacing: 12 * Metrics.gapScale) {
                            ShuffleButton(parentId: shown.id, types: ["Episode"])
                            MarkButtons(item: shown)
                            TrailerButton(item: shown)
                        }
                        .entering(3)
                    }
                    if let overview = shown.overview, !overview.isEmpty {
                        Text(overview).frame(maxWidth: .infinity, alignment: .leading).themedPanel().entering(5)
                    }
                    if let failure { Label(failure, systemImage: "exclamationmark.triangle.fill").themedPanel() }
                    if shown.kind == .series, shown.isAnime {
                        AnimeSections(client: client, series: shown)
                    } else if shown.kind == .series {
                        SeriesSection(client: client, series: shown)
                    } else if shown.kind == .movie, shown.isAnime {
                        CharacterSection(item: shown)
                    }
                    if !cast.isEmpty { CastRow(client: client, people: cast) }
                }
                .padding(.horizontal)
                .padding(.horizontal, Metrics.safeEdge)
                if !bonus.isEmpty {
                    ItemRow(client: client, title: "Trailer und Extras", items: bonus) { app.play($0) }
                        .padding(.horizontal, Metrics.safeEdge)
                }
                if !similar.isEmpty {
                    ItemRow(client: client, title: theme.style.spec.words.similar, items: similar)
                        .padding(.horizontal, Metrics.safeEdge)
                }
            }
            .padding(.bottom, 40)
        }
        .themedPage()
        .ignoresSafeArea(edges: Metrics.bleedEdges)
        .task(id: app.libraryVersion) { await load() }
    }

    // MARK: - Kopfbereich

    private var header: some View {
        RemoteImage(url: client.backdropURL(for: shown, width: headerWidth)
            ?? client.imageURL(for: shown, shape: .landscape, width: headerWidth))
            .frame(height: headerHeight)
            .overlay(alignment: .bottomLeading) {
                VStack(alignment: .leading, spacing: 4) {
                    if let series = shown.seriesName {
                        Text([series, shown.episodeLabel].compactMap { $0 }.joined(separator: " · "))
                            .font(.system(.headline, weight: .heavy))
                    }
                    Text(shown.title)
                        .font(.system(.largeTitle, weight: .black))
                        .lineLimit(3)
                        .minimumScaleFactor(0.6)
                }
                .themedLettering()
                .entering(2, x: -50, y: 0)
                .padding()
                .padding(.horizontal, Metrics.safeEdge)
            }
            .overlay(alignment: .bottom) { Rectangle().fill(theme.outline).frame(height: theme.outlineWidth) }
    }

    private var headerHeight: CGFloat {
        #if os(tvOS)
        return 700
        #else
        return UIDevice.current.userInterfaceIdiom == .pad ? 480 : 360
        #endif
    }

    /// Ein Telefon braucht kein Bild in Fernsehgröße.
    private var headerWidth: Int { UIDevice.current.userInterfaceIdiom == .phone ? 1200 : 1920 }

    private var stickers: some View {
        FlowLayout(spacing: 8) {
            let badges = facts + (shown.mediaSources?.first.map(MediaBadges.badges) ?? [])
            ForEach(Array(badges.enumerated()), id: \.element) { index, badge in Sticker(badge).entering(index) }
        }
    }

    private var facts: [String] {
        [
            shown.productionYear.map(String.init),
            shown.kind == .series ? nil : shown.runtimeSeconds.map(\.shortDuration),
            shown.officialRating,
            shown.communityRating.map { "★ " + $0.formatted(.number.precision(.fractionLength(1))) },
        ].compactMap { $0 }
    }

    private var playButtons: some View {
        FlowLayout(spacing: 12 * Metrics.gapScale) {
            let resume = shown.resumeSeconds
            Button {
                app.play(shown)
            } label: {
                Label(playTitle(resume), systemImage: "play.fill")
            }
            .buttonStyle(.themedProminent)
            if resume > 5 {
                Button("Von vorn") { app.play(shown, fromBeginning: true) }.buttonStyle(.themed)
            }
            QualityMenu()
            MarkButtons(item: shown)
            #if os(iOS)
            // Titel aus Add-ons gibt es nur als Stream.
            if !AddonLibrary.owns(shown.id) { DownloadButton(item: shown) }
            #endif
            TrailerButton(item: shown)
        }
    }

    /// Sagt gleich dazu, wo der Film startet.
    private func playTitle(_ resume: Double) -> String {
        let title = resume > 5 ? "Weiter ab \(resume.playbackTime)" : "Abspielen"
        if let target = app.connect.target { return "\(title) auf \(target.name)" }
        return app.party.isActive ? "\(title) für alle" : title
    }

    // MARK: - Laden

    private var cast: [JellyfinPerson] {
        let people = shown.people ?? []
        let actors = people.filter(\.isActor)
        return Array((actors.isEmpty ? people : actors).prefix(30))
    }

    private func load() async {
        failure = nil
        // Zu einer einzelnen Folge gibt es nichts Ähnliches, wohl aber zu ihrer Serie.
        let related = item.kind == .episode ? item.seriesId ?? item.id : item.id
        let known = similar
        async let found = known.isEmpty ? client.similar(to: related) : known
        do {
            let loaded = try await client.item(item.id)
            // Was schon als Anime erkannt ist, bleibt es beim Neuladen.
            details = details?.isAnime == true ? loaded.asAnime() : loaded
            details = await app.characters.recognize(loaded, client: client)
        } catch {
            if !error.isCancellation { failure = error.localizedDescription }
        }
        if let found = try? await found { similar = found }
        if bonus.isEmpty, item.kind == .movie || item.kind == .series { bonus = await client.bonus(of: item.id) }
    }
}

/// Spielt eine Serie oder Mediathek in zufälliger Reihenfolge.
struct ShuffleButton: View {
    let parentId: String?
    let types: [String]

    @Environment(AppModel.self) private var app

    var body: some View {
        Button { app.shuffle(in: parentId, types: types) } label: { Label("Zufällig", systemImage: "shuffle") }.buttonStyle(.themed)
    }
}

/// Der Trailer im Internet. Liegt einer auf dem Server, steht er weiter unten.
private struct TrailerButton: View {
    let item: JellyfinItem

    @Environment(AppModel.self) private var app
    @Environment(\.openURL) private var openURL

    var body: some View {
        if let address {
            Button {
                openURL(address) { isOpen in
                    if !isOpen { app.say("Auf diesem Gerät gibt es nichts, das den Trailer öffnen kann.") }
                }
            } label: { Label("Trailer", systemImage: "film") }
            .buttonStyle(.themed)
        }
    }

    private var address: URL? {
        item.remoteTrailers?.lazy.compactMap { $0.url.flatMap(URL.init(string:)) }.first { $0.scheme == "https" || $0.scheme == "http" }
    }
}

/// Original oder kleiner, direkt neben „Abspielen“. Die Wahl gilt auch für alle weiteren Titel.
private struct QualityMenu: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var app = app
        let quality = app.watchQuality
        Menu {
            Picker("Qualität beim Schauen", selection: $app.watchQuality) {
                ForEach(StreamQuality.allCases) { Text($0.description).tag($0) }
            }
        } label: {
            Label(quality == .original ? "Original" : quality.title, systemImage: "slider.horizontal.3")
        }
        .menuStyle(.button)
        .buttonStyle(.themed)
        .accessibilityLabel("Qualität beim Schauen: \(quality.title)")
    }
}
