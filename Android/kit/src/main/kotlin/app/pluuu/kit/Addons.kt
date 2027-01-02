package app.pluuu.kit

import java.io.IOException
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.Transient
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okio.ByteString.Companion.decodeBase64
import okio.ByteString.Companion.encodeUtf8

class AddonException(message: String) : Exception(message)

/**
 * Eine Liste, die ein Add-on anbietet.
 * @param needs Angaben, ohne die es keine Antwort gibt, zum Beispiel der Suchtext.
 */
data class AddonCatalog(val type: String, val id: String, val name: String, val takes: List<String>, val needs: List<String>) {
    val searches: Boolean get() = "search" in takes

    /** Lässt sich ohne weitere Angaben zeigen. */
    val isOpen: Boolean get() = needs.isEmpty()

    val title: String
        get() {
            val kind = when (type) {
                "movie" -> "Filme"
                "series" -> "Serien"
                "anime" -> "Anime"
                "tv" -> "Fernsehen"
                "channel" -> "Kanäle"
                else -> null
            }
            return if (kind != null && !name.contains(kind, ignoreCase = true)) "$name · $kind" else name
        }
}

/** Was ein Add-on über sich sagt, im offenen Format von Stremio. Unbekanntes und Fehlendes stört nicht. */
class AddonManifest(json: JsonElement?) {
    private class Resource(val name: String, val types: List<String>?, val prefixes: List<String>?)

    val id: String
    val name: String
    val version: String? = json.string("version")
    val about: String? = json.string("description")
    val logo: String? = json.web("logo")
    val catalogs: List<AddonCatalog>

    /** Hat eine eigene Seite zum Einstellen im Browser. */
    val canConfigure: Boolean = json.child("behaviorHints").truth("configurable")

    /** Läuft erst, nachdem jemand es dort eingestellt hat. Danach hat es eine neue Adresse. */
    val mustConfigure: Boolean = json.child("behaviorHints").truth("configurationRequired")
    private val resources: List<Resource>

    init {
        val list = json.child("resources") as? JsonArray
        id = json.string("id") ?: throw AddonException(NO_ADDON)
        name = json.string("name") ?: throw AddonException(NO_ADDON)
        if (list == null) throw AddonException(NO_ADDON)
        val (types, prefixes) = json.texts("types") to json.texts("idPrefixes")
        resources = list.mapNotNull { entry -> (if (entry is JsonObject) entry.string("name") else entry.asText())?.let { Resource(it, entry.texts("types") ?: types, entry.texts("idPrefixes") ?: prefixes) } }
        catalogs = json.each("catalogs").mapNotNull { entry ->
            // Ältere Add-ons nennen die Angaben in zwei eigenen Listen.
            val extra = entry.each("extra").filter { it.string("name") != null }
            AddonCatalog(
                entry.string("type") ?: return@mapNotNull null, entry.string("id") ?: return@mapNotNull null, entry.string("name") ?: name,
                extra.mapNotNull { it.string("name") } + entry.texts("extraSupported").orEmpty(), extra.filter { it.truth("isRequired") }.mapNotNull { it.string("name") } + entry.texts("extraRequired").orEmpty(),
            )
        }
    }

    /** Ob es zu diesem Titel überhaupt etwas weiß. */
    fun serves(resource: String, type: String, id: String): Boolean =
        resources.any { entry -> entry.name == resource && (entry.types == null || type in entry.types) && (entry.prefixes.isNullOrEmpty() || entry.prefixes.any(id::startsWith)) }

    fun has(resource: String): Boolean = resources.any { it.name == resource }

    /** Wofür es gut ist, in Worten. */
    val offers: String
        get() = listOfNotNull(
            if (catalogs.isNotEmpty()) "Listen" else null, if (has("meta")) "Beschreibungen" else null, if (has("stream")) "Quellen" else null, if (has("subtitles")) "Untertitel" else null,
        ).joinToString(", ")
}

/** Ein eingetragenes Add-on. In der Adresse können Zugangsdaten stecken, deshalb gehört das nur verschlüsselt auf das Gerät und nie in Protokolle. */
@Serializable
data class InstalledAddon(val url: String, val json: String, val isOn: Boolean = true, val onHome: Boolean = true) {
    @Transient
    val manifest: AddonManifest = AddonManifest(readAddon(json))

    /** Nur der Rechner, nie die ganze Adresse. */
    val host: String get() = url.toHttpUrlOrNull()?.host.orEmpty()

    /** Seite zum Einstellen. */
    val configureUrl: String get() = url.removeSuffix("manifest.json") + "configure"
    override fun toString() = "InstalledAddon(${manifest.name})"
}

