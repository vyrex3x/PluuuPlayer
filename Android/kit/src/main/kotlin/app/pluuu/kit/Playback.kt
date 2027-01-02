package app.pluuu.kit

import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.addJsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Request

data class ExternalSubtitle(val url: String, val title: String?, val language: String?, val format: String?, val isForced: Boolean, val isHearingImpaired: Boolean)

enum class StreamMethod {
    /** Die App öffnet eine Online-Quelle selbst, ohne Umweg über den Server. */
    Remote,

    /** Der Server schickt die Originaldatei. */
    Server,

    /** Der Server wandelt den Film um. */
    Transcode,

    /** Die Datei liegt schon auf dem Gerät. */
    Local,
}

/** Ein möglicher Weg vom Film zum Player. */
data class StreamCandidate(val method: StreamMethod, val url: String, val headers: Map<String, String> = emptyMap()) {
    /** Playlist statt einer einzelnen Datei, etwa bei Internet-Sendern. */
    val isPlaylist: Boolean get() = url.substringBefore('?').endsWith(".m3u8", ignoreCase = true)
}

/** Ergebnis einer kurzen Probe: Lässt sich aus der Mitte der Datei lesen? Nur dann kann man spulen. */
enum class RangeSupport { Supported, Unsupported, Unreachable }

/** Alles, was der Player zum Starten braucht. */
data class PlaybackPlan(
    val itemId: String,
    val source: JellyfinMediaSource,
    /** Alle Fassungen des Titels, etwa 4K und 1080p. */
    val versions: List<JellyfinMediaSource>,
    val playSessionId: String?,
    val candidates: List<StreamCandidate>,
    val externalSubtitles: List<ExternalSubtitle>,
    /** Der Server soll umwandeln, weil es kleiner oder in einem anderen Tonformat sein soll. Das Original ist dann nur die Notlösung. */
    val prefersTranscode: Boolean = false,
    /** Gewünscht war eine umgewandelte Fassung, der Server bietet aber keine an. */
    val lacksTranscode: Boolean = false,
) {
    /**
     * Was über die Qualität zu sagen ist, sobald der Titel läuft.
     * @param isAsked Jemand hat sie gerade umgestellt und will wissen, was daraus wurde.
     */
    fun qualityNote(quality: StreamQuality, method: StreamMethod, isAsked: Boolean): String? = when {
        method == StreamMethod.Transcode -> if (isAsked && quality != StreamQuality.Original) "Dein Server verkleinert jetzt auf ${quality.title}." else null
        lacksTranscode -> if (quality.fits(source)) "Der Server kann DTS nicht umwandeln. Der Ton läuft als PCM." else "Der Server kann diesen Titel nicht verkleinern. Es läuft das Original."
        prefersTranscode && method != StreamMethod.Local && !quality.fits(source) -> "Der Server konnte gerade nicht verkleinern. Es läuft das Original."
        !isAsked -> null
        quality == StreamQuality.Original -> "Es läuft das Original."
        else -> "Diese Datei ist schon klein genug. Es läuft das Original."
    }

    /**
     * Bringt die Wege in die Reihenfolge, in der sie versucht werden. Das Original gewinnt, solange man darin
     * spulen kann. Sonst ist die umgewandelte Fassung besser, denn darin gehen Spulen und Tonspur-Wechsel.
     */
    fun ordered(support: Map<StreamCandidate, RangeSupport>): List<StreamCandidate> {
        // Ein Sender lässt sich nie ab der Mitte lesen. Hier gilt die Reihenfolge des Plans.
        if (source.isLive) return candidates
        return candidates.sortedBy { candidate ->
            when (candidate.method) {
                StreamMethod.Local -> 0
                StreamMethod.Transcode -> if (prefersTranscode) -1 else 1
                else -> when (support[candidate] ?: RangeSupport.Unreachable) {
                    RangeSupport.Supported -> 0
                    RangeSupport.Unsupported -> 2
                    RangeSupport.Unreachable -> 3
                }
            }
        }
    }
}

