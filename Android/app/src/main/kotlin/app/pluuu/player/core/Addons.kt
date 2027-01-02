package app.pluuu.player.core

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import app.pluuu.kit.AddonCatalog
import app.pluuu.kit.AddonException
import app.pluuu.kit.AddonLibrary
import app.pluuu.kit.AddonMark
import app.pluuu.kit.InstalledAddon
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinException
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.PluginRepo
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonElement

/** Eine Reihe aus Add-ons. Ohne [catalog] ist sie schon vollständig. */
data class AddonShelf(val id: String, val title: String, val items: List<JellyfinItem>, val addon: InstalledAddon? = null, val catalog: AddonCatalog? = null)

/** Add-ons im Format von Stremio und Plugins im Format von Nuvio. Jedes Konto hat seine eigenen. Ohne sie fragt hier niemand irgendetwas. */
class AddonCenter(private val scope: CoroutineScope, private val language: () -> String) {
    @Serializable
    private data class Mine(val installed: List<JsonElement> = emptyList(), val marks: Map<String, AddonMark> = emptyMap(), val repos: List<PluginRepo> = emptyList())

    @Serializable
    private data class Saved(val accounts: Map<String, Mine> = emptyMap())

    private var account: String? = null
    private var library = AddonLibrary()
    private var loadedAt = 0L
    private var loading: Job? = null

    var installed by mutableStateOf<List<InstalledAddon>>(emptyList())
        private set
    var repos by mutableStateOf<List<PluginRepo>>(emptyList())
        private set
    private var lists by mutableStateOf<List<AddonShelf>>(emptyList())
    private var started by mutableStateOf<List<JellyfinItem>>(emptyList())
    private var favorites by mutableStateOf<List<JellyfinItem>>(emptyList())

    val isEmpty: Boolean get() = installed.isEmpty()
    val hasSources: Boolean get() = installed.any { it.isOn && it.manifest.has("stream") } || repos.any { repo -> repo.plugins.any { it.isOn } }
    val shelves: List<AddonShelf>
        get() = listOfNotNull(
            if (started.isEmpty()) null else AddonShelf("weiter", "Weiterschauen aus Add-ons", started), if (favorites.isEmpty()) null else AddonShelf("gemerkt", "Favoriten aus Add-ons", favorites),
        ) + lists

    /** Was ein Plugin zuletzt gemeldet hat. */
    fun report(file: String): String? = library.reports[file]

    /** Beginnt für ein Konto von vorn. Vom vorigen bleibt nichts übrig. */
    fun attach(client: JellyfinClient?) {
        loading?.cancel()
        val account = client?.credentials?.let { "${client.baseUrl}|${it.userId}" }
        val library = AddonLibrary()
        this.account = account
        this.library = library
        loadedAt = 0
        lists = emptyList()
        started = emptyList()
        favorites = emptyList()
        client?.addons = library
        val mine = account?.let { Vault.load<Saved>(FILE)?.accounts?.get(it) }
        library.installed = mine?.installed.orEmpty().mapNotNull { entry ->
            // Ein Eintrag, der sich nicht mehr lesen lässt, nimmt die anderen nicht mit.
            runCatching { storeJson.decodeFromJsonElement(InstalledAddon.serializer(), entry) }.getOrNull()
        }
        library.repos = mine?.repos.orEmpty()
        library.restore(mine?.marks.orEmpty())
        installed = library.installed
        repos = library.repos
        speak()
        if (account != null) library.marksChanged = { background.launch { save(account, library) } }
    }

    private fun speak() {
        library.languages = listOf(language().uppercase(), "DE", "EN").filter { it.isNotEmpty() }
    }

    private fun save(account: String, library: AddonLibrary) = synchronized(FILE) {
        val mine = Mine(library.installed.map { storeJson.encodeToJsonElement(InstalledAddon.serializer(), it) }, library.marks, library.repos)
        Vault.save(FILE, Saved(Vault.load<Saved>(FILE)?.accounts.orEmpty() + (account to mine)))
    }