/** Was die App sich zu einem Titel aus einem Add-on merkt. [date] in Millisekunden seit 1970. */
@Serializable
data class AddonMark(val position: Double = 0.0, val length: Double = 0.0, val isPlayed: Boolean = false, val date: Long = 0, val isFavorite: Boolean = false, val item: JellyfinItem)

private const val NO_ADDON = "Unter dieser Adresse gibt es kein Add-on."

internal fun readAddon(text: String): JsonElement = try {
    Json.parseToJsonElement(text)
} catch (_: SerializationException) {
    throw AddonException(NO_ADDON)
}

/**
 * Die Add-ons eines Kontos. Nach außen antworten sie wie ein kleiner Jellyfin-Server: [JellyfinClient] schickt Fragen nach Titeln, deren Kennung mit „addon-“ beginnt,
 * hierher statt ins Netz. Deshalb laufen sie durch dieselben Seiten und denselben Player wie alles andere.
 */
class AddonLibrary(http: OkHttpClient = SharedHttp, internal val engine: PluginEngine = QuickEngine()) {
    private val http = http.newBuilder().followSslRedirects(false).build()

    /** Eingetragen, in der Reihenfolge des Nutzers. */
    @Volatile
    var installed: List<InstalledAddon> = emptyList()

    @Volatile
    var repos: List<PluginRepo> = emptyList()

    /** Sprachen für Untertitel, die wichtigste zuerst. */
    @Volatile
    var languages: List<String> = listOf("DE", "EN")

    /** Stelle, gesehen oder gemerkt hat sich geändert. Kommt von irgendeinem Faden. */
    @Volatile
    var marksChanged: () -> Unit = {}
    private val lock = Any()
    private var store: Map<String, AddonMark> = emptyMap()
    val marks: Map<String, AddonMark> get() = synchronized(lock) { store }

    fun restore(marks: Map<String, AddonMark>) = synchronized(lock) { store = marks }

    private val active get() = installed.filter { it.isOn }
    private val hasPlugins get() = repos.any { repo -> repo.plugins.any { it.isOn } }
    val hasSources: Boolean get() = active.any { it.manifest.has("stream") } || hasPlugins

    // Eintragen

    /** Holt ein Add-on oder ein Verzeichnis mit Plugins. Was es ist, sagt die Antwort. Eins von beiden ist da. */
    suspend fun lookFor(input: String): Pair<InstalledAddon?, PluginRepo?> {
        val url = locate(input)
        val text = load(url, 15)
        val json = readAddon(text)
        PluginRepo.read(url, json)?.let { repo -> return null to (repos.firstOrNull { it.url == url }?.let(repo::keeping) ?: repo) }
        val found = InstalledAddon(url, text)
        if (found.manifest.mustConfigure) throw AddonException("„${found.manifest.name}“ musst du erst auf seiner Seite einstellen. Danach bekommst du dort eine neue Adresse.")
        return found to null
    }

    // Listen

    /** Listen für die Startseite. */
    val rows: List<Pair<InstalledAddon, AddonCatalog>> get() = active.filter { it.onHome }.flatMap { addon -> addon.manifest.catalogs.filter { it.isOpen }.map { addon to it } }

    /** @param skip So viele Titel sind schon da. */
    suspend fun titles(addon: InstalledAddon, list: AddonCatalog, search: String? = null, skip: Int = 0): List<JellyfinItem> {
        if (skip > 0 && "skip" !in list.takes) return emptyList()
        val extra = listOfNotNull(search?.let { "search=${encoded(it)}" }, if (skip == 0) null else "skip=$skip").joinToString("&")
        return ask(addon, "catalog", list.type, list.id, extra, 10).each("metas").filter { it.string("id") != null && it.string("name") != null }.map { meta ->
            val item = describe(meta, meta.string("type") ?: list.type)
            synchronized(lock) { previews[item.id] = item }
            marked(item)
        }.distinctBy { it.id }
    }

    /** Fragt alle Add-ons, die suchen können, und mischt ihre Treffer. */
    suspend fun search(term: String): List<JellyfinItem> = coroutineScope {
        val lists = active.flatMap { addon -> addon.manifest.catalogs.filter { list -> list.searches && list.needs.all { it == "search" } }.map { addon to it } }.take(24)
        val answers = lists.map { (addon, list) -> async { quietly { titles(addon, list, term) }.orEmpty() } }.awaitAll()
        (0 until 20).flatMap { place -> answers.mapNotNull { it.getOrNull(place) } }.distinctBy { it.id }.take(60)
    }

