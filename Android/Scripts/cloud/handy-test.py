"""Geht die App im Handy-Emulator einmal durch. Erwartet den Beispielserver auf Port 8097 mit Testfilmen."""
import json
import re
import sys
import time
import urllib.error
import urllib.request

from geraet import PACKAGE, Device, adb, shell

d = Device(sys.argv[1])
# Dazu Seerr, Radarr und Sonarr, alle nachgespielt.
for port in (8097, 5055, 7878, 8989, 8790, 8094):
    adb("reverse", f"tcp:{port}", f"tcp:{port}")
shell(f"pm grant {PACKAGE} android.permission.POST_NOTIFICATIONS", check=False)
width, height = d.size()


def server(path):
    return json.load(urllib.request.urlopen(f"http://127.0.0.1:8097/{path}"))


def reports():
    return server("berichte")


def wait(what, check, seconds=30):
    """Wartet, bis etwas eintritt, und gibt das Ergebnis zurück."""
    end = time.time() + seconds
    while not (found := check()):
        assert time.time() < end, f"Nach {seconds} Sekunden immer noch nicht: {what}"
        time.sleep(0.7)
    return found


def playing(item, method=None):
    """Meldungen an den Server, dass ein Titel läuft."""
    return [entry for entry in reports() if entry.get("ItemId") == item and entry["Pfad"] == "Sessions/Playing" and method in (None, entry["PlayMethod"])]


