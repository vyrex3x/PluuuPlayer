package app.pluuu.player.player

import android.content.Context
import android.net.Uri
import android.os.Looper
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.ForwardingPlayer
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.Tracks
import androidx.media3.common.VideoSize
import androidx.media3.common.text.CueGroup
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.ResolvingDataSource
import androidx.media3.datasource.okhttp.OkHttpDataSource
import androidx.media3.effect.LanczosResample
import androidx.media3.exoplayer.DecoderReuseEvaluation
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.exoplayer.audio.AudioCapabilities
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.ForwardingRenderer
import androidx.media3.exoplayer.Renderer
import androidx.media3.exoplayer.text.TextOutput
import androidx.media3.exoplayer.audio.DefaultAudioSink
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.extractor.DefaultExtractorsFactory
import androidx.media3.extractor.metadata.Chapter as FileChapter
import androidx.media3.session.MediaSession
import app.pluuu.kit.AudioTrack
import app.pluuu.kit.Chapter
import app.pluuu.kit.Chapters
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinException
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinMediaSource
import app.pluuu.kit.JellyfinStream
import app.pluuu.kit.LosslessAudio
import app.pluuu.kit.MediaBadges
import app.pluuu.kit.PlaybackPlan
import app.pluuu.kit.RemoteChoice
import app.pluuu.kit.RangeSupport
import app.pluuu.kit.RemoteReport
import app.pluuu.kit.SharedHttp
import app.pluuu.kit.SoundClip
import app.pluuu.kit.StreamCandidate
import app.pluuu.kit.StreamMethod
import app.pluuu.kit.StreamOptions
import app.pluuu.kit.StreamProbe
import app.pluuu.kit.StreamQuality
import app.pluuu.kit.Ticks
import app.pluuu.kit.AddonLibrary
import app.pluuu.kit.AudioLayout
import app.pluuu.kit.SkipKind
import app.pluuu.kit.SkipMode
import app.pluuu.kit.SkipPart
import app.pluuu.kit.SkipParts
import app.pluuu.kit.TrackingEvent
import app.pluuu.kit.skipParts
import app.pluuu.kit.TranscodeSelection
import app.pluuu.kit.VersionInfo
import app.pluuu.kit.chapters
import app.pluuu.kit.closeLiveStream
import app.pluuu.kit.playbackPlan
import app.pluuu.kit.reportProgress
import app.pluuu.kit.reportStart
import app.pluuu.kit.reportStop
import app.pluuu.player.BuildConfig
import app.pluuu.player.core.AppModel
import app.pluuu.player.core.DtsOutput
import app.pluuu.player.core.Formats
import app.pluuu.player.core.ReportLine
import android.media.AudioDeviceInfo
import android.media.AudioManager
import java.util.Locale
import app.pluuu.player.core.attempt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Kapitel, die in der Datei selbst stehen. */
@OptIn(UnstableApi::class)
private fun chaptersOf(tracks: Tracks): List<Triple<Double, String?, String?>> = tracks.groups.flatMap { group -> (0 until group.length).mapNotNull { group.getTrackFormat(it).metadata } }
    .flatMap { metadata -> (0 until metadata.length()).map(metadata::get) }.filterIsInstance<FileChapter>().filter { !it.isHidden && it.startTimeMs != C.TIME_UNSET }
    .map { Triple(it.startTimeMs / 1000.0, it.title?.value, null) }

/** Eine Ton- oder Untertitelspur, wie der Player sie in der Datei findet. */
@OptIn(UnstableApi::class)
class PlayerTrack(internal val group: Tracks.Group, private val index: Int) {
    private val format: Format = group.getTrackFormat(index)
    val isAudio = group.type == C.TRACK_TYPE_AUDIO
    val isSelected = group.isTrackSelected(index)
    val isSupported = group.isTrackSupported(index)
    val channels = format.channelCount.coerceAtLeast(0)
    internal val selection get() = TrackSelectionOverride(group.mediaTrackGroup, index)

    private val codec: String = when (format.sampleMimeType) {
        MimeTypes.AUDIO_TRUEHD -> "truehd"
        MimeTypes.AUDIO_E_AC3, MimeTypes.AUDIO_E_AC3_JOC -> "eac3"
        MimeTypes.AUDIO_AC3 -> "ac3"
        MimeTypes.AUDIO_DTS, MimeTypes.AUDIO_DTS_HD, MimeTypes.AUDIO_DTS_EXPRESS, MimeTypes.AUDIO_DTS_X -> "dts"
        MimeTypes.AUDIO_AAC -> "aac"
        MimeTypes.AUDIO_RAW -> "pcm_"
        else -> format.sampleMimeType?.substringAfter('/')?.removePrefix("x-").orEmpty()
    }
    private val profile = if (format.sampleMimeType == MimeTypes.AUDIO_DTS_HD) "DTS-HD" else null

    val isLossless: Boolean get() = LosslessAudio.isLossless(codec, profile)

    /** Zum Vergleichen mit den anderen Spuren. [id] ist nur die Stelle in der Liste. */
    internal fun forChoice(id: Int) = AudioTrack(
        // Media3 nennt nur „DTS-HD“. Fast immer ist damit Master Audio gemeint.
        id, format.language, codec, if (profile == "DTS-HD") "DTS-HD MA" else profile, format.channelCount.coerceAtLeast(0), format.selectionFlags and C.SELECTION_FLAG_DEFAULT != 0,
        format.sampleMimeType == MimeTypes.AUDIO_E_AC3_JOC, format.sampleMimeType == MimeTypes.AUDIO_DTS_X,
        format.roleFlags and (C.ROLE_FLAG_COMMENTARY or C.ROLE_FLAG_DESCRIBES_VIDEO) != 0 || listOf("comment", "kommentar").any { it in format.label.orEmpty().lowercase() },
    )

    val formatName: String
        get() = if (isAudio) MediaBadges.audioName(codec, profile, format.sampleMimeType == MimeTypes.AUDIO_E_AC3_JOC, format.sampleMimeType == MimeTypes.AUDIO_DTS_X) else subtitleName

    private val subtitleName: String
        get() {
            val type = format.codecs?.takeIf { format.sampleMimeType == MimeTypes.APPLICATION_MEDIA3_CUES } ?: format.sampleMimeType.orEmpty()
            return when (type) {
                MimeTypes.APPLICATION_SUBRIP -> "SRT"
                MimeTypes.TEXT_SSA -> "ASS"
                MimeTypes.TEXT_VTT, MimeTypes.APPLICATION_MP4VTT -> "VTT"
                MimeTypes.APPLICATION_PGS -> "PGS"
                MimeTypes.APPLICATION_VOBSUB -> "DVD"
                MimeTypes.APPLICATION_DVBSUBS -> "DVB"
                MimeTypes.APPLICATION_TTML -> "TTML"
                else -> ""
            }
        }

    val title: String
        get() {
            val language = Formats.language(format.language) ?: format.label ?: "Unbekannt"
            return listOfNotNull(
                language, formatName.ifEmpty { null }, if (isAudio) MediaBadges.channelLayout(format.channelCount) else null,
                if (isAudio && LosslessAudio.isLossless(codec, profile)) "Lossless" else null, if (format.selectionFlags and C.SELECTION_FLAG_FORCED != 0) "Erzwungen" else null,
                if (format.roleFlags and C.ROLE_FLAG_DESCRIBES_MUSIC_AND_SOUND != 0) "Für Hörgeschädigte" else null,
                // Der Name aus der Datei hilft, wenn es mehrere Spuren in derselben Sprache gibt.
                format.label?.takeIf { it != language && it.length < 60 }, if (!isSupported) "geht auf diesem Gerät nicht" else null,
            ).joinToString(" · ")
        }
}

/** Was jemand am Player bedient. Bei einer Watch Party gilt das für alle und geht deshalb erst an die Gruppe. */
sealed interface PlayerWish {
    data class Pause(val isPaused: Boolean) : PlayerWish
    data class Seek(val seconds: Double) : PlayerWish
    data object Speed : PlayerWish
}

