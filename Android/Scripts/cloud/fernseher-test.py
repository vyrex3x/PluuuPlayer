"""Geht die App im Fernseher-Emulator nur mit den Tasten der Fernbedienung durch. Erwartet den Beispielserver auf Port 8097."""
import json
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

from geraet import Device, adb, shell

d = Device(sys.argv[1])
for port in (8097, 5055, 7878, 8790, 8094):
    adb("reverse", f"tcp:{port}", f"tcp:{port}")
MENU = ["Start", "Filme", "Serien", "Anime", "Live-TV", "Favoriten", "Ordner", "Erkunden", "Verbinden", "Downloads", "Suche", "Einstellungen"]


def focused():
    node = next((node for node in d.nodes() if node["focused"]), None)
    return "" if node is None else node["text"] or "Eingabefeld"


def walk(key, wanted, most=14):
    """Drückt eine Richtungstaste, bis das Gesuchte ausgewählt ist."""
    seen = []
    for _ in range(most + 1):
        now = focused()
        if now.startswith(wanted):
            return
        seen.append(now)
        d.key(key)
    raise AssertionError(f"„{wanted}“ mit {key} nicht erreicht, ausgewählt waren: {seen}")


def area(name):
    """Geht in die Leiste links und öffnet einen Bereich."""
    for _ in range(12):
        if focused() in MENU:
            break
        d.key("DPAD_LEFT")
    now = focused()
    assert now in MENU, f"Die Leiste ist nicht erreichbar, ausgewählt ist „{now}“."
    steps = MENU.index(name) - MENU.index(now)
    d.key(*["DPAD_DOWN" if steps > 0 else "DPAD_UP"] * abs(steps))
    assert focused() == name, f"Erwartet „{name}“, ausgewählt ist „{focused()}“."
    d.key("DPAD_CENTER")
    time.sleep(2)


def login():
    d.start()
    d.find("Verbinden", 60)
    d.shot("01 Anmeldung")
    walk("DPAD_DOWN", "Eingabefeld", 4)
    d.shot("02 Feld ausgewählt")
    # Wie mit der Fernbedienung am Fire TV: Die Auswahltaste öffnet die Tastatur, und was man dort wählt, steht im Feld.
    d.key("DPAD_CENTER")
    d.find("Leerzeichen", 10)
    assert focused() == "q", f"Ausgewählt ist „{focused()}“ statt der ersten Taste."
    d.key("DPAD_UP", "DPAD_CENTER", "DPAD_RIGHT", "DPAD_CENTER")
    d.shot("02 Tastatur")
    d.key("BACK")
    time.sleep(1)
    typed = next(node["text"] for node in d.nodes() if node["field"])
    assert typed == "12", f"Getippt war „12“, im Feld steht „{typed}“."
    d.key("DEL", "DEL")
    d.write("127.0.0.1:8097")
    walk("DPAD_DOWN", "Verbinden", 4)
    d.key("DPAD_CENTER")
    d.find("482913", 30)
    d.shot("03 Quick Connect")
    found = d.qr()
    assert found == "http://127.0.0.1:8097/web/#/quickconnect?code=482913", f"Der QR-Code führt zu {found}"
    # Der Beispielserver bestätigt den Code nach einer halben Minute selbst.
    d.find("Weiter geht's!", 60)


def home():
    time.sleep(3)
    d.shot("04 Start")
    d.key("DPAD_RIGHT", "DPAD_DOWN", "DPAD_RIGHT")
    d.shot("05 Start mit Auswahl")
    d.key("DPAD_LEFT", "DPAD_LEFT")
    d.shot("06 Leiste offen")


def film():
    area("Filme")
    d.find("Sortieren nach", 20)
    d.key("DPAD_RIGHT")
    walk("DPAD_DOWN", "Nordlicht", 8)
    d.shot("07 Filme")
    d.key("DPAD_CENTER")
    d.find("Weiter ab", 20)
    time.sleep(2)
    d.shot("08 Film")
    now = focused()
    assert now.startswith("Weiter ab"), f"Der Knopf zum Abspielen ist nicht ausgewählt, sondern „{now}“."
    d.key("BACK")
    time.sleep(1.5)
    assert focused().startswith("Nordlicht"), f"Nach „Zurück“ steht die Auswahl auf „{focused()}“."


