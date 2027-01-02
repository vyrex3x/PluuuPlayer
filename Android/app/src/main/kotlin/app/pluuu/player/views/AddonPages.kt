package app.pluuu.player.views

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.clearText
import androidx.compose.foundation.text.input.rememberTextFieldState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.AddonException
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.Plugin
import app.pluuu.kit.SignInPage
import app.pluuu.player.core.AddonCenter
import app.pluuu.player.core.AddonShelf
import app.pluuu.player.design.AskDialog
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.FailureView
import app.pluuu.player.design.Field
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LinkRow
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalRow
import app.pluuu.player.design.MessageRow
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.QrCode
import app.pluuu.player.design.Section
import app.pluuu.player.design.SectionTitle
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.TextRow
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ToggleRow
import app.pluuu.player.design.ValueRow
import app.pluuu.player.design.Words
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Überschrift und darunter eine Reihe aus einem Add-on. */
@Composable
fun AddonRowView(title: String, items: List<JellyfinItem>, onAll: (() -> Unit)? = null) {
    val metrics = metrics
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Row(Modifier.padding(horizontal = metrics.edge), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
            Box(Modifier.weight(1f, fill = false)) { SectionTitle(title) }
            if (onAll != null) Pressable(onAll, label = "Alle anzeigen: $title", shape = Capsule) {
                Row(Modifier.padding(8.dp, 6.dp), Arrangement.spacedBy(2.dp), Alignment.CenterVertically) {
                    Words("Alle", size = 14.sp, weight = FontWeight.ExtraBold, lines = 1)
                    Icon(Symbols.ChevronRight, 18.dp)
                }
            }
        }
        LazyRow(Modifier.focusRestorer(), contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(metrics.spacing)) {
            itemsIndexed(items.distinctBy { it.id }, { _, item -> item.id }) { index, item -> CompositionLocalProvider(LocalRow provides title) { ItemCard(item, Modifier.width(metrics.posterWidth), order = index) } }
        }
    }
}

/** Eine ganze Liste als Raster. Lädt beim Scrollen nach. */
@Composable
fun AddonListPage(shelf: AddonShelf) {
    val app = LocalApp.current
    var items by remember { mutableStateOf(shelf.items) }
    var isFinished by remember { mutableStateOf(shelf.catalog?.takes?.contains("skip") != true) }
    var failure by remember { mutableStateOf<String?>(null) }
    var wanted by remember { mutableIntStateOf(0) }
    var loaded by remember { mutableIntStateOf(0) }
    LaunchedEffect(wanted) {
        if (isFinished || wanted <= loaded) return@LaunchedEffect
        failure = null
        try {
            val known = items.map { it.id }.toSet()
            val fresh = app.addons.titles(shelf, items.size).filter { it.id !in known }
            // Manche Add-ons beachten die Stelle nicht und schicken immer wieder den Anfang.
            isFinished = fresh.isEmpty()
            items = items + fresh
            loaded = wanted
        } catch (error: AddonException) {
            failure = error.message
        }
    }
    PosterGrid(items, { if (!isFinished && loaded == wanted) wanted++ }) {
        titles(items)
        if (!isFinished) item("mehr", { GridItemSpan(maxLineSpan) }) {
            Box(Modifier.fillMaxWidth().padding(16.dp), Alignment.Center) { failure?.let { FailureView(it) { wanted++ } } ?: BusyRing() }
        }
    }
}

