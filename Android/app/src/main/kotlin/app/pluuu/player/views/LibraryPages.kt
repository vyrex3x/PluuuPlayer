package app.pluuu.player.views

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridScope
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.focusRestorer
import androidx.compose.ui.layout.layout
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.FilterChoices
import app.pluuu.kit.ImageShape
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinPerson
import app.pluuu.kit.TitleFilter
import app.pluuu.kit.TitlePager
import app.pluuu.kit.TitleQuery
import app.pluuu.kit.TitleSort
import app.pluuu.kit.TitleText
import app.pluuu.kit.WatchState
import app.pluuu.player.core.Category
import app.pluuu.player.core.FolderModel
import app.pluuu.player.core.Formats
import app.pluuu.player.core.HomeModel
import app.pluuu.player.core.ListChoice
import app.pluuu.player.core.Shelf
import app.pluuu.player.core.ShelfKind
import app.pluuu.player.core.attempt
import app.pluuu.player.core.favoriteShelves
import app.pluuu.player.core.title
import app.pluuu.player.core.withFreshStates
import app.pluuu.player.design.BusyMascot
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.ChoiceDialog
import app.pluuu.player.design.EmptyView
import app.pluuu.player.design.Flow
import app.pluuu.player.design.FailureView
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.Mascot
import app.pluuu.player.design.MascotCorner
import app.pluuu.player.design.MascotMessage
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.SectionTitle
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.Words
import app.pluuu.player.design.entering
import app.pluuu.player.design.rounded
import app.pluuu.player.design.shape
import app.pluuu.player.design.themedFrame
import kotlin.math.abs
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

private val pageEnd = 36.dp

@Composable
fun Centered(content: @Composable () -> Unit) = Box(Modifier.fillMaxSize(), Alignment.Center) { content() }

// Startseite

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomePage(model: HomeModel, isWide: Boolean, onFigure: () -> Unit, onCategory: (Category) -> Unit) {
    val (app, client) = LocalApp.current to LocalClient.current
    val scope = rememberCoroutineScope()
    var isRefreshing by remember { mutableStateOf(false) }
    LaunchedEffect(app.libraryVersion) { model.load(app.libraryVersion) }
    // Nach dem Schauen kennt der Dienst die neue Stelle, sobald er die letzte Meldung hat.
    LaunchedEffect(app.libraryVersion, app.resume.services) { app.resume.load(client, app.libraryVersion) }
    // Oben die Reihe der Dienste. Was dort steht, muss darunter nicht noch einmal stehen.
    val shelves = model.shelves?.let { all ->
        val own = app.resume.shelf
        val known = own?.items.orEmpty().map { it.id }.toSet()
        listOfNotNull(own) + all.mapNotNull { shelf ->
            if (shelf.kind != ShelfKind.Resume) shelf else shelf.copy(items = shelf.items.filter { it.id !in known }.map(app.resume::apply)).takeIf { it.items.isNotEmpty() }
        }
    }
    LaunchedEffect(app.catalog.isOn) { app.catalog.load() }
    LaunchedEffect(app.libraryVersion) { app.addons.load() }
    // Nur mit „Entdecken“ steht hier auch, was ein Herz hat.
    var favorites by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    LaunchedEffect(app.catalog.isOn, app.libraryVersion) {
        if (!app.catalog.isOn) return@LaunchedEffect
        val filter = TitleFilter(onlyFavorites = true)
        attempt { listOf("Movie", "Series").flatMap { client.titles(TitleQuery(listOf(it), filter = filter), limit = 40) } }?.let { favorites = it }
    }
    // Steht eine Reihe aus dem Katalog schon als Mediathek auf dem Server, reicht die.
    val names = model.shelves.orEmpty().map { TitleText.plain(it.name) }
    val catalog = if (app.catalog.isOn) app.catalog.shelves.filter { shelf -> names.none { it.endsWith(TitleText.plain(shelf.title)) } } else emptyList()
    val open = LocalOpen.current
    if (shelves == null) return Centered { model.failure?.let { text -> FailureView(text) { scope.launch { model.load(app.libraryVersion, isForced = true) } } } ?: BusyMascot() }
    val list = @Composable {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = pageEnd), verticalArrangement = Arrangement.spacedBy(18.dp)) {
            // Auf großen Bildschirmen sitzt die Figur oben in der Leiste.
            if (!isWide) item("figur") { MascotCorner(88.dp, onFigure, Modifier.padding(horizontal = metrics.edge)) }
            if (!isWide) item("kategorien") { CategoryTiles(onCategory) }
            items(shelves, { it.id }) { ShelfRow(it) }
            if (app.catalog.isOn && favorites.isNotEmpty()) item("favoriten") { ItemRow("Favoriten", favorites) }
            items(catalog, { "katalog-${it.id}" }) { shelf -> CatalogRowView(shelf.title, shelf.items) { open(Route.CatalogList(shelf.title, shelf.id)) } }
            items(app.addons.shelves, { "addon-${it.id}" }) { shelf -> AddonRowView(shelf.title, shelf.items, if (shelf.catalog == null) null else ({ open(Route.AddonList(shelf)) })) }
            if (!model.isComplete) item("lädt") { Box(Modifier.fillMaxWidth().padding(20.dp), Alignment.Center) { BusyRing() } }
            else if (shelves.isEmpty() && catalog.isEmpty() && app.addons.shelves.isEmpty()) item("leer") { Box(Modifier.fillMaxWidth(), Alignment.Center) { EmptyView("Auf dem Server gibt es noch keine Filme oder Serien.") } }
        }
    }
    if (LocalIsTv.current) list() else PullToRefreshBox(isRefreshing, {
        scope.launch {
            isRefreshing = true
            model.load(app.libraryVersion, isForced = true)
            app.resume.load(client, app.libraryVersion, isForced = true)
            app.addons.load(isForced = true)
            isRefreshing = false
        }
    }) { list() }
}

