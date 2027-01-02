package app.pluuu.player.player

import app.pluuu.kit.AddonLibrary
import android.app.Activity
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.graphics.Typeface
import android.net.Uri
import android.view.SurfaceView
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.annotation.OptIn
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.media3.common.util.UnstableApi
import androidx.media3.ui.CaptionStyleCompat
import androidx.media3.ui.SubtitleView
import app.pluuu.kit.AudioLayout
import app.pluuu.kit.AudioShape
import app.pluuu.kit.Chapters
import app.pluuu.kit.ItemKind
import app.pluuu.kit.JellyfinClient
import app.pluuu.kit.JellyfinItem
import app.pluuu.kit.JellyfinStream
import app.pluuu.kit.SkipPart
import app.pluuu.kit.SleepTimer
import app.pluuu.kit.StillThere
import app.pluuu.kit.StreamMethod
import app.pluuu.kit.StreamQuality
import app.pluuu.player.core.AppModel
import app.pluuu.player.core.BufferSize
import app.pluuu.player.core.DtsOutput
import app.pluuu.player.core.Formats
import app.pluuu.player.core.PlayRequest
import app.pluuu.player.core.PlayerLook
import app.pluuu.player.core.SongState
import app.pluuu.player.core.StatsMode
import app.pluuu.player.design.BarStyle
import app.pluuu.player.design.BusyRing
import app.pluuu.player.design.Capsule
import app.pluuu.player.design.FailureView
import app.pluuu.player.design.Flow
import app.pluuu.player.design.Icon
import app.pluuu.player.design.LocalInk
import app.pluuu.player.design.LocalIsTv
import app.pluuu.player.design.LocalTheme
import app.pluuu.player.design.Pressable
import app.pluuu.player.design.Sheet
import app.pluuu.player.design.Sticker
import app.pluuu.player.design.Symbols
import app.pluuu.player.design.ThemedButton
import app.pluuu.player.design.ThemedPanel
import app.pluuu.player.design.Words
import app.pluuu.player.design.rounded
import app.pluuu.player.views.ChannelLogo
import app.pluuu.player.views.LocalClient
import app.pluuu.player.views.RemoteImage
import app.pluuu.player.views.SeriesModel
import app.pluuu.player.views.recordingRed
import java.time.Instant
import kotlin.math.abs
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

private enum class Menu { Audio, Subtitles, More }