/** Alle Add-ons und Plugins, und das Feld für neue. */
@Composable
internal fun AddonsPage() {
    val (app, open) = LocalApp.current to LocalOpen.current
    val scope = rememberCoroutineScope()
    val address = rememberTextFieldState()
    var problem by remember { mutableStateOf<String?>(null) }
    var done by remember { mutableStateOf<String?>(null) }
    var isLoading by remember { mutableStateOf(false) }
    suspend fun enter(text: String): String? {
        problem = null
        done = null
        isLoading = true
        try {
            done = "„${app.addons.add(text)}“ ist eingetragen."
        } catch (error: AddonException) {
            problem = error.message
        } finally {
            isLoading = false
        }
        return problem
    }
    fun add(text: String) {
        if (isLoading || text.isBlank()) return
        scope.launch { if (enter(text) == null) address.clearText() }
    }
    FormPage {
        Section(
            "Hinzufügen",
            "Füge die Adresse eines Add-ons für Stremio oder eines Verzeichnisses mit Plugins für Nuvio ein. Sie endet auf „manifest.json“, auch „stremio://“ und Seiten bei GitHub gehen. " +
                "Was sie liefern, bestimmt, wer sie anbietet. Nimm nur welche, denen du vertraust.",
        ) {
            Box(Modifier.padding(12.dp, 8.dp)) {
                Field(address, "Adresse des Add-ons", Modifier.fillMaxWidth(), KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Done, autoCorrectEnabled = false), { add(address.text.toString()) }, hasClear = true)
            }
            problem?.let { MessageRow(Symbols.Warning, it) }
            done?.let { MessageRow(Symbols.CheckCircle, it) }
            Box(Modifier.padding(12.dp, 8.dp)) { ThemedButton(if (isLoading) "Wird geprüft …" else "Hinzufügen", { add(address.text.toString()) }, isProminent = true, symbol = Symbols.Plus, isEnabled = !isLoading) }
            // Lange Adressen tippt am Fernseher niemand gern. Das geht am Handy. Der Code steht unter dem Feld, denn die Auswahl springt dorthin und schöbe ihn sonst aus dem Bild.
            if (LocalIsTv.current) PhoneEntry { text -> withContext(Dispatchers.Main) { enter(text) } }
        }
        if (app.addons.installed.isNotEmpty()) Section("Deine Add-ons", "Weiter oben heißt: Seine Listen und Quellen stehen zuerst.") {
            for (addon in app.addons.installed) LinkRow(Symbols.Layers, addon.manifest.name, note = if (addon.isOn) addon.manifest.offers else "Ausgeschaltet") { open(Route.Settings(SettingsPage.Addon(addon.url))) }
        }
        if (app.addons.repos.isNotEmpty()) Section("Deine Plugins", "Plugins sind kleine Skripte. Sie laufen abgeschottet auf diesem Gerät und suchen nur nach Quellen. An deine Anmeldung und deine Dateien kommen sie nicht.") {
            for (repo in app.addons.repos) LinkRow(Symbols.Wand, repo.name, note = "${repo.plugins.count { it.isOn }} von ${repo.plugins.size} eingeschaltet") { open(Route.Settings(SettingsPage.Plugins(repo.url))) }
        }
        val free = AddonCenter.suggestions.filter { known -> app.addons.installed.none { it.url == known.third } }
        if (free.isNotEmpty()) Section("Vorschläge", "Beide kommen vom Team hinter Stremio selbst. Quellen zum Abspielen bringen sie nicht mit.") {
            for ((name, about, url) in free) LinkRow(Symbols.Plus, name, note = about) { add(url) }
        }
    }
}

/** QR-Code zu einer Seite, auf der man die Adresse am Handy einfügt. */
@Composable
private fun PhoneEntry(accept: suspend (String) -> String?) {
    val app = LocalApp.current
    val scope = rememberCoroutineScope()
    val host = remember { SignInPage.localAddress() } ?: return
    val page = remember { SignInPage("Add-ons", app.info.device, null, null, "", scope, accept, host, asks = "Adresse des Add-ons einfügen, zum Beispiel https://…/manifest.json") }
    DisposableEffect(page) {
        page.start()
        onDispose(page::close)
    }
    Row(Modifier.fillMaxWidth().padding(16.dp), Arrangement.spacedBy(22.dp), Alignment.CenterVertically) {
        QrCode("http://$host:${page.port}/?code=${page.code}", "QR-Code zum Eintragen am Handy", 150.dp)
        Column(Modifier.weight(1f), Arrangement.spacedBy(8.dp)) {
            Words("Am bequemsten geht es am Handy: Scanne den Code mit der Kamera und füge die Adresse dort ein.", weight = FontWeight.ExtraBold)
            Words("Oder öffne am Handy $host:${page.port} und gib ${page.code} ein. Handy und Fernseher müssen im selben WLAN sein.", size = 14.sp)
        }
    }
}