def play():
    area("Suche")
    d.key("DPAD_RIGHT")
    walk("DPAD_UP", "Eingabefeld", 6)
    d.write("salz")
    time.sleep(3)
    walk("DPAD_DOWN", "Salzwind", 4)
    d.shot("09 Suche")
    d.key("DPAD_CENTER")
    d.find("Abspielen", 20)
    time.sleep(1.5)
    d.key("DPAD_CENTER")
    time.sleep(3)
    d.shot("10 Player")
    d.watch()
    d.shot("11 Bild ohne Bedienung")
    assert d.has_sound(), "Kein Ton."


def remote():
    before = d.player()[1]
    # Ohne sichtbare Bedienung springt „rechts“ sofort vor.
    d.key("DPAD_RIGHT")
    time.sleep(2)
    after = d.player()[1]
    d.shot("12 Gesprungen")
    assert after > before + 7, f"Kein Sprung nach vorn: {before} → {after}"
    d.key("MEDIA_PLAY_PAUSE")
    time.sleep(1)
    first = d.player()
    time.sleep(2)
    assert not d.player()[0] or not first[0], "Pause wirkt nicht."
    d.key("MEDIA_PLAY_PAUSE")
    d.key("BACK")
    time.sleep(1)
    d.key("BACK")
    time.sleep(2)
    assert not d.player()[0], "Der Player ist nach „Zurück“ noch offen."


def live():
    area("Live-TV")
    d.find("1 · Nordfunk 1", 20)
    d.key("DPAD_RIGHT")
    d.shot("13 Live-TV")
    # Ganz oben liegen die Ansichten nebeneinander.
    for _ in range(8):
        if focused() in ("Jetzt", "Programm", "Lieblingssender"):
            break
        d.key("DPAD_UP")
    if focused() != "Programm":
        walk("DPAD_RIGHT" if focused() == "Jetzt" else "DPAD_LEFT", "Programm", 2)
    d.key("DPAD_CENTER")
    d.find("Nordfunk 1, ", 20)
    d.shot("19 Programmübersicht")
    walk("DPAD_DOWN", "Programm von Nordfunk 1", 6)
    d.key("DPAD_RIGHT")
    assert focused().startswith("Nordfunk 1, "), f"Rechts vom Sender ist nicht die Sendung ausgewählt, sondern „{focused()}“."
    d.shot("20 Sendung ausgewählt")
    # Die Spultasten blättern durch die Zeit.
    before = [text for text in d.texts() if text.startswith("Nordfunk 1, ")]
    d.key("MEDIA_FAST_FORWARD")
    time.sleep(2)
    d.shot("21 Später")
    assert before != [text for text in d.texts() if text.startswith("Nordfunk 1, ")], "Die Spultaste blättert nicht."
    assert "Nordfunk 1" in focused(), f"Nach dem Blättern steht die Auswahl auf „{focused()}“."
    d.key("MEDIA_REWIND")
    time.sleep(1)


def broken_channel():
    """Punkt 25 aus dem Fehlerbericht: Auch wenn ein Sender nicht geht, schalten die Kanaltasten weiter."""
    for _ in range(12):
        if focused() in ("Jetzt", "Programm", "Lieblingssender"):
            break
        d.key("DPAD_UP")
    if focused() != "Jetzt":
        walk("DPAD_LEFT", "Jetzt", 2)
    d.key("DPAD_CENTER")
    d.find("Kino Eins einschalten", 20)
    walk("DPAD_DOWN", "Kino Eins einschalten", 8)
    d.key("DPAD_CENTER")
    d.moves()
    # „Sport Direkt“ lässt sich beim Beispielserver nie öffnen.
    d.key("CHANNEL_UP")
    d.find("Erneut versuchen", 90)
    d.shot("22 Sender geht nicht")
    # Die Auswahl steht schon auf dem Knopf, mit den Pfeilen käme man dort nicht hin.
    assert focused() == "Erneut versuchen", f"Ausgewählt ist „{focused()}“ statt „Erneut versuchen“."
    d.key("DPAD_CENTER")
    time.sleep(1)
    d.find("Erneut versuchen", 90)
    d.key("CHANNEL_DOWN")
    d.moves()
    assert "Erneut versuchen" not in d.texts(), "Die Fehlermeldung steht nach dem Umschalten noch da."
    d.shot("23 Zurückgeschaltet")
    for _ in range(3):
        d.key("BACK")
        time.sleep(2)
        if not d.player()[0]:
            break
    assert not d.player()[0], "Der Player ist nach „Zurück“ noch offen."


