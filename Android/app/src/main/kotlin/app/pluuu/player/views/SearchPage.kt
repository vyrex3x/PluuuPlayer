package app.pluuu.player.views

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.rememberTextFieldState
import androidx.compose.foundation.text.input.setTextAndPlaceCursorAtEnd
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.pluuu.kit.CatalogException
import app.pluuu.kit.CatalogPage
import app.pluuu.kit.ImageShape
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinPerson
import app.pluuu.kit.SearchRanking
import app.pluuu.kit.TitleQuery
import app.pluuu.kit.TitleSort
import app.pluuu.kit.find
import app.pluuu.kit.lists
import app.pluuu.player.core.Category
import app.pluuu.player.core.Formats
import app.pluuu.player.core.attempt
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.EmptyView
import app.pluuu.player.design.FailureView
import app.pluuu.player.design.Field
import app.pluuu.player.design.Flow
import app.pluuu.player.design.Label
import app.pluuu.player.design.LocalInk
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.SectionTitle
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ThemedPanel
import app.pluuu.player.design.Words
import app.pluuu.player.design.rounded
import app.pluuu.player.design.textStyle
import app.pluuu.player.design.themedFrame
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.delay

/** Suche in drei Stufen: ohne Eingabe Ideen, beim Tippen Vorschläge, nach der Eingabetaste alle Treffer. */
@Composable
fun SearchPage() {
    val (app, client, open) = Triple(LocalApp.current, LocalClient.current, LocalOpen.current)
    val focus = LocalFocusManager.current
    val input = rememberTextFieldState()
    // Eingabe, zu der alle Treffer als Raster zu sehen sind. Tippt man weiter, kommen wieder die Vorschläge.
    var spreadFor by rememberSaveable { mutableStateOf("") }
    var hits by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    var people by remember { mutableStateOf<List<JellyfinPerson>>(emptyList()) }
    var ideas by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    // Eingabe, zu der die Treffer gehören.
    var finished by remember { mutableStateOf("") }
    var correction by remember { mutableStateOf<String?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }
    var retry by remember { mutableIntStateOf(0) }
    val query = input.text.trim().toString()

    LaunchedEffect(client) {
        app.titles.open(client)
        // Manche Server haben noch keine persönlichen Vorschläge. Dann zeigt die App die am besten bewerteten Titel.
        ideas = attempt { client.suggestions() }?.takeIf { it.isNotEmpty() } ?: attempt { client.titles(TitleQuery(listOf("Movie", "Series"), sort = TitleSort.Rating), limit = 12) }.orEmpty()
    }
    // Treffer aus dem Katalog, nur mit „Erweiterte Suche & Entdecken“
    var global by remember { mutableStateOf<CatalogPage?>(null) }
    var globalFailure by remember { mutableStateOf<String?>(null) }
    var globalFor by remember { mutableStateOf("") }
    LaunchedEffect(query, app.catalog.isOn, retry) {
        if (!app.catalog.isOn || query.isEmpty()) return@LaunchedEffect
        delay(350)
        try {
            global = app.catalog.search(query)
            globalFailure = null
        } catch (error: CatalogException) {
            global = null
            globalFailure = error.message
        }
        globalFor = query
    }
    // Treffer aus Add-ons, nur wenn welche eingetragen sind
    var added by remember { mutableStateOf<List<JellyfinItem>>(emptyList()) }
    var addedFor by remember { mutableStateOf("") }
    val hasAddons = !app.addons.isEmpty
    LaunchedEffect(query, app.addons.installed, retry) {
        if (!hasAddons || query.isEmpty()) return@LaunchedEffect
        delay(450)
        added = app.addons.search(query)
        addedFor = query
    }
    LaunchedEffect(query, retry) {
        failure = null
        correction = null
        if (query.isEmpty()) {
            hits = emptyList()
            people = emptyList()
            finished = ""
            return@LaunchedEffect
        }
        // Die gemerkte Titelliste antwortet sofort, der Server ergänzt kurz darauf.
        hits = app.titles.matches(query)
        delay(320)
        try {
            val persons = async { attempt { client.people(query) }.orEmpty() }
            val lists = listOf("BoxSet", "Playlist").map { type -> async { attempt { client.lists(type, query, 12) }.orEmpty() } }
            val found = client.find(query) + lists.flatMap { it.await() }
            hits = SearchRanking.ranked(found + hits.filter { known -> found.none { it.id == known.id } }, query)
            people = persons.await().filter { it.primaryImageTag != null }
            if (hits.isEmpty()) correction = app.titles.correction(query)
            finished = query
        } catch (error: Exception) {
            if (error is CancellationException) throw error
            failure = Formats.errorText(error)
        }
    }
    val scope = app.searchScope
    // Treffer im gewählten Bereich.
    val shown = remember(hits, scope) {
        if (scope == null) hits else {
            val anime = (hits + app.titles.items).filter { it.isAnime }.map { it.id }.toSet()
            hits.filter { scope.includes(it, anime) }
        }
    }
    // Was der Katalog kennt und nicht schon als Treffer aus der Bibliothek dasteht.
    val beyond = remember(hits, scope, global, globalFor == query) {
        val ids = hits.map { it.id }.toSet()
        val numbers = hits.mapNotNull { hit -> hit.providerIds.orEmpty().entries.firstOrNull { it.key.equals("tmdb", ignoreCase = true) }?.value?.let { "${if (hit.kind == ItemKind.Movie) "movie" else "tv"}-$it" } }.toSet()
        global?.takeIf { globalFor == query }?.items.orEmpty().filter { item ->
            // Serien bleiben auch dann stehen, wenn Jellyfin sie kennt: Dort gibt es oft nur einzelne Folgen, hier alle.
            (!item.isMovie || item.itemId !in ids && item.key !in numbers) && when (scope) {
                Category.Movies -> item.isMovie && !item.isAnime
                Category.Series -> !item.isMovie && !item.isAnime
                Category.Anime -> item.isAnime
                else -> true
            }
        }
    }
    val waitsForCatalog = app.catalog.isOn && query.isNotEmpty() && globalFor != query
    val globalRow: @Composable () -> Unit = {
        val problem = globalFailure
        if (waitsForCatalog) Box(Modifier.fillMaxWidth().padding(20.dp), Alignment.Center) { BusyRing() }
        else if (problem != null) Box(Modifier.padding(horizontal = metrics.edge)) { Label(Symbols.Info, problem) }
        else if (beyond.isNotEmpty()) CatalogRowView("Weltweit gefunden", beyond, global?.episode, if (global?.hasMore == true || beyond.size > 12) ({ open(Route.CatalogList("„$query“", null, query)) }) else null)
    }
    val waitsForAddons = hasAddons && query.isNotEmpty() && addedFor != query
    val fitting = if (addedFor != query) emptyList() else added.filter { item ->
        when (scope) {
            Category.Movies -> item.kind == ItemKind.Movie && !item.isAnime
            Category.Series -> item.kind == ItemKind.Series && !item.isAnime
            Category.Anime -> item.isAnime
            else -> true
        }
    }
    val addonRow: @Composable () -> Unit = {
        if (waitsForAddons && !waitsForCatalog) Box(Modifier.fillMaxWidth().padding(20.dp), Alignment.Center) { BusyRing() } else if (fitting.isNotEmpty()) AddonRowView("Aus deinen Add-ons", fitting)
    }
    fun use(term: String) {
        input.setTextAndPlaceCursorAtEnd(term)
        spreadFor = ""
    }
    fun showAll() {
        app.searches.add(query)
        spreadFor = query
        focus.clearFocus()
    }

    Column(Modifier.fillMaxSize().imePadding()) {
        Field(
            input, "Filme, Serien, Schauspieler, Genres", Modifier.padding(horizontal = metrics.edge, vertical = 6.dp).fillMaxWidth().widthIn(max = 720.dp), KeyboardOptions(imeAction = ImeAction.Search),
            ::showAll, symbol = Symbols.Search, hasClear = true,
        )
        LazyRow(contentPadding = PaddingValues(horizontal = metrics.edge, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            items(listOf(null, Category.Movies, Category.Series, Category.Anime)) { area -> ThemedButton(area?.title ?: "Alles", { app.searchScope = area }, isProminent = scope == area, label = "In ${area?.title ?: "allem"} suchen") }
        }
        when {
            query.isEmpty() -> PosterGrid(ideas, {}) {
                if (app.searches.terms.isNotEmpty()) item("zuletzt", { GridItemSpan(maxLineSpan) }) {
                    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Row(horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
                            SectionTitle(LocalTheme.current.spec.words.recent)
                            Pressable(app.searches::clear) { Words("Löschen", Modifier.padding(6.dp), 14.sp, FontWeight.Bold) }
                        }
                        Flow { app.searches.terms.forEach { term -> ThemedButton(term, { use(term) }, symbol = Symbols.History) } }
                    }
                }
                if (app.titles.genres.isNotEmpty()) item("genres", { GridItemSpan(maxLineSpan) }) { Genres(app.titles.genres, "Stöbern") { open(Route.Genre(it)) } }
                if (ideas.isNotEmpty()) item("ideen", { GridItemSpan(maxLineSpan) }) { SectionTitle(LocalTheme.current.spec.words.ideas) }
                titles(ideas)
            }
            failure != null && hits.isEmpty() -> Centered { FailureView(failure!!) { retry++ } }
            finished == query && shown.isEmpty() && (people.isEmpty() || scope != null) && (!app.catalog.isOn || !waitsForCatalog && globalFailure == null && beyond.isEmpty()) && !waitsForAddons && fitting.isEmpty() -> Centered {
                EmptyView(if (scope == null) "Zu „$query“ gibt es auf dem Server nichts." else "Zu „$query“ gibt es unter „${scope.title}“ nichts.") {
                    Flow {
                        if (scope != null && hits.isNotEmpty()) ThemedButton("Überall suchen", { app.searchScope = null }, isProminent = true)
                        correction?.let { ThemedButton("Meintest du „$it“?", { use(it) }, isProminent = true) }
                        if (app.wishes.isConnected) ThemedButton("„$query“ wünschen", { open(Route.WishList("„$query“ wünschen", null, query)) }, isProminent = correction == null, symbol = Symbols.Plus)
                    }
                }
            }
            spreadFor == query -> PosterGrid(shown, {}) {
                titles(shown)
                if (app.catalog.isOn) item("weltweit", { GridItemSpan(maxLineSpan) }) { globalRow() }
                if (hasAddons) item("addons", { GridItemSpan(maxLineSpan) }) { addonRow() }
            }
            else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(top = 8.dp, bottom = 36.dp), verticalArrangement = Arrangement.spacedBy(20.dp)) {
                if (shown.isNotEmpty()) item("vorschläge") {
                    ThemedPanel(Modifier.padding(horizontal = metrics.edge).widthIn(max = 720.dp), 8.dp) {
                        Column {
                            for (item in shown.take(7)) {
                                Suggestion(item, query) {
                                    app.searches.add(item.seriesName ?: item.title)
                                    open(Route.of(item))
                                }
                                Box(Modifier.fillMaxWidth().height(1.dp).background(LocalInk.current.copy(alpha = 0.15f)))
                            }
                            Pressable(::showAll, Modifier.fillMaxWidth(), focusScale = 1.01f) { Box(Modifier.fillMaxWidth().padding(12.dp), Alignment.Center) { Label(Symbols.Search, "Alle Treffer für „$query“") } }
                        }
                    }
                } else if (finished != query && failure == null && !app.catalog.isOn && !hasAddons) item("lädt") { Box(Modifier.fillMaxWidth().padding(30.dp), Alignment.Center) { BusyRing() } }
                if (app.catalog.isOn) item("weltweit") { globalRow() }
                if (hasAddons) item("addons") { addonRow() }
                if (finished == query && app.wishes.isConnected) item("wünschen") {
                    Box(Modifier.padding(horizontal = metrics.edge)) { ThemedButton("Nicht dabei? „$query“ wünschen", { open(Route.WishList("„$query“ wünschen", null, query)) }, symbol = Symbols.Plus) }
                }
                val genres = SearchRanking.matches(app.titles.genres.map { JellyfinItem(it, it) }, query, 12).map { it.title }
                if (genres.isNotEmpty()) item("genres") { Box(Modifier.padding(horizontal = metrics.edge)) { Genres(genres, "Genres") { open(Route.Genre(it)) } } }
                if (people.isNotEmpty() && scope == null) item("personen") { CastRow(people, "Personen") }
            }
        }
    }
}

