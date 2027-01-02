# Pluuu Player: Übergabe

Jellyfin-Player für iPhone, iPad und Apple TV (Swift/SwiftUI), dazu Windows (C#) und Android/Fire TV (Kotlin). Aufbau und Formate stehen in `README.md`,
`Windows/README.md` und auf dem Branch `android` in `Android/README.md`.

## Hier geht es weiter (Stand 2.1.2027)
**0.24.0 (`versionCode` 240, 2.1.2027):** Add-ons im Format von Stremio und Plugins im Format von Nuvio, in allen drei Fassungen. Aufbau, Regeln und Prüfungen in `Windows/README.md` unter „Add-ons und Plugins“. Nuvio ist GPL, nur die Formate sind übernommen.
Nicht dabei: Torrents, eigene Einstellungen von Plugins, Abgleich zwischen Geräten. Mit echten fremden Plugins nicht geprüft, nur mit nachgespielten.
Geprüft in der Cloud: Windows mit Fenster (`addons-test.ps1`), Android im Emulator (Teil „Addons“, Handy und Fernseher), Apple-Logik auf Linux, der Motor von Apple nur im Simulator. Echt gefragt wurde bisher nur Cinemeta.
**Pull Request 5 „Samsung TV“** stammt nicht von Claude, Herkunft offen. Nicht anfassen.
**0.22.0 (`versionCode` 220, 2.1.2027):** 4K beim Verkleinern und ehrliche Anzeige, nächste Folge vorbereitet, Knopf „Auf anderem Gerät“ auf iPhone und iPad, Puffer in Minuten statt Megabyte, Qualität für unterwegs. Regeln in `Windows/README.md`.
Die Suche der Erweiterung verzeiht Tippfehler und wirft bei „Cars 3“ keine Filme mehr weg. Mit Zustimmung des Nutzers am 2.1.2027 auf seinem Server eingespielt, alter Stand daneben als `pluuu_entdecken.py.vor-suche`.
**Tastatur am Fire TV (Meldung vom 2.1.2027):** Mit `showKeyboardOnFocus = false` verbindet Compose die Gerätetastatur nicht mit dem Feld, sie ging auf und nichts kam an. `input text` im Emulator umgeht das, Textfelder deshalb immer mit Tasten prüfen. Am Fernseher ist jetzt die Tastatur der App Standard (`ownKeyboard`).
**Anmeldeseite:** `vyrex3.github.io/PluuuPlayer/anmelden/` auf dem Branch `gh-pages`, mit Zustimmung des Nutzers. Sie reicht Anmeldungen bei MyAnimeList und AniList an den Fernseher im Heimnetz oder die App weiter, nach dem Prinzip von Plezy (dessen Code ist GPL, nichts übernommen). Seit 0.23.0 (`versionCode` 230) in Android und Apple eingebaut (`TrackerService.PAGE`, `SignInPage`). Die Adresse steht bei MyAnimeList als zweite Zeile (geprüft), bei AniList im Eintrag **62802** (vom Nutzer am 2.1.2027 neu angelegt, am selben Tag vom Nutzer bestätigt: „geht jetzt“). Im alten Eintrag 62534 stand die Rückadresse ohne `https://`, und AniList speicherte Änderungen daran nicht. Deshalb klappte AniList am Fernseher vorher nie. Alle Apps nehmen seit 0.23.1 (`versionCode` 231) nur noch 62802, der Weg mit dem kopierten Text ist aus (`ANILIST_PAGE_ID` leer).
**Kein Force-Push, auch nicht auf Test-Branches** (am 2.1.2027 auf `android-test` passiert, alter Stand liegt auf `android-test-alt`). Für einzelne Prüfungen immer einen neuen Branch `neu/…`.
Offen: Ob sein Server 4K schnell genug verkleinern kann, und wie sich alles auf seinen Geräten verhält.
**0.21.0 (`versionCode` 210, veröffentlicht am 2.1.2027):** MyAnimeList ist freigeschaltet. Die Kennung hat der Nutzer angelegt (Typ iOS, kein Secret). **MyAnimeList verbietet, sie zu veröffentlichen:** nie ins Repo, in Protokolle oder in den Chat.
Sie liegt in `Dokumente\Pluuu Player Schlüssel\myanimelist.txt` und als GitHub-Secret `MAL_CLIENT_ID`. Windows nimmt sie in `paket.ps1`, Android aus dem Secret, bei Apple setzt sie `Scripts/ipa-packen.py <alt> <neu> <Datei>` erst beim Packen ein.
**Das GitHub-Konto heißt seit 1.1.2027 `vyrex3` (vorher `vyrex3x`).** Alte Links leiten weiter, solange niemand den alten Namen belegt. Fassungen bis 0.20.1 suchen dort noch nach Updates.
**0.20.1 (`versionCode` 201)** behebt: Der Abrufdienst des Nutzers trägt Anime ohne Genre in die Mediathek „Anime“ ein, deshalb fehlten am iPhone und Apple TV die Charaktere (Meldung vom 31.12.2026).
**0.20.0** (`versionCode` 200): Charaktere wie bei AniList in Fernbedienung und Player, Hochskalieren aus der Ferne, AniList am Fernseher ohne App. Regeln in `Windows/README.md`.
**0.19.0 liegt auf denselben drei Branches wie 0.18.0** (`versionCode` 190) und bringt: Hinweis auf neue Versionen (Regeln in `Windows/README.md` unter „Neue Versionen“), Geduld bei ungeprüften Quellen aus den
„Entdecken“-Mediatheken (`IsUnchecked`), lesbare Eingabefelder am Apple TV. Geprüft: Windows in der Cloud samt Selbstaktualisierung (`update.yml`), Android im Emulator, Apple nur die Logik auf Linux.
**IPAs müssen beschreibbar gepackt sein:** Die Bibliotheken der Engine sind schreibgeschützt. Der Nutzer signiert auch auf dem iPad mit einem Dienst im Browser, der 0.19.0 deshalb ablehnte. Mit den neu gepackten Dateien klappt es dort (vom Nutzer bestätigt, 31.12.2026).
Jetzt lösen die Bauanleitungen das selbst (`chmod -R u+w Payload`), sonst hilft `Scripts/ipa-packen.py` auf `entdecken/ios`. Ein Push auf `signatur/…` signiert die veröffentlichten IPAs zur Probe.
**0.18.0 liegt auf `entdecken/windows` (Hauptordner, dazu `Server/`), `entdecken/ios` und `entdecken/android` (`versionCode` 180).** Hochschieben hat der Nutzer am 31.12.2026 erlaubt. IPAs und APK 0.18.0 sind gebaut und übergeben. **Merge und alles am VPS nur mit seiner ausdrücklichen Zustimmung.** Neu ist „Erweiterte Suche & Entdecken“ mit Schalter und Servererweiterung, Regeln in `Windows/README.md`,
Anleitung in `Server/README.md`. Geprüft nur mit nachgespielten Diensten: Erweiterung, Windows (ohne Fenster), Android im Emulator mit echter Wiedergabe (Teile „Entdecken“), Apple nur die Logik auf Linux.
**iPhone und Apple TV sind gebaut, liefen aber noch nirgends, auch nicht im Simulator.** Hilfen: `and18.sh "Titel"` (Android), `nur.sh <Run-ID> Entdecken <Ordner>` (einzelne Prüfungen, im Titel `[Test 123] [Nur Entdecken]`),
`apl-linux.sh "Titel"` (Apple-Logik, kostenlos). `and.sh` und `apple.sh` meinen noch die Branches von 0.17.0.
**Die Erweiterung läuft seit dem 31.12.2026 auf dem Server des Nutzers** (mit seiner Zustimmung per `Server/einrichten.py`, geprüft mit dem Ablauf „Server“ auf Ubuntu). Sie antwortet im Tailnet. Vor Jellyfin sitzt
dort ein anderer Dienst, deshalb liest die Einrichtung die Adressen aus den Freigaben von Tailscale. Suchen und Abspielen über die Erweiterung klappt am Apple TV des Nutzers (31.12.2026, Game of Thrones S1 E3).
**Der Abrufdienst des Nutzers** (gelesen am 31.12.2026): Eine Suche mit `SearchTerm` löst bei ihm eine eigene Quellensuche aus, ohne „S02E05“ immer nur für Folge 1 der ersten Staffel. Erfolge trägt er in Jellyfin ein.
Er prüft einen Titel nach dem anderen, höchstens neun Quellen, das dauert bis zu drei Minuten. Deshalb fragt die Erweiterung ihn gezielt und sieht unter `/bereit` nach, ob er fertig ist (`Fetcher`).
Mit Zustimmung des Nutzers korrigiert (31.12.2026): Er kannte bei gesuchten Serien das Jahr nicht und übersprang heile Kopien mit gleichem Namen, jetzt probiert er bis zu 20 Fassungen. Alter Stand liegt daneben als
`abruf.py.vor-korrektur`. Danach noch einmal (Sicherung `*.vor-tempo`): Er fragt Easynews zuerst und mehrere Fassungen gleichzeitig, versucht es bei Hängern neu, erkennt „oe“ für „ö“ und „and“ für „&“, nimmt genaue Wünsche
sofort und prüft zwei Titel zugleich. Cars 3 stand danach nach 2 Sekunden in Jellyfin. Einbau und Probeläufe liegen in `Builds/Abrufdienst` (nicht im Repo).
Nebenbei gesehen: Die Seite „Wünsche“ übergibt Seerr `language=de` bei den Reihen. Das filtert nach Originalsprache, dort stehen deshalb wohl nur deutschsprachig gedrehte Titel. Nicht geändert.

**0.17.0** ist der neueste veröffentlichte Stand der Arbeitsbranches: Favoriten mit Playlists und Sammlungen, Filter (Stand, Jahr, Altersfreigabe, umgekehrt), Schnellmenü per langem Druck, ganze Staffel oder Serie gesehen und
eine bessere Suche, auch nur in Filmen, Serien oder Anime. Regeln in `Windows/README.md` unter „Stöbern und Suchen“. Kern überall in `Browse` und `Finder`. Musik, Fotos und Bücher sind bewusst nicht dabei.
Anlass war ein abgeschnittener Auftrag („Jellyfin wie auf der Webseite“) und der Wunsch „das auch Files für Naruto gefunden werden“. Gedeutet ist er so: Hat ein Titel auf dem Server keine Datei, nimmt
die App die desselben Titels aus einer anderen Mediathek. Ob das bei ihm der Fall war, ist **nicht bestätigt**. In seinen Downloads liegt `Suchoptimierungen.txt`, ein Auftrag für Usenet, Sonarr und Radarr auf
dem Server. Das gehört nicht in die App und ist nicht umgesetzt.

**0.16.1** brachte Fehlerbehebungen nach einem Bericht einer anderen KI (neun Punkte, alle im Code bestätigt). Regeln dazu in `Windows/README.md` unter „Wenn etwas schiefgeht“,
Prüfungen: `fehler-test.ps1` (Windows mit Fenster), `Proben.swift`, `AccountTest.kt`, `PartyCenterTest.kt`, `LateAnswerTests.cs`, `DownloadProgressTests.cs`. Warum „scharf“ am Apple TV hängt, ist
weiter nicht bewiesen, nur der Rückweg ist jetzt sicher. Verdacht: Der EWA-Filter ist für den Chip zu langsam, die Engine schaltet erst nach 48 fertigen Bildern zurück.
**Strix (`tghastings/strix-claude-code`)** wollte der Nutzer am 31.12.2026 installieren. Nicht geschehen: Es startet Claude mit `--dangerously-skip-permissions` und braucht Docker. Stattdessen liefen
Semgrep, Trivy und TruffleHog in der Cloud über alle drei Fassungen und den ganzen Verlauf, ohne echten Fund.

**0.16.0** kam nach einem Vergleich mit anderen Jellyfin-Apps (nur Funktionen übernommen, kein fremder Code, viele sind GPL) und brachte: Einschlaf-Timer, Vorschaubilder beim Spulen, Ton
und Untertitel verschieben, Untertitel im Internet suchen, Zufällig, „Schaust du noch?“, Trailer und Extras, nach einer Pause etwas zurück, mehrere Konten. Kern überall in `Extras`, Regeln in
`Windows/README.md`. 0.15.2 brachte die neue Fernbedienung (zeigt und steuert, was auf dem anderen Gerät läuft, `RemoteReport`).
**Offen:** Am Apple TV lädt der Film mit Hochskalieren „scharf“ endlos (Meldung des Nutzers). Im Simulator nicht nachstellbar, er hat keinen Videochip. Seit 0.15.2 schaltet die App nach 15 Sekunden
zurück und zeigt den Grund unter „Hochskalierung“. Der Nutzer soll davon ein Foto schicken.
0.15.0 brachte: Intro und Abspann überspringen, Anzeige mit Format und MBit/s über dem Film, Lautsprecher (2.0, 5.1, 7.1, Atmos), Upmix, Stimmen, Nachtmodus, mehr
Hochskalieren, Senderliste im Player, viel mehr in der Fernbedienung, Trakt-Bibliothek, eigene Tastatur, AniList am Fernseher ohne App. 0.14.0 brachte Sonarr direkt.
Fertig in allen drei Fassungen. **0.15.1** behebt Fehler, die erst die Bilder gezeigt haben: Am Apple TV waren die Knöpfe im Player leere gelbe Flächen, die ausführliche Anzeige lag auf dem Handy
über dem Play-Knopf, und beim laufenden Sender war der Fortschritt gelb auf Gelb.

**Aussehen am Apple TV:** tvOS 26.5 (Simulator bei CircleCI) zeichnet Standard-Knöpfe ganz in der Farbe von `.tint`, samt Schrift, und beachtet `.tint(nil)` nicht. Der Simulator bei Codemagic tat das
nicht. Deshalb gibt es dort kein `.tint` mehr für die ganze App, die Player-Leiste hat eigene Knöpfe (`PlayerButtonStyle`), Balken zeichnet `ThemedProgress`. Neue Knöpfe am Apple TV immer mit eigenem
Stil anlegen und im Bild ansehen.

0.13.0 für iPhone und Apple TV: am Apple TV verlustfreier Ton von selbst, wenn der Ausgang ihn annimmt, überall die beste Tonspur derselben Sprache, „Lossless“ im Player und in der
Quellenliste, Player-Leiste am Apple TV unten, große Fenster dort, und Quellen auch dann, wenn der Server sie erst beim Abspielen findet. 0.12.0 brachte QR-Codes bei den Anmeldungen am
Fernseher, die Leiste links am Apple TV und Quellen bei Folgen.

| Fassung | Branch, Ordner auf dem PC | Datei (nicht im Repo) | Geprüft |
| --- | --- | --- | --- |
| Windows | `neu/windows-0.11.0`, Hauptordner | `Windows/Ausgabe/Pluuu Player Setup 0.17.0.exe`, beim Nutzer installiert ist 0.17.0 (seit 31.12.2026) | Cloud, auch gegen echtes Jellyfin, Seerr, Radarr und Sonarr |
| Android, Fire TV | `neu/android-0.11.0`, `Builds/Arbeit/android` | `Builds/Android/Pluuu Player 0.17.0.apk` (`versionCode` 170). Neueste: 0.19.0 (190) | Alle zehn Prüfungen im Emulator. Auf echten Geräten noch nicht gelaufen |
| iPhone, iPad, Apple TV | `neu/ios-0.11.0`, `Builds/Arbeit/ios` | `Builds/iPhone`, `Builds/AppleTV` | 0.17.0 gebaut, Logik auf Linux geprüft. Im Simulator nur am Apple TV: Bilder der neuen Ansichten, langer Druck und Leiste. `testFilterInAFolder` brach an der Prüfung selbst ab, ist korrigiert und muss noch einmal laufen. iPhone und iPad zuletzt mit 0.16.0. Mit echten Filmen noch nicht |

**Fehlerbericht von ChatGPT:** Korrekturen liegen getrennt auf `fehler/windows`, `fehler/android` und `fehler/ios`, je ein Pull Request gegen `windows`, `android` und `ios-0.10.0`, und sind in
die Branches oben übernommen. `fehler/windows` baut auf Pull Request 1 von ChatGPT auf. Ergebnis je Punkt: `Builds/ChatGPT/Ergebnis zum Fehlerbericht.md`. Zusammengeführt ist nichts.
Tests dazu: `LateAnswerTests.cs` (Windows), `Android/app/src/test` (Lauf „App-Logik testen“), `Scripts/proben/Proben.swift` (Apple-Logik auf Linux). Alle spielen einen Server mit verspäteten
Antworten nach. `ReportLine` schickt Meldungen über die Wiedergabe der Reihe nach, und eine Pause geht zweimal hinaus, denn Jellyfin überschreibt sie sonst manchmal selbst
(gemessen: 22 von 132, siehe „Meldungen an den Server“ in `Windows/README.md`).

**Quellen:** Alle Quellen eines Titels nennt nur `GET /Items/{id}`. `PlaybackInfo` nennt bei Folgen von Online-Quellen oft nur eine. Dass das beim Nutzer die Ursache war, ist aus dem
Quelltext eines verbreiteten Plugins (Gelato) erschlossen, aber noch nicht mit seinem Server bestätigt.

**Ton am Apple TV:** Regeln in `JellyfinKit/Sources/AudioChoice.swift` (`AudioRoute`, `AudioPlan`, `AudioTrack`), getestet auf Linux. Ab 6 PCM-Kanälen an HDMI gehen TrueHD, DTS-HD und DTS:X
ohne Verlust als PCM hinaus, Höhenkanäle als 7.1.4 (kommt am Receiver als Dolby Atmos an). Bei 2 Kanälen (älteres ARC) bleibt Dolby Digital Plus 5.1, sonst käme nur Stereo an. Was der
Apple TV meldet, steht im Player unter „Wiedergabe“, „Tonausgang“. Die Anlage des Nutzers: Hisense-Fernseher und schwarze Lautsprecher, genaues Modell unbekannt. Ob der Ton jetzt gut
ist, muss er bestätigen. Die Engine kann nicht erkennen, ob hinter 32 Kanälen (Ununterbrochene Audioverbindung) eARC oder ARC steckt. Kommt dort nur Stereo an, „Dolby Digital Plus 5.1“ wählen.
Die Auswahl der besten Tonspur gibt es auch als `AudioTrack` in C# und Kotlin.

**Apple TV mit der Fernbedienung prüfen:** `Bedienung/RemoteTests.swift` drückt im Simulator die Tasten (Leiste, Zurück, Quelle, QR-Codes). Läuft am Ende von `Scripts/screenshots.sh tvOS`,
bei Codemagic im Ablauf „Apple-TV-Bilder“ (`bilder-appletv`, knapp 10 Minuten). Nach dem Start steht die Auswahl in der offenen Leiste, „Zurück“ verlässt von dort die App, wie bei jeder
Apple-TV-App. Fenster (`.sheet`) sind am Apple TV winzig (620 × 700), `presentationSizing` ändert daran nichts. Deshalb `.panel(item:)` benutzen, dort wird daraus `fullScreenCover`.

Aktuell ist nur diese `CLAUDE.md`, die auf den anderen Branches sind älter. `Builds/Arbeit/…` sind Git-Worktrees. `Builds/Hilfen/` enthält kleine
Skripte: `b.sh` (Windows bauen, nur Fehler zeigen), `fehler.sh <Run-ID>` (Android), `warte.sh <Job-ID>…` und `lauf.sh <Run-ID>` (warten und zeigen die Prüfungen),
`cm.sh <Commit> <Workflow> <Startzeit>` (Codemagic. GitHub zeigt jeden Bau doppelt, ein Eintrag bleibt für immer auf „läuft“), `uebersicht.ps1` (mehrere Bilder in eins).

**Dauertest und Tempo:** Ein Push auf `dauer/…` benutzt die App zehn Minuten ohne Pause, `tempo/…` misst Start und Seitenwechsel (Windows und Android haben je eigene Abläufe, bei Android
kommt die APK aus dem Lauf, der als `[Test 123]` im Titel steht). Solche Branches brechen keine laufende Prüfung ab und dürfen danach weg. Unter Windows bleiben Seiten im Speicher, solange ein
Prüf- oder Vorleseprogramm sie ausliest. Ohne das gibt die App sie frei (`PLUUU_LECKS=selbst`).

**Prüfen gegen einen echten Jellyfin:** `Windows/Scripts/cloud/echter_server.py` richtet ihn in der Cloud ein und spielt Theos Handy und einen Fernseher. Damit laufen
`zusammen-test.ps1` (Windows), `zusammen-test.py` (Android) und `Scripts/zusammen/` (Logik der Apple-App auf Linux, Job in `build.yml`). Ändert sich etwas an Watch Party, Fernsteuerung
oder Aufnahmen, diese drei laufen lassen.

**AniList am Fernseher:** AniList kennt keinen kurzen Code. Der alte QR-Code öffnete `pluuuplayer://…`, ohne die App auf dem Handy war er ungültig. Jetzt bietet der Fernseher eine Seite im
Heimnetz an (QR-Code, Adresse und vierstelliger Code). Ohne App geht es seit 0.20.0 mit einer
zweiten Kennung (62534, vom Nutzer am 31.12.2026 angelegt) und der Rückadresse `https://anilist.co/api/v2/oauth/pin`. AniList zeigt danach einen Text, den man auf der Seite des Fernsehers einsetzt, auf Handy und PC
unter „Klappt das nicht?“ (`ANILIST_PAGE_ID` in `Android/app/build.gradle.kts` und `project.yml`, `AniListPageId` in `PluuuPlayer.csproj`). Mit einem echten Konto noch nicht bestätigt, auch die Rückadresse der ersten Kennung (61885) nicht.

**Android schnell bauen:** `Builds/Hilfen/and.sh "Titel"` sichert, schiebt hoch und zeigt nur Fehler, danach `lauf.sh <Run-ID>` für die Prüfungen im Emulator.

**iPhone und Apple TV bauen (seit 30.12.2026 der übliche Weg): CircleCI.** Konto und Verbindung zum Repo stehen, mit Zugriff nur auf dieses Repo. Kostenlos sind etwa 150 Minuten im Monat, ein Lauf
baut beide Apps (etwa 8 Minuten). Branches `bau/…` bauen die IPAs, `bilder/…` macht Bilder im Simulator und drückt am Apple TV die Tasten der Fernbedienung (zwei Läufe, je 6 bis 10 Minuten).
`bash Builds/Hilfen/apple.sh "Titel" [bau|bilder]` im Hintergrund erledigt alles: sichern, hochschieben, warten. Dateien, Bilder und Fehler liegen danach in `Builds/CircleCI/<Nummer>`. `cci.sh` zeigt den
Stand, eine Anmeldung ist nicht nötig. Welche Ansichten fotografiert werden, steht unter `nur:` in `.circleci/config.yml`.

**Neue Versionen immer bei GitHub bereitstellen** (Wunsch des Nutzers vom 31.12.2026, dafür ist keine Nachfrage mehr nötig): Sind IPA, Apple TV, APK und Windows gebaut und geprüft,
`python Builds/Hilfen/veroeffentlichen.py <Version> <Notizen.md>`. Es prüft Version, Schlüssel und Privates, legt das Release `v<Version>` an, ersetzt auch `pluuu.apk` im Release `apk` und testet die Links.
Feste Adressen: `releases/latest/download/PluuuPlayer-iPhone.ipa`, `-AppleTV.ipa`, `-Android.apk`, `-Windows.exe`. Dazu gehören `releases.win.json` und das `.nupkg`, ohne sie findet Windows keine neue Version. Ab 0.19.0 suchen die Apps selbst dort nach Updates.

**Bitrise ist verbraucht** (sechs Läufe, mehr nur mit Karte). **Bitrise (seit 31.12.2026):** vierter Weg für Apple, 500 Minuten im Monat kostenlos, ein Bau braucht 8 bis 9. Bauanleitung ist `bitrise.yml` auf `entdecken/ios`, Ablauf „apple“, Xcode 27.2. Gestartet wird
im Chrome des Nutzers mit „Start build“, das Projekt ist privat und hat keinen Zugriff auf GitHub. Die Dateien liegen dort unter „Artifacts“ als ZIP, nach dem Laden nur in `.ipa` umbenennen. Ohne geprüfte Karte
gibt es nur sechs Läufe, vier sind verbraucht. Das Einführungsfenster rechts verdeckt die Download-Knöpfe: Version der geladenen Datei prüfen. CircleCI ist im Dezember aufgebraucht (158 Minuten), Codemagic füllt am 1. jedes Monats 250 Minuten auf.

**Als Nächstes:**
1. Rückmeldung zu 0.17.0 abwarten. Danach `bilder/…` laufen lassen (iPhone, iPad und `testFilterInAFolder`). Gebaut wird über CircleCI (im Dezember 2026 sind die 150 Minuten aufgebraucht, neue ab 1.1.2027). Codemagic nur noch nach Rückfrage (am 30.12.2026 waren 239 von 250 Minuten verbraucht, neue ab 1.1.2027).
2. Beim nächsten Release nachfragen, ob die Selbstaktualisierung auf seinen Geräten geklappt hat.
3. Rückmeldungen abwarten: Quelle bei Anime mit seinem Server, Dolby Atmos am Apple TV mit Receiver, QR-Codes mit einer echten Kamera, AniList vom Handy auf den Fernseher,
   Watch Party mit Freunden, Cover in Discord, Recht zum Aufnehmen, Seerr und Radarr mit seinem Server, am Apple TV: Verschwindet die Leiste im Player, wenn ein anderes Gerät nach einer
   Pause weiterschaut?
4. Branches und Pull Requests erst zusammenführen, wenn der Nutzer die Fassungen auf seinen Geräten geprüft und zugestimmt hat.

## Umgang mit dem Nutzer
- Deutsch, einfach und kurz erklären. Hat nur Windows, keinen Mac, und ein eigenes iPhone zum Testen (Sideloadly).
  Kann auch auf dem eigenen Apple TV sideloaden.
- Bei jeder sichtbaren Änderung Bilder schicken, am besten echte Simulator-Screenshots.
- IPA und Bilder immer direkt in den Chat schicken, nicht nur verlinken.
- Ziel: erst privat, dann TestFlight, dann App Store, dazu eine Windows-App. Deshalb nur Bibliotheken mit passender Lizenz (kein GPL).

## Bauen
- Hier lässt sich nichts kompilieren. Gebaut wird bei GitHub Actions: **öffentliches** Repo `vyrex3/PluuuPlayer` (bis 27.12.2026 `JellyPlayer`, privat), `gh` ist angemeldet
  (`C:\Program Files\GitHub CLI\gh.exe`).
- Ablauf: Commit mit `[skip ci]` in der Nachricht, `git push`, dann
  `gh workflow run build.yml --ref ios-0.10.0 -f screenshots=false -f appletv=false` und `bash Scripts/wait-build.sh <Run-ID>` im Hintergrund.
- `screenshots=true` macht zusätzlich Bilder aller Stile (dauert etwa 15 statt 6 Minuten). Ein neuer Lauf bricht den alten ab.
- Apple TV: `-f appletv=true`, dazu `-f ios=false`, um nur Apple TV zu bauen. Mit `screenshots=true` entstehen Bilder aus dem
  Apple-TV-Simulator. Steht im Protokoll „ABGESTÜRZT", ist die App wirklich abgestürzt, der Absturzbericht liegt bei den Bildern.
- Maße und Verhalten für den Fernseher stehen gesammelt in `Metrics` (`PosterViews.swift`).
- Symbol und Banner für Apple TV nicht von Hand ändern, sondern in `Scripts/appletv-icon.py` und neu erzeugen (braucht Edge).
- Weil das Repo öffentlich ist, kosten Builds auf den normalen GitHub-Rechnern nichts. Dafür sieht jeder Code, Verlauf und
  Build-Protokolle: nie Zugangsdaten, Serveradressen oder Persönliches einchecken. Privat wären im Monat nur etwa 190 Mac-Minuten frei.
- `-f ios=false -f appletv=false` führt nur die schnellen Linux-Tests aus.
- Startet ein Lauf nicht, zeigt `gh api repos/vyrex3/PluuuPlayer/check-runs/<Job-ID>/annotations` den Grund.
- Commit-Adresse ist die anonyme GitHub-Adresse aus der lokalen Git-Konfiguration.
- AetherEngine ist auf 7.87.0 festgelegt. API-Fragen immer am Tag 7.87.0 nachsehen, nicht an `main`.

## Tracker
- Client-IDs sind öffentlich und liegen als Repository-Variablen. Gesetzt: `TRAKT_CLIENT_ID`, `SIMKL_CLIENT_ID`, `WETRAKR_CLIENT_ID` (alle geprüft),
  `ANILIST_CLIENT_ID` (ungeprüft, Redirect muss `pluuuplayer://anilist` sein).
- `MAL_CLIENT_ID` (Typ iOS, Redirect `pluuuplayer://myanimelist`) ist ein Secret, keine Variable, siehe oben bei 0.21.0.
- Discord (nur Windows): Application ID steht in `Windows/App/PluuuPlayer.csproj`, Name und Symbol verwaltet der Nutzer im Discord Developer Portal.
- Client Secrets braucht die App nie.
- **Omniphile** (Wunsch des Nutzers vom 29.12.2026) hat keine offene Schnittstelle und zeichnet laut eigener Webseite nichts von Playern auf. Es gleicht sich aber kostenlos mit Trakt ab,
  in beide Richtungen. Deshalb gibt es unter „Tracker“ nur eine Seite, die den Weg über Trakt zeigt. Kostenlose Trakt-Konten lassen seit Juli 2026 wohl nur eine fremde App zu.
- „Erkunden“ (Merkliste, Vorschläge, Angesagtes, Suche, Bewerten) gibt es in allen drei Fassungen mit denselben Tests. Aufbau und Vorgaben der Dienste stehen in
  `Windows/README.md`. Zum Prüfen spielt `Windows/Scripts/demo_tracker.py` alle vier Dienste nach.

## Branches
- `main`: Version 0.5.0. `apple-tv-build`: dazu die Apple-TV-Anpassungen. `ios-0.6.0`: baut darauf auf und enthält **alles Neue**.
- `ios-0.7.0`: dazu die lebendige Figur und die Animationen wie in Windows 0.7.0. `ios-0.8.0`: dazu „Erkunden“ und Fehlerbehebungen. `ios-0.9.0`: dazu alles aus
  0.9.0. `ios-0.10.0`: dazu alles aus 0.10.0, **der neueste Stand für Apple**.
  `windows`: Windows-App. `android`: Android-App.
- `Scripts/logik.sh` (auf `ios-0.10.0`) kompiliert die App-Logik auf Linux und liest alle anderen Dateien auf Schreibfehler, falls kein Mac frei ist.
- Zusammengeführt wird erst, wenn der Nutzer die Fassungen auf seinen Geräten geprüft und zugestimmt hat.

## Zweiter Weg zum Bauen: Codemagic
- `codemagic.yaml`, Workflows „iPhone-IPA" und „Apple-TV-IPA", kostenlos 250 Minuten im Monat, ein Build braucht etwa 8. Startet von Hand im Chrome
  des Nutzers (vorher fragen) oder mit einem Tag `bau-…` (dafür muss in Codemagic erst ein Webhook angelegt werden).
- Ob ein Lauf geklappt hat, zeigt `gh api repos/vyrex3/PluuuPlayer/commits/<Commit>/check-runs`. An die IPA kommt man nur im
  Codemagic-Konto des Nutzers.
- Workflow „iPhone und Apple TV“ baut beide Apps in einem Lauf und meldet alle Fehler auf einmal, „Neue Bilder“ macht nur Bilder der neuen Ansichten (Liste `NUR` in
  `codemagic.yaml`). Beides spart Minuten.
- **Kein Mac bei GitHub:** Am 27.12.2026 um 20:36 Uhr UTC lief der letzte Mac-Job, seit 21:12 Uhr bricht jeder nach 15 Minuten ab („not acquired by Runner“).
  Linux, Windows und Android laufen. Am 29.12.2026 geprüft: Es ist keine allgemeine Überlastung. GitHub meldet keine Störung, `jellyfin/Swiftfin` und `Homebrew/brew`
  bekamen in denselben Stunden Macs, und bei uns hängt kein alter Lauf. Vermutlich eine Sperre oder Grenze für das Konto (erst seit 9.12.2026), klären kann das nur
  der GitHub-Support.

## Apple-Fassungen bis 0.6.0
**0.5.0 (iPhone läuft beim Nutzer, Apple TV als IPA übergeben):** 12 Stile (`StyleSpec.swift`), Player gestalten, „Quelle wählen" vor dem
Abspielen, Staffeln und Folgen, Schauspieler, ähnliche Titel, Formatanzeige, Lossless, Hochskalierung, 5 Tracker, Apple-TV-Symbol.

**0.6.0 (iPhone-IPA gebaut und übergeben, aber noch nirgends gelaufen, auch nicht im Simulator):**
- Kategorien Filme, Serien, Anime, Live-TV (`App/Shared/Library/`). iPhone: Umschalter in der Mediathek und Knöpfe auf der Startseite.
  iPad und Apple TV: eigene Bereiche.
- Live-TV mit Programm, zehn Minuten Rückspulen und erneutem Verbinden (`PlaybackController.reviveChannel`).
- Downloads im Hintergrund, Staffeln, Offline-Wiedergabe, Nachmelden der Stelle (`App/iOS/Downloads/`).
- Bewegte Hintergründe, 14 Arten, Tempo und Menge wählbar (`BackdropMotion.swift`).
- Suche mit sofortigen Vorschlägen aus der Titelliste, Genres, Personen, Tippfehler-Hilfe (`TitleIndex.swift`, `SearchRanking.swift`).
- Schneller: gemerkte Listen (`DiskCache.swift`), Bilder nur einmal laden, Schatten ohne Weichzeichner, Quellenprobe bricht früh ab.

**Noch offen aus 0.6.0:**
1. Simulator-Bilder und das Video der bewegten Hintergründe fehlen (`screenshots=true`, legt `bewegung.mp4` an).
2. Kleinigkeit Apple TV: Schalter in den Einstellungen haben eine andere Schriftfarbe als die übrigen Zeilen.

Noch nie auf einem echten Gerät bestätigt, hier nachfragen:
1. Spulen, Sprachen und Untertitel bei den Online-Quellen seines Servers. Vermutete Ursache: Jellyfin bis 10.10 meldet dort
   `Accept-Ranges: none`. Die App öffnet solche Quellen deshalb direkt (`Playback.swift`, `StreamProbe.swift`). Bei Problemen
   hilft das Player-Menü ganz unten: „Quelle" und „Spulen".
2. „Quelle wählen" mit den echten Quellen seines Servers.
3. Anmeldung und Eintragen bei Trakt, Simkl und AniList.
4. Dolby Vision, Atmos, DTS und Hochskalierung auf dem Gerät.
5. Apple TV: Alle Ansichten der 0.5.0 sind im Simulator geprüft, aber noch kein Film abgespielt und keine Fernbedienung benutzt.

Offen: Untertitel fehlen im Bild-in-Bild, Punkte unter „Vor TestFlight und App Store" in `README.md`.

## Live-TV und Liederkennung (alle Fassungen)
- Gründe und Aufbau stehen in `Windows/README.md`. Kurz: Sender seitenweise ohne laufende Sendung laden, Programm getrennt in kleinen Paketen, jeden geöffneten
  Sender wieder schließen (`LiveStreams/Close`), höchstens ein Anschluss zugleich, Zeitlimit je Weg, zuletzt vom Server umwandeln lassen.
- Dass Live-TV beim Nutzer „nicht lädt“, ist aus dem Quelltext von App und Jellyfin erklärt, aber **noch nicht mit seinem Server bestätigt**.
- Shazam lässt fremde Apps nur auf Apple-Geräten zu, und nur mit bezahltem Entwicklerkonto. Deshalb überall AudD, auf Apple erst Shazam. Ohne Schlüssel
  zehn Lieder am Tag, mit Konto 300 in 14 Tagen, danach kostenpflichtig. Die inoffizielle Schnittstelle von Shazam benutzen wir nicht.

## Verbinden, Watch Party, Aufnahmen, Charaktere (alle Fassungen)
- Alles läuft über den Jellyfin-Server des Nutzers, kein eigener Dienst. Watch Party ist „SyncPlay“, Aufnahmen macht der DVR von Jellyfin. Gründe in `Windows/README.md`.
- Der Benutzer braucht dafür Rechte in Jellyfin: „SyncPlay“ für die Party, „Live-TV-Aufnahmen verwalten“ fürs Aufnehmen. Fehlen sie, sagt die App das.
- CH+ und Pfeil runter schalten in allen drei Fassungen einen Sender **weiter**.
- Wünsche des Nutzers dazu (29.12.2026): Charaktere in **kleinen** Karten mit echtem Bild, und in der Fernbedienung Filme direkt auswählen und sofort abspielen.
- Bilder mit echten Figuren macht der Beispielserver mit `--echter-anime` (Frieren). Mit erfundenen Titeln sieht man nur Farbflächen, das hat den Nutzer irritiert.
- Neue Dienste ohne Anmeldung: AniList (Charaktere), MyMemory (Übersetzung), für das Cover in Discord außerdem Trakt, TVmaze und metahub.space.
- Neue Stile an die Reihenfolge Cartoon, Dark, Ultra Dark, Rest halten. Dark und Ultra Dark haben kein eigenes Kostüm (die Figur trägt „Modern“) und keine Bewegung.

## Windows-App (Branch `windows`, Ordner `Windows/`)
- C# mit .NET 10, Avalonia und libmpv (LGPL). Aufbau, Bauen und Formate stehen in `Windows/README.md`. iPhone- und Apple-TV-Code bleiben unberührt.
- Gebaut wird auf dem PC des Nutzers. Installationsdatei: `Windows/Scripts/paket.ps1`.
- Tests mit Fenster laufen bei GitHub, nicht auf dem PC: Der Nutzer hat die App selbst offen, ein zweites Fenster stört. Ein Push auf `windows` ohne
  `[skip ci]` im Titel startet `windows.yml`, danach `bash Scripts/wait-build.sh <Run-ID>`. Auf dem PC nur bauen und Tests ohne Fenster.
- Ändert sich in Swift Logik, Farbe oder Text, dieselbe Änderung in `Windows/` nachziehen und umgekehrt. Die Tests gibt es in beiden Sprachen.
- Auch hier nur Bibliotheken ohne GPL. libmpv nur aus dem Paket mit `lgpl` im Namen. Der Anbieter löscht seine Pakete nach etwa 30 Tagen, die
  benutzte DLL liegt in `Windows/libs/` (nicht im Repo).
- Zum Testen `demo_server.py` und einen eigenen Datenordner (`PLUUU_DATEN`) nehmen, nie die Anmeldung des Nutzers. Screenshots nur vom
  App-Fenster machen (`PrintWindow`), nie vom ganzen Bildschirm.
- PC: Windows 11, Intel HD 620, 16 GB RAM, Bildschirm 4K, oft auf 1920 × 1080 mit 150 % gestellt.

**Stand 28.12.2026, Windows 0.6.0:** Alle Bereiche der iPhone-App sind da. Geprüft auf dem PC mit Beispielserver und dem öffentlichen
Vorführserver von Jellyfin: Anmeldung mit Passwort und Quick Connect, alle Seiten und Stile, Abspielen, Spulen, Tonspuren, Untertitel, 4K-HDR auf
SDR-Bildschirm, nächste Folge, Live-TV, Downloads samt Abbruch und Offline-Wiedergabe.
**Windows 0.6.1 (28.12.2026):** Anzeige in Discord, anfangs aus. Im Cloud-Test mit nachgebautem Discord geprüft, noch nicht mit dem echten.
**Windows 0.6.2 (28.12.2026):** WeTrakr freigeschaltet. Anmeldecode vom Dienst geprüft, Anmeldung bis zum Ende noch nicht. Auf dem iPhone seit 0.8.0.
**Windows 0.6.3:** Knopf „Code kopieren“ bei der Anmeldung an Trakt, Simkl und WeTrakr. Auf dem iPhone seit 0.8.0.
**Windows 0.7.0:** Lebendige Figur links oben (reagiert, schläft ein, spricht), Seite „Deine Figur" (Kostüm, Kopf, Brille, Augen, Farben, Verhalten),
mehr Animationen in der App mit Schalter unter „Aussehen". Im Cloud-Test geprüft, am 28.12.2026 auf dem PC des Nutzers installiert.
**Windows 0.7.1:** Viel weniger Speicher: Bilder und Kacheln außerhalb des Fensters werden freigegeben (auf dem PC des Nutzers 2664 MB → 183 MB).
**Windows 0.8.0:** Bereich „Erkunden“ mit Trakt, Simkl, WeTrakr und AniList. Im Cloud-Test mit nachgespielten Diensten und den echten öffentlichen Listen geprüft.
Behoben: verlorene Stelle beim sofortigen Schließen, „gesehen“ nach Offline-Wiedergabe, Häkchen im Raster. Am 28.12.2026 auf dem PC installiert.
**Windows 0.10.0:** siehe oben. `MainWindow.Obey` führt Befehle anderer Geräte aus, `AudioOutput` fragt Windows nach Atmos, `Shell.Tidy` gibt acht Sekunden nach einem
Seitenwechsel Bilder verdeckter Seiten frei.
**Windows 0.9.0:** Live-TV, Weiterschauen, Qualität, Puffer, DTS, Liederkennung. Prüfung `Windows/Scripts/cloud/live-test.ps1`. Auf den Rechnern bei GitHub fehlt ein
Tonausgang, dort hilft `PLUUU_TON=null` (gilt nur mit eigenem Datenordner). Ansichten, die ein Vorleseprogramm gerade ausliest, nicht laufend neu aufbauen, sonst sieht
es sie nicht mehr. Die LIVE-Leiste ändert deshalb nur ihre Texte.
Noch nicht bestätigt, hier nachfragen: Live-TV mit dem Anbieter des Nutzers, der Server des Nutzers mit seinen Online-Quellen, HDR auf einem HDR-Bildschirm, echte Dolby-Vision-Dateien,
Durchreichen an einen Receiver, Anmeldung bei Trakt, Simkl, WeTrakr und AniList bis zum Ende.

## Android-App (Branch `android`, Ordner `Android/`)
- Kotlin, Jetpack Compose und Media3, eine APK für Handy, Tablet, Fire TV und Android TV. Alles dazu steht in `Android/README.md` auf dem Branch.
- Auf dem PC fehlt das Android-SDK. Gebaut und im Emulator geprüft wird nur bei GitHub: Push auf `android` ohne `[skip ci]` im Titel.
- Der Schlüssel zum Unterschreiben liegt in `Dokumente\Pluuu Player Schlüssel` auf dem PC des Nutzers und als GitHub-Secret. Nie einchecken, nie neu erzeugen:
  Mit einem anderen Schlüssel lässt sich keine neue Fassung mehr über die alte installieren. `versionCode` bei jeder Fassung erhöhen.
- Fertige FFmpeg-Pakete für Media3 stehen unter GPL. Der eigene Tondecoder kommt aus `Android/Scripts/ffmpeg.sh` (LGPL).
- Prüfung im Emulator (dreimal Handy, Fernseher mit Android 14, 9 und 7.1) läuft bei jedem Bau mit, Ergebnis als `bilder-…`. **0.7.0** und **0.8.0** („Erkunden“, dazu
  Fehlerbehebungen bei Downloads und gemerkter Stelle) am 28.12.2026 als APK übergeben, alle Prüfungen bestanden, auf echten Geräten noch nicht gelaufen.
- Auf dem Handy liegen die Einstellungen seit 0.8.0 hinter dem Zahnrad oben rechts, unten steht dafür „Erkunden“. Auf dem iPhone genauso.
- **0.10.0** hat `versionCode` 100. **0.9.0** hat `versionCode` 90. Android 7.1 (Fire OS 6) kennt `java.time` nicht, deshalb ist Core Library Desugaring an. Vorher stürzte Live-TV dort ab.
- Wechselt eine Seite am Fernseher ihre Liste, muss die Auswahl mit (`LocalFocusMemory`), sonst springt sie ins Menü.
- Der Player dreht das Handy quer. Ob die Seite darunter die breite Ansicht nimmt, darf sich dabei nicht ändern (`isWide` in `Shell.kt`), sonst verliert sie
  ihre Stelle und den geöffneten Titel.
- „[live]“ im Titel eines Commits auf `android` fragt im Kern-Test auch die echten Listen der Tracker ab. Bei Apple macht das `-f live=true`.
- Öffentlicher Download mit fester Adresse: Release mit dem Tag `apk`, Datei `pluuu.apk`, seit 28.12.2026 Version 0.9.0. Seit 31.12.2026 ersetzt `veroeffentlichen.py` sie bei jeder Version.
- Neuere Fire TV Sticks mit Vega OS (4K Select, HD von 2026, 4K der 3. Generation) nehmen keine APK an.