    /** Angefangenes, und nach einer gesehenen Folge die nächste. */
    suspend fun started(): List<JellyfinItem> = coroutineScope {
        marks.values.filter { it.isPlayed || it.position > 0 }.sortedByDescending { it.date }.distinctBy { it.item.seriesId ?: it.item.id }.filter { !it.isPlayed || it.item.seriesId != null }.take(20).map { mark ->
            async {
                if (!mark.isPlayed) marked(mark.item)
                else quietly { episodesOf(Key.read(mark.item.id)!!) }.orEmpty().dropWhile { it.id != mark.item.id }.drop(1).firstOrNull { !it.isPlayed }
            }
        }.awaitAll().filterNotNull()
    }

    val favorites: List<JellyfinItem> get() = marks.values.filter { it.isFavorite }.sortedByDescending { it.date }.map { marked(it.item) }

    // Kennungen

    /** Alles, was ein Add-on braucht, um einen Titel wiederzufinden. Steckt in der Kennung selbst, damit sie nach einem Neustart noch gilt. */
    private data class Key(val type: String, val meta: String, val video: String? = null, val season: Int? = null) {
        val id: String get() = ITEM + listOf(type, meta, video.orEmpty(), season?.toString().orEmpty()).joinToString("\n").encodeUtf8().base64Url().trimEnd('=')
        val title: Key get() = Key(type, meta)

        companion object {
            fun read(id: String?): Key? {
                if (!owns(id)) return null
                val parts = id!!.removePrefix(ITEM).decodeBase64()?.utf8()?.split('\n') ?: return null
                return if (parts.size != 4) null else Key(parts[0], parts[1], parts[2].ifEmpty { null }, parts[3].toIntOrNull())
            }
        }
    }

    // Angaben zu Titeln

    private val previews = mutableMapOf<String, JellyfinItem>()

    private fun describe(meta: JsonElement, type: String): JellyfinItem {
        val id = meta.string("id")!!
        val numbers = mutableMapOf<String, String?>()
        (meta.string("imdb_id")?.takeIf(imdb::matches) ?: id.takeIf(imdb::matches))?.let { numbers["Imdb"] = it }
        tmdb(Key(type, id), meta)?.let { numbers["Tmdb"] = it }
        val (poster, background) = meta.web("poster") to meta.web("background")
        val videos = meta.child("videos") as? JsonArray
        return JellyfinItem(
            id = Key(type, id).id, name = meta.string("name"),
            type = when (type) {
                "movie" -> "Movie"
                "series" -> "Series"
                "anime", "channel" -> if (videos != null && videos.isEmpty()) "Movie" else "Series"
                "tv" -> "Video"
                else -> if (videos != null && videos.size > 1) "Series" else "Movie"
            },
            overview = meta.string("description"), genres = meta.texts("genres") ?: meta.texts("genre"), tags = if (type == "anime" || id.startsWith("kitsu:")) listOf("Anime") else null,
            productionYear = year.find(meta.string("releaseInfo") ?: meta.string("year") ?: meta.string("released") ?: "")?.value?.toInt(), communityRating = meta.string("imdbRating")?.toDoubleOrNull()?.takeIf { it > 0 },
            runTimeTicks = length(meta.string("runtime"))?.let(Ticks::from),
            imageTags = poster?.let { if (meta.string("posterShape") == "landscape") mapOf("Primary" to it, "Thumb" to it) else mapOf("Primary" to it) }, backdropImageTags = background?.let(::listOf), providerIds = numbers,
            remoteTrailers = meta.each("trailers").mapNotNull { it.string("source") }.filter(tube::matches).take(1).map { RemoteTrailer("https://www.youtube.com/watch?v=$it") },
        )
    }

    /** Die ausführliche Beschreibung vom ersten Add-on, das den Titel kennt. */
    private suspend fun metaOf(key: Key): JsonElement? {
        var failure: AddonException? = null
        for (addon in active.filter { it.manifest.serves("meta", key.type, key.meta) }) {
            try {
                ask(addon, "meta", key.type, key.meta, "", 30).child("meta")?.takeIf { it.string("id") != null && it.string("name") != null }?.let { return it }
            } catch (error: AddonException) {
                failure = error
            }
        }
        if (failure != null && known(key) == null) throw failure
        return null
    }

    private fun known(key: Key): JellyfinItem? = synchronized(lock) { previews[key.id] ?: store[key.id]?.item }

    private suspend fun wholeOf(key: Key): JellyfinItem {
        if (key.video != null) return episodesOf(key).firstOrNull { it.id == key.id } ?: marks[key.id]?.item ?: throw JellyfinException.http(404)
        val title = key.title
        // Die Kennung bleibt, wie sie in der Liste stand, auch wenn das Add-on sie in der Beschreibung anders schreibt.
        return marked(metaOf(title)?.let { describe(it, key.type).copy(id = title.id) } ?: known(title) ?: throw JellyfinException("Keines deiner Add-ons kennt diesen Titel noch."))
    }

