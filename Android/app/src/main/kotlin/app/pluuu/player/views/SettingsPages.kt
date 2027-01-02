package app.pluuu.player.views

import android.content.ClipData
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.input.InputTransformation
import androidx.compose.foundation.text.input.maxLength
import androidx.compose.foundation.text.input.rememberTextFieldState
import androidx.compose.foundation.text.input.setTextAndPlaceCursorAtEnd
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.AudioLayout
import app.pluuu.kit.AudioShape
import app.pluuu.kit.DeviceCode
import app.pluuu.kit.Handover
import app.pluuu.kit.SignInPage
import app.pluuu.kit.SkipMode
import app.pluuu.kit.StreamQuality
import app.pluuu.kit.TrackerCatalog
import app.pluuu.kit.TrackerClient
import app.pluuu.kit.TrackerException
import app.pluuu.kit.TrackerFailure
import app.pluuu.kit.TrackerService
import app.pluuu.kit.TrackerToken
import app.pluuu.player.BuildConfig
import app.pluuu.player.core.BufferSize
import app.pluuu.player.core.ButtonSize
import app.pluuu.player.core.DownloadQuality
import app.pluuu.player.core.DtsOutput
import app.pluuu.player.core.Formats
import app.pluuu.player.core.PlayerLook
import app.pluuu.player.core.PlayerSettings
import app.pluuu.player.core.SourceChoice
import app.pluuu.player.core.StatsMode
import app.pluuu.player.design.AppStyle
import app.pluuu.player.design.AppTheme
import app.pluuu.player.design.AskDialog
import app.pluuu.player.design.BarStyle
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.ButtonLook
import app.pluuu.player.design.ButtonShape
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.ColorRow
import app.pluuu.player.design.Extra
import app.pluuu.player.design.EyeKind
import app.pluuu.player.design.Eyewear
import app.pluuu.player.design.Field
import app.pluuu.player.design.Flow
import app.pluuu.player.design.Headwear
import app.pluuu.player.design.Label
import app.pluuu.player.design.Level
import app.pluuu.player.design.LinkRow
import app.pluuu.player.design.Liveliness
import app.pluuu.player.design.LocalFocusMemory
import app.pluuu.player.design.LocalInk
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.Mascot
import app.pluuu.player.design.MascotLook
import app.pluuu.player.design.MessageRow
import app.pluuu.player.design.Motion
import app.pluuu.player.design.Pattern
import app.pluuu.player.design.PickerRow
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.QrCode
import app.pluuu.player.design.Reaction
import app.pluuu.player.design.Section
import app.pluuu.player.design.SectionTitle
import app.pluuu.player.design.Skin
import app.pluuu.player.design.SliderRow
import app.pluuu.player.design.Sticker
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.Temper
import app.pluuu.player.design.TextRow
import app.pluuu.player.design.ThemeColors
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ThemedPanel
import app.pluuu.player.design.ToggleRow
import app.pluuu.player.design.ValueRow
import app.pluuu.player.design.Words
import app.pluuu.player.design.costumeStyles
import app.pluuu.player.design.orderedStyles
import app.pluuu.player.design.presets
import app.pluuu.player.design.rememberMascotCue
import app.pluuu.player.design.rounded
import app.pluuu.player.design.spec
import app.pluuu.player.design.themedFrame
import app.pluuu.player.player.SeekTrack
import app.pluuu.player.player.TransportButtons
import java.io.IOException
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

sealed interface SettingsPage {
    val title: String

    data object Design : SettingsPage { override val title = "Aussehen" }
    data object Figure : SettingsPage { override val title = "Deine Figur" }
    data object Player : SettingsPage { override val title = "Player gestalten" }
    data object Trackers : SettingsPage { override val title = "Tracker" }
    data class Tracker(val service: TrackerService) : SettingsPage { override val title get() = service.name }
    data object Omniphile : SettingsPage { override val title = "Omniphile" }
    data object Wishes : SettingsPage { override val title = "Seerr, Radarr und Sonarr" }
    data object Catalog : SettingsPage { override val title = "Servererweiterung" }
    data object Addons : SettingsPage { override val title = "Add-ons und Plugins" }
    data class Addon(val url: String) : SettingsPage { override val title get() = "Add-on" }
    data class Plugins(val url: String) : SettingsPage { override val title get() = "Plugins" }
    data object Songs : SettingsPage { override val title = "Liederkennung" }
    data object Licenses : SettingsPage { override val title = "Lizenzen" }
}

private val languages = listOf("", "de", "en", "fr", "es", "it", "ja", "ko", "tr", "pl", "ru")

@Composable
internal fun FormPage(content: @Composable () -> Unit) = Column(
    Modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()).padding(metrics.edge, 4.dp, metrics.edge, 40.dp).widthIn(max = 760.dp), Arrangement.spacedBy(24.dp),
) { content() }

@Composable
fun SettingsContent(page: SettingsPage) = when (page) {
    SettingsPage.Design -> DesignPage()
    SettingsPage.Figure -> FigurePage()
    SettingsPage.Player -> PlayerDesignPage()
    SettingsPage.Trackers -> TrackersPage()
    is SettingsPage.Tracker -> TrackerPage(page.service)
    SettingsPage.Omniphile -> OmniphilePage()
    SettingsPage.Wishes -> WishConnectPage()
    SettingsPage.Catalog -> CatalogConnectPage()
    SettingsPage.Addons -> AddonsPage()
    is SettingsPage.Addon -> AddonPage(page.url)
    is SettingsPage.Plugins -> PluginsPage(page.url)
    SettingsPage.Songs -> SongPage()
    SettingsPage.Licenses -> LicensesPage()
}

