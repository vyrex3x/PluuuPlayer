"""Prüft Fernsteuerung, Watch Party und Aufnahmen gegen einen echten Jellyfin-Server, am Handy oder am Fernseher. Befehle der anderen Geräte kommen von echter_server.py."""
import base64
import html
import json
import os
import re
import sys
import time
import urllib.parse
import urllib.request

from geraet import PACKAGE, Device, adb, shell

d = Device(sys.argv[1])
adb("reverse", "tcp:8096", "tcp:8096")
shell(f"pm grant {PACKAGE} android.permission.POST_NOTIFICATIONS", check=False)
is_tv = "Fernseher" in sys.argv[2]
code = ""


def ask(path, **query):
    text = urllib.parse.urlencode(query)
    answer = json.load(urllib.request.urlopen(f"http://127.0.0.1:8099/{path}{'?' + text if text else ''}", timeout=60))
    assert not (isinstance(answer, dict) and answer.get("Fehler")), f"{path}: {answer['Fehler']}"
    return answer


def stand():
    return ask("stand")


def wait(what, check, seconds=15):
    end = time.time() + seconds
    while not (found := check()):
        assert time.time() < end, f"Nach {seconds} Sekunden immer noch nicht: {what}. Stand: {stand()}"
        time.sleep(0.5)
    return found


def together(what):
    """Ob die App und Theo an derselben Stelle stehen."""
    time.sleep(1)
    now = stand()
    assert abs(now["Sekunden"] - now["Freund"]) < 0.7, f"{what}: hier {now['Sekunden']:.2f}, Theo {now['Freund']}"
    print(f"    {what}: hier {now['Sekunden']:.2f}, Theo {now['Freund']}", flush=True)


def focused():
    node = next((node for node in d.nodes() if node["focused"]), None)
    return "" if node is None else node["text"] or "Eingabefeld"


def walk(key, wanted, most=14):
    seen = []
    for _ in range(most + 1):
        now = focused()
        if now.startswith(wanted):
            return
        seen.append(now)
        d.key(key)
    raise AssertionError(f"„{wanted}“ mit {key} nicht erreicht, ausgewählt waren: {seen}")


MENU = ["Start", "Filme", "Serien", "Anime", "Live-TV", "Favoriten", "Ordner", "Erkunden", "Verbinden", "Downloads", "Suche", "Einstellungen"]


def area(name):
    """Öffnet einen Bereich, am Fernseher über die Leiste links."""
    if not is_tv:
        if name in ("Filme", "Live-TV"):
            d.tap("Mediathek", last=True)
            # Der Bereich merkt sich seine Seite. Noch einmal gedrückt, führt er an den Anfang.
            if name not in d.texts():
                d.tap("Mediathek", last=True)
            return d.tap(name)
        if name == "Verbinden":
            d.tap("Start", last=True)
        return d.tap(name)
    for _ in range(12):
        if focused() in MENU:
            break
        d.key("DPAD_LEFT")
    steps = MENU.index(name) - MENU.index(focused())
    d.key(*["DPAD_DOWN" if steps > 0 else "DPAD_UP"] * abs(steps))
    assert focused() == name, f"Erwartet „{name}“, ausgewählt ist „{focused()}“."
    d.key("DPAD_CENTER")
    time.sleep(2)


def reach(wanted):
    """Bringt die Auswahl am Fernseher zu etwas, das zu sehen ist. Die Richtung ergibt sich daraus, wo beides steht."""
    seen, stuck = [], False
    for _ in range(34):
        nodes = d.nodes()
        exact = any(node["text"] == wanted for node in nodes)
        goal = next((node for node in nodes if (node["text"] == wanted if exact else node["text"].startswith(wanted))), None)
        here = next((node for node in nodes if node["focused"]), None)
        name = here["text"] if here else ""
        # Kacheln heißen „Salzwind, 2024“, der Text darunter nur „Salzwind“.
        if here and (name == wanted or name.startswith(wanted + ",") or not exact and name.startswith(wanted)):
            return
        stuck = bool(seen) and seen[-1] == (name, here and here["y"])
        seen.append((name, here and here["y"]))
        if here is None or goal is None:
            d.key("DPAD_RIGHT" if name in MENU or here is None else "DPAD_DOWN")
            continue
        down, right = goal["y"] - here["y"], goal["x"] - here["x"]
        # Aus der Leiste links geht es immer erst nach rechts hinaus. Kommt die Auswahl nicht weiter, hilft die andere Richtung.
        goes_down = abs(down) > 45 and name not in MENU
        if stuck:
            goes_down = not goes_down
        d.key(("DPAD_DOWN" if down > 0 else "DPAD_UP") if goes_down else ("DPAD_RIGHT" if right > 0 else "DPAD_LEFT"))
    raise AssertionError(f"„{wanted}“ nicht erreicht, ausgewählt waren: {[name for name, _ in seen]}")


