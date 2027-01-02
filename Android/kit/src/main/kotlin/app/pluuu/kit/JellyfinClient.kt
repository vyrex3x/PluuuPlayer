package app.pluuu.kit

import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * @param status Fehlernummer des Servers, 0 ohne Antwort.
 * @param isNotPlayable Der Server hat geantwortet, kennt aber keine Datei dazu.
 */
class JellyfinException(message: String, val isUnauthorized: Boolean = false, val status: Int = 0, val isNotPlayable: Boolean = false) : Exception(message) {
    companion object {
        val invalidAddress get() = JellyfinException("Das ist keine gültige Serveradresse.")
        val serverNotFound get() = JellyfinException("Unter dieser Adresse antwortet kein Jellyfin-Server.")
        val notJellyfin get() = JellyfinException("Der Server antwortet, ist aber kein Jellyfin-Server.")
        val unauthorized get() = JellyfinException("Anmeldung abgelehnt. Prüfe Benutzername und Passwort.", isUnauthorized = true)
        val unexpected get() = JellyfinException("Der Server hat unerwartet geantwortet.")
        fun http(status: Int) = JellyfinException(
            if (status == 403) "Dein Benutzer darf das auf diesem Server nicht. Der Verwalter kann es in Jellyfin freischalten." else "Der Server meldet einen Fehler (HTTP $status).", status = status,
        )
        fun notPlayable(reason: String? = null) = JellyfinException("Dieser Titel lässt sich nicht abspielen." + (reason?.let { " ($it)" } ?: ""), isNotPlayable = true)
    }
}

data class ClientInfo(val client: String, val device: String, val deviceId: String, val version: String)

enum class ImageShape { Poster, Landscape }

typealias Query = List<Pair<String, String?>>

class JellyfinClient(baseUrl: String, val info: ClientInfo, val credentials: Credentials? = null, private val http: OkHttpClient = SharedHttp) {
    val baseUrl: String = baseUrl.trimEnd('/')
    private val host: HttpUrl? = this.baseUrl.toHttpUrlOrNull()

    /** Der Server hat das Token abgelehnt. Kommt von irgendeinem Faden. Ob die Anmeldung wirklich vorbei ist, sagt [isSignedOut]. */
    @Volatile
    var refused: (() -> Unit)? = null

    /** Ob der Server dieses Token gar nicht mehr annimmt. Einzelne Adressen lehnen manchmal ab, obwohl die Anmeldung noch gilt. */
    suspend fun isSignedOut(): Boolean {
        val credentials = credentials ?: return false
        return try {
            // Eine Kopie ohne `refused`, sonst löste die Nachfrage gleich die nächste aus.
            signedIn(credentials).sendWithoutResult("GET", "/Users/Me")
            false
        } catch (error: JellyfinException) {
            error.isUnauthorized
        }
    }

    /** Beantwortet alles zu Titeln aus Add-ons, ohne den Server zu fragen. */
    @Volatile
    var addons: AddonLibrary? = null

    fun signedIn(credentials: Credentials) = JellyfinClient(baseUrl, info, credentials, http)

    // Anmelden

    suspend fun signIn(userName: String, password: String): JellyfinClient =
        signedIn(send<AuthenticationResult>("POST", "/Users/AuthenticateByName", body = body("Username" to userName, "Pw" to password)))

    suspend fun isQuickConnectEnabled(): Boolean = try {
        send<Boolean>("GET", "/QuickConnect/Enabled")
    } catch (_: JellyfinException) {
        false
    }

    /** Seite im Browser, auf der man eine Anmeldung bestätigt. Der Code steht dort schon im Feld. */
    fun quickConnectPage(code: String) = "${baseUrl.trimEnd('/')}/web/#/quickconnect?code=$code"

    suspend fun startQuickConnect(): QuickConnectState = send("POST", "/QuickConnect/Initiate")
    suspend fun quickConnectState(secret: String): QuickConnectState = send("GET", "/QuickConnect/Connect", listOf("secret" to secret))
    suspend fun signIn(quickConnectSecret: String): JellyfinClient =
        signedIn(send<AuthenticationResult>("POST", "/Users/AuthenticateWithQuickConnect", body = body("Secret" to quickConnectSecret)))