    /** Alle schon erschienenen Folgen, der Reihe nach. Extras stehen am Ende. */
    private suspend fun episodesOf(key: Key): List<JellyfinItem> {
        val title = key.title
        val meta = metaOf(title) ?: return emptyList()
        val series = describe(meta, key.type)
        val today = LocalDate.now(ZoneOffset.UTC).toString()
        return meta.each("videos").mapIndexedNotNull { place, video ->
            val id = video.string("id") ?: return@mapIndexedNotNull null
            val released = video.string("released")
            if (released != null && released.length >= 10 && released.take(10) > today) return@mapIndexedNotNull null
            val season = video.integer("season") ?: 1
            JellyfinItem(
                id = Key(key.type, key.meta, id).id, type = "Episode", name = video.string("name") ?: video.string("title") ?: "Folge ${video.integer("episode") ?: (place + 1)}",
                indexNumber = video.integer("episode") ?: video.integer("number") ?: (place + 1), parentIndexNumber = season, overview = video.string("overview") ?: video.string("description"),
                seriesId = title.id, seriesName = series.name, seasonId = title.copy(season = season).id, runTimeTicks = length(video.string("runtime"))?.let(Ticks::from) ?: series.runTimeTicks,
                imageTags = video.web("thumbnail")?.let { mapOf("Primary" to it) }, seriesPrimaryImageTag = series.imageTags?.get("Primary"), parentBackdropItemId = series.backdropImageTags?.let { title.id },
                parentBackdropImageTags = series.backdropImageTags, productionYear = released?.take(4)?.toIntOrNull(), tags = series.tags,
            )
        }.sortedWith(compareBy({ if (it.parentIndexNumber == 0) Int.MAX_VALUE else it.parentIndexNumber }, { it.indexNumber })).map(::marked)
    }

    private fun seasonsOf(key: Key, episodes: List<JellyfinItem>) = episodes.groupBy { it.parentIndexNumber!! }.map { (season, all) ->
        JellyfinItem(id = key.title.copy(season = season).id, type = "Season", name = if (season == 0) "Extras" else "Staffel $season", indexNumber = season, seriesId = key.title.id, seriesName = all.first().seriesName)
    }

    // Gesehen und gemerkt

    private fun marked(item: JellyfinItem): JellyfinItem {
        val mark = marks[item.id] ?: return item.copy(userData = UserData(0, null, false, isFavorite = false))
        return item.copy(
            userData = UserData(
                Ticks.from(mark.position), if (mark.position > 0 && mark.length > 0) mark.position / mark.length * 100 else null, mark.isPlayed, lastPlayedDate = Instant.ofEpochMilli(mark.date).toString(), isFavorite = mark.isFavorite,
            ),
        )
    }

    private val lengths = mutableMapOf<String, Double>()

    /** Wie lang der Film wirklich ist. Das weiß erst der Player, und nur so steht fest, ab wann er als gesehen gilt. */
    fun measured(itemId: String, seconds: Double) {
        if (owns(itemId) && seconds > 0) synchronized(lock) { lengths[itemId] = seconds }
    }

    private suspend fun change(id: String, change: (AddonMark) -> AddonMark) {
        val known = marks[id] ?: AddonMark(item = wholeOf(Key.read(id) ?: throw JellyfinException.http(404)).copy(userData = null, overview = null))
        synchronized(lock) {
            val next = change(store[id] ?: known).copy(date = System.currentTimeMillis())
            store = if (next.position == 0.0 && !next.isPlayed && !next.isFavorite) store - id else store + (id to next)
            // Ganz Altes fällt weg. Gemerktes bleibt.
            if (store.size > 3000) store = store - store.entries.filter { !it.value.isFavorite }.sortedByDescending { it.value.date }.drop(2800).map { it.key }.toSet()
        }
        marksChanged()
    }

    private suspend fun watched(id: String, position: Double) {
        val length = synchronized(lock) { lengths[id] } ?: 0.0
        if (length > 0 && position / length > 0.92) change(id) { it.copy(position = 0.0, length = length, isPlayed = true) }
        // Nur kurz hineingeschaut zählt nicht.
        else if (position >= 30) change(id) { it.copy(position = position, length = length, isPlayed = false) }
    }

    private suspend fun played(key: Key, isPlayed: Boolean) {
        val episodes = if (key.video == null) episodesOf(key).filter { key.season == null || it.parentIndexNumber == key.season }.map { it.id } else emptyList()
        for (id in episodes.ifEmpty { listOf(key.id) }) change(id) { it.copy(position = 0.0, isPlayed = isPlayed) }
    }