/** Der Player über der ganzen Fläche: Bild, Untertitel und Bedienung für Finger und Fernbedienung. */
@OptIn(UnstableApi::class)
@Composable
fun PlayerScreen(app: AppModel, request: PlayRequest, isInPicture: Boolean, onClose: () -> Unit) {
    val playback = app.playback
    val look = app.playerLook
    var isShown by remember { mutableStateOf(true) }
    var touches by remember { mutableIntStateOf(0) }
    var menu by remember { mutableStateOf<Menu?>(null) }
    var showsPanel by remember { mutableStateOf<OpenPanel?>(null) }
    var fills by remember { mutableStateOf(false) }
    fun touch() {
        isShown = true
        touches++
    }
    // Der Knopf zum Überspringen bleibt nur kurz über dem Film stehen. Mit der Bedienung ist er immer da.
    var offered by remember { mutableStateOf<SkipPart?>(null) }
    LaunchedEffect(playback.skippable) {
        offered = playback.skippable
        delay(15_000)
        offered = null
    }
    FullScreen(playback, app.settings.matchesFrameRate && LocalIsTv.current)
    LaunchedEffect(request) { playback.start(request.item, request.versionId, request.fromBeginning, request.isPatient) }
    // Nach vier Sekunden Ruhe verschwindet die Bedienung.
    LaunchedEffect(touches, playback.isPaused, playback.isBusy, menu, showsPanel) {
        if (playback.isPaused || playback.isBusy || menu != null || showsPanel != null) return@LaunchedEffect
        delay(4000)
        isShown = false
    }
    // Fragt nach einigen Folgen ohne jede Bedienung, ob noch jemand zuschaut.
    val there = remember { StillThere(app.settings.asksAfter) }
    var question by remember { mutableStateOf<PlayerQuestion?>(null) }
    LaunchedEffect(touches, menu, showsPanel) { there.seen() }
    LaunchedEffect(app.sleep) {
        val until = app.sleep?.until ?: return@LaunchedEffect
        delay((until.toEpochMilli() - System.currentTimeMillis()).coerceAtLeast(0))
        app.sleep = null
        playback.applyPause(true)
        question = PlayerQuestion("Gute Nacht!", "Der Einschlaf-Timer hat den Film angehalten.", "Weiterschauen") { playback.switchPause(false) }
    }
    LaunchedEffect(playback.isFinished) {
        if (!playback.isFinished) return@LaunchedEffect
        // In der Watch Party geht es für alle zugleich weiter.
        if (app.party.next()) return@LaunchedEffect
        val isMixed = playback.item?.let { app.mix?.contains(it.id) } == true
        val next = if (app.settings.playsNextEpisode || isMixed) playback.nextEpisode() else null
        // Wurde inzwischen zurückgespult, darf die nächste Folge nicht mehr starten.
        if (!playback.isFinished) return@LaunchedEffect
        if (next == null) {
            // Kennt Jellyfin die nächste Folge noch nicht, sucht der Server sie jetzt.
            val follow = if (app.settings.playsNextEpisode && app.sleep == null && !there.asksBeforeNext()) app.catalog.episodeAfter(playback.item?.id) else null
            if (!playback.isFinished) return@LaunchedEffect
            onClose()
            if (follow != null) app.catalog.play(follow.first, follow.second.season, follow.second.episode)
        }
        else if (app.sleep?.let { it.until == null } == true) {
            app.sleep = null
            question = PlayerQuestion("Gute Nacht!", "Der Einschlaf-Timer hat hier angehalten.", "Nächste Folge") { app.startNext(next) }
        } else if (there.asksBeforeNext()) question = PlayerQuestion("Schaust du noch?", "Als Nächstes kommt „${next.title}“.", "Ja, weiter") {
            there.seen()
            app.startNext(next)
        } else app.startNext(next)
    }
    BackHandler { if (app.songs.state != null) app.songs.close() else if (isShown && !playback.isPaused && !playback.isBusy && app.codecs.isTv) isShown = false else onClose() }

    CompositionLocalProvider(LocalTheme provides look.theme(app.theme), LocalInk provides if (look.usesOwnColors) look.controls.color else Color.White) {
        val focus = remember { FocusRequester() }
        Box(
            Modifier.fillMaxSize().background(Color.Black).onPreviewKeyEvent { event ->
                if (event.type != KeyEventType.KeyDown) return@onPreviewKeyEvent false
                there.seen()
                // Bei einer Fehlermeldung gehören die Tasten ihren Knöpfen. Nur auf einen anderen Sender kommt man auch von dort.
                if (playback.failure != null && !(playback.isLive && event.key in setOf(Key.ChannelUp, Key.ChannelDown, Key.PageUp, Key.PageDown))) return@onPreviewKeyEvent false
                when (event.key) {
                    Key.MediaPlayPause, Key.Spacebar -> playback.togglePause()
                    Key.MediaPlay -> playback.switchPause(false)
                    Key.MediaPause -> playback.switchPause(true)
                    Key.MediaFastForward -> playback.skip(look.skipSeconds.toDouble())
                    Key.MediaRewind -> playback.skip(-look.skipSeconds.toDouble())
                    // Bei einer Serie heißt „Weiter“ die nächste Folge, bei einem Film das nächste Kapitel.
                    Key.MediaNext -> if (playback.isLive) app.zap(1) else if (playback.item?.kind == ItemKind.Episode) app.playNext() else playback.skipChapter(1)
                    Key.MediaPrevious -> if (playback.isLive) app.zap(-1) else playback.skipChapter(-1)
                    // Beim Fernsehen schaltet eins runter zum nächsten Sender, solange keine Knöpfe zu sehen sind.
                    Key.ChannelUp, Key.PageUp -> if (playback.isLive) return@onPreviewKeyEvent true.also { app.zap(1) } else return@onPreviewKeyEvent false
                    Key.ChannelDown, Key.PageDown -> if (playback.isLive) return@onPreviewKeyEvent true.also { app.zap(-1) } else return@onPreviewKeyEvent false
                    // Ist die Bedienung ausgeblendet, springen links und rechts direkt. Alles andere blendet sie ein.
                    Key.DirectionLeft, Key.DirectionRight -> if (isShown) return@onPreviewKeyEvent false.also { touches++ }
                    else playback.skip(look.skipSeconds * if (event.key == Key.DirectionLeft) -1.0 else 1.0)
                    Key.DirectionUp, Key.DirectionDown -> if (isShown) return@onPreviewKeyEvent false.also { touches++ }
                    else if (playback.isLive) return@onPreviewKeyEvent true.also { app.zap(if (event.key == Key.DirectionDown) 1 else -1) }
                    Key.DirectionCenter, Key.Enter -> {
                        val part = offered
                        if (isShown) return@onPreviewKeyEvent false.also { touches++ }
                        if (part != null) {
                            offered = null
                            playback.jumpOver(part)
                            return@onPreviewKeyEvent true
                        }
                        playback.togglePause()
                    }
                    else -> return@onPreviewKeyEvent false
                }
                touch()
                true
            },
        ) {
            Picture(playback, look, fills)
            if (!isInPicture) {
                // Fängt das Tippen neben den Knöpfen ab. Doppelt links oder rechts springt.
                Box(
                    Modifier.fillMaxSize().focusRequester(focus).focusable().pointerInput(Unit) {
                        detectTapGestures(
                            onDoubleTap = {
                                playback.skip(app.playerLook.skipSeconds * if (it.x < size.width / 2) -1.0 else 1.0)
                                touches++
                            },
                        ) { if (isShown) isShown = false else touch() }
                    },
                )
                AnimatedVisibility(isShown, enter = fadeIn(), exit = fadeOut()) { Controls(app, playback, look, fills, { fills = !fills }, { menu = it }, { showsPanel = it }, ::touch, onClose) }
                app.zapped?.let { ChannelBanner(app, it, Modifier.align(Alignment.BottomStart)) }
                // Mit der Bedienung rutscht die Anzeige unter die Angaben zum Format.
                if (app.songs.state == null) Stats(playback, app.settings.stats, if (isShown) look else null, Modifier.align(Alignment.TopEnd).padding(top = if (isShown) 96.dp else 0.dp))
                if (!isShown) offered?.let { part ->
                    Box(Modifier.align(Alignment.BottomEnd).safeDrawingPadding().padding(if (app.codecs.isTv) 40.dp else 22.dp)) {
                        SkipButton(playback.skipLabel(part), app.codecs.isTv) {
                            offered = null
                            playback.jumpOver(part)
                        }
                    }
                }
                (playback.notice ?: app.message)?.let {
                    Words(it, Modifier.align(Alignment.Center).padding(top = 180.dp).background(Color.Black.copy(alpha = 0.7f), rounded(12f)).padding(16.dp, 10.dp), color = Color.White, weight = FontWeight.Bold)
                }
                app.songs.state?.let { SongCard(app, playback, it, Modifier.align(Alignment.TopEnd)) }
                val retry = remember { FocusRequester() }
                playback.failure?.let { message ->
                    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.75f)), Alignment.Center) {
                        CompositionLocalProvider(LocalInk provides Color.White) { FailureView(message, button = Modifier.focusRequester(retry), retry = playback::retry) }
                    }
                }
                // Ohne sichtbare Knöpfe braucht die Fernbedienung trotzdem ein Ziel. Geht etwas nicht, ist es „Erneut versuchen“, von selbst führt kein Pfeil dorthin.
                LaunchedEffect(isShown, playback.failure) {
                    if (app.codecs.isTv && playback.failure != null) {
                        isShown = false
                        runCatching { retry.requestFocus() }
                    } else if (!isShown) runCatching { focus.requestFocus() }
                }
            }
        }
        menu?.let { TrackMenu(app, playback, it) { menu = null } }
        // Im kleinen Bild ist dafür kein Platz. Die Frage kommt, sobald der Player wieder groß ist.
        if (!isInPicture) question?.let { asked ->
            QuestionDialog(asked, {
                question = null
                onClose()
            }) { question = null }
        }
        // Einmal geladene Folgen bleiben da, solange dieselbe Serie läuft.
        val seriesId = playback.item?.takeIf { it.kind == ItemKind.Episode }?.seriesId
        val series = remember(seriesId) { app.client?.let { client -> seriesId?.let { SeriesModel(client, JellyfinItem(it), playback.item) } } }
        showsPanel?.let { PlayerPanel(app, playback, series, it.tab) {
            showsPanel = null
            touch()
        } }
    }
    DisposableEffect(Unit) {
        onDispose {
            app.songs.close()
            app.sleep = null
            playback.stop()
            // Wer den Player schließt, bleibt in der Watch Party, hält die anderen aber nicht auf.
            app.party.stepAside()
        }
    }
}