    suspend fun signOut() = sendWithoutResult("POST", "/Sessions/Logout")

    private fun signedIn(result: AuthenticationResult) = signedIn(Credentials(result.user.id, result.user.name.orEmpty(), result.accessToken))

    // Mediathek

    suspend fun libraries(): List<JellyfinItem> = page("/UserViews").items

    suspend fun resumeItems(types: List<String> = emptyList(), limit: Int = 20): List<JellyfinItem> =
        page("/UserItems/Resume", lean + listOf("limit" to "$limit", "mediaTypes" to "Video", "enableTotalRecordCount" to "false") + typed(types)).items

    suspend fun nextUp(limit: Int = 20): List<JellyfinItem> =
        page("/Shows/NextUp", lean + listOf("enableTotalRecordCount" to "false", "limit" to "$limit", "enableResumable" to "false")).items

    suspend fun latest(libraryId: String, limit: Int = 20): List<JellyfinItem> =
        send("GET", "/Items/Latest", userQuery + lean + listOf("parentId" to libraryId, "limit" to "$limit"))

    suspend fun items(
        parentId: String? = null, types: List<String> = emptyList(), searchTerm: String? = null, recursive: Boolean = true, startIndex: Int = 0, limit: Int = 60,
    ): ItemsPage = page(
        "/Items",
        lean + listOf(
            "recursive" to "$recursive", "sortBy" to "SortName", "sortOrder" to "Ascending", "startIndex" to "$startIndex", "limit" to "$limit",
            "parentId" to parentId, "searchTerm" to searchTerm,
        ) + (if (searchTerm == null) emptyList() else listOf("OriginalTitle", "Genres", "Tags", "ProviderIds").map { "fields" to it }) + typed(types),
    )

    /** Titel einer Mediathek oder Sammlung, seitenweise. */
    suspend fun titles(library: JellyfinItem, startIndex: Int = 0, limit: Int = 60): ItemsPage {
        val types = when (library.collectionType) {
            "movies" -> listOf("Movie")
            "tvshows" -> listOf("Series")
            else -> emptyList()
        }
        if (types.isNotEmpty()) {
            val page = items(library.id, types, startIndex = startIndex, limit = limit)
            if (page.items.isNotEmpty() || (page.totalRecordCount ?: 0) > 0) return page
        }
        // Mediatheken aus Plugins finden ihre Titel oft nur ohne Typfilter und ohne Unterordner.
        return items(library.id, recursive = false, startIndex = startIndex, limit = limit)
    }

    /**
     * Titel aus dem ganzen Server, zum Beispiel alle Filme eines Genres. Seitenweise und ohne Gesamtzahl, denn
     * das Zählen dauert auf großen Servern länger als das Suchen.
     */
    suspend fun titles(query: TitleQuery, startIndex: Int = 0, limit: Int = 60): List<JellyfinItem> = page(
        "/Items",
        lean + listOf(
            "recursive" to "${query.isDeep}", "startIndex" to "$startIndex", "limit" to "$limit", "enableTotalRecordCount" to "false",
            "fields" to "Genres", "fields" to "Tags", "fields" to "ProviderIds", "parentId" to query.parentId, "genres" to query.genre, "tags" to query.tag, "ids" to query.ids?.joinToString(","),
        ) + query.filter.parameters(isStarted = query.ids != null) + query.sortParameters + typed(query.types),
    ).items

    suspend fun genres(types: List<String>): List<String> =
        page("/Genres", listOf("sortBy" to "SortName", "enableImages" to "false", "enableTotalRecordCount" to "false") + typed(types)).items.mapNotNull { it.name }

