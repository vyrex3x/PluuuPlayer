package app.pluuu.kit

import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import kotlinx.serialization.json.add
import com.dokar.quickjs.QuickJs
import com.dokar.quickjs.binding.function
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okio.ByteString.Companion.decodeBase64

/**
 * Ein Plugin im Format von Nuvio: ein kleines Skript, das zu einem Titel Links sucht.
 * @param file Ganze Adresse des Skripts.
 */
@Serializable
data class Plugin(
    val id: String, val name: String, val about: String? = null, val version: String? = null, val file: String, val logo: String? = null, val types: List<String> = listOf("movie", "tv"),
    val languages: List<String> = emptyList(), val isOn: Boolean = true,
)

/** Ein Verzeichnis mit Plugins, so wie jemand es bei GitHub oder anderswo anbietet. */
@Serializable
data class PluginRepo(val url: String, val name: String, val version: String? = null, val plugins: List<Plugin> = emptyList()) {
    val host: String get() = url.toHttpUrlOrNull()?.host.orEmpty()

    /** Neue Angaben, aber die eigene Auswahl bleibt. */
    fun keeping(old: PluginRepo) = copy(plugins = plugins.map { plugin -> old.plugins.firstOrNull { it.id == plugin.id }?.let { plugin.copy(isOn = it.isOn) } ?: plugin })

    companion object {
        /** null: Das ist gar kein Verzeichnis für Plugins. */
        internal fun read(url: String, json: JsonElement): PluginRepo? {
            val base = url.toHttpUrlOrNull() ?: return null
            val entries = if (json is JsonArray) json.filterIsInstance<JsonObject>() else json.each("scrapers")
            val found = entries.mapNotNull { entry ->
                // Skripte kommen nur über eine verschlüsselte Verbindung, sonst könnte sie jemand unterwegs austauschen.
                val file = entry.text("filename")?.let(base::resolve)?.takeIf { it.isHttps || AddonLibrary.isNear(it.host) } ?: return@mapNotNull null
                val id = entry.text("id") ?: return@mapNotNull null
                Plugin(
                    id, entry.text("name") ?: id, entry.text("description"), entry.text("version"), file.toString(), entry.web("logo"), entry.texts("supportedTypes") ?: listOf("movie", "tv"), entry.texts("contentLanguage").orEmpty(),
                    isOn = (entry.child("enabled") == null || entry.flag("enabled")) && "android" !in entry.texts("disabledPlatforms").orEmpty(),
                )
            }.distinctBy { it.id }
            return if (found.isEmpty()) null else PluginRepo(url, json.text("name") ?: base.host, json.text("version"), found)
        }
    }
}

/** Wonach Plugins suchen. Sie kennen Titel nur unter der Nummer bei TMDB. */
internal data class PluginAsk(val tmdb: String, val isMovie: Boolean, val season: Int? = null, val episode: Int? = null)

/** Führt das Skript eines Plugins aus, abgeschottet von Dateien, App und Anmeldung. Es kann nur rechnen und im Netz fragen. */
interface PluginEngine {
    /**
     * @param ask Nach welchem Titel gesucht wird, als JSON.
     * @param mayGoHome Ob es Adressen im Heimnetz fragen darf. Nur, wenn es selbst von dort kommt.
     */
    suspend fun run(code: String, ask: String, mayGoHome: Boolean): JsonArray
}

/** Alle Plugins bekommen zusammen so viel Zeit. Was dann noch fehlt, fehlt. */
private const val PLUGIN_TIME = 25_000L

internal suspend fun AddonLibrary.askPlugins(ask: PluginAsk): List<Pair<String, List<JsonElement>>> = coroutineScope {
    val type = if (ask.isMovie) "movie" else "tv"
    val gate = Semaphore(if (Runtime.getRuntime().availableProcessors() > 4) 5 else 3)
    repos.flatMap { it.plugins }.filter { it.isOn && type in it.types }.map { plugin ->
        async {
            val streams = try {
                withTimeout(PLUGIN_TIME) {
                    gate.withPermit {
                        val code = scripts[plugin.file] ?: load(plugin.file, 15).also { scripts[plugin.file] = it }
                        val question = buildJsonObject {
                            put("id", ask.tmdb)
                            put("type", type)
                            put("season", ask.season)
                            put("episode", ask.episode)
                            put("plugin", plugin.id)
                        }
                        engine.run(code, question.toString(), AddonLibrary.isNear(plugin.file.toHttpUrl().host)).filterIsInstance<JsonObject>().map(::stream)
                    }
                }.also { reports[plugin.file] = if (it.size == 1) "Zuletzt 1 Quelle" else "Zuletzt ${it.size} Quellen" }
            } catch (_: TimeoutCancellationException) {
                reports[plugin.file] = "Hat zu lange gebraucht"
                emptyList()
            } catch (error: AddonException) {
                reports[plugin.file] = "Fehler: ${error.message.orEmpty().take(120)}"
                emptyList()
            }
            plugin.name to streams
        }
    }.awaitAll()
}