/** Bild im richtigen Seitenverhältnis, darüber die Untertitel. */
@OptIn(UnstableApi::class)
@Composable
private fun Picture(playback: PlaybackController, look: PlayerLook, fills: Boolean) = BoxWithConstraints(Modifier.fillMaxSize().clipToBounds(), Alignment.Center) {
    val size = playback.videoSize
    val ratio = if (size.height > 0) size.width * size.pixelWidthHeightRatio / size.height else 16f / 9
    val screen = maxWidth / maxHeight
    val isWider = ratio > screen
    val width = if (isWider != fills) maxWidth else maxHeight * ratio
    val player = playback.player
    AndroidView(::SurfaceView, Modifier.requiredSize(width, width / ratio), onRelease = { player?.clearVideoSurfaceView(it) }) { player?.setVideoSurfaceView(it) }
    AndroidView(::SubtitleView, Modifier.requiredSize(minOf(width, maxWidth), minOf(width / ratio, maxHeight))) { view ->
        val box = if (look.hasSubtitleBox) 0xA6000000.toInt() else 0
        view.setApplyEmbeddedStyles(true)
        view.setStyle(CaptionStyleCompat(look.subtitleColor.color.toArgb(), box, 0, if (look.hasSubtitleBox) CaptionStyleCompat.EDGE_TYPE_NONE else CaptionStyleCompat.EDGE_TYPE_OUTLINE, 0xFF000000.toInt(), Typeface.DEFAULT_BOLD))
        view.setFractionalTextSize(SubtitleView.DEFAULT_TEXT_SIZE_FRACTION * look.subtitleSize)
        view.setCues(playback.cues.cues)
    }
}

