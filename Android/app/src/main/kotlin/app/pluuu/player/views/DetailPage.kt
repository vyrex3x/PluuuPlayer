package app.pluuu.player.views

import app.pluuu.kit.AddonLibrary
import android.content.Intent
import android.net.Uri
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.BringIntoViewSpec
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.AnimeCharacter
import app.pluuu.kit.ImageShape
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.MediaBadges
import app.pluuu.kit.StreamQuality
import app.pluuu.kit.bonus
import app.pluuu.player.core.AppModel
import app.pluuu.player.core.DownloadState
import app.pluuu.player.core.Formats
import app.pluuu.player.core.attempt
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.ChoiceDialog
import app.pluuu.player.design.Flow
import app.pluuu.player.design.Icon
import app.pluuu.player.design.Lettering
import app.pluuu.player.design.LocalFocusMemory
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.MascotMessage
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.ProgressLine
import app.pluuu.player.design.Sticker
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ThemedPanel
import app.pluuu.player.design.Words
import app.pluuu.player.design.entering
import app.pluuu.player.design.isLively
import app.pluuu.player.design.rounded
import app.pluuu.player.design.shade
import app.pluuu.player.design.themedFrame
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.async
import kotlinx.coroutines.launch

/** Alles zu einem Film, einer Serie oder einer Folge. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun DetailPage(item: JellyfinItem) {
    val (app, client, open) = Triple(LocalApp.current, LocalClient.current, LocalOpen.current)
    val theme = LocalTheme.current
    val scope = rememberCoroutineScope()
    var details by remember { mutableStateOf<JellyfinItem?>(null) }
    var similar by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    var failure by remember { mutableStateOf<String?>(null) }
    var bonus by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    val series = remember { if (item.kind == ItemKind.Series) SeriesModel(client, item) else null }
    var showsCharacters by rememberSaveable { mutableStateOf(false) }
    var character by remember { mutableStateOf<AnimeCharacter?>(null) }
    LaunchedEffect(app.libraryVersion) {
        failure = null
        // Zu einer einzelnen Folge gibt es nichts Ähnliches, wohl aber zu ihrer Serie.
        val found = async { if (similar.isNotEmpty()) similar else attempt { client.similar(if (item.kind == ItemKind.Episode) item.seriesId ?: item.id else item.id) }.orEmpty() }
        launch { series?.load() }
        if (bonus.isEmpty() && (item.kind == ItemKind.Movie || item.kind == ItemKind.Series)) launch { bonus = attempt { client.bonus(item.id) }.orEmpty() }
        try {
            val loaded = client.item(item.id)
            // Was schon als Anime erkannt ist, bleibt es beim Neuladen.
            details = if (details?.isAnime == true) loaded.asAnime() else loaded
            details = app.characters.recognize(loaded, client)
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
        similar = found.await()
    }
    // Bis die vollständigen Daten da sind, reicht die Kurzfassung aus der Liste.
    val shown = app.resume.apply(details ?: item)
    val metrics = metrics
    val edge = Modifier.padding(horizontal = metrics.edge)
    val list = rememberLazyListState()
    val isTv = LocalIsTv.current
    // Nur Anime hat Charaktere bei AniList. Ein Film hat keine Folgen, dort stehen sie gleich mit auf der Seite.
    val hasCharacters = app.isAnime(shown) && (item.kind == ItemKind.Series || item.kind == ItemKind.Movie)
    val figures = remember(hasCharacters, details != null) { if (hasCharacters) CharacterModel(app.characters, shown) else null }
    val listsCharacters = hasCharacters && (showsCharacters || item.kind == ItemKind.Movie)
    if (listsCharacters && figures != null) LaunchedEffect(figures, figures.attempt) { figures.load() }
    val columns = ((LocalWindowInfo.current.containerDpSize.width - (if (isTv) 72.dp else 0.dp)) / 370.dp).toInt().coerceIn(1, 4)
    val content = @Composable {
        LazyColumn(Modifier.fillMaxSize(), list, PaddingValues(bottom = 40.dp), verticalArrangement = Arrangement.spacedBy(20.dp)) {
            item("kopf") { Header(shown) { scope.launch { shown.seriesId?.let { id -> attempt { client.item(id) } }?.let { open(Route.Detail(it)) } } } }
            item("angaben") {
                val badges = facts(shown) + shown.mediaSources?.firstOrNull()?.let(MediaBadges::of).orEmpty()
                Flow(8.dp, edge) { badges.forEachIndexed { index, text -> Sticker(text, Modifier.entering(index)) } }
            }
            if (shown.isPlayable) item("knöpfe") {
                // Kommt man mit der Fernbedienung zu den Knöpfen zurück, ist auch das große Bild wieder ganz da.
                val top = if (isTv) Modifier.onFocusChanged { if (it.hasFocus) scope.launch { list.animateScrollToItem(0) } } else Modifier
                PlayButtons(shown, edge.entering(3).then(top))
            }
            // Am Fernseher stehen diese Knöpfe bei den Staffeln, sonst rutschen die aus dem Bild.
            if (item.kind == ItemKind.Series && !isTv) item("knöpfe") {
                Flow(12.dp, edge.entering(3)) {
                    ShuffleButton(shown.id, listOf("Episode"))
                    PlayedButton(shown)
                    FavoriteButton(shown)
                    TrailerButton(shown)
                }
            }
            if (!shown.overview.isNullOrEmpty()) item("inhalt") { ThemedPanel(edge.widthIn(max = 860.dp).entering(5)) { Words(shown.overview!!) } }
            failure?.let { text -> item("fehler") { ThemedPanel(edge) { Words(text) } } }
            if (series != null && hasCharacters) item("bereiche") {
                Flow(12.dp, edge) {
                    ThemedButton("Folgen", { showsCharacters = false }, isProminent = !showsCharacters, symbol = Symbols.Television)
                    ThemedButton("Charaktere", { showsCharacters = true }, isProminent = showsCharacters, symbol = Symbols.Sparkles)
                }
            }
            if (series != null && !listsCharacters) episodes(series, shown.title, app.scope) {
                if (isTv) {
                    item("zufällig") { ShuffleButton(shown.id, listOf("Episode")) }
                    item("gesehen") { PlayedButton(shown) }
                    item("favorit") { FavoriteButton(shown) }
                    if (hasTrailer(shown)) item("trailer") { TrailerButton(shown) }
                }
            }
            if (listsCharacters && figures != null) characters(figures, columns) { character = it }
            val people = shown.people.orEmpty()
            val cast = people.filter { it.isActor }.ifEmpty { people }.take(30)
            if (cast.isNotEmpty()) item("schauspieler") { CastRow(cast) }
            if (bonus.isNotEmpty()) item("extras") { ItemRow("Trailer und Extras", bonus) { app.play(it) } }
            if (similar.isNotEmpty()) item("ähnlich") { ItemRow(theme.spec.words.similar, similar) }
        }
    }
    // Am Fernseher rückt Android die Auswahl sonst immer ins obere Drittel und schiebt damit das große Bild weg.
    if (isTv) CompositionLocalProvider(LocalBringIntoViewSpec provides OnlyWhenHidden) { content() } else content()
    character?.let { CharacterSheet(it) { character = null } }
}

@Composable
private fun PlayedButton(item: JellyfinItem) {
    val app = LocalApp.current
    ThemedButton(
        null, { app.setPlayed(!item.isPlayed, item) }, symbol = if (item.isPlayed) Symbols.Eye else Symbols.EyeLine, label = if (item.isPlayed) "Als ungesehen markieren" else "Als gesehen markieren", place = "gesehen",
    )
}

/** Das Herz auf der Seite eines Titels, einer Sammlung oder einer Playlist. */
@Composable
internal fun FavoriteButton(item: JellyfinItem) {
    val app = LocalApp.current
    // Bei Sammlungen und Playlists kommt der neue Stand nicht vom Server zurück.
    var isFavorite by remember(item) { mutableStateOf(item.isFavorite) }
    ThemedButton(null, {
        isFavorite = !isFavorite
        app.setFavorite(isFavorite, item)
    }, symbol = if (isFavorite) Symbols.Heart else Symbols.HeartLine, label = if (isFavorite) "Aus den Favoriten nehmen" else "Zu den Favoriten", place = "favorit")
}