/** Auswahl für den Server, wenn er den Film umwandelt. Dann wechselt nur er die Tonspur. */
data class TranscodeSelection(val audioIndex: Int? = null, val subtitleIndex: Int? = null)

/**
 * Was dieses Gerät abspielen kann. Alles, was hier steht, schickt Jellyfin unverändert (Direct Play).
 * Bild rechnet der Chip des Geräts, Ton zur Not der eingebaute FFmpeg-Decoder.
 */
data class DeviceProfile(val videoCodecs: List<String>, val audioCodecs: List<String>, val maxChannels: Int = 8) {
    internal fun json(options: StreamOptions = StreamOptions()): JsonObject = buildJsonObject {
        put("Name", "Pluuu Player")
        put("MaxStreamingBitrate", options.quality.bitrate)
        put("MaxStaticBitrate", MAX_BITRATE)
        putJsonArray("DirectPlayProfiles") {
            addJsonObject {
                put("Type", "Video")
                put("Container", CONTAINERS)
                put("VideoCodec", videoCodecs.joinToString(","))
                put("AudioCodec", audioCodecs.filter { !options.serverConvertsDts || it != "dts" && it != "dca" }.joinToString(","))
            }
        }
        putJsonArray("TranscodingProfiles") {
            addJsonObject {
                put("Type", "Video")
                put("Context", "Streaming")
                put("Protocol", "hls")
                // H.264 und AAC in einem Transportstrom: das älteste und verträglichste Format, gerade für Sender.
                put("Container", if (options.forcesTranscode) "ts" else "mp4")
                put("VideoCodec", if (options.forcesTranscode) "h264" else listOf("hevc", "h264").filter(videoCodecs::contains).joinToString(",").ifEmpty { "h264" })
                put("AudioCodec", if (options.forcesTranscode) "aac,ac3" else if (options.serverConvertsDts) "ac3,eac3,aac" else "eac3,ac3,aac")
                put("MaxAudioChannels", "$maxChannels")
                put("MinSegments", 2)
                put("BreakOnNonKeyFrames", true)
            }
        }
        putJsonArray("CodecProfiles") {
            if (options.quality != StreamQuality.Original) addJsonObject {
                put("Type", "Video")
                putJsonArray("Conditions") {
                    addJsonObject {
                        put("Condition", "LessThanEqual")
                        put("Property", "Height")
                        put("Value", "${options.quality.height}")
                        put("IsRequired", false)
                    }
                }
            }
        }
        putJsonArray("SubtitleProfiles") {
            for (format in SUBTITLES) for (method in listOf("Embed", "External")) addJsonObject {
                put("Format", format)
                put("Method", method)
            }
        }
    }

    companion object {
        /** 1 Gbit/s: praktisch unbegrenzt, passt aber noch in das Int32-Feld des Servers. */
        internal const val MAX_BITRATE = 1_000_000_000
        private const val CONTAINERS = "mkv,webm,mp4,m4v,mov,3gp,ts,mpegts,m2ts,mpeg,mpg,vob,avi,ogv,ogg,flv"
        private val SUBTITLES = listOf("srt", "subrip", "ass", "ssa", "vtt", "webvtt", "mov_text", "pgssub", "sup", "dvdsub", "dvbsub", "ttml")
        val ALL_AUDIO = listOf(
            "aac", "aac_latm", "ac3", "eac3", "truehd", "mlp", "dts", "dca", "flac", "alac", "mp1", "mp2", "mp3", "opus", "vorbis", "pcm_s16le", "pcm_s16be", "pcm_s24le",
            "pcm_s24be", "pcm_s32le", "pcm_f32le", "pcm_u8", "pcm_alaw", "pcm_mulaw",
        )
    }
}

