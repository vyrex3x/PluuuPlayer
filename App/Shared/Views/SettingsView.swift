import JellyfinKit
import SwiftUI

struct SettingsView: View {
    @Environment(AppModel.self) private var app
    @State private var asksSignOut = false

    private static let languages = ["de", "en", "fr", "es", "it", "ja", "ko", "tr", "pl", "ru"]

    var body: some View {
        @Bindable var settings = app.settings
        Form {
            Section {
                NavigationLink { DesignView() } label: {
                    Label("Aussehen", systemImage: "paintpalette.fill").font(.headline)
                }
                NavigationLink { MascotDesignView() } label: {
                    Label("Deine Figur", systemImage: "face.smiling.inverse").font(.headline)
                }
                NavigationLink { PlayerDesignView() } label: {
                    Label("Player gestalten", systemImage: "play.rectangle.fill").font(.headline)
                }
            } footer: {
                ListNote("Stil, Farben und Knöpfe für die App und den Player selbst gestalten und die Figur anziehen.")
            }
            .themedRows()

            Section {
                Picker("Quelle wählen", selection: $settings.values.sourceChoice) {
                    ForEach(SourceChoice.allCases) { Text($0.title).tag($0) }
                }
            } header: {
                ListNote("Vor dem Abspielen")
            } footer: {
                ListNote("Fragt nach, welche Fassung eines Films laufen soll, zum Beispiel 4K oder 1080p.")
            }
            .themedRows()

            Section {
                Picker("Qualität beim Schauen", selection: $settings.values.quality) {
                    ForEach(StreamQuality.allCases) { Text($0.title).tag($0) }
                }
                #if os(iOS)
                Picker("Unterwegs, im Mobilfunk", selection: $settings.values.mobileQuality) {
                    Text("Wie zu Hause").tag(StreamQuality?.none)
                    ForEach(StreamQuality.allCases) { Text($0.title).tag(StreamQuality?.some($0)) }
                }
                #endif
                Picker("Puffer", selection: $settings.values.buffer) {
                    ForEach(BufferSize.allCases) { Text($0.title).tag($0) }
                }
            } header: {
                ListNote("Qualität und Puffer")
            } footer: {
                ListNote("""
                Original spielt die Datei unverändert ab (Direct Play). Kleinere Fassungen rechnet dein Server während des Schauens aus, \
                das spart Datenvolumen: 5 Mbit/s sind höchstens 2,25 GB pro Stunde. Ein großer Puffer hilft gegen Aussetzer und braucht so lange freien Speicher, höchstens ein Viertel davon.
                """)
            }
            .themedRows()

            Section {
                Picker("Hochskalierung", selection: $settings.values.upscaling) {
                    ForEach(Upscaling.allCases) { Text($0.title).tag($0) }
                }
                Toggle("Anime automatisch erkennen", isOn: $settings.values.detectsAnime)
            } header: {
                ListNote("Bild")
            } footer: {
                ListNote("""
                Rechnet niedrig aufgelöste Videos auf die Auflösung des Displays hoch. Braucht iOS oder tvOS 26 \
                und mehr Akku. HDR und Dolby Vision bleiben immer unverändert. „Filme und Serien, scharf“ passt für echte Aufnahmen, Anime4K für Gezeichnetes. \
                NVIDIA RTX Video gibt es nur am PC.
                """)
            }
            .themedRows()

            Section {
                Picker("DTS und TrueHD umwandeln in", selection: $settings.values.audioOutput.conversion) {
                    ForEach(AudioConversion.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                Toggle(
                    "Höhenkanäle (TrueHD Atmos, DTS:X)",
                    isOn: $settings.values.audioOutput.rendersHeightChannels
                )
                languagePicker("Sprache", none: "Standard der Datei", selection: $settings.values.audioLanguage)
            } header: {
                ListNote("Ton")
            } footer: {
                ListNote("""
                Apple-Geräte spielen DTS und TrueHD nicht selbst ab, deshalb wandelt die App sie um. „Automatisch“ nimmt PCM ohne Verlust, wenn dein Receiver \
                oder deine Soundbar mehrere Kanäle annimmt, sonst Dolby Digital Plus 5.1. Hast du keine Sprache gewählt, läuft die Standardspur der Datei, \
                und zwar in der besten Fassung. Über Bluetooth wird jeder Ton komprimiert übertragen.

                Höhenkanäle brauchen iOS oder tvOS 26 und haben bei Atmos und DTS:X Vorrang.
                """)
                #if os(tvOS)
                ListNote("""
                Zeigt dein Fernseher oder Receiver kein Dolby Atmos an? Öffne die Einstellungen des Apple TV, dort „Video und Audio“ und „Audioformat“. \
                „Format ändern“ muss aus sein und Dolby Atmos eingeschaltet.
                """)
                #endif
            }
            .themedRows()

            Section {
                Picker("Lautsprecher", selection: $settings.values.shape.layout) { ForEach(AudioLayout.allCases) { Text($0.title).tag($0) } }
                Picker("Stimmen lauter", selection: $settings.values.shape.dialogDecibels) {
                    ForEach(AudioShape.dialogSteps, id: \.self) { Text(AudioShape.dialogTitle($0)).tag($0) }
                }
                Toggle("Nachtmodus", isOn: $settings.values.shape.isNight)
                Toggle("Raumklang für Kopfhörer", isOn: $settings.values.shape.isForHeadphones)
                #if os(tvOS)
                Picker("An Receiver durchreichen", selection: $settings.values.passthrough) { ForEach(Passthrough.allCases) { Text($0.title).tag($0) } }
                #endif
            } header: {
                ListNote("Lautsprecher und Klang")
            } footer: {
                ListNote("""
                „Automatisch“ lässt den Ton, wie er ist. Mit 2.0, 5.1 oder 7.1 rechnet die App ihn auf genau so viele Lautsprecher um. \
                Der Nachtmodus macht Lautes leiser und Leises lauter.
                """)
                #if os(tvOS)
                ListNote("Durchreichen ist ein Versuch: Der Receiver bekommt Dolby oder DTS unverändert und entpackt es selbst. Dafür muss am Apple TV „Ununterbrochene Audioverbindung“ aus sein.")
                #endif
            }
            .themedRows()

            Section {
                languagePicker("Untertitel", none: "Aus", selection: $settings.values.subtitleLanguage)
                Toggle("Nächste Folge automatisch abspielen", isOn: $settings.values.playsNextEpisode)
                Picker("„Schaust du noch?“ fragen", selection: $settings.values.asksAfter) {
                    ForEach(PlayerSettings.Values.askSteps, id: \.self) { Text(PlayerSettings.Values.askTitle($0)).tag($0) }
                }
                Picker("Nach einer Pause zurückspringen", selection: $settings.values.rewindsAfterPause) {
                    ForEach(PlayerSettings.Values.rewindSteps, id: \.self) { Text(PlayerSettings.Values.rewindTitle($0)).tag($0) }
                }
                Picker("Intro und Rückblick", selection: $settings.values.intro) { ForEach(SkipMode.allCases) { Text($0.title).tag($0) } }
                Picker("Abspann und Vorschau", selection: $settings.values.outro) { ForEach(SkipMode.allCases) { Text($0.title).tag($0) } }
                Picker("Anzeige über dem Film", selection: $settings.values.stats) { ForEach(StatsMode.allCases) { Text($0.title).tag($0) } }
            } header: {
                ListNote("Untertitel und Wiedergabe")
            } footer: {
                ListNote("Intro und Abspann findet die App, wenn dein Server die Stellen kennt (zum Beispiel mit dem Plugin „Intro Skipper“) oder die Kapitel passend heißen.")
            }
            .themedRows()

            if AppTextField.isOffered {
                Section {
                    Toggle("Tastatur der App benutzen", isOn: $settings.values.usesOwnKeyboard)
                } header: {
                    ListNote("Tastatur")
                } footer: {
                    ListNote("Die Tastatur der App zeigt alle Buchstaben auf einmal, mit Umlauten. Ausgeschaltet öffnet sich die von Apple, damit geht auch Diktieren und die Eingabe über ein anderes Gerät.")
                }
                .themedRows()
            }

            #if os(iOS)
            Section {
                Picker("Qualität", selection: $settings.values.downloadQuality) {
                    ForEach(DownloadQuality.allCases) { Text($0.title).tag($0) }
                }
                Toggle("Nur im WLAN laden", isOn: $settings.values.downloadsOnlyOnWifi)
            } header: {
                ListNote("Downloads")
            } footer: {
                ListNote("Ganze Staffeln lädt die App ohne Nachfrage, bei „Jedes Mal fragen“ dann bis 1080p. Eine geänderte WLAN-Einstellung gilt für neue Downloads.")
            }
            .themedRows()
            #endif

            Section {
                Toggle("Andere Geräte dürfen steuern", isOn: $settings.values.allowsControl)
                    .onChange(of: settings.values.allowsControl) { app.openConnection() }
            } header: {
                ListNote("Verbinden")
            } footer: {
                ListNote("""
                Dann kannst du von deinem anderen Handy, Fernseher oder PC aus hier etwas abspielen, pausieren und umschalten. \
                Das geht nur mit demselben Benutzer am selben Server und solange die App offen ist.
                """)
            }
            .themedRows()

            Section {
                NavigationLink { TrackersView() } label: {
                    Label("Tracker", systemImage: "list.bullet.clipboard.fill").font(.headline)
                }
            } footer: {
                ListNote("Bei Trakt, Simkl, WeTrakr, AniList und MyAnimeList anmelden. Omniphile läuft über Trakt.")
            }
            .themedRows()

            Section {
                NavigationLink { WishConnectView() } label: {
                    HStack {
                        Label("Seerr, Radarr und Sonarr", systemImage: "plus.circle.fill").font(.headline)
                        Spacer()
                        if app.wishes.isConnected { Image(systemName: "checkmark.circle.fill").accessibilityLabel("Verbunden") }
                    }
                }
            } footer: {
                ListNote("Filme und Serien wünschen, die auf deinem Server noch fehlen. Die Wünsche findest du unter „Erkunden“.")
            }
            .themedRows()

            Section {
                Toggle("Erweiterte Suche & Entdecken", isOn: Binding { app.catalog.isOn } set: { app.catalog.set($0) })
                if app.catalog.isOn {
                    NavigationLink { CatalogConnectView() } label: {
                        LabeledContent("Servererweiterung", value: app.catalog.isReachable == true ? "Verbunden" : app.catalog.isReachable == false ? "Nicht erreichbar" : "Wird geprüft …")
                    }
                }
            } header: {
                ListNote("Jellyfin")
            } footer: {
                ListNote("""
                Zeigt auch Filme, Serien und Anime außerhalb deiner Jellyfin-Bibliothek an. Beim Abspielen wird automatisch eine passende Quelle gesucht. \
                Dafür muss auf deinem Server die Erweiterung „Pluuu Entdecken“ laufen.
                """)
            }
            .themedRows()

            Section {
                NavigationLink { AddonsView() } label: {
                    LabeledContent { Text(app.addons.names).lineLimit(1) } label: { Label("Add-ons und Plugins", systemImage: "puzzlepiece.extension.fill").font(.headline) }
                }
            } header: {
                ListNote("Erweiterungen")
            } footer: {
                ListNote("Add-ons im Format von Stremio bringen eigene Listen, Beschreibungen, Quellen und Untertitel mit. Plugins im Format von Nuvio suchen nur nach Quellen.")
            }
            .themedRows()

            Section {
                NavigationLink { SongSettingsView() } label: {
                    Label("Liederkennung", systemImage: "music.note").font(.headline)
                }
            } footer: {
                ListNote("Welches Lied läuft gerade im Film? Die Note im Player sagt es dir.")
            }
            .themedRows()

            Section(title: "Konto") {
                LabeledContent("Server", value: app.serverName)
                LabeledContent("Benutzer", value: app.client?.credentials?.userName ?? "")
                Button("Konto wechseln oder hinzufügen") { app.changeAccount() }
                Button("Abmelden", role: .destructive) { asksSignOut = true }
            }
            .themedRows()

            Section {
                UpdateRows()
                NavigationLink("Open-Source-Lizenzen") { LicensesView() }
            } footer: {
                ListNote("Pluuu Player \(UpdateCenter.current)")
            }
            .themedRows()
        }
        .themedPage()
        .confirmationDialog("Von diesem Server abmelden?", isPresented: $asksSignOut, titleVisibility: .visible) {
            Button("Abmelden", role: .destructive) { app.signOut() }
        }
    }

    private func languagePicker(_ title: String, none: String, selection: Binding<String>) -> some View {
        Picker(title, selection: selection) {
            Text(none).tag("")
            ForEach(Self.languages, id: \.self) { code in
                Text(Locale.current.localizedString(forLanguageCode: code) ?? code).tag(code)
            }
        }
    }
}

/// Was die Liederkennung tut und der eigene Schlüssel dafür.
struct SongSettingsView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var songs = app.songs
        Form {
            Section(title: "So geht es") {
                Label("Drück im Player auf die Note, während Musik läuft. Die App zeigt dann Titel, Künstler und Album.", systemImage: "music.note")
                Label("Dafür geht ein kurzes Stück vom Ton des Films an Shazam oder AudD, sonst nichts. Das Mikrofon bleibt aus.", systemImage: "hand.raised.fill")
                Label("Shazam lässt Apple nur zu, wenn die App mit einem bezahlten Entwicklerkonto installiert ist. Sonst fragt sie AudD.", systemImage: "info.circle.fill")
            }
            .themedRows()
            Section {
                AppTextField("Leer: zehn Lieder am Tag", text: $songs.key, isSecret: true)
                    .textInputAutocapitalization(.never).autocorrectionDisabled()
                #if os(iOS)
                Link("Schlüssel bei AudD holen", destination: URL(string: "https://dashboard.audd.io/")!)
                #endif
            } header: {
                ListNote("Eigener Schlüssel für AudD")
            } footer: {
                ListNote("""
                Ohne Schlüssel sind zehn Erkennungen am Tag frei. Mit einem Konto bei AudD (dashboard.audd.io) gibt es 300 zum Testen \
                innerhalb von 14 Tagen, danach kostet der Dienst Geld. Der Schlüssel bleibt verschlüsselt auf diesem Gerät.
                """)
            }
            .themedRows()
        }
        .themedPage()
        .navigationTitle("Liederkennung")
    }
}