@Composable
fun SettingsRoot() {
    val (app, open) = LocalApp.current to LocalOpen.current
    val settings = app.settings
    var asksSignOut by remember { mutableStateOf(false) }
    fun change(change: (PlayerSettings) -> PlayerSettings) {
        app.settings = change(app.settings)
    }
    fun language(code: String, none: String) = if (code.isEmpty()) none else Formats.language(code) ?: code
    FormPage {
        Section(null, "Stil, Farben und Knöpfe für die App und den Player selbst gestalten und die Figur anziehen.") {
            LinkRow(Symbols.Palette, "Aussehen") { open(Route.Settings(SettingsPage.Design)) }
            LinkRow(Symbols.Sparkles, "Deine Figur") { open(Route.Settings(SettingsPage.Figure)) }
            LinkRow(Symbols.PlayBox, "Player gestalten") { open(Route.Settings(SettingsPage.Player)) }
        }
        Section("Vor dem Abspielen", "Fragt nach, welche Fassung eines Films laufen soll, zum Beispiel 4K oder 1080p.") {
            PickerRow("Quelle wählen", SourceChoice.entries, settings.sourceChoice, { it.title }) { value -> change { it.copy(sourceChoice = value) } }
        }
        Section(
            "Qualität und Puffer",
            "Beim Original kommt der Film unverändert an. Sonst rechnet dein Server ihn vorher kleiner, das spart Daten und hilft bei langsamem Internet. " +
                "Ein großer Puffer überbrückt Aussetzer im Netz, der Film startet dann etwas später.",
        ) {
            PickerRow("Qualität beim Schauen", StreamQuality.entries, settings.quality, { it.title }) { value -> change { it.copy(quality = value) } }
            // Ein Fernseher hängt nie am Mobilfunk.
            if (!LocalIsTv.current) PickerRow("Unterwegs, im Mobilfunk", listOf<StreamQuality?>(null) + StreamQuality.entries, settings.mobileQuality, { it?.title ?: "Wie zu Hause" }) { value -> change { it.copy(mobileQuality = value) } }
            PickerRow("Puffer", BufferSize.entries, settings.buffer, { it.title }) { value -> change { it.copy(buffer = value) } }
        }
        Section(
            "Bild und Ton",
            "Dolby und DTS gehen unverändert an Fernseher oder Receiver, wenn das Gerät sie annimmt. Hörst du nichts, schalte das Durchreichen aus. Dann rechnet die App den Ton selbst um. " +
                "Versteht dein Fernseher nur kein DTS, wandle es um: PCM rechnet das Gerät selbst, Dolby Digital dein Server.",
        ) {
            ToggleRow("Ton durchreichen", settings.passesAudioThrough) { value -> change { it.copy(passesAudioThrough = value) } }
            PickerRow("DTS umwandeln in", DtsOutput.entries, settings.dts, { it.title }) { value -> change { it.copy(dts = value) } }
            if (app.codecs.isTv) ToggleRow("Bildrate an den Film anpassen", settings.matchesFrameRate) { value -> change { it.copy(matchesFrameRate = value) } }
            PickerRow("Sprache", languages, settings.audioLanguage, { language(it, "Standard der Datei") }) { value -> change { it.copy(audioLanguage = value) } }
        }
        Section(
            "Hochskalieren",
            "Rechnet Filme und Serien bis 1080p schärfer auf die Größe des Bildschirms hoch. HDR bleibt unverändert. Kommt das Gerät nicht hinterher, schaltet es sich von selbst aus. " +
                "Eine NVIDIA SHIELD kann das mit ihrer KI noch besser: Dort unter „Einstellungen“, „Geräteeinstellungen“ das „AI-Upscaling“ einschalten und es hier auslassen.",
        ) {
            ToggleRow("Bild schärfer hochrechnen", settings.sharpens) { value -> change { it.copy(sharpens = value) } }
        }
        Section(
            "Lautsprecher und Klang",
            "Bei „Automatisch“ geht der Ton so hinaus, wie er ist. Alles andere rechnet die App um, zum Beispiel TrueHD und DTS in 5.1 oder Stereo. „Dolby Atmos“ lässt Atmos durch und wandelt nur DTS um. " +
                "Stereo auf alle Lautsprecher zu verteilen lohnt sich nur mit einer Anlage am HDMI-Anschluss.",
        ) {
            fun shape(change: (AudioShape) -> AudioShape) = change { it.copy(shape = change(it.shape)) }
            PickerRow("Lautsprecher", AudioLayout.entries, settings.shape.layout, { it.title }) { value -> shape { it.copy(layout = value) } }
            ToggleRow("Stereo auf alle Lautsprecher verteilen", settings.shape.upmixes) { value -> shape { it.copy(upmixes = value) } }
            PickerRow("Stimmen lauter", listOf(0, 3, 6, 9), settings.shape.dialogDecibels, { if (it == 0) "Aus" else "+$it dB" }) { value -> shape { it.copy(dialogDecibels = value) } }
            ToggleRow("Nachtmodus", settings.shape.isNight) { value -> shape { it.copy(isNight = value) } }
        }
        Section("Überspringen", "Wo Intro und Abspann liegen, weiß dein Server, wenn dort ein Plugin wie „Intro Skipper“ läuft. Sonst helfen die Namen der Kapitel, falls die Datei welche hat.") {
            PickerRow("Intro und Rückblick", SkipMode.entries, settings.intro, { it.title }) { value -> change { it.copy(intro = value) } }
            PickerRow("Abspann", SkipMode.entries, settings.outro, { it.title }) { value -> change { it.copy(outro = value) } }
        }
        Section(null, "Zeigt über dem Film Auflösung, HDR, Tonformat, Datenrate und Puffer. Im Player schaltet der Info-Knopf sie um.") {
            PickerRow("Anzeige über dem Film", StatsMode.entries, settings.stats, { it.title }) { value -> change { it.copy(stats = value) } }
        }
        if (canChooseKeyboard()) Section(null, "Die Tastatur der App liegt unten und lässt die Treffer darüber frei.") {
            PickerRow("Tastatur", listOf(false, true), settings.ownKeyboard ?: (settings.usesOwnKeyboard || LocalIsTv.current), { if (it) "Von Pluuu Player" else "Vom Gerät" }) { value -> change { it.copy(ownKeyboard = value) } }
        }
        Section("Untertitel und Wiedergabe") {
            PickerRow("Untertitel", languages, settings.subtitleLanguage, { language(it, "Aus") }) { value -> change { it.copy(subtitleLanguage = value) } }
            ToggleRow("Nächste Folge automatisch abspielen", settings.playsNextEpisode) { value -> change { it.copy(playsNextEpisode = value) } }
            PickerRow("„Schaust du noch?“ fragen", PlayerSettings.askSteps, settings.asksAfter, PlayerSettings::askTitle) { value -> change { it.copy(asksAfter = value) } }
            PickerRow("Nach einer Pause zurückspringen", PlayerSettings.rewindSteps, settings.rewindsAfterPause, PlayerSettings::rewindTitle) { value -> change { it.copy(rewindsAfterPause = value) } }
        }
        Section("Downloads", "Ganze Staffeln lädt die App ohne Nachfrage, bei „Jedes Mal fragen“ dann bis 1080p.") {
            PickerRow("Qualität", DownloadQuality.entries, settings.downloadQuality, { it.title }) { value -> change { it.copy(downloadQuality = value) } }
            ToggleRow("Nur im WLAN laden", settings.downloadsOnlyOnWifi) { value -> change { it.copy(downloadsOnlyOnWifi = value) } }
        }
        Section(
            "Jellyfin",
            "Zeigt auch Filme, Serien und Anime außerhalb deiner Jellyfin-Bibliothek an. Beim Abspielen wird automatisch eine passende Quelle gesucht. Dafür muss auf deinem Server die Erweiterung „Pluuu Entdecken“ laufen.",
        ) {
            ToggleRow("Erweiterte Suche & Entdecken", app.catalog.isOn) { app.catalog.set(it) }
            if (app.catalog.isOn) LinkRow(
                Symbols.Server, "Servererweiterung", note = when (app.catalog.isReachable) {
                    true -> "Verbunden"
                    false -> app.catalog.failure
                    null -> "Wird geprüft …"
                }, isChecked = app.catalog.isReachable == true,
            ) { open(Route.Settings(SettingsPage.Catalog)) }
        }
        Section("Erweiterungen", "Add-ons im Format von Stremio bringen eigene Listen, Beschreibungen, Quellen und Untertitel mit. Plugins im Format von Nuvio suchen nur nach Quellen.") {
            val names = app.addons.installed.map { it.manifest.name } + app.addons.repos.map { it.name }
            LinkRow(Symbols.Layers, "Add-ons und Plugins", note = names.joinToString(", ").ifEmpty { "Noch nichts eingetragen" }) { open(Route.Settings(SettingsPage.Addons)) }
        }
        Section("Liederkennung") { LinkRow(Symbols.Music, "Welches Lied läuft?") { open(Route.Settings(SettingsPage.Songs)) } }
        Section("Verbinden", "Steuern können dich nur Geräte, die am selben Server mit deinem Benutzer angemeldet sind.") {
            ToggleRow("Andere Geräte dürfen diese App steuern", settings.allowsControl) { value ->
                change { it.copy(allowsControl = value) }
                app.connect.reopen()
            }
        }
        Section(null, "Bei Trakt, Simkl, WeTrakr und AniList anmelden. Omniphile läuft über Trakt.") {
            LinkRow(Symbols.Clipboard, "Tracker") { open(Route.Settings(SettingsPage.Trackers)) }
            LinkRow(Symbols.Plus, "Seerr, Radarr und Sonarr", note = "Filme und Serien wünschen", isChecked = app.wishes.isConnected) { open(Route.Settings(SettingsPage.Wishes)) }
        }
        Section("Konto") {
            ValueRow("Server", app.serverName)
            ValueRow("Benutzer", app.client?.credentials?.userName.orEmpty())
            LinkRow(Symbols.People, "Konto wechseln oder hinzufügen", note = "Dieses bleibt gemerkt", onClick = app::changeAccount)
            LinkRow(Symbols.Logout, "Abmelden", isDestructive = true) { asksSignOut = true }
        }
        Section(null, "Pluuu Player ${BuildConfig.VERSION_NAME} für Android") {
            val (release, progress) = app.updates.release to app.updates.progress
            if (progress != null) MessageRow(Symbols.Download, "Neue Version wird geladen … ${(progress * 100).toInt()} %")
            else if (release != null) LinkRow(Symbols.Download, "Auf Version ${release.version} aktualisieren", note = app.updates.message) { app.updates.install() }
            else LinkRow(Symbols.Download, "Nach neuer Version suchen", note = app.updates.message) { app.updates.look(isAsked = true) }
            LinkRow(Symbols.Info, "Open-Source-Lizenzen") { open(Route.Settings(SettingsPage.Licenses)) } }
    }
    if (asksSignOut) AskDialog("Von diesem Server abmelden?", "Geladene Filme bleiben auf dem Gerät.", "Abmelden", { asksSignOut = false }, app::signOut)
}