/** Ein einzelnes Add-on: an, aus, Reihenfolge, entfernen. */
@Composable
internal fun AddonPage(url: String) {
    val (app, context) = LocalApp.current to LocalContext.current
    val scope = rememberCoroutineScope()
    val place = app.addons.installed.indexOfFirst { it.url == url }
    val addon = app.addons.installed.getOrNull(place) ?: return FormPage { Section { TextRow("Dieses Add-on ist nicht mehr eingetragen.") } }
    val manifest = addon.manifest
    var message by remember { mutableStateOf<String?>(null) }
    var asksRemove by remember { mutableStateOf(false) }
    FormPage {
        Section(manifest.name, manifest.about) {
            ValueRow("Liefert", manifest.offers)
            ValueRow("Kommt von", addon.host)
            manifest.version?.let { ValueRow("Version", it) }
        }
        Section {
            ToggleRow("Eingeschaltet", addon.isOn) { app.addons.update(addon.copy(isOn = it)) }
            if (manifest.catalogs.any { it.isOpen }) ToggleRow("Listen auf der Startseite", addon.onHome) { app.addons.update(addon.copy(onHome = it)) }
            if (place > 0) LinkRow(Symbols.ChevronUp, "Weiter nach oben") { app.addons.move(addon, -1) }
            if (place < app.addons.installed.lastIndex) LinkRow(Symbols.ChevronDown, "Weiter nach unten") { app.addons.move(addon, 1) }
        }
        Section(null, if (manifest.canConfigure) "Nach dem Einstellen bekommst du auf der Seite eine neue Adresse. Trag sie als neues Add-on ein und entferne dieses." else null) {
            if (manifest.canConfigure && !LocalIsTv.current) LinkRow(Symbols.Sliders, "Im Browser einstellen") { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(addon.configureUrl))) } }
            LinkRow(Symbols.Retry, "Nach Änderungen suchen", note = message) { scope.launch { message = renew(app.addons, url) } }
            LinkRow(Symbols.Trash, "Entfernen", isDestructive = true) { asksRemove = true }
        }
    }
    if (asksRemove) AskDialog("„${manifest.name}“ entfernen?", "Seine Listen und Quellen verschwinden aus der App.", "Entfernen", { asksRemove = false }) { app.addons.remove(addon) }
}

private suspend fun renew(addons: AddonCenter, url: String): String? = try {
    addons.add(url)
    "Auf dem neuesten Stand"
} catch (error: AddonException) {
    error.message
}

/** Ein Verzeichnis mit Plugins, jedes mit eigenem Schalter. */
@Composable
internal fun PluginsPage(url: String) {
    val app = LocalApp.current
    val scope = rememberCoroutineScope()
    val repo = app.addons.repos.firstOrNull { it.url == url } ?: return FormPage { Section { TextRow("Diese Plugins sind nicht mehr eingetragen.") } }
    var message by remember { mutableStateOf<String?>(null) }
    var asksRemove by remember { mutableStateOf(false) }
    fun set(choose: (Plugin) -> Boolean) = app.addons.update(repo.copy(plugins = repo.plugins.map { it.copy(isOn = choose(it)) }))
    FormPage {
        Section(
            repo.name,
            "Jedes eingeschaltete Plugin sucht beim Abspielen mit, höchstens 25 Sekunden lang. Weniger Plugins heißt schnellerer Start. Plugins brauchen die Nummer des Titels bei TMDB, die liefert zum Beispiel Cinemeta.",
        ) {
            ValueRow("Kommt von", repo.host)
            LinkRow(Symbols.Retry, "Nach Änderungen suchen", note = message) { scope.launch { message = renew(app.addons, url) } }
            if (repo.plugins.any { it.isOn }) LinkRow(Symbols.Close, "Alle ausschalten") { set { false } } else LinkRow(Symbols.CheckCircle, "Alle einschalten") { set { true } }
        }
        Section("Plugins") {
            for (plugin in repo.plugins) Column {
                ToggleRow(plugin.name, plugin.isOn) { value -> set { if (it.id == plugin.id) value else it.isOn } }
                val note = listOfNotNull(plugin.languages.joinToString(", ") { it.uppercase() }, plugin.about, app.addons.report(plugin.file)).filter { it.isNotEmpty() }.joinToString(" · ")
                if (note.isNotEmpty()) Words(note, Modifier.padding(start = 16.dp, end = 70.dp, bottom = 10.dp), size = 12.5.sp, weight = FontWeight.SemiBold, opacity = 0.7f, lines = 3)
            }
        }
        Section { LinkRow(Symbols.Trash, "Entfernen", isDestructive = true) { asksRemove = true } }
    }
    if (asksRemove) AskDialog("„${repo.name}“ entfernen?", "Alle Plugins daraus verschwinden aus der App.", "Entfernen", { asksRemove = false }) { app.addons.remove(repo) }
}