/** Vier Kategorien als große Knöpfe auf der Startseite. */
@Composable
private fun CategoryTiles(onCategory: (Category) -> Unit) = Row(Modifier.padding(horizontal = metrics.edge, vertical = 4.dp), Arrangement.spacedBy(10.dp)) {
    val theme = LocalTheme.current
    Category.entries.filter { it != Category.Favorites }.forEachIndexed { index, category ->
        Pressable({ onCategory(category) }, Modifier.weight(1f).entering(index), label = category.title, shape = theme.spec.frame.shape(14f)) {
            Column(
                Modifier.fillMaxWidth().themedFrame().background(theme.colors.surface.color).padding(vertical = 13.dp), Arrangement.spacedBy(6.dp), Alignment.CenterHorizontally,
            ) {
                Icon(category.symbol, 28.dp, theme.colors.accent.color)
                Words(category.title, size = 12.5.sp, weight = FontWeight.ExtraBold, color = theme.colors.surface.text, lines = 1)
            }
        }
    }
}

// Mediathek auf dem Handy

/** Umschalter zwischen den Kategorien. „Ordner" zeigt die Mediatheken so, wie sie auf dem Server angelegt sind. */
object LibraryHub {
    var selected by mutableStateOf<Category?>(Category.Movies)
}

@Composable
fun LibraryHub() = Column(Modifier.fillMaxSize()) {
    val state = rememberLazyListState()
    // Die gewählte Kategorie rückt ganz ins Bild.
    LaunchedEffect(LibraryHub.selected) { state.animateScrollToItem((Category.entries.indexOf(LibraryHub.selected).takeIf { it >= 0 } ?: Category.entries.size).let { if (it < 2) 0 else it - 1 }) }
    LazyRow(state = state, contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        items(Category.entries + null) { category ->
            ThemedButton(category?.title ?: "Ordner", { LibraryHub.selected = category }, isProminent = category == LibraryHub.selected, symbol = category?.symbol ?: Symbols.Folder)
        }
    }
    Box(Modifier.weight(1f)) { LibraryHub.selected?.let { CategoryPage(it) } ?: FoldersPage() }
}

// Kategorien

