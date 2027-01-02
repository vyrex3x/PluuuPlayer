package app.pluuu.kit

import java.io.IOException
import java.io.InputStream
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.net.URLEncoder
import kotlin.random.Random
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/**
 * Kleine Seite, die der Fernseher selbst im Heimnetz anbietet, solange er auf eine Anmeldung wartet. Das Handy öffnet sie im Browser, eine App braucht es dafür nicht.
 * AniList und MyAnimeList kennen nämlich keinen Code zum Eintippen wie Trakt. Der Weg: Diese Seite schickt das Handy über [TrackerService.PAGE] zum Dienst, und die bringt die Antwort hierher
 * zurück. Klappt das nicht, nimmt sie bei AniList auch einen kopierten Text an.
 * @param authorize Anmeldeseite des Dienstes, die zu [TrackerService.PAGE] zurückkehrt.
 * @param signIn Anmeldeseite, die mit einem Text zum Kopieren endet. null: gibt es bei diesem Dienst nicht.
 * @param appLink Öffnet stattdessen Pluuu Player auf dem Handy.
 * @param accept Prüft den Text und meldet, was nicht stimmt. null: angenommen.
 */
class SignInPage(
    private val service: String, private val deviceName: String, private val authorize: String?, private val signIn: String?, private val appLink: String, private val scope: CoroutineScope, private val accept: suspend (String) -> String?,
    private val host: String? = localAddress(),
    /** Statt einer Anmeldung nur ein Feld für einen Text, zum Beispiel die Adresse eines Add-ons. Darin steht, was gefragt ist. */
    private val asks: String? = null,
) {
    /** Steht auf dem Fernseher. So nimmt die Seite nur an, wer davor sitzt. */
    val code: String = "%04d".format(Random.nextInt(10_000))
    private var tries = 0
    private val socket = try {
        ServerSocket(PORT)
    } catch (_: IOException) {
        ServerSocket(0)
    }
    val port: Int get() = socket.localPort

    /** Der Weg über die Seite im Internet. Hinter dem „#“, damit GitHub nichts davon erfährt. */
    private val way: String? get() = if (authorize == null || host == null) null else "${TrackerService.PAGE}#an=$host:$port&code=$code&weiter=${URLEncoder.encode(authorize, "UTF-8")}"

    fun start() {
        scope.launch(Dispatchers.IO) {
            while (!socket.isClosed) {
                val visitor = try {
                    socket.accept()
                } catch (_: IOException) {
                    break
                }
                launch {
                    try {
                        visitor.use { serve(it) }
                    } catch (_: IOException) {
                        // Das Handy hat die Seite schon wieder geschlossen.
                    }
                }
            }
        }
    }

    fun close() {
        try {
            socket.close()
        } catch (_: IOException) {
        }
    }

    private suspend fun serve(visitor: Socket) {
        visitor.soTimeout = 8000
        val (head, body) = read(visitor.getInputStream())
        val (method, target) = head.substringBefore('\r').split(' ').let { (it.getOrNull(0) ?: return) to (it.getOrNull(1) ?: return) }
        val values = form(if (method == "POST") body else target.substringAfter('?', ""))
        val given = values["code"].orEmpty().filter(Char::isDigit)
        val page = when {
            target.substringBefore('?') != "/" -> return answer(visitor, 404, page("<p>Hier ist nichts.</p>"))
            tries >= MOST_TRIES -> page("<p>Zu viele Versuche. Brich die Anmeldung am Fernseher ab und starte sie neu.</p>")
            given.isEmpty() -> askForCode("")
            given != code -> {
                tries++
                askForCode("Dieser Code steht nicht auf dem Fernseher.")
            }
            // So kommt es aus dem QR-Code: gleich weiter zum Dienst.
            values["los"] != null && way != null -> return answer(visitor, 302, "", way)
            values["text"].isNullOrBlank() -> steps("")
            else -> {
                val sent = values["text"].orEmpty()
                val text = if (asks != null) sent.trim() else if (Regex("(^|&)code=").containsMatchIn(sent) && "state=" in sent) sent else tokenIn(sent)
                val problem = if (text != null) accept(text) else "Das ist nicht der ganze Text. Kopiere alles, was $service anzeigt."
                if (problem == null && asks != null) page("<h2>Fertig</h2><p>Auf „${safe(deviceName)}“ eingetragen. Du kannst diese Seite schließen oder noch etwas hinzufügen.</p>" + field())
                else if (problem == null) page("<h2>Fertig</h2><p>„${safe(deviceName)}“ ist jetzt bei $service angemeldet. Du kannst diese Seite schließen.</p>") else steps(problem)
            }
        }
        answer(visitor, 200, page)
    }

    private fun askForCode(problem: String) = page(
        "<p>Gib den Code ein, der auf dem Fernseher steht.</p>${note(problem)}<form><input name=code inputmode=numeric maxlength=4 autofocus autocomplete=off><button>Weiter</button></form>",
    )

    private fun field() = "<form method=post><input type=hidden name=code value=$code><textarea name=text rows=4 placeholder=\"${safe(asks.orEmpty())}\"></textarea><button>An den Fernseher schicken</button></form>"

    private fun steps(problem: String): String {
        if (asks != null) return page(note(problem) + field())
        val app = "<a class=second href=\"${safe(appLink)}\">In Pluuu Player öffnen</a>"
        val main = way?.let { "<p>Melde dich an, danach ist der Fernseher von selbst verbunden.</p><a href=\"${safe(it)}\">Bei $service anmelden</a>" }.orEmpty()
        if (signIn == null) return page("${note(problem)}$main<p class=small>Oder mit Pluuu Player auf diesem Handy, angemeldet am selben Jellyfin-Server:</p>$app")
        return page(
            "${note(problem)}$main<details><summary>Klappt das nicht?</summary><ol><li>Melde dich bei $service an.<a href=\"${safe(signIn)}\" target=_blank>Bei $service anmelden</a></li><li>$service zeigt dir danach einen langen Text. Kopiere ihn ganz.</li>" +
                "<li>Komm hierher zurück und setz ihn ein:<form method=post><input type=hidden name=code value=$code><textarea name=text rows=4 placeholder=\"Text einsetzen\"></textarea><button>An den Fernseher schicken</button></form></li></ol>" +
                "<p class=small>Hast du Pluuu Player auf diesem Handy, geht es auch ohne Kopieren:</p>$app</details>",
        )
    }

    private fun note(text: String) = if (text.isEmpty()) "" else "<p class=bad>${safe(text)}</p>"

    private fun page(content: String) = """<!doctype html><html lang=de><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>Pluuu Player</title><style>
body{font:17px system-ui,sans-serif;background:#5b2ee0;color:#fff;margin:0;padding:28px 22px;max-width:520px;margin:auto}h1{font-size:26px}li{margin:0 0 22px}
a,button{display:block;box-sizing:border-box;width:100%;margin-top:12px;padding:15px;border:0;border-radius:14px;background:#ffd23f;color:#1b1033;font:700 17px system-ui;text-align:center;text-decoration:none}
a.second{background:#7a55ee;color:#fff}input,textarea{box-sizing:border-box;width:100%;margin-top:12px;padding:13px;border:0;border-radius:12px;font:17px system-ui}.bad{background:#fff;color:#a3122b;padding:12px;border-radius:12px;font-weight:700}.small{opacity:.85;font-size:15px}details{margin-top:28px}summary{font-weight:700}
</style><h1>$service auf „${safe(deviceName)}“</h1>$content</html>"""

    private fun answer(visitor: Socket, status: Int, page: String, next: String? = null) {
        val data = page.toByteArray()
        visitor.getOutputStream().apply {
            write("HTTP/1.1 $status OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: ${data.size}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n${next?.let { "Location: $it\r\n" }.orEmpty()}Connection: close\r\n\r\n".toByteArray())
            write(data)
            flush()
        }
    }

    companion object {
        private const val PORT = 8765
        private const val MOST_TRIES = 8
        private const val MOST_BYTES = 16_384

        private fun safe(text: String) = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

        private fun form(text: String): Map<String, String> = text.split('&').filter { '=' in it }.associate { part ->
            part.substringBefore('=') to runCatching { URLDecoder.decode(part.substringAfter('='), "UTF-8") }.getOrDefault("")
        }

        /** Kopf und Inhalt einer Anfrage. */
        private fun read(input: InputStream): Pair<String, String> {
            val data = java.io.ByteArrayOutputStream()
            val part = ByteArray(2048)
            var end = -1
            var wanted = 0
            while (data.size() < MOST_BYTES) {
                val count = input.read(part)
                if (count < 0) break
                data.write(part, 0, count)
                val text = data.toString("ISO-8859-1")
                if (end < 0) {
                    end = text.indexOf("\r\n\r\n")
                    if (end >= 0) wanted = Regex("(?i)content-length: *(\\d+)").find(text.take(end))?.groupValues?.get(1)?.toIntOrNull() ?: 0
                }
                if (end >= 0 && data.size() >= end + 4 + wanted) break
            }
            val text = data.toString("ISO-8859-1")
            return if (end < 0) text to "" else text.take(end) to text.drop(end + 4).take(wanted)
        }

        /** Das Token aus dem eingesetzten Text. Manche kopieren die ganze Adresse mit. null: Es ist nicht der ganze Text. */
        fun tokenIn(text: String): String? =
            (Regex("access_token=([^&\\s]+)").find(text)?.groupValues?.get(1) ?: text).filterNot(Char::isWhitespace).takeIf { Regex("[\\w.\\-]{8,6000}").matches(it) }

        /** Adresse dieses Geräts im Heimnetz, Kabel vor WLAN. */
        fun localAddress(): String? = runCatching {
            NetworkInterface.getNetworkInterfaces().toList().filter { it.isUp && !it.isLoopback && !it.isVirtual }.sortedBy { if (it.name.startsWith("eth")) 0 else if (it.name.startsWith("wlan")) 1 else 2 }
                .flatMap { it.inetAddresses.toList() }.filterIsInstance<Inet4Address>().firstOrNull { it.isSiteLocalAddress }?.hostAddress
        }.getOrNull()
    }
}