/** Am Fernseher und auf dem Handy. Auf einem Tablet ist die Tastatur des Geräts groß genug. */
@Composable
internal fun canChooseKeyboard() = LocalIsTv.current || LocalConfiguration.current.smallestScreenWidthDp < 600

/** Was die Liederkennung tut und der eigene Schlüssel dafür. */
@Composable
private fun SongPage() {
    val app = LocalApp.current
    val context = LocalContext.current
    val key = rememberTextFieldState(app.songs.key)
    LaunchedEffect(Unit) { snapshotFlow { key.text.toString() }.collect { app.songs.key = it } }
    FormPage {
        Section("So geht es") {
            MessageRow(Symbols.Music, "Drück im Player auf die Note, während Musik läuft. Die App zeigt dann Titel, Künstler und Album.")
            MessageRow(Symbols.Info, "Dafür gehen die letzten zehn Sekunden Ton an den Dienst AudD, sonst nichts. Ohne Knopfdruck verlässt kein Ton dein Gerät.")
            MessageRow(Symbols.Warning, "Shazam selbst lässt andere Apps auf Android nur mit einem bezahlten Entwicklerkonto bei Apple zu. AudD erkennt Lieder auf dieselbe Weise.")
        }
        Section(
            "Eigener Schlüssel",
            "Ohne Schlüssel sind zehn Erkennungen am Tag frei. Mit einem Konto bei AudD gibt es 300 zum Testen innerhalb von 14 Tagen, danach kostet der Dienst Geld. Der Schlüssel bleibt verschlüsselt auf diesem Gerät.",
        ) {
            Box(Modifier.padding(12.dp, 8.dp)) { Field(key, "Schlüssel von AudD", Modifier.fillMaxWidth(), isSecret = true) }
            if (!LocalIsTv.current) LinkRow(Symbols.OpenOutside, "Schlüssel bei AudD holen") { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://dashboard.audd.io/"))) } }
        }
    }
}

// Aussehen

/** Hier gestaltet man die App selbst: Farben, Knöpfe und Hintergrund. Alles wirkt sofort. */
@Composable
private fun DesignPage() {
    val app = LocalApp.current
    val theme = app.theme
    fun change(change: (AppTheme) -> AppTheme) {
        app.theme = change(app.theme)
    }
    FormPage {
        Column(verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.weight(1f)) { SectionTitle("So sieht es aus") }
                Mascot(76.dp)
            }
            Flow(12.dp) {
                ThemedButton("Abspielen", {}, isProminent = true, symbol = Symbols.Play)
                ThemedButton("Von vorn", {})
            }
            Flow(8.dp) { listOf("2025", "4K", "Dolby Vision").forEach { Sticker(it) } }
            ThemedPanel(Modifier.fillMaxWidth()) { Words("Texte stehen in Kästen wie diesem.") }
        }
        Section("Stil", "Ein neuer Stil bringt passende Farben und Knöpfe mit. Danach kannst du alles einzeln ändern.") {
            StylePicker(theme.style, false) { style ->
                if (style == null) return@StylePicker
                change { it.switchedTo(style) }
                // Folgt der Player der App, bekommt er auch ihre Zeitleiste.
                if (app.playerLook.style == null) app.playerLook = app.playerLook.withStyle(null, style)
            }
        }
        Section("Farbthema") {
            LazyRow(contentPadding = PaddingValues(16.dp, 10.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                items(presets, { it.name }) { preset ->
                    Tile(preset.name, preset.colors == theme.colors, { change { it.copy(colors = preset.colors) } }) {
                        Box(Modifier.size(94.dp, 58.dp).themedFrame(12f).background(preset.colors.background.color), Alignment.Center) {
                            listOf(preset.colors.surface, preset.colors.accent, preset.colors.highlight).forEachIndexed { index, color ->
                                Box(Modifier.offset(((index - 1) * 19).dp).size(26.dp).background(color.color, Capsule).border(2.dp, Color.Black, Capsule))
                            }
                        }
                    }
                }
            }
        }
        Section("Eigene Farben") {
            fun set(change: (ThemeColors) -> ThemeColors) = change { it.copy(colors = change(it.colors)) }
            ColorRow("Hintergrund", theme.colors.background) { value -> set { it.copy(background = value) } }
            ColorRow("Kästen", theme.colors.surface) { value -> set { it.copy(surface = value) } }
            ColorRow("Knöpfe", theme.colors.accent) { value -> set { it.copy(accent = value) } }
            ColorRow("Aufkleber", theme.colors.highlight) { value -> set { it.copy(highlight = value) } }
        }
        Section("Knöpfe") {
            PickerRow("Form", ButtonShape.entries, theme.buttonShape, { it.title }) { value -> change { it.copy(buttonShape = value) } }
            PickerRow("Stil", ButtonLook.entries, theme.buttonLook, { it.title }) { value -> change { it.copy(buttonLook = value) } }
        }
        Section("Animationen", "Wie Seiten, Kacheln und Knöpfe auftreten.") {
            PickerRow("Animationen in der App", Liveliness.entries, theme.liveliness, { it.title }) { value -> change { it.copy(liveliness = value) } }
        }
        Section("Animierter Hintergrund", "Im Stromsparmodus steht er still. Ruckelt ein älterer Fernseher-Stick, stell ihn hier aus.") {
            PickerRow("Bewegung", Motion.entries, theme.motion, { it.title }) { value -> change { it.copy(motion = value) } }
            if (theme.motion != Motion.Off) {
                PickerRow("Tempo", Level.entries, theme.motionSpeed, { it.speedTitle }) { value -> change { it.copy(motionSpeed = value) } }
                PickerRow("Menge", Level.entries, theme.motionAmount, { it.amountTitle }) { value -> change { it.copy(motionAmount = value) } }
            }
        }
        Section("Zeichenstil") {
            PickerRow("Muster", Pattern.entries, theme.pattern, { it.title }) { value -> change { it.copy(pattern = value) } }
            ToggleRow("Dicke Konturen", theme.hasThickOutlines) { value -> change { it.copy(hasThickOutlines = value) } }
        }
        Section { LinkRow(Symbols.Retry, "Alles zurücksetzen", isDestructive = true) { change { AppTheme.standard(it.style) } } }
    }
}