    /** Alle Filme und Serien in Kurzform, damit die Suche ohne Wartezeit Vorschläge machen kann. */
    suspend fun titleIndex(limit: Int = 4000): List<JellyfinItem> = page(
        "/Items",
        listOf(
            "recursive" to "true", "enableUserData" to "false", "enableTotalRecordCount" to "false", "enableImageTypes" to "Primary", "imageTypeLimit" to "1", "limit" to "$limit",
            "fields" to "ProviderIds", "fields" to "OriginalTitle", "fields" to "Genres",
        ) + typed(listOf("Movie", "Series")),
    ).items

    /** Sucht einen bestimmten Titel, mit den Kennungen, an denen man ihn sicher erkennt. */
    suspend fun lookup(title: String, isMovie: Boolean, limit: Int = 24): List<JellyfinItem> = page(
        "/Items",
        lean + listOf("recursive" to "true", "searchTerm" to title, "enableTotalRecordCount" to "false", "fields" to "ProviderIds", "fields" to "OriginalTitle", "fields" to "Genres", "fields" to "Tags", "limit" to "$limit") + typed(listOf(if (isMovie) "Movie" else "Series")),
    ).items

    suspend fun people(term: String, limit: Int = 8): List<JellyfinPerson> =
        page("/Persons", listOf("searchTerm" to term, "limit" to "$limit")).items.map { JellyfinPerson(it.id, it.name, primaryImageTag = it.imageTag("Primary")) }

    /** Vorschläge des Servers, passend zu dem, was der Benutzer schaut. */
    suspend fun suggestions(limit: Int = 12): List<JellyfinItem> =
        page("/Items/Suggestions", listOf("enableTotalRecordCount" to "false", "type" to "Movie", "type" to "Series", "limit" to "$limit")).items

    suspend fun item(id: String): JellyfinItem = send("GET", "/Items/$id", userQuery)

    /** Kennzeichnet einen Titel als Anime, wenn er in einer Mediathek mit „Anime“ im Namen liegt. Manche Server tragen gar kein Genre ein. */
    suspend fun recognized(item: JellyfinItem): JellyfinItem {
        if (item.isAnime || item.kind != ItemKind.Movie && item.kind != ItemKind.Series) return item
        return try {
            val above: List<JellyfinItem> = send("GET", "/Items/${item.id}/Ancestors", userQuery)
            if (above.any { it.title.contains("anime", ignoreCase = true) }) item.asAnime() else item
        } catch (_: JellyfinException) {
            item
        }
    }

    suspend fun similar(itemId: String, limit: Int = 16): List<JellyfinItem> =
        page("/Items/$itemId/Similar", listOf("limit" to "$limit")).items.filter { it.id != itemId }

    suspend fun titles(person: JellyfinPerson): List<JellyfinItem> = page(
        "/Items",
        listOf("personIds" to person.id, "recursive" to "true", "sortBy" to "PremiereDate", "sortOrder" to "Descending", "limit" to "100") + typed(listOf("Movie", "Series")),
    ).items

    suspend fun seasons(seriesId: String): List<JellyfinItem> = page("/Shows/$seriesId/Seasons").items
    suspend fun episodes(seriesId: String, seasonId: String): List<JellyfinItem> =
        page("/Shows/$seriesId/Episodes", listOf("seasonId" to seasonId, "fields" to "Overview")).items

    /** Alle Folgen einer Serie ohne den Umweg über Staffeln, sortiert. Manche Plugins liefern keine Staffeln. */
    suspend fun allEpisodes(seriesId: String): List<JellyfinItem> = page(
        "/Items",
        listOf("parentId" to seriesId, "recursive" to "true", "sortBy" to "ParentIndexNumber", "sortBy" to "IndexNumber", "fields" to "Overview") + typed(listOf("Episode")),
    ).items

    /** Eine bestimmte Folge einer Serie. Manche Plugins kennen keine Staffeln, dann hilft die ganze Liste. */
    suspend fun episode(seriesId: String, season: Int, number: Int): JellyfinItem? {
        fun List<JellyfinItem>.wanted() = firstOrNull { it.indexNumber == number && (it.parentIndexNumber ?: 1) == season }
        return page("/Shows/$seriesId/Episodes", listOf("season" to "$season", "fields" to "Overview")).items.wanted() ?: allEpisodes(seriesId).wanted()
    }