    // Quellen

    /** Welche Quellen zusammen gefunden wurden, je Kennung. So gilt eine Auswahl auch bei Titeln aus Jellyfin. */
    private val files = mutableMapOf<String, List<JellyfinMediaSource>>()

    /** Fragt alle Add-ons und Plugins zugleich. Wer zu lange braucht, fehlt. */
    private suspend fun sources(type: String, video: String, length: Double?, included: JsonElement?, plugins: suspend () -> PluginAsk?): List<JellyfinMediaSource> = coroutineScope {
        var failures = 0
        val asked = active.filter { it.manifest.serves("stream", type, video) }
        val texts = async { subtitles(type, video) }
        val plugged = async { if (!hasPlugins) emptyList() else quietly { plugins() }?.let { askPlugins(it) }.orEmpty() }
        val answers = asked.map { addon -> async { addon.manifest.name to quietly { ask(addon, "stream", type, video, "", 5, 20).each("streams") } } }.awaitAll().map { (name, streams) ->
            if (streams == null) failures++
            name to streams.orEmpty()
        }
        var torrents = 0
        val found = mutableListOf<JellyfinMediaSource>()
        for ((name, streams) in answers + ("Direkt" to included.each("streams")) + plugged.await()) for (stream in streams) {
            val url = stream.web("url")
            if (url != null) found += file(stream, url, name, "$video\n${found.size}", length) else if (stream.string("infoHash") != null) torrents++
        }
        if (found.isEmpty()) throw JellyfinException.notPlayable(
            when {
                torrents > 0 -> "deine Add-ons liefern dafür nur Torrents, Pluuu braucht direkte Links"
                asked.isEmpty() && plugged.await().isEmpty() -> "du hast dafür kein Add-on mit Quellen"
                asked.isNotEmpty() && failures == asked.size -> "deine Add-ons antworten nicht"
                else -> "deine Add-ons haben dafür keine Quelle"
            },
        )
        val extra = texts.await()
        val whole = found.map { it.copy(mediaStreams = it.mediaStreams.orEmpty() + extra) }
        synchronized(lock) {
            if (files.size > 4000) files.clear()
            whole.forEach { files[it.id!!] = whole }
        }
        whole
    }

    private fun file(stream: JsonElement, url: String, addon: String, place: String, length: Double?): JellyfinMediaSource {
        val hints = stream.child("behaviorHints")
        fun lines(text: String?) = text.orEmpty().lines().map { it.trim() }.filter { it.isNotEmpty() }
        // Der Name ist oft auf mehrere kurze Zeilen verteilt, etwa „Anbieter“ und „4K“.
        val name = mutableListOf(lines(stream.string("name")).joinToString(" ").ifEmpty { addon })
        name += (lines(stream.string("title")) + lines(stream.string("description"))).distinct()
        hints.string("filename")?.let { file -> if (name.none { it.contains(file, ignoreCase = true) }) name += file }
        if (name.none { it.contains(addon, ignoreCase = true) }) name += addon
        // Ein Zeilenumbruch könnte weitere Kopfzeilen einschmuggeln.
        val headers = (hints.child("proxyHeaders").child("request") as? JsonObject)?.mapNotNull { (header, value) -> value.asText()?.takeIf { text -> plainHeader.matches(header) && text.none(Char::isISOControl) }?.let { header to it } }.orEmpty().toMap()
        return JellyfinMediaSource(
            id = FILE + "$url\n$place".encodeUtf8().sha256().hex().take(24), name = name.joinToString("\n"), path = url, protocol = "Http", isRemote = true, supportsDirectPlay = true, supportsTranscoding = false,
            requiredHttpHeaders = headers, size = hints.string("videoSize")?.toLongOrNull(), runTimeTicks = length?.let(Ticks::from), mediaStreams = texts(stream.each("subtitles"), 10),
        )
    }

    private fun texts(entries: List<JsonElement>, limit: Int) = entries.filter { it.web("url") != null }.take(limit).map { entry ->
        val url = entry.web("url")!!
        val format = url.substringBefore('?').substringAfterLast('/').substringAfterLast('.', "").lowercase()
        JellyfinStream(type = "Subtitle", isExternal = true, deliveryUrl = url, language = entry.string("lang"), codec = if (format in setOf("vtt", "ass", "ssa")) format else "srt", title = "Add-on")
    }

    /** Untertitel aus Add-ons. Sie nennen oft hundert, die App nimmt je Sprache die ersten zwei. Auf sie wartet der Film nicht lange. */
    private suspend fun subtitles(type: String, video: String): List<JellyfinStream> = coroutineScope {
        val all = active.filter { it.manifest.serves("subtitles", type, video) }.map { addon -> async { quietly { ask(addon, "subtitles", type, video, "", 30, 5).each("subtitles") }.orEmpty() } }.awaitAll().flatten()
        languages.distinct().take(3).flatMap { language -> texts(all.filter { VersionInfo.languageCode(it.string("lang")) == language }, 2) }
    }