def press(wanted):
    """Drückt einen Knopf, am Fernseher mit den Tasten der Fernbedienung."""
    if not is_tv:
        return d.tap(wanted)
    reach(wanted)
    d.key("DPAD_CENTER")
    time.sleep(1.2)


def close():
    d.key("BACK")
    if is_tv and stand()["Titel"]:
        d.key("BACK")
    wait("Der Player ist zu", lambda: not stand()["Titel"])
    time.sleep(1.5)


def login():
    d.start()
    d.find("Verbinden", 60)
    if is_tv:
        walk("DPAD_DOWN", "Eingabefeld", 4)
        d.write("127.0.0.1:8096")
    else:
        d.type(0, "127.0.0.1:8096")
    d.key("ENTER")
    d.find("Benutzername", 30)
    time.sleep(1)
    if is_tv:
        # Leere Felder tragen am Fernseher keine Beschriftung.
        walk("DPAD_DOWN", "Eingabefeld", 4)
        d.write("nela")
        d.key("DPAD_DOWN")
        d.write("test")
    else:
        d.type(0, "nela")
        d.key("ENTER")
        d.write("test")
    d.key("ENTER")
    d.find("Salzwind", 40)
    time.sleep(2)
    d.shot("e1 Start")


def controlled():
    """Ein anderes Gerät spielt hier ab und steuert."""
    wait("Der Server weiß, dass sich die App steuern lässt", lambda: stand()["Steuerbar"])
    ask("fern/spiele", name="Salzwind", sekunden=30)
    wait("Der Film startet", lambda: stand()["Titel"] == "Salzwind", 40)
    wait("Er beginnt an der gewünschten Stelle", lambda: stand()["Sekunden"] >= 29)
    d.watch()
    ask("fern/zustand", befehl="Pause")
    wait("Pause ist sofort gemeldet", lambda: stand()["Pausiert"], 5)
    ask("fern/zustand", befehl="Seek", sekunden=70)
    wait("Springen kommt an", lambda: abs(stand()["Sekunden"] - 70) < 1.5, 8)
    ask("fern/befehl", name="SetVolume", Volume=40)
    wait("Die Lautstärke kommt an", lambda: abs((stand()["Laut"] or 0) - 40) < 8, 6)
    ask("fern/zustand", befehl="Unpause")
    wait("Weiter kommt an", lambda: stand()["Pausiert"] is False, 6)
    d.shot("e2 Ferngesteuert")
    ask("fern/zustand", befehl="Stop")
    wait("Beenden schließt den Player", lambda: not stand()["Titel"], 10)
    time.sleep(2)


def keys():
    """Pfeile und OK vom Handy bewegen die Auswahl am Fernseher."""
    area("Filme")
    d.find("Sortieren nach", 20)
    before = focused()
    for name in ("MoveRight", "MoveDown", "MoveDown"):
        ask("fern/befehl", name=name)
        time.sleep(0.7)
    after = focused()
    assert before != after, f"Die Auswahl steht immer noch auf „{before}“."
    ask("fern/befehl", name="GoHome")
    d.find("Das Uhrwerk", 15)