    suspend fun nextEpisode(item: JellyfinItem): JellyfinItem? {
        val seriesId = item.seriesId?.takeIf { item.kind == ItemKind.Episode } ?: return null
        return page("/Shows/$seriesId/Episodes", listOf("startItemId" to item.id, "limit" to "2", "isMissing" to "false")).items.firstOrNull { it.id != item.id }
    }

    /** Was „Abspielen“ bei einer ganzen Serie meint: die nächste offene Folge, sonst die erste. */
    suspend fun episodeToPlay(seriesId: String): JellyfinItem? {
        page("/Shows/NextUp", listOf("seriesId" to seriesId, "limit" to "1", "enableTotalRecordCount" to "false")).items.firstOrNull()?.let { return it }
        val all = allEpisodes(seriesId)
        return all.firstOrNull { (it.parentIndexNumber ?: 0) > 0 } ?: all.firstOrNull()
    }

    /** Die Folgen nach dieser, der Reihe nach. */
    suspend fun episodesAfter(item: JellyfinItem, limit: Int): List<JellyfinItem> {
        val seriesId = item.seriesId ?: return emptyList()
        return page("/Shows/$seriesId/Episodes", listOf("startItemId" to item.id, "limit" to "${limit + 1}", "isMissing" to "false")).items.filter { it.id != item.id }
    }

    /** Was schon gesehen oder angefangen ist. Höchstens hundert Titel je Anfrage, denn die Kennungen stehen in der Adresse. */
    suspend fun states(ids: List<String>): Map<String, UserData?> = ids.chunked(100).flatMap { part ->
        page("/Items", listOf("ids" to part.joinToString(","), "enableTotalRecordCount" to "false", "enableImages" to "false")).items
    }.associate { it.id to it.userData }

    /** Auf die Liste der Favoriten in Jellyfin, oder wieder herunter. */
    suspend fun setFavorite(isFavorite: Boolean, itemId: String) = sendWithoutResult(if (isFavorite) "POST" else "DELETE", "/UserFavoriteItems/$itemId", userQuery)

    suspend fun setPlayed(played: Boolean, itemId: String) = sendWithoutResult(if (played) "POST" else "DELETE", "/UserPlayedItems/$itemId", userQuery)

    // Downloads

    @kotlinx.serialization.Serializable
    private data class UserResponse(val policy: Policy? = null) {
        @kotlinx.serialization.Serializable
        data class Policy(val enableContentDownloading: Boolean? = null)
    }

    /** Ob der Verwalter des Servers diesem Benutzer Downloads erlaubt. */
    suspend fun allowsDownloads(): Boolean = send<UserResponse>("GET", "/Users/Me").policy?.enableContentDownloading ?: true

    // Bilder

    /** Bestes Bild für eine Kachel. Weicht auf Bilder der Serie aus, wenn der Titel selbst keines hat. */
    fun imageUrl(item: JellyfinItem, shape: ImageShape, width: Int): String? {
        fun own(type: String) = item.imageTag(type)?.let { imageUrl(item.id, type, it, width) }
        if (shape == ImageShape.Poster) {
            val (series, tag) = item.seriesId to item.seriesPrimaryImageTag
            return if (item.kind == ItemKind.Episode && series != null && tag != null) imageUrl(series, "Primary", tag, width) else own("Primary")
        }
        return (if (item.kind == ItemKind.Episode) own("Primary") else null) ?: own("Thumb") ?: backdropUrl(item, width) ?: own("Primary")
    }

    fun imageUrl(person: JellyfinPerson, width: Int): String? = person.primaryImageTag?.let { imageUrl(person.id, "Primary", it, width) }

