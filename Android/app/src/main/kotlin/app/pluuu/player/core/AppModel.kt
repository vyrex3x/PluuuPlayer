package app.pluuu.player.core

import android.content.Context
import android.media.AudioManager
import android.os.Build
import android.provider.Settings
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import app.pluuu.kit.AddonLibrary
import app.pluuu.kit.ClientInfo
import app.pluuu.kit.Credentials
import app.pluuu.kit.Handover
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinException
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.Mix
import app.pluuu.kit.SleepTimer
import app.pluuu.kit.StreamQuality
import app.pluuu.kit.files
import app.pluuu.kit.shuffled
import app.pluuu.kit.JellyfinMediaSource
import app.pluuu.kit.LiveProgram
import app.pluuu.kit.RemoteDevice
import app.pluuu.kit.Ticks
import app.pluuu.kit.UserData
import app.pluuu.player.BuildConfig
import app.pluuu.player.design.AppTheme
import app.pluuu.player.design.MascotLook
import app.pluuu.player.player.PlaybackController
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable

/** @param isPatient Der Server prüft die Quelle erst beim Öffnen. Das kann Minuten dauern. */
data class PlayRequest(val item: JellyfinItem, val fromBeginning: Boolean, val versionId: String? = null, val isPatient: Boolean = false)

/** Öffnet die Auswahl „Quelle wählen". Die Fassungen laden dabei schon. */
class SourceRequest(
    val item: JellyfinItem, val fromBeginning: Boolean, val isDownload: Boolean, val versions: Deferred<List<JellyfinMediaSource>>,
    /** Der Titel soll auf diesem Gerät laufen statt hier. */
    val device: RemoteDevice? = null,
    /** Er läuft dort schon, und nur die Quelle wechselt. */
    val isRunning: Boolean = false,
    /** Sobald der Auftrag an das Gerät hinausgeht. */
    val started: () -> Unit = {},
) {
    /** Fassung, die dort gerade läuft. */
    val playing: String? get() = if (isRunning) device?.playState?.mediaSourceId else null
}

/** Zustand der ganzen App: Anmeldung, Einstellungen und der eine Player. */
class AppModel(context: Context) {
    @Serializable
    private data class SavedSession(val baseUrl: String, val serverName: String, val credentials: Credentials)

    @Serializable
    private data class DeviceIdentity(val id: String = "")

    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    val info: ClientInfo

    var client by mutableStateOf<JellyfinClient?>(null)
        private set
    var serverName by mutableStateOf("")
        private set

    /** Steigt, sobald sich der Fortschritt auf dem Server geändert hat. Ansichten laden dann neu. */
    var libraryVersion by mutableIntStateOf(0)
        private set
    var playRequest by mutableStateOf<PlayRequest?>(null)
    var sourceRequest by mutableStateOf<SourceRequest?>(null)

    /** Ein Fernseher möchte sich mit diesem Handy bei einem Dienst anmelden. */
    var handover by mutableStateOf<Handover?>(null)

    var settings: PlayerSettings by saved("wiedergabe", PlayerSettings())
    var theme: AppTheme by saved("aussehen", AppTheme())
    var playerLook: PlayerLook by saved("player", PlayerLook())
    var mascot: MascotLook by saved("figur", MascotLook())

    val titles = TitleIndex()
    val searches = SearchHistory()
    val trackers = TrackerCenter(scope) { client }
    val discover = DiscoverCenter(trackers, titles, scope)
    val resume = ResumeCenter(trackers, discover)
    val songs = SongCenter(scope, trackers)
    val codecs = DeviceCodecs(context)
    val downloads = DownloadCenter(context, this)
    val playback = PlaybackController(context, this)
    val characters = CharacterCenter(trackers)
    val party = PartyCenter(AppPartyPlayer(this), scope)
    val connect = ConnectCenter(this, scope)
    val wishes = WishCenter(scope) { client }
    val catalog = CatalogCenter(scope, { client }).also { it.found = ::playFound }
    val addons = AddonCenter(scope) { settings.subtitleLanguage }
    val updates = UpdateCenter(context, scope)

    /** Kurze Meldung, zum Beispiel „Theo ist dabei". Verschwindet von selbst. */
    var message by mutableStateOf<String?>(null)
        private set

