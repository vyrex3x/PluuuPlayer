import AetherEngine
import AVFoundation
import JellyfinKit
import SwiftUI

/// Bedienung per Touch. Einmal tippen blendet die Leisten ein und aus, doppelt tippen links oder rechts springt.
struct PlayerControls: View {
    @ObservedObject var playback: PlaybackController
    @ObservedObject var engine: AetherEngine
    let look: PlayerLook
    let close: () -> Void

    @Environment(AppModel.self) private var app
    @State private var isVisible = true
    @State private var showsTracks = false
    @State private var showsDevices = false
    @State private var panel: PlayerTab?
    /// Der Knopf zum Überspringen bleibt zehn Sekunden von selbst stehen, danach nur mit der Bedienung.
    @State private var offersSkip = false
    @State private var book = EpisodeBook()
    @State private var fillsScreen = false
    @Environment(\.verticalSizeClass) private var height
    /// Jede Bedienung setzt einen neuen Wert und startet damit die Ausblendezeit neu.
    @State private var lastTouch = Date.now

    var body: some View {
        ZStack {
            if isVisible { Color.black.opacity(look.dimming).ignoresSafeArea().allowsHitTesting(false) }
            HStack(spacing: 0) {
                tapZone(-1)
                tapZone(1)
            }
            .ignoresSafeArea()
            StatsOverlay(playback: playback, mode: app.settings.values.stats, isNarrow: isVisible && height == .compact)
                .padding(12).padding(.top, isVisible ? 108 : 0)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)

            if isVisible {
                TransportButtons(
                    look: look, isPlaying: engine.state == .playing, isBusy: isBusy,
                    skip: { touched(); playback.skip($0) },
                    toggle: { touched(); playback.togglePause() },
                    zap: playback.item?.kind == .channel ? { touched(); app.zap($0) } : nil
                )
                VStack(spacing: 14) {
                    topBar
                    HStack(alignment: .top) {
                        if look.showsFormats { FormatLabels(labels: playback.formatLabels) }
                        Spacer(minLength: 0)
                        if let client = app.client, let channel = playback.item, channel.kind == .channel {
                            RecordNowButton(client: client, channel: channel) { isRecording in
                                symbol(isRecording ? "stop.circle.fill" : "record.circle").foregroundStyle(isRecording ? .red : look.controlColor)
                            }
                            .buttonStyle(SquishButtonStyle())
                        }
                        button("Anzeige: \(app.settings.values.stats.title)", "info.circle") { app.settings.values.stats = app.settings.values.stats.next }
                        button("Welches Lied läuft gerade?", "music.note") { app.songs.listen(to: engine) }
                    }
                    Spacer()
                    if let part = playback.skippable { skipButton(part) }
                    if playback.isLive {
                        LiveBar(item: playback.item, clock: engine.clock) { Task { await engine.seekToLiveEdge() } }
                    } else {
                        Scrubber(playback: playback, clock: engine.clock, look: look, touched: touched)
                    }
                    shortcuts
                }
                .padding()
            } else {
                if isBusy { ProgressView().controlSize(.large).tint(look.controlColor) }
                if offersSkip, let part = playback.skippable { skipButton(part).padding(24).frame(maxHeight: .infinity, alignment: .bottom) }
            }

            if let notice = playback.notice {
                Text(notice).font(.callout.bold()).multilineTextAlignment(.center).themedPanel()
                    .padding(40)
                    .frame(maxHeight: .infinity, alignment: .bottom)
                    .padding(.bottom, 60)
                    .allowsHitTesting(false)
            }
        }
        .foregroundStyle(look.controlColor)
        .onChange(of: lastTouch) { app.there.seen() }
        .statusBarHidden()
        .persistentSystemOverlays(.hidden)
        .task(id: lastTouch) {
            try? await Task.sleep(for: .seconds(4))
            guard !Task.isCancelled, engine.state == .playing, !showsTracks, !showsDevices, panel == nil else { return }
            withAnimation(.easeInOut(duration: 0.3)) { isVisible = false }
        }
        .sheet(isPresented: $showsTracks, onDismiss: touched) {
            TrackPicker(playback: playback, engine: engine).presentationDetents([.medium, .large])
        }
        .sheet(isPresented: $showsDevices, onDismiss: touched) { HandOffSheet().presentationDetents([.medium, .large]) }
        .sheet(item: $panel, onDismiss: touched) { tab in
            if let client = app.client { PlayerPanel(playback: playback, engine: engine, client: client, book: book, chosen: tab).presentationDetents([.medium, .large]) }
        }
        .task(id: playback.skippable) {
            offersSkip = playback.skippable != nil
            guard offersSkip, (try? await Task.sleep(for: .seconds(10))) != nil else { return }
            offersSkip = false
        }
        .onDisappear { engine.videoGravity = .resizeAspect }
        .task { await app.connect.look() }
    }

    private func touched() {
        lastTouch = .now
    }

    private func tapZone(_ direction: Double) -> some View {
        Color.clear
            .contentShape(Rectangle())
            .onTapGesture(count: 2) {
                playback.skip(direction * Double(look.skipSeconds))
                withAnimation { isVisible = true }
                touched()
            }
            .onTapGesture {
                withAnimation(.easeInOut(duration: 0.2)) { isVisible.toggle() }
                touched()
            }
            // Beim Fernsehen schaltet Wischen um: nach oben zum nächsten Sender, nach unten zum vorigen.
            .gesture(
                DragGesture(minimumDistance: 60).onEnded { drag in
                    let way = drag.translation
                    if playback.item?.kind == .channel, abs(way.height) > 2 * abs(way.width) { app.zap(way.height < 0 ? 1 : -1) }
                }
            )
            .accessibilityHidden(true)
    }

    private var isBusy: Bool {
        switch engine.playbackPhase {
        case .loading, .seeking, .rebuffering, .stalled: true
        default: !engine.hasFirstFrameReadyForDisplay
        }
    }

    private var topBar: some View {
        HStack(spacing: 14) {
            button("Schließen", "xmark", action: close)
            VStack(alignment: .leading) {
                Text(playback.item?.title ?? "").font(.headline.weight(.heavy)).lineLimit(1)
                if let subtitle { Text(subtitle).font(.caption.bold()).opacity(0.8).lineLimit(1) }
            }
            Spacer(minLength: 0)
            if playback.isPictureInPicturePossible {
                button("Bild in Bild", "pip.enter") { playback.startPictureInPicture() }
            }
            button(
                fillsScreen ? "Ganzes Bild zeigen" : "Bildschirm füllen",
                fillsScreen ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right"
            ) {
                fillsScreen.toggle()
                engine.videoGravity = fillsScreen ? .resizeAspectFill : .resizeAspect
            }
            button("Sprache, Untertitel und Bild", "captions.bubble.fill") { showsTracks = true }
        }
    }

    private func skipButton(_ part: SkipPart) -> some View {
        Button {
            touched()
            playback.jumpOver(part)
        } label: { SkipLabel(text: playback.skipLabel(part)) }
        .buttonStyle(SquishButtonStyle())
        .frame(maxWidth: .infinity, alignment: .trailing)
    }

    /// Knöpfe mit Text unter der Zeitleiste: Folgen, Kapitel, Info und Quelle, beim Fernsehen Sender und Programm.
    private var shortcuts: some View {
        var tabs: [(PlayerTab, String)] = [(.chapters, "film.stack"), (.info, "info.circle.fill"), (.source, "server.rack")]
        if playback.item?.kind == .channel { tabs = [(.channels, "list.bullet"), (.guide, "calendar")] }
        if playback.item?.kind == .episode { tabs.insert((.episodes, "list.bullet"), at: 0) }
        if playback.isAnime, playback.item?.kind != .channel { tabs.insert((.characters, "person.2.fill"), at: playback.item?.kind == .episode ? 1 : 0) }
        return ScrollView(.horizontal) { HStack(spacing: 4) {
            // Titel aus Add-ons kennt der Server nicht, andere Geräte fänden sie dort nicht.
            if !AddonLibrary.owns(playback.item?.id) {
                Button {
                    touched()
                    showsDevices = true
                } label: {
                    Label("Auf anderem Gerät", systemImage: "tv.and.mediabox.fill").font(.system(.footnote, weight: .heavy)).lineLimit(1)
                        .padding(.horizontal, 8).frame(minHeight: 40).contentShape(Rectangle())
                }
                .buttonStyle(SquishButtonStyle())
                .accessibilityLabel("Auf einem anderen Gerät weiterschauen")
            }
            ForEach(tabs, id: \.0) { tab, symbol in
                Button {
                    touched()
                    panel = tab
                } label: {
                    Label(tab.title, systemImage: symbol).font(.system(.footnote, weight: .heavy)).lineLimit(1)
                        .padding(.horizontal, 8).frame(minHeight: 40).contentShape(Rectangle())
                }
                .buttonStyle(SquishButtonStyle())
            }
        } }
        // Hochkant passen bei Anime nicht alle nebeneinander.
        .scrollIndicators(.hidden).scrollBounceBehavior(.basedOnSize, axes: .horizontal)
        .fixedSize(horizontal: false, vertical: true)
    }

    private var subtitle: String? {
        guard let item = playback.item else { return nil }
        if let program = app.program(on: item) { return program.title }
        guard let series = item.seriesName else { return nil }
        return [series, item.episodeLabel].compactMap { $0 }.joined(separator: " · ")
    }

    private func button(_ label: String, _ symbol: String, action: @escaping () -> Void) -> some View {
        Button {
            touched()
            action()
        } label: { self.symbol(symbol) }
        .buttonStyle(SquishButtonStyle())
        .accessibilityLabel(label)
    }

    private func symbol(_ name: String) -> some View {
        Image(systemName: name)
            .font(.system(size: 18 * look.buttonSize.scale, weight: .bold))
            .frame(minWidth: 44, minHeight: 44)
            .contentShape(Rectangle())
    }
}