/** Spielt eine Serie oder Mediathek in zufälliger Reihenfolge. */
@Composable
internal fun ShuffleButton(parentId: String?, types: List<String>) {
    val app = LocalApp.current
    ThemedButton("Zufällig", { app.shuffle(parentId, types) }, symbol = Symbols.Wand)
}

private fun trailer(item: JellyfinItem) = item.remoteTrailers?.firstNotNullOfOrNull { trailer -> trailer.url?.takeIf { it.startsWith("https://") || it.startsWith("http://") } }
private fun hasTrailer(item: JellyfinItem) = trailer(item) != null

/** Der Trailer im Internet. Liegt einer auf dem Server, steht er weiter unten. */
@Composable
private fun TrailerButton(item: JellyfinItem) {
    val address = trailer(item) ?: return
    val (app, context) = LocalApp.current to LocalContext.current
    ThemedButton("Trailer", {
        runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(address))) }.onFailure { app.say("Auf diesem Gerät gibt es nichts, das den Trailer öffnen kann.") }
    }, symbol = Symbols.Trailer)
}

/** Scrollt nur, wenn das Ausgewählte sonst nicht ganz zu sehen wäre. */
@OptIn(ExperimentalFoundationApi::class)
internal object OnlyWhenHidden : BringIntoViewSpec {
    override fun calculateScrollDistance(offset: Float, size: Float, containerSize: Float): Float {
        // Etwas Luft, damit auch die Überschrift und der Rahmen Platz haben.
        val gap = containerSize * 0.12f
        return if (offset < gap) offset - gap else if (offset + size > containerSize - gap) offset + size - containerSize + gap else 0f
    }
}