/** Kachel mit Beschriftung und einem Haken, wenn sie gewählt ist. */
@Composable
private fun Tile(name: String, isSelected: Boolean, onClick: () -> Unit, picture: @Composable () -> Unit) = Pressable(onClick, label = name, shape = rounded(14f), focusScale = 1.05f) {
    Column(Modifier.padding(2.dp), Arrangement.spacedBy(8.dp), Alignment.CenterHorizontally) {
        picture()
        Label(if (isSelected) Symbols.CheckCircle else Symbols.Circle, name, 12.5.sp)
    }
}

/** Auswahl der Stile als Kacheln, jede in ihrem eigenen Aussehen. */
@Composable
private fun StylePicker(selection: AppStyle?, includesAppStyle: Boolean, onChoose: (AppStyle?) -> Unit) {
    val current = LocalApp.current.theme
    val choices: List<AppStyle?> = (if (includesAppStyle) listOf<AppStyle?>(null) else emptyList()) + orderedStyles
    LazyRow(contentPadding = PaddingValues(16.dp, 12.dp), horizontalArrangement = Arrangement.spacedBy(16.dp)) {
        items(choices) { style ->
            val theme = style?.let(AppTheme::standard) ?: current
            Tile(style?.spec?.title ?: "Wie die App", style == selection, { onChoose(style) }) {
                CompositionLocalProvider(LocalTheme provides theme) {
                    Box(Modifier.size(100.dp, 80.dp).themedFrame(12f).background(theme.colors.surface.color), Alignment.Center) { Mascot(60.dp, look = MascotLook(), isAlive = false) }
                }
            }
        }
    }
}