@Composable
fun CategoryPage(category: Category) {
    if (category == Category.Live) return LiveTvPage()
    if (category == Category.Favorites) return FavoritesPage()
    val (app, client) = LocalApp.current to LocalClient.current
    val model = remember(category, client) { app.model(category, client) }
    LaunchedEffect(model, app.libraryVersion) { model.open(app.libraryVersion) }
    PosterGrid(model.items, model::loadMore) {
        val type = when (category) {
            Category.Movies -> "Movie"
            Category.Series -> "Episode"
            else -> null
        }
        item("filter", { GridItemSpan(maxLineSpan) }) { 
            val search = LocalSearch.current
            Bleeding {
                Column {
                    FilterBar(model.choice, model.choices.copy(genres = emptyList()), model::show) {
                        item("suchen") { ThemedButton("Suchen", { search(category) }, symbol = Symbols.Search, label = "In ${category.title} suchen") }
                        if (type != null) item("zufällig") { ShuffleButton(null, listOf(type)) }
                    }
                    Genres(model.genres, model.choice.genre) { model.show(model.choice.copy(genre = it)) }
                }
            }
        }
        if (!model.choice.isFiltered) items(model.shelves.size, { "reihe-${model.shelves[it].id}" }, { GridItemSpan(maxLineSpan) }) { Bleeding { ShelfRow(model.shelves[it]) } }
        item("titel", { GridItemSpan(maxLineSpan) }) { SectionTitle(model.choice.genre ?: "Alle ${category.title}") }
        titles(model.items)
        item("stand", { GridItemSpan(maxLineSpan) }) {
            Box(Modifier.fillMaxWidth().padding(vertical = 20.dp), Alignment.Center) {
                val failure = model.failure
                if (failure != null) FailureView(failure, retry = model::loadMore) else if (!model.isFinished) BusyRing() else if (model.items.isEmpty()) EmptyView(
                    if (model.choice.filter.isActive) NOTHING else if (category == Category.Anime) "Die App erkennt Anime am Genre oder Schlagwort „Anime“ oder an einer Mediathek mit „Anime“ im Namen."
                    else "Hier gibt es auf dem Server noch nichts.",
                )
            }
        }
    }
}

/** Reicht über den Rand des Rasters hinaus, damit Reihen bis zur Kante laufen. */
@Composable
private fun Bleeding(content: @Composable () -> Unit) {
    val edge = metrics.edge
    Box(Modifier.layoutWider(edge)) { content() }
}

private fun Modifier.layoutWider(edge: Dp) = this.then(
    Modifier.layout { measurable, constraints ->
        val extra = edge.roundToPx() * 2
        val placeable = measurable.measure(constraints.copy(minWidth = constraints.maxWidth + extra, maxWidth = constraints.maxWidth + extra))
        layout(constraints.maxWidth, placeable.height) { placeable.place(-extra / 2, 0) }
    },
)

private const val NOTHING = "Dazu passt hier nichts. Mit „Zurücksetzen“ siehst du wieder alles."

/** Öffnet die Suche, die nur in diesem Bereich sucht. */
val LocalSearch = staticCompositionLocalOf<(Category) -> Unit> { {} }

@Composable
private fun Genres(genres: List<String>, genre: String?, onChoose: (String?) -> Unit) =
    LazyRow(Modifier.focusRestorer(), contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        item("alle") { ThemedButton("Alle", { onChoose(null) }, isProminent = genre == null) }
        items(genres, { it }) { name -> ThemedButton(name, { onChoose(name) }, isProminent = genre == name) }
    }

private enum class FilterMenu { Sort, Watched, Genre, Era, Rating }