def discover():
    """Ohne Anmeldung: Dienst wechseln, eine Reihe durchgehen, Titel öffnen und wieder zurück."""
    area("Erkunden")
    d.find("Angesagte Filme", 30)
    d.key("DPAD_RIGHT")
    # Ganz oben liegen die Dienste nebeneinander, „Trakt“ ganz links.
    for _ in range(6):
        if focused() in ("Trakt", "Simkl", "WeTrakr", "AniList"):
            break
        d.key("DPAD_UP")
    walk("DPAD_LEFT", "Trakt", 4)
    d.shot("16 Erkunden")
    walk("DPAD_RIGHT", "WeTrakr", 4)
    d.key("DPAD_CENTER")
    time.sleep(2)
    assert "Listen von WeTrakr" in str(d.texts()) or "Bei WeTrakr anmelden" in d.texts(), "WeTrakr ist nicht zu sehen."
    walk("DPAD_LEFT", "Trakt", 4)
    d.key("DPAD_CENTER")
    d.find("Angesagte Filme", 20)
    walk("DPAD_DOWN", "Nordlicht", 8)
    d.shot("17 Erkunden Reihe")
    d.key("DPAD_CENTER")
    d.find("Auf deinem Server öffnen", 20)
    time.sleep(1.5)
    d.shot("18 Titel")
    d.key("BACK")
    time.sleep(1.5)
    assert focused().startswith("Nordlicht"), f"Nach „Zurück“ steht die Auswahl auf „{focused()}“."


def settings():
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    walk("DPAD_UP", "Aussehen", 4)
    walk("DPAD_DOWN", "Deine Figur", 3)
    d.shot("14 Einstellungen")
    d.key("DPAD_CENTER")
    d.find("Überrasch mich!", 10)
    walk("DPAD_DOWN", "Überrasch mich!", 4)
    d.key("DPAD_CENTER")
    time.sleep(1)
    d.shot("15 Figur")
    d.key("BACK")