// Figur

/** Hier zieht man die Figur an, färbt sie um und legt fest, wie sie sich verhält. */
@Composable
private fun FigurePage() {
    val app = LocalApp.current
    val look = app.mascot
    val cue = rememberMascotCue()
    fun change(reaction: Reaction? = null, change: (MascotLook) -> MascotLook) {
        app.mascot = change(app.mascot)
        reaction?.let(cue::play)
    }
    FormPage {
        ThemedPanel(Modifier.fillMaxWidth()) {
            Column(Modifier.fillMaxWidth(), Arrangement.spacedBy(16.dp), Alignment.CenterHorizontally) {
                Mascot(if (LocalIsTv.current) 150.dp else 170.dp, Modifier.padding(top = 26.dp), cue = cue)
                Flow {
                    ThemedButton("Überrasch mich!", { change(Reaction.Party) { it.shuffled() } }, isProminent = true, symbol = Symbols.Wand)
                    ThemedButton("Hüpfen", { cue.play(Reaction.Hop) })
                    ThemedButton("Drehen", { cue.play(Reaction.Spin) })
                    ThemedButton("Herzen", { cue.play(Reaction.Love) })
                    ThemedButton("Party", { cue.play(Reaction.Party) })
                }
            }
        }
        val name = rememberTextFieldState(look.name)
        LaunchedEffect(name) { snapshotFlow { name.text.toString() }.collect { value -> if (value != app.mascot.name) change { it.copy(name = value) } } }
        Section("Name") { Box(Modifier.padding(12.dp, 6.dp)) { Field(name, "Name der Figur", Modifier.fillMaxWidth(), limit = InputTransformation.maxLength(16)) } }
        Section("Kostüm", "„Passend zum Stil“ zieht die Figur um, sobald du der App einen anderen Stil gibst.") {
            Parts("Passend zum Stil", costumeStyles, look.costume, { it.spec.title }, { known, value -> known.copy(costume = value) }) { change(Reaction.Nod, it) }
        }
        Section("Kopf") { Parts("Vom Kostüm", Headwear.entries, look.head, { it.title }, { known, value -> known.copy(head = value) }) { change(Reaction.Nod, it) } }
        Section("Brille") { Parts("Vom Kostüm", Eyewear.entries, look.glasses, { it.title }, { known, value -> known.copy(glasses = value) }) { change(Reaction.Nod, it) } }
        Section("Dazu") { Parts("Vom Kostüm", Extra.entries, look.extra, { it.title }, { known, value -> known.copy(extra = value) }) { change(Reaction.Nod, it) } }
        Section("Augen") { Parts("Vom Kostüm", EyeKind.entries, look.eyes, { it.title }, { known, value -> known.copy(eyes = value) }) { change(Reaction.Nod, it) } }
        Section("Muster") { Parts("Vom Kostüm", Skin.entries, look.skin, { it.title }, { known, value -> known.copy(skin = value) }) { change(Reaction.Nod, it) } }
        Section("Farben") {
            ToggleRow("Eigene Farben", look.usesOwnColors) { value -> change { it.copy(usesOwnColors = value) } }
            if (look.usesOwnColors) {
                ColorRow("Körper", look.body) { value -> change { it.copy(body = value) } }
                ColorRow("Blatt", look.leaf) { value -> change { it.copy(leaf = value) } }
                ColorRow("Schnabel", look.beak) { value -> change { it.copy(beak = value) } }
            }
        }
        Section("Verhalten", "Passiert lange nichts, schläft die Figur ein.") {
            PickerRow("Bewegung", Temper.entries, look.temper, { it.title }) { value -> change { it.copy(temper = value) } }
            PickerRow("Tempo", Level.entries, look.speed, { it.speedTitle }) { value -> change { it.copy(speed = value) } }
            ToggleRow("Sprechblasen", look.talks) { value -> change { it.copy(talks = value) } }
        }
        Section {
            LinkRow(Symbols.Retry, "Alles zurücksetzen", isDestructive = true) {
                name.setTextAndPlaceCursorAtEnd(MascotLook().name)
                change(Reaction.Spin) { MascotLook() }
            }
        }
    }
}