/** Sortierung und Filter über einer Liste. [more]: weitere Knöpfe am Ende. */
@Composable
private fun FilterBar(choice: ListChoice, choices: FilterChoices, onChange: (ListChoice) -> Unit, more: LazyListScope.() -> Unit) {
    var opened by remember { mutableStateOf<FilterMenu?>(null) }
    val filter = choice.filter
    LazyRow(Modifier.focusRestorer(), contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        fun menu(kind: FilterMenu, title: String, symbol: String, purpose: String, isOn: Boolean) = item(kind.name) { ThemedButton(title, { opened = kind }, isProminent = isOn, symbol = symbol, label = "$purpose: $title", place = purpose) }
        menu(FilterMenu.Sort, choice.sort.title, Symbols.Sort, "Sortieren nach", false)
        item("umgekehrt") {
            ThemedButton(null, { onChange(choice.copy(isReversed = !choice.isReversed)) }, isProminent = choice.isReversed, symbol = if (choice.isReversed) Symbols.ChevronUp else Symbols.ChevronDown, label = "Umgekehrte Reihenfolge")
        }
        menu(FilterMenu.Watched, if (filter.watched == WatchState.All) "Gesehen?" else filter.watched.title, Symbols.Eye, "Nach Stand filtern", filter.watched != WatchState.All)
        // Weiter vorn als die übrigen Filter, sonst läge es auf dem Handy außerhalb des Bildes.
        if (filter.isActive || choices.genres.isNotEmpty() && choice.genre != null)
            item("zurück") { ThemedButton("Zurücksetzen", { onChange(choice.copy(filter = TitleFilter(), genre = if (choices.genres.isEmpty()) choice.genre else null)) }, symbol = Symbols.Close) }
        item("favoriten") {
            ThemedButton("Favoriten", { onChange(choice.copy(filter = filter.copy(onlyFavorites = !filter.onlyFavorites))) }, isProminent = filter.onlyFavorites, symbol = if (filter.onlyFavorites) Symbols.Heart else Symbols.HeartLine, label = "Nur Favoriten")
        }
        if (choices.genres.isNotEmpty()) menu(FilterMenu.Genre, choice.genre ?: "Genre", Symbols.Masks, "Nach Genre filtern", choice.genre != null)
        if (choices.eras.isNotEmpty()) menu(FilterMenu.Era, filter.era?.title ?: "Jahr", Symbols.Calendar, "Nach Jahr filtern", filter.era != null)
        if (choices.ratings.isNotEmpty()) menu(FilterMenu.Rating, filter.rating ?: "Altersfreigabe", Symbols.People, "Nach Altersfreigabe filtern", filter.rating != null)
        more()
    }
    val close = { opened = null }
    fun choose(wanted: ListChoice) {
        close()
        onChange(wanted)
    }
    when (opened) {
        FilterMenu.Sort -> ChoiceDialog("Sortieren nach", TitleSort.entries, choice.sort, { it.title }, close) { choose(choice.copy(sort = it)) }
        FilterMenu.Watched -> ChoiceDialog("Was möchtest du sehen?", WatchState.entries, filter.watched, { it.title }, close) { choose(choice.copy(filter = filter.copy(watched = it))) }
        FilterMenu.Genre -> ChoiceDialog("Genre", listOf(null) + choices.genres, choice.genre, { it ?: "Alle" }, close) { choose(choice.copy(genre = it)) }
        FilterMenu.Era -> ChoiceDialog("Jahr", listOf(null) + choices.eras, filter.era, { it?.title ?: "Alle" }, close) { choose(choice.copy(filter = filter.copy(era = it))) }
        FilterMenu.Rating -> ChoiceDialog("Altersfreigabe", listOf(null) + choices.ratings, filter.rating, { it ?: "Alle" }, close) { choose(choice.copy(filter = filter.copy(rating = it))) }
        null -> {}
    }
}

/** Alles mit einem Herz, dazu die Playlists und Sammlungen des Servers. */
@Composable
private fun FavoritesPage() {
    val (app, client) = LocalApp.current to LocalClient.current
    var shelves by remember { mutableStateOf<List<Shelf>?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    LaunchedEffect(app.libraryVersion, attempt) {
        failure = null
        try {
            shelves = client.favoriteShelves()
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
    }
    val shown = shelves ?: return Centered { failure?.let { text -> FailureView(text) { attempt++ } } ?: BusyMascot() }
    if (shown.isEmpty()) return Centered { MascotMessage("Noch keine Favoriten", "Halte ein Plakat gedrückt oder drück auf der Seite eines Films das Herz.") }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = pageEnd), verticalArrangement = Arrangement.spacedBy(18.dp)) { items(shown, { it.id }) { ShelfRow(it) } }
}

