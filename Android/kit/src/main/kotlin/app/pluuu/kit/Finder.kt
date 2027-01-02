package app.pluuu.kit

import java.text.Normalizer
import kotlin.math.abs
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope

/** Bringt Titel und Eingaben auf dieselbe Form, damit „Naruto: Shippūden“ und „naruto shippuden“ gleich sind. */
object TitleText {
    fun words(text: String): List<String> = SearchRanking.folded(Normalizer.normalize(text, Normalizer.Form.NFKC)).replace("ß", "ss")
        // Apostrophe trennen kein Wort: „Schindler's“ ist dasselbe wie „Schindlers“.
        .filterNot { it in "'’‘`´" }.map { if (it.isLetterOrDigit()) it else ' ' }.joinToString("").split(' ').filter { it.isNotEmpty() }

    fun plain(text: String): String = words(text).joinToString(" ")
}

/**
 * Eine Eingabe wie „Naruto S2E3“, „Naruto 1x02“, „Naruto Folge 27“ oder „Naruto Staffel 1 Folge 2“, in Titel und Folge zerlegt.
 * @param season Ohne Staffel ist es die durchgezählte Nummer, wie bei Anime üblich.
 */
data class EpisodeTerm(val title: String, val season: Int?, val number: Int) {
    companion object {
        private val withSeason = listOf(
            "(.+?) s0*([0-9]{1,2}) ?e0*([0-9]{1,4})", "(.+?) 0*([0-9]{1,2})x0*([0-9]{1,4})", "(.+?) (?:staffel|season) 0*([0-9]{1,2}) (?:folge|episode|ep) 0*([0-9]{1,4})",
        ).map(::Regex)

        // „Blade Runner 2049“ und „1917“ sind Titel. Eine Zahl allein zählt deshalb nur bis drei Stellen als Folge.
        private val counted = listOf("(.+?) (?:folge|episode|ep) 0*([0-9]{1,4})", "(.+?) 0*([0-9]{1,3})").map(::Regex)

        fun read(input: String): EpisodeTerm? {
            val text = TitleText.plain(input)
            for (pattern in withSeason) pattern.matchEntire(text)?.destructured?.let { (title, season, number) -> if (number.toInt() > 0) return EpisodeTerm(title, season.toInt(), number.toInt()) }
            for (pattern in counted) pattern.matchEntire(text)?.destructured?.let { (title, number) -> if (number.toInt() > 0) return EpisodeTerm(title, null, number.toInt()) }
            return null
        }
    }
}

/** Durchgezählte Nummern der Folgen einer Serie, wie sie bei Anime üblich sind. */
object EpisodeCount {
    /** Kennung der Folge und ihre Nummer. Fehlt vorher eine Folge, ist ab dort nichts mehr sicher, dann bleibt es leer. Geraten wird nicht. */
    fun numbers(episodes: List<JellyfinItem>): Map<String, Int> {
        val found = mutableMapOf<String, Int>()
        var before = 0
        var expected = 1
        for ((season, items) in episodes.filter { (it.parentIndexNumber ?: 1) > 0 && (it.indexNumber ?: 0) > 0 }.groupBy { it.parentIndexNumber ?: 1 }.toSortedMap()) {
            if (season != expected) break
            val known = items.mapNotNull { it.indexNumber }.distinct().sorted()
            // Manche Server zählen auch in der zweiten Staffel einfach weiter.
            val offset = if (known.first() == before + 1) 0 else before
            var complete = 0
            while (complete < known.size && known[complete] + offset == before + complete + 1) complete++
            for (item in items) item.indexNumber?.plus(offset)?.takeIf { it <= before + complete }?.let { found[item.id] = it }
            if (complete < known.size) break
            before += complete
            expected++
        }
        return found
    }
}

private val databases = setOf("imdb", "tmdb", "tvdb", "anidb", "anilist")
private fun ids(item: JellyfinItem) = item.providerIds.orEmpty().filterValues { !it.isNullOrEmpty() }.map { (name, id) -> name.lowercase() to id!!.lowercase() }.filter { it.first in databases }.toMap()
private fun names(item: JellyfinItem) = listOfNotNull(item.name, item.originalTitle).map(TitleText::plain).filter { it.isNotEmpty() }.toSet()

/** Ob es wirklich derselbe Film oder dieselbe Serie ist. Kennungen entscheiden, ohne sie Titel und Jahr. Nur ähnlich reicht nicht. */
fun JellyfinItem.isSameTitle(other: JellyfinItem): Boolean {
    if (kind != other.kind) return false
    val (own, their) = ids(this) to ids(other)
    val shared = own.keys intersect their.keys
    if (shared.isNotEmpty()) return shared.any { own[it] == their[it] }
    if ((names(this) intersect names(other)).isEmpty()) return false
    // Gleichnamige Filme gibt es viele, dort muss das Jahr stimmen.
    val (year, otherYear) = productionYear to other.productionYear
    return if (year != null && otherYear != null) abs(year - otherYear) <= (if (kind == ItemKind.Movie) 0 else 1) else kind != ItemKind.Movie
}