/** Auswahl als Reihe kleiner Figuren. Jede zeigt, wie die eigene damit aussähe. */
@Composable
private fun <T> Parts(automatic: String, choices: List<T>, selected: T?, title: (T) -> String, with: (MascotLook, T?) -> MascotLook, onChange: ((MascotLook) -> MascotLook) -> Unit) {
    val (look, theme) = LocalApp.current.mascot to LocalTheme.current
    LazyRow(contentPadding = PaddingValues(16.dp, 12.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
        items(listOf<T?>(null) + choices) { choice ->
            Tile(choice?.let(title) ?: automatic, choice == selected, { onChange { with(it, choice) } }) {
                Box(Modifier.size(98.dp, 86.dp).themedFrame(12f).background(theme.colors.background.color), Alignment.Center) { Mascot(66.dp, look = with(look, choice), isAlive = false) }
            }
        }
    }
}

// Player

@Composable
private fun PlayerDesignPage() {
    val app = LocalApp.current
    val look = app.playerLook
    fun change(change: (PlayerLook) -> PlayerLook) {
        app.playerLook = change(app.playerLook)
    }
    FormPage {
        CompositionLocalProvider(LocalTheme provides look.theme(app.theme), LocalInk provides if (look.usesOwnColors) look.controls.color else Color.White) {
            Box(
                Modifier.fillMaxWidth().height(230.dp).background(Brush.verticalGradient(listOf(Color(0xFF008080), Color(0xFF4B0082), Color.Black)), rounded(18f)).background(Color.Black.copy(alpha = look.dimming), rounded(18f))
                    .padding(16.dp),
            ) {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Words("Nordlicht", size = 17.sp, weight = FontWeight.ExtraBold)
                    if (look.showsFormats) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) { listOf("Dolby Vision", "Dolby Atmos").forEach { Sticker(it) } }
                }
                TransportButtons(look.copy(buttonSize = ButtonSize.Small), isPlaying = true, isBusy = false, modifier = Modifier.align(Alignment.Center))
                Column(Modifier.align(Alignment.BottomCenter), Arrangement.spacedBy(4.dp), Alignment.CenterHorizontally) {
                    Words(
                        "So sehen Untertitel aus.", Modifier.background(if (look.hasSubtitleBox) Color.Black.copy(alpha = 0.65f) else Color.Transparent, rounded(5f)).padding(8.dp, 2.dp),
                        (16 * look.subtitleSize).sp, FontWeight.Bold, look.subtitleColor.color,
                    )
                    SeekTrack(look.bar, 0.36f, Modifier.fillMaxWidth().height(28.dp), 0.6f)
                }
            }
        }
        Section("Stil") { StylePicker(look.style, true) { style -> change { it.withStyle(style, app.theme.style) } } }
        Section("Bedienung") {
            PickerRow("Knopfgröße", ButtonSize.entries, look.buttonSize, { it.title }) { value -> change { it.copy(buttonSize = value) } }
            PickerRow("Zeitleiste", BarStyle.entries, look.bar, { it.title }) { value -> change { it.copy(bar = value) } }
            PickerRow("Sprungweite", PlayerLook.SKIP_CHOICES, look.skipSeconds, { "$it Sekunden" }) { value -> change { it.copy(skipSeconds = value) } }
            ToggleRow("Bild- und Tonformat anzeigen", look.showsFormats) { value -> change { it.copy(showsFormats = value) } }
        }
        Section("Farben") {
            ToggleRow("Eigene Farben", look.usesOwnColors) { value -> change { it.copy(usesOwnColors = value) } }
            if (look.usesOwnColors) {
                ColorRow("Play-Knopf und Leiste", look.accent) { value -> change { it.copy(accent = value) } }
                ColorRow("Symbole und Schrift", look.controls) { value -> change { it.copy(controls = value) } }
            }
            SliderRow("Abdunkeln", look.dimming, 0f..0.8f) { value -> change { it.copy(dimming = value) } }
        }
        Section("Untertitel") {
            SliderRow("Größe", look.subtitleSize, 0.6f..1.8f) { value -> change { it.copy(subtitleSize = value) } }
            ColorRow("Farbe", look.subtitleColor) { value -> change { it.copy(subtitleColor = value) } }
            ToggleRow("Dunkler Kasten", look.hasSubtitleBox) { value -> change { it.copy(hasSubtitleBox = value) } }
        }
        Section { LinkRow(Symbols.Retry, "Alles zurücksetzen", isDestructive = true) { change { PlayerLook() } } }
    }
}

// Tracker

@Composable
private fun TrackersPage() {
    val (app, open) = LocalApp.current to LocalOpen.current
    FormPage {
        Section(null, "Was du hier schaust, landet automatisch in deinem Verlauf. Als gesehen zählt es ab 80 %.") {
            for (service in TrackerService.entries) LinkRow(
                null, service.name, isChecked = app.trackers.isConnected(service),
                note = app.trackers.messages[service] ?: if (!app.trackers.isAvailable(service)) "Noch nicht freigeschaltet" else if (service.tracksOnlyAnime) "Nur Anime" else "Filme, Serien und Anime",
            ) { open(Route.Settings(SettingsPage.Tracker(service))) }
            LinkRow(null, "Omniphile", isChecked = app.trackers.isConnected(TrackerService.Trakt), note = "Über Trakt") { open(Route.Settings(SettingsPage.Omniphile)) }
        }
    }
}