@Composable
fun PosterGrid(items: List<*>, onNearEnd: () -> Unit, content: LazyGridScope.() -> Unit) {
    val state = rememberLazyGridState()
    val isNearEnd by remember { derivedStateOf { (state.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0) >= state.layoutInfo.totalItemsCount - 14 } }
    // Schon vor dem Ende nachladen, dann merkt man beim Scrollen nichts davon.
    LaunchedEffect(isNearEnd, items.size) { if (isNearEnd && items.isNotEmpty()) onNearEnd() }
    LazyVerticalGrid(
        posterColumns(), Modifier.fillMaxSize(), state, PaddingValues(metrics.edge, 4.dp, metrics.edge, pageEnd), horizontalArrangement = Arrangement.spacedBy(metrics.spacing),
        verticalArrangement = Arrangement.spacedBy(metrics.spacing), content = content,
    )
}

fun LazyGridScope.titles(items: List<JellyfinItem>) = itemsIndexed(items.distinctBy { it.id }, { _, item -> item.id }) { index, item -> ItemCard(item, order = index % 8) }

// Seiten, die nur aus einem Raster bestehen

@Composable
private fun GridPage(emptyMessage: String, next: suspend (Int) -> List<JellyfinItem>) {
    var items by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    var isFinished by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf<String?>(null) }
    var request by remember { mutableIntStateOf(1) }
    var done by remember { mutableIntStateOf(0) }
    LaunchedEffect(request) {
        if (isFinished || done == request) return@LaunchedEffect
        try {
            // Ändert sich die Mediathek beim Blättern, kann ein Titel doppelt kommen.
            val fresh = next(items.size).filter { new -> items.none { it.id == new.id } }
            items = items + fresh
            isFinished = fresh.isEmpty()
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
        done = request
    }
    // Nach dem Anschauen stimmen die Häkchen wieder.
    val (app, client) = LocalApp.current to LocalClient.current
    var version by remember { mutableIntStateOf(app.libraryVersion) }
    LaunchedEffect(app.libraryVersion) {
        if (version == app.libraryVersion) return@LaunchedEffect
        version = app.libraryVersion
        val before = items
        val fresh = client.withFreshStates(before)
        if (items.take(before.size) == before) items = fresh + items.drop(before.size)
    }
    fun more() {
        if (done != request || isFinished) return
        failure = null
        request++
    }
    if (items.isEmpty()) return Centered { failure?.let { text -> FailureView(text, retry = ::more) } ?: if (isFinished) EmptyView(emptyMessage) else BusyMascot() }
    PosterGrid(items, ::more) {
        titles(items)
        if (!isFinished) item("stand", { GridItemSpan(maxLineSpan) }) {
            Box(Modifier.fillMaxWidth().padding(20.dp), Alignment.Center) { failure?.let { text -> FailureView(text, retry = ::more) } ?: BusyRing() }
        }
    }
}

/** Raster mit allen Titeln einer Mediathek, Sammlung oder Wiedergabeliste. */
@Composable
fun FolderPage(folder: JellyfinItem) {
    val (app, client) = LocalApp.current to LocalClient.current
    val scope = rememberCoroutineScope()
    val model = remember(folder.id, client) { FolderModel(folder, client, scope) }
    LaunchedEffect(model, app.libraryVersion) { model.open(app.libraryVersion) }
    if (model.items.isEmpty() && !model.isFinished && !model.choice.isFiltered) return Centered { model.failure?.let { text -> FailureView(text, retry = model::loadMore) } ?: BusyMascot() }
    PosterGrid(model.items, model::loadMore) {
        if (folder.isList) item("knöpfe", { GridItemSpan(maxLineSpan) }) {
            Flow(12.dp) {
                val playable = model.items.filter { it.isPlayable }
                if (playable.isNotEmpty()) {
                    ThemedButton("Alle abspielen", { app.playAll(playable) }, isProminent = true, symbol = Symbols.Play)
                    ThemedButton("Zufällig", { app.playAll(playable.shuffled()) }, symbol = Symbols.Wand)
                }
                FavoriteButton(folder)
            }
        }
        if (!folder.isPlaylist) item("filter", { GridItemSpan(maxLineSpan) }) {
            Bleeding { FilterBar(model.choice, model.choices, model::show) { if (!folder.isList) item("zufällig") { ShuffleButton(folder.id, listOf("Movie", "Episode", "Video")) } } }
        }
        titles(model.items)
        item("stand", { GridItemSpan(maxLineSpan) }) {
            Box(Modifier.fillMaxWidth().padding(vertical = 20.dp), Alignment.Center) {
                val failure = model.failure
                if (failure != null) FailureView(failure, retry = model::loadMore) else if (!model.isFinished) BusyRing()
                else if (model.items.isEmpty()) EmptyView(if (model.choice.isFiltered) NOTHING else "Dieser Ordner ist leer.")
            }
        }
    }
}

