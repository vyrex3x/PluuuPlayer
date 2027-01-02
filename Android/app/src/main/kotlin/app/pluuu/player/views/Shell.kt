package app.pluuu.player.views

import app.pluuu.player.core.AddonShelf
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.SnapshotStateList
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat
import app.pluuu.kit.CatalogItem
import app.pluuu.kit.CatalogPlace
import app.pluuu.kit.DiscoverItem
import app.pluuu.kit.DiscoverRow
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinPerson
import app.pluuu.kit.TrackerService
import app.pluuu.kit.WishItem
import app.pluuu.player.core.AppModel
import app.pluuu.player.core.Category
import app.pluuu.player.core.HomeModel
import app.pluuu.player.core.WishRow
import app.pluuu.player.design.AskDialog
import app.pluuu.player.design.Backdrop
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.FocusMemory
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LocalFocusMemory
import app.pluuu.player.design.LocalInk
import app.pluuu.player.design.LocalIsStill
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalMascot
import app.pluuu.player.design.LocalOwnKeyboard
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.MascotCorner
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.Words
import app.pluuu.player.design.isLively
import app.pluuu.player.design.shape
import app.pluuu.player.player.PlayerScreen
import kotlin.math.abs
import kotlinx.coroutines.delay

fun Modifier.clipCircle(): Modifier = clip(Capsule)

/** Eine Seite in der Mediathek. */
sealed interface Route {
    val title: String
    /** true: Das Bild der Seite reicht bis unter die Statusleiste. */
    val bleeds: Boolean get() = false

    data class Root(val area: Area) : Route { override val title get() = area.title }
    data class Detail(val item: JellyfinItem) : Route {
        override val title get() = item.title
        override val bleeds get() = true
    }
    data class Folder(val item: JellyfinItem) : Route { override val title get() = item.title }
    data class Channel(val item: JellyfinItem) : Route { override val title get() = item.title }
    data class Genre(val name: String) : Route { override val title get() = name }
    data class Person(val person: JellyfinPerson) : Route { override val title get() = person.name ?: "Person" }
    data class Settings(val page: SettingsPage) : Route { override val title get() = page.title }
    data object Remote : Route { override val title = "Fernbedienung" }
    data object Recordings : Route { override val title = "Aufnahmen" }
    data object Wishes : Route { override val title = "Wünsche" }
    data object TraktLibrary : Route { override val title = "Trakt-Bibliothek" }
    data class Catalog(val item: CatalogItem, val place: CatalogPlace? = null) : Route {
        override val title get() = item.title
        override val bleeds get() = true
    }
    data class CatalogList(override val title: String, val row: String?, val term: String = "") : Route
    data class AddonList(val shelf: AddonShelf) : Route { override val title get() = shelf.title }
    data class WishList(override val title: String, val row: WishRow?, val term: String = "") : Route
    data class WishDetail(val item: WishItem) : Route {
        override val title get() = item.title
        override val bleeds get() = true
    }
    data class DiscoverList(val service: TrackerService, val row: DiscoverRow?, val term: String = "") : Route { override val title get() = row?.title ?: "„$term“ bei $service" }
    data class DiscoverDetail(val item: DiscoverItem) : Route {
        override val title get() = item.title
        override val bleeds get() = true
    }

    companion object {
        fun of(item: JellyfinItem): Route = when (item.kind) {
            ItemKind.Collection -> Folder(item)
            ItemKind.Channel -> Channel(item)
            else -> Detail(item)
        }
    }
}

enum class Area(val title: String, val category: Category? = null) {
    Home("Start"), Movies("Filme", Category.Movies), Series("Serien", Category.Series), Anime("Anime", Category.Anime), Live("Live-TV", Category.Live), Favorites("Favoriten", Category.Favorites), Folders("Ordner"),
    Library("Mediathek"), Discover("Erkunden"), Together("Verbinden"), Downloads("Downloads"), Search("Suche"), Settings("Einstellungen")
}

/** Merkt sich für jeden Bereich, wo man war. */
class Navigator {
    var area by mutableStateOf(Area.Home)
        private set
    private val stacks = mutableMapOf<Area, SnapshotStateList<Route>>()
    /** Woher die nächste Seite kommt: 1 vorwärts, -1 zurück, 2 und -2 bei einem anderen Bereich. */
    var direction = 0
        private set