    fun backdropUrl(item: JellyfinItem, width: Int): String? {
        item.backdropImageTags?.firstOrNull()?.let { return imageUrl(item.id, "Backdrop", it, width) }
        val (parent, tag) = item.parentBackdropItemId to item.parentBackdropImageTags?.firstOrNull()
        return if (parent != null && tag != null) imageUrl(parent, "Backdrop", tag, width) else null
    }

    // Qualität 80: kaum sichtbarer Unterschied zu 90, aber deutlich weniger Daten.
    internal fun imageUrl(itemId: String, type: String, tag: String, width: Int) = if (AddonLibrary.owns(itemId)) tag else // Bei Add-ons steht dort gleich die Adresse des Bildes.
        url("/Items/$itemId/Images/$type", listOf("tag" to tag, "maxWidth" to "$width", "quality" to "80"))

    // Anfragen

    /** Unterscheidet gemerkte Listen nach Server und Benutzer. */
    fun cacheKey(name: String) = "$name-${host?.host}-${credentials?.userId}"

    /** Nur Bilder, die eine Kachel zeigen kann. Das hält die Antworten klein. */
    private val lean: Query = listOf("imageTypeLimit" to "1", "enableImageTypes" to "Primary", "enableImageTypes" to "Thumb", "enableImageTypes" to "Backdrop")
    internal val userQuery: Query get() = credentials?.let { listOf("userId" to it.userId) }.orEmpty()

    private fun typed(types: List<String>): Query = types.map { "includeItemTypes" to it }
    private suspend fun page(path: String, query: Query = emptyList()): ItemsPage = send("GET", path, userQuery + query)

    /** Wert des Authorization-Headers. Der Player schickt ihn mit, damit kein Token in URLs steht. */
    val authorizationHeader: String
        get() {
            val fields = listOfNotNull(
                "Client" to info.client, "Device" to info.device, "DeviceId" to info.deviceId, "Version" to info.version, credentials?.let { "Token" to it.accessToken },
            )
            // Nur ASCII: Gerätenamen wie "Jürgens Fernseher" sind im Header sonst ungültig.
            return "MediaBrowser " + fields.joinToString(", ") { (name, value) -> "$name=\"${encoded(value)}\"" }
        }

    internal fun url(path: String, query: Query = emptyList()): String {
        val parameters = query.filter { it.second != null }.joinToString("&") { (name, value) -> "${encoded(name)}=${encoded(value!!)}" }
        return baseUrl + path + if (parameters.isEmpty()) "" else "?$parameters"
    }

    /** Löst Adressen auf, die der Server relativ zu sich selbst angibt. */
    internal fun serverUrl(path: String) = if ("://" in path) path else baseUrl + (if (path.startsWith('/')) "" else "/") + path

    /** Ob eine Adresse zum eigenen Server gehört. Nur dorthin darf das Token. */
    fun owns(url: String): Boolean = url.toHttpUrlOrNull()?.let { it.host == host?.host && it.port == host.port } == true

    private fun request(method: String, path: String, query: Query, body: String?): Request = Request.Builder().url(url(path, query))
        .header("Accept", "application/json").header("Authorization", authorizationHeader)
        .method(method, body?.toRequestBody(jsonType) ?: if (method == "POST") ByteArray(0).toRequestBody() else null).build()

    internal suspend inline fun <reified T> send(method: String, path: String, query: Query = emptyList(), body: String? = null, timeout: Long = 30): T {
        val text = perform(method, path, query, body, timeout)
        return try {
            JellyfinJson.decodeFromString(text)
        } catch (_: SerializationException) {
            // Zum Beispiel die Anmeldeseite eines Proxys statt einer Antwort von Jellyfin.
            throw JellyfinException.unexpected
        } catch (_: IllegalArgumentException) {
            throw JellyfinException.unexpected
        }
    }

    internal suspend fun sendWithoutResult(method: String, path: String, query: Query = emptyList(), body: String? = null) {
        perform(method, path, query, body, 30)
    }