def trackers():
    """Neben jeder Anmeldung steht ein QR-Code, den eine Kamera lesen kann."""
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    walk("DPAD_DOWN", "Tracker", 32)
    d.key("DPAD_CENTER")
    d.find("Omniphile", 10)
    walk("DPAD_DOWN", "AniList", 6)
    d.key("DPAD_CENTER")
    d.find("Bei AniList anmelden", 10)
    walk("DPAD_DOWN", "Bei AniList anmelden", 3)
    d.key("DPAD_CENTER")
    d.find("Oder öffne am Handy", 10)
    time.sleep(1)
    d.shot("24 QR AniList")
    found = d.qr()
    match = re.fullmatch(r"http://[\d.]+:(\d+)/\?code=(\d{4})&los=1", found)
    assert match and match[2] in d.texts(), f"Der QR-Code führt zu {found}, zu sehen ist {d.texts()}"
    # So sieht das Handy die Seite des Fernsehers.
    adb("forward", "tcp:8765", f"tcp:{match[1]}")
    page = urllib.request.urlopen(f"http://127.0.0.1:8765/?code={match[2]}").read().decode()
    (d.output / "24 Seite fürs Handy.html").write_text(page, encoding="utf-8")
    assert "pluuuplayer://tv?dienst=anilist" in page, f"Auf der Seite fehlt der Weg über die App: {page}"
    assert "client_id%3D62802" in page and "PluuuPlayer/anmelden/#an=" in page, f"Auf der Seite fehlt die Anmeldung ohne App: {page}"
    # Sonst läge das Menü über dem QR-Code.
    assert focused() == "Abbrechen", f"Ausgewählt ist „{focused()}“ statt „Abbrechen“."
    d.key("DPAD_CENTER")
    d.find("Bei AniList anmelden", 10)
    time.sleep(1)
    assert focused() == "Bei AniList anmelden", f"Nach dem Abbrechen ist „{focused()}“ ausgewählt."
    d.key("DPAD_CENTER")
    d.find("Oder öffne am Handy", 10)
    match = re.fullmatch(r"http://[\d.]+:(\d+)/\?code=(\d{4})&los=1", d.qr())
    adb("forward", "tcp:8765", f"tcp:{match[1]}")
    answer = urllib.request.urlopen("http://127.0.0.1:8765/", f"code={match[2]}&text=demo-tracker".encode()).read().decode()
    assert "Fertig" in answer, f"Das Handy bekommt {answer}"
    d.find("Angemeldet", 15)
    d.shot("24 AniList angemeldet")
    d.key("BACK")
    d.find("Omniphile", 10)
    walk("DPAD_DOWN", "MyAnimeList", 6)
    d.key("DPAD_CENTER")
    d.find("Bei MyAnimeList anmelden", 10)
    walk("DPAD_DOWN", "Bei MyAnimeList anmelden", 3)
    d.key("DPAD_CENTER")
    d.find("Oder öffne am Handy", 10)
    time.sleep(1)
    d.shot("24 QR MyAnimeList")
    found = d.qr()
    match = re.fullmatch(r"http://[\d.]+:(\d+)/\?code=(\d{4})&los=1", found)
    assert match, f"Der QR-Code führt zu {found}"
    adb("forward", "tcp:8765", f"tcp:{match[1]}")
    # Wie das Handy: erst zum Dienst, dann mit dessen Antwort zurück zum Fernseher.
    class Stay(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *_):
            return None
    try:
        urllib.request.build_opener(Stay).open(f"http://127.0.0.1:8765/?code={match[2]}&los=1")
        raise AssertionError("Die Seite schickt das Handy nicht weiter.")
    except urllib.error.HTTPError as answer:
        way = answer.headers["Location"]
    page, _, rest = way.partition("#")
    values = {key: value[0] for key, value in urllib.parse.parse_qs(rest).items()}
    assert page == "https://vyrex3.github.io/PluuuPlayer/anmelden/" and values["code"] == match[2], f"Es geht zu {way}"
    asked = {key: value[0] for key, value in urllib.parse.parse_qs(urllib.parse.urlsplit(values["weiter"]).query).items()}
    assert asked["redirect_uri"] == page and asked["response_type"] == "code", f"Gefragt wird {asked}"
    wrong = urllib.request.urlopen(f"http://127.0.0.1:8765/?code={match[2]}&text=" + urllib.parse.quote("code=demo&state=falsch", safe="")).read().decode()
    assert "Fertig" not in wrong, "Eine fremde Antwort wurde angenommen."
    done = urllib.request.urlopen(f"http://127.0.0.1:8765/?code={match[2]}&text=" + urllib.parse.quote(f"code=demo&state={asked['state']}", safe="")).read().decode()
    assert "Fertig" in done, f"Das Handy bekommt {done}"
    d.find("Angemeldet", 15)
    d.shot("24 MyAnimeList angemeldet")
    d.key("BACK")
    d.find("Omniphile", 10)
    walk("DPAD_UP", "Trakt", 6)
    d.key("DPAD_CENTER")
    d.find("Bei Trakt anmelden", 10)
    walk("DPAD_DOWN", "Bei Trakt anmelden", 3)
    d.key("DPAD_CENTER")
    d.find("PLUUU-42", 10)
    assert focused() == "Abbrechen", f"Ausgewählt ist „{focused()}“ statt „Abbrechen“."
    d.shot("25 QR Trakt")
    found = d.qr()
    assert found == "https://example.invalid/aktivieren", f"Der QR-Code führt zu {found}"
    d.find("Angemeldet", 45)
    d.shot("26 Angemeldet")
    d.key("BACK", "BACK")
    time.sleep(1)
    assert d.is_running(), "Zurück hat die App verlassen."