/// Hinweise zu den eingebundenen Bibliotheken. Vor einer Veröffentlichung gehören hier auch die
/// vollständigen Lizenztexte hinein, siehe README.
private struct LicensesView: View {
    private struct Component: Identifiable {
        let name: String
        let license: String
        let source: String
        var id: String { name }
    }

    private let components = [
        Component(
            name: "AetherEngine 7.87.0", license: "LGPL-3.0 mit App-Store-Ausnahme, © 2026 Vincent Herbst",
            source: "github.com/superuser404notfound/AetherEngine/tree/7.87.0"
        ),
        Component(
            name: "FFmpeg", license: "LGPL-2.1 oder neuer",
            source: "github.com/superuser404notfound/FFmpegBuild"
        ),
        Component(name: "dav1d", license: "BSD-2-Clause", source: "code.videolan.org/videolan/dav1d"),
        Component(name: "zimg", license: "WTFPL", source: "github.com/sekrit-twc/zimg"),
        Component(name: "libzvbi", license: "LGPL-2.0 oder neuer", source: "github.com/zapping-vbi/zvbi"),
        Component(name: "libdovi", license: "MIT, © quietvoid", source: "github.com/quietvoid/dovi_tool"),
        Component(
            name: "LibTrueHD", license: "MIT und Apache-2.0",
            source: "github.com/superuser404notfound/LibTrueHD"
        ),
        Component(name: "cheerio und crypto-js", license: "MIT, mit Teilen unter BSD-2-Clause, für Plugins", source: "github.com/cheeriojs/cheerio"),
        Component(name: "Anime4K", license: "MIT, © 2019–2021 bloc97", source: "github.com/bloc97/Anime4K"),
    ]

    var body: some View {
        List(components) { component in
            VStack(alignment: .leading, spacing: 4) {
                Text(component.name).font(.headline)
                Text(component.license)
                Text(component.source).font(.caption).foregroundStyle(.secondary)
            }
            .themedRows()
            #if os(tvOS)
            .focusable()
            #endif
        }
        .themedPage()
        .navigationTitle("Lizenzen")
    }
}