    /**
     * Quellen aus Add-ons zu einem Titel aus Jellyfin, erkannt an seiner Nummer bei IMDb.
     * @param series Bei einer Folge ihre Serie.
     */
    suspend fun sources(item: JellyfinItem, series: JellyfinItem? = null): List<JellyfinMediaSource> {
        fun number(of: JellyfinItem?, database: String) = of?.providerIds.orEmpty().entries.firstOrNull { it.key.equals(database, ignoreCase = true) }?.value?.takeIf { it.isNotEmpty() }
        // Plugins suchen nach der Nummer bei TMDB. Kennt Jellyfin sie nicht, hilft vielleicht ein Add-on.
        suspend fun tmdb(of: JellyfinItem?, type: String, id: String) = number(of, "Tmdb") ?: metaOf(Key(type, id)).string("moviedb_id")
        number(item, "Imdb")?.takeIf { item.kind == ItemKind.Movie && imdb.matches(it) }?.let { id ->
            return sources("movie", id, item.runtimeSeconds, null) { tmdb(item, "movie", id)?.let { PluginAsk(it, true) } }
        }
        val (season, episode) = item.parentIndexNumber to item.indexNumber
        val show = number(series, "Imdb")?.takeIf { item.kind == ItemKind.Episode && imdb.matches(it) }
        if (show == null || season == null || episode == null) throw JellyfinException.notPlayable("Jellyfin kennt zu diesem Titel keine Nummer bei IMDb")
        return sources("series", "$show:$season:$episode", item.runtimeSeconds, null) { tmdb(series, "series", show)?.let { PluginAsk(it, false, season, episode) } }
    }

    private fun tmdb(key: Key, meta: JsonElement?): String? = (if (key.meta.startsWith("tmdb:")) key.meta.substringAfterLast(':') else meta.string("moviedb_id"))?.takeIf { id -> id.isNotEmpty() && id.all { it in '0'..'9' } }

    private suspend fun sources(key: Key): List<JellyfinMediaSource> {
        if (key.video != null) {
            val series = metaOf(key.title)
            val entry = series.each("videos").firstOrNull { it.string("id") == key.video }
            return sources(key.type, key.video, null, entry) {
                val (show, season, number) = Triple(tmdb(key, series), entry.integer("season"), entry.integer("episode") ?: entry.integer("number"))
                if (show == null || season == null || number == null) null else PluginAsk(show, false, season, number)
            }
        }
        val meta = metaOf(key)
        // Manche Filme haben eine eigene Kennung für die Quellen.
        val id = meta.child("behaviorHints").string("defaultVideoId") ?: key.meta
        return sources(key.type, id, length(meta.string("runtime")), meta.each("videos").firstOrNull { it.string("id") == id } ?: meta) { if (key.type == "movie") tmdb(key, meta)?.let { PluginAsk(it, true) } else null }
    }

    // Antworten wie von Jellyfin