def steering():
    """Diese App steuert den Fernseher."""
    def log(kind):
        return [entry for entry in ask("protokoll/fernseher") if entry["Art"] == kind]

    area("Verbinden")
    d.find("Wohnzimmer TV steuern", 20)
    d.shot("e3 Verbinden")
    d.tap("Wohnzimmer TV steuern")
    d.find("Etwas abspielen", 15)
    d.shot("e4 Fernbedienung leer")
    # Direkt aus der Fernbedienung: erst aus den Reihen, dann über die Suche. Bei einer Serie startet die erste offene Folge.
    up = lambda: d.swipe(d.size()[0] // 2, d.size()[1] * 3 // 5, d.size()[0] // 2, d.size()[1] // 4)
    def top():
        for _ in range(6):
            d.swipe(d.size()[0] // 2, d.size()[1] // 4, d.size()[0] // 2, d.size()[1] * 3 // 4)

    def reach(wanted):
        """Schiebt die Seite, bis etwas ganz zu sehen ist und nicht hinter den Leisten liegt."""
        for step in range(16):
            node = next((node for node in d.nodes() if node["text"].startswith(wanted)), None)
            if node and node["y"] < d.size()[1] * 0.72:
                return
            if step == 8:
                top()
            d.swipe(d.size()[0] // 2, d.size()[1] * 3 // 5, d.size()[0] // 2, d.size()[1] * 2 // 5, 500)
        raise AssertionError(f"„{wanted}“ ist nicht zu finden. Zu sehen: {d.texts()}")

    for _ in range(4):
        if any(text.startswith("Das Uhrwerk, 2021, sofort") for text in d.texts()):
            break
        up()
    d.shot("e4 Auswahl")
    # Der Film hat zwei Fassungen. Auch für ein anderes Gerät lässt sich die Quelle wählen.
    d.tap("Das Uhrwerk, 2021, sofort abspielen")
    d.find("Quelle wählen", 15)
    second = wait("Zwei Quellen zur Wahl", lambda: next((text for text in d.texts() if "Zweite Fassung" in text), None), 15)
    d.shot("e4 Quelle wählen")
    assert not log("Play"), "Der Film startete, bevor die Quelle gewählt war."
    d.tap(second)
    wait("Der Film startet auf dem Fernseher", lambda: len(log("Play")) == 1, 10)
    first = log("Play")[-1]
    assert first["Quelle"] and first["Quelle"] != first["Titel"][0], f"Bestellt war {first}."
    time.sleep(4)
    for _ in range(3):
        d.swipe(d.size()[0] // 2, d.size()[1] // 4, d.size()[0] // 2, d.size()[1] * 3 // 4)
    reach("Andere Quelle")
    d.tap("Andere Quelle", 15)
    other = wait("Die andere Quelle", lambda: next((text for text in d.texts() if "Uhrwerk (2021)" in text and "Zweite" not in text), None), 15)
    d.shot("e4 Andere Quelle")
    d.tap(other)
    wait("Die Quelle wechselt, während der Film läuft", lambda: len(log("Play")) == 2, 10)
    last = log("Play")[-1]
    assert last["Quelle"] != first["Quelle"] and last["Sekunden"] >= 3, f"Erst {first}, dann {last}."
    ask("fernseher/stopp")
    time.sleep(3)
    for _ in range(3):
        d.swipe(d.size()[0] // 2, d.size()[1] // 4, d.size()[0] // 2, d.size()[1] * 3 // 4)
    d.type(0, "hafen")
    d.key("BACK")
    d.find("Hafenviertel, 2025, sofort abspielen", 15)
    d.shot("e4 Suche")
    d.tap("Hafenviertel, 2025, sofort abspielen")
    wait("Eine Serie aus der Suche startet mit einer Folge", lambda: len(log("Play")) == 3, 10)
    ask("fernseher/stopp")
    time.sleep(3)
    # Unter der Auswahl liegen die Tasten für den Fernseher.
    for _ in range(6):
        if "Hoch" in d.texts() and "OK" in d.texts():
            break
        up()
    d.tap("Hoch")
    d.tap("OK")
    d.shot("e4 Tasten")
    assert [entry["Befehl"] for entry in log("Allgemein")] == ["MoveUp", "Select"], f"Angekommen ist {ask('protokoll/fernseher')}. Zu sehen: {d.texts()}"
    d.key("BACK", "BACK")
    area("Filme")
    d.tap("Neonregen")
    d.find("Abspielen auf Wohnzimmer TV", 20)
    d.shot("e5 Film mit Ziel")
    d.tap("Abspielen auf Wohnzimmer TV")
    wait("Der Film startet auf dem Fernseher", lambda: len(log("Play")) == 4, 10)
    assert not stand()["Titel"], "Der Film läuft auch hier."
    # Die Leiste unten steuert auch, ohne dass man die Fernbedienung öffnet.
    d.tap("Pause", 15)
    wait("Pause kommt beim Fernseher an", lambda: log("Playstate") and log("Playstate")[-1]["Befehl"] == "PlayPause", 6)
    d.tap("Wohnzimmer TV steuern")
    # Bildformat und Ton meldet der Fernseher selbst, der Server weiß davon nichts.
    d.find("Blu-ray Remux", 20)
    d.shot("e6 Fernbedienung")
    def choose(row, wanted, order):
        reach(row)
        d.tap(row)
        d.tap(wanted)
        kind, value = order.split("=")
        wait(f"{row}: {wanted} kommt beim Fernseher an", lambda: any(entry["Befehl"] == kind and entry["Wert"] == value for entry in log("Pluuu")), 8)
    choose("Sprache", "Englisch · DTS-HD MA", "tonspur=1")
    choose("Untertitel", "Deutsch · Erzwungen", "untertitel=0")
    choose("Tonausgabe", "5.1", "ton=Surround51")
    d.shot("e6 Bild und Ton")
    choose("Umwandeln", "720p", "qualitaet=Hd")
    choose("Hochskalieren", "Filme und Serien, scharf", "hochskalieren=sharp")
    reach("Hier weiterschauen")
    wait("Der Fernseher bestätigt alles", lambda: any("Vom Server umgewandelt" in text for text in d.texts()) or "720p · 5 Mbit/s" in d.texts(), 12)
    d.shot("e6 Umgestellt")
    reach("Bewerten")
    assert "Merkliste" in d.texts() and "Zur Trakt-Bibliothek" in d.texts(), f"Zu sehen: {d.texts()}"
    d.shot("e6 Kapitel und Merken")
    top()
    d.tap("30 Sekunden vor")
    seek = wait("Springen kommt beim Fernseher an", lambda: [entry for entry in log("Playstate") if entry["Befehl"] == "Seek"], 6)[-1]
    assert 30 <= seek["Sekunden"] < 60, f"Gesprungen ist er auf {seek['Sekunden']}."
    reach("Hier weiterschauen")
    d.tap("Hier weiterschauen")
    wait("Der Film kommt zurück aufs Handy", lambda: stand()["Titel"] == "Neonregen", 30)
    wait("An derselben Stelle", lambda: stand()["Sekunden"] >= 30, 15)
    close()


def handover():
    """Der Fernseher zeigt einen QR-Code, und das Handy schickt die Anmeldung verschlüsselt über den Server."""
    from cryptography.hazmat.primitives.ciphers.aead import AESGCM

    area("Einstellungen")
    press("Tracker")
    press("AniList")
    press("Bei AniList anmelden")
    link = d.qr()
    d.shot("h1 QR AniList")
    # Der QR-Code führt auf eine Seite des Fernsehers. Von dort geht es in die App auf dem Handy.
    match = re.fullmatch(r"http://[\d.]+:(\d+)/\?code=(\d{4})&los=1", link)
    assert match, f"Der QR-Code führt zu {link}"
    adb("forward", "tcp:8765", f"tcp:{match[1]}")
    page = urllib.request.urlopen(f"http://127.0.0.1:8765/?code={match[2]}").read().decode()
    link = html.unescape(re.search(r'href="(pluuuplayer://[^"]+)"', page)[1])
    values = dict(urllib.parse.parse_qsl(link.split("?", 1)[1]))
    assert values["dienst"] == "anilist" and values["name"], f"Im QR-Code fehlt etwas: {sorted(values)}"
    key = base64.urlsafe_b64decode(values["schluessel"] + "=")

    def send(key, token):
        nonce = os.urandom(12)
        text = json.dumps({"service": "anilist", "token": token, "until": int(time.time()) + 86400}).encode()
        ask("fern/befehl", name="DisplayMessage", Header="pluuu-anmeldung", Text=base64.urlsafe_b64encode(nonce + AESGCM(key).encrypt(nonce, text, None)).decode().rstrip("="))

    # Mit einem fremden Schlüssel darf nichts passieren.
    send(os.urandom(32), "fremd")
    time.sleep(3)
    assert "Angemeldet" not in d.texts(), "Eine fremde Nachricht hat den Fernseher angemeldet."
    send(key, "geheim")
    d.find("Angemeldet", 10)
    d.shot("h2 Angemeldet")
    press("Abmelden")
    d.find("Bei AniList anmelden", 10)


def host():
    """Watch Party eröffnen, Theo tritt bei, und alles gilt für beide."""
    global code
    area("Verbinden")
    press("Watch Party eröffnen")
    shown = wait("Der Code erscheint", lambda: next((text for text in d.texts() if re.fullmatch(r"(Code )?[A-Z0-9]( [A-Z0-9]){4}", text)), None), 20)
    code = shown.replace("Code", "").replace(" ", "")
    ask("party/beitreten", code=code)
    d.find("theo", 15)
    d.shot("p1 Party")
    area("Filme")
    press("Salzwind")
    d.find("Abspielen für alle", 20)
    time.sleep(1.5)
    d.shot("p2 Film für alle")
    press("Abspielen für alle")
    wait("Der Film startet bei beiden", lambda: (now := stand())["Titel"] == "Salzwind" and now["FreundLaeuft"], 45)
    time.sleep(8)
    d.shot("p3 Gemeinsam")
    ask("party/pause")
    wait("Theos Pause hält auch hier an", lambda: stand()["Pausiert"], 6)
    together("Nach Theos Pause")
    ask("party/springe", sekunden=60)
    wait("Theos Sprung gilt auch hier", lambda: abs(stand()["Sekunden"] - 60) < 1, 10)
    ask("party/weiter")
    wait("Danach läuft es bei beiden weiter", lambda: (now := stand())["FreundLaeuft"] and not now["Pausiert"], 15)
    time.sleep(5)
    d.key("MEDIA_PAUSE")
    wait("Die Pause von hier hält Theo an", lambda: not stand()["FreundLaeuft"], 6)
    together("Nach der eigenen Pause")
    d.key("MEDIA_PLAY")
    wait("Weiter von hier gilt für beide", lambda: stand()["FreundLaeuft"], 10)
    time.sleep(3)
    d.key("MEDIA_REWIND")
    wait("Ein Sprung von hier gilt für beide", lambda: len([entry for entry in ask("protokoll/freund") if entry.get("Befehl") == "Seek"]) >= 2, 8)
    wait("Und danach läuft es wieder", lambda: stand()["FreundLaeuft"], 15)
    close()
    assert stand()["FreundLaeuft"], "Wer den Player schließt, hält die anderen auf."
    area("Verbinden")
    d.shot("p4 Wieder einsteigen")
    press("Wieder einsteigen")
    wait("Der Film öffnet sich an der Stelle der anderen", lambda: (now := stand())["Titel"] == "Salzwind" and now["FreundLaeuft"] and abs(now["Sekunden"] - now["Freund"]) < 14, 30)
    close()
    leave()
    assert len(ask("party/liste")[0]["Participants"]) == 1, "Nach dem Verlassen ist Theo nicht allein."
    ask("party/verlassen")


def leave():
    area("Verbinden")
    press("Party verlassen")
    d.find("Watch Party eröffnen", 10)


def join():
    """Beitreten mit einem Code, danach sucht Theo aus."""
    ask("party/eroeffnen", code="K7M2P")
    area("Verbinden")
    if is_tv:
        reach("Watch Party eröffnen")
        walk("DPAD_DOWN", "Eingabefeld", 3)
        d.write("k7m2p")
        d.key("ENTER")
    else:
        d.type(0, "zzzzz")
        d.key("ENTER")
        d.find("Zu diesem Code gibt es keine Watch Party", 15)
        field = next(node for node in d.nodes() if node["field"])
        shell(f"input tap {field['x']} {field['y']}")
        time.sleep(1)
        shell("input keyevent KEYCODE_MOVE_END; input keyevent " + " ".join(["KEYCODE_DEL"] * 7))
        d.write("k7m2p")
        d.key("ENTER")
    wait("Der Code steht da", lambda: any(text.endswith("K 7 M 2 P") for text in d.texts()), 15)
    d.find("nela", 10)
    d.shot("p5 Beigetreten")
    ask("party/spiele", name="Neonregen", sekunden=20)
    wait("Theos Film öffnet sich hier von selbst", lambda: (now := stand())["Titel"] == "Neonregen" and now["FreundLaeuft"], 45)
    time.sleep(6)
    ask("party/pause")
    time.sleep(1.5)
    together("Nach Theos Pause")
    close()
    leave()
    ask("party/verlassen")


def television():
    """Umschalten wie am Fernseher, das Programm von morgen und eine Aufnahme."""
    area("Live-TV")
    d.find("Nordfunk 1 einschalten", 30)
    time.sleep(3)
    d.shot("t1 Jetzt")
    press("Programm")
    wait("Das Programm vom echten Server ist da", lambda: any(re.match(r"Nordfunk 1, \d\d:\d\d: ", text) for text in d.texts()), 20)
    d.shot("t2 Programm")
    press("Morgen")
    time.sleep(3)
    d.shot("t3 Morgen")
    if is_tv:
        reach("Programm von Nordfunk 1")
        d.key("DPAD_RIGHT", "DPAD_CENTER")
    else:
        d.tap(next(text for text in d.texts() if re.match(r"Kanal Blau, \d\d:\d\d: ", text)))
    d.find("Aufnehmen", 15)
    time.sleep(1)
    d.shot("t4 Sendung")
    press("Aufnehmen")
    wait("Der Server hat die Aufnahme vorgemerkt", lambda: len(ask("aufnahmen")["Geplant"]) == 1, 10)
    d.shot("t5 Vorgemerkt")
    d.key("BACK")
    press("Jetzt")
    if is_tv:
        press("Nordfunk 1 einschalten")
    else:
        d.tap("Nordfunk 1 einschalten")
    wait("Der Sender läuft", lambda: stand()["Titel"] == "Nordfunk 1", 60)
    time.sleep(6)
    d.shot("t6 Sender")
    if is_tv:
        d.key("DPAD_DOWN")
        wait("Runter schaltet zum nächsten Sender", lambda: stand()["Titel"] == "Kanal Blau", 40)
        time.sleep(2)
        d.shot("t7 Umgeschaltet")
        d.key("DPAD_UP")
    else:
        ask("fern/befehl", name="ChannelUp")
        wait("CH+ schaltet zum nächsten Sender", lambda: stand()["Titel"] == "Kanal Blau", 40)
        time.sleep(2)
        ask("fern/befehl", name="ChannelDown")
    wait("Und zurück", lambda: stand()["Titel"] == "Nordfunk 1", 40)
    time.sleep(4)
    close()
    # Zurück in der Liste steht die geplante Aufnahme bei den Aufnahmen.
    press("Aufnahmen")
    d.find("Geplant", 15)
    d.shot("t8 Aufnahmen")
    press("Streichen")
    wait("Gestrichen ist sie auch beim Server weg", lambda: not ask("aufnahmen")["Geplant"], 10)


d.check("Anmelden", login, is_needed=True)
d.check("Steuern lassen", controlled)
if is_tv:
    d.check("Pfeile vom Handy", keys)
else:
    d.check("Fernseher steuern", steering)
if is_tv:
    d.check("Anmeldung vom Handy übernehmen", handover)
d.check("Watch Party eröffnen", host)
d.check("Watch Party beitreten", join)
d.check("Live-TV und Aufnahmen", television)
d.finish()
