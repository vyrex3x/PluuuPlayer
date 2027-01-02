package app.pluuu.player.views

import app.pluuu.kit.AddonLibrary
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.ImageShape
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinPerson
import app.pluuu.player.core.AppModel
import app.pluuu.player.core.Shelf
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.FrameKind
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalRow
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.Mascot
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.ProgressLine
import app.pluuu.player.design.SectionTitle
import app.pluuu.player.design.Sheet
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.Words
import app.pluuu.player.design.entering
import app.pluuu.player.design.rounded
import app.pluuu.player.design.shape
import app.pluuu.player.design.themedFrame
import coil3.compose.AsyncImage

val LocalApp = staticCompositionLocalOf<AppModel> { error("Kein App-Modell") }
val LocalClient = compositionLocalOf<JellyfinClient> { error("Nicht angemeldet") }
val LocalOpen = staticCompositionLocalOf<(Route) -> Unit> { {} }

/** Maße, die sich zwischen Sofa und Hand unterscheiden. */
class Metrics(val posterWidth: Dp, val landscapeWidth: Dp, val personWidth: Dp, val spacing: Dp, val edge: Dp, val top: Dp)

private val hand = Metrics(118.dp, 218.dp, 84.dp, 16.dp, 18.dp, 8.dp)
private val sofa = Metrics(118.dp, 214.dp, 92.dp, 20.dp, 30.dp, 24.dp)
val metrics: Metrics @Composable get() = if (LocalIsTv.current) sofa else hand

/** Bild vom Server, das den angebotenen Platz füllt. Fehlt es, zeigt sich die Figur. */
@Composable
fun RemoteImage(url: Any?, modifier: Modifier = Modifier, fits: Boolean = false, onMissing: () -> Unit = {}) {
    var isMissing by remember(url) { mutableStateOf(url == null) }
    Box(modifier.then(if (fits) Modifier else Modifier.background(LocalTheme.current.colors.surface.color)), Alignment.Center) {
        if (isMissing) {
            if (!fits) Mascot(64.dp, isAlive = false)
        } else AsyncImage(url, null, Modifier.fillMaxSize(), contentScale = if (fits) ContentScale.Fit else ContentScale.Crop, onError = {
            isMissing = true
            onMissing()
        })
    }
}

/**
 * Kachel mit Bild, Titel und Fortschritt. Führt zur Detailseite, langes Drücken zeigt weitere Möglichkeiten.
 * @param onChoose Was ein Druck stattdessen tut, zum Beispiel sofort abspielen.
 */
@Composable
fun ItemCard(item: JellyfinItem, modifier: Modifier = Modifier, shape: ImageShape = ImageShape.Poster, order: Int = 0, onChoose: ((JellyfinItem) -> Unit)? = null) {
    val (app, client, open) = Triple(LocalApp.current, LocalClient.current, LocalOpen.current)
    val theme = LocalTheme.current
    var showsMenu by remember { mutableStateOf(false) }
    val title = if (item.kind == ItemKind.Episode) item.seriesName ?: item.title else item.title
    val subtitle = if (item.kind == ItemKind.Episode) listOfNotNull(item.episodeLabel, item.title).joinToString(" · ") else item.productionYear?.toString()
    val choose = { if (onChoose != null) onChoose(item) else open(Route.of(item)) }
    Column(modifier.entering(order), Arrangement.spacedBy(8.dp)) {
        Pressable(
            choose, onLongClick = { showsMenu = true }, label = listOfNotNull(title, subtitle, if (onChoose == null) null else "sofort abspielen").joinToString(", "), shape = theme.spec.frame.shape(14f), focusScale = 1.08f,
        ) {
            Box(Modifier.fillMaxWidth().aspectRatio(if (shape == ImageShape.Poster) 2f / 3 else 16f / 9).themedFrame()) {
                RemoteImage(app.downloads.image(item.id, shape == ImageShape.Landscape) ?: client.imageUrl(item, shape, if (shape == ImageShape.Poster) 400 else 640), Modifier.fillMaxSize())
                item.userData?.playedPercentage?.takeIf { it > 0 && it < 100 }?.let {
                    ProgressLine((it / 100).toFloat(), Modifier.align(Alignment.BottomCenter).padding(start = 10.dp, end = 10.dp, bottom = if (theme.spec.frame == FrameKind.Drip) 20.dp else 10.dp))
                }
                if (item.isPlayed) Box(
                    Modifier.align(Alignment.TopEnd).padding(7.dp).size(25.dp).background(theme.colors.accent.color, Capsule).border(2.dp, theme.outline, Capsule), Alignment.Center,
                ) { Icon(Symbols.Check, 14.dp, theme.colors.accent.text) }
                if (onChoose == null && item.isFavorite) Box(
                    Modifier.align(Alignment.TopStart).padding(7.dp).size(25.dp).background(theme.colors.accent.color, Capsule).border(2.dp, theme.outline, Capsule), Alignment.Center,
                ) { Icon(Symbols.Heart, 14.dp, theme.colors.accent.text) }
                if (onChoose != null) Box(
                    Modifier.align(Alignment.TopStart).padding(7.dp).size(31.dp).background(theme.colors.accent.color, Capsule).border(2.dp, theme.outline, Capsule), Alignment.Center,
                ) { Icon(Symbols.Play, 17.dp, theme.colors.accent.text) }
            }
        }
        // Auch der Titel reagiert auf Tippen, die Fernbedienung wählt aber nur das Bild aus.
        Column(
            Modifier.pointerInput(item) {
                detectTapGestures(onLongPress = { showsMenu = true }) { choose() }
            },
        ) {
            Words(title, size = 13.sp, weight = FontWeight.ExtraBold, lines = 1)
            if (subtitle != null) Words(subtitle, size = 11.5.sp, weight = FontWeight.SemiBold, opacity = 0.75f, lines = 1)
        }
    }
    if (showsMenu) ItemMenu(item) { showsMenu = false }
}