/** Verbindet Jellyfin mit dem Player: startet Titel, meldet den Fortschritt und räumt auf. Läuft auf dem Thread der Oberfläche. */
@OptIn(UnstableApi::class)
class PlaybackController(private val context: Context, private val app: AppModel) {
    var player by mutableStateOf<ExoPlayer?>(null)
        private set
    var item by mutableStateOf<JellyfinItem?>(null)
        private set
    var plan by mutableStateOf<PlaybackPlan?>(null)
        private set

    /** Der Weg, über den der Film gerade läuft. */
    var active by mutableStateOf<StreamCandidate?>(null)
        private set
    var failure by mutableStateOf<String?>(null)
        private set

    /** Kurzer Hinweis über dem Bild, zum Beispiel wenn Spulen nicht geht. */
    var notice by mutableStateOf<String?>(null)
        private set
    var isFinished by mutableStateOf(false)
        private set
    var isPaused by mutableStateOf(false)
        private set
    var hasPicture by mutableStateOf(false)
        private set
    var isBuffering by mutableStateOf(false)
        private set
    var position by mutableDoubleStateOf(0.0)
        private set
    var buffered by mutableDoubleStateOf(0.0)
        private set
    var speed by mutableFloatStateOf(1f)
        private set
    var audioTracks by mutableStateOf<List<PlayerTrack>>(emptyList())
        private set
    var subtitleTracks by mutableStateOf<List<PlayerTrack>>(emptyList())
        private set
    var cues by mutableStateOf(CueGroup.EMPTY_TIME_ZERO)
        private set
    var videoSize by mutableStateOf(VideoSize.UNKNOWN)
        private set
    var videoFormat by mutableStateOf<Format?>(null)
        private set
    private var engineDuration by mutableDoubleStateOf(0.0)

    /** Alles, was der Server zum laufenden Titel weiß. Kommt kurz nach dem Start. */
    /** Ob der laufende Titel ein Anime ist. Bei Folgen weiß das oft nur die Serie, deshalb steht es erst nach einem Moment fest. */
    var isAnime by mutableStateOf(false)
        private set
    var details by mutableStateOf<JellyfinItem?>(null)
        private set

    /** Alle Quellen des Titels. Ist eine gewählt, nennt der Server beim Abspielen nur noch diese, die ganze Liste steht dann in den Angaben zum Titel. */
    val versions: List<JellyfinMediaSource>
        get() {
            val (offered, all) = plan?.versions.orEmpty() to details?.mediaSources.orEmpty()
            return if (!AddonLibrary.ownsFile(plan?.source?.id) && all.size > offered.size) all else offered
        }
    private var fileChapters by mutableStateOf<List<Triple<Double, String?, String?>>>(emptyList())
    private val knownChapters by derivedStateOf {
        if (isLive) emptyList() else details?.let { client?.chapters(it, duration) }.orEmpty().ifEmpty { Chapters.tidy(fileChapters, duration) }
    }
    val hasChapters: Boolean get() = knownChapters.isNotEmpty()

    /** Kapitel vom Server, sonst aus der Datei. Gibt es keine, stehen hier feste Abschnitte. */
    val chapters: List<Chapter> by derivedStateOf { knownChapters.ifEmpty { if (isLive) emptyList() else Chapters.sections(duration) } }
    private var audioEncoding by mutableStateOf(C.ENCODING_INVALID)
    private var audioChannels by mutableStateOf(0)

    /** Was gerade durch die Leitung kommt, in Bit je Sekunde. */
    private var networkSpeed by mutableStateOf(0L)
    private var lostFrames by mutableStateOf(0)

    /** Die App rechnet das Bild gerade selbst hoch. */
    var isSharpened by mutableStateOf(false)
        private set
    private var sharpenedAt = 0L

    /** Rechnet kleine Videos schärfer hoch, als es die meisten Geräte tun. HDR bleibt immer unverändert. */
    private fun sharpen(player: ExoPlayer, plan: PlaybackPlan) {
        val (stream, screen) = plan.source.videoStream to context.resources.displayMetrics
        val (width, height) = maxOf(screen.widthPixels, screen.heightPixels) to minOf(screen.widthPixels, screen.heightPixels)
        val isSmall = stream != null && (stream.videoRangeType ?: "SDR") == "SDR" && (stream.height ?: 0) in 1..1088 && (stream.width ?: 0) < width * 0.95
        val wants = app.settings.sharpens && isSmall && !plan.source.isLive
        if (!wants && !isSharpened) return
        player.setVideoEffects(if (wants) listOf(LanczosResample.scaleToFit(width, height)) else emptyList())
        isSharpened = wants
        sharpenedAt = System.currentTimeMillis()
    }

    /** Fallen dabei dauernd Bilder aus, ist ein flüssiges Bild wichtiger als ein scharfes. */
    private fun watchSharpening() {
        if (!isSharpened || lostFrames < 60 || System.currentTimeMillis() - sharpenedAt < 4000) return
        isSharpened = false
        player?.setVideoEffects(emptyList())
        say("Das Hochrechnen ist aus, weil das Gerät nicht hinterherkam.")
    }
    private var decoder by mutableStateOf<String?>(null)

    /** Intro und Abspann. Weiß der Server nichts davon, verraten es manchmal die Kapitel. */
    private var serverParts by mutableStateOf<List<SkipPart>>(emptyList())
    private val parts by derivedStateOf { if (isLive) emptyList() else serverParts.ifEmpty { SkipParts.fromChapters(knownChapters, duration) } }

    /** Der Teil, den man gerade überspringen kann. */
    val skippable: SkipPart? get() = SkipParts.current(parts, position)?.takeIf { mode(it.kind) != SkipMode.Off }
    private val skipped = mutableSetOf<SkipPart>()
    private fun mode(kind: SkipKind) = if (kind == SkipKind.Outro || kind == SkipKind.Preview) app.settings.outro else app.settings.intro

    /** true: Die Watch Party kümmert sich darum, der Player macht selbst nichts. */
    var wishes: ((PlayerWish) -> Boolean)? = null

    /** Der nächste Titel bleibt am Anfang stehen, bis alle so weit sind. */
    var startsPaused = false

    private var client: JellyfinClient? = null
    private var session: MediaSession? = null
    private var opening: Job? = null
    private var loading: CompletableDeferred<String?>? = null
    private var ticking: Job? = null
    private var retries = 0
    private var retriedAt = 0L
    private var hasReportedStart = false
    private var lastTracked = TrackingEvent.Stop
    var selection by mutableStateOf(TranscodeSelection())
        private set

    /** Ein geöffneter Sender, den der Server noch nicht als laufend kennt. Den muss die App selbst wieder freigeben. */
    private var openChannel: String? = null

    /** Letzte Meldung an den Server. Erst danach ist der Anschluss für den nächsten Sender frei. */
    private var released: Job? = null
    private var ear: ListeningSink? = null

    val isLive: Boolean get() = item?.kind == ItemKind.Channel || plan?.source?.isLive == true
    val isTranscoding: Boolean get() = active?.method == StreamMethod.Transcode
    val isBusy: Boolean get() = failure == null && (!hasPicture || isBuffering)

    /** Länge des Films. Kennt der Player sie nicht, gilt die Angabe des Servers. */
    val duration: Double get() = if (engineDuration > 0) engineDuration else plan?.source?.runTimeTicks?.let(Ticks::seconds) ?: item?.runtimeSeconds ?: 0.0

    // Zeit verschieben

    /** Ton und Untertitel gegen das Bild, in Sekunden. Plus: später. Gilt für diesen Titel. */
    var audioDelay by mutableDoubleStateOf(0.0)
        private set
    var subtitleDelay by mutableDoubleStateOf(0.0)
        private set

    @Volatile
    private var subtitleDelayUs = 0L

