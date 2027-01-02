package app.pluuu.player.views

import androidx.compose.runtime.rememberCoroutineScope
import app.pluuu.kit.AddonLibrary
import app.pluuu.kit.JellyfinException
import app.pluuu.kit.addonFiles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.ImageShape
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinMediaSource
import app.pluuu.kit.VersionInfo
import app.pluuu.player.core.Download
import app.pluuu.player.core.DownloadState
import app.pluuu.player.core.Formats
import app.pluuu.player.core.SourceChoice
import app.pluuu.player.core.SourceRequest
import app.pluuu.player.design.AskDialog
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.Flow
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.MascotMessage
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.ProgressLine
import app.pluuu.player.design.Sheet
import app.pluuu.player.design.Sticker
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ThemedPanel
import app.pluuu.player.design.Words
import app.pluuu.player.design.entering
import app.pluuu.player.design.rounded
import app.pluuu.player.design.themedFrame
import kotlinx.coroutines.CancellationException

/** Geladene und ladende Titel. Geladenes läuft auch ohne Verbindung. */
@Composable
fun DownloadsPage() {
    val app = LocalApp.current
    val downloads = app.downloads.all
    var removing by remember { mutableStateOf<Download?>(null) }
    if (downloads.isEmpty()) return Centered { MascotMessage("Noch nichts geladen", "Auf der Seite eines Films oder einer Folge findest du den Knopf zum Herunterladen. Geladenes läuft auch ohne Internet.") }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(metrics.edge, 6.dp, metrics.edge, 36.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
        item { Words("${Formats.fileSize(app.downloads.usedBytes)} belegt, ${Formats.fileSize(app.downloads.freeBytes)} frei", size = 14.sp, weight = FontWeight.Bold, opacity = 0.8f) }
        items(downloads.sortedBy { !it.isActive }, { it.id }) { download -> DownloadRow(download, Modifier.widthIn(max = 900.dp).entering()) { removing = download } }
    }
    removing?.let { download ->
        AskDialog("„${download.item.title}“ löschen?", "Die Datei verschwindet vom Gerät. Auf dem Server bleibt alles, wie es ist.", "Löschen", { removing = null }) { app.downloads.remove(download.id) }
    }
}

@Composable
private fun DownloadRow(download: Download, modifier: Modifier, onRemove: () -> Unit) {
    val (app, open) = LocalApp.current to LocalOpen.current
    val item = download.item
    ThemedPanel(modifier.fillMaxWidth(), 10.dp) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            Pressable(
                { if (download.state == DownloadState.Finished) app.play(item) else open(Route.of(item)) }, Modifier.weight(1f), label = item.title, shape = rounded(10f), focusScale = 1.02f,
            ) {
                Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
                    RemoteImage(app.downloads.image(item.id, false) ?: LocalClient.current.imageUrl(item, ImageShape.Poster, 300), Modifier.size(54.dp, 80.dp).themedFrame(8f))
                    Column(Modifier.weight(1f), Arrangement.spacedBy(4.dp)) {
                        Words(if (item.kind == ItemKind.Episode) item.seriesName ?: item.title else item.title, size = 15.5.sp, weight = FontWeight.ExtraBold, lines = 1)
                        if (item.kind == ItemKind.Episode) Words(listOfNotNull(item.episodeLabel, item.title).joinToString(" · "), size = 13.sp, weight = FontWeight.SemiBold, lines = 1)
                        val size = "${Formats.fileSize(download.received)} von ${if (download.expected > 0) Formats.fileSize(download.expected) else "?"}"
                        val text = when (download.state) {
                            DownloadState.Waiting -> download.message ?: "Wartet"
                            DownloadState.Loading -> size
                            DownloadState.Paused -> download.message ?: "Angehalten, $size"
                            DownloadState.Failed -> download.message ?: "Fehlgeschlagen"
                            DownloadState.Finished -> listOfNotNull(Formats.fileSize(download.received), download.sourceName).joinToString(" · ")
                        }
                        Words(text, size = 12.5.sp, weight = FontWeight.SemiBold, opacity = 0.8f, lines = 3)
                        if (download.isActive || download.state == DownloadState.Paused) ProgressLine(download.progress)
                    }
                }
            }
            @Composable
            fun tool(symbol: String, label: String, action: () -> Unit) = Pressable(action, label = label) { Icon(symbol, 24.dp, modifier = Modifier.padding(8.dp)) }
            when (download.state) {
                DownloadState.Waiting, DownloadState.Loading -> tool(Symbols.PauseCircle, "Anhalten") { app.downloads.pause(item.id) }
                DownloadState.Paused, DownloadState.Failed -> tool(Symbols.Retry, "Noch mal versuchen") { app.downloads.resume(item.id) }
                DownloadState.Finished -> tool(Symbols.PlayCircle, "Abspielen") { app.play(item) }
            }
            tool(Symbols.Trash, "Löschen", onRemove)
        }
    }
}