/**
 * Alle Fassungen eines Titels, wie sie auf seiner Seite stehen. Beim Abspielen nennt der Server manchmal nur eine: immer, wenn schon eine gewählt ist, und bei
 * manchen Plugins für Online-Quellen auch sonst, vor allem bei Folgen.
 */
suspend fun JellyfinClient.versions(itemId: String, profile: DeviceProfile): List<JellyfinMediaSource> {
    // Auch hier suchen Plugins ihre Quellen erst jetzt.
    suspend fun listed() = try {
        send<JellyfinItem>("GET", "/Items/$itemId", userQuery, timeout = 90).mediaSources.orEmpty()
    } catch (_: JellyfinException) {
        emptyList()
    }
    val first = listed()
    if (first.size > 1) return first
    val offered = playbackPlan(itemId, profile).versions
    // Eine Datei auf dem Server ist wirklich nur eine.
    if (offered.size > 1 || (offered.firstOrNull() ?: first.firstOrNull())?.protocol == "File") return if (offered.size < first.size) first else offered
    // Hat die Suche des Plugins beim ersten Mal nicht geklappt, holt es sie beim Abspielen nach, nennt dort aber nur eine. Alle stehen erst danach auf der Seite.
    return listed().takeIf { it.size > 1 } ?: offered.ifEmpty { first }
}

suspend fun JellyfinClient.playbackPlan(
    itemId: String, profile: DeviceProfile, mediaSourceId: String? = null, like: JellyfinMediaSource? = null, selection: TranscodeSelection = TranscodeSelection(),
    options: StreamOptions = StreamOptions(),
): PlaybackPlan {
    val isDirect = options.quality == StreamQuality.Original && !options.forcesTranscode
    val body = buildJsonObject {
        put("UserId", credentials?.userId)
        put("MediaSourceId", mediaSourceId)
        put("AudioStreamIndex", selection.audioIndex)
        put("SubtitleStreamIndex", selection.subtitleIndex)
        put("AlwaysBurnInSubtitleWhenTranscoding", selection.subtitleIndex != null)
        put("MaxStreamingBitrate", options.quality.bitrate)
        // Nur ohne das Original nennt der Server eine Adresse für die umgewandelte Fassung.
        for (name in listOf("EnableDirectPlay", "EnableDirectStream")) put(name, isDirect)
        for (name in listOf("EnableTranscoding", "AutoOpenLiveStream")) put(name, true)
        put("DeviceProfile", profile.json(options))
    }
    // Plugins suchen Online-Quellen erst jetzt, das kann dauern.
    return plan(itemId, send("POST", "/Items/$itemId/PlaybackInfo", userQuery, body.toString(), timeout = 90), mediaSourceId, like, options)
}

internal fun JellyfinClient.plan(
    itemId: String, response: PlaybackInfoResponse, mediaSourceId: String? = null, like: JellyfinMediaSource? = null, options: StreamOptions = StreamOptions(),
): PlaybackPlan {
    val sources = response.mediaSources.orEmpty()
    val source = sources.firstOrNull { mediaSourceId != null && it.id == mediaSourceId } ?: like?.let { VersionInfo.closest(it, sources) }
        ?: sources.firstOrNull { it.supportsDirectPlay == true } ?: sources.firstOrNull() ?: throw JellyfinException.notPlayable(response.errorCode)

    val own = mapOf("Authorization" to authorizationHeader)
    val remote = remoteCandidate(source)
    // Auch wenn der Server „kein Direct Play" meldet: Der Player kann mehr, als der Server annimmt.
    val query = listOf(
        "static" to "true", "mediaSourceId" to source.id, "playSessionId" to response.playSessionId, "deviceId" to info.deviceId, "tag" to source.eTag, "liveStreamId" to source.liveStreamId,
    )
    val server = StreamCandidate(StreamMethod.Server, url("/Videos/$itemId/stream", query), own)
    val transcode = source.transcodingUrl?.let { StreamCandidate(StreamMethod.Transcode, serverUrl(it), own) }
    val ways = when {
        // Eine Quelle aus einem Add-on kennt der Server nicht.
        AddonLibrary.ownsFile(source.id) -> listOf(remote)
        !source.isLive -> listOf(remote, server, transcode)
        // Playlisten reicht der Server nur ohne ihren Inhalt durch.
        remote?.isPlaylist == true -> listOf(remote, transcode, server)
        // Sender, die nicht als Playlist kommen, holt der Server nur einmal ab und verteilt sie. Viele Anbieter erlauben keine zweite
        // Verbindung, deshalb ist der direkte Weg dort nur die Notlösung.
        else -> listOf(server, transcode, remote)
    }.filterNotNull()
    val wantsTranscode = options.forcesTranscode || !options.quality.fits(source) || options.serverConvertsDts && source.mainAudio?.codec?.lowercase() in setOf("dts", "dca")
    val candidates = if (wantsTranscode && transcode != null) listOf(transcode) + (ways - transcode) else ways
    return PlaybackPlan(
        itemId, source, sources, response.playSessionId, candidates, source.subtitleStreams.mapNotNull(::externalSubtitle),
        prefersTranscode = wantsTranscode && transcode != null, lacksTranscode = wantsTranscode && transcode == null,
    )
}