    /** Der Sender, auf den gerade umgeschaltet wurde. Der Player zeigt ihn kurz groß an. */
    var zapped by mutableStateOf<JellyfinItem?>(null)
        private set
    private val audio = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    private val categories = mutableMapOf<Category, CategoryModel>()
    private var liveModel: LiveModel? = null
    private var recordingCenter: RecordingCenter? = null
    private var isPreparing = false

    init {
        val device = Preferences.load<DeviceIdentity>("geraet")?.takeIf { it.id.isNotEmpty() } ?: DeviceIdentity(UUID.randomUUID().toString()).also { Preferences.save("geraet", it) }
        val name = Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME) ?: "${Build.MANUFACTURER} ${Build.MODEL}"
        info = ClientInfo("Pluuu Player", name, device.id, BuildConfig.VERSION_NAME)
        Vault.load<SavedSession>("anmeldung")?.let {
            client = watched(JellyfinClient(it.baseUrl, info, it.credentials))
            serverName = it.serverName
        }
        addons.attach(client)
        downloads.adopt()
        catalog.restart()
    }

    /** Beim Entdecken gehört deutscher Ton dazu, solange niemand eine andere Sprache gewählt hat. */
    val audioLanguage: String get() = settings.audioLanguage.ifEmpty { if (catalog.isOn) "de" else "" }

    /** Spielt, was die Servererweiterung gefunden hat, ohne noch einmal nachzufragen. */
    private fun playFound(item: JellyfinItem, isChecked: Boolean) {
        libraryChanged()
        mix = null
        if (connect.target != null || party.isActive) return play(item)
        playRequest = PlayRequest(resume.apply(item), fromBeginning = false, isPatient = !isChecked)
    }

    // Kategorien

    fun model(category: Category, client: JellyfinClient) = categories.getOrPut(category) { CategoryModel(category, client, scope) }
    fun recordings(client: JellyfinClient) = recordingCenter ?: RecordingCenter(client).also { recordingCenter = it }

    /** Am Titel selbst zu erkennen, oder weil er in einer Mediathek für Anime steht. */
    fun isAnime(item: JellyfinItem) = item.isAnime || categories[Category.Anime]?.knows(item.id) == true

    fun live(client: JellyfinClient) = liveModel ?: LiveModel(client, scope).also { liveModel = it }

    /** Was auf einem Sender gerade läuft. Während des Schauens wechselt die Sendung. */
    fun programOn(channel: JellyfinItem): LiveProgram? = liveModel?.current(channel.id) ?: channel.currentProgram?.takeIf { it.end?.isAfter(Instant.now()) == true }

    private fun forgetLibrary() {
        resume.forget()
        categories.clear()
        liveModel = null
        recordingCenter = null
        titles.close()
        searchScope = null
        markRequest = null
    }

    // Anmeldung

    /** Das Passwort wird nie gespeichert, nur das Token des Servers. */
    fun signedIn(client: JellyfinClient, serverName: String) {
        val credentials = client.credentials ?: return
        forgetLibrary()
        val session = SavedSession(client.baseUrl, serverName, credentials)
        Vault.save("anmeldung", session)
        remember(session)
        this.serverName = serverName
        addons.attach(client)
        this.client = watched(client)
        downloads.sessionChanged()
        catalog.restart()
        connect.reopen()
    }

    @Serializable
    private data class SavedAccounts(val sessions: List<SavedSession> = emptyList())

    /** Ein Konto, das schon einmal angemeldet war. */
    class Account(val name: String, val server: String, val use: () -> Unit, val forget: () -> Unit)

    private fun SavedSession.isSame(other: SavedSession) = baseUrl == other.baseUrl && credentials.userId == other.credentials.userId
    private fun known() = Vault.load<SavedAccounts>("konten")?.sessions.orEmpty()
    private fun forget(session: SavedSession) = Vault.save("konten", SavedAccounts(known().filterNot { it.isSame(session) }))
    private fun remember(session: SavedSession) = Vault.save("konten", SavedAccounts(listOf(session) + known().filterNot { it.isSame(session) }))

    /** Alle gemerkten Konten. Zum Wechseln genügt ein Druck. */
    fun accounts(): List<Account> = known().map { session ->
        Account(session.credentials.userName, session.serverName, { signedIn(JellyfinClient(session.baseUrl, info, session.credentials), session.serverName) }, { forget(session) })
    }

    /** Zur Auswahl der Konten. Dieses bleibt gemerkt und auf dem Server angemeldet. */
    fun changeAccount() {
        // Wer sich vor dieser Fassung angemeldet hat, steht noch nicht in der Liste.
        client?.let { client -> client.credentials?.let { remember(SavedSession(client.baseUrl, serverName, it)) } }
        leave()
    }

    fun signOut() {
        val old = client
        old?.credentials?.let { forget(SavedSession(old.baseUrl, serverName, it)) }
        leave()
        scope.launch {
            try {
                old?.signOut()
            } catch (_: JellyfinException) {
            }
        }
    }

    private fun leave() {
        mix = null
        playRequest = null
        sourceRequest = null
        party.leave()
        connect.forget()
        connect.close()
        Vault.delete("anmeldung")
        DiskCache.clear()
        forgetLibrary()
        wishes.forget()
        client = null
        addons.attach(null)
        serverName = ""
        catalog.restart()
        downloads.sessionChanged()
    }

    // Abgelaufene Anmeldung

    private var isCheckingSession = false

    /** Warum man wieder bei der Anmeldung steht. */
    var loginNotice: String? = null

    private fun watched(client: JellyfinClient) = client.apply { refused = { scope.launch(Dispatchers.Main) { checkSession(client) } } }

    /** Lehnt der Server das Token überall ab, geht es zurück zur Anmeldung. */
    private suspend fun checkSession(client: JellyfinClient) {
        val credentials = client.credentials ?: return
        if (client !== this.client || isCheckingSession) return
        isCheckingSession = true
        val isOver = try {
            client.isSignedOut()
        } finally {
            isCheckingSession = false
        }
        if (!isOver || client !== this.client) return
        forget(SavedSession(client.baseUrl, serverName, credentials))
        loginNotice = "Deine Anmeldung gilt nicht mehr. Melde dich bitte neu an."
        leave()
    }

    // Abspielen und laden

    fun play(title: JellyfinItem, fromBeginning: Boolean = false) {
        // Wer selbst etwas auswählt, will die zufällige Reihenfolge nicht mehr.
        if (mix?.items?.firstOrNull() !== title) mix = null
        val item = resume.apply(title)
        // Andere Geräte fragen den Server nach dem Titel, und der kennt ihn nicht.
        if (AddonLibrary.owns(item.id) && (connect.target != null || party.isActive)) return say("Titel aus Add-ons laufen nur auf diesem Gerät. Trenne dafür erst die Verbindung.")
        // Verbunden mit einem anderen Gerät läuft der Titel dort, in einer Watch Party bei allen zugleich.
        val start = if (fromBeginning) 0.0 else item.resumeSeconds
        connect.target?.let { return playOn(it, item, fromBeginning) }
        if (party.isActive && item.kind != ItemKind.Channel) return party.play(item, start)
        // Sender haben nur eine Quelle, und Geladenes braucht keine.
        val asks = settings.sourceChoice != SourceChoice.Never && item.kind != ItemKind.Channel && !downloads.isFinished(item.id)
        if (asks) findVersions(item, fromBeginning, isDownload = false, isAlways = settings.sourceChoice == SourceChoice.Always)
        else playRequest = PlayRequest(item, fromBeginning)
    }

    /** Spielt auf dem verbundenen Gerät ab. Gibt es mehrere Quellen, lässt sich vorher eine auswählen, genau wie hier. */
    fun playOn(device: RemoteDevice, item: JellyfinItem, fromBeginning: Boolean = false, started: () -> Unit = {}) {
        if (settings.sourceChoice != SourceChoice.Never && item.kind != ItemKind.Channel)
            return findVersions(item, fromBeginning, isDownload = false, isAlways = settings.sourceChoice == SourceChoice.Always, device, started = started)
        connect.play(item, if (fromBeginning) 0.0 else item.resumeSeconds)
        started()
    }

    /** Andere Quelle für das, was auf dem verbundenen Gerät gerade läuft. Es geht dort an derselben Stelle weiter. */
    fun changeSource(device: RemoteDevice) {
        device.nowPlayingItem?.let { findVersions(it, false, isDownload = false, isAlways = true, device, isRunning = true) }
    }

    /** Spielt hier ab, ohne zu fragen, zum Beispiel weil ein anderes Gerät es so möchte. */
    fun playHere(item: JellyfinItem, startSeconds: Double?, version: String? = null) {
        val start = startSeconds ?: 0.0
        playRequest = PlayRequest(item.copy(userData = (item.userData ?: UserData()).copy(playbackPositionTicks = Ticks.from(start))), fromBeginning = start < 1, versionId = version)
    }

    /** Qualität, die gerade gilt: im Mobilfunk die für unterwegs, falls eine eingestellt ist. */
    var quality: StreamQuality
        get() = settings.mobileQuality?.takeIf { downloads.isMobile } ?: settings.quality
        set(value) {
            settings = if (settings.mobileQuality != null && downloads.isMobile) settings.copy(mobileQuality = value) else settings.copy(quality = value)
        }

    fun playNext() {
        if (party.next()) return
        scope.launch { playback.nextEpisode()?.let(::startNext) }
    }

    /** Zufällig ausgewählte Titel beginnen vorn, die nächste Folge an der gemerkten Stelle. */
    fun startNext(next: JellyfinItem) = playback.start(resume.apply(next), fromBeginning = mix?.contains(next.id) == true)

    /** Was beim zufälligen Abspielen noch kommt. */
    var mix: Mix? = null
        private set

    /** Gilt über mehrere Folgen hinweg, bis er abläuft oder der Player zugeht. */
    var sleep by mutableStateOf<SleepTimer?>(null)

    /** Spielt eine ganze Serie oder Mediathek in zufälliger Reihenfolge. */
    fun shuffle(parentId: String?, types: List<String>) {
        val client = client ?: return
        scope.launch {
            try {
                val found = client.shuffled(parentId, types)
                if (client !== this@AppModel.client) return@launch
                if (found.isEmpty()) return@launch say("Hier gibt es nichts zum Abspielen.")
                mix = Mix(found)
                play(found[0], fromBeginning = true)
            } catch (error: JellyfinException) {
                say(Formats.errorText(error))
            }
        }
    }

    /** Spielt eine Liste der Reihe nach. */
    fun playAll(items: List<JellyfinItem>) {
        val first = items.firstOrNull() ?: return
        mix = Mix(items)
        play(first, fromBeginning = true)
    }

    /** Ganze Staffel oder Serie als gesehen oder ungesehen markieren. Davor fragt die App nach. */
    class MarkRequest(val title: String, val ids: List<String>, val isPlayed: Boolean)

    var markRequest by mutableStateOf<MarkRequest?>(null)

    /** Bereich, in dem die Suche sucht. null: überall. */
    var searchScope by mutableStateOf<Category?>(null)

    fun setPlayed(isPlayed: Boolean, item: JellyfinItem) {
        val request = MarkRequest(item.title, listOf(item.id), isPlayed)
        if (item.kind == ItemKind.Series || item.kind == ItemKind.Season) markRequest = request else mark(request)
    }

    fun mark(request: MarkRequest) = change { client -> request.ids.forEach { client.setPlayed(request.isPlayed, it) } }
    fun setFavorite(isFavorite: Boolean, item: JellyfinItem) = change { it.setFavorite(isFavorite, item.id) }

    private fun change(work: suspend (JellyfinClient) -> Unit) {
        val client = client ?: return
        scope.launch {
            try {
                work(client)
            } catch (error: JellyfinException) {
                say("Das hat nicht geklappt: ${Formats.errorText(error)}")
            }
            // Auch nach einem Fehler: Ein Teil der Folgen kann schon markiert sein.
            if (client === this@AppModel.client) libraryChanged()
        }
    }

    /** Wechselt im Player zu einer Folge, in der Watch Party für alle. */
    fun playEpisode(episode: JellyfinItem) {
        if (episode.id == playback.item?.id) return
        val item = resume.apply(episode)
        if (party.isActive) party.play(item, item.resumeSeconds) else playback.start(item)
    }

    private var zaps = 0

    /** Nächster oder voriger Sender, in der Reihenfolge der Senderliste. 1: eins weiter runter, -1: eins hoch. */
    fun zap(step: Int) {
        val (model, channel) = (client?.let(::live) ?: return) to (playback.item?.takeIf { it.kind == ItemKind.Channel } ?: return)
        val wish = ++zaps
        if (!model.knows(channel.id) && (model.isLoading || model.channels.isNullOrEmpty())) {
            // Ein anderes Gerät kann einen Sender öffnen, bevor hier je eine Liste geladen wurde. Der Tastendruck gilt dann, sobald sie da ist, falls noch derselbe Sender läuft.
            scope.launch {
                if (model.waitFor(channel.id) && wish == zaps && playRequest != null && playback.item?.id == channel.id) zap(step)
            }
            return
        }
        val next = model.neighbor(channel.id, step) ?: return
        val now = Instant.now()
        model.need(listOf(next.id), now, now.plusSeconds(10_800))
        zapped = next
        playRequest = PlayRequest(model.withProgram(next), fromBeginning = true)
        scope.launch {
            delay(5000)
            if (zapped == next) zapped = null
        }
    }

    /** Schaltet auf einen bestimmten Sender um. */
    fun tune(channel: JellyfinItem) {
        val model = client?.let(::live) ?: return
        zaps++
        playRequest = PlayRequest(model.withProgram(channel), fromBeginning = true)
    }

    /** Lautstärke des Geräts von 0 bis 100. */
    var volume: Int
        get() = audio.getStreamVolume(AudioManager.STREAM_MUSIC) * 100 / audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
        set(value) {
            runCatching { audio.setStreamVolume(AudioManager.STREAM_MUSIC, Math.round(value.coerceIn(0, 100) * audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC) / 100f), 0) }
            playback.reportSoon()
        }
    var isMuted: Boolean
        get() = audio.isStreamMute(AudioManager.STREAM_MUSIC)
        set(value) {
            runCatching { audio.adjustStreamVolume(AudioManager.STREAM_MUSIC, if (value) AudioManager.ADJUST_MUTE else AudioManager.ADJUST_UNMUTE, 0) }
            playback.reportSoon()
        }

    fun say(text: String) {
        message = text
        scope.launch {
            delay(5000)
            if (message == text) message = null
        }
    }

    fun download(item: JellyfinItem) {
        if (settings.downloadQuality == DownloadQuality.Ask) findVersions(item, false, isDownload = true, isAlways = false) else downloads.add(item)
    }

    /** Holt die Fassungen und fragt nur nach, wenn es etwas zu wählen gibt. */
    private fun findVersions(
        item: JellyfinItem, fromBeginning: Boolean, isDownload: Boolean, isAlways: Boolean, device: RemoteDevice? = null, isRunning: Boolean = false, started: () -> Unit = {},
    ) {
        val client = client ?: return
        if (isPreparing) return
        isPreparing = true
        val request = SourceRequest(item, fromBeginning, isDownload, scope.async { client.files(item, codecs.profile) }, device, isRunning, started)
        scope.launch {
            // Antwortet der Server sofort und gibt es nur eine Fassung, startet der Film ohne Umweg.
            val versions = withTimeoutOrNull(700) { runCatching { request.versions.await() }.getOrNull() }
            isPreparing = false
            if (versions != null && versions.size < 2 && !isAlways) choose(versions.firstOrNull(), request) else sourceRequest = request
        }
    }

    fun choose(version: JellyfinMediaSource?, request: SourceRequest) {
        sourceRequest = null
        if (request.device != null) {
            // Wer inzwischen ein anderes Gerät gewählt oder die Verbindung getrennt hat, meint diesen Auftrag nicht mehr.
            if (connect.target?.isSame(request.device) != true) return
            if (AddonLibrary.ownsFile(version?.id)) return say("Quellen aus Add-ons laufen nur auf diesem Gerät.")
            // Läuft diese Quelle dort schon, soll der Film nicht neu beginnen.
            if (request.isRunning && (version == null || version.id == request.playing)) return
            connect.play(version?.owner ?: request.item, if (request.isRunning) connect.position() else if (request.fromBeginning) 0.0 else request.item.resumeSeconds, version?.id)
            return request.started()
        }
        val item = version?.owner ?: request.item
        if (request.isDownload) downloads.add(item, version) else playRequest = PlayRequest(item, request.fromBeginning, version?.id, isPatient = catalog.isOn && version?.isUnchecked == true && !AddonLibrary.ownsFile(version.id))
    }

    fun libraryChanged() {
        libraryVersion++
    }
}

/** Wert, der sich beim Ändern von selbst speichert. */
private inline fun <reified T> saved(key: String, default: T) = object : kotlin.properties.ReadWriteProperty<Any?, T> {
    private var value by mutableStateOf(Preferences.load<T>(key) ?: default)
    override fun getValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>): T = value
    override fun setValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>, value: T) {
        if (this.value == value) return
        this.value = value
        background.launch { Preferences.save(key, value) }
    }
}