def keyboard():
    """Tippen mit der Tastatur der App."""
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    # Die Seite merkt sich, wo man zuletzt war. Das kann darüber oder darunter liegen.
    try:
        walk("DPAD_DOWN", "Tastatur", 40)
    except AssertionError:
        walk("DPAD_UP", "Tastatur", 40)
    d.key("DPAD_CENTER")
    d.find("Vom Gerät", 10)
    walk("DPAD_UP", "Vom Gerät", 3)
    d.key("DPAD_CENTER")
    time.sleep(1)
    area("Suche")
    d.key("DPAD_RIGHT")
    for _ in range(7):
        if any(node["field"] and node["focused"] for node in d.nodes()):
            break
        d.key("DPAD_UP")
    d.key("DPAD_CENTER")
    time.sleep(3)
    # Ohne Verbindung zum Feld nennt Android hier die Art 0, und kein Buchstabe käme an.
    state = shell("dumpsys input_method")
    kinds = re.findall(r"inputType=0x([0-9a-f]+)", state)
    print("Tastatur des Geräts:", re.findall(r"mInputShown=\w+", state)[:1], kinds[:4], flush=True)
    d.shot("26 Tastatur des Geräts")
    assert "mInputShown=true" in state and any(int(kind, 16) for kind in kinds), "Die Tastatur des Geräts ist nicht mit dem Feld verbunden."
    d.key("BACK")
    time.sleep(1)
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    try:
        walk("DPAD_DOWN", "Tastatur", 40)
    except AssertionError:
        walk("DPAD_UP", "Tastatur", 40)
    d.key("DPAD_CENTER")
    d.find("Von Pluuu Player", 10)
    walk("DPAD_DOWN", "Von Pluuu Player", 3)
    d.key("DPAD_CENTER")
    time.sleep(1)
    area("Suche")
    d.key("DPAD_RIGHT")
    # Der Bereich merkt sich seine letzte Seite, zum Beispiel einen Film.
    if not any(node["field"] for node in d.nodes()):
        d.key("BACK")
        time.sleep(1.5)
    # Im Feld steht noch, was zuletzt gesucht wurde. Deshalb zählt das Feld selbst, nicht sein Text.
    for _ in range(7):
        field = next((node for node in d.nodes() if node["field"] and node["focused"]), None)
        if field:
            break
        d.key("DPAD_UP")
    assert field, f"Das Suchfeld ist nicht erreichbar, ausgewählt ist „{focused()}“."
    d.key("DPAD_CENTER")
    d.find("Leerzeichen", 10)
    assert focused() == "q", f"Ausgewählt ist „{focused()}“ statt der ersten Taste."
    for _ in range(field["text"].count("") - 1):
        d.tap("Löschen")
    for letter in "salz":
        d.tap(letter)
    d.shot("27 Tastatur der App")
    d.tap("Fertig")
    d.find("Salzwind", 20)
    d.shot("28 Treffer")


def requests(port, path):
    return json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/{path}"))


def panel():
    """Hält an und öffnet mit der Fernbedienung das Fenster an der Seite."""
    if d.player()[0]:
        d.key("MEDIA_PLAY_PAUSE")
        time.sleep(1)
    if not any("Kapitel" in text for text in d.texts()):
        d.key("DPAD_CENTER")
    names = ("Folgen, Kapitel und Info", "Kapitel, Info und Quelle")
    for key in ("DPAD_DOWN", "DPAD_RIGHT", "DPAD_RIGHT", "DPAD_RIGHT", "DPAD_RIGHT", "DPAD_RIGHT", "DPAD_RIGHT", "DPAD_RIGHT"):
        if focused() in names:
            break
        d.key(key)
    assert focused() in names, f"Der Knopf ist nicht erreichbar, ausgewählt ist „{focused()}“."
    d.key("DPAD_CENTER")
    time.sleep(2)


def search(term, title):
    area("Suche")
    d.key("DPAD_RIGHT")
    walk("DPAD_UP", "Eingabefeld", 6)
    d.write(term)
    time.sleep(3)
    walk("DPAD_DOWN", title, 4)
    d.key("DPAD_CENTER")
    time.sleep(2)


def panel_film():
    """Kapitel anspringen, Info zu Ende lesen, Quelle wechseln."""
    area("Start")
    d.key("DPAD_RIGHT")
    walk("DPAD_DOWN", "Nordlicht", 6)
    d.key("DPAD_CENTER")
    d.find("Weiter ab", 20)
    time.sleep(1.5)
    walk("DPAD_RIGHT", "Von vorn", 4)
    d.key("DPAD_CENTER")
    d.find("Quelle wählen", 20)
    walk("DPAD_DOWN", "Full HD", 8)
    d.key("DPAD_CENTER")
    d.watch()
    panel()
    assert focused() == "Vorspann", f"Die Auswahl steht nicht beim laufenden Kapitel, sondern auf „{focused()}“."
    d.shot("30 Kapitel")
    d.key("DPAD_DOWN", "DPAD_CENTER")
    time.sleep(3)
    now = d.player()[1]
    assert 19 <= now <= 27, f"Nach dem Kapitel steht der Film bei {now}."
    walk("DPAD_UP", "Kapitel", 6)
    d.key("DPAD_RIGHT", "DPAD_CENTER")
    d.find("FSK-12", 10)
    d.shot("31 Info")
    for _ in range(6):
        d.key("DPAD_DOWN")
    d.shot("32 Info unten")
    d.key("BACK")
    time.sleep(1)
    assert "Zeitleiste" in str(d.texts()) or d.player()[1] > 0, "„Zurück“ hat den Player geschlossen."
    d.key("BACK", "BACK")
    time.sleep(2)