/** Fragt vor dem Abspielen, welche Fassung laufen soll, etwa 4K mit Dolby Vision oder 1080p. */
@Composable
fun SourcePicker(request: SourceRequest) {
    val app = LocalApp.current
    var versions by remember(request) { mutableStateOf<List<JellyfinMediaSource>?>(null) }
    var failure by remember(request) { mutableStateOf<String?>(null) }
    var filter by remember(request) { mutableStateOf<String?>(null) }
    val focus = remember { FocusRequester() }
    val (client, scope) = LocalClient.current to rememberCoroutineScope()
    // Add-ons brauchen oft viele Sekunden, deshalb nur auf Wunsch.
    var isAsking by remember(request) { mutableStateOf(false) }
    var hasAsked by remember(request) { mutableStateOf(false) }
    var note by remember(request) { mutableStateOf<String?>(null) }
    fun askAddons() {
        isAsking = true
        scope.launch {
            try {
                val found = withContext(Dispatchers.Default) { client.addonFiles(request.item) }
                versions = versions.orEmpty() + found
            } catch (error: JellyfinException) {
                note = error.message
            }
            isAsking = false
            hasAsked = true
        }
    }
    LaunchedEffect(request) {
        try {
            val found = request.versions.await()
            // Kam die Antwort erst spät und gibt es doch nur eine Fassung, ist nichts zu wählen.
            if (found.size < 2 && !request.isRunning && (request.isDownload || app.settings.sourceChoice != SourceChoice.Always)) app.choose(found.firstOrNull(), request) else versions = found
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
    }
    Sheet({ app.sourceRequest = null }, 640.dp) {
        Column(Modifier.verticalScroll(rememberScrollState()), Arrangement.spacedBy(10.dp)) {
            Words(if (request.isDownload) "Was herunterladen?" else "Quelle wählen", size = 21.sp, weight = FontWeight.Black)
            Words(request.item.title + request.device?.let { " · auf ${it.name}" }.orEmpty(), weight = FontWeight.Bold, opacity = 0.8f, lines = 1)
            failure?.let { Words(it) }
            val known = versions?.map { it to VersionInfo(it) }
            if (known == null && failure == null) Column(Modifier.fillMaxWidth().padding(20.dp), Arrangement.spacedBy(10.dp), Alignment.CenterHorizontally) {
                BusyRing()
                Words("Quellen werden gesucht …", weight = FontWeight.Bold)
            }
            val resolutions = known.orEmpty().mapNotNull { it.second.resolution }.distinct()
            if (resolutions.size > 1 && known.orEmpty().size > 5) Flow {
                ThemedButton("Alle", { filter = null }, isProminent = filter == null)
                resolutions.forEach { name -> ThemedButton(name, { filter = name }, isProminent = filter == name) }
            }
            known.orEmpty().filter { filter == null || it.second.resolution == filter }.forEachIndexed { index, (source, info) ->
                Pressable({ app.choose(source, request) }, Modifier.fillMaxWidth().then(if (index == 0) Modifier.focusRequester(focus) else Modifier), label = info.title, shape = rounded(12f), focusScale = 1.01f) {
                    Column(Modifier.fillMaxWidth().padding(10.dp), Arrangement.spacedBy(6.dp)) {
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                            if (source.id != null && source.id == request.playing) Icon(Symbols.Check, 20.dp)
                            Words(info.title, weight = FontWeight.ExtraBold, lines = 2)
                        }
                        info.details.take(3).forEach { Words(it, size = 12.5.sp, opacity = 0.75f, lines = 1) }
                        Flow(6.dp) {
                            (info.badges + listOfNotNull(info.codec, info.sizeInGigabytes?.let { "%.1f GB".format(java.util.Locale.GERMANY, it) })).forEach { Sticker(it) }
                        }
                    }
                }
            }
            note?.let { Words(it, size = 13.sp, weight = FontWeight.Bold) }
            if (known != null && !hasAsked && !request.isDownload && request.device == null && app.addons.hasSources && known.none { AddonLibrary.ownsFile(it.first.id) })
                ThemedButton(if (isAsking) "Add-ons werden gefragt …" else "Auch in Add-ons suchen", ::askAddons, symbol = Symbols.Search, isEnabled = !isAsking)
        }
        if (LocalIsTv.current && versions != null) LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    }
}