@Composable
internal fun ItemMenu(item: JellyfinItem, onClose: () -> Unit) = Sheet(onClose, 380.dp) {
    val (app, open) = LocalApp.current to LocalOpen.current
    @Composable
    fun entry(symbol: String, text: String, action: () -> Unit) = Pressable(
        {
            onClose()
            action()
        },
        Modifier.fillMaxWidth(), shape = rounded(10f), focusScale = 1.01f,
    ) {
        Row(Modifier.fillMaxWidth().padding(12.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
            Icon(symbol, 20.dp)
            Words(text, size = 16.sp, weight = FontWeight.Bold)
        }
    }
    Column {
        Words(item.title, Modifier.padding(12.dp, 4.dp, 12.dp, 8.dp), 18.sp, FontWeight.Black, lines = 2)
        if (item.isPlayable) entry(Symbols.Play, if (item.resumeSeconds > 5) "Weiterschauen" else "Abspielen") { app.play(item) }
        if (item.isPlayable && item.resumeSeconds > 5) entry(Symbols.Retry, "Von vorn") { app.play(item, fromBeginning = true) }
        entry(Symbols.Info, "Infos") { open(Route.of(item)) }
        if (item.kind != ItemKind.Collection || item.isList) entry(if (item.isFavorite) Symbols.HeartLine else Symbols.Heart, if (item.isFavorite) "Aus den Favoriten nehmen" else "Zu den Favoriten") {
            app.setFavorite(!item.isFavorite, item)
        }
        if (item.canBePlayed) {
            entry(if (item.isPlayed) Symbols.EyeLine else Symbols.Eye, if (item.isPlayed) "Als ungesehen markieren" else "Als gesehen markieren") { app.setPlayed(!item.isPlayed, item) }
            if (item.isPlayable && !AddonLibrary.owns(item.id) && app.downloads[item.id] == null) entry(Symbols.DownloadLine, "Herunterladen") { app.download(item) }
        }
    }
}

/** Überschrift und darunter eine Reihe mit Kacheln. */
@Composable
fun ItemRow(title: String, items: List<JellyfinItem>, isWide: Boolean = false, onChoose: ((JellyfinItem) -> Unit)? = null) {
    val metrics = metrics
    // Nennt ein Server denselben Titel zweimal, stürzte die Liste sonst ab.
    val shown = remember(items) { items.distinctBy { it.id } }
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        SectionTitle(title, Modifier.padding(horizontal = metrics.edge).entering(x = (-40).dp, y = 0.dp))
        LazyRow(
            Modifier.focusRestorer(), contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(metrics.spacing),
        ) {
            itemsIndexed(shown, { _, item -> item.id }) { index, item ->
                CompositionLocalProvider(LocalRow provides title) {
                    ItemCard(item, Modifier.width(if (isWide) metrics.landscapeWidth else metrics.posterWidth), if (isWide) ImageShape.Landscape else ImageShape.Poster, index, onChoose)
                }
            }
        }
    }
}

@Composable
fun ShelfRow(shelf: Shelf) = ItemRow(shelf.title(LocalTheme.current.spec.words), shelf.items, shelf.isWide)

@Composable
fun posterColumns(): GridCells = GridCells.Adaptive(if (LocalIsTv.current) 112.dp else 104.dp)

/** Schauspieler in runden Bildern. */
@Composable
fun CastRow(people: List<JellyfinPerson>, title: String = LocalTheme.current.spec.words.cast) {
    val (metrics, client, open) = Triple(metrics, LocalClient.current, LocalOpen.current)
    val theme = LocalTheme.current
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        SectionTitle(title, Modifier.padding(horizontal = metrics.edge).entering(x = (-40).dp, y = 0.dp))
        LazyRow(
            Modifier.focusRestorer(), contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(metrics.spacing),
        ) {
            itemsIndexed(people, { index, person -> "${person.id}-$index" }) { index, person ->
                Column(Modifier.width(metrics.personWidth).entering(index), Arrangement.spacedBy(6.dp), Alignment.CenterHorizontally) {
                    Pressable({ open(Route.Person(person)) }, label = listOfNotNull(person.name, person.role).joinToString(", "), shape = Capsule) {
                        RemoteImage(client.imageUrl(person, 240), Modifier.size(metrics.personWidth).background(theme.colors.surface.color, Capsule).themedCircle())
                    }
                    Words(person.name.orEmpty(), size = 12.5.sp, weight = FontWeight.ExtraBold, lines = 1)
                    if (!person.role.isNullOrEmpty()) Words(person.role!!, size = 11.sp, weight = FontWeight.SemiBold, opacity = 0.75f, lines = 1)
                }
            }
        }
    }
}

@Composable
private fun Modifier.themedCircle(): Modifier {
    val theme = LocalTheme.current
    return this.then(Modifier.border(theme.outlineWidth.dp, theme.outline, Capsule)).then(Modifier.clipCircle())
}