    /** Bereich, aus dem man in die Einstellungen kam. Dorthin führt „Zurück“. */
    private var before = Area.Home
    private val aside = setOf(Area.Settings, Area.Together)

    private val memories = mutableMapOf<String, FocusMemory>()
    fun memory(route: Route) = memories.getOrPut("$area-$route") { FocusMemory() }

    val stack: SnapshotStateList<Route> get() = stacks.getOrPut(area) { mutableStateListOf(Route.Root(area)) }
    val canGoBack: Boolean get() = stack.size > 1 || area != Area.Home

    fun open(area: Area) {
        // Ein zweiter Druck auf denselben Bereich führt an seinen Anfang zurück.
        if (area == this.area) {
            direction = -1
            if (stack.size > 1) stack.removeRange(1, stack.size)
            return
        }
        direction = if (area > this.area) 2 else -2
        if (this.area !in aside) before = this.area
        this.area = area
    }

    fun push(route: Route) {
        direction = 1
        stack.add(route)
    }

    fun back() {
        if (stack.size > 1) {
            direction = -1
            stack.removeAt(stack.lastIndex)
            memory(stack.last()).recall()
        } else if (area != Area.Home) open(if (area in aside) before else Area.Home)
    }
}

/** Oberste Ansicht: Anmeldung oder Mediathek, darüber Auswahlfenster und der Player. */
@Composable
fun RootView(app: AppModel, isStill: Boolean, isInPicture: Boolean, askForNotifications: () -> Unit) {
    val theme = app.theme
    val request = app.playRequest
    val window = (LocalContext.current as android.app.Activity).window
    LaunchedEffect(theme.colors.background) {
        WindowCompat.getInsetsController(window, window.decorView).isAppearanceLightStatusBars = !theme.colors.background.isDark
        window.decorView.setBackgroundColor(theme.colors.background.color.toArgb())
    }
    CompositionLocalProvider(
        LocalApp provides app, LocalTheme provides theme, LocalMascot provides app.mascot, LocalIsTv provides app.codecs.isTv, LocalIsStill provides (isStill || request != null),
        LocalInk provides theme.colors.background.text, LocalOwnKeyboard provides ((app.settings.ownKeyboard ?: (app.settings.usesOwnKeyboard || app.codecs.isTv)) && (app.codecs.isTv || LocalConfiguration.current.smallestScreenWidthDp < 600)),
    ) {
        Box(Modifier.fillMaxSize()) {
            Backdrop(theme, isStill || request != null)
            val client = app.client
            if (client == null) LoginView() else CompositionLocalProvider(LocalClient provides client) {
                key(client) { Shell(askForNotifications) }
                app.sourceRequest?.let { SourcePicker(it) }
                if (app.updates.isOffered) AskDialog(
                    "Version ${app.updates.release?.version.orEmpty()} ist da", "Die App lädt sie von GitHub. Danach fragt dich das Gerät, ob es sie installieren soll.", "Aktualisieren", { app.updates.isOffered = false }, app.updates::install,
                )
                // Wer das Fenster schließt, wartet nicht mehr.
                app.catalog.current?.takeIf { !it.isOver || it.failure != null }?.let { search -> CatalogSearchDialog(search) { app.catalog.close() } }
                app.markRequest?.let { request ->
                    AskDialog(
                        if (request.isPlayed) "Als gesehen markieren?" else "Als ungesehen markieren?", "Das gilt für alle Folgen: ${request.title}. Gemerkte Stellen gehen dabei verloren.",
                        if (request.isPlayed) "Gesehen" else "Ungesehen", { app.markRequest = null },
                    ) { app.mark(request) }
                }
                app.handover?.let { HandoverDialog(it) }
            }
            if (request != null) CompositionLocalProvider(LocalIsStill provides isStill) { PlayerScreen(app, request, isInPicture) { app.playRequest = null } }
            else app.message?.let {
                Words(it, Modifier.align(Alignment.BottomCenter).navigationBarsPadding().padding(24.dp, 96.dp).background(Color.Black.copy(alpha = 0.86f), Capsule).padding(20.dp, 12.dp), color = Color.White, weight = FontWeight.Bold)
            }
        }
    }
}