    /** Beantwortet eine Anfrage, die zu einem Add-on gehört. null: Sie gehört dem Server. */
    suspend fun respond(method: String, path: String, query: Query, body: String?): String? {
        fun asked(name: String) = query.firstOrNull { it.first == name }?.second
        val parts = path.split('/').filter { it.isNotEmpty() }
        var id = parts.firstOrNull(::owns) ?: listOf("seriesId", "parentId", "ids").firstNotNullOfOrNull { name -> asked(name)?.takeIf(::owns) }
        var sent: JsonElement? = null
        if (body != null && (path.endsWith("/PlaybackInfo") || path.startsWith("/Sessions/Playing"))) {
            sent = Json.parseToJsonElement(body)
            id = id ?: sent.string("ItemId")?.takeIf(::owns)
            val file = sent.string("MediaSourceId")?.takeIf { path.endsWith("/PlaybackInfo") && ownsFile(it) }
            if (file != null) {
                synchronized(lock) { files[file] }?.let { return text(PlaybackInfoResponse(it, "addon")) }
                // Die Auswahl stammt von vor dem Neustart. Dann zählt der Titel.
                if (id == null) throw JellyfinException.notPlayable("diese Quelle ist abgelaufen")
            }
        }
        val key = Key.read(id) ?: return null
        return try {
            when {
                parts.size == 3 && parts[2] == "PlaybackInfo" -> text(PlaybackInfoResponse(sources(key), "addon"))
                parts.size == 2 && parts[0] == "Items" -> text(wholeOf(key))
                parts.size == 3 && parts[0] == "Items" && parts[2] in setOf("Ancestors", "SpecialFeatures", "LocalTrailers") -> "[]"
                parts.size == 3 && parts[0] == "Shows" && parts[2] == "Seasons" -> page(seasonsOf(key, episodesOf(key)))
                parts.size == 3 && parts[0] == "Shows" && parts[2] == "Episodes" -> {
                    var episodes = episodesOf(key)
                    (Key.read(asked("seasonId"))?.season ?: asked("season")?.toIntOrNull())?.let { season -> episodes = episodes.filter { it.parentIndexNumber == season } }
                    asked("startItemId")?.let { start -> episodes = episodes.dropWhile { it.id != start } }
                    page(episodes.take(asked("limit")?.toIntOrNull() ?: Int.MAX_VALUE))
                }
                path == "/Shows/NextUp" -> {
                    val all = episodesOf(key)
                    page(listOfNotNull(all.firstOrNull { it.resumeSeconds > 0 } ?: all.getOrNull(all.indexOfLast { it.isPlayed } + 1)))
                }
                path == "/Items" -> page(asked("ids")?.split(',')?.mapNotNull(Key::read)?.map { wholeOf(it) } ?: episodesOf(key))
                parts[0] == "Sessions" -> {
                    if (parts.lastOrNull() == "Progress" || parts.lastOrNull() == "Stopped") watched(key.id, Ticks.seconds(sent.string("PositionTicks")?.toLongOrNull() ?: 0))
                    "{}"
                }
                parts[0] == "UserPlayedItems" -> {
                    played(key, method == "POST")
                    "{}"
                }
                parts[0] == "UserFavoriteItems" -> {
                    change(key.id) { it.copy(isFavorite = method == "POST") }
                    "{}"
                }
                else -> if (method == "GET") page(emptyList()) else "{}"
            }
        } catch (error: AddonException) {
            throw JellyfinException(error.message.orEmpty())
        }
    }

    private inline fun <reified T> text(value: T) = JellyfinJson.encodeToString(value)
    private fun page(items: List<JellyfinItem>) = text(ItemsPage(items))

    // Anfragen

    private val answers = mutableMapOf<String, Pair<Long, JsonElement>>()

    /** @param minutes So lange gilt die Antwort auch ohne neue Frage. */
    private suspend fun ask(addon: InstalledAddon, resource: String, type: String, id: String, extra: String, minutes: Int, timeout: Long = 20): JsonElement {
        val url = "${addon.url.removeSuffix("/manifest.json")}/$resource/${encoded(type)}/${encoded(id)}${if (extra.isEmpty()) "" else "/$extra"}.json"
        synchronized(lock) { answers[url]?.takeIf { it.first > System.currentTimeMillis() }?.let { return it.second } }
        val answer = readAddon(load(url, timeout))
        synchronized(lock) {
            if (answers.size > 300) answers.clear()
            answers[url] = System.currentTimeMillis() + minutes * 60_000L to answer
        }
        return answer
    }

    /** Das Token von Jellyfin geht hier nie mit. */
    internal suspend fun load(url: String, timeout: Long): String = try {
        val request = Request.Builder().url(url).header("Accept", "application/json").header("User-Agent", "PluuuPlayer").build()
        val response = http.newBuilder().callTimeout(timeout, TimeUnit.SECONDS).build().newCall(request).await()
        if (!response.isSuccessful) {
            response.closeLater()
            throw AddonException("Das Add-on meldet einen Fehler (HTTP ${response.code}).")
        }
        withContext(Dispatchers.IO) { response.use { it.body.source().run { if (request(MOST_BYTES)) throw AddonException("Die Antwort des Add-ons ist zu groß.") else readUtf8() } } }
    } catch (error: CancellationException) {
        throw error
    } catch (_: java.io.InterruptedIOException) {
        throw AddonException("Das Add-on antwortet nicht.")
    } catch (_: IOException) {
        throw AddonException("Keine Verbindung zum Add-on.")
    } catch (_: IllegalArgumentException) {
        throw AddonException("Das ist keine gültige Adresse.")
    }

    internal val scripts = java.util.concurrent.ConcurrentHashMap<String, String>()

    /** Was ein Plugin zuletzt gemeldet hat, je Adresse des Skripts. */
    val reports = java.util.concurrent.ConcurrentHashMap<String, String>()