/** Bringt den Fund eines Plugins in die Form eines Add-ons. */
private fun stream(found: JsonObject): JsonElement = buildJsonObject {
    val (quality, size) = found.text("quality") to found.text("size")
    val name = found.text("name")
    put("name", if (quality != null && name?.contains(quality, ignoreCase = true) != true) listOfNotNull(name, quality).joinToString(" ") else name)
    put("title", listOfNotNull(found.text("title") ?: found.text("description"), size).joinToString("\n"))
    put("url", found.text("url"))
    put("infoHash", found.text("infoHash"))
    found.child("subtitles")?.let { put("subtitles", it) }
    putJsonObject("behaviorHints") {
        putJsonObject("proxyHeaders") { found.child("headers")?.let { put("request", it) } }
        put("videoSize", bytesOf(size))
    }
}

/** „2.5 GB“ in Bytes. */
internal fun bytesOf(text: String?): Long? = Regex("(\\d+(?:[.,]\\d+)?)\\s*([KMGT])i?B", RegexOption.IGNORE_CASE).find(text.orEmpty())?.destructured?.let { (amount, unit) ->
    (amount.replace(',', '.').toDouble() * Math.pow(1000.0, "KMGT".indexOf(unit.uppercase()) + 1.0)).toLong()
}

/** Der Motor für Plugins: QuickJS. Jeder Lauf bekommt seinen eigenen, danach bleibt nichts übrig. */
class QuickEngine(http: OkHttpClient = SharedHttp, private val stepTime: Long = 12_000) : PluginEngine {
    // Weiterleitungen folgt die App selbst, um jede Adresse zu prüfen. Cookies gibt es nicht, kein Plugin sieht, was ein anderes angefangen hat.
    private val http = http.newBuilder().followRedirects(false).followSslRedirects(false).callTimeout(20, TimeUnit.SECONDS).build()

    private class Mail(val kind: String, val id: Long, val text: String)

    override suspend fun run(code: String, ask: String, mayGoHome: Boolean): JsonArray = coroutineScope {
        val mail = Channel<Mail>(Channel.UNLIMITED)
        var found: String? = null
        var failure: String? = null
        // Zeitgeber und Anfragen des Plugins. Sie enden mit ihm.
        val helpers = CoroutineScope(coroutineContext + Dispatchers.IO + kotlinx.coroutines.SupervisorJob(coroutineContext[kotlinx.coroutines.Job]))
        val engine = QuickJs.create(Dispatchers.Default)
        try {
            engine.memoryLimit = 96L * 1024 * 1024
            // Ein endloses Skript merkt von selbst nicht, dass niemand mehr wartet.
            engine.evaluationTimeoutMillis = stepTime
            var requests = 0
            engine.function("__host") { args ->
                val (kind, id, text) = Triple(args[0].toString(), (args[1] as Number).toLong(), args[2].toString())
                when (kind) {
                    "fetch" -> if (++requests > 200) mail.trySend(Mail("fetchfail", id, "Zu viele Anfragen")) else helpers.launch {
                        mail.send(
                            try {
                                Mail("fetch", id, fetch(text, mayGoHome))
                            } catch (error: IOException) {
                                Mail("fetchfail", id, error.javaClass.simpleName)
                            } catch (error: IllegalArgumentException) {
                                Mail("fetchfail", id, error.javaClass.simpleName)
                            },
                        )
                    }
                    "timer" -> helpers.launch {
                        delay((text.toDoubleOrNull() ?: 0.0).toLong().coerceIn(0, 60_000))
                        mail.send(Mail("timer", id, ""))
                    }
                    "done" -> found = text
                    "fail" -> failure = text
                }
                null
            }
            withContext(Dispatchers.Default) {
                engine.evaluate<Any?>(runtime)
                engine.evaluate<Any?>("__run(${quoted(code)},${quoted(ask)});0")
                while (found == null && failure == null) {
                    val letter = mail.receive()
                    engine.evaluate<Any?>("__deliver(${quoted(letter.kind)},${letter.id},${quoted(letter.text)});0")
                }
            }
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            // Fremder Code: Was auch immer schiefgeht, die App läuft weiter.
            coroutineContext[kotlinx.coroutines.Job]?.let { if (it.isCancelled) throw CancellationException() }
            failure = error.message ?: "Das Skript ist kaputt."
        } finally {
            helpers.coroutineContext[kotlinx.coroutines.Job]?.cancel()
            engine.close()
        }
        Json.parseToJsonElement(found ?: throw AddonException(failure ?: "Das Plugin hat nichts geliefert.")) as? JsonArray ?: JsonArray(emptyList())
    }