def up(times=1):
    for _ in range(times):
        d.swipe(width // 2, height * 3 // 4, width // 2, height // 4)


def login():
    d.start()
    d.find("Verbinden", 60)
    d.shot("01 Anmeldung")
    d.type(0, "127.0.0.1:8097")
    d.key("ENTER")
    d.find("Benutzername", 30)
    d.find("482913", 20)
    d.type(0, "Demo")
    # Das zweite Feld liegt unter der Tastatur, die Eingabetaste springt hinein.
    d.key("ENTER")
    try:
        d.write("test")
        d.shot("02 Passwort")
        d.key("ENTER")
    except AssertionError:
        # Nach einer halben Minute bestätigt der Beispielserver Quick Connect von selbst. Auf einem trägen Rechner ist das schneller als das Tippen.
        d.find("Mediathek", 5)
    d.find("Mediathek", 40)


def home():
    d.find("Weiter geht's!", 40)
    time.sleep(3)
    d.shot("03 Start")
    up()
    d.shot("04 Start unten")


def library():
    d.tap("Mediathek")
    d.find("Frisch: Filme", 30)
    time.sleep(2)
    d.shot("05 Filme")
    up(2)
    d.find("Alle Filme")
    d.tap("Anime")
    d.find("Klingen im Nebel")
    # Die Kategorien liegen in einer Reihe, „Ordner“ ganz rechts.
    row = d.find("Anime")["y"]
    d.swipe(int(width * 0.8), row, int(width * 0.1), row)
    d.tap("Ordner")
    d.find("Familienabend")
    time.sleep(2)
    d.shot("06 Ordner")


def mark():
    """„Als gesehen markieren“ wirkt im Raster, ohne dass man die Seite neu lädt."""
    def hold(title):
        node = d.find(title, last=True)
        shell(f"input swipe {node['x']} {node['y']} {node['x']} {node['y']} 1100")
        time.sleep(1.5)

    d.tap("Mediathek")
    row = d.find("Anime")["y"]
    # Ganz zurück, sonst trifft „Filme“ den gleichnamigen Ordner darunter.
    for _ in range(3):
        d.swipe(int(width * 0.2), row, int(width * 0.9), row)
    d.tap("Filme")
    d.find("Frisch: Filme", 20)
    up(2)
    d.find("Alle Filme")
    up()
    title = next(text for text in d.texts() if text.endswith(tuple(f" {number}, {year}" for number in range(1, 9) for year in range(1980, 2026))))
    hold(title)
    d.tap("Als gesehen markieren")
    time.sleep(3)
    d.shot("06 Gesehen")
    hold(title)
    d.find("Als ungesehen markieren", 10)
    d.key("BACK")


def live():
    d.tap("Mediathek")
    d.tap("Live-TV")
    d.find("1 · Nordfunk 1")
    d.shot("07 Live-TV")


def guide():
    """Programmübersicht: jetzt und danach, Zeitachse, Suche und Lieblingssender."""
    d.tap("Mediathek")
    d.tap("Live-TV")
    d.find("Nordfunk 1 einschalten", 20)
    wait("Programm zu den Sendern", lambda: any(re.match(r"\d\d:\d\d  \S", text) for text in d.texts()), 20)
    d.shot("40 Jetzt und danach")
    d.tap("Programm")
    wait("Sendungen mit Uhrzeit", lambda: any(re.match(r"Nordfunk 1, \d\d:\d\d: ", text) for text in d.texts()), 20)
    d.shot("41 Programmübersicht")
    d.tap("20:15")
    time.sleep(2)
    d.shot("42 Abend")
    d.tap("Später")
    # Weit vorausschauen: Für jeden Tag, den der Server kennt, gibt es einen Knopf.
    d.tap("Morgen")
    wait("Sendungen von morgen", lambda: any(re.match(r"Nordfunk 1, \d\d:\d\d: ", text) for text in d.texts()), 20)
    d.shot("42 Morgen")
    d.tap("Jetzt läuft")
    d.type(0, "550")
    d.find("Programm von Sender 550", 20)
    d.shot("43 Suche")
    d.key("BACK")
    d.tap("Leeren")
    d.tap("Lieblingssender")
    d.find("Programm von Doku Plus", 15)
    assert "Programm von Kanal Blau" not in d.texts(), "Der Filter zeigt auch andere Sender."
    d.tap("Lieblingssender")
    d.tap("Jetzt")


def channel():
    """Sender einschalten, wegschalten, bevor ein Bild da ist, und die Notwege."""
    d.tap("Nordfunk 1 einschalten", 20)
    wait("Der Sender läuft", lambda: playing("c0"))
    d.moves()
    shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
    time.sleep(1)
    d.shot("44 Sender")
    d.key("BACK")
    wait("Der Anschluss ist wieder frei", lambda: not server("sender-offen"), 10)
    # Der fünfte Sender steht auf dem Handy erst nach etwas Scrollen da. Vorher muss sich das Bild fertig gedreht haben.
    d.find("Kanal Blau einschalten", 20)
    time.sleep(2)
    d.swipe(width // 2, height * 3 // 4, width // 2, height // 2)
    d.tap("Kinderwelle einschalten", 20)
    wait("Der stumme Sender ist offen", lambda: "c4" in server("sender-offen"), 10)
    d.key("BACK")
    wait("Auch der stumme Sender ist wieder frei", lambda: not server("sender-offen"), 10)
    # Der Player dreht das Handy. Früher stand die Liste danach wieder ganz oben.
    d.find("Kinderwelle einschalten", 15)
    time.sleep(4)
    assert "Kinderwelle einschalten" in d.texts(), "Nach dem Player steht die Liste nicht mehr an derselben Stelle."
    d.tap("Kinderwelle einschalten", 20)
    wait("Der Server wandelt den stummen Sender um", lambda: playing("c4", "Transcode"), 60)
    assert server("anfragen")[-1]["Umwandeln"] == "ts", "Bestellt war das falsche Format."
    assert len(server("sender-offen")) == 1, "Es ist mehr als ein Anschluss belegt."
    d.key("BACK")
    wait("Der Anschluss ist wieder frei", lambda: not server("sender-offen"), 10)
    d.tap("Sport Direkt einschalten", 20)
    d.find("Der Server konnte den Sender nicht öffnen", 20)
    d.shot("45 Kein Sender")
    d.key("BACK")


def quality():
    d.tap("Suche", last=True)
    d.type(0, "uhrwerk")
    time.sleep(3)
    d.key("BACK")
    d.tap("Das Uhrwerk")
    d.tap("Qualität beim Schauen", 20)
    d.shot("46 Qualität")
    d.tap("720p")
    d.tap("Abspielen")
    wait("Der Server wandelt den Film um", lambda: playing("m7", "Transcode"))
    wanted = [entry for entry in server("anfragen") if entry["Id"] == "m7"][-1]
    assert wanted["Bitrate"] == 5_000_000 and not wanted["Direkt"], f"Bestellt war {wanted}."
    d.watch()
    d.key("BACK")
    d.tap("Qualität beim Schauen", 20)
    d.tap("Original")
    d.key("BACK")


def resume():
    """Weiterschauen, wo Trakt aufgehört hat, und danach das Lied dazu."""
    d.tap("Start")
    d.tap("Einstellungen")
    d.find("Aussehen")
    for _ in range(8):
        if "Tracker" in d.texts():
            break
        up()
    d.tap("Tracker")
    d.tap("Trakt")
    d.tap("Bei Trakt anmelden")
    time.sleep(6)
    d.start()
    d.find("Angemeldet", 30)
    d.tap("Weiterschauen, wo Trakt aufgehört hat")
    d.shot("47 Tracker")
    d.key("BACK", "BACK", "BACK")
    d.tap("Start")
    d.find("Weiterschauen mit Trakt", 30)
    time.sleep(2)
    d.shot("48 Weiterschauen")
    d.tap("Neonregen")
    d.find("Weiter ab 0:25", 20)
    d.shot("49 Weiter ab")
    d.tap("Weiter ab 0:25")
    first = wait("Der Film läuft", lambda: playing("m4"))[0]
    assert first["PositionTicks"] >= 240_000_000, f"Der Film begann bei {first['PositionTicks'] / 1e7} Sekunden."
    d.watch()


def song():
    d.key("MEDIA_PAUSE")
    d.tap("Welches Lied läuft?", 20)
    d.find("Salz auf der Haut", 30)
    d.find("Die Leuchttürme", 5)
    d.shot("50 Lied")
    d.tap("Lied schließen")
    d.key("BACK")


def details():
    d.tap("Start")
    d.tap("Nordlicht")
    d.find("Weiter ab")
    time.sleep(2)
    d.shot("08 Film")
    up()
    d.shot("09 Film unten")
    d.key("BACK")


def series():
    d.tap("Suche", last=True)
    d.find("Stöbern", 30)
    time.sleep(1)
    d.shot("10 Suche")
    d.type(0, "hafen")
    d.find("Hafenviertel", 20)
    time.sleep(2)
    d.shot("11 Vorschläge")
    d.key("BACK")
    d.tap("Hafenviertel")
    d.find("Staffel 1", 20)
    up()
    d.find("4. Ebbe")
    d.shot("12 Serie")


def lists():
    """Herz auf der Filmseite, eigener Bereich für Favoriten, Playlists und Filter in der Mediathek."""
    def bar(name):
        row = d.find("Anime")["y"]
        d.swipe(int(width * 0.9), row, int(width * 0.05), row)
        d.tap(name)

    d.tap("Mediathek")
    d.tap("Filme")
    d.tap("Nordlicht")
    d.tap("Zu den Favoriten")
    d.find("Aus den Favoriten nehmen", 10)
    d.shot("50 Herz")
    d.key("BACK")
    bar("Favoriten")
    d.find("Filmabend am Freitag", 20)
    d.find("Nordlicht")
    time.sleep(1)
    d.shot("51 Favoriten")
    d.tap("Filmabend am Freitag")
    d.find("Alle abspielen", 15)
    d.shot("52 Playlist")
    d.key("BACK")
    d.tap("Ordner")
    d.tap("Beliebte Filme")
    d.tap("Nach Stand filtern: Gesehen?")
    time.sleep(1)
    d.shot("53 Filter offen")
    d.tap("Ungesehen", last=True)
    d.find("Zurücksetzen", 15)
    time.sleep(1)
    d.shot("54 Ungesehen")
    assert not any(text.startswith("Salzwind") for text in d.texts()), "Gesehenes steht noch in der Liste."
    d.key("BACK")


def finding():
    """„naruto 5“ findet die durchgezählte Folge. Sie hat selbst keine Datei, die App nimmt die des zweiten Eintrags."""
    d.tap("Suche", last=True)
    d.type(0, "naruto 5")
    d.find("Folge 5", 20)
    time.sleep(1)
    d.shot("55 Folge gefunden")
    d.key("BACK")
    d.tap("Folge 5")
    d.tap("Abspielen")
    wait("Die Datei des zweiten Eintrags", lambda: any(entry.get("ItemId") == "nb5" for entry in reports()), 25)
    d.key("BACK")


def characters():
    """Im Anime stehen neben den Folgen die Figuren mit Bild, Namen und Kräften."""
    d.tap("Suche", last=True)
    d.type(0, "klingen")
    time.sleep(3)
    d.key("BACK")
    d.tap("Klingen im Nebel")
    d.find("Folgen", 20)
    d.tap("Charaktere")
    d.find("Charaktere ·", 20)
    wait("Deutsche Texte", lambda: any("Hauptfigur · Kräfte" in text for text in d.texts()), 15)
    time.sleep(2)
    d.shot("35 Charaktere")
    up()
    d.shot("36 Charaktere unten")
    d.swipe(width // 2, height // 4, width // 2, height * 3 // 4)
    first = next(node for node in d.nodes() if node["text"] == "Hauptfigur · Kräfte")
    shell(f"input tap {first['x']} {first['y']}")
    d.find("Über die Figur", 15)
    time.sleep(1)
    d.shot("37 Figur groß")
    d.find("Akane Mori", 5) if "Akane Mori" in d.texts() else up()
    d.shot("37 Figur unten")
    assert not any("princess" in text or "Prinzessin" in text for text in d.texts()), "Der Spoiler steht offen da."
    d.tap("Spoiler zeigen")
    wait("Ein Tipp zeigt den Spoiler", lambda: any("princess" in text or "Prinzessin" in text for text in d.texts()), 10)
    d.key("BACK", "BACK")
    # Ein echter Anime mit den Bildern und Texten von AniList. Nur fürs Auge, die fremden Dienste dürfen gerade ausfallen.
    try:
        d.type(0, "frieren")
        time.sleep(3)
        d.key("BACK")
        d.tap("Frieren: Nach dem Ende der Reise")
        d.tap("Charaktere", 20)
        time.sleep(10)
        up()
        d.shot("37 Echter Anime")
        d.tap("Frieren", 5)
        time.sleep(3)
        d.shot("37 Echte Figur")
        d.key("BACK", "BACK")
    except AssertionError as error:
        print("    Hinweis:", str(error)[:200], flush=True)


def dark():
    """Dark und Ultra Dark: Der Grund ist im zweiten wirklich schwarz."""
    d.tap("Start")
    d.tap("Einstellungen")
    d.tap("Aussehen")
    for name, picture in (("Dark", "38 Dark"), ("Ultra Dark", "39 Ultra Dark")):
        d.tap(name)
        time.sleep(1)
        d.key("BACK")
        d.tap("Start") if "Start" in d.texts() else None
        time.sleep(2)
        d.shot(picture)
        d.tap("Einstellungen")
        d.tap("Aussehen")
    # Die Reihe steht beim gewählten Stil. Cartoon ist der erste, also ganz nach links.
    row = d.find("Ultra Dark")["y"]
    d.swipe(int(width * 0.3), row, int(width * 0.9), row)
    d.tap("Cartoon")
    d.key("BACK")


def play(title, name):
    """Spielt einen Titel und prüft, dass die Zeit wirklich läuft."""
    def run():
        d.tap("Suche", last=True)
        d.type(0, title.split()[0].lower())
        time.sleep(3)
        d.key("BACK")
        d.tap(title)
        d.tap("Abspielen", 20)
        d.watch()
        d.shot(name)
        assert d.has_sound(), "Kein Ton."
    return run


def versions():
    """Zwei Fassungen desselben Films mit DTS und TrueHD, ausgewählt über „Quelle wählen“."""
    d.tap("Start")
    d.tap("Nordlicht")
    problems = []
    for wanted, name in (("Für unterwegs", "DTS"), ("4K Fassung", "TrueHD")):
        d.tap("Von vorn", 20)
        d.find("Quelle wählen", 20)
        if name == "DTS":
            d.shot("17 Quelle wählen")
            # Die vierte Quelle steht unter dem Rand.
            d.swipe(width // 2, height * 7 // 10, width // 2, height * 45 // 100)
        d.tap(wanted)
        try:
            d.watch()
            assert d.has_sound(), "Kein Ton."
        except AssertionError as error:
            problems.append(f"{name}: {error}")
        # Ein Druck in die Mitte zeigt die Bedienung und damit, welches Format läuft.
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
        d.shot(f"17 {name}")
        d.key("BACK")
        time.sleep(3)
    d.key("BACK")
    assert not problems, "; ".join(problems)


def controls():
    """Spulen über die Zeitleiste, Untertitel einschalten, Ende melden."""
    # Angehalten bleibt die Bedienung stehen und lässt sich auslesen.
    d.key("MEDIA_PAUSE")
    left, top, right, bottom = d.find("Zeitleiste")["bounds"]
    d.shot("14 Bedienung")
    shell(f"input tap {left + (right - left) * 6 // 10} {(top + bottom) // 2}")
    time.sleep(3)
    now = d.player()[1]
    assert 48 < now < 60, f"Nach dem Tippen auf die Zeitleiste steht der Film bei {now}."
    d.tap("Untertitel")
    d.shot("15 Untertitel wählen")
    d.tap("Deutsch")
    d.key("MEDIA_PLAY")
    time.sleep(6)
    d.shot("16 Untertitel")
    before = d.player()[1]
    d.key("MEDIA_FAST_FORWARD")
    time.sleep(2)
    after = d.player()[1]
    assert after > before + 9, f"Kein Sprung nach vorn: {before} → {after}"
    d.key("BACK")
    d.find("Salzwind", 20)
    assert any(entry["Pfad"].endswith("Stopped") for entry in reports()), "Der Server hat kein Ende gemeldet bekommen."


def settings():
    d.tap("Start")
    d.tap("Einstellungen")
    d.find("Aussehen")
    d.shot("18 Einstellungen")
    d.tap("Deine Figur")
    d.find("Überrasch mich!")
    time.sleep(1)
    d.shot("19 Figur")
    d.tap("Überrasch mich!")
    time.sleep(0.6)
    d.shot("20 Figur überrascht")
    up()
    d.shot("21 Figur Auswahl")
    d.key("BACK")


def styles():
    d.tap("Aussehen")
    d.find("Abspielen")
    d.shot("22 Aussehen")
    # Vorn stehen Cartoon, Dark und Ultra Dark, die übrigen Stile liegen rechts daneben.
    row = d.find("Dark")["y"]
    d.swipe(int(width * 0.8), row, int(width * 0.3), row)
    d.tap("Anime")
    time.sleep(1.5)
    d.shot("23 Stil Anime")
    d.key("BACK")
    d.tap("Start")
    time.sleep(2)
    d.shot("24 Start im Stil Anime")


def trackers():
    d.tap("Einstellungen")
    d.find("Aussehen")
    for _ in range(8):
        if "Tracker" in d.texts():
            break
        up()
    d.tap("Tracker")
    d.find("Trakt")
    d.shot("25 Tracker")
    d.tap("Omniphile")
    d.find("1. Bei Trakt anmelden")
    d.shot("25 Omniphile")
    d.key("BACK", "BACK")


def discover():
    """„Erkunden“ mit den nachgespielten Trackern: Dienste wechseln, anmelden, Merkliste, Bewertung, Suche, Weg zum eigenen Server."""
    def lists():
        return json.load(urllib.request.urlopen("http://127.0.0.1:8097/merkliste"))

    d.tap("Erkunden")
    d.find("Angesagte Filme", 30)
    time.sleep(2)
    d.shot("30 Erkunden")
    # Aus den Einstellungen geht es dorthin zurück, wo man war.
    d.tap("Einstellungen")
    d.find("Aussehen", 10)
    d.key("BACK")
    d.find("Angesagte Filme", 10)
    for service, wanted in (("Simkl", "Simkl Trending: Filme"), ("WeTrakr", "Angesagte Filme"), ("AniList", "Gerade angesagt")):
        d.tap(service)
        d.find(wanted, 20)
        time.sleep(1.5)
        d.shot(f"31 Erkunden {service}")
    d.tap("Trakt")
    d.tap("Bei Trakt anmelden")
    d.tap("Bei Trakt anmelden")
    time.sleep(6)
    # Die Anmeldeseite hat sich im Browser geöffnet. Zurück in die App, dort ist die Bestätigung schon da.
    d.start()
    d.find("Angemeldet", 30)
    d.key("BACK")
    d.find("Merkliste", 30)
    row = d.find("Simkl")["y"]
    d.swipe(int(width * 0.8), row, int(width * 0.1), row)
    d.tap("Trakt-Bibliothek", 10)
    d.find("Deine Filme", 30)
    time.sleep(2)
    d.shot("32 Trakt-Bibliothek")
    d.key("BACK")
    d.find("Merkliste", 15)
    # Die nächste Folge kommt fünf Stunden später, am Abend also erst morgen.
    wait("Kalender mit der nächsten Folge", lambda: any(re.search(r"(Heute|Morgen), \d\d:\d\d", text) for text in d.texts()), 20)
    time.sleep(1)
    d.shot("32 Erkunden angemeldet")
    d.tap("Orbit Neun")
    d.find("Von der Merkliste nehmen", 20)
    time.sleep(1.5)
    d.shot("33 Titel")
    d.tap("Von der Merkliste nehmen")
    d.find("Von der Merkliste genommen.", 20)
    assert "('show', 2)" not in lists()["Listen"]["trakt"], "Der Titel steht noch auf der Merkliste."
    d.tap("Auf die Merkliste")
    d.find("Steht jetzt auf deiner Merkliste.", 20)
    d.tap("Bewerten")
    d.tap("Mit 8 bewerten")
    d.find("Mit 8 von 10 bewertet.", 20)
    assert lists()["Bewertungen"][-1]["trakt"]["shows"][0]["rating"] == 8, "Die Bewertung fehlt."
    d.key("BACK")
    d.type(0, "nordlicht")
    d.key("ENTER")
    d.find("„nordlicht“ bei Trakt", 20)
    d.tap("Nordlicht, 2025, auf deinem Server", 20)
    d.tap("Auf deinem Server öffnen", 20)
    d.find("Weiter ab", 20)
    d.key("BACK", "BACK", "BACK")
    d.tap("Alle anzeigen: Angesagte Filme", 20) if any(text.startswith("Alle anzeigen: Angesagte Filme") for text in d.texts()) else None
    time.sleep(2)
    d.shot("34 Alle")


def downloads():
    d.tap("Mediathek")
    d.tap("Salzwind")
    d.tap("Herunterladen", 20)
    d.tap("Downloads")
    d.find("Salzwind")
    end = time.time() + 40
    while time.time() < end and not any("MB" in text and "von" not in text and "belegt" not in text for text in d.texts()):
        time.sleep(1)
    d.shot("26 Downloads")
    d.tap("Salzwind")
    time.sleep(8)
    playing = d.player()
    d.shot("27 Offline")
    assert playing[0], "Die geladene Datei läuft nicht."


def wishes_of(port):
    return json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/anfragen"))


def panel(name=None):
    """Öffnet im angehaltenen Player das Fenster an der Seite. Läuft der Film, liest Android die Seite nicht zuverlässig aus."""
    if d.player()[0]:
        d.key("MEDIA_PAUSE")
    if not any(text in ("Folgen, Kapitel und Info", "Kapitel, Info und Quelle") for text in d.texts()):
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
    d.tap(next((text for text in d.texts() if text in ("Folgen, Kapitel und Info", "Kapitel, Info und Quelle")), "Folgen, Kapitel und Info"))
    d.find("Info", 10)
    if name:
        tab(name)


def tab(name):
    """Wechselt den Reiter. Nicht alle passen nebeneinander, die letzten muss man heranwischen."""
    texts = d.texts()
    if name not in texts:
        node = next(node for node in d.nodes() if node["text"] in ("Kapitel", "Info", "Charaktere"))
        d.swipe(node["x"] + 200, node["y"], node["x"] - 350, node["y"])
    d.tap(name)


def jumped(low, high):
    now = wait(f"Sprung auf {low} bis {high} Sekunden", lambda: low <= d.player()[1] <= high and d.player()[1], 12)
    print(f"    steht bei {now:.1f} s", flush=True)


def panel_film():
    """Kapitel vom Server, Info, Rollen und andere Quelle."""
    d.tap("Start")
    d.tap("Nordlicht")
    d.tap("Von vorn", 20)
    d.tap("4K Fassung", 20)
    d.watch()
    panel()
    texts = d.texts()
    assert "Folgen" not in texts, "Ein Film hat keine Folgen."
    assert {"Vorspann", "Das Signal", "Kapitel 3"} <= set(texts), f"Kapitel fehlen: {texts}"
    d.shot("60 Kapitel")
    d.tap("Das Signal")
    jumped(19, 27)
    tab("Info")
    d.find("FSK-12", 10)
    d.shot("61 Info")
    tab("Charaktere")
    d.find("Signe", 15)
    d.shot("62 Rollen")
    tab("Quelle")
    d.find("4K kompakt", 10)
    d.shot("63 Quelle")
    # Zwei Quellen passen aufs Handy, die anderen liegen darunter.
    node = d.find("4K kompakt")
    d.swipe(node["x"], node["y"], node["x"], node["y"] - 500)
    d.tap("Full HD")
    wait("Die andere Quelle läuft an derselben Stelle weiter", lambda: any(entry.get("MediaSourceId") == "c" and entry["PositionTicks"] >= 190_000_000 for entry in playing("m1")), 25)
    time.sleep(2)
    d.key("BACK")
    d.shot("64 Zeitleiste mit Kapiteln")
    d.key("BACK")


def panel_series():
    """Folgen und Staffeln im Player, Kapitel aus der Datei."""
    d.tap("Suche", last=True)
    d.type(0, "hafen")
    d.find("Hafenviertel", 20)
    time.sleep(2)
    d.key("BACK")
    d.tap("Hafenviertel")
    d.find("Staffel 1", 20)
    up()
    d.tap("1. Flut abspielen", 20)
    d.watch()
    panel()
    d.find("1. Flut", 15)
    assert {"2. Strandgut", "Staffel 1", "Staffel 2"} <= set(d.texts()), f"Folgen fehlen: {d.texts()}"
    d.shot("65 Folgen")
    d.tap("Staffel 2")
    d.find("2. Trockendock", 15)
    d.shot("66 Staffel 2")
    d.tap("2. Trockendock")
    wait("Die gewählte Folge läuft", lambda: playing("y2"), 25)
    d.watch()
    panel("Kapitel")
    d.find("Abspann", 15)
    assert "Kapitel 2" in d.texts(), f"Aus „Chapter 02“ wird nicht „Kapitel 2“: {d.texts()}"
    d.shot("67 Kapitel aus der Datei")
    d.tap("Abspann")
    jumped(74, 90)
    d.key("BACK", "BACK")


def menu(entry):
    """Schiebt ein Menü im Player hoch, bis der Eintrag da ist, und wählt ihn. Der Player liegt quer."""
    long, short = max(width, height), min(width, height)
    for _ in range(16):
        if entry in d.texts():
            break
        d.swipe(long // 2, short * 7 // 10, long // 2, short * 4 // 10, 900)
    d.tap(entry)


def big_buffer():
    """Ein Film mit 60 MBit/s passt nicht in den Arbeitsspeicher. Mit großem Puffer liegt der Rest auf dem Gerät, und der Player spielt von dort weiter."""
    def open_menu():
        d.key("MEDIA_PAUSE")
        if "Mehr" not in d.texts():
            shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
            time.sleep(1)
        d.tap("Mehr")
    def stored():
        found = re.match(r"(\d+)", shell(f"du -sk /data/data/{PACKAGE}/cache/voraus", check=False).strip())
        return int(found[1]) // 1024 if found else 0
    # Nur so lässt sich in den Ordner der App sehen. Danach sind die Wege zum Beispielserver neu anzulegen.
    adb("root", check=False)
    time.sleep(5)
    adb("wait-for-device")
    for port in (8097, 5055, 7878, 8989):
        adb("reverse", f"tcp:{port}", f"tcp:{port}", check=False)
    # Davor lief noch ein geladener Film.
    for _ in range(4):
        if "Suche" in d.texts():
            break
        d.key("BACK")
        time.sleep(2)
    d.tap("Suche", last=True)
    time.sleep(1)
    if "Abspielen" in d.texts():
        d.key("BACK")
        time.sleep(1)
    d.type(0, "stille")
    d.find("Stille Wasser", 20)
    time.sleep(2)
    d.key("BACK")
    d.tap("Stille Wasser")
    d.tap("Abspielen", 20)
    d.watch()
    open_menu()
    menu("Groß, etwa 3 Minuten")
    time.sleep(1)
    d.key("BACK")
    time.sleep(2)
    if "Abspielen" not in d.texts():
        d.key("BACK")
    d.tap("Abspielen" if "Abspielen" in d.texts() else "Von vorn", 20)
    def told():
        """Was die App dem Server alle zehn Sekunden meldet: (Zeit, Stelle). Die Stelle bei Android hinkt hier hinterher."""
        found = [entry for entry in reports() if entry.get("MediaSourceId") == "gross" and entry["Zeit"] > begin and not entry["Pfad"].endswith("Stopped")]
        return [(entry["Zeit"], (entry.get("PositionTicks") or 0) / 1e7) for entry in found]
    begin = time.time()
    # Auch während des Vorausladens muss der Film in normalem Tempo laufen.
    wait("Der Film läuft eine halbe Minute", lambda: len(told()) > 3 and told()[-1][1] > 20, 60)
    (early, a), (late, b) = [entry for entry in told() if entry[1] > 1][0], told()[-1]
    speed = (b - a) / (late - early)
    print(f"Tempo beim Vorausladen: {speed:.2f}", told(), flush=True)
    sizes = []
    def finished():
        sizes.append(stored())
        return len(sizes) > 2 and sizes[-1] > 120 and sizes[-1] - sizes[-3] < 4
    d.key("MEDIA_PAUSE")
    wait("Der Rest des Films liegt auf dem Gerät", finished, 90)
    print("Auf dem Gerät:", sizes, "MB", flush=True)
    # Ab jetzt liefert der Server den Film nicht mehr. Weiter als der Arbeitsspeicher reicht, kommt er nur noch vom Gerät.
    server("film-weg")
    d.key("MEDIA_PLAY")
    wait("Der Film läuft vom Gerät weiter", lambda: told()[-1][1] > 72, 90)
    print("Zuletzt bei Sekunde", round(told()[-1][1]), flush=True)
    d.shot("20 Großer Puffer")
    d.key("BACK", "BACK")
    wait("Danach ist der Platz wieder frei", lambda: stored() < 30, 20)
    assert speed > 0.85, f"Beim Vorausladen läuft der Film nur mit Tempo {speed:.2f}."


def disc():
    """Eine Datei direkt von einer Blu-ray (m2ts) kann Android nicht selbst lesen. Dann wandelt der Server sie um, und der Film läuft trotzdem."""
    d.tap("Suche", last=True)
    time.sleep(1)
    # Der Bereich merkt sich seine letzte Seite.
    if "Abspielen" in d.texts():
        d.key("BACK")
        time.sleep(1)
    d.type(0, "kometen")
    d.find("Kometenjahr", 20)
    time.sleep(2)
    d.key("BACK")
    d.tap("Kometenjahr")
    d.tap("Abspielen", 20)
    d.watch(60)
    d.key("BACK")
    time.sleep(3)
    d.key("BACK")


def sharpening():
    """Hochrechnen mit Lanczos. Der Emulator hat keinen Grafikchip, dort darf es sich wieder ausschalten, aber der Film muss laufen."""
    d.tap("Start")
    d.tap("Nordlicht")
    d.tap("Von vorn", 20)
    d.tap("Full HD", 20)
    d.watch()
    d.key("MEDIA_PAUSE")
    if "Mehr" not in d.texts():
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
    d.tap("Mehr")
    menu("Schärfer (Lanczos)")
    time.sleep(6)
    d.key("MEDIA_PLAY")
    d.watch(60)
    d.shot("19 Schärfer")
    d.key("MEDIA_PAUSE")
    if "Mehr" not in d.texts():
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
    d.tap("Mehr")
    menu("Vom Gerät")
    time.sleep(3)
    d.key("BACK")
    time.sleep(3)
    d.key("BACK")


def skipping():
    """Intro überspringen, Anzeige über dem Film, Lautsprecher und Klang."""
    d.tap("Suche", last=True)
    d.type(0, "hafen")
    d.find("Hafenviertel", 20)
    time.sleep(2)
    d.key("BACK")
    d.tap("Hafenviertel")
    d.find("Staffel 1", 20)
    up()
    d.tap("2. Strandgut abspielen", 20)
    d.watch()
    wait("Das Intro läuft", lambda: 11 < d.player()[1] < 36, 25)
    d.key("MEDIA_PAUSE")
    d.find("Intro überspringen", 10)
    d.shot("80 Intro überspringen")
    d.tap("Intro überspringen")
    jumped(39, 50)
    assert "Intro überspringen" not in d.texts(), "Nach dem Überspringen steht der Knopf immer noch da."
    d.tap("Anzeige: Aus")
    wait("Datenrate in der Anzeige", lambda: any("MBit/s" in text for text in d.texts()), 10)
    d.shot("81 Kleine Anzeige")
    d.tap("Anzeige: Klein")
    assert {"Bild", "Ton", "Datei"} <= set(d.texts()), f"In der Anzeige fehlt etwas: {d.texts()}"
    d.shot("82 Ausführliche Anzeige")
    box, button = d.find("Bild")["bounds"], d.find("10 Sekunden vor")["bounds"]
    assert box[0] >= button[2], f"Die Anzeige verdeckt die Knöpfe in der Mitte: {box} und {button}"
    d.tap("Tonspur")
    d.find("Lautsprecher", 10)
    d.shot("83 Lautsprecher")
    menu("Stereo 2.0")
    time.sleep(3)
    d.key("MEDIA_PLAY")
    d.watch()
    assert d.has_sound(), "Kein Ton in Stereo."
    d.key("MEDIA_PAUSE")
    wait("Aus 5.1 wird Stereo", lambda: any("Dolby Digital 5.1" in text and "Stereo" in text for text in d.texts()), 15)
    d.shot("84 Stereo")
    d.tap("Tonspur")
    menu("Nachtmodus: Lautes leiser, Leises lauter")
    time.sleep(3)
    d.key("MEDIA_PLAY")
    d.watch()
    assert d.has_sound(), "Kein Ton im Nachtmodus."
    wait("Der Abspann läuft", lambda: d.player()[1] > 71, 45)
    d.key("MEDIA_PAUSE")
    # Nach dem Abspann kommt nichts mehr. Dann geht es gleich mit der nächsten Folge weiter.
    d.tap("Nächste Folge", 10)
    wait("Die nächste Folge läuft", lambda: playing("x3"), 25)
    d.key("BACK", "BACK")


def channel_list():
    """Senderliste und Programm über dem laufenden Sender."""
    d.tap("Mediathek")
    d.tap("Live-TV")
    d.tap("Nordfunk 1 einschalten", 20)
    wait("Der Sender läuft", lambda: playing("c0"))
    d.key("MEDIA_PAUSE")
    if "Sender und Programm" not in d.texts():
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
    d.tap("Sender und Programm")
    d.find("Programm", 10)
    wait("Laufende Sendungen neben den Sendern", lambda: any(re.search(r" · bis \d\d:\d\d", text) for text in d.texts()), 20)
    d.shot("85 Senderliste im Player")
    d.tap("Programm")
    wait("Sendungen mit Uhrzeit", lambda: any(re.match(r"\d\d:\d\d  \S", text) for text in d.texts()), 20)
    d.shot("86 Programm im Player")
    d.tap("Sender")
    d.tap(next(text for text in d.texts() if text.startswith("2  ")))
    wait("Der andere Sender läuft", lambda: server("sender-offen") == ["c1"], 25)
    d.key("BACK", "BACK", "BACK")


def panel_anime():
    d.tap("Suche", last=True)
    d.type(0, "klingen")
    time.sleep(3)
    d.key("BACK")
    d.tap("Klingen im Nebel")
    d.find("Folgen", 20)
    up()
    d.tap("1. Nebelklinge abspielen", 20)
    # Beim Abspielen nennt der Server hier nur eine Quelle, auf der Seite der Folge stehen drei.
    d.find("Quelle wählen", 20)
    d.find("Nebel OmU", 10)
    d.shot("68 Quelle bei Anime")
    d.tap("Nebel UHD")
    wait("Die gewählte Quelle läuft", lambda: any(entry.get("MediaSourceId") == "z1b" for entry in playing("z1")), 25)
    d.watch()
    panel("Quelle")
    d.find("Nebel WEB", 10)
    assert "Nebel OmU" in d.texts() or "Nebel UHD" in d.texts(), f"Im Player fehlen Quellen: {d.texts()}"
    d.shot("68 Quellen im Player")
    d.key("BACK")
    # Der eigene Knopf führt bei Anime direkt zu den Figuren.
    if "Charaktere ansehen" not in d.texts():
        shell(f"input tap {max(width, height) // 3} {min(width, height) // 3}")
        time.sleep(1)
    d.shot("68 Knopf im Player")
    d.tap("Charaktere ansehen")
    d.find("Mika Sato", 20)
    time.sleep(3)
    d.shot("68 Figuren")
    d.tap("Mika Sato")
    d.find("16.614 Mitgliedern", 15)
    d.shot("69 Figur")
    d.tap("Alle Charaktere")
    d.find("Ren Kuroda", 10)
    d.key("BACK", "BACK")


def reveal(text):
    """Schiebt die Seite langsam hoch, bis eine Beschriftung gut zu sehen ist."""
    before = None
    for _ in range(8):
        node = next((node for node in d.nodes() if node["text"] == text), None)
        # Am Ende der Seite geht es nicht weiter hoch.
        if node and (node["y"] < height * 0.75 or node["y"] == before):
            return node
        before = node and node["y"]
        d.swipe(width // 2, height * 3 // 5, width // 2, height * 2 // 5, 1200)
    raise AssertionError(f"„{text}“ nicht gefunden. Zu sehen: {d.texts()}")


def fill(button, *texts):
    """Füllt die Felder gleich über einem Knopf. None lässt eines, wie es ist."""
    for index, text in enumerate(texts):
        if text is None:
            continue
        end = reveal(button)["y"]
        field = [node for node in d.nodes() if node["field"] and node["y"] < end][-len(texts):][index]
        shell(f"input tap {field['x']} {field['y']}")
        time.sleep(1.5)
        # „write“ löscht den alten Inhalt, sobald er nicht passt.
        d.write(text)
        d.key("BACK")


def connect_wishes():
    """Radarr und Sonarr mit Schlüssel, Seerr ganz ohne Passwort über Jellyfin."""
    d.tap("Erkunden")
    d.tap("Wünsche", 30)
    d.find("Wünsch dir was!", 10)
    d.shot("70 Noch nicht verbunden")
    d.tap("Jetzt verbinden")
    d.type(0, "127.0.0.1")
    d.key("BACK")
    d.shot("71 Verbinden")
    d.tap("Mit Jellyfin verbinden")
    d.find("Verbunden als Demo", 25)
    fill("Radarr verbinden", "127.0.0.1", "falsch")
    d.tap("Radarr verbinden", last=True)
    d.find("Der Schlüssel stimmt nicht", 15)
    fill("Radarr verbinden", None, "demo-key")
    d.tap("Radarr verbinden", last=True)
    d.find("Ordner", 20)
    d.shot("72 Verbunden")
    fill("Sonarr verbinden", "127.0.0.1:7878", "demo-key")
    d.tap("Sonarr verbinden", last=True)
    d.find("Unter dieser Adresse läuft Radarr", 15)
    fill("Sonarr verbinden", "127.0.0.1", None)
    d.tap("Sonarr verbinden", last=True)
    reveal("Ordner für Anime")
    d.shot("72 Sonarr verbunden")
    saved = shell(f"run-as {PACKAGE} grep -rlE 'demo-key|connect.sid' . 2>/dev/null", check=False).strip()
    assert not saved or "not debuggable" in saved or "run-as" in saved, f"Schlüssel oder Sitzung stehen lesbar in {saved}."
    d.key("BACK")


def wish():
    if "Lädt gerade" not in d.texts():
        d.tap("Erkunden")
        d.tap("Wünsche", 20)
    d.find("Lädt gerade", 20)
    wait("Fortschritt beim Laden", lambda: any(re.match(r"Die leise Maschine, 2026, Lädt · \d+ %", text) for text in d.texts()), 15)
    assert any(re.match(r"Das zweite Büro, 2025, Lädt · \d+ %", text) for text in d.texts()), f"Die Serie aus Sonarr fehlt: {d.texts()}"
    time.sleep(1.5)
    d.shot("73 Wünsche")
    d.type(0, "berg")
    d.key("ENTER")
    d.tap("Der gläserne Berg", 20)
    d.find("Wünschen", 15)
    time.sleep(1.5)
    d.shot("74 Titel")
    d.tap("Wünschen")
    d.find("Ist gewünscht.", 15)
    last = wishes_of(5055)[-1]
    assert last["mediaType"] == "movie" and last["mediaId"] == 1004, f"Bei Seerr kam an: {last}"
    assert "Wünschen" not in d.texts(), "Der Titel lässt sich zweimal wünschen."
    d.key("BACK", "BACK")
    d.type(0, "hafen")
    d.key("ENTER")
    d.tap("Hafenviertel", 20)
    d.tap("Staffel 3 · 8 Folgen", 20)
    d.tap("Staffel 3 wünschen")
    d.find("Ist gewünscht.", 15)
    d.shot("75 Staffel")
    last = wishes_of(5055)[-1]
    assert last["mediaId"] == 2001 and last["seasons"] == [3], f"Bei Seerr kam an: {last}"
    d.key("BACK", "BACK")
    d.type(0, "papier")
    d.key("ENTER")
    d.tap("Papierdrachen", 20)
    d.tap("Direkt zu Radarr", 20)
    d.find("Radarr sucht den Film jetzt.", 15)
    last = wishes_of(7878)[-1]
    assert last["tmdbId"] == 1006 and last["addOptions"]["searchForMovie"], f"Bei Radarr kam an: {last}"
    d.shot("76 Radarr")


def sonarr():
    """Eine Staffel an Seerr vorbei bestellen, danach ganz ohne Seerr."""
    d.key("BACK", "BACK")
    d.type(0, "sternwarte")
    d.key("ENTER")
    d.tap("Sternwarte 12", 20)
    d.tap("Staffel 2 · 8 Folgen", 20)
    d.shot("77 Serie")
    d.tap("Direkt zu Sonarr")
    d.find("Sonarr sucht die Serie jetzt.", 15)
    last = wishes_of(8989)[-1]
    assert last["tvdbId"] == 7006 and last["Staffeln"] == [2] and last["rootFolderPath"] == "/serien", f"Bei Sonarr kam an: {last}"
    d.shot("78 Sonarr")
    d.key("BACK", "BACK")
    d.tap("Verbindung einstellen", 20)
    time.sleep(3)
    d.swipe(width // 2, height * 3 // 10, width // 2, height * 8 // 10)
    d.find("Verbunden als Demo", 15)
    d.tap("Seerr trennen")
    d.find("Mit Jellyfin verbinden", 15)
    d.key("BACK")
    d.type(0, "nebel")
    d.key("ENTER")
    d.tap("Klingen im Nebel", 20)
    d.tap("Alle fehlenden Staffeln wünschen", 20)
    d.find("Ist gewünscht.", 15)
    last = wishes_of(8989)[-1]
    assert last["tvdbId"] == 7101 and last["Staffeln"] == [1, 2, 3] and last["rootFolderPath"] == "/anime" and last["seriesType"] == "anime", f"Bei Sonarr kam an: {last}"
    d.find("Staffel 1 · Wird gesucht", 15)
    d.shot("79 Anime ohne Seerr")


def bonus():
    """Trailer, Extras und eine Serie in zufälliger Reihenfolge."""
    d.tap("Suche", last=True)
    d.type(0, "hafen")
    d.find("Hafenviertel", 20)
    time.sleep(2)
    d.key("BACK")
    d.tap("Hafenviertel")
    d.find("Zufällig", 20)
    d.find("Trailer", 5)
    d.shot("90 Serie")
    d.tap("Zufällig")
    first = wait("Eine Folge läuft", lambda: [entry for entry in reports() if str(entry.get("ItemId", ""))[:1] in "xy" and entry.get("ItemId")])[-1]
    assert not first.get("PositionTicks"), f"Zufällig beginnt nicht vorn: {first}"
    d.watch()
    d.key("MEDIA_NEXT")
    wait("Die nächste aus der Mischung", lambda: reports()[-1].get("ItemId") not in (None, first["ItemId"]))


def preview():
    """Vorschaubild, während der Finger auf der Zeitleiste liegt."""
    d.watch()
    d.key("MEDIA_PAUSE")
    left, top, right, bottom = d.find("Zeitleiste")["bounds"]
    y = (top + bottom) // 2
    shell(f"input motionevent DOWN {left + (right - left) // 4} {y}")
    for step in range(5, 13):
        shell(f"input motionevent MOVE {left + (right - left) * step // 20} {y}")
    d.find("Vorschaubild", 15)
    wait("Das Vorschaubild", lambda: "Vorschaubild" in d.texts(), 10)
    d.shot("91 Vorschaubild")
    shell(f"input motionevent UP {left + (right - left) * 12 // 20} {y}")
    time.sleep(2)


def subtitles():
    """Untertitel verschieben und im Internet suchen."""
    d.key("MEDIA_PAUSE")
    d.tap("Untertitel")
    d.tap("Untertitel später", 10)
    d.tap("Untertitel später")
    d.find("+0,50 s", 5)
    menu("Deutsch suchen")
    d.find("Wähl einen aus", 15)
    d.shot("92 Untertitel suchen")
    d.key("BACK")


def sleeping():
    """Der Einschlaf-Timer hält am Ende der Folge an und fragt."""
    d.tap("Mehr")
    menu("Am Ende des Titels")
    left, top, right, bottom = d.find("Zeitleiste")["bounds"]
    d.key("MEDIA_PLAY")
    shell(f"input tap {left + (right - left) * 93 // 100} {(top + bottom) // 2}")
    d.find("Gute Nacht!", 40)
    d.shot("93 Gute Nacht")
    d.tap("Nächste Folge")
    d.watch()
    d.key("BACK")


def accounts():
    """Konto wechseln und mit einem Druck zurück."""
    d.key("BACK", "BACK")
    d.tap("Start")
    d.tap("Einstellungen")
    for _ in range(8):
        if "Konto wechseln oder hinzufügen" in d.texts():
            break
        up()
    d.tap("Konto wechseln oder hinzufügen")
    d.find("Gemerkte Konten", 15)
    d.shot("94 Konten")
    d.tap("Demo ·")
    d.find("Mediathek", 30)



# „Erweiterte Suche & Entdecken“, mit der Servererweiterung und nachgespielten Diensten dahinter

SWITCH, EPISODE = "Erweiterte Suche & Entdecken", "folge-1399-2-5"


def flip():
    d.tap("Start")
    d.tap("Einstellungen")
    d.find("Aussehen")
    up(3)
    reveal(SWITCH)
    d.tap(SWITCH)


def catalog_off():
    d.find("Weiter geht's!", 40)
    for _ in range(4):
        up()
        assert "Aktuell beliebt" not in d.texts(), "Der Katalog steht da, obwohl der Schalter aus ist."


def catalog_on():
    flip()
    d.find("Verbunden", 20)
    d.shot("70 Schalter")
    # Die Einstellung gilt auch nach einem Neustart.
    d.stop()
    d.start()
    d.find("Weiter geht's!", 40)
    up(4)
    reveal("Aktuell beliebt")
    time.sleep(1)
    d.shot("71 Neue Reihen")


def thrones():
    d.tap("Suche", last=True)
    d.type(0, "game of thrones s02e05")
    d.find("Weltweit gefunden", 20)
    d.key("BACK")
    d.shot("72 Weltweit gefunden")
    # Steht eine Folge schon in Jellyfin, gibt es darüber auch einen Treffer aus der Bibliothek.
    d.tap("Game of Thrones, 2011, entdecken")
    d.find("S2 E5 abspielen", 20)
    d.shot("73 Serie")


def catalog_play():
    """Der Film beginnt ohne zweiten Druck, läuft, springt und meldet seine Stelle."""
    thrones()
    d.tap("S2 E5 abspielen")
    d.shot("74 Quelle suchen")
    d.watch(60)
    d.shot("75 Läuft von selbst")
    before = d.player()[1]
    d.key("MEDIA_FAST_FORWARD")
    time.sleep(2)
    assert d.player()[1] > before + 9, "Kein Sprung nach vorn."
    d.key("BACK")
    wait("Ende der Folge beim Server", lambda: any(entry.get("ItemId") == EPISODE and entry["Pfad"].endswith("Stopped") and entry.get("PositionTicks", 0) > 0 for entry in reports()), 20)


def catalog_missing():
    """Folge 1 gibt es nirgends. Der Grund steht da, und alles andere bleibt bedienbar."""
    thrones()
    d.tap("Staffel 1")
    reveal("1. Folge 1")
    d.tap("1. Folge 1")
    d.find("Zurzeit gibt es keine passende deutsche Quelle", 40)
    d.shot("76 Keine Quelle")
    d.tap("Schließen")
    d.find("2. Folge 2", 10)


def update():
    """Es gibt nichts Neues. Danach hält sich die App für uralt, lädt die echte Datei von GitHub und übergibt sie an Android."""
    # GitHub lässt ohne Anmeldung nur 60 Fragen in der Stunde zu, und viele Testrechner teilen sich eine Adresse. Dann sagt diese Prüfung nichts über die App.
    def left():
        """Wie viele Fragen GitHub diesem Rechner noch erlaubt. Diese hier zählt nicht mit."""
        return json.load(urllib.request.urlopen("https://api.github.com/rate_limit", timeout=20))["resources"]["core"]["remaining"]
    print("    GitHub erlaubt noch", left(), flush=True)
    if left() < 6:
        return print("    NICHT GEPRÜFT: GitHub lehnt diesen Testrechner gerade ab", flush=True)
    d.tap("Start")
    d.tap("Einstellungen")
    d.find("Aussehen")
    up(6)
    reveal("Nach neuer Version suchen")
    d.tap("Nach neuer Version suchen")
    try:
        d.find("Du hast die neueste Version.", 30)
    except AssertionError:
        rest = left()
        print("    GitHub erlaubt danach noch", rest, flush=True)
        if rest == 0:
            return print("    NICHT GEPRÜFT: Andere Testrechner mit derselben Adresse haben die Fragen verbraucht", flush=True)
        raise
    shell("settings put global pluuu_version 0.1.0")
    try:
        d.stop()
        d.start()
        d.find("Version ", 60)
        d.shot("77 Neue Version")
        d.tap("Aktualisieren")
        wait("Android fragt nach der Installation", lambda: "packageinstaller" in shell("dumpsys activity activities | grep -i mResumedActivity; dumpsys activity activities | grep -i topResumedActivity", check=False).lower(), 120)
        # Bis Android die Datei geprüft hat, vergehen im Emulator einige Sekunden. Danach fragt es, oder es möchte erst die Erlaubnis für diese Quelle.
        time.sleep(12)
        d.shot("78 Installieren")
        texts = " ".join(d.texts())
        assert any(word in texts for word in ("install", "Install", "unknown apps", "allowed", "Update", "update")) and "Weiter geht's!" not in texts, f"Keine Frage zur Installation: {texts[:200]}"
    finally:
        shell("settings delete global pluuu_version")
        d.stop()
        d.start()
        time.sleep(4)


def catalog_away():
    flip()
    time.sleep(2)
    assert "Servererweiterung" not in d.texts(), "Der Schalter ist noch an."
    d.key("BACK")
    catalog_off()


# Add-ons im Format von Stremio, Plugins im Format von Nuvio

def asked():
    """Was beim nachgespielten Add-on ankam."""
    return json.load(urllib.request.urlopen("http://127.0.0.1:8094/anfragen"))


def addons_enter():
    d.tap("Einstellungen")
    d.find("Aussehen")
    up(3)
    reveal("Add-ons und Plugins")
    d.tap("Add-ons und Plugins")
    d.type(0, "http://127.0.0.1:8094/demo/manifest.json")
    d.key("ENTER")
    d.find("„Demo-Add-on“ ist eingetragen.", 20)
    d.type(0, "http://127.0.0.1:8094/plugins/manifest.json")
    d.key("ENTER")
    d.find("„Demo-Plugins“ ist eingetragen.", 20)
    time.sleep(1)
    d.shot("80 Eingetragen")
    reveal("Demo-Add-on")
    d.tap("Demo-Add-on")
    d.find("Kommt von", 10)
    d.shot("81 Add-on")
    d.key("BACK")
    reveal("Demo-Plugins")
    d.tap("Demo-Plugins")
    d.find("Gutes Plugin", 10)
    d.shot("82 Plugins")


def addons_home():
    # Auch nach einem Neustart sind sie noch da.
    d.stop()
    d.start()
    d.find("Weiter geht's!", 40)
    up(5)
    reveal("Frisch vom Add-on · Filme")
    d.shot("83 Startseite")


def addons_search(text, title, button="Abspielen"):
    d.tap("Suche", last=True)
    d.type(0, text)
    d.find("Aus deinen Add-ons", 25)
    d.key("BACK")
    d.shot("84 Suche")
    d.tap(title)
    d.find(button, 20)


def addons_play():
    addons_search("sternen", "Sternenstaub, 2026")
    time.sleep(1)
    d.shot("85 Film")
    assert "Herunterladen" not in d.texts(), "Ein Download wird angeboten, obwohl es ihn hier nicht gibt."
    d.tap("Abspielen")
    d.find("Demo 4K", 40)
    d.shot("86 Quellen")
    assert any(entry["Weg"].startswith("/plugins/gut.js") for entry in asked()), "Das Plugin wurde nicht gefragt."
    d.tap("Demo 4K")
    d.watch(60)
    d.shot("87 Player")
    assert any(entry["Weg"] == "/datei/vier.mkv" and entry["Kopf"].get("x-demo") == "ja" for entry in asked()), "Die Kopfzeile des Add-ons kam nicht an."
    d.key("MEDIA_FAST_FORWARD", "MEDIA_FAST_FORWARD", "MEDIA_FAST_FORWARD")
    time.sleep(5)
    d.key("BACK")
    d.find("Weiter ab", 20)
    d.shot("88 Gemerkt")


def addons_plugin():
    d.stop()
    d.start()
    d.find("Weiter geht's!", 40)
    addons_search("papier", "Papierboote, 2024")
    d.tap("Abspielen")
    d.find("Demo 4K", 40)
    reveal("Plugin 720p")
    d.tap("Plugin 720p")
    d.watch(60)
    assert any(entry["Weg"] == "/datei/plugin.mkv" and entry["Kopf"].get("x-demo") == "ja" for entry in asked()), "Der Link aus dem Plugin wurde nicht geöffnet."
    d.key("BACK")


def addons_series():
    d.stop()
    d.start()
    d.find("Weiter geht's!", 40)
    addons_search("leuchtturm", "Die Leuchtturmwärter, 2025", "Staffel 2")
    d.shot("89 Serie")
    reveal("3. Nacht 3")
    assert not any("Nacht 4" in text for text in d.texts()), "Eine Folge steht da, die es noch gar nicht gibt."


def addons_secret():
    """Nichts von der Anmeldung geht an Add-ons oder Plugins."""
    for entry in asked():
        assert "authorization" not in entry["Kopf"] and "MediaBrowser" not in json.dumps(entry), f"Das Token ging an das Add-on: {entry['Weg']}"


d.check("Anmelden", login, is_needed=True)
# Vier Teile, die unabhängig voneinander auf eigenen Rechnern laufen.
if sys.argv[2] == "Seiten":
    d.check("Startseite", home)
    d.check("Mediathek", library)
    d.check("Gesehen", mark)
    d.check("Live-TV", live)
    d.check("Filmseite", details)
    d.check("Suche und Serie", series)
    d.check("Charaktere", characters)
    d.check("Einstellungen und Figur", settings)
    d.check("Stile", styles)
    d.check("Dunkle Stile", dark)
    d.check("Tracker", trackers)
    d.check("Erkunden", discover)
elif sys.argv[2] == "Entdecken":
    d.check("Schalter aus: alles wie bisher", catalog_off)
    d.check("Schalter an: neue Reihen, auch nach Neustart", catalog_on)
    d.check("Game of Thrones S2 E5 suchen und abspielen", catalog_play)
    d.check("Folge ohne Quelle", catalog_missing)
    d.check("Wieder ausschalten", catalog_away)
    d.check("Neue Version laden", update)
elif sys.argv[2] == "Addons":
    d.check("Add-on und Plugins eintragen", addons_enter)
    d.check("Listen auf der Startseite", addons_home)
    d.check("Suchen, Quelle wählen, abspielen", addons_play)
    d.check("Link aus einem Plugin", addons_plugin)
    d.check("Serie aus einem Add-on", addons_series)
    d.check("Keine Anmeldung geht hinaus", addons_secret)
elif sys.argv[2] == "Folgen":
    d.check("Seitenfenster beim Film", panel_film)
    d.check("Seitenfenster bei der Serie", panel_series)
    d.check("Figuren im Player", panel_anime)
    d.check("Überspringen, Anzeige und Klang", skipping)
    d.check("Seerr, Radarr und Sonarr verbinden", connect_wishes)
    d.check("Wünschen", wish)
    d.check("Sonarr", sonarr)
elif sys.argv[2] == "Neues":
    d.check("Programmübersicht", guide)
    d.check("Sender und Notwege", channel)
    d.check("Senderliste im Player", channel_list)
    d.check("Qualität", quality)
    d.check("Weiterschauen", resume)
    d.check("Lied", song)
elif sys.argv[2] == "Extras":
    d.check("Favoriten, Filter und Playlists", lists)
    d.check("Folge suchen und Datei finden", finding)
    d.check("Trailer, Extras und Zufällig", bonus)
    d.check("Vorschaubild beim Spulen", preview)
    d.check("Untertitel verschieben und suchen", subtitles)
    d.check("Einschlaf-Timer", sleeping)
    d.check("Konten", accounts)
else:
    d.check("Abspielen", play("Salzwind", "13 Player"))
    d.check("Spulen und Beenden", controls)
    d.check("Quelle wählen, DTS und TrueHD", versions)
    d.check("Datei von einer Blu-ray", disc)
    d.check("Schärfer hochrechnen", sharpening)
    d.check("Downloads", downloads)
    d.check("Puffer bei großen Filmen", big_buffer)
d.finish()