    companion object {
        private const val ITEM = "addon-"
        private const val FILE = "addonfile-"
        private const val MOST_BYTES = 20_000_000L
        private val imdb = Regex("tt\\d+")
        private val year = Regex("\\d{4}")
        private val tube = Regex("[A-Za-z0-9_-]{6,20}")
        private val plainHeader = Regex("[A-Za-z0-9-]+")

        fun owns(id: String?): Boolean = id?.startsWith(ITEM) == true

        /** Kennung einer Quelle aus einem Add-on. */
        fun ownsFile(id: String?): Boolean = id?.startsWith(FILE) == true

        internal suspend fun <T> quietly(work: suspend () -> T): T? = try {
            work()
        } catch (_: AddonException) {
            null
        } catch (_: JellyfinException) {
            null
        }

        /** Macht aus einer Eingabe die Adresse der Beschreibung. Auch „stremio://…“, Seiten bei GitHub und die Seite zum Einstellen gehen. */
        fun locate(input: String): String {
            var text = input.trim()
            if (text.startsWith("stremio://", ignoreCase = true)) text = "https://" + text.drop("stremio://".length)
            if ("://" !in text) text = "https://$text"
            text = unwrapped(text.substringBefore('?').substringBefore('#').trimEnd('/'))
            if (text.endsWith("/configure", ignoreCase = true)) text = text.dropLast("/configure".length)
            if (!text.endsWith("/manifest.json", ignoreCase = true)) text += "/manifest.json"
            val url = text.takeIf { ' ' !in it }?.toHttpUrlOrNull() ?: throw AddonException("Das ist keine gültige Adresse.")
            // Im Heimnetz gibt es selten ein Zertifikat. Draußen könnte sonst jemand mitlesen, was in der Adresse steht.
            if (!url.isHttps && !isNear(url.host)) throw AddonException("Die Adresse muss mit https:// beginnen.")
            return text
        }

        /** „github.com/name/verzeichnis“ meint die Datei darin. */
        private fun unwrapped(text: String): String {
            val (owner, name, branch, path) = Regex("https://(?:www\\.)?github\\.com/([^/]+)/([^/?#]+)(?:/(?:blob|tree|raw)/(?:refs/heads/)?([^/?#]+)(/[^?#]*)?)?").matchEntire(text)?.destructured ?: return text
            return "https://raw.githubusercontent.com/$owner/${name.removeSuffix(".git")}/${branch.ifEmpty { "HEAD" }}${path.trimEnd('/')}"
        }

        /** Ob das eine Adresse im Heimnetz ist, auch über Tailscale (100.64 bis 100.127). */
        fun isNear(name: String): Boolean {
            val host = name.trim('[', ']').lowercase()
            if (host == "localhost" || host == "::1" || host.endsWith(".local")) return true
            val parts = host.split('.').map { it.toIntOrNull() ?: return false }
            return parts.size == 4 && (parts[0] == 10 || parts[0] == 127 || parts[0] == 172 && parts[1] in 16..31 || parts[0] == 192 && parts[1] == 168 || parts[0] == 100 && parts[1] in 64..127)
        }

        /** „136 min“, „2h 16min“ oder „2 Std. 16 Min.“ in Sekunden. */
        internal fun length(text: String?): Double? {
            val hours = Regex("(\\d{1,3})\\s*(?:h|std)", RegexOption.IGNORE_CASE).find(text ?: return null)
            val minutes = Regex("\\d+").find(text, hours?.range?.last?.plus(1) ?: 0)?.value?.takeIf { it.length < 5 }?.toInt() ?: 0
            return ((hours?.groupValues?.get(1)?.toInt() ?: 0) * 60 + minutes).takeIf { it > 0 }?.times(60.0)
        }
    }
}

// Nachsichtiges Lesen: Add-ons schreiben Zahlen mal als Text und lassen vieles weg.

internal fun JsonElement?.asText(): String? = (this as? JsonPrimitive)?.takeIf { it !is JsonNull && (it.isString || it.content.toDoubleOrNull() != null) }?.content?.ifEmpty { null }
internal fun JsonElement?.child(name: String): JsonElement? = (this as? JsonObject)?.get(name)?.takeIf { it !is JsonNull }
internal fun JsonElement?.string(name: String): String? = child(name).asText()
internal fun JsonElement?.integer(name: String): Int? = string(name)?.toIntOrNull()
internal fun JsonElement?.truth(name: String): Boolean = (child(name) as? JsonPrimitive)?.let { !it.isString && it.content == "true" } == true
internal fun JsonElement?.texts(name: String): List<String>? = (child(name) as? JsonArray)?.mapNotNull { it.asText() }
internal fun JsonElement?.each(name: String): List<JsonElement> = (child(name) as? JsonArray)?.filterIsInstance<JsonObject>().orEmpty()

/** Nur Adressen im Netz, nichts anderes. */
internal fun JsonElement?.web(name: String): String? = string(name)?.takeIf { it.toHttpUrlOrNull() != null }