/**
 * Online-Quellen öffnet die App wie die Jellyfin-Weboberfläche direkt. Ältere Server reichen sie nur durch
 * und verbieten dabei das Spulen. Das Jellyfin-Token geht nie an fremde Server.
 */
private fun JellyfinClient.remoteCandidate(source: JellyfinMediaSource): StreamCandidate? {
    val url = source.path?.takeIf { source.protocol == "Http" } ?: return null
    val host = url.toHttpUrlOrNull()?.host ?: return null
    // „localhost“ meint den Server selbst. Ein Add-on darf dagegen auf diesem Gerät laufen.
    if (!AddonLibrary.ownsFile(source.id) && (host == "localhost" || host == "::1" || host.startsWith("127."))) return null
    // Einen geteilten Sender nennt der Server unter seiner inneren Adresse, von außen ist sie nicht zu erreichen. Der Weg über den Server führt zum selben Strom.
    if (url.contains("/LiveTv/LiveStreamFiles/", ignoreCase = true)) return null
    val headers = source.requiredHttpHeaders.orEmpty().mapNotNull { (name, value) -> value?.let { name to it } }.toMap()
    return StreamCandidate(StreamMethod.Remote, url, if (owns(url)) headers + ("Authorization" to authorizationHeader) else headers)
}

// Eingebettete Untertitel liest der Player selbst aus der Datei.
private fun JellyfinClient.externalSubtitle(stream: JellyfinStream): ExternalSubtitle? {
    val path = stream.deliveryUrl?.takeIf { stream.isExternal == true } ?: return null
    return ExternalSubtitle(serverUrl(path), stream.title ?: stream.displayTitle, stream.language, stream.codec?.lowercase(), stream.isForced == true, stream.isHearingImpaired == true)
}

// Fortschritt melden

private fun JsonObjectBuilder.state(itemId: String, sourceId: String?, method: StreamMethod, seconds: Double, isPaused: Boolean, volume: Int? = null, isMuted: Boolean = false) {
    put("ItemId", itemId)
    put("MediaSourceId", sourceId)
    put("PlayMethod", if (method == StreamMethod.Transcode) "Transcode" else "DirectPlay")
    put("PositionTicks", Ticks.from(seconds))
    put("IsPaused", isPaused)
    put("IsMuted", isMuted)
    put("VolumeLevel", volume)
    put("CanSeek", true)
}

private fun report(plan: PlaybackPlan, method: StreamMethod, seconds: Double, isPaused: Boolean, volume: Int? = null, isMuted: Boolean = false): String = buildJsonObject {
    state(plan.itemId, plan.source.id.takeUnless(AddonLibrary::ownsFile), method, seconds, isPaused, volume, isMuted)
    put("PlaySessionId", plan.playSessionId)
    put("LiveStreamId", plan.source.liveStreamId)
}.toString()