private fun facts(item: JellyfinItem) = listOfNotNull(
    item.productionYear?.toString(), if (item.kind == ItemKind.Series) null else item.runtimeSeconds?.let(Formats::shortDuration), item.officialRating,
    item.communityRating?.let { "★ %.1f".format(java.util.Locale.GERMANY, it) },
)

@Composable
private fun Header(item: JellyfinItem, onSeries: () -> Unit) {
    val (app, client) = LocalApp.current to LocalClient.current
    PageHeader(app.downloads.image(item.id, true) ?: client.backdropUrl(item, 1600) ?: client.imageUrl(item, ImageShape.Landscape, 1600), item.title) {
        item.seriesName?.let { name ->
            Pressable(onSeries, label = "Zur Serie") { Lettering(listOfNotNull(name, item.episodeLabel).joinToString(" · "), 17.sp, lines = 1) }
        }
    }
}

/** Großes Bild oben auf einer Seite, darauf der Titel. */
@Composable
internal fun PageHeader(picture: Any?, title: String, above: @Composable () -> Unit = {}) {
    val (theme, isTv) = LocalTheme.current to LocalIsTv.current
    val screen = LocalWindowInfo.current.containerDpSize.height
    // Das große Bild zieht sich beim Öffnen langsam auf seine Größe zusammen.
    val zoom = remember { Animatable(1.12f) }
    val isLively = isLively()
    LaunchedEffect(Unit) { if (isLively) zoom.animateTo(1f, tween(1100, easing = FastOutSlowInEasing)) else zoom.snapTo(1f) }
    Box(Modifier.fillMaxWidth().height((screen * if (isTv) 0.56f else 0.44f).coerceIn(230.dp, 460.dp)).clipToBounds()) {
        RemoteImage(
            picture,
            Modifier.fillMaxSize().graphicsLayer {
                scaleX = zoom.value
                scaleY = zoom.value
            },
        )
        Box(Modifier.fillMaxSize().background(shade))
        Column(Modifier.align(Alignment.BottomStart).padding(metrics.edge, 0.dp, metrics.edge, 18.dp).entering(2, (-50).dp, 0.dp), Arrangement.spacedBy(4.dp)) {
            above()
            Lettering(title, if (isTv) 40.sp else 34.sp, lines = 3)
        }
        Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(theme.outlineWidth.dp).background(theme.outline))
    }
}

@Composable
private fun PlayButtons(item: JellyfinItem, modifier: Modifier) {
    val app = LocalApp.current
    val focus = remember { FocusRequester() }
    val resume = app.downloads.offline.position(item.id) ?: item.resumeSeconds
    var choosesQuality by remember { mutableStateOf(false) }
    Flow(12.dp, modifier) {
        ThemedButton(
            (if (resume > 5) "Weiter ab ${Formats.playbackTime(resume)}" else "Abspielen") + (app.connect.target?.let { " auf ${it.name}" } ?: if (app.party.isActive) " für alle" else ""), { app.play(item) },
            Modifier.focusRequester(focus), isProminent = true, symbol = if (app.connect.target != null) Symbols.Cast else if (app.party.isActive) Symbols.People else Symbols.Play, place = "abspielen",
        )
        if (resume > 5) ThemedButton("Von vorn", { app.play(item, fromBeginning = true) })
        ThemedButton(app.quality.title, { choosesQuality = true }, symbol = Symbols.Sliders, label = "Qualität beim Schauen: ${app.quality.title}", place = "qualität")
        PlayedButton(item)
        FavoriteButton(item)
        // Titel aus Add-ons gibt es nur als Stream.
        if (!AddonLibrary.owns(item.id)) DownloadButton(item)
        TrailerButton(item)
    }
    if (choosesQuality) ChoiceDialog("Qualität beim Schauen", StreamQuality.entries, app.quality, { it.description }, { choosesQuality = false }) {
        choosesQuality = false
        app.quality = it
    }
    // Beim ersten Öffnen steht die Auswahl auf „Abspielen“. Kommt man zurück, geht sie dahin, wo sie war.
    val memory = LocalFocusMemory.current
    if (memory != null) LaunchedEffect(item.id) { if (memory.wanted == null) runCatching { focus.requestFocus() } }
}