/// Ein Tipp auf ein Gerät, und der Film läuft dort an derselben Stelle weiter. Dieses hier wird zur Fernbedienung.
private struct HandOffSheet: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                Text("Wo soll es weitergehen?").font(.title2.weight(.black))
                if let devices = app.connect.devices {
                    ForEach(devices) { device in
                        Button {
                            dismiss()
                            app.handOver(to: device)
                        } label: {
                            Label(device.name, systemImage: device.symbol).font(.headline.weight(.heavy)).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading)
                        }
                        .buttonStyle(.themedProminent)
                    }
                    if devices.isEmpty { Text("Gerade ist kein anderes Gerät da. Öffne Pluuu Player auf dem Fernseher, iPad oder PC und melde dich dort mit demselben Benutzer an.") }
                } else {
                    ProgressView().frame(maxWidth: .infinity)
                }
            }
            .padding(24)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .themedPage()
        // Wer die App am Fernseher jetzt erst öffnet, taucht gleich von selbst auf.
        .task {
            while !Task.isCancelled {
                await app.connect.look()
                try? await Task.sleep(for: .seconds(3))
            }
        }
    }
}

/// Zeitleiste zum Ziehen. Beobachtet die Uhr der Engine selbst, damit nicht der ganze Player zehnmal pro
/// Sekunde neu gezeichnet wird.
private struct Scrubber: View {
    let playback: PlaybackController
    @ObservedObject var clock: PlaybackClock
    let look: PlayerLook
    let touched: () -> Void