/** Omniphile nimmt nichts direkt von anderen Apps an. Der Weg dorthin führt über Trakt, das sich mit Omniphile in beide Richtungen abgleicht. */
@Composable
private fun OmniphilePage() {
    val (app, open) = LocalApp.current to LocalOpen.current
    val context = LocalContext.current
    val isTv = LocalIsTv.current
    FormPage {
        Section(null, "Ein kostenloses Trakt-Konto lässt seit Juli 2026 wohl nur eine verbundene App zu. Für Pluuu Player und Omniphile zugleich brauchst du dann Trakt VIP.") {
            TextRow("Omniphile hat keine eigene Schnittstelle für andere Apps, gleicht sich aber kostenlos mit Trakt ab. So kommt alles, was du hier schaust, auch dort an.")
            if (app.trackers.isConnected(TrackerService.Trakt)) MessageRow(Symbols.CheckCircle, "1. Trakt ist hier angemeldet")
            else LinkRow(Symbols.PersonCheck, "1. Bei Trakt anmelden") { open(Route.Settings(SettingsPage.Tracker(TrackerService.Trakt))) }
            TextRow("2. Verbinde dann in der App Omniphile in den Einstellungen dasselbe Trakt-Konto.")
            TextRow("Deine Liste „For Later“ aus Omniphile ist die Merkliste von Trakt. Du findest sie hier unter „Erkunden“.")
            if (!isTv) LinkRow(Symbols.OpenOutside, "Omniphile ansehen") { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://www.omniphile.app/"))) } }
        }
    }
}

/** Anmelden bei einem Dienst: Die Seite des Dienstes öffnet sich im Browser, die App wartet auf die Bestätigung. */
@Composable
private fun TrackerPage(service: TrackerService) {
    val app = LocalApp.current
    val context = LocalContext.current
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val isTv = LocalIsTv.current
    var code by remember { mutableStateOf<DeviceCode?>(null) }
    // Am Fernseher für Dienste ohne Code: Das Handy meldet sich an und schickt es her.
    var handover by remember { mutableStateOf<Handover?>(null) }
    var page by remember { mutableStateOf<SignInPage?>(null) }
    var job by remember { mutableStateOf<Job?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }
    var hasCopied by remember { mutableStateOf(false) }
    // Verschwindet der gedrückte Knopf, springt die Auswahl am Fernseher sonst ins Menü, und das verdeckt den QR-Code.
    val memory = LocalFocusMemory.current
    fun select(label: String) = memory?.run { wanted = "|$label" }
    val signInLabel = "Bei ${service.name} anmelden"
    fun launchPage(url: String) = runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }
    suspend fun copy(text: String) = runCatching { clipboard.setClipEntry(ClipEntry(ClipData.newPlainText("Code", text))) }

    // Diese Anmeldung endet nicht in der App, sondern mit einem Text zum Kopieren.
    val signIn = BuildConfig.ANILIST_PAGE_ID.takeIf { it.isNotEmpty() && service == TrackerService.AniList }?.let { "https://anilist.co/api/v2/oauth/authorize?client_id=$it&response_type=token" }

    /** Das Handy öffnet eine Seite dieses Fernsehers. Oder Pluuu Player auf dem Handy schickt die Anmeldung, siehe [app.pluuu.player.core.TrackerCenter.receive]. */
    suspend fun waitForPhone() {
        val shown = Handover(service, app.info.deviceId, app.info.device)
        val client = app.trackers.client(service)
        val (verifier, state) = TrackerClient.makeVerifier() to UUID.randomUUID().toString()
        val authorize = if (service.usesDeviceCode) null else client.authorizationUrl(verifier, state, TrackerService.PAGE)
        suspend fun connect(token: TrackerToken) = withContext(Dispatchers.Main) { app.trackers.connect(service, token) }
        val own = SignInPage(service.name, app.info.device, authorize, signIn, shown.link, scope, { text ->
            try {
                if (service == TrackerService.MyAnimeList) {
                    connect(client.tokenFromCallback("${TrackerService.PAGE}?$text", verifier, state, TrackerService.PAGE))
                    return@SignInPage null
                }
                val token = TrackerToken(text)
                if (!client.accepts(token)) "${service.name} nimmt diesen Text nicht an. Kopiere ihn noch einmal ganz." else null.also { connect(token) }
            } catch (_: IOException) {
                "Der Fernseher erreicht ${service.name} gerade nicht."
            } catch (error: TrackerException) {
                error.message
            }
        })
        own.start()
        page = own
        handover = shown
        app.trackers.handover = shown
        try {
            withTimeoutOrNull(900_000) { while (!app.trackers.isConnected(service)) delay(500) } ?: throw TrackerException(TrackerFailure.Expired)
        } finally {
            own.close()
            page = null
            app.trackers.handover = null
            handover = null
        }
    }

    suspend fun token(client: TrackerClient): TrackerToken {
        if (service.usesDeviceCode) {
            val found = client.requestDeviceCode()
            code = found
            // Am Fernseher gibt es meist keinen Browser. Dort bestätigt man am Handy.
            if (!isTv) {
                copy(found.userCode)
                launchPage(found.verificationUrl)
            }
            return client.waitForApproval(found)
        }
        return app.trackers.signInWithBrowser(service) { launchPage(it) }
    }
    fun signIn() {
        failure = null
        select("Abbrechen")
        job = scope.launch {
            try {
                if (isTv && !service.usesDeviceCode) waitForPhone() else app.trackers.connect(service, token(app.trackers.client(service)))
            } catch (_: CancellationException) {
            } catch (error: TrackerException) {
                failure = error.message
            } catch (_: IOException) {
                failure = "Keine Verbindung zum Dienst."
            }
            code = null
            job = null
            select(if (app.trackers.isConnected(service)) "Automatisch eintragen" else signInLabel)
        }
    }
    FormPage {
        Section(null, if (service.tracksOnlyAnime) "Gesehene Folgen von Anime werden automatisch in deiner Liste eingetragen." else "Filme und Folgen werden beim Schauen automatisch eingetragen. Mit „Weiterschauen“ stehen angefangene Titel auch dann auf der Startseite, wenn du sie woanders geschaut hast, und starten an der Stelle, die sich der Dienst gemerkt hat.") {
            when {
                app.trackers.isConnected(service) -> {
                    MessageRow(Symbols.CheckCircle, "Angemeldet")
                    ToggleRow("Automatisch eintragen", app.trackers.account(service).isEnabled) { app.trackers.setEnabled(service, it) }
                    if (TrackerCatalog.keepsPosition(service)) ToggleRow("Weiterschauen, wo ${service.name} aufgehört hat", app.trackers.account(service).resumes) { app.trackers.setResumes(service, it) }
                    app.trackers.messages[service]?.let { TextRow(it) }
                    LinkRow(Symbols.Logout, "Abmelden", isDestructive = true) {
                        app.trackers.disconnect(service)
                        select(signInLabel)
                    }
                }
                !app.trackers.isAvailable(service) -> TextRow("${service.name} ist in dieser Version noch nicht freigeschaltet.")
                job == null -> Box(Modifier.fillMaxWidth().padding(16.dp), Alignment.Center) { ThemedButton(signInLabel, ::signIn, isProminent = true, symbol = Symbols.PersonCheck) }
                isTv -> Row(Modifier.fillMaxWidth().padding(16.dp), Arrangement.spacedBy(26.dp), Alignment.CenterVertically) {
                    val (known, phone, own) = Triple(code, handover, page)
                    // Ohne Heimnetz bleibt der Weg über Pluuu Player auf dem Handy.
                    val address = remember(own) { own?.let { SignInPage.localAddress()?.let { host -> "$host:${own.port}" } } }
                    (known?.scanUrl ?: address?.let { "http://$it/?code=${own?.code}&los=1" } ?: phone?.link)?.let { QrCode(it, "QR-Code zum Anmelden bei ${service.name}") }
                    Column(Modifier.weight(1f), Arrangement.spacedBy(10.dp)) {
                        if (known != null) {
                            Words("Scanne den Code mit der Kamera deines Handys und bestätige dort die Anmeldung.", weight = FontWeight.ExtraBold)
                            Words("Oder öffne ${known.shortAddress} und gib ein:", size = 14.sp)
                            Words(known.userCode, size = 32.sp, weight = FontWeight.Black)
                        } else if (address != null) {
                            Words("Scanne den Code mit der Kamera deines Handys. Handy und Fernseher müssen im selben WLAN sein.", weight = FontWeight.ExtraBold)
                            Words("Oder öffne am Handy $address und gib ein:", size = 14.sp)
                            Words(own?.code.orEmpty(), size = 32.sp, weight = FontWeight.Black)
                        } else if (phone != null) {
                            Words("Scanne den Code mit der Kamera deines Handys.", weight = FontWeight.ExtraBold)
                            Words("Es öffnet sich Pluuu Player auf dem Handy. Dort meldest du dich bei ${service.name} an, und der Fernseher übernimmt es.", size = 14.sp)
                            Words("Pluuu Player muss auf dem Handy installiert und am selben Jellyfin-Server angemeldet sein.", size = 13.sp, opacity = 0.8f)
                            if (!app.settings.allowsControl) {
                                Words("Dafür müssen andere Geräte diesen Fernseher steuern dürfen.", size = 14.sp, weight = FontWeight.Bold)
                                ThemedButton("Erlauben", {
                                    app.settings = app.settings.copy(allowsControl = true)
                                    app.connect.reopen()
                                }, isProminent = true)
                            }
                        }
                        Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                            BusyRing(24.dp)
                            Words("Warte auf deine Anmeldung …")
                        }
                        ThemedButton("Abbrechen", { job?.cancel() })
                    }
                }
                else -> Column(Modifier.fillMaxWidth().padding(16.dp), Arrangement.spacedBy(14.dp), Alignment.CenterHorizontally) {
                    val known = code
                    if (known == null) Words("Bestätige die Anmeldung im Browser. Danach öffnet sich Pluuu Player von selbst wieder.") else {
                        Words("Falls die Seite nach einem Code fragt (er ist schon kopiert):")
                        Words(known.userCode, size = 36.sp, weight = FontWeight.Black)
                        ThemedButton(
                            if (hasCopied) "Kopiert" else "Code kopieren",
                            {
                                scope.launch {
                                    copy(known.userCode)
                                    hasCopied = true
                                    delay(2000)
                                    hasCopied = false
                                }
                            },
                            symbol = if (hasCopied) Symbols.Check else Symbols.Copy,
                        )
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                        BusyRing(24.dp)
                        Words("Warte auf deine Anmeldung …")
                    }
                    Flow(12.dp) {
                        if (known != null) ThemedButton("Anmeldeseite öffnen", { launchPage(known.verificationUrl) }, isProminent = true, symbol = Symbols.OpenOutside)
                        ThemedButton("Abbrechen", { job?.cancel() })
                    }
                }
            }
        }
        failure?.let { text -> Section { MessageRow(Symbols.Warning, text) } }
        if (signIn != null && !isTv && !app.trackers.isConnected(service)) Section("Klappt das nicht?", "Dann geht es auch so: Öffne ${service.name}, erlaube „Pluuu Player TV“, kopiere den langen Text und setz ihn hier ein.") {
            val pasted = rememberTextFieldState()
            Column(Modifier.fillMaxWidth().padding(16.dp), Arrangement.spacedBy(12.dp)) {
                ThemedButton("1. ${service.name} öffnen", { launchPage(signIn) }, symbol = Symbols.OpenOutside)
                Field(pasted, "2. Text einsetzen", Modifier.fillMaxWidth(), isSecret = true)
                ThemedButton("3. Mit Text anmelden", {
                    val text = SignInPage.tokenIn(pasted.text.toString())
                    if (text == null) failure = "Das ist nicht der ganze Text. Kopiere alles, was ${service.name} anzeigt."
                    else scope.launch {
                        failure = try {
                            if (app.trackers.client(service).accepts(TrackerToken(text))) {
                                job?.cancel()
                                app.trackers.connect(service, TrackerToken(text))
                                null
                            } else "${service.name} nimmt diesen Text nicht an. Kopiere ihn noch einmal ganz."
                        } catch (_: IOException) {
                            "Keine Verbindung zum Dienst."
                        }
                    }
                }, isProminent = true)
            }
        }
    }
}