suspend fun JellyfinClient.reportStart(plan: PlaybackPlan, method: StreamMethod, seconds: Double) =
    sendWithoutResult("POST", "/Sessions/Playing", body = report(plan, method, seconds, isPaused = false))

suspend fun JellyfinClient.reportProgress(plan: PlaybackPlan, method: StreamMethod, seconds: Double, isPaused: Boolean, volume: Int? = null, isMuted: Boolean = false) =
    sendWithoutResult("POST", "/Sessions/Playing/Progress", body = report(plan, method, seconds, isPaused, volume, isMuted))

suspend fun JellyfinClient.reportStop(plan: PlaybackPlan, method: StreamMethod, seconds: Double) =
    sendWithoutResult("POST", "/Sessions/Playing/Stopped", body = report(plan, method, seconds, isPaused = true))

/** Trägt nach, wie weit ein Film ohne Verbindung geschaut wurde. */
suspend fun JellyfinClient.reportOffline(itemId: String, mediaSourceId: String?, seconds: Double) = sendWithoutResult(
    "POST", "/Sessions/Playing/Stopped", body = buildJsonObject { state(itemId, mediaSourceId, StreamMethod.Local, seconds, isPaused = true) }.toString(),
)

/**
 * Fragt jede Quelle kurz nach einem Stück aus der Mitte. Antwortet sie darauf, kann man spulen.
 * Steht der beste Weg fest, warten Filme nicht mehr auf langsame Antworten der übrigen.
 */
object StreamProbe {
    private val patient = SharedHttp.newBuilder().readTimeout(10, TimeUnit.MINUTES).build()

    /** Öffnet eine Quelle, die der Server erst dann prüft, und wartet bis zu zehn Minuten auf den Anfang der Antwort. */
    suspend fun wake(candidate: StreamCandidate) {
        try {
            val request = Request.Builder().url(candidate.url).apply { candidate.headers.forEach { (name, value) -> header(name, value) } }.header("Range", "bytes=0-1023").build()
            patient.newCall(request).await().closeLater()
        } catch (error: CancellationException) {
            throw error
        } catch (_: IOException) {
        } catch (_: IllegalArgumentException) {
        }
    }

    private val http = SharedHttp.newBuilder().callTimeout(6, TimeUnit.SECONDS).build()

    suspend fun support(candidates: List<StreamCandidate>): Map<StreamCandidate, RangeSupport> = coroutineScope {
        val open = candidates.filter { it.method != StreamMethod.Transcode && it.method != StreamMethod.Local }
        val answers = Channel<Pair<StreamCandidate, RangeSupport>>(Channel.UNLIMITED)
        val running = open.map { candidate -> launch { answers.send(candidate to probe(candidate)) } }
        val result = mutableMapOf<StreamCandidate, RangeSupport>()
        while (result.size < open.size) {
            val (candidate, support) = answers.receive()
            result[candidate] = support
            val best = open.firstOrNull { result[it] == null || result[it] == RangeSupport.Supported }
            if (best != null && best in result) break
        }
        running.forEach { it.cancel() }
        result
    }

    private suspend fun probe(candidate: StreamCandidate): RangeSupport = try {
        val request = Request.Builder().url(candidate.url).apply { candidate.headers.forEach { (name, value) -> header(name, value) } }.header("Range", "bytes=65536-65599").build()
        // Nur die Kopfzeilen zählen. Sonst käme womöglich der ganze Film.
        val answer = http.newCall(request).await()
        answer.closeLater()
        when (answer.code) {
            206 -> RangeSupport.Supported
            200 -> RangeSupport.Unsupported
            else -> RangeSupport.Unreachable
        }
    } catch (error: CancellationException) {
        throw error
    } catch (_: IOException) {
        RangeSupport.Unreachable
    } catch (_: IllegalArgumentException) {
        RangeSupport.Unreachable
    }
}