@Composable
private fun Controls(
    app: AppModel, playback: PlaybackController, look: PlayerLook, fills: Boolean, onFill: () -> Unit, onMenu: (Menu) -> Unit, onPanel: (OpenPanel) -> Unit, onTouch: () -> Unit, onClose: () -> Unit,
) {
    val isTv = LocalIsTv.current
    val (focus, first) = remember { FocusRequester() to FocusRequester() }
    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = look.dimming)).safeDrawingPadding().padding(if (isTv) 40.dp else 14.dp)) {
        Row(Modifier.align(Alignment.TopStart), Arrangement.spacedBy(14.dp), Alignment.CenterVertically) {
            if (!isTv) Round(Symbols.Close, "Schließen", onClose)
            Column(Modifier.widthIn(max = 620.dp), Arrangement.spacedBy(6.dp)) {
                val item = playback.item
                Words(item?.seriesName ?: item?.title.orEmpty(), size = 19.sp, weight = FontWeight.ExtraBold, lines = 1)
                val program = if (playback.isLive && item != null) app.programOn(item)?.title else null
                val detail = listOfNotNull(item?.episodeLabel, if (item?.seriesName != null) item.title else null, program).joinToString(" · ")
                if (detail.isNotEmpty()) Words(detail, size = 14.sp, weight = FontWeight.Bold, opacity = 0.85f, lines = 1)
                Flow(8.dp) {
                    if (look.showsFormats) playback.formatLabels.forEach { Sticker(it) }
                    if (app.party.isActive) Sticker("Watch Party ${app.party.code} · ${app.party.members.size} dabei")
                    if (app.party.isWaiting) Sticker("Warte auf die anderen …")
                }
            }
        }
        TransportButtons(
            look, !playback.isPaused, playback.isBusy, Modifier.align(Alignment.Center),
            // Von der Mitte führt „runter“ gleich zu den Folgen, oder erst zum Überspringen.
            Modifier.focusRequester(focus).focusProperties { if (playback.skippable == null) down = first },
            onSkip = {
                playback.skip(it.toDouble())
                onTouch()
            },
        ) {
            playback.togglePause()
            onTouch()
        }
        Column(Modifier.align(Alignment.BottomCenter).fillMaxWidth(), Arrangement.spacedBy(6.dp)) {
            playback.skippable?.let { part -> Box(Modifier.align(Alignment.End)) { SkipButton(playback.skipLabel(part), false) { playback.jumpOver(part) } } }
            Row(Modifier.align(Alignment.End), Arrangement.spacedBy(if (isTv) 18.dp else 8.dp)) {
                // Mit Text, damit man die Folgen gleich findet.
                val (short, long) = if (playback.isLive) "Sender" to "Sender und Programm" else if (playback.item?.kind == ItemKind.Episode) "Folgen" to "Folgen, Kapitel und Info" else "Kapitel" to "Kapitel, Info und Quelle"
                Pressable({ onPanel(OpenPanel()) }, Modifier.focusRequester(first), label = long, shape = Capsule) {
                    Row(Modifier.height(46.dp).background(Color.Black.copy(alpha = 0.35f), Capsule).padding(horizontal = 14.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                        Icon(Symbols.List, 24.dp)
                        Words(short, size = 14.sp, weight = FontWeight.ExtraBold, color = Color.White, lines = 1)
                    }
                }
                if (playback.isAnime && !playback.isLive) Pressable({ onPanel(OpenPanel(PlayerTab.Characters)) }, label = "Charaktere ansehen", shape = Capsule) {
                    Row(Modifier.height(46.dp).background(Color.Black.copy(alpha = 0.35f), Capsule).padding(horizontal = 14.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                        Icon(Symbols.People, 24.dp)
                        // Auf kleinen Handys ist neben den anderen Knöpfen kein Platz für ein Wort.
                        if (LocalWindowInfo.current.containerDpSize.width > 840.dp) Words("Charaktere", size = 14.sp, weight = FontWeight.ExtraBold, color = Color.White, lines = 1)
                    }
                }
                Round(Symbols.Volume, "Tonspur") { onMenu(Menu.Audio) }
                Round(Symbols.Subtitles, "Untertitel") { onMenu(Menu.Subtitles) }
                if (playback.item?.seriesId != null) Round(Symbols.Next, "Nächste Folge", app::playNext)
                if (playback.isLive) {
                    Round(Symbols.ChevronUp, "Voriger Sender") { app.zap(-1) }
                    Round(Symbols.ChevronDown, "Nächster Sender") { app.zap(1) }
                    RecordButton(app, playback)
                } else if (!isTv) CastButton(app, playback)
                Round(if (fills) Symbols.Fit else Symbols.Fill, if (fills) "Ganzes Bild" else "Bildschirm füllen", onFill)
                Round(Symbols.Music, "Welches Lied läuft?") { app.songs.listen(playback) }
                Round(Symbols.Info, "Anzeige: ${app.settings.stats.title}") { app.settings = app.settings.copy(stats = app.settings.stats.next) }
                Round(Symbols.Sliders, "Mehr") { onMenu(Menu.More) }
            }
            if (playback.isLive) LiveBar(app, playback) else Scrubber(playback, app.client, look, onTouch)
        }
    }
    LaunchedEffect(Unit) { if (isTv) runCatching { focus.requestFocus() } }
}

/** Überspringt Intro, Rückblick oder Abspann. Ohne sichtbare Bedienung genügt am Fernseher die Auswahltaste. */
@Composable
private fun SkipButton(label: String, hasHint: Boolean, onClick: () -> Unit) = Pressable(onClick, label = label, shape = Capsule, place = "überspringen") {
    val theme = LocalTheme.current
    Row(Modifier.background(theme.colors.accent.color, Capsule).padding(20.dp, 11.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
        Icon(Symbols.Next, 22.dp, theme.colors.accent.text)
        Words(if (hasHint) "OK: $label" else label, size = 15.sp, weight = FontWeight.ExtraBold, color = theme.colors.accent.text, lines = 1)
    }
}

/** Kleine Anzeige über dem Film: was läuft, in welchem Format und wie schnell es ankommt. Neben den [buttons] in der Mitte bleibt sie schmal. */
@Composable
private fun Stats(playback: PlaybackController, mode: StatsMode, buttons: PlayerLook?, modifier: Modifier) {
    if (mode == StatsMode.Off || !playback.hasPicture) return
    // Die Zahlen ändern sich dauernd. Einmal in der Sekunde reicht zum Lesen.
    var facts by remember { mutableStateOf(playback.facts()) }
    LaunchedEffect(Unit) {
        while (true) {
            facts = playback.facts()
            delay(1000)
        }
    }
    val margin = if (LocalIsTv.current) 34 else 12
    val room = buttons?.let { (LocalConfiguration.current.screenWidthDp / 2 - 145 * it.buttonSize.scale).toInt() - 2 * margin - 36 } ?: 430
    Column(
        modifier.safeDrawingPadding().padding(margin.dp).background(Color.Black.copy(alpha = 0.6f), rounded(12f)).padding(12.dp, 8.dp).widthIn(max = room.coerceIn(190, 430).dp).semantics(true) { contentDescription = "Anzeige" },
        Arrangement.spacedBy(3.dp),
    ) {
        if (mode == StatsMode.Small) {
            Words(playback.formatLabels.joinToString(" · "), size = 12.5.sp, weight = FontWeight.Bold, color = Color.White)
            facts.firstOrNull { it.first == "Netz" }?.let { Words(it.second, size = 11.5.sp, weight = FontWeight.SemiBold, color = Color.White, opacity = 0.85f) }
        } else for ((name, value) in facts) Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Words(name, Modifier.width(44.dp), 11.5.sp, FontWeight.Black, color = LocalTheme.current.colors.highlight.color)
            Words(value, size = 11.5.sp, weight = FontWeight.SemiBold, color = Color.White)
        }
    }
}

/** Lässt den Server den laufenden Sender aufnehmen. */
@Composable
private fun RecordButton(app: AppModel, playback: PlaybackController) {
    val client = app.client ?: return
    val center = remember(client) { app.recordings(client) }
    val item = playback.item ?: return
    LaunchedEffect(item.id) { center.open() }
    val running = center.running(item.id)
    Pressable(
        {
            app.scope.launch { center.toggle(app.live(client).withProgram(item))?.let(playback::say) }
        },
        label = if (running != null) "Aufnahme beenden" else "Aufnehmen", shape = Capsule, place = "aufnehmen",
    ) {
        Box(Modifier.size(46.dp).background(Color.Black.copy(alpha = 0.35f), Capsule), Alignment.Center) {
            Icon(if (running != null) Symbols.RecordStop else Symbols.Record, 24.dp, if (running != null) recordingRed else LocalInk.current)
        }
    }
}

/** Gibt den Film an der jetzigen Stelle an ein anderes Gerät weiter. */
@Composable
private fun CastButton(app: AppModel, playback: PlaybackController) {
    var isOpen by remember { mutableStateOf(false) }
    // Titel aus Add-ons kennt der Server nicht, andere Geräte fänden sie dort nicht.
    if (AddonLibrary.owns(playback.item?.id)) return
    Round(Symbols.Cast, "Auf einem anderen Gerät weiterschauen") { isOpen = true }
    if (!isOpen) return
    LaunchedEffect(Unit) { app.connect.look() }
    val devices = app.connect.devices
    Sheet({ isOpen = false }) {
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Words("Wo soll es weitergehen?", size = 19.sp, weight = FontWeight.Black)
            if (devices == null) BusyRing()
            if (devices?.isEmpty() == true) Words("Kein anderes Gerät gefunden. Öffne die App dort und melde dich mit demselben Benutzer an.")
            for (device in devices.orEmpty()) ThemedButton(device.name, {
                val (item, position) = (playback.item ?: return@ThemedButton) to playback.position
                val version = playback.plan?.source?.id?.takeUnless(AddonLibrary::ownsFile)
                isOpen = false
                app.playRequest = null
                app.connect.choose(device)
                app.connect.play(item, position, version)
            }, symbol = Symbols.Cast)
        }
    }
}