/** Hinweise zu den eingebundenen Bibliotheken. */
@Composable
private fun LicensesPage() = FormPage {
    val components = listOf(
        Triple("AndroidX und Media3", "Apache-2.0, © The Android Open Source Project", "github.com/androidx"), Triple("FFmpeg", "LGPL-2.1 oder neuer, nur Tondecoder, als eigene Bibliothek", "ffmpeg.org"),
        Triple("OkHttp und Okio", "Apache-2.0, © Square", "github.com/square/okhttp"), Triple("Coil", "Apache-2.0", "github.com/coil-kt/coil"),
        Triple("Kotlin", "Apache-2.0, © JetBrains", "github.com/JetBrains/kotlin"), Triple("Material Design Icons", "Apache-2.0, © Pictogrammers", "pictogrammers.com"),
        Triple("QuickJS und quickjs-kt", "MIT, © Fabrice Bellard und Charlie Gordon, und Apache-2.0, für Plugins", "github.com/dokar3/quickjs-kt"), Triple("cheerio und crypto-js", "MIT, mit Teilen unter BSD-2-Clause, für Plugins", "github.com/cheeriojs/cheerio"),
        Triple("Nunito", "SIL Open Font License 1.1", "github.com/googlefonts/nunito"), Triple("ZXing", "Apache-2.0, © ZXing authors, für die QR-Codes", "github.com/zxing/zxing"),
    )
    Section { for ((name, license, source) in components) LinkRow(null, name, note = "$license\n$source") {} }
}