private suspend fun <T> orNull(work: suspend () -> T): T? = try {
    work()
} catch (_: JellyfinException) {
    null
}

/** Alle Dateien und Quellen eines Titels. Hat er selbst keine, sucht die App denselben Titel in den anderen Mediatheken. */
suspend fun JellyfinClient.files(item: JellyfinItem, profile: DeviceProfile): List<JellyfinMediaSource> {
    val failure = try {
        versions(item.id, profile).takeIf { it.isNotEmpty() }?.let { return it }
        null
    } catch (error: JellyfinException) {
        if (!error.isNotPlayable) throw error
        error
    }
    if (AddonLibrary.owns(item.id)) return if (failure != null) throw failure else emptyList()
    val found = twins(item).take(4).flatMap { other -> orNull { versions(other.id, profile) }.orEmpty().map { it.copy(owner = other) } }
    // Liegt nirgends eine Datei, helfen vielleicht die Add-ons.
    if (found.isEmpty() && addons?.hasSources == true) orNull { addonFiles(item) }?.let { return it }
    if (found.isEmpty() && failure != null) throw failure
    return found
}

/** Quellen aus Add-ons zu einem Titel aus Jellyfin. */
suspend fun JellyfinClient.addonFiles(item: JellyfinItem): List<JellyfinMediaSource> =
    addons?.sources(if (item.providerIds == null) item(item.id) else item, item.seriesId?.takeIf { item.kind == ItemKind.Episode }?.let { item(it) }).orEmpty()

/** Derselbe Film oder dieselbe Folge, wenn sie auf dem Server noch einmal vorkommt. */
private suspend fun JellyfinClient.twins(item: JellyfinItem): List<JellyfinItem> {
    if (item.kind == ItemKind.Movie) return candidates(orNull { item(item.id) } ?: item).filter { it.id != item.id }
    val seriesId = item.seriesId?.takeIf { item.kind == ItemKind.Episode } ?: return emptyList()
    val series = orNull { item(seriesId) } ?: return emptyList()
    val own = orNull { allEpisodes(seriesId) }.orEmpty()
    val number = EpisodeCount.numbers(own)[item.id]
    return (listOf(series) + candidates(series).filter { it.id != seriesId }.take(3)).flatMap { other ->
        val all = (if (other.id == seriesId) own else orNull { allEpisodes(other.id) }.orEmpty()).filter { it.id != item.id }
        val same = all.filter { it.indexNumber == item.indexNumber && (it.parentIndexNumber ?: 1) == (item.parentIndexNumber ?: 1) }
        // Andere Staffeln, aber dieselbe durchgezählte Nummer. Das gilt nur bei Anime.
        if (same.isNotEmpty() || number == null || !series.isAnime && !other.isAnime) same else EpisodeCount.numbers(all).let { numbers -> all.filter { numbers[it.id] == number } }
    }
}

private suspend fun JellyfinClient.candidates(item: JellyfinItem): List<JellyfinItem> = listOfNotNull(item.name, item.originalTitle).distinctBy(TitleText::plain)
    .flatMap { title -> orNull { lookup(title, item.kind == ItemKind.Movie) }.orEmpty() }.filter { it.isSameTitle(item) }.distinctBy { it.id }

/** Sucht Titel und, wenn die Eingabe eine Folge nennt, genau diese Folge. */
suspend fun JellyfinClient.find(term: String): List<JellyfinItem> = coroutineScope {
    val types = listOf("Movie", "Series", "Episode")
    val episodes = async { episodesFor(term) }
    var found = items(types = types, searchTerm = term).items
    // Der Server sucht den Text am Stück. Mit anderen Zeichen oder in anderer Reihenfolge hilft das längste Wort.
    val words = TitleText.words(term)
    val longest = words.maxByOrNull { it.length }?.takeIf { it.length > 2 }
    if (found.isEmpty() && longest != null) found = items(types = types, searchTerm = longest).items.filter { SearchRanking.fits(it, words) }
    episodes.await() + found
}

private suspend fun JellyfinClient.episodesFor(term: String): List<JellyfinItem> {
    val wanted = EpisodeTerm.read(term) ?: return emptyList()
    val words = TitleText.words(wanted.title)
    // „Naruto 27“ meint zuerst „Naruto“, dann erst „Naruto Shippuden“.
    val series = SearchRanking.ranked(orNull { lookup(wanted.title, isMovie = false) }.orEmpty().filter { SearchRanking.fits(it, words) }, wanted.title)
        .sortedBy { TitleText.plain(it.title) != wanted.title }
    return series.take(3).mapNotNull { show ->
        if (wanted.season != null) orNull { episode(show.id, wanted.season, wanted.number) } else {
            val all = orNull { allEpisodes(show.id) }.orEmpty()
            val numbers = EpisodeCount.numbers(all)
            all.firstOrNull { numbers[it.id] == wanted.number }
        }
    } + series
}