@Composable
private fun Genres(genres: List<String>, title: String, onOpen: (String) -> Unit) = Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
    SectionTitle(title)
    LazyRow(contentPadding = PaddingValues(vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) { items(genres, { it }) { genre -> ThemedButton(genre, { onOpen(genre) }) } }
}

@Composable
private fun Suggestion(item: JellyfinItem, query: String, onOpen: () -> Unit) = Pressable(onOpen, Modifier.fillMaxWidth(), label = item.title, shape = rounded(10f), focusScale = 1.01f) {
    val client = LocalClient.current
    Row(Modifier.fillMaxWidth().padding(8.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        RemoteImage(client.imageUrl(item, ImageShape.Poster, 200), Modifier.size(42.dp, 62.dp).themedFrame(6f))
        Column(Modifier.weight(1f)) {
            val start = item.title.indexOf(query, ignoreCase = true)
            // Was schon getippt ist, steht blass da. So springt der Rest ins Auge.
            if (start < 0) Words(item.title, size = 15.5.sp, weight = FontWeight.ExtraBold, lines = 1) else BasicText(
                buildAnnotatedString {
                    append(item.title)
                    addStyle(SpanStyle(color = LocalInk.current.copy(alpha = 0.6f)), start, start + query.length)
                },
                style = textStyle(15.5.sp, FontWeight.ExtraBold), maxLines = 1, overflow = TextOverflow.Ellipsis,
            )
            val kind = when (item.type) {
                "Series" -> "Serie"
                "BoxSet" -> "Sammlung"
                "Playlist" -> "Playlist"
                "Episode" -> listOfNotNull(item.seriesName, item.episodeLabel).joinToString(" · ")
                else -> "Film"
            }
            Words(listOfNotNull(kind, item.productionYear?.toString()).joinToString(" · "), size = 12.5.sp, weight = FontWeight.SemiBold, opacity = 0.75f, lines = 1)
        }
    }
}