/** Nach dem Umschalten: Nummer, Name und Sendung des neuen Senders. */
@Composable
private fun ChannelBanner(app: AppModel, channel: JellyfinItem, modifier: Modifier) {
    val client = app.client ?: return
    val model = app.live(client)
    val (program, next) = model.current(channel.id) to model.next(channel.id)
    Row(
        modifier.safeDrawingPadding().padding(if (LocalIsTv.current) 40.dp else 14.dp).background(Color.Black.copy(alpha = 0.78f), rounded(18f)).padding(18.dp, 14.dp).widthIn(max = 560.dp),
        Arrangement.spacedBy(16.dp), Alignment.CenterVertically,
    ) {
        CompositionLocalProvider(LocalClient provides client) { ChannelLogo(channel, Modifier.size(84.dp, 60.dp)) }
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Words(listOfNotNull(channel.channelNumber, channel.title).joinToString("  "), size = 20.sp, weight = FontWeight.Black, color = Color.White, lines = 1)
            if (program != null) Words("${program.title} · bis ${Formats.clock(program.end)}", weight = FontWeight.Bold, color = Color.White, lines = 1)
            if (next != null) Words("${Formats.clock(next.start)}  ${next.title}", size = 13.sp, weight = FontWeight.SemiBold, color = Color.White, opacity = 0.8f, lines = 1)
        }
    }
}

/** Statt der Zeitleiste bei Sendern: was läuft, wie lange noch und was danach kommt. */
@Composable
private fun LiveBar(app: AppModel, playback: PlaybackController) {
    val channel = playback.item?.takeIf { it.kind == ItemKind.Channel }
    val model = app.client?.let(app::live)
    var now by remember { mutableStateOf(Instant.now()) }
    LaunchedEffect(channel?.id) {
        while (true) {
            now = Instant.now()
            // Auch wer lange auf einem Sender bleibt, soll sehen, was danach kommt.
            if (channel != null) model?.need(listOf(channel.id), now, now.plusSeconds(10_800))
            delay(30_000)
        }
    }
    val program = channel?.let(app::programOn)
    val next = channel?.let { model?.next(it.id, now) }
    if (next != null) Words("Danach um ${Formats.clock(next.start)}: ${next.title}", size = 13.5.sp, weight = FontWeight.Bold, opacity = 0.9f, lines = 1)
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
        Sticker("LIVE")
        if (program != null) {
            Words(Formats.clock(program.start), size = 14.sp, weight = FontWeight.Bold)
            SeekTrack(BarStyle.Line, (program.progress(now) ?: 0.0).toFloat(), Modifier.weight(1f).height(42.dp))
            Words(Formats.clock(program.end), size = 14.sp, weight = FontWeight.Bold)
        }
        Pressable({ playback.seekToLive() }, label = "Zum laufenden Bild") { Words("Zum laufenden Bild", Modifier.padding(8.dp), weight = FontWeight.Bold) }
    }
}