def panel_series():
    search("hafen", "Hafenviertel")
    d.find("Staffel 1", 20)
    walk("DPAD_DOWN", "1. Flut abspielen", 8)
    d.key("DPAD_CENTER")
    d.watch()
    panel()
    assert focused() == "1. Flut", f"Die Auswahl steht nicht bei der laufenden Folge, sondern auf „{focused()}“."
    d.shot("33 Folgen")
    d.key("DPAD_DOWN", "DPAD_CENTER")
    d.watch()
    ran = [entry["ItemId"] for entry in requests(8097, "berichte") if entry["Pfad"] == "Sessions/Playing"]
    assert ran[-1] == "x2", f"Es läuft {ran[-1]}, nicht die gewählte Folge."
    d.shot("34 Andere Folge")
    d.key("BACK", "BACK", "BACK")
    time.sleep(2)


def wishes():
    """Seerr ohne Passwort verbinden und einen Film wünschen, nur mit der Fernbedienung."""
    area("Erkunden")
    d.find("Angesagte Filme", 30)
    d.key("DPAD_RIGHT")
    for _ in range(6):
        if focused() in ("Trakt", "Simkl", "WeTrakr", "AniList", "Wünsche"):
            break
        d.key("DPAD_UP")
    walk("DPAD_RIGHT", "Wünsche", 6)
    d.key("DPAD_CENTER")
    d.find("Jetzt verbinden", 15)
    walk("DPAD_DOWN", "Jetzt verbinden", 3)
    d.key("DPAD_CENTER")
    time.sleep(2)
    walk("DPAD_DOWN", "Eingabefeld", 4)
    d.write("127.0.0.1")
    walk("DPAD_DOWN", "Mit Jellyfin verbinden", 3)
    d.shot("35 Verbinden")
    d.key("DPAD_CENTER")
    d.find("Verbunden als Demo", 25)
    walk("DPAD_DOWN", "Sonarr verbinden", 14)
    d.shot("35 Sonarr")
    d.key("BACK")
    d.find("Gerade angesagt", 25)
    time.sleep(2)
    d.shot("36 Wünsche")
    walk("DPAD_UP", "Eingabefeld", 8)
    d.write("berg")
    d.key("ENTER")
    d.find("Der gläserne Berg", 20)
    time.sleep(1)
    walk("DPAD_DOWN", "Der gläserne Berg", 4)
    d.key("DPAD_CENTER")
    d.find("Wünschen", 15)
    time.sleep(1.5)
    d.shot("37 Titel")
    walk("DPAD_DOWN", "Wünschen", 4)
    d.key("DPAD_CENTER")
    d.find("Ist gewünscht.", 15)
    assert requests(5055, "anfragen")[-1]["mediaId"] == 1004, "Seerr hat etwas anderes bekommen."



def catalog():
    """Schalter einschalten, eine Reihe öffnen und genau dort wieder landen."""
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    walk("DPAD_DOWN", "Erweiterte Suche & Entdecken", 30)
    d.key("DPAD_CENTER")
    d.find("Verbunden", 20)
    assert focused().startswith("Erweiterte Suche"), f"Nach dem Umschalten steht die Auswahl auf „{focused()}“."
    d.shot("40 Schalter")
    area("Start")
    d.key("DPAD_RIGHT")
    for _ in range(25):
        if focused().endswith("entdecken"):
            break
        d.key("DPAD_DOWN")
    d.key("DPAD_RIGHT", "DPAD_RIGHT")
    chosen = focused()
    assert chosen.endswith("entdecken"), f"Ausgewählt ist „{chosen}“."
    d.shot("41 Neue Reihen")
    d.key("DPAD_CENTER")
    d.find("Quelle noch ungeprüft", 20)
    time.sleep(1)
    d.shot("42 Titel")
    d.key("BACK")
    time.sleep(1.5)
    assert focused() == chosen, f"Nach „Zurück“ steht die Auswahl auf „{focused()}“ statt „{chosen}“."