@Composable
private fun Shell(askForNotifications: () -> Unit) {
    val app = LocalApp.current
    val isTv = LocalIsTv.current
    val navigator = remember { Navigator() }
    val holder = rememberSaveableStateHolder()
    val home = remember { HomeModel(requireNotNull(app.client)) }
    LaunchedEffect(Unit) { app.downloads.offline.sync() }
    LaunchedEffect(Unit) { app.updates.look() }
    LaunchedEffect(Unit) {
        app.connect.places.collect { place -> navigator.open(if (place == "GoToSearch") Area.Search else if (place == "GoToSettings") Area.Settings else Area.Home) }
    }
    val openRemote = {
        navigator.open(Area.Together)
        if (navigator.stack.last() != Route.Remote) navigator.push(Route.Remote)
    }
    val openParty = { navigator.open(Area.Together) }
    LaunchedEffect(app.downloads.activeCount > 0) { if (app.downloads.activeCount > 0) askForNotifications() }
    BackHandler(navigator.canGoBack) { navigator.back() }
    // Zählt Tastendrücke. So unterscheidet sich, ob jemand selbst in die Leiste ging oder Android die Auswahl nur dort abgelegt hat.
    val keys = remember { IntArray(1) }
    BoxWithConstraints(
        Modifier.fillMaxSize().onPreviewKeyEvent {
            if (it.type == KeyEventType.KeyDown) keys[0]++
            false
        },
    ) {
        val hasRoom = isTv || maxWidth >= 700.dp
        var isWide by remember { mutableStateOf(hasRoom) }
        val isWatching = app.playRequest != null
        var hasWatched by remember { mutableStateOf(false) }
        // Der Player dreht das Handy ins Querformat. Die Seite darunter bleibt solange, wie sie ist. Sonst baute sie sich um und verlöre dabei ihre
        // Stelle, und wer aus der Mediathek kam, landete nach dem Film woanders.
        LaunchedEffect(hasRoom, isWatching) {
            if (isWatching) {
                hasWatched = true
                return@LaunchedEffect
            }
            // Nach dem Film dreht sich das Handy erst noch zurück.
            if (hasWatched) delay(2000)
            hasWatched = false
            isWide = hasRoom
        }
        // Klappt man ein Gerät zusammen, gibt es die einzelnen Kategorien unten nicht mehr.
        LaunchedEffect(isWide) {
            if (!isWide && navigator.area in setOf(Area.Movies, Area.Series, Area.Anime, Area.Live, Area.Favorites, Area.Folders)) navigator.open(Area.Library)
            if (isWide && navigator.area == Area.Library) navigator.open(Area.Movies)
        }
        var isInMenu by remember { mutableStateOf(false) }
        val content = @Composable { modifier: Modifier ->
            val route = navigator.stack.last()
            val focus = remember { FocusRequester() }
            var hasFocus by remember { mutableStateOf(false) }
            // Am Fernseher liegt die Auswahl beim Start, nach dem Öffnen und Schließen einer Seite und nach dem Film im Inhalt, nicht in der Leiste.
            val isPlaying = app.playRequest != null
            var hasPlayed by remember { mutableStateOf(false) }
            if (isTv) LaunchedEffect(route, isPlaying) {
                if (isPlaying) hasPlayed = true
                if (isPlaying || !hasPlayed && abs(navigator.direction) == 2) return@LaunchedEffect
                val memory = navigator.memory(route)
                if (hasPlayed) memory.recall()
                hasPlayed = false
                val before = keys[0]
                delay(250)
                repeat(60) { attempt ->
                    if (hasFocus || isInMenu && keys[0] != before) {
                        memory.wanted = null
                        return@LaunchedEffect
                    }
                    // Erst darf das zuletzt Ausgewählte sich melden. Danach gewinnt das Oberste, sonst wäre es das am weitesten links.
                    if (memory.wanted == null || attempt > 15) runCatching { focus.requestFocus(FocusDirection.Down) }
                    delay(120)
                }
            }
            val isLively = isLively()
            CompositionLocalProvider(LocalOpen provides { route -> navigator.push(route) }, LocalSearch provides { category ->
                app.searchScope = category
                navigator.open(Area.Search)
            }) {
                AnimatedContent(
                    route, if (isTv) modifier.focusRequester(focus).onFocusChanged { hasFocus = it.hasFocus }.focusGroup() else modifier,
                    transitionSpec = {
                        val direction = navigator.direction
                        val enter = fadeIn(tween(220))
                        val slide = spring<IntOffset>(0.8f, Spring.StiffnessMediumLow)
                        when {
                            !isLively -> enter
                            direction == 1 || direction == -1 -> enter + slideInHorizontally(slide) { it / 6 * direction }
                            else -> enter + slideInVertically(slide) { it / 14 * (direction / 2) }
                        } togetherWith fadeOut(tween(90))
                    },
                    contentKey = { "${navigator.area}-$it" }, label = "Seite",
                ) { shown ->
                    holder.SaveableStateProvider("${shown.hashCode()}-$shown".take(300)) {
                        CompositionLocalProvider(LocalFocusMemory provides if (isTv) remember { navigator.memory(shown) } else null) { PageView(shown, navigator, home, isWide) }
                    }
                }
            }
        }
        if (isTv) {
            // Aufgeklappt liegt die Leiste über der Seite. Schöbe sie die Seite beiseite, müsste ein Fire TV Stick alles ständig neu anordnen.
            content(Modifier.fillMaxSize().padding(start = 72.dp))
            Sidebar(navigator) { isInMenu = it }
            // Am Fernseher nur zum Lesen, sonst käme die Fernbedienung ihr in die Quere.
            if (app.party.isActive) Row(Modifier.align(Alignment.TopEnd).padding(24.dp, 18.dp).background(LocalTheme.current.colors.surface.color, Capsule).padding(16.dp, 7.dp)) {
                Words("Watch Party ${app.party.code} · ${app.party.members.size} dabei", size = 13.sp, weight = FontWeight.Black, color = LocalTheme.current.colors.surface.text)
            }
        } else if (isWide) Row {
            Sidebar(navigator) {}
            Column(Modifier.weight(1f).fillMaxHeight()) {
                content(Modifier.weight(1f).fillMaxWidth())
                TogetherBar(openRemote, openParty, Modifier.align(Alignment.CenterHorizontally))
            }
        } else Column {
            content(Modifier.weight(1f).fillMaxWidth())
            TogetherBar(openRemote, openParty, Modifier.align(Alignment.CenterHorizontally))
            BottomBar(navigator)
        }
    }
}