/** Zeigt das erkannte Lied, oder dass die App gerade hinhört. */
@Composable
private fun SongCard(app: AppModel, playback: PlaybackController, state: SongState, modifier: Modifier) {
    val isTv = LocalIsTv.current
    ThemedPanel(modifier.safeDrawingPadding().padding(if (isTv) 40.dp else 14.dp).widthIn(max = 430.dp)) {
        when (state) {
            SongState.Listening -> Row(horizontalArrangement = Arrangement.spacedBy(14.dp), verticalAlignment = Alignment.CenterVertically) {
                BusyRing(30.dp)
                Words("Ich höre kurz hin …", size = 16.sp, weight = FontWeight.Bold)
            }
            is SongState.Found -> Row(horizontalArrangement = Arrangement.spacedBy(16.dp), verticalAlignment = Alignment.CenterVertically) {
                if (state.song.artwork != null) RemoteImage(state.song.artwork, Modifier.size(96.dp).clip(rounded(10f)), fits = true) else Icon(Symbols.Music, 54.dp)
                Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Words(state.song.title, size = 18.sp, weight = FontWeight.Black, lines = 2)
                    Words(state.song.artist, weight = FontWeight.Bold, lines = 1)
                    listOfNotNull(state.song.album, state.song.year?.toString()).joinToString(" · ").takeIf { it.isNotEmpty() }?.let { Words(it, size = 13.sp, weight = FontWeight.SemiBold, opacity = 0.8f, lines = 1) }
                    SongButtons(app, state.song.link, isTv)
                }
            }
            is SongState.Failed -> Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Words(state.message, weight = FontWeight.SemiBold)
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    ThemedButton("Noch einmal", { app.songs.listen(playback) }, isProminent = true)
                    ThemedButton("Schließen", app.songs::close, label = "Lied schließen")
                }
            }
        }
    }
    // Am Fernseher lenkt die Karte nicht vom Film ab und verschwindet von selbst.
    if (isTv && state !is SongState.Listening) LaunchedEffect(state) {
        delay(20_000)
        app.songs.close()
    }
}

@Composable
private fun SongButtons(app: AppModel, link: String?, isTv: Boolean) {
    val context = LocalContext.current
    Row(Modifier.padding(top = 6.dp), Arrangement.spacedBy(10.dp)) {
        // Am Fernseher gibt es meist keinen Browser.
        if (link != null && !isTv) ThemedButton("Anhören", { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(link))) } }, isProminent = true, symbol = Symbols.OpenOutside)
        ThemedButton("Schließen", app.songs::close, label = "Lied schließen")
    }
}

@Composable
private fun Round(symbol: String, label: String, onClick: () -> Unit) = Pressable(onClick, label = label, shape = Capsule) {
    Box(Modifier.size(46.dp).background(Color.Black.copy(alpha = 0.35f), Capsule), Alignment.Center) { Icon(symbol, 24.dp) }
}

/** Zeitleiste zum Ziehen. Mit der Fernbedienung springen links und rechts, gehalten immer schneller. */
@Composable
private fun Scrubber(playback: PlaybackController, client: JellyfinClient?, look: PlayerLook, onTouch: () -> Unit) {
    val sheets = remember { PreviewSheets() }
    var target by remember { mutableStateOf<Double?>(null) }
    var streak by remember { mutableIntStateOf(0) }
    val interaction = remember { MutableInteractionSource() }
    val isFocused by interaction.collectIsFocusedAsState()
    val duration = playback.duration.coerceAtLeast(1.0)
    val time = (target ?: playback.position).coerceIn(0.0, duration)
    // Erst springen, wenn die Taste kurz ruht. Sonst lädt der Player bei jedem Schritt neu.
    LaunchedEffect(target, streak) {
        val wanted = target ?: return@LaunchedEffect
        if (streak == 0) return@LaunchedEffect
        delay(450)
        playback.seekTo(wanted)
        target = null
        streak = 0
    }
    val chapters = if (playback.hasChapters) playback.chapters else emptyList()
    val chapter = chapters.getOrNull(Chapters.current(chapters, time))
    if (isFocused && target == null) chapter?.let { Words(it.title, size = 13.5.sp, weight = FontWeight.Bold, opacity = 0.9f, lines = 1) }
    Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        Words(Formats.playbackTime(time), size = 14.sp, weight = FontWeight.Bold)
        Box(Modifier.weight(1f)) { SeekTrack(
            look.bar, (time / duration).toFloat(),
            Modifier.fillMaxWidth().height(42.dp).semantics {
                contentDescription = "Zeitleiste"
                stateDescription = Formats.playbackTime(time)
            }.onKeyEvent { event ->
                val way = if (event.key == Key.DirectionLeft) -1 else if (event.key == Key.DirectionRight) 1 else return@onKeyEvent false
                if (event.type == KeyEventType.KeyDown) {
                    streak++
                    target = (time + way * look.skipSeconds * (1 + streak / 6)).coerceIn(0.0, duration)
                    onTouch()
                }
                true
            }.focusable(interactionSource = interaction).pointerInput(Unit) { detectTapGestures { playback.seekTo(it.x / size.width * playback.duration) } }.pointerInput(Unit) {
                detectHorizontalDragGestures(
                    onDragEnd = {
                        target?.let(playback::seekTo)
                        target = null
                    },
                    onDragCancel = { target = null },
                ) { event, _ ->
                    target = (event.position.x / size.width).coerceIn(0f, 1f) * playback.duration
                    onTouch()
                }
            },
            (playback.buffered / duration).toFloat(), isFocused || target != null, chapters.map { (it.start / duration).toFloat() },
        )
            if (target != null) Preview(playback, client, sheets, time, (time / duration).toFloat(), chapter?.title)
        }
        Words("-" + Formats.playbackTime(duration - time), size = 14.sp, weight = FontWeight.Bold)
    }
}