@Composable
private fun DownloadButton(item: JellyfinItem) {
    val downloads = LocalApp.current.downloads
    val app = LocalApp.current
    val download = downloads[item.id]
    when (download?.state) {
        null -> ThemedButton(null, { app.download(item) }, symbol = Symbols.DownloadLine, label = "Herunterladen")
        DownloadState.Finished -> ThemedButton("Geladen", {}, symbol = Symbols.CheckCircle)
        DownloadState.Paused, DownloadState.Failed -> ThemedButton("Weiterladen", { downloads.resume(item.id) }, symbol = Symbols.Download)
        DownloadState.Waiting -> ThemedButton("Wartet", { downloads.pause(item.id) }, symbol = Symbols.PauseCircle)
        DownloadState.Loading -> ThemedButton("${(download.progress * 100).toInt()} %", { downloads.pause(item.id) }, symbol = Symbols.PauseCircle, label = "Download anhalten")
    }
}

// Staffeln und Folgen

/** Staffeln einer Serie mit ihren Folgen. */
/** @param near Folge, mit deren Staffel die Auswahl beginnt. */
class SeriesModel(private val client: JellyfinClient, private val series: JellyfinItem, private val near: JellyfinItem? = null) {
    class Season(val id: String, val number: Int?, val name: String) {
        val title: String get() = if (number == 0) "Extras" else if (number != null) "Staffel $number" else name
    }

    var seasons by mutableStateOf<List<Season>>(emptyList())
        private set
    var selected by mutableStateOf<Season?>(null)
        private set
    var isSearching by mutableStateOf(true)
        private set
    var failure by mutableStateOf<String?>(null)
        private set
    private val known = mutableStateMapOf<String, List<JellyfinItem>>()

    /** Staffeln, deren Folgen nicht ankamen. Beim nächsten Öffnen fragt die App noch einmal. */
    private val missed = mutableStateMapOf<String, String>()
    val problem: String? get() = selected?.let { missed[it.id] }
    private var refresh by mutableIntStateOf(0)

    val episodes: List<JellyfinItem>? get() = refresh.let { selected?.let { known[it.id] } }