/** Titel, Knopf zum Zurückgehen und darunter der Inhalt der Seite. */
@Composable
private fun PageView(route: Route, navigator: Navigator, home: HomeModel, isWide: Boolean) {
    val (metrics, isTv) = metrics to LocalIsTv.current
    val isRoot = route is Route.Root
    if (route == Route.Remote) {
        // Ohne verbundenes Gerät wäre die Fernbedienung leer, zum Beispiel nach „Hier weiterschauen“.
        val isGone = LocalApp.current.connect.target == null
        LaunchedEffect(isGone) { if (isGone && navigator.stack.last() == Route.Remote) navigator.back() }
    }
    val back = @Composable { modifier: Modifier ->
        val theme = LocalTheme.current
        Pressable({ navigator.back() }, modifier, label = "Zurück", shape = Capsule) {
            Box(Modifier.size(42.dp).background(if (route.bleeds) Color.Black.copy(alpha = 0.72f) else theme.colors.surface.color, Capsule), Alignment.Center) {
                Icon(Symbols.Back, 24.dp, if (route.bleeds) Color.White else theme.colors.surface.text)
            }
        }
    }
    if (route.bleeds) Box(Modifier.fillMaxSize()) {
        RouteContent(route, home, navigator, isWide)
        // Am Fernseher gibt es dafür die Zurück-Taste.
        if (!isTv) back(Modifier.statusBarsPadding().padding(metrics.edge, 8.dp))
    } else Column(Modifier.fillMaxSize().then(if (isTv) Modifier.padding(top = metrics.top) else Modifier.statusBarsPadding())) {
        Row(Modifier.padding(metrics.edge, 8.dp, metrics.edge, 10.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
            if (!isRoot && !isTv) back(Modifier)
            Words(route.title, Modifier.weight(1f), if (isRoot) 31.sp else 25.sp, FontWeight.Black, lines = 1)
            if (isRoot && !isWide && navigator.area != Area.Together) Pressable({ navigator.open(Area.Together) }, label = Area.Together.title, shape = Capsule) {
                Icon(Symbols.Cast, 26.dp, modifier = Modifier.padding(8.dp))
            }
            if (isRoot && !isWide && navigator.area != Area.Settings) Pressable({ navigator.open(Area.Settings) }, label = Area.Settings.title, shape = Capsule) {
                Icon(symbol(Area.Settings), 26.dp, modifier = Modifier.padding(8.dp))
            }
        }
        Box(Modifier.weight(1f)) { RouteContent(route, home, navigator, isWide) }
    }
}

@Composable
private fun RouteContent(route: Route, home: HomeModel, navigator: Navigator, isWide: Boolean) {
    when (route) {
        is Route.Root -> when (route.area) {
            Area.Home -> HomePage(home, isWide, { navigator.openFigure() }) { category ->
                if (isWide) navigator.open(Area.entries.first { it.category == category }) else {
                    LibraryHub.selected = category
                    navigator.open(Area.Library)
                }
            }
            Area.Library -> LibraryHub()
            Area.Folders -> FoldersPage()
            Area.Discover -> DiscoverScreen()
            Area.Together -> TogetherPage()
            Area.Downloads -> DownloadsPage()
            Area.Search -> SearchPage()
            Area.Settings -> SettingsRoot()
            else -> route.area.category?.let { CategoryPage(it) }
        }
        is Route.Detail -> DetailPage(route.item)
        is Route.Folder -> FolderPage(route.item)
        is Route.Channel -> ChannelPage(route.item)
        is Route.Genre -> GenrePage(route.name)
        is Route.Person -> PersonPage(route.person)
        is Route.Settings -> SettingsContent(route.page)
        Route.Remote -> RemotePage()
        Route.Recordings -> RecordingsPage()
        Route.Wishes -> WishesPage()
        Route.TraktLibrary -> TraktLibraryPage()
        is Route.Catalog -> CatalogDetailPage(route.item, route.place)
        is Route.CatalogList -> CatalogListPage(route)
        is Route.AddonList -> AddonListPage(route.shelf)
        is Route.WishList -> WishListPage(route)
        is Route.WishDetail -> WishDetailPage(route.item)
        is Route.DiscoverList -> DiscoverListPage(route)
        is Route.DiscoverDetail -> DiscoverDetailPage(route.item)
    }
}

private fun Navigator.openFigure() {
    open(Area.Settings)
    if (stack.last() != Route.Settings(SettingsPage.Figure)) push(Route.Settings(SettingsPage.Figure))
}

@Composable
private fun symbol(area: Area): String {
    val symbols = LocalTheme.current.spec.areas
    return when (area) {
        Area.Home -> symbols.home
        Area.Folders, Area.Library -> symbols.libraries
        Area.Discover -> Symbols.Compass
        Area.Together -> Symbols.Cast
        Area.Downloads -> Symbols.Download
        Area.Search -> symbols.search
        Area.Settings -> symbols.settings
        else -> area.category!!.symbol
    }
}

private val wideAreas = listOf(Area.Home, Area.Movies, Area.Series, Area.Anime, Area.Live, Area.Favorites, Area.Folders, Area.Discover, Area.Together, Area.Downloads, Area.Search, Area.Settings)
/** Unten ist auf dem Handy nur für fünf Platz. Die Einstellungen öffnet dort das Zahnrad oben rechts. */
private val narrowAreas = listOf(Area.Home, Area.Library, Area.Discover, Area.Downloads, Area.Search)

/** Leiste mit allen Bereichen und der Figur. Am Fernseher klappt sie auf, sobald man hineingeht. */
@Composable
private fun Sidebar(navigator: Navigator, onFocus: (Boolean) -> Unit) {
    val theme = LocalTheme.current
    val isTv = LocalIsTv.current
    var hasFocus by remember { mutableStateOf(false) }
    val isOpen = !isTv || hasFocus
    val width by animateDpAsState(if (isOpen) 196.dp else 72.dp, spring(0.8f, Spring.StiffnessMediumLow), label = "Leiste")
    val selected = remember { FocusRequester() }
    val index = wideAreas.indexOf(navigator.area).coerceAtLeast(0)
    // Alle Einträge müssen am Fernseher ohne Scrollen zu sehen sein.
    val tall = if (isTv) 34.dp else 46.dp
    val gap = if (isTv) 3.dp else 4.dp
    val top by animateDpAsState((tall + gap) * index, spring(0.65f, Spring.StiffnessMediumLow), label = "Markierung")
    Column(
        Modifier.width(width).fillMaxHeight().background(theme.colors.surface.color.copy(alpha = if (isTv && hasFocus) 0.97f else 0.82f)).statusBarsPadding().navigationBarsPadding()
            .onFocusChanged {
                hasFocus = it.hasFocus
                onFocus(it.hasFocus)
            }.focusProperties { onEnter = { selected.requestFocus() } }.focusGroup().padding(horizontal = 12.dp),
    ) {
        Box(Modifier.padding(top = if (isTv) 18.dp else 12.dp, bottom = 8.dp).height(if (isTv) 60.dp else 92.dp)) {
            MascotCorner(if (isOpen && !isTv) 92.dp else 50.dp, { navigator.openFigure() }, isFocusable = !isTv)
        }
        CompositionLocalProvider(LocalInk provides theme.colors.surface.text) {
            Box(Modifier.verticalScroll(rememberScrollState())) {
                // Die Markierung liegt hinter den Einträgen und rutscht vom alten zum neuen Bereich.
                Box(
                    Modifier.offset(y = top).fillMaxWidth().height(tall).background(theme.colors.accent.color, theme.buttonShape.shape)
                        .then(if (theme.hasThickOutlines) Modifier.border(2.dp, theme.outline, theme.buttonShape.shape) else Modifier),
                )
                Column(verticalArrangement = Arrangement.spacedBy(gap)) {
                    for (area in wideAreas) {
                        val isSelected = area == navigator.area
                        val color = if (isSelected) theme.colors.accent.text else theme.colors.surface.text
                        Pressable(
                            { navigator.open(area) }, Modifier.fillMaxWidth().height(tall).then(if (isSelected) Modifier.focusRequester(selected) else Modifier).semantics { this.selected = isSelected },
                            label = area.title, shape = theme.buttonShape.shape, focusScale = 1.03f,
                        ) {
                            Row(Modifier.fillMaxSize().padding(horizontal = 13.dp), Arrangement.spacedBy(14.dp), Alignment.CenterVertically) {
                                Icon(symbol(area), 22.dp, color)
                                if (isOpen) {
                                    Words(area.title, Modifier.weight(1f), 14.5.sp, if (isSelected) FontWeight.Black else FontWeight.Bold, color, lines = 1)
                                    if (area == Area.Downloads) Badge()
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Badge(modifier: Modifier = Modifier) {
    val count = LocalApp.current.downloads.activeCount
    val highlight = LocalTheme.current.colors.highlight
    if (count > 0) Words("$count", modifier.background(highlight.color, Capsule).padding(6.dp, 1.dp), 11.sp, FontWeight.Black, highlight.text)
}

/** Auf dem Handy fünf Bereiche unten. */
@Composable
private fun BottomBar(navigator: Navigator) {
    val theme = LocalTheme.current
    CompositionLocalProvider(LocalInk provides theme.colors.surface.text) {
        BoxWithConstraints(Modifier.fillMaxWidth().background(theme.colors.surface.color.copy(alpha = 0.94f)).navigationBarsPadding().padding(8.dp, 6.dp)) {
            val wide = maxWidth / narrowAreas.size
            val left by animateDpAsState(wide * narrowAreas.indexOf(navigator.area).coerceAtLeast(0), spring(0.65f, Spring.StiffnessMediumLow), label = "Markierung")
            if (navigator.area in narrowAreas) Box(
                Modifier.offset(x = left + (wide - 56.dp) / 2).size(56.dp, 32.dp).background(theme.colors.accent.color, theme.buttonShape.shape)
                    .then(if (theme.hasThickOutlines) Modifier.border(2.dp, theme.outline, theme.buttonShape.shape) else Modifier),
            )
            Row {
                for (area in narrowAreas) {
                    val isSelected = area == navigator.area
                    Pressable({ navigator.open(area) }, Modifier.weight(1f).semantics { selected = isSelected }, label = area.title) {
                        Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                            Box(Modifier.height(32.dp), Alignment.Center) {
                                Icon(symbol(area), 22.dp, if (isSelected) theme.colors.accent.text else theme.colors.surface.text)
                                if (area == Area.Downloads) Badge(Modifier.align(Alignment.TopEnd).offset(x = 14.dp))
                            }
                            Spacer(Modifier.height(2.dp))
                            Words(area.title, size = 11.sp, weight = if (isSelected) FontWeight.Black else FontWeight.Bold, lines = 1)
                        }
                    }
                }
            }
        }
    }
}