    /** Als Text in einem Skript. JSON reicht dafür, nur zwei Zeilentrenner stören. */
    private fun quoted(text: String) = JsonPrimitive(text).toString().replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")

    private suspend fun fetch(text: String, mayGoHome: Boolean): String {
        val ask = Json.parseToJsonElement(text)
        val first = ask.text("url").orEmpty().toHttpUrl()
        var (url, method) = first to (ask.text("method") ?: "GET")
        var body: ByteArray? = (ask.child("text") as? JsonPrimitive)?.content?.toByteArray() ?: ask.text("data")?.decodeBase64()?.toByteArray()
        val headers = (ask.child("headers") as? JsonObject).orEmpty().mapNotNull { (name, value) -> value.asText()?.takeIf { said -> said.none(Char::isISOControl) }?.let { name.lowercase() to it } }.toMap()
        for (hop in 0..10) {
            if (!mayGoHome && AddonLibrary.isNear(url.host)) throw IOException("Diese Adresse ist für Plugins gesperrt.")
            val request = Request.Builder().url(url).apply {
                if ("user-agent" !in headers) header("User-Agent", BROWSER)
                for ((name, value) in headers) {
                    if (name in setOf("host", "content-length", "accept-encoding", "connection", "content-type")) continue
                    // Nach einem Sprung zu einem anderen Rechner gehen Zugangsdaten nicht mit.
                    if (hop > 0 && url.host != first.host && name in setOf("authorization", "cookie")) continue
                    header(name, value)
                }
                val content = if (method == "GET" || method == "HEAD") null else (body ?: ByteArray(0)).toRequestBody(headers["content-type"]?.toMediaTypeOrNull())
                method(method, content)
            }.build()
            val response = http.newCall(request).await()
            val next = response.header("Location")?.takeIf { response.code in setOf(301, 302, 303, 307, 308) }?.let(url::resolve)
            if (next != null && ask.flag("follows") && hop < 10) {
                response.closeLater()
                url = next
                if (response.code == 303 || response.code < 303 && method == "POST") {
                    method = "GET"
                    body = null
                }
                continue
            }
            return response.use { answer ->
                // Ein Film statt einer Seite. Niemand braucht ihn im Arbeitsspeicher.
                if (answer.body.source().request(MOST_BYTES)) throw IOException("Zu groß")
                val raw = answer.body.source().readByteString()
                val kind = answer.body.contentType()
                val isText = kind == null || kind.type == "text" || listOf("json", "xml", "javascript", "urlencoded", "mpegurl").any { it in kind.subtype }
                buildJsonObject {
                    put("status", answer.code)
                    put("statusText", answer.message)
                    put("url", url.toString())
                    put("redirected", hop > 0)
                    putJsonObject("headers") { answer.headers.names().forEach { name -> put(name.lowercase(), answer.headers.values(name).joinToString(", ")) } }
                    putJsonArray("cookies") { answer.headers.values("Set-Cookie").forEach { add(it) } }
                    if (isText) put("text", raw.string(kind?.charset(Charsets.UTF_8) ?: Charsets.UTF_8)) else put("data", raw.base64())
                }.toString()
            }
        }
        throw IOException("Zu viele Weiterleitungen")
    }

    companion object {
        private const val MOST_BYTES = 12_000_000L
        private const val BROWSER = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36"

        /** Die gemeinsame Umgebung, gebaut aus Windows/Plugins/laufzeit.js. */
        private val runtime: String by lazy { QuickEngine::class.java.getResourceAsStream("/plugin-laufzeit.js")!!.use { it.readBytes().decodeToString() } }
    }
}