@Composable
fun GenrePage(genre: String) {
    val client = LocalClient.current
    val pager = remember(genre) { TitlePager(listOf(TitleQuery(listOf("Movie", "Series"), genre = genre, sort = TitleSort.Rating))) }
    GridPage("Zu diesem Genre gibt es auf dem Server nichts.") { pager.next(client::titles) }
}

@Composable
fun PersonPage(person: JellyfinPerson) = LocalClient.current.let { client ->
    GridPage("Auf dem Server gibt es nichts weiter mit ${person.name ?: "dieser Person"}.") { if (it > 0) emptyList() else client.titles(person) }
}

/** Die Mediatheken so, wie sie auf dem Server angelegt sind. */
@Composable
fun FoldersPage() {
    val (client, open) = LocalClient.current to LocalOpen.current
    var libraries by remember { mutableStateOf<List<JellyfinItem>?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    LaunchedEffect(attempt) {
        failure = null
        try {
            libraries = client.libraries().filter { it.isVideoLibrary }
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
    }
    val shown = libraries ?: return Centered { failure?.let { text -> FailureView(text) { attempt++ } } ?: BusyMascot() }
    LazyVerticalGrid(
        GridCells.Adaptive(if (LocalIsTv.current) 200.dp else 160.dp), Modifier.fillMaxSize(), contentPadding = PaddingValues(metrics.edge, 6.dp, metrics.edge, pageEnd),
        horizontalArrangement = Arrangement.spacedBy(metrics.spacing), verticalArrangement = Arrangement.spacedBy(metrics.spacing),
    ) { itemsIndexed(shown, { _, item -> item.id }) { index, library -> LibraryCard(library, index) { open(Route.Folder(library)) } } }
}

@Composable
private fun LibraryCard(library: JellyfinItem, number: Int, onOpen: () -> Unit) {
    val client = LocalClient.current
    val theme = LocalTheme.current
    val url = client.imageUrl(library, ImageShape.Landscape, 700)
    var posters by remember { mutableStateOf<List<String>?>(null) }
    // Hat eine Mediathek kein eigenes Bild, zeigt ihre Kachel Plakate daraus.
    LaunchedEffect(library.id) { if (url == null) posters = attempt { client.titles(library, limit = 8).items.mapNotNull { client.imageUrl(it, ImageShape.Poster, 400) }.take(3) }.orEmpty() }
    Column(Modifier.entering(number), Arrangement.spacedBy(8.dp)) {
        Pressable(onOpen, label = library.title, shape = theme.spec.frame.shape(14f), focusScale = 1.08f) {
            Box(Modifier.fillMaxWidth().aspectRatio(16f / 9).themedFrame(), Alignment.Center) {
                if (url != null) RemoteImage(url, Modifier.fillMaxSize()) else {
                    Box(Modifier.fillMaxSize().background(listOf(theme.colors.highlight, theme.colors.accent, theme.colors.surface)[number % 3].color))
                    val shown = posters.orEmpty()
                    if (shown.isEmpty()) Mascot(70.dp, isAlive = false)
                    // Bis zu drei Plakate, aufgefächert wie Spielkarten.
                    shown.forEachIndexed { index, poster ->
                        val place = index - (shown.size - 1) / 2f
                        RemoteImage(
                            poster, Modifier.offset((place * 44).dp, (14 + 6 * abs(place)).dp).rotate(place * 11).size(62.dp, 93.dp).clip(rounded(7f)).border(2.dp, theme.outline, rounded(7f)),
                        )
                    }
                }
            }
        }
        Words(library.title, size = 14.sp, weight = FontWeight.ExtraBold, lines = 1)
    }
}