    suspend fun load() {
        failure = null
        try {
            val found = client.seasons(series.id).map { Season(it.id, it.indexNumber, it.title) }
            if (found.isNotEmpty()) seasons = found else {
                // Manche Plugins liefern keine Staffeln. Dann sortiert die App die Folgen selbst.
                val all = client.allEpisodes(series.id)
                val groups = all.groupBy { it.parentIndexNumber ?: 1 }
                groups.forEach { (number, list) -> known["nummer-$number"] = list }
                seasons = groups.keys.sorted().map { Season("nummer-$it", it, "Staffel $it") }
            }
            val wanted = selected?.id
            // Weiter geht es in der ersten Staffel, die noch nicht ganz gesehen ist.
            val next = seasons.firstOrNull { it.id == wanted } ?: near?.let(::seasonOf) ?: seasons.firstOrNull { (it.number ?: 1) > 0 } ?: seasons.firstOrNull()
            if (next != null) select(next, isForced = true)
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
        isSearching = false
    }

    private fun seasonOf(episode: JellyfinItem) = seasons.firstOrNull { it.id == episode.seasonId } ?: seasons.firstOrNull { it.number == (episode.parentIndexNumber ?: 1) }

    /** Zeigt die Staffel dieser Folge, sobald sie läuft. */
    suspend fun follow(episode: JellyfinItem) {
        seasonOf(episode)?.takeIf { it.id != selected?.id }?.let { select(it) }
    }

    suspend fun select(season: Season, isForced: Boolean = false) {
        selected = season
        if (season.id.startsWith("nummer-") || known[season.id] != null && !isForced) return
        missed.remove(season.id)
        try {
            known[season.id] = client.episodes(series.id, season.id)
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            missed[season.id] = Formats.errorText(error)
        }
    }
}

private fun LazyListScope.episodes(model: SeriesModel, series: String, scope: CoroutineScope, more: LazyListScope.() -> Unit) {
    if (model.seasons.isEmpty()) {
        item("staffeln") {
            Box(Modifier.fillMaxWidth(), Alignment.Center) {
                if (model.isSearching) Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    BusyRing()
                    Words("Staffeln werden gesucht …", weight = FontWeight.Bold)
                } else MascotMessage("Keine Folgen gefunden", model.failure ?: "Der Server kennt zu dieser Serie noch keine Folgen.") { ThemedButton("Noch mal suchen", { scope.launch { model.load() } }) }
            }
        }
        return
    }
    item("staffeln") {
        val app = LocalApp.current
        LazyRow(contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            items(model.seasons, { it.id }) { season -> ThemedButton(season.title, { scope.launch { model.select(season) } }, isProminent = season.id == model.selected?.id) }
            val open = model.episodes.orEmpty().filter { app.downloads[it.id] == null && !AddonLibrary.owns(it.id) }
            if (open.isNotEmpty()) item("laden") { ThemedButton("Staffel laden", { open.forEach { app.downloads.add(it) } }, symbol = Symbols.DownloadLine) }
            val season = model.selected
            val shown = model.episodes.orEmpty()
            if (season != null && shown.isNotEmpty()) item("staffel gesehen") {
                val isPlayed = shown.all { it.isPlayed }
                ThemedButton(if (isPlayed) "Staffel ist gesehen" else "Staffel als gesehen markieren", {
                    // Selbst geordnete Staffeln kennt der Server nicht, dort zählt jede Folge einzeln.
                    app.markRequest = AppModel.MarkRequest("$series, ${season.title}", if (season.id.startsWith("nummer-")) shown.map { it.id } else listOf(season.id), !isPlayed)
                }, symbol = if (isPlayed) Symbols.Eye else Symbols.EyeLine, place = "staffel gesehen")
            }
            more()
        }
    }
    val episodes = model.episodes?.distinctBy { it.id }
    if (episodes == null) item("folgen") {
        Box(Modifier.fillMaxWidth(), Alignment.Center) {
            val problem = model.problem
            if (problem == null) BusyRing()
            else MascotMessage("Die Folgen kamen nicht an", problem) { ThemedButton("Erneut versuchen", { model.selected?.let { scope.launch { model.select(it) } } }) }
        }
    }
    else itemsIndexed(episodes, { _, item -> "folge-${item.id}" }) { index, episode -> EpisodeRow(episode, index) }
}

@Composable
private fun EpisodeRow(episode: JellyfinItem, order: Int) {
    val (app, client, open) = Triple(LocalApp.current, LocalClient.current, LocalOpen.current)
    val theme = LocalTheme.current
    val number = episode.indexNumber?.let { "$it. " }.orEmpty()
    var showsMenu by remember { mutableStateOf(false) }
    if (showsMenu) ItemMenu(episode) { showsMenu = false }
    Row(Modifier.padding(horizontal = metrics.edge).widthIn(max = 980.dp).entering(order % 6), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
        Pressable({ app.play(episode) }, Modifier.weight(1f), { showsMenu = true }, "$number${episode.title} abspielen", rounded16, focusScale = 1.02f) {
            Row(Modifier.fillMaxWidth().padding(4.dp), Arrangement.spacedBy(14.dp), Alignment.CenterVertically) {
                Box(Modifier.width(if (LocalIsTv.current) 170.dp else 128.dp).aspectRatio(16f / 9).themedFrame(12f)) {
                    RemoteImage(app.downloads.image(episode.id, true) ?: client.imageUrl(episode, ImageShape.Landscape, 480), Modifier.fillMaxSize())
                    episode.userData?.playedPercentage?.takeIf { it > 0 && it < 100 }?.let { ProgressLine((it / 100).toFloat(), Modifier.align(Alignment.BottomCenter).padding(8.dp), 7.dp) }
                    if (episode.isPlayed) Box(Modifier.align(Alignment.TopEnd).padding(5.dp).size(22.dp).background(theme.colors.accent.color, Capsule), Alignment.Center) {
                        Icon(Symbols.Check, 13.dp, theme.colors.accent.text)
                    }
                }
                Column(Modifier.weight(1f), Arrangement.spacedBy(3.dp)) {
                    Words(number + episode.title, weight = FontWeight.ExtraBold, lines = 2)
                    episode.runtimeSeconds?.let { Words(Formats.shortDuration(it), size = 12.sp, weight = FontWeight.SemiBold, opacity = 0.75f) }
                    episode.overview?.takeIf { it.isNotEmpty() }?.let { Words(it, size = 13.sp, opacity = 0.8f, lines = 2) }
                }
            }
        }
        Pressable({ open(Route.Detail(episode)) }, label = "Infos zu $number${episode.title}") { Icon(Symbols.Info, 24.dp, modifier = Modifier.padding(8.dp)) }
    }
}

private val rounded16 = rounded(16f)