    internal suspend fun perform(method: String, path: String, query: Query, body: String?, timeout: Long): String {
        addons?.respond(method, path, query, body)?.let { return it }
        val client = if (timeout == 30L) http else http.newBuilder().readTimeout(timeout, TimeUnit.SECONDS).build()
        val (status, text) = try {
            val response = client.newCall(request(method, path, query, body)).await()
            response.code to response.text()
        } catch (error: CancellationException) {
            throw error
        } catch (_: java.net.SocketTimeoutException) {
            throw JellyfinException("Der Server antwortet nicht.")
        } catch (_: IOException) {
            throw JellyfinException("Keine Verbindung zum Server.")
        } catch (_: IllegalArgumentException) {
            throw JellyfinException.invalidAddress
        }
        return when (status) {
            in 200..299 -> text
            401 -> {
                if (credentials != null) refused?.invoke()
                throw JellyfinException.unauthorized
            }
            else -> throw JellyfinException.http(status)
        }
    }

    /** Holt eine Datei, zum Beispiel ein Bild. */
    internal suspend fun bytes(path: String, query: Query): ByteArray = try {
        http.newCall(request("GET", path, query, null)).await().use { response ->
            if (!response.isSuccessful) throw JellyfinException.http(response.code)
            withContext(Dispatchers.IO) { response.body.bytes() }
        }
    } catch (_: IOException) {
        throw JellyfinException("Keine Verbindung zum Server.")
    }

    companion object {
        internal val jsonType = "application/json".toMediaType()
        private const val PUBLIC_INFO = "/System/Info/Public"
        private val browserPath = Regex("(?<!/)/web(/.*)?$", RegexOption.IGNORE_CASE)

        private fun body(vararg fields: Pair<String, String>): String = JsonObject(fields.associate { (name, value) -> name to JsonPrimitive(value) }).toString()

        /** Macht aus einer Eingabe wie "192.168.1.5:8096" die Adressen, die der Reihe nach probiert werden. */
        fun candidateUrls(input: String): List<String> {
            // Aus dem Browser kopierte Adressen enden oft auf /web/#/home.
            val text = browserPath.replace(input.trim(), "").trimEnd('/')
            if (text.isEmpty() || ' ' in text) return emptyList()
            val host = text.substringBefore('/')
            val path = if ('/' in text) "/" + text.substringAfter('/') else ""
            val addresses = when {
                "://" in text -> listOf(text)
                ':' in host -> listOf("http://$text", "https://$text")
                else -> listOf("https://$text", "http://$text", "http://$host:8096$path")
            }
            return addresses.filter { it.toHttpUrlOrNull() != null }
        }

        /** Sucht den Server und liefert einen Client mit der endgültigen Adresse, also nach Weiterleitungen. */
        suspend fun discover(input: String, info: ClientInfo, http: OkHttpClient = SharedHttp): Pair<JellyfinClient, PublicSystemInfo> {
            val candidates = candidateUrls(input).ifEmpty { throw JellyfinException.invalidAddress }
            var failure = JellyfinException.serverNotFound
            val quick = http.newBuilder().callTimeout(8, TimeUnit.SECONDS).build()
            for (candidate in candidates) {
                val client = JellyfinClient(candidate, info, http = http)
                try {
                    val response = quick.newCall(client.request("GET", PUBLIC_INFO, emptyList(), null)).await()
                    val address = response.request.url.toString()
                    val status = response.code
                    val text = response.text()
                    if (status != 200) continue
                    failure = JellyfinException.notJellyfin
                    val server = JellyfinJson.decodeFromString<PublicSystemInfo>(text)
                    if (server.id == null) continue
                    return JellyfinClient(baseUrlFromPublicInfo(address) ?: candidate, info, http = http) to server
                } catch (error: CancellationException) {
                    throw error
                } catch (_: IOException) {
                } catch (_: IllegalArgumentException) {
                }
            }
            throw failure
        }

        internal fun baseUrlFromPublicInfo(url: String): String? = url.lastIndexOf(PUBLIC_INFO, ignoreCase = true).takeIf { it >= 0 }?.let(url::take)
    }
}