    fun setDelays(audio: Double, subtitles: Double) {
        audioDelay = Math.round(audio.coerceIn(-5.0, 5.0) * 100) / 100.0
        subtitleDelay = Math.round(subtitles.coerceIn(-60.0, 60.0) * 100) / 100.0
        ear?.delayUs = (audioDelay * 1e6).toLong()
        subtitleDelayUs = (subtitleDelay * 1e6).toLong()
    }

    /** Öffnet den Titel an derselben Stelle neu, zum Beispiel weil der Server einen Untertitel dazubekommen hat. */
    fun reload() = open(plan?.source?.id, null, selection, position)

    // Starten und stoppen

    private fun makePlayer(): ExoPlayer {
        val renderers = object : DefaultRenderersFactory(context) {
            override fun buildAudioSink(context: Context, enableFloatOutput: Boolean, enableAudioTrackPlaybackParams: Boolean): AudioSink {
                val sink = DefaultAudioSink.Builder(context).setEnableFloatOutput(enableFloatOutput).setEnableAudioOutputPlaybackParameters(enableAudioTrackPlaybackParams)
                val shape = app.settings.shape
                sink.setAudioProcessors(arrayOf(ShapingProcessor(shape, outputChannels())))
                // Ohne Durchreichen decodiert das Gerät alles selbst. Dasselbe gilt, wenn die App am Ton etwas ändern soll.
                if (!app.settings.passesAudioThrough || shape.changesSound || shape.upmixes || shape.layout == AudioLayout.Stereo || shape.layout == AudioLayout.Surround71)
                    sink.setAudioCapabilities(AudioCapabilities.DEFAULT_AUDIO_CAPABILITIES)
                else if (shape.layout == AudioLayout.Surround51) sink.setAudioCapabilities(only(context, C.ENCODING_AC3, C.ENCODING_E_AC3))
                // Soll DTS umgewandelt werden, geht nur der Rest unverändert hinaus.
                else if (app.settings.dts != DtsOutput.Automatic || shape.layout == AudioLayout.Atmos)
                    sink.setAudioCapabilities(only(context, C.ENCODING_AC3, C.ENCODING_E_AC3, C.ENCODING_E_AC3_JOC, C.ENCODING_AC4, C.ENCODING_DOLBY_TRUEHD))
                return ListeningSink(sink.build()).also {
                    ear = it
                    it.delayUs = (audioDelay * 1e6).toLong()
                }
            }

            override fun buildTextRenderers(context: Context, output: TextOutput, outputLooper: Looper, extensionRendererMode: Int, out: ArrayList<Renderer>) {
                val own = ArrayList<Renderer>()
                super.buildTextRenderers(context, output, outputLooper, extensionRendererMode, own)
                own.mapTo(out) { inner ->
                    object : ForwardingRenderer(inner) {
                        override fun render(positionUs: Long, elapsedRealtimeUs: Long) = super.render(positionUs - subtitleDelayUs, elapsedRealtimeUs)
                    }
                }
            }
        }.setExtensionRendererMode(DefaultRenderersFactory.EXTENSION_RENDERER_MODE_ON).setEnableDecoderFallback(true)
        // Ein Fire TV Stick hat wenig Speicher. Der Puffer nimmt sich nur den eingestellten Teil davon.
        val size = app.settings.buffer
        val memory = (Runtime.getRuntime().maxMemory() * size.share).toLong().coerceIn(20_000_000, 600_000_000).toInt()
        val start = (size.startSeconds * 1000).toInt()
        val buffer = DefaultLoadControl.Builder().setBufferDurationsMs(maxOf(size.seconds * 250, start * 2), size.seconds * 1000, start, start * 2).setTargetBufferBytes(memory)
            .setPrioritizeTimeOverSizeThresholds(false).build()
        val network = ResolvingDataSource.Factory(OkHttpDataSource.Factory(SharedHttp).setUserAgent("PluuuPlayer/${BuildConfig.VERSION_NAME}")) { spec ->
            // Das Token bekommt nur der eigene Server, fremde Quellen nur ihre eigenen Angaben.
            val url = spec.uri.toString()
            val own = client?.takeIf { it.owns(url) }?.let { mapOf("Authorization" to it.authorizationHeader) }
            val way = active ?: trying
            spec.withAdditionalHeaders(own ?: way?.headers?.filterKeys { it != "Authorization" || Uri.parse(way.url).host == spec.uri.host }.orEmpty())
        }
        upstream = network
        val sources = DefaultMediaSourceFactory(DefaultDataSource.Factory(context, if (size.usesStorage) ahead.reading(network) else network), DefaultExtractorsFactory().setConstantBitrateSeekingEnabled(true))
        val player = ExoPlayer.Builder(context, renderers).setMediaSourceFactory(sources).setLoadControl(buffer).setSeekBackIncrementMs(10_000).setSeekForwardIncrementMs(10_000)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MOVIE).build(), true).setHandleAudioBecomingNoisy(true)
            .setWakeMode(C.WAKE_MODE_NETWORK).build()
        player.addListener(listener)
        player.addAnalyticsListener(object : AnalyticsListener {
            override fun onAudioTrackInitialized(eventTime: AnalyticsListener.EventTime, audioTrackConfig: AudioSink.AudioTrackConfig) {
                audioEncoding = audioTrackConfig.encoding
                audioChannels = Integer.bitCount(audioTrackConfig.channelConfig)
            }

            override fun onBandwidthEstimate(eventTime: AnalyticsListener.EventTime, totalLoadTimeMs: Int, totalBytesLoaded: Long, bitrateEstimate: Long) {
                networkSpeed = if (totalLoadTimeMs > 0) totalBytesLoaded * 8000 / totalLoadTimeMs else bitrateEstimate
            }

            override fun onDroppedVideoFrames(eventTime: AnalyticsListener.EventTime, droppedFrames: Int, elapsedMs: Long) {
                lostFrames += droppedFrames
                watchSharpening()
            }

            override fun onVideoDecoderInitialized(eventTime: AnalyticsListener.EventTime, decoderName: String, initializedTimestampMs: Long, initializationDurationMs: Long) {
                decoder = decoderName
            }

            override fun onVideoInputFormatChanged(eventTime: AnalyticsListener.EventTime, format: Format, decoderReuseEvaluation: DecoderReuseEvaluation?) {
                videoFormat = format
            }
        })
        return player
    }

    /** Was der Fernseher oder Receiver annimmt, aber nur diese Formate. */
    @Suppress("DEPRECATION")
    private fun only(context: Context, vararg wanted: Int): AudioCapabilities {
        val known = AudioCapabilities.getCapabilities(context, AudioAttributes.DEFAULT, null)
        return AudioCapabilities((listOf(C.ENCODING_PCM_16BIT) + wanted.filter(known::supportsEncoding)).toIntArray(), known.maxChannelCount)
    }

    /** Wie viele Lautsprecher am Ausgang hängen. Ohne HDMI oder USB sind es zwei. */
    fun outputChannels(): Int {
        val wide = setOf(AudioDeviceInfo.TYPE_HDMI, AudioDeviceInfo.TYPE_HDMI_ARC, 29, AudioDeviceInfo.TYPE_USB_DEVICE, AudioDeviceInfo.TYPE_LINE_DIGITAL)
        val ports = context.getSystemService(AudioManager::class.java).getDevices(AudioManager.GET_DEVICES_OUTPUTS).filter { it.type in wide }
        // Nennt ein Anschluss keine Zahl, nimmt er jede.
        return ports.maxOfOrNull { port -> port.channelCounts.maxOrNull() ?: 8 } ?: 2
    }

    /** Weg, der gerade geprüft wird. */
    private var trying: StreamCandidate? = null

    /** Der Server prüft die Quelle erst, wenn sie jemand öffnet. */
    private var isPatient = false

    /** Die Qualität wurde gerade umgestellt. Sobald es läuft, steht da, was daraus wurde. */
    private var asksAboutQuality = false

    fun start(item: JellyfinItem, version: String? = null, fromBeginning: Boolean = false, isPatient: Boolean = false) {
        val client = app.client ?: return
        this.isPatient = isPatient
        // Die nächste Folge läuft möglichst in derselben Qualität und Sprache weiter.
        val previous = plan?.source?.takeIf { item.seriesId != null && item.seriesId == this.item?.seriesId }
        track(TrackingEvent.Stop)
        finishReporting()
        this.client = client
        this.item = item
        retries = 0
        position = 0.0
        engineDuration = 0.0
        details = null
        fileChapters = emptyList()
        serverParts = emptyList()
        skipped.clear()
        pausedAt = 0
        setDelays(0.0, 0.0)
        if (item.kind != ItemKind.Channel) app.scope.launch {
            val found = attempt { client.skipParts(item) }.orEmpty()
            if (this@PlaybackController.item?.id == item.id) serverParts = found
        }
        isAnime = item.kind != ItemKind.Channel && app.isAnime(item)
        if (!isAnime && item.kind != ItemKind.Channel) app.scope.launch {
            val whole = attempt { client.item(item.seriesId ?: item.id) }?.let { app.characters.recognize(it, client) } ?: return@launch
            if (app.isAnime(whole) && this@PlaybackController.item?.id == item.id) isAnime = true
        }
        if (item.kind != ItemKind.Channel) app.scope.launch {
            // Beschreibung, Rollen und Kapitel liefern Listen nicht mit, und der Film soll nicht darauf warten.
            val found = attempt { client.item(item.id) }
            if (this@PlaybackController.item?.id == item.id) details = found
        }
        val local = if (version == null) app.downloads.plan(item) else null
        val resume = (if (local != null) app.downloads.offline.position(item.id) else null) ?: item.resumeSeconds
        open(version, previous, TranscodeSelection(), if (fromBeginning) 0.0 else resume, local)
    }

    /** Nach einem Fehler noch einmal, an derselben Stelle. */
    fun retry() {
        retries = 0
        open(if (isLive) null else plan?.source?.id, null, selection, if (isLive) 0.0 else position, plan?.takeIf { active?.method == StreamMethod.Local })
    }

    /** Öffnet denselben Titel mit geänderten Einstellungen neu. Der Player entsteht dabei frisch, denn das Durchreichen steht bei ihm fest. */
    fun reopen() {
        if (isLive || active?.method == StreamMethod.Local) return
        val (source, at) = plan?.source?.id to position
        finishReporting()
        session?.release()
        session = null
        player?.release()
        player = null
        ear = null
        open(source, null, TranscodeSelection(), at)
    }

    /** Wechselt auf eine andere Fassung des Films und bleibt an derselben Stelle. */
    fun selectVersion(id: String?) {
        if (id != plan?.source?.id) open(id, null, TranscodeSelection(), position)
    }

    /** Wechselt zwischen Original und einer kleineren Fassung und bleibt an derselben Stelle. */
    fun changeQuality(quality: StreamQuality) {
        if (quality == app.quality) return
        app.quality = quality
        asksAboutQuality = true
        if (active?.method != StreamMethod.Local) open(if (isLive) null else plan?.source?.id, null, TranscodeSelection(), if (isLive) 0.0 else position)
    }

    /** Wechselt Tonspur oder Untertitel, wenn der Server den Film umwandelt. */
    fun select(selection: TranscodeSelection) {
        if (selection != this.selection) open(plan?.source?.id, null, selection, position)
    }

    /** Öffnet den Film und probiert dabei alle Wege der Reihe nach, bis einer läuft. */
    private fun open(version: String?, like: JellyfinMediaSource?, selection: TranscodeSelection, position: Double, local: PlaybackPlan? = null) {
        val (item, client) = (item ?: return) to (client ?: return)
        finishReporting()
        opening?.cancel()
        loading?.cancel()
        // Schließt man den Film, bevor er läuft, bleibt die gemerkte Stelle auf dem Server so erhalten.
        this.position = position
        this.selection = selection
        failure = null
        notice = null
        isFinished = false
        hasPicture = false
        active = null
        speed = 1f
        audioEncoding = C.ENCODING_INVALID
        audioChannels = 0
        networkSpeed = 0
        lostFrames = 0
        decoder = null
        videoFormat = null
        cues = CueGroup.EMPTY_TIME_ZERO
        val player = player ?: makePlayer().also {
            player = it
            session = MediaSession.Builder(context, Outside(it)).setId("pluuu").build()
        }
        opening = app.scope.launch {
            try {
                // Der Anschluss vom letzten Sender muss erst frei sein. Viele Anbieter erlauben nur einen zur selben Zeit.
                if (item.kind == ItemKind.Channel) withTimeoutOrNull(4000) { released?.join() }
                val options = streamOptions()
                // Die nächste Folge hat die App schon vorbereitet, während die letzte noch lief.
                val ready = if (local == null && version == null && selection == TranscodeSelection()) takePreparation(item, like, options) else null
                val plan = local ?: ready?.first ?: request(client, item, version, like, selection, options)
                val sleeping = if (isPatient && local == null) plan.candidates.firstOrNull { it.method != StreamMethod.Transcode && it.method != StreamMethod.Local } else null
                if (sleeping != null) {
                    // Der Player wartet nicht lange genug. Deshalb hält die App selbst die Leitung, bis der Server die Quelle geprüft hat.
                    say("Der Server prüft die Quelle. Das kann ein paar Minuten dauern …")
                    StreamProbe.wake(sleeping)
                    isPatient = false
                }
                val support = if (ready != null) ready.second else if (plan.source.isLive || local != null) emptyMap() else StreamProbe.support(plan.candidates)
                this@PlaybackController.plan = plan
                var ways = plan.ordered(support)
                // Eine Auswahl für den Server gilt nur in dessen umgewandelter Fassung.
                if (selection != TranscodeSelection()) ways.filter { it.method == StreamMethod.Transcode }.takeIf { it.isNotEmpty() }?.let { ways = it }
                for (way in ways) {
                    if (!runs(player, plan, way, item, position, client)) continue
                    if (item.kind != ItemKind.Channel) plan.qualityNote(options.quality, way.method, asksAboutQuality)?.let(::say)
                    asksAboutQuality = false
                    return@launch
                }
                // Vielleicht ist die vorbereitete Quelle inzwischen abgelaufen. Dann noch einmal ganz frisch.
                if (ready != null) return@launch open(null, like, selection, position)
                // Letzter Ausweg: Der Server soll den Titel in das Format umwandeln, das überall läuft.
                if (local == null) {
                    releaseChannel()
                    withTimeoutOrNull(4000) { released?.join() }
                    val other = request(client, item, if (item.kind == ItemKind.Channel) null else plan.source.id, null, selection, options.copy(forcesTranscode = true))
                    val way = other.candidates.firstOrNull { it.method == StreamMethod.Transcode }
                    if (way != null) {
                        this@PlaybackController.plan = other
                        if (runs(player, other, way, item, position, client)) return@launch
                    }
                }
                failure = if (isLive) "Dieser Sender liefert gerade kein Bild. Probier einen anderen oder versuch es später noch einmal."
                else JellyfinException.notPlayable("Keine der Quellen läuft auf diesem Gerät").message
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                failure = if (item.kind == ItemKind.Channel && error is JellyfinException && error.status >= 409)
                    "Der Server konnte den Sender nicht öffnen. Vielleicht läuft über diesen Anschluss schon ein anderer Sender, oder der Anbieter antwortet nicht." else Formats.errorText(error)
            }
            releaseChannel()
        }
    }

    /** Probiert einen Weg. true, wenn er läuft. */
    private suspend fun runs(player: ExoPlayer, plan: PlaybackPlan, way: StreamCandidate, item: JellyfinItem, position: Double, client: JellyfinClient): Boolean {
        trying = way
        // Ein Sender, der nichts schickt, soll nicht ewig aufhalten. Beim Umwandeln braucht der Server für das erste Stück länger.
        val limit = if (!plan.source.isLive) Long.MAX_VALUE else if (way.method == StreamMethod.Transcode) 40_000L else 15_000L
        val error = if (limit == Long.MAX_VALUE) attempt(player, plan, way, item, position) else {
            var answer: String? = "Keine Antwort"
            withTimeoutOrNull(limit) { answer = attempt(player, plan, way, item, position) }
            answer
        }
        if (error != null) {
            loading?.cancel()
            player.stop()
            return false
        }
        active = way
        startReporting(plan, way.method, client)
        track(TrackingEvent.Start)
        return true
    }

    /**
     * Fragt den Server nach den Wegen zum Titel. Wer inzwischen weiterschaltet, bricht nur das Warten ab: Die Antwort kommt trotzdem noch an, und ein
     * Sender, den der Server dafür geöffnet hat, wird gleich wieder frei.
     */
    private suspend fun request(
        client: JellyfinClient, item: JellyfinItem, version: String?, like: JellyfinMediaSource?, selection: TranscodeSelection, options: StreamOptions,
    ): PlaybackPlan {
        var attempts = 0
        while (true) {
            val answer = app.scope.async { client.playbackPlan(item.id, app.codecs.profile, version, like, selection, options) }
            try {
                return answer.await().also { openChannel = it.source.liveStreamId }
            } catch (error: CancellationException) {
                released = app.scope.launch { attempt { answer.await() }?.source?.liveStreamId?.let { id -> attempt { client.closeLiveStream(id) } } }
                throw error
            } catch (error: JellyfinException) {
                // Der Anschluss braucht manchmal einen Moment, bis er wieder frei ist.
                if (item.kind != ItemKind.Channel || error.status < 409 || attempts++ > 0) throw error
                delay(1500)
            }
        }
    }

    /** Gibt einen Sender frei, der geöffnet wurde, aber nie lief. Läuft er, erledigt das die Meldung zum Schluss. */
    private fun releaseChannel() {
        val (id, client) = (openChannel ?: return) to (client ?: return)
        openChannel = null
        released = app.scope.launch { attempt { client.closeLiveStream(id) } }
    }

    /** Kurzer Hinweis über dem Bild, der von selbst verschwindet. */
    fun say(text: String) {
        notice = text
        app.scope.launch {
            delay(5000)
            if (notice == text) notice = null
        }
    }

    /** Die letzten Sekunden Ton für die Liederkennung. Direkt nach dem Start oder dem Spulen wartet sie, bis genug beisammen ist. */
    suspend fun sound(): SoundClip? {
        repeat(24) {
            val sink = ear ?: return null
            if (sink.seconds >= 8 || isPaused && sink.seconds >= 4) return sink.clip()
            delay(500)
        }
        return ear?.takeIf { it.seconds >= 3 }?.clip()
    }

    private suspend fun attempt(player: ExoPlayer, plan: PlaybackPlan, way: StreamCandidate, item: JellyfinItem, position: Double): String? {
        val waiting = CompletableDeferred<String?>()
        loading = waiting
        val subtitles = plan.externalSubtitles.map { subtitle ->
            MediaItem.SubtitleConfiguration.Builder(Uri.parse(subtitle.url)).setMimeType(
                when (subtitle.format) {
                    "ass", "ssa" -> MimeTypes.TEXT_SSA
                    "vtt", "webvtt" -> MimeTypes.TEXT_VTT
                    "ttml" -> MimeTypes.APPLICATION_TTML
                    "pgssub", "sup" -> MimeTypes.APPLICATION_PGS
                    else -> MimeTypes.APPLICATION_SUBRIP
                },
            ).setLanguage(subtitle.language).setLabel(subtitle.title).setSelectionFlags(if (subtitle.isForced) C.SELECTION_FLAG_FORCED else 0)
                .setRoleFlags(if (subtitle.isHearingImpaired) C.ROLE_FLAG_DESCRIBES_MUSIC_AND_SOUND else 0).build()
        }
        val title = item.seriesName?.let { "$it – ${item.title}" } ?: item.title
        val media = MediaItem.Builder().setUri(way.url).setSubtitleConfigurations(if (way.method == StreamMethod.Transcode) emptyList() else subtitles)
            .setMediaMetadata(MediaMetadata.Builder().setTitle(title).build())
        if (way.isPlaylist) media.setMimeType(MimeTypes.APPLICATION_M3U8)
        val settings = app.settings
        player.trackSelectionParameters = player.trackSelectionParameters.buildUpon().clearOverrides().setPreferredAudioLanguage(app.audioLanguage.ifEmpty { null })
            .setPreferredTextLanguage(settings.subtitleLanguage.ifEmpty { null }).setTrackTypeDisabled(C.TRACK_TYPE_TEXT, settings.subtitleLanguage.isEmpty())
            .setSelectUndeterminedTextLanguage(false).build()
        player.setPlaybackSpeed(1f)
        choosesAudio = way.method != StreamMethod.Transcode && !plan.source.isLive
        // Eine umgewandelte Fassung beginnt an der gewünschten Stelle, denn der Server erzeugt sie erst beim Abrufen.
        player.setMediaItem(media.build(), if (position > 5 && !plan.source.isLive) (position * 1000).toLong() else C.TIME_UNSET)
        player.playWhenReady = !startsPaused
        val isFile = way.method != StreamMethod.Transcode && way.method != StreamMethod.Local && !plan.source.isLive && !way.isPlaylist
        ahead.begin(way.url.takeIf { isFile && app.settings.buffer.usesStorage })
        sharpen(player, plan)
        player.prepare()
        return waiting.await()
    }

    /** Beendet den Film und gibt den Player frei. Fertig, sobald der Server die letzte Stelle kennt. */
    fun stop() {
        track(TrackingEvent.Stop)
        opening?.cancel()
        loading?.cancel()
        finishReporting()
        ticking?.cancel()
        ahead.stop()
        preparation?.result?.cancel()
        preparation = null
        upcoming = null
        session?.release()
        session = null
        player?.release()
        player = null
        ear = null
        item = null
        plan = null
        active = null
        failure = null
        isFinished = false
        hasPicture = false
    }

    private val listener = object : Player.Listener {
        override fun onPlaybackStateChanged(state: Int) {
            isBuffering = state == Player.STATE_BUFFERING
            when (state) {
                Player.STATE_READY -> {
                    engineDuration = player?.duration?.takeIf { it != C.TIME_UNSET && !isLive }?.let { it / 1000.0 } ?: 0.0
                    loading?.complete(null)
                    tick()
                }
                Player.STATE_ENDED -> if (loading?.isActive == true) loading?.complete("Leere Datei") else interrupted()
            }
        }

        override fun onPlayerError(error: PlaybackException) {
            if (loading?.isActive == true) loading?.complete(error.errorCodeName) else interrupted(error)
        }

        override fun onTracksChanged(tracks: Tracks) {
            fun of(type: Int) = tracks.groups.filter { it.type == type }.flatMap { group -> (0 until group.length).map { PlayerTrack(group, it) } }
            audioTracks = of(C.TRACK_TYPE_AUDIO)
            subtitleTracks = of(C.TRACK_TYPE_TEXT)
            chooseAudio()
            fileChapters = chaptersOf(tracks)
            // Kennt der Chip das Bildformat nicht, liefe nur der Ton. Dann wandelt besser der Server um.
            val hasVideo = tracks.containsType(C.TRACK_TYPE_VIDEO)
            if (hasVideo && !tracks.isTypeSupported(C.TRACK_TYPE_VIDEO, true) && loading?.isActive == true) loading?.complete("Bildformat")
        }

        override fun onRenderedFirstFrame() {
            hasPicture = true
        }

        override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
            isPaused = !playWhenReady
            notePause()
            if (active != null && !isFinished) track(if (playWhenReady) TrackingEvent.Start else TrackingEvent.Pause)
            reportSoon()
        }

        override fun onVideoSizeChanged(size: VideoSize) {
            videoSize = size
        }

        override fun onCues(cueGroup: CueGroup) {
            cues = cueGroup
        }

        override fun onPositionDiscontinuity(oldPosition: Player.PositionInfo, newPosition: Player.PositionInfo, reason: Int) {
            read()
            if (reason == Player.DISCONTINUITY_REASON_SEEK) reportSoon()
        }
    }

    /** Liest die Stelle sofort neu. Sonst ist sie bis zu eine Viertelsekunde alt, und so genau kommt es nur in der Watch Party an. */
    fun refresh() = read()

    private fun read() {
        val player = player ?: return
        if (loading?.isActive == true) return
        position = player.currentPosition / 1000.0
        // Ohne Angabe der Datenrate nimmt die App 40 MBit/s an.
        val bytesPerSecond = (plan?.source?.totalBitrate ?: 40e6) / 8
        upstream?.takeIf { active != null }?.let { ahead.update(it, isFull = !player.isLoading, wantedBytes = (bytesPerSecond * app.settings.buffer.seconds).toLong(), bytesPerSecond) }
        buffered = (player.bufferedPosition / 1000.0 + ahead.stored / bytesPerSecond).let { if (duration > 0) minOf(it, duration) else it }
        // In einer Watch Party springt niemand allein. Dort bleibt es beim Knopf.
        if (wishes == null && active != null && !isPaused) skippable?.takeIf { mode(it.kind) == SkipMode.Automatic && skipped.add(it) }?.let(::jumpOver)
        // Läuft es wieder eine Weile, darf die nächste Störung von vorn zählen.
        if (retries > 0 && System.currentTimeMillis() - retriedAt > 60_000) retries = 0
    }

    /** Wege zur nächsten Folge, geholt und geprüft, während die laufende noch spielt. */
    private class Preparation(val item: String, val like: String?, val options: StreamOptions, val result: Deferred<Pair<PlaybackPlan, Map<StreamCandidate, RangeSupport>>?>) {
        private val since = System.currentTimeMillis()

        /** Adressen von Online-Quellen gelten nicht ewig. */
        val isFresh get() = System.currentTimeMillis() - since < 900_000
    }

    private var upcoming: Pair<String, JellyfinItem>? = null
    private var preparation: Preparation? = null
    private var searchedNext = 0L

    private val ahead = ReadAhead(context, app.scope)
    private var upstream: DataSource.Factory? = null

    private fun streamOptions() = StreamOptions(app.quality, serverConvertsDts = app.settings.dts == DtsOutput.DolbyDigital)

    /** Läuft viermal in der Sekunde mit. Kurz nach dem Start sucht es die nächste Folge, in den letzten zehn Minuten auch ihre Quelle. */
    private fun prepareNext() {
        val (item, client) = (item ?: return) to (client ?: return)
        val isMixed = app.mix?.contains(item.id) == true
        if (item.kind != ItemKind.Episode && !isMixed || isPaused || isFinished || duration <= 0 || active == null || active?.method == StreamMethod.Local) return
        val next = if (isMixed) app.mix?.after(item.id) ?: return else upcoming?.takeIf { it.first == item.id }?.second
        if (next == null) {
            if (System.currentTimeMillis() - searchedNext < 60_000) return
            searchedNext = System.currentTimeMillis()
            app.scope.launch {
                val found = attempt { client.nextEpisode(item) } ?: return@launch
                if (this@PlaybackController.item?.id == item.id) upcoming = item.id to found
            }
            return
        }
        if (duration - position > 600 || app.downloads.plan(next) != null) return
        val (like, options) = plan?.source?.takeIf { next.seriesId != null && next.seriesId == item.seriesId } to streamOptions()
        if (preparation?.let { it.item == next.id && it.like == like?.id && it.options == options && it.isFresh } == true) return
        preparation?.result?.cancel()
        preparation = Preparation(next.id, like?.id, options, app.scope.async {
            val plan = attempt { client.playbackPlan(next.id, app.codecs.profile, null, like, TranscodeSelection(), options) }
            if (plan == null || plan.source.isLive) null else plan to StreamProbe.support(plan.candidates)
        })
    }

    /** Jede Vorbereitung gilt nur einmal. */
    private suspend fun takePreparation(item: JellyfinItem, like: JellyfinMediaSource?, options: StreamOptions): Pair<PlaybackPlan, Map<StreamCandidate, RangeSupport>>? {
        val known = preparation ?: return null
        preparation = null
        if (known.item == item.id && known.like == like?.id && known.options == options && known.isFresh) return known.result.await()
        known.result.cancel()
        return null
    }

    private fun tick() {
        if (ticking?.isActive == true) return
        ticking = app.scope.launch {
            while (true) {
                read()
                prepareNext()
                delay(250)
            }
        }
    }

    /** Der Film ist zu Ende oder die Verbindung ist abgerissen. */
    private fun interrupted(error: PlaybackException? = null) {
        val isCut = error != null || isLive || duration > 0 && position < duration - maxOf(60.0, duration * 0.05)
        if (!isCut) {
            track(TrackingEvent.Stop)
            position = duration
            isFinished = true
            return
        }
        if (retries >= 4) {
            failure = if (isLive) "Der Sender liefert kein Bild mehr. Versuch es später noch einmal." else "Die Verbindung zur Quelle ist abgerissen."
            return
        }
        retriedAt = System.currentTimeMillis()
        val at = if (isLive) 0.0 else position
        val source = if (isLive) null else plan?.source?.id
        val local = plan?.takeIf { active?.method == StreamMethod.Local }
        opening?.cancel()
        opening = app.scope.launch {
            delay(++retries * 1000L)
            open(source, null, selection, at, local)
        }
    }

    suspend fun nextEpisode(): JellyfinItem? {
        val (item, client) = (item ?: return null) to (client ?: return null)
        app.mix?.let { if (item.id in it) return it.after(item.id) }
        upcoming?.takeIf { it.first == item.id }?.let { return it.second }
        return try {
            client.nextEpisode(item)
        } catch (_: JellyfinException) {
            app.downloads.episodeAfter(item)
        }
    }

    // Steuerung

    /** So steuern Kopfhörer, Benachrichtigung und Sprachassistent. In einer Watch Party gilt auch das für alle. */
    private inner class Outside(player: ExoPlayer) : ForwardingPlayer(player) {
        override fun play() = this@PlaybackController.switchPause(false)
        override fun pause() = this@PlaybackController.switchPause(true)
        override fun setPlayWhenReady(playWhenReady: Boolean) = this@PlaybackController.switchPause(!playWhenReady)
        override fun seekTo(positionMs: Long) = this@PlaybackController.seekTo(positionMs / 1000.0)
        override fun seekBack() = this@PlaybackController.skip(-10.0)
        override fun seekForward() = this@PlaybackController.skip(10.0)
    }

    fun togglePause() = switchPause(!isPaused)

    fun switchPause(isPaused: Boolean) {
        if (wishes?.invoke(PlayerWish.Pause(isPaused)) != true) applyPause(isPaused)
    }

    /** Hält an oder spielt weiter, ohne die Watch Party zu fragen. */
    fun applyPause(isPaused: Boolean) {
        val player = player ?: return
        // Am Ende stehen geblieben: noch einmal von vorn.
        if (!isPaused && isFinished) applySeek(0.0)
        player.playWhenReady = !isPaused
    }

    private var pausedAt = 0L

    /** Nach einer längeren Pause ein Stück zurück, damit man wieder hineinfindet. In der Watch Party bestimmt das die Gruppe. */
    private fun notePause() {
        val since = pausedAt
        val now = SystemClock.elapsedRealtime()
        pausedAt = if (isPaused && active != null) now else 0
        val seconds = app.settings.rewindsAfterPause
        if (isPaused || since == 0L || now - since < 20_000 || seconds == 0 || active == null || isLive || isFinished || app.party.isActive) return
        applySeek((position - seconds).coerceAtLeast(0.0))
    }

    fun skip(seconds: Double) = seekTo(position + seconds)

    fun seekTo(seconds: Double) {
        val player = player ?: return
        if (!player.isCurrentMediaItemSeekable && hasPicture) {
            say("Diese Quelle erlaubt kein Spulen. Versuch es im Menü mit einer anderen Version.")
            return
        }
        if (wishes?.invoke(PlayerWish.Seek(seconds.coerceAtLeast(0.0))) != true) applySeek(seconds)
    }

    /** Springt, ohne die Watch Party zu fragen. */
    fun applySeek(seconds: Double) {
        val player = player ?: return
        val target = if (duration > 0 && !isLive) seconds.coerceIn(0.0, duration) else seconds.coerceAtLeast(0.0)
        isFinished = false
        position = target
        player.seekTo((target * 1000).toLong())
    }

    /** Ein Kapitel weiter oder zurück. */
    fun skipChapter(direction: Int) {
        val start = Chapters.step(chapters, position, direction) ?: return
        seekTo(start)
        if (hasChapters) chapters.getOrNull(Chapters.current(chapters, start))?.let { say(it.title) }
    }

    /** Springt hinter Intro oder Abspann. Kommt danach nichts mehr, geht es gleich mit der nächsten Folge weiter. */
    fun jumpOver(part: SkipPart) {
        skipped += part
        if (endsWith(part) && item?.kind == ItemKind.Episode && app.settings.playsNextEpisode) {
            // Von selbst übersprungen gilt am Ende dasselbe wie sonst: Einschlaf-Timer und die Frage, ob noch jemand zuschaut.
            val sleeps = app.sleep?.let { it.until == null } == true
            return if (!app.party.isActive && (sleeps || mode(part.kind) == SkipMode.Automatic)) applySeek(duration) else app.playNext()
        }
        if (mode(part.kind) == SkipMode.Automatic) say(part.kind.label.replace("überspringen", "übersprungen"))
        seekTo(part.end)
    }

    private fun endsWith(part: SkipPart) = part.kind == SkipKind.Outro && duration > 0 && part.end > duration - 20

    fun skipLabel(part: SkipPart): String = if (endsWith(part) && item?.kind == ItemKind.Episode && app.settings.playsNextEpisode) "Nächste Folge" else part.kind.label

    fun seekToLive() = player?.seekToDefaultPosition()

    fun changeSpeed(speed: Float) {
        if (wishes?.invoke(PlayerWish.Speed) == true) return say("In der Watch Party läuft es bei allen gleich schnell.")
        this.speed = speed
        applySpeed(speed)
    }

    fun applySpeed(speed: Float) {
        player?.setPlaybackSpeed(speed)
    }

    /** Spur nach ihrer Nummer beim Server, so wie andere Geräte sie nennen. */
    fun selectStream(index: Int, isAudio: Boolean) {
        if (isTranscoding) return select(if (isAudio) selection.copy(audioIndex = index) else selection.copy(subtitleIndex = index.takeIf { it >= 0 }))
        if (!isAudio && index < 0) return turnOffSubtitles()
        val streams = if (isAudio) plan?.source?.audioStreams else plan?.source?.subtitleStreams
        val place = streams.orEmpty().indexOfFirst { it.index == index }
        (if (isAudio) audioTracks else subtitleTracks).getOrNull(place)?.let(::select)
    }

    /** Alles über den laufenden Film für die Fernbedienung auf einem anderen Gerät. [device] ist die Kennung dieses Geräts. */
    fun report(device: String): RemoteReport? {
        val item = item?.takeIf { hasPicture } ?: return null
        val facts = facts().toMap()
        // Wandelt der Server um, kennt nur er die Spuren. Ihre Nummern tragen dann ein „s“.
        val (sounds, texts) = plan?.source?.audioStreams.orEmpty() to plan?.source?.subtitleStreams.orEmpty()
        val sound = selection.audioIndex ?: (sounds.firstOrNull { it.isDefault == true } ?: sounds.firstOrNull())?.index
        fun served(streams: List<JellyfinStream>, active: Int?) = streams.map { RemoteChoice("s${it.index}", it.displayTitle ?: Formats.language(it.language) ?: "Spur ${it.index}", it.index == active) }
        fun own(tracks: List<PlayerTrack>) = tracks.mapIndexedNotNull { place, track -> RemoteChoice("$place", track.title, track.isSelected).takeIf { track.isSupported } }
        val subtitles = if (isTranscoding) served(texts, selection.subtitleIndex) else own(subtitleTracks)
        return RemoteReport(
            device, item.id, formatLabels, facts["Bild"], facts["Ton"], facts["Datei"], sourceTitle + if (isSharpened) " · hochgerechnet" else "", if (isTranscoding) served(sounds, sound) else own(audioTracks),
            if (subtitles.isEmpty()) emptyList() else listOf(RemoteChoice(if (isTranscoding) "s-1" else "-1", "Aus", subtitles.none { it.isOn })) + subtitles,
            if (isLive) emptyList() else chapters.map { RemoteReport.Part(it.start, it.title) }, app.quality.name, app.settings.shape.layout.name,
            listOf(false, true).map { RemoteChoice(if (it) SHARPER else PLAIN, scaling(it), it == app.settings.sharpens) },
            if (isSharpened) "Das Bild wird gerade hochgerechnet." else if (app.settings.sharpens) "Bei diesem Titel nicht nötig oder nicht möglich." else null,
        )
    }

    /** Eine Spur aus [report]. */
    fun selectReported(id: String, isAudio: Boolean) {
        if (id.startsWith("s")) return selectStream(id.drop(1).toIntOrNull() ?: return, isAudio)
        val place = id.toIntOrNull() ?: return
        if (!isAudio && place < 0) turnOffSubtitles() else (if (isAudio) audioTracks else subtitleTracks).getOrNull(place)?.let(::select)
    }

    /** Gleich beim Öffnen. Später gilt, was jemand selbst gewählt hat. */
    private var choosesAudio = false

    private fun chooseAudio() {
        val tracks = audioTracks.filter { it.isSupported }
        if (!choosesAudio || tracks.isEmpty()) return
        choosesAudio = false
        val current = tracks.indexOfFirst { it.isSelected }.takeIf { it >= 0 } ?: return
        AudioTrack.better(current, app.audioLanguage, tracks.mapIndexed { index, track -> track.forChoice(index) })?.let { select(tracks[it]) }
    }

    fun select(track: PlayerTrack) {
        val player = player ?: return
        val type = if (track.isAudio) C.TRACK_TYPE_AUDIO else C.TRACK_TYPE_TEXT
        player.trackSelectionParameters = player.trackSelectionParameters.buildUpon().setOverrideForType(track.selection).setTrackTypeDisabled(type, false).build()
    }

    fun turnOffSubtitles() {
        val player = player ?: return
        player.trackSelectionParameters = player.trackSelectionParameters.buildUpon().clearOverridesOfType(C.TRACK_TYPE_TEXT).setTrackTypeDisabled(C.TRACK_TYPE_TEXT, true).build()
    }

    // Was gerade läuft

    private val isPassedThrough: Boolean
        get() = audioEncoding !in setOf(
            C.ENCODING_INVALID, C.ENCODING_PCM_16BIT, C.ENCODING_PCM_8BIT, C.ENCODING_PCM_24BIT, C.ENCODING_PCM_32BIT, C.ENCODING_PCM_FLOAT, C.ENCODING_PCM_16BIT_BIG_ENDIAN,
        )

    private val dynamicRange: String
        get() = when {
            videoFormat?.sampleMimeType == MimeTypes.VIDEO_DOLBY_VISION -> "Dolby Vision"
            videoFormat?.colorInfo?.colorTransfer == C.COLOR_TRANSFER_ST2084 -> plan?.source?.videoStream?.videoRangeType?.let(MediaBadges::dynamicRange)?.firstOrNull { it == "HDR10+" } ?: "HDR10"
            videoFormat?.colorInfo?.colorTransfer == C.COLOR_TRANSFER_HLG -> "HLG"
            else -> "SDR"
        }

    /** Tonformat mit Kanälen und dem, was daraus wird: „DTS-HD MA 7.1 → PCM 5.1“. */
    private val audioLabel: String?
        get() {
            val track = audioTracks.firstOrNull { it.isSelected } ?: return null
            val name = listOfNotNull(track.formatName.ifEmpty { null }, MediaBadges.channelLayout(track.channels)).joinToString(" ")
            val output = MediaBadges.channelLayout(audioChannels)?.takeIf { audioChannels != track.channels }
            return when {
                isPassedThrough || audioEncoding == C.ENCODING_INVALID -> name
                track.formatName.startsWith("D") || track.formatName.startsWith("TrueHD") -> listOfNotNull("$name → PCM", output).joinToString(" ")
                output != null -> "$name → $output"
                else -> name
            }
        }

    /** Kurze Angaben für den Player, zum Beispiel ["4K", "Dolby Vision", "Blu-ray Remux", "TrueHD Atmos 7.1", "Lossless", "62 MBit/s"]. */
    val formatLabels: List<String>
        get() {
            if (!hasPicture) return emptyList()
            val source = plan?.source
            val arriving = videoSize.takeIf { it.width > 0 }?.let { MediaBadges.resolution(it.width, it.height) }
            // Verkleinert der Server, stehen beide Größen da: „4K → 1080p“.
            val original = source?.videoStream?.takeIf { isTranscoding }?.let { MediaBadges.resolution(it.width ?: 0, it.height ?: 0) }
            val size = if (original != null && arriving != null && original != arriving) "$original → $arriving" else arriving
            val isSmaller = isTranscoding && !isLive && app.quality != StreamQuality.Original
            return listOfNotNull(
                size, if (isSmaller) "Verkleinert" else if (isTranscoding && !isLive) "Umgewandelt" else null, dynamicRange, source?.takeIf { !isTranscoding }?.let { VersionInfo(it).release }, audioLabel, if (audioTracks.firstOrNull { it.isSelected }?.isLossless == true) "Lossless" else null,
                if (isSmaller) "bis ${app.quality.title.substringAfter(" · ")}" else source?.takeIf { !isTranscoding }?.let { MediaBadges.megabits(it.totalBitrate) },
            )
        }

    /** Alles für die ausführliche Anzeige über dem Film. */
    fun facts(): List<Pair<String, String>> {
        if (!hasPicture) return emptyList()
        val (source, format) = plan?.source to videoFormat
        val rate = format?.frameRate?.takeIf { it > 0 } ?: source?.videoStream?.averageFrameRate?.toFloat()
        val codec = when (format?.sampleMimeType) {
            MimeTypes.VIDEO_H265, MimeTypes.VIDEO_DOLBY_VISION -> "HEVC"
            MimeTypes.VIDEO_H264 -> "H.264"
            else -> format?.sampleMimeType?.substringAfter('/')?.uppercase()
        }
        fun words(vararg parts: String?) = parts.filterNotNull().joinToString(" · ").ifEmpty { null }
        return listOf(
            "Bild" to words("${videoSize.width} × ${videoSize.height}", codec, dynamicRange, rate?.let { "%.3f".format(Locale.GERMANY, it).trimEnd('0').trimEnd(',') + " Bilder/s" }),
            "Ton" to words(audioLabel, if (isPassedThrough) "unverändert an den Ausgang" else if (audioChannels > 0) "vom Gerät umgewandelt" else null),
            "Datei" to words(source?.let { VersionInfo(it).release }, source?.container?.substringBefore(',')?.uppercase(), MediaBadges.megabits(source?.totalBitrate)?.let { "$it im Schnitt" }),
            "Netz" to words(MediaBadges.megabits(networkSpeed.toDouble()), "%.0f Sekunden im Voraus".format(Locale.GERMANY, (buffered - position).coerceAtLeast(0.0))),
            "Weg" to words(sourceTitle, decoder, if (isSharpened) "hochgerechnet" else null, if (lostFrames > 0) "$lostFrames Bilder verloren" else null),
        ).mapNotNull { (name, value) -> value?.let { name to it } }
    }

    val sourceTitle: String
        get() = when (active?.method) {
            StreamMethod.Remote -> "Original, direkt"
            StreamMethod.Server -> "Original vom Server"
            StreamMethod.Transcode -> if (isLive || app.quality == StreamQuality.Original) "Vom Server umgewandelt" else "Vom Server verkleinert auf ${app.quality.title}"
            StreamMethod.Local -> "Auf diesem Gerät"
            null -> "–"
        }

    val versionTitle: String? get() = plan?.source?.let { VersionInfo(it).title }

    // Fortschritt melden

    /** Meldet nur echte Wechsel. Spulen, Nachladen und ein Wechsel der Version zählen nicht. */
    private fun track(next: TrackingEvent) {
        val (item, client) = (item ?: return) to (client ?: return)
        if (next == lastTracked || item.kind == ItemKind.Channel) return
        lastTracked = next
        app.trackers.report(next, item, if (duration > 0) position / duration * 100 else 0.0, client)
    }

    private var reporting: Job? = null

    private fun startReporting(plan: PlaybackPlan, method: StreamMethod, client: JellyfinClient) {
        hasReportedStart = true
        // Ab jetzt gibt der Server den Sender mit der letzten Meldung selbst frei.
        openChannel = null
        reporting = app.scope.launch {
            while (true) {
                delay(10_000)
                sendProgress()
            }
        }
        // Ohne Verbindung läuft der Film trotzdem weiter.
        reports.send {
            client.reportStart(plan, method, position)
            // Der Start sagt immer „läuft“. Wer vorher schon angehalten hat, meldet es gleich hinterher.
            if (isPaused) sendProgress()
        }
    }

    private val reports = ReportLine(app.scope)

    private fun sendProgress() {
        val plan = plan
        reports.update {
            val (client, active) = (client ?: return@update) to (active ?: return@update)
            plan?.let { client.addons?.measured(it.itemId, duration) }
            if (hasReportedStart && plan != null && plan === this.plan) client.reportProgress(plan, active.method, position, isPaused, app.volume, app.isMuted)
        }
    }

    private var soon: Job? = null

    /**
     * Meldet den Stand gleich. So sieht ein anderes Gerät, das diese App steuert, sofort, was geschehen ist. Eine Pause kommt kurz danach noch einmal: Jellyfin
     * zählt selbst jede Sekunde weiter, und trifft das genau auf die Pause, steht dort bis zur nächsten Meldung wieder „läuft“.
     */
    fun reportSoon() {
        if (!hasReportedStart) return
        soon?.cancel()
        soon = app.scope.launch {
            delay(350)
            if (hasReportedStart) sendProgress()
            delay(1500)
            if (hasReportedStart && isPaused) sendProgress()
        }
    }

    /** Meldet dem Server die letzte Position. */
    private fun finishReporting() {
        reporting?.cancel()
        if (!hasReportedStart) return releaseChannel()
        val (plan, client, active) = Triple(plan ?: return, client ?: return, active ?: return)
        hasReportedStart = false
        val at = if (isFinished) duration else position
        client.addons?.measured(plan.itemId, duration)
        val isLocal = active.method == StreamMethod.Local
        val revision = item?.takeIf { isLocal }?.let { app.downloads.offline.remember(at, duration, it, client) }
        released = app.scope.launch(start = CoroutineStart.UNDISPATCHED) {
            val isKnown = reports.send { client.reportStop(plan, active.method, at) }.await()
            if (isKnown && isLocal) app.downloads.offline.markSynced(plan.itemId, client, revision)
            if (!plan.source.isLive) app.libraryChanged()
        }
    }

    companion object {
        /** Kennungen für die Fernbedienung, siehe [RemoteReport.upscaling]. */
        const val PLAIN = "Off"
        const val SHARPER = "Lanczos"
        fun scaling(isSharper: Boolean) = if (isSharper) "Schärfer (Lanczos)" else "Vom Gerät"
    }
}