def catalog_play():
    area("Suche")
    d.key("DPAD_RIGHT")
    walk("DPAD_UP", "Eingabefeld", 6)
    d.write("game of thrones s02e05")
    d.find("Weltweit gefunden", 20)
    walk("DPAD_DOWN", "Game of Thrones", 8)
    d.shot("43 Weltweit gefunden")
    d.key("DPAD_CENTER")
    d.find("S2 E5 abspielen", 20)
    time.sleep(1.5)
    assert focused() == "S2 E5 abspielen", f"Ausgewählt ist „{focused()}“."
    d.shot("44 Serie")
    d.key("DPAD_CENTER")
    time.sleep(1)
    d.shot("45 Quelle suchen")
    d.watch(60)
    d.shot("46 Läuft von selbst")
    d.key("BACK")
    time.sleep(1)
    if d.player()[0]:
        d.key("BACK")
    d.find("S2 E5 abspielen", 15)


d.check("Anmelden mit Quick Connect", login, is_needed=True)
if sys.argv[2:] == ["Entdecken"]:
    d.check("Schalter und neue Reihen", catalog)
    d.check("Suchen und abspielen", catalog_play)
    d.finish()
def addons():
    """Am Fernseher kommt die Adresse vom Handy, wie bei den Anmeldungen."""
    area("Einstellungen")
    d.key("DPAD_RIGHT")
    walk("DPAD_DOWN", "Add-ons und Plugins", 32)
    d.key("DPAD_CENTER")
    d.find("Am bequemsten geht es am Handy", 15)
    time.sleep(1)
    d.shot("50 Add-ons")
    found = d.qr()
    match = re.fullmatch(r"http://[\d.]+:(\d+)/\?code=(\d{4})", found)
    assert match, f"Der QR-Code führt zu {found}"
    adb("forward", "tcp:8765", f"tcp:{match[1]}")
    page = urllib.request.urlopen(f"http://127.0.0.1:8765/?code={match[2]}").read().decode()
    assert "An den Fernseher schicken" in page, page
    def send(address):
        return urllib.request.urlopen("http://127.0.0.1:8765/", f"code={match[2]}&text={urllib.parse.quote(address, safe='')}".encode()).read().decode()
    assert "Fertig" not in send("http://beispiel.example/manifest.json"), "Eine unverschlüsselte Adresse wurde angenommen."
    for name in ("demo", "plugins"):
        answer = send(f"http://127.0.0.1:8094/{name}/manifest.json")
        assert "Fertig" in answer, f"Das Handy bekommt {answer}"
    time.sleep(1)
    walk("DPAD_DOWN", "Demo-Plugins", 12)
    d.shot("51 Vom Handy eingetragen")


def addons_play():
    area("Suche")
    d.key("DPAD_RIGHT")
    walk("DPAD_UP", "Eingabefeld", 6)
    d.write("sternen")
    d.find("Aus deinen Add-ons", 25)
    walk("DPAD_DOWN", "Sternenstaub", 10)
    d.shot("52 Suche")
    d.key("DPAD_CENTER")
    d.find("Abspielen", 20)
    time.sleep(1.5)
    d.shot("53 Film")
    walk("DPAD_UP", "Abspielen", 4)
    d.key("DPAD_CENTER")
    d.find("Demo 4K", 40)
    time.sleep(1.5)
    assert focused() == "Demo 4K", f"Ausgewählt ist „{focused()}“."
    d.shot("54 Quellen")
    d.key("DPAD_CENTER")
    d.watch(60)
    d.shot("55 Player")


if sys.argv[2:] == ["Addons"]:
    d.check("Add-on und Plugins vom Handy", addons)
    d.check("Suchen und abspielen", addons_play)
    d.finish()
if sys.argv[2:] == ["Folgen"]:
    d.check("Seitenfenster beim Film", panel_film)
    d.check("Seitenfenster bei der Serie", panel_series)
    d.check("Wünsche", wishes)
    d.finish()
if sys.argv[2:] == ["Rest"]:
    d.check("Erkunden", discover)
    d.check("Einstellungen und Figur", settings)
    d.check("QR-Codes bei den Anmeldungen", trackers)
    d.check("Tastatur der App", keyboard)
    d.finish()
d.check("Startseite und Leiste", home)
d.check("Filme und Filmseite", film)
d.check("Suchen und abspielen", play)
d.check("Fernbedienung im Player", remote)
d.check("Live-TV", live)
d.check("Kanaltasten nach einem Senderfehler", broken_channel)
d.finish()