@Composable
private fun TrackMenu(app: AppModel, playback: PlaybackController, menu: Menu, onClose: () -> Unit) = Sheet(onClose) {
    val focus = remember { FocusRequester() }
    @Composable
    fun Choice(text: String, isSelected: Boolean, isFirst: Boolean = false, action: () -> Unit) = Pressable(
        {
            action()
            onClose()
        },
        Modifier.fillMaxWidth().then(if (isFirst) Modifier.focusRequester(focus) else Modifier), shape = rounded(10f), focusScale = 1.01f,
    ) {
        Row(Modifier.fillMaxWidth().padding(12.dp, 10.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
            Icon(if (isSelected) Symbols.CheckCircle else Symbols.Circle, 20.dp)
            Words(text, weight = if (isSelected) FontWeight.ExtraBold else FontWeight.SemiBold)
        }
    }
    @Composable
    fun Title(text: String) = Words(text, Modifier.padding(12.dp, 10.dp, 12.dp, 4.dp), 18.sp, FontWeight.Black)
    Column(Modifier.verticalScroll(rememberScrollState())) {
        when (menu) {
            Menu.Audio -> {
                Title("Tonspur")
                // Beim Umwandeln schickt der Server nur eine Spur. Für eine andere muss er neu beginnen.
                val streams = playback.plan?.source?.audioStreams.orEmpty()
                if (playback.isTranscoding && streams.isNotEmpty()) {
                    val current = playback.selection.audioIndex ?: (streams.firstOrNull { it.isDefault == true } ?: streams.first()).index
                    streams.forEachIndexed { index, stream -> Choice(streamName(stream, "Tonspur"), stream.index == current, index == 0) { playback.select(playback.selection.copy(audioIndex = stream.index)) } }
                } else playback.audioTracks.forEachIndexed { index, track -> Choice(track.title, track.isSelected, index == 0) { playback.select(track) } }
                if (playback.audioTracks.isEmpty()) Words("Dieser Titel hat keine Tonspuren.", Modifier.padding(12.dp))
                if (!playback.isLive) {
                    Title("Ton verschieben")
                    Words("Kommt der Ton zu früh, schieb ihn mit + nach hinten. Gilt für diesen Titel.", Modifier.padding(12.dp, 2.dp), 13.sp, opacity = 0.75f)
                    ShiftRow("Ton", playback.audioDelay, 0.05) { playback.setDelays(it, playback.subtitleDelay) }
                }
                Title("Lautsprecher")
                fun change(change: (AudioShape) -> AudioShape) {
                    val next = change(app.settings.shape)
                    if (next == app.settings.shape) return
                    app.settings = app.settings.copy(shape = next)
                    playback.reopen()
                }
                val shape = app.settings.shape
                for (layout in AudioLayout.entries) Choice(layout.title, layout == shape.layout) { change { it.copy(layout = layout) } }
                Title("Klang")
                Choice("Stereo auf alle Lautsprecher verteilen", shape.upmixes) { change { it.copy(upmixes = !it.upmixes) } }
                if (shape.upmixes && playback.outputChannels() < 6) Words("An diesem Ausgang kommen nur zwei Kanäle an. Dort bleibt es bei Stereo.", Modifier.padding(12.dp, 2.dp), 13.sp, opacity = 0.75f)
                Choice("Stimmen lauter", shape.dialogDecibels > 0) { change { it.copy(dialogDecibels = if (it.dialogDecibels > 0) 0 else 6) } }
                Choice("Nachtmodus: Lautes leiser, Leises lauter", shape.isNight) { change { it.copy(isNight = !it.isNight) } }
                if (streams.any { it.codec?.lowercase() in setOf("dts", "dca") }) {
                    Title("DTS umwandeln in")
                    for (output in DtsOutput.entries) Choice(output.title, output == app.settings.dts) {
                        app.settings = app.settings.copy(dts = output)
                        playback.reopen()
                    }
                }
            }
            Menu.Subtitles -> {
                Title("Untertitel")
                if (playback.isTranscoding) {
                    Choice("Aus", playback.selection.subtitleIndex == null, true) { playback.select(playback.selection.copy(subtitleIndex = null)) }
                    for (stream in playback.plan?.source?.subtitleStreams.orEmpty())
                        Choice(streamName(stream, "Untertitel"), stream.index == playback.selection.subtitleIndex) { playback.select(playback.selection.copy(subtitleIndex = stream.index)) }
                } else {
                    Choice("Aus", playback.subtitleTracks.none { it.isSelected }, true) { playback.turnOffSubtitles() }
                    playback.subtitleTracks.forEach { track -> Choice(track.title, track.isSelected) { playback.select(track) } }
                }
                if (!playback.isLive) {
                    Title("Untertitel verschieben")
                    Words("Kommt er zu früh, schieb ihn mit + nach hinten. Gilt für diesen Titel.", Modifier.padding(12.dp, 2.dp), 13.sp, opacity = 0.75f)
                    ShiftRow("Untertitel", playback.subtitleDelay, 0.25) { playback.setDelays(playback.audioDelay, it) }
                    if (playback.active?.method != StreamMethod.Local) {
                        Title("Untertitel im Internet suchen")
                        SubtitleSearch(app, playback, onClose)
                    }
                }
            }
            Menu.More -> {
                if (playback.active?.method != StreamMethod.Local) {
                    Title("Qualität")
                    StreamQuality.entries.forEachIndexed { index, quality -> Choice(quality.description, quality == app.quality, index == 0) { playback.changeQuality(quality) } }
                }
                Title("Tempo")
                listOf(0.75f, 1f, 1.25f, 1.5f, 2f).forEachIndexed { index, speed ->
                    Choice(if (speed == 1f) "Normal" else "${"$speed".replace('.', ',')}×", playback.speed == speed, index == 0 && playback.active?.method == StreamMethod.Local) { playback.changeSpeed(speed) }
                }
                if (!playback.isLive) {
                    Title("Einschlaf-Timer")
                    Choice("Aus", app.sleep == null) { app.sleep = null }
                    app.sleep?.takeIf { it.until != null }?.let { Choice(it.title(Instant.now()), true) {} }
                    Choice("Am Ende des Titels", app.sleep?.let { it.until == null } == true) { app.sleep = SleepTimer(null) }
                    for (minutes in SleepTimer.minutes) Choice("In $minutes Minuten", false) { app.sleep = SleepTimer.after(minutes, Instant.now()) }
                }
                Title("Hochskalieren")
                for (sharpens in listOf(false, true)) Choice(PlaybackController.scaling(sharpens), sharpens == app.settings.sharpens) {
                    app.settings = app.settings.copy(sharpens = sharpens)
                    playback.reopen()
                }
                Title("Anzeige über dem Film")
                for (mode in StatsMode.entries) Choice(mode.title, mode == app.settings.stats) { app.settings = app.settings.copy(stats = mode) }
                Title("Puffer")
                for (size in BufferSize.entries) Choice(size.title, size == app.settings.buffer) { app.settings = app.settings.copy(buffer = size) }
                Words("Ein neuer Puffer gilt ab dem nächsten Start.", Modifier.padding(12.dp, 2.dp), 13.sp, opacity = 0.75f)
                Title("Quelle")
                Words(listOfNotNull(playback.sourceTitle, playback.versionTitle).joinToString("\n"), Modifier.padding(12.dp, 4.dp))
            }
        }
    }
    if (app.codecs.isTv) LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
}

private fun streamName(stream: JellyfinStream, fallback: String) =
    stream.displayTitle?.takeIf { it.isNotEmpty() } ?: listOfNotNull(Formats.language(stream.language) ?: fallback, stream.codec?.uppercase()).joinToString(" · ")

/** Blendet Leisten aus, hält den Bildschirm wach und stellt den Fernseher auf die Bildrate des Films um. */
@OptIn(UnstableApi::class)
@Composable
private fun FullScreen(playback: PlaybackController, matchesFrameRate: Boolean) {
    val activity = LocalContext.current as Activity
    val window = activity.window
    // Auf dem Handy dreht sich der Player ins Querformat, auch wenn das automatische Drehen aus ist. Tablets bleiben, wie man sie hält.
    val isPhone = LocalConfiguration.current.smallestScreenWidthDp < 600 && !LocalIsTv.current
    val wasUpright = remember { activity.resources.configuration.orientation == Configuration.ORIENTATION_PORTRAIT }
    DisposableEffect(isPhone) {
        if (isPhone) activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        onDispose {
            // Liegt das Handy flach, weiß Android nicht, wie herum es gehört, und ließe es quer. Deshalb dreht die App erst selbst zurück und gibt es dann frei.
            activity.requestedOrientation = if (isPhone && wasUpright) ActivityInfo.SCREEN_ORIENTATION_PORTRAIT else ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
            window.decorView.postDelayed({
                if (activity.requestedOrientation == ActivityInfo.SCREEN_ORIENTATION_PORTRAIT) activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
            }, 1500)
        }
    }
    DisposableEffect(Unit) {
        val bars = WindowCompat.getInsetsController(window, window.decorView)
        bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        bars.hide(WindowInsetsCompat.Type.systemBars())
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        onDispose {
            bars.show(WindowInsetsCompat.Type.systemBars())
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            window.attributes = window.attributes.apply { preferredDisplayModeId = 0 }
        }
    }
    val rate = playback.videoFormat?.frameRate ?: 0f
    LaunchedEffect(rate) {
        if (!matchesFrameRate || rate < 20) return@LaunchedEffect
        @Suppress("DEPRECATION")
        val display = window.windowManager.defaultDisplay
        val current = display.mode
        // Gleiche Auflösung und eine Bildrate, in die der Film ohne Rest passt: 24 in 24 oder 48, 25 in 50.
        val best = display.supportedModes.filter { it.physicalWidth == current.physicalWidth && it.physicalHeight == current.physicalHeight }
            .minByOrNull { mode -> abs(mode.refreshRate / rate - Math.round(mode.refreshRate / rate)) * 100 + mode.refreshRate / 1000 } ?: return@LaunchedEffect
        if (best.modeId != current.modeId) window.attributes = window.attributes.apply { preferredDisplayModeId = best.modeId }
    }
}