    private fun change(installed: List<InstalledAddon> = this.installed, repos: List<PluginRepo> = this.repos) {
        val account = account ?: return
        val library = library
        val isNew = installed != this.installed
        library.installed = installed
        library.repos = repos
        this.installed = installed
        this.repos = repos
        background.launch { save(account, library) }
        if (!isNew) return
        loadedAt = 0
        lists = emptyList()
        load()
    }

    // Eintragen und verwalten

    /** Trägt ein Add-on oder ein Verzeichnis mit Plugins ein und liefert seinen Namen. */
    suspend fun add(address: String): String {
        val library = library
        val (addon, repo) = withContext(Dispatchers.Default) { library.lookFor(address) }
        if (library !== this.library) throw AddonException("Das Konto hat inzwischen gewechselt.")
        if (repo != null) {
            update(repo)
            return repo.name
        }
        // Dieselbe Adresse noch einmal frischt nur auf. Mit anderer Einstellung darf dasselbe Add-on mehrmals da sein.
        val known = installed.firstOrNull { it.url == addon!!.url }
        if (known != null) update(addon!!.copy(isOn = known.isOn, onHome = known.onHome)) else change(installed + addon!!)
        return addon.manifest.name
    }

    fun update(addon: InstalledAddon) = change(installed.map { if (it.url == addon.url) addon else it })
    fun remove(addon: InstalledAddon) = change(installed.filter { it.url != addon.url })
    fun update(repo: PluginRepo) = change(repos = if (repos.any { it.url == repo.url }) repos.map { if (it.url == repo.url) repo else it } else repos + repo)
    fun remove(repo: PluginRepo) = change(repos = repos.filter { it.url != repo.url })

    /** Weiter vorn heißt: Seine Reihen und Quellen stehen oben. */
    fun move(addon: InstalledAddon, step: Int) {
        val list = installed.toMutableList()
        val from = list.indexOfFirst { it.url == addon.url }
        if (from < 0 || from + step !in list.indices) return
        list.add(from + step, list.removeAt(from))
        change(list)
    }

    // Reihen

    /** Alle Reihen für die Startseite. Die Listen nach einer halben Stunde neu, Angefangenes jedes Mal. */
    fun load(isForced: Boolean = false) {
        speak()
        loading?.cancel()
        val library = library
        if (installed.isEmpty() && library.marks.isEmpty()) return
        loading = scope.launch {
            val now = System.currentTimeMillis()
            val (going, loved) = withContext(Dispatchers.Default) {
                try {
                    library.started()
                } catch (_: JellyfinException) {
                    emptyList()
                } to library.favorites
            }
            started = going
            favorites = loved
            if (!isForced && now - loadedAt < 30 * 60_000) return@launch
            // Manche Add-ons bringen hundert Listen mit. Ein Fire TV Stick käme damit nicht zurecht.
            val found = withContext(Dispatchers.Default) {
                library.rows.take(30).map { (addon, list) ->
                    async {
                        try {
                            AddonShelf("${addon.url} ${list.type} ${list.id}", list.title, library.titles(addon, list), addon, list)
                        } catch (_: AddonException) {
                            null
                        }
                    }
                }.awaitAll()
            }
            val full = found.filterNotNull().filter { it.items.isNotEmpty() }.distinctBy { it.id }
            // Ohne Netz bleibt stehen, was schon da war.
            if (full.isNotEmpty() || found.isEmpty()) lists = full
            if (found.none { it == null }) loadedAt = now
        }
    }

    suspend fun search(term: String): List<JellyfinItem> = withContext(Dispatchers.Default) { library.search(term) }
    suspend fun titles(shelf: AddonShelf, skip: Int): List<JellyfinItem> = withContext(Dispatchers.Default) { library.titles(shelf.addon!!, shelf.catalog!!, skip = skip) }

    companion object {
        private const val FILE = "addons"

        /** Zwei Add-ons, die das Team von Stremio selbst betreibt. Nur als Vorschlag, eingetragen ist nichts. */
        val suggestions = listOf(
            Triple("Cinemeta", "Listen, Suche und Beschreibungen für Filme und Serien", "https://v3-cinemeta.strem.io/manifest.json"),
            Triple("OpenSubtitles", "Untertitel in vielen Sprachen", "https://opensubtitles-v3.strem.io/manifest.json"),
        )
    }
}