    /// Stelle unter dem Finger. Bleibt nach dem Loslassen stehen, bis der Film dort angekommen ist.
    @State private var target: Double?
    @State private var isDragging = false
    @State private var sheets = PreviewSheets()
    @Environment(\.verticalSizeClass) private var height

    var body: some View {
        let duration = max(playback.duration, 1)
        let time = min(max(target ?? clock.currentTime, 0), duration)
        VStack(spacing: 2) {
            if isDragging {
                PreviewPicture(playback: playback, sheets: sheets, seconds: time, width: height == .compact ? 150 : 220)
                Text(time.playbackTime).font(.title.weight(.black).monospacedDigit()).themedLettering()
                if let chapter = playback.chapterTitle(at: time) { Text(chapter).font(.callout.bold()).lineLimit(1).themedLettering() }
            }
            HStack(spacing: 12) {
                Text(time.playbackTime)
                GeometryReader { geometry in
                    SeekTrack(fraction: time / duration, bar: look.bar, isActive: isDragging, buffered: clock.bufferedPosition / duration, marks: playback.chapterMarks)
                        .contentShape(Rectangle())
                        .gesture(
                            DragGesture(minimumDistance: 0)
                                .onChanged { drag in
                                    isDragging = true
                                    target = duration * min(max(drag.location.x / geometry.size.width, 0), 1)
                                    touched()
                                }
                                .onEnded { _ in finish() }
                        )
                }
                .frame(height: 44)
                Text("-" + (duration - time).playbackTime)
            }
            .font(.footnote.bold().monospacedDigit())
        }
        #if DEBUG
        .onAppear { if Demo.screen == .controls { (target, isDragging) = (3480, true) } }
        #endif
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Position")
        .accessibilityValue("\(time.playbackTime) von \(duration.playbackTime)")
        .accessibilityAdjustableAction { direction in
            playback.skip(Double(direction == .increment ? look.skipSeconds : -look.skipSeconds))
        }
    }

    private func finish() {
        isDragging = false
        touched()
        guard let target else { return }
        playback.seek(to: target)
        Task {
            // Kurz halten, damit der Knopf nicht erst an die alte Stelle zurückspringt.
            try? await Task.sleep(for: .milliseconds(700))
            while playback.engine.isSeeking { try? await Task.sleep(for: .milliseconds(100)) }
            if !isDragging { self.target = nil }
        }
    }
}
