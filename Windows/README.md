# Pluuu Player für Windows

Jellyfin-Player für Windows 10 und 11 (64 Bit). Aussehen, Texte und Logik sind dieselben wie in der iPhone-App, der Code ist eigenständig
in C# geschrieben, denn SwiftUI und AetherEngine laufen nicht unter Windows.

## Aufbau

| Ordner | Inhalt | Vorlage |
| --- | --- | --- |
| `JellyfinKit/` | Verbindung zum Server, Reihenfolge der Quellen, Suche | `JellyfinKit/Sources/` |
| `TrackerKit/` | Trakt, Simkl, WeTrakr, AniList, MyAnimeList, Anzeige in Discord | `JellyfinKit/Trackers/`, Discord nur hier |
| `App/Core/` | Zustand der App, Einstellungen, Downloads, Bilder | `App/Shared/`, `App/iOS/Downloads/` |
| `App/Design/` | Stile, Farben, Formen, Muster, bewegte Hintergründe | `App/Shared/Design/` |
| `App/Views/` | Fenster und Seiten | `App/Shared/Views/`, `App/Shared/Library/` |
| `App/Player/` | libmpv, Wiedergabe, Bedienung | `App/Shared/Player/`, `App/iOS/PlayerControls.swift` |
| `Tests/` | Dieselben Prüfungen wie in Swift | `JellyfinKit/Tests/` |

- Oberfläche: [Avalonia](https://avaloniaui.net) (MIT). Es gibt keine XAML-Dateien. Ansichten bauen sich in `Build()` aus ihrem Zustand, wie ein
  `View` in SwiftUI, und lesen das Design über `Look.ThemeProperty` aus ihrer Umgebung.
- Player: [libmpv](https://mpv.io) in der **LGPL-Fassung**. Sie zeichnet in eine eigene Fläche im Fenster (`VideoHost`). Darüber kann Windows im
  selben Fenster nichts zeichnen, deshalb liegt die Bedienung in einem zweiten, durchsichtigen Fenster, das mitwandert (`PlayerView`).
- Aufrufe an libmpv vom Thread der Oberfläche nur asynchron, sonst können sich beide gegenseitig blockieren.

## Bauen

Nötig ist nur das .NET SDK 10 (`winget install Microsoft.DotNet.SDK.10`), kein Visual Studio.

```powershell
powershell -ExecutionPolicy Bypass -File Windows\Scripts\get-libmpv.ps1   # einmalig: holt libmpv
dotnet run --project Windows\App -c Release                              # App starten
dotnet run --project Windows\Tests                                       # Tests
powershell -ExecutionPolicy Bypass -File Windows\Scripts\paket.ps1        # Installationsdatei nach Windows\Ausgabe
```

## Ausprobieren ohne eigenen Server

`python Windows\Scripts\demo_server.py --videos ORDNER` startet einen Beispielserver mit erfundenen Titeln, Passwort `test`. `--bremse` und `--langsam`
stellen schlechte Leitungen nach. Umgebungsvariablen für Tests: `PLUUU_DATEN` legt einen eigenen Datenordner fest, `PLUUU_PROTOKOLL=1` zeigt die
Meldungen von libmpv. Einen echten Jellyfin mit freien Filmen gibt es unter `https://demo.jellyfin.org/stable` (Benutzer `demo`, ohne Passwort).

## Prüfen auf einem Cloud-Rechner

Ein Push auf `windows` **ohne** `[skip ci]` im Titel startet `.github/workflows/windows.yml`. Der Lauf baut die App bei GitHub, bedient sie dort mit
Beispielserver und nachgebautem Discord und legt Bilder und Mitschrift als `windows-ergebnis` und `windows-live` ab. So geht auf dem eigenen PC kein zweites Fenster auf.
Die Skripte dazu liegen in `Scripts/cloud/`. `live-test.ps1` prüft Live-TV, Qualität, DTS, Weiterschauen und Liederkennung. Auf dem Rechner bei GitHub fehlt ein
Tonausgang, deshalb setzt es `PLUUU_TON=null`. Der Beispielserver hat dafür schwierige Sender: „Sport Direkt“ lässt sich nie öffnen, „Kinderwelle“ schweigt, und
es gibt nur einen Anschluss. `--sender 5000` erfindet weitere, `/sender-offen` zeigt, welche belegt sind.

`zusammen-test.ps1` holt dagegen einen **echten Jellyfin**. `echter_server.py` richtet ihn ein (Filme, Serie, drei Sender mit Programm) und spielt daneben zwei Geräte:
„Theos Handy“ für die Watch Party und „Wohnzimmer TV“ zum Steuern. Befehle nimmt es unter `http://127.0.0.1:8099` an. Dieselbe Datei benutzen die Prüfungen von
Android (`zusammen-test.py`) und Apple (`Scripts/zusammen/`). Der Arbeitsordner darf nicht unter `%TEMP%` liegen: Dort ist der Pfad abgekürzt, und Jellyfin findet nichts.

`player-test.ps1` prüft das Fenster im Player und die Wünsche. Seerr, Radarr und Sonarr spielt dabei `demo_wishes.py` nach (`demo_server.py --wuensche`, Schlüssel `demo-key`).
Der Job „Wünsche an echtes Seerr, Radarr und Sonarr“ richtet alle drei wirklich ein und prüft die Logik auf Linux dagegen (`Scripts/cloud/wuensche/`).

Einige Prüfungen laufen nur auf eigenen Branches. `tempo/…` misst Start und Seitenwechsel (`tempo-test.ps1`). `dauer/…` startet drei:
- `dauer-test.ps1` benutzt die App zehn Minuten ohne Pause, mit `[kurz]` im Titel des Commits nur vier.
- `fehler-test.ps1` lässt den Beispielserver Fehler melden (`/stoerung?weg=Episodes&status=503`, `weg=*` lehnt jede Anmeldung ab) und prüft, was die App dann zeigt.
- `tasten-test.ps1` prüft die Tasten im Player. `tasten.log` zeigt, wo jede Taste ankam. Avalonia hat eigene Fensterknöpfe: Springt die Auswahl dorthin, erreicht keine Taste mehr die App.
  Deshalb setzt `Ui.TakeKeys` sie beim Öffnen und Schließen des Players selbst.
- `leck-test.ps1` lässt die App alles selbst öffnen und schließen (`PLUUU_LECKS=selbst`) und liest aus einem Speicherabbild, wer eine geschlossene Ansicht noch festhält.

## Fenster im Player

- Ein Knopf öffnet neben dem Film Folgen, Kapitel, Info, Charaktere und Quelle (`App/Player/PlayerPanel.cs`). Tasten: E, C, I und Q, Bild hoch und runter springt durch die Kapitel.
- Kapitel kommen vom Server, sonst aus der Datei, sonst gibt es feste Abschnitte von fünf oder zehn Minuten (`JellyfinKit/Chapters.cs`). Die Zeitleiste zeigt nur echte Kapitel.
- Ein Wechsel der Quelle bleibt an derselben Stelle, ein Wechsel der Folge gilt in der Watch Party für alle.
- **Alle Quellen** stehen nur auf der Seite des Titels (`GET /Items/{id}`). `PlaybackInfo` nennt mit `MediaSourceId` immer nur diese eine, und manche Plugins für
  Online-Quellen nennen bei Folgen auch sonst nur die erste. Deshalb fragt die App zuerst dort (`JellyfinClient.Versions`), in allen drei Fassungen.

## Intro, Anzeige, Ton und Hochskalieren

- **Intro und Abspann:** `GET /MediaSegments/{id}` ab Jellyfin 10.10 (braucht ein Plugin, das die Stellen findet), davor `/Episode/{id}/IntroSkipperSegments`. Weiß der Server nichts, helfen die
  Namen der Kapitel (`JellyfinKit/Skip.cs`). Reicht der Abspann bis ans Ende, heißt der Knopf „Nächste Folge“. In der Watch Party springt nichts von selbst.
- **Anzeige über dem Film** (Taste D, klein oder ausführlich): Bild, Ton, Datei, Datenrate, Netz und Weg. Die Zahlen kommen aus libmpv (`PlaybackController.Facts`), einmal in der Sekunde.
- **Lautsprecher und Klang** (`JellyfinKit/AudioShape.cs`): 2.0, 5.1 und 7.1 über `audio-channels`, Upmix mit dem Filter `surround`, Stimmen lauter über den Center, Nachtmodus mit `acompressor`.
  Dafür muss die App den Ton als PCM haben, durchreichen geht dann nicht.
- **Hochskalieren:** Lanczos, Anime4K, „Filme und Serien, scharf“ (`ewa_lanczos4sharpest` und der eigene Shader `Pluuu_Schaerfe.glsl`). NVIDIA RTX Video und Intel Video rechnen im Treiber
  (`d3d11vpp`). Fehlt die Karte, sagt die App das und nimmt Lanczos. Mit einer echten RTX-Karte ist das noch nicht geprüft, die Rechner bei GitHub haben keine.
- **Fernbedienung fragt das Gerät selbst (ab 0.15.2):** Der Server weiß oft nicht, was dort wirklich läuft, vor allem bei Online-Quellen. Deshalb schickt die Fernbedienung `frage=<eigene Gerätekennung>`,
  und das Gerät antwortet mit einem `RemoteReport` (JSON, Kopf `pluuu-antwort`): Bild, Ton, Datei, Weg, Tonspuren, Untertitel, Kapitel, Qualität, Tonausgabe. Umgestellt wird mit `tonspur=`, `untertitel=`,
  `qualitaet=` und `ton=`. Die Namen sind in C#, Kotlin und Swift gleich, siehe `RemoteReport`, `PluuuOrder` und `RemoteState`. Kann ein Gerät etwas nicht, steht der Grund in der Zeile, statt dass sie fehlt.
- **Hochskalieren aus der Ferne (0.20.0):** Jede Plattform hat andere Arten. Deshalb schickt das Gerät seine Liste in `RemoteReport.upscaling` mit, zurück kommt `hochskalieren=<Kennung>`. Am Apple TV merkt
  sich die App die Wahl erst, wenn der Film 25 Sekunden damit läuft, sonst hinge jeder weitere Film beim Start.
- **Tonausgabe aus der Ferne:** Eigene Befehle lässt Jellyfin nicht durch. Deshalb schickt die Fernbedienung eine `DisplayMessage` mit dem Kopf `pluuu-befehl` und dem Text `ton=Surround51`.
  Das verstehen nur Pluuu Player ab 0.15.0.
- **Trakt-Bibliothek** (`TrackerClient.Library`): Merkliste, Sammlung, Gesehenes, Bewertungen und eigene Listen, nacheinander geladen, denn Trakt begrenzt die Anfragen.

## Neu in 0.16: Komfort im Player (alle Fassungen)
Kern in `Extras` (C#, Kotlin, Swift, gleiche Tests). Die Ideen stammen aus dem Vergleich mit anderen Jellyfin-Apps, der Code nicht.
- **Vorschaubilder beim Spulen:** Jellyfin nennt sie `Trickplay`, viele kleine Bilder liegen als Kacheln in großen. Der Server muss sie erst erzeugen (Einstellungen der Mediathek). Fehlen
  sie, steht dort nur die Zeit. Die App behält nur wenige große Bilder, entpackt sind es viele Megabyte.
- **Einschlaf-Timer** und **„Schaust du noch?“** (nach vier Folgen ohne Bedienung, einstellbar). Wird der Abspann von selbst übersprungen, gelten beide trotzdem.
- **Nach einer Pause** ab 20 Sekunden drei Sekunden zurück, nicht in der Watch Party.
- **Zeit verschieben:** Plus heißt später, gilt nur für den Titel. Android stellt dafür die Uhr des Tons vor oder zurück (`ListeningSink.delayUs`), Untertitel über `ForwardingRenderer`.
- **Untertitel im Internet suchen** erledigt der Server. Er braucht ein Plugin wie „Open Subtitles“, der Benutzer das Recht, Untertitel zu verwalten.
- **Zufällig** holt 100 Titel (`sortBy=Random`) als `Mix`. Wer selbst etwas auswählt, beendet die Reihenfolge.
- **Konten:** Tokens aller Konten liegen verschlüsselt wie die Anmeldung. „Abmelden“ vergisst das Konto, „Konto wechseln“ nicht. Seerr, Radarr und Sonarr muss man danach neu verbinden,
  damit niemand mit fremden Zugängen bestellt.

## Stöbern und Suchen (0.17.0, alle Fassungen)

- **Filter** (`JellyfinKit/Browse.cs`): Stand, Favoriten, Jahr, Altersfreigabe, umgekehrte Reihenfolge, in Ordnern auch Genre. Was es gibt, sagt `GET /Items/Filters`. Der Server kennt „angefangen“
  nur bei Filmen und Folgen und „gesehen“ bei Serien nur, wenn er nach nichts anderem gefragt wird. Deshalb teilt `Resolved` die Abfragen und holt angefangene Serien über ihre Folgen.
- **Ordner ohne Art**, wie bei Mediatheken aus Plugins, filtert die App selbst. Dort lädt sie Seite für Seite, bis etwas passt.
- **Favoriten** sind ein eigener Bereich mit Playlists und Sammlungen. Playlists behalten ihre Reihenfolge (`GET /Playlists/{id}/Items`), reine Musiklisten fehlen.
- **Ganze Staffel oder Serie gesehen:** fragt vorher nach, denn gemerkte Stellen gehen verloren. Selbst geordnete Staffeln kennt der Server nicht, dort markiert die App jede Folge einzeln.
- **Suche** (`JellyfinKit/Finder.cs`): beachtet weder Satzzeichen noch Akzente noch die Reihenfolge der Wörter, kennt den Originaltitel und versteht „Naruto S2E3“, „1x02“, „Staffel 1 Folge 2“ und
  „Naruto 27“. Die durchgezählte Nummer rechnet sie nur aus lückenlosen Staffeln aus, geraten wird nie.
- **Dateien eines Doppelgängers:** Hat ein Titel selbst keine Datei, sucht `Files` denselben Titel in den anderen Mediatheken und spielt dessen Datei. Derselbe ist er nur bei gleicher Kennung, sonst
  bei gleichem Namen und Jahr. Bei Anime zählt zusätzlich die durchgezählte Nummer. Dateien, die gar nicht auf dem Server sind, findet die App nicht, das machen Sonarr, Radarr oder ein Plugin.
- Prüfungen: `BrowseTests.cs`, `FinderTest.kt`, `BrowseTest.kt`, `Proben.swift`, mit Fenster `listen-test.ps1`.

## Erweiterte Suche & Entdecken (0.18.0, alle Fassungen)

- **Schalter:** Einstellungen, Abschnitt „Jellyfin“. Von Haus aus aus, gemerkt je Benutzer und Server. Aus heißt: keine einzige Anfrage, laufende Suchen enden, ein laufender Film läuft weiter.
- **Woher:** Alles kommt von der Servererweiterung in `Server/` (Anleitung und Schnittstelle dort in der `README.md`). Die App fragt weder Seerr noch Radarr oder Sonarr selbst.
- **Token:** `CatalogClient.Locate` nimmt nur denselben Rechner wie Jellyfin, nie `http` bei verschlüsseltem Jellyfin, und folgt keiner Weiterleitung. Diese Regel nie lockern.
- **Stand:** „In deiner Bibliothek“ nur bei geprüften Mediatheken, sonst „Quelle noch ungeprüft“. Beim Blättern sucht niemand nach Quellen, erst „Abspielen“ löst das aus.
- **Abspielen:** `CatalogCenter.Play` fragt nach genau einem Film oder einer Folge und zeigt nur, was der Server meldet. Ein zweiter Druck tut nichts, Abbrechen beendet die Suche auch auf dem Server.
- **Ungeprüfte Quellen** (`IsPatient`) prüft der Server erst beim Öffnen, das dauert Minuten. mpv wartet zehn Minuten, auf Apple und Android hält `StreamProbe.wake` so lange die Leitung.
- **Suche:** Filme, die schon als Treffer aus der Bibliothek dastehen, fehlen unter „Weltweit gefunden“. Serien bleiben immer stehen, denn in Jellyfin gibt es davon oft nur einzelne Folgen.
- **Reihen** mit demselben Namen wie eine Mediathek auf dem Server fallen weg. Fehlt die Erweiterung, bleibt die App wie ohne Schalter und nennt den Grund in den Einstellungen.
- **Sprache:** Ist keine Tonsprache gewählt, gilt mit Schalter Deutsch.
- Prüfungen: `Server/test_entdecken.py`, `CatalogTests.cs`, `CatalogTest.kt` (zweimal), `Proben.swift`. Zum Ausprobieren startet `Server/probe.py` Beispielserver und Erweiterung.

## Add-ons und Plugins (0.24.0, alle Fassungen)
Vorbild für die Bedienung ist Nuvio. Dessen Code steht unter GPL, deshalb ist nichts davon übernommen, nur die offenen Formate. Mitgeliefert oder empfohlen wird keine Quelle, vorgeschlagen sind nur Cinemeta und OpenSubtitles vom Team hinter Stremio.
- **Add-ons (Format von Stremio):** `AddonLibrary` (`JellyfinKit/Addons.cs`, `Addons.kt`, `Addons.swift`) antwortet wie ein kleiner Jellyfin-Server. `JellyfinClient` schickt jede Anfrage, in der eine Kennung mit „addon-“ steckt, dorthin statt ins Netz.
  Dadurch laufen Titel aus Add-ons ohne eigene Seiten durch Filmseite, Quellenauswahl, Player, nächste Folge und Tracker. Die Kennung enthält Art, Nummer und Folge, sie gilt deshalb auch nach einem Neustart. Bei solchen Titeln steht in `ImageTags` gleich die Adresse des Bildes.
- **Quellen** haben eine Kennung mit „addonfile-“. So eine gilt auch für Titel aus Jellyfin (Knopf „Auch in Add-ons suchen“, oder von selbst, wenn Jellyfin keine Datei hat), erkannt an der Nummer bei IMDb. Jellyfin bekommt diese Kennung nie, aber die Stelle im Film.
- **Nur direkte Links.** Torrents (`infoHash`) und Links für den Browser lässt die App weg und sagt das auch.
- **Plugins (Format von Nuvio):** ein Verzeichnis (`scrapers`) nennt Skripte mit `getStreams(tmdbId, "movie" | "tv", Staffel, Folge)`. Die Umgebung dafür ist in allen Fassungen dieselbe Datei `Plugins/plugin-laufzeit.js`, gebaut mit `Plugins/bauen.sh` aus `laufzeit.js`.
  **Nach jeder Änderung in alle drei Fassungen kopieren** (`kit/src/main/resources`, `App/Shared`). Motor: Jint (Windows), QuickJS (Android), JavaScriptCore (Apple). Ein Skript kann nur rechnen und im Netz fragen, nicht im Heimnetz (außer es kommt selbst von dort). Je Suche 25 Sekunden für alle zusammen.
  Eigene Einstellungen der Plugins (`hasSettings`) kennt die App noch nicht.
- Plugins brauchen die Nummer bei TMDB. Sie kommt aus Jellyfin oder aus `moviedb_id` eines Add-ons, zum Beispiel Cinemeta. Ohne sie werden sie nicht gefragt.
- **Adressen von Add-ons können Zugangsdaten enthalten.** Sie liegen nur im verschlüsselten Speicher, je Konto getrennt, die Oberfläche zeigt nur den Rechner. Nie in Protokolle schreiben. Das Token von Jellyfin geht nie an Add-ons oder Plugins, das prüfen Tests in allen drei Sprachen.
- Stelle, gesehen und Favoriten von Add-on-Titeln merkt sich nur dieses Gerät (`AddonMark`). Sie laufen nicht auf anderen Geräten, nicht in der Watch Party und lassen sich nicht herunterladen.
- Am Fernseher trägt man die Adresse am Handy ein (`SignInPage` mit `asks`).
- Prüfen: `Scripts/demo_addon.py` spielt Add-on und Plugins nach (auch für den Emulator), `Scripts/cloud/addons-test.ps1`, im Emulator der Teil „Addons“. Der Motor von Apple lässt sich nur im Simulator prüfen: Ansicht `plugins`, dort muss „Zuletzt 2 Quellen“ stehen.
- **App Store:** Apple erlaubt Apps nicht, fremden Code nachzuladen und damit neue Funktionen zu bekommen. Plugins müssen dort vor einer Veröffentlichung vermutlich weg.

## Neue Versionen (0.19.0, alle Fassungen)
- Quelle ist immer das neueste Release bei GitHub (`releases/latest`). Dorthin geht keine Anmeldung und nichts über den Nutzer.
- Windows (`Core/Updates.cs`): Velopack liest `releases.win.json`, lädt das `.nupkg` und startet nach Zustimmung neu. Beide Dateien müssen im Release liegen.
- Android (`core/Updates.kt`): lädt die APK, vergleicht die Prüfsumme und übergibt sie an Android. Installiert wird erst nach der Frage des Systems.
- iPhone und Apple TV: nur ein Hinweis, am Fernseher mit QR-Code. Eine App darf sich dort nicht selbst ersetzen.
- Prüfen: `Scripts/cloud/update-test.ps1` (Ablauf `update.yml`), Android „Neue Version laden“ im Teil „Entdecken“.

## Wenn etwas schiefgeht (0.16.1, alle Fassungen)
- **Hochskalieren (Apple):** `StartWatch` entscheidet. Nach dem Öffnen hat der Film 15 Sekunden für ein laufendes Bild, das Öffnen selbst 30. Danach läuft er ganz ohne Hochskalieren weiter,
  auch wenn die Engine mit einem Fehler abbricht. Nie auf die vorige Stufe zurück, denn auch die kann hängen. „Bis 720p“ gilt nur für Filme bis 720p, und dort zählt das Öffnen nicht mit.
- **Watch Party:** Lädt oder läuft ein Titel hier nicht, geht `SetIgnoreWait` hinaus, sonst warten alle anderen endlos. Beim nächsten Titel macht das Gerät wieder mit. Beides geht der Reihe nach.
- **Abgelaufene Anmeldung:** Bei jedem 401 fragt die App `/Users/Me`. Erst wenn auch das abgelehnt wird, geht es zur Anmeldung, denn manche Plugins lehnen einzelne Wege ab.
- **Downloads** gehören dem Konto, das sie geladen hat. Ihr Ordner ist der Schlüssel, nicht der Titel. Wartende bleiben liegen, bis sich das Konto wieder anmeldet. Downloads ohne Angabe (bis 0.16.0)
  bekommt das erste Konto, das danach angemeldet ist.
- **Blättern:** Bringt eine Seite nichts Neues, ist Schluss. Manche Plugins beachten `startIndex` nicht.

## Meldungen an den Server

- Sie gehen der Reihe nach hinaus (`Core/ReportLine.cs`), sonst überholt ein altes „läuft“ ein neues „pausiert“.
- **Eine Pause meldet die App zweimal.** Jellyfin zählt die Stelle selbst jede Sekunde weiter (`SessionInfo.StartAutomaticProgress`). Trifft das genau auf die Pause, schreibt der
  Server wieder „läuft“ und bleibt bis zur nächsten Meldung dabei. Am 30.12.2026 an einem echten Server gemessen, im ungünstigsten Moment: einmal gemeldet 22 von 132 falsch, zweimal 0.

## Wünsche: Seerr, Radarr und Sonarr

- Filme und Serien, die auf dem Server fehlen, lassen sich unter „Erkunden“, „Wünsche“ bestellen. Verbunden wird unter „Einstellungen“, „Seerr, Radarr und Sonarr“.
- Mit [Seerr](https://github.com/seerr-team/seerr) (auch Jellyseerr) braucht es kein Passwort: Die App bestätigt den Quick-Connect-Code von Seerr mit der Anmeldung bei Jellyfin.
  Klappt das nicht, geht der API-Schlüssel. Radarr und Sonarr verlangen immer den Schlüssel.
- Schlüssel und Sitzung liegen verschlüsselt auf dem Gerät und gehen nur an die geprüfte Adresse. Weiterleitungen folgt `WishServer` deshalb nicht von selbst.
- Ist Seerr da, laufen Wünsche darüber, sonst gehen Filme gleich an Radarr und Serien an Sonarr. Zustand in `App/Core/Wishes.cs`, Abfragen in `TrackerKit/Wishes.cs`.
- Sonarr sortiert nach TheTVDB, die Listen kommen von TMDB. Die Staffeln können sich deshalb unterscheiden, vor allem bei Anime. `SonarrClient.Lookup` nimmt die Nummer bei TheTVDB, dann die bei
  TMDB, zuletzt Name und Jahr. Anime bekommt in Sonarr die Zählung „anime“ und, wenn du willst, einen eigenen Ordner.
- In der Warteschlange von Sonarr steht eine ganze Staffel einmal je Folge, jedes Mal mit der vollen Größe. Zusammengezählt wird deshalb nach `downloadId`.

## Erkunden

- Eigener Bereich mit den Katalogen von Trakt, Simkl, WeTrakr und AniList. Oben wechselt man den Dienst. Ohne Anmeldung gibt es die öffentlichen Listen,
  mit Anmeldung dazu Merkliste, Vorschläge und Kalender.
- Abfragen und Lesen der Antworten stehen in `TrackerKit/Discover.cs`, der Zustand in `App/Core/Discover.cs`, die Seiten in `App/Views/DiscoverPages.cs`.
  Dieselben Dateien gibt es in Kotlin (`Discover.kt`) und Swift (`Discover.swift`), dazu dieselben Tests.
- `TitleMatcher` erkennt Titel auf dem eigenen Server wieder: erst an den Kennungen (IMDb, TMDB, TVDB, AniList), sonst an Name und Jahr.
- Vorgaben der Dienste: Trakt und TMDB müssen genannt werden, mit dem Hinweis, dass sie die App nicht prüfen. Reihen von Simkl tragen „Simkl“ und „Trending“
  oder „Popular“ im Titel. AniList erlaubt 30 Anfragen in der Minute, deshalb holt eine Anfrage alle Reihen. Trakt gibt Bilder nur mit `User-Agent` heraus.
- Trakt nimmt ein Erneuerungstoken nur einmal an. Tokens deshalb immer über `TrackerCenter.Token` holen, nie selbst erneuern.
- **Omniphile** hat keine Schnittstelle für andere Apps, gleicht sich aber mit Trakt ab. Unter „Tracker“ erklärt eine Seite diesen Weg.
- Zum Prüfen spielt `Scripts/demo_tracker.py` alle vier Dienste nach, samt Anmeldung. Mit eigenem Datenordner leitet `PLUUU_TRACKER=http://127.0.0.1:8097/tracker`
  die App dorthin um. `Scripts/cloud/erkunden-test.ps1` klickt alles durch.

## Live-TV

- Sender kommen in Seiten zu 200 und **ohne** laufende Sendung (`addCurrentProgram=false`). Mit ihr sucht der Server für jeden Sender einzeln, bei tausenden
  Sendern dauert das länger als das Zeitlimit. Das Programm holt `LiveModel` getrennt, in Paketen zu 40 Sendern und nur für das, was zu sehen ist.
- Was der Server mit `PlaybackInfo` öffnet, muss die App wieder schließen (`LiveStreams/Close`), auch wenn der Sender nie lief. Sonst bleibt der Anschluss
  belegt, und viele Anbieter erlauben nur einen. Läuft der Sender, erledigt das der Server mit der letzten Meldung.
- Reihenfolge der Wege: Playlisten direkt, sonst über den Server. Jeder Weg hat 15 Sekunden, umgewandelt 40. Klappt keiner, wandelt der Server in H.264 und AAC um
  (`ForcesTranscode`). Die Adresse `/LiveTv/LiveStreamFiles/` ist nur auf dem Server selbst zu erreichen.

- **Weit vorausschauen:** Für jeden Tag bis `GuideInfo.EndDate`, höchstens 14, gibt es einen Knopf. Bilder der Sendungen kommen aus der Programmliste.
- **Umschalten:** Pfeil runter oder CH+ schaltet einen Sender weiter, Pfeil hoch oder CH- einen zurück (`LiveModel.Neighbor`). Am Ende geht es von vorn los.

## Aufnahmen

- Aufnehmen erledigt der Server (`LiveTv/Timers`, ganze Serien `SeriesTimers`), auch wenn die App aus ist. Die Vorlage dafür kommt immer von
  `Timers/Defaults`, dann gelten Vor- und Nachlauf aus Jellyfin. Ohne Programmdaten sind es zwei Stunden ab jetzt.
- Darf der Benutzer das nicht (Antwort 403), schreibt der PC den laufenden Sender selbst mit, nach `Downloads\Aufnahmen`. Das gibt es nur unter Windows.

## Verbinden: andere Geräte steuern

- Läuft ganz über den eigenen Server, nicht über das Heimnetz: `ServerSocket` hält eine Leitung (`/socket`) offen und meldet mit `Capabilities/Full`, dass sich die App
  steuern lässt. `/Sessions` nennt die Geräte desselben Benutzers. Es gehen deshalb auch andere Jellyfin-Apps, die sich steuern lassen.
- Die Stelle auf dem anderen Gerät meldet Jellyfin nur alle paar Sekunden. Dazwischen zählt die App selbst weiter (`ConnectCenter.Position`).
- In der Fernbedienung lässt sich direkt etwas auswählen (`RemotePicker`): Suche, Angefangenes und Neues. Ein Klick spielt es sofort auf dem anderen Gerät ab, bei einer
  Serie die nächste offene Folge (`EpisodeToPlay`).
- Abschalten lässt es sich unter „Verbinden“ in den Einstellungen.

## Watch Party

- Benutzt „SyncPlay“ von Jellyfin. Die Gruppe heißt `Pluuu` und dahinter der Code aus fünf Zeichen, daran finden sich alle. Zeichen, die man leicht verwechselt, fehlen
  darin. Alle müssen am selben Server angemeldet sein, und ihr Benutzer muss SyncPlay dürfen.
- `PartyClock` gleicht die Uhr mit dem Server ab, `PartyStep` entscheidet: unter 0,12 Sekunden Abweichung nichts, sonst bis zu 8 Prozent schneller oder langsamer, ab
  2,5 Sekunden ein Sprung.
- Reißt die Leitung ab oder ist man allein und schließt die App, löscht der Server die Gruppe. Dann entsteht sie mit demselben Code neu.

## Charaktere

- Figuren kommen ohne Anmeldung von AniList, gefunden über die Kennung oder den genauen Titel. Passt nichts sicher, zeigt die App nichts.
- **Was ein Anime ist (0.20.1):** Genre, Schlagwort oder Kennung am Titel. Fehlt das, fragt `Recognized` den Server nach der Mediathek (`/Items/{id}/Ancestors`, am echten Jellyfin 12.4 geprüft), und
  `CharacterCenter.Recognize` zuletzt AniList. Dort müssen dann Name, Jahr und Art genau stimmen, denn auch andere Filme heißen so.
- Seit 0.20.0 ist die Seite einer Figur aufgebaut wie bei AniList (`CharacterProfile`, in allen Fassungen gleich): Beliebtheit, ganzer Text (`CharacterText.Story`), Stimmen je Sprache. Spoiler stehen in
  eigenen Teilen und bleiben verdeckt. Beim Öffnen übersetzt die App höchstens 1200 Zeichen davon. Dieselbe Seite öffnen Titelseite, Fernbedienung und der Knopf „Charaktere“ im Player (nur bei Anime).
- `CharacterText` liest aus dem Text, was die Figur kann: Angaben wie „Technique“ und Sätze mit passenden Wörtern. Spoiler lässt es weg, und es erfindet nichts.
- Übersetzt wird mit [MyMemory](https://mymemory.translated.net). Dorthin geht nur der öffentliche Text der Figur. 5000 Zeichen am Tag sind frei, 3000 davon nutzt die App
  von selbst für die Hauptfiguren. Jede Übersetzung bleibt gemerkt.

## Weiterschauen, Qualität und Liederkennung

- **Weiterschauen:** Je Dienst einschaltbar (Trakt, Simkl, WeTrakr). `ResumeCenter` holt die angefangenen Titel, sucht sie auf dem Server und nimmt immer den
  neuesten Stand, auch wenn der von Jellyfin kommt.
- **Qualität:** Original oder kleiner bis 1 Mbit/s (`StreamQuality`). Alles außer dem Original rechnet der Server um. Passt die Datei schon, bleibt sie unverändert.
- **Liederkennung:** Zehn Sekunden Ton gehen auf Knopfdruck an [AudD](https://audd.io). Shazam erlaubt fremde Apps nur auf Apple-Geräten und nur mit bezahltem
  Entwicklerkonto. Ohne eigenen Schlüssel gilt der öffentliche Testschlüssel mit zehn Erkennungen am Tag.
- `libmpv` schreibt den Ausschnitt mit `dump-cache` aus dem Zwischenspeicher, ein zweiter, stummer Player macht daraus eine WAV-Datei.

## Discord

- Einstellungen, „Discord“: Aus (Vorgabe), nur der Name der App oder Titel mit Folge, Zeitleiste und Poster.
- Die App spricht direkt mit dem Discord-Programm auf demselben PC (`TrackerKit/Discord.cs`, Leitung `discord-ipc-0` bis `-9`), ohne Bibliothek und ohne
  Anmeldung. Auf dem iPhone und Apple TV gibt es diesen Weg nicht.
- Nennt der Server keine öffentliche Adresse, sucht `PosterFinder` das Poster über Titel oder Kennung bei AniList, Trakt, TVmaze und metahub.space.
- Das Poster lädt Discord selbst. Weitergegeben wird deshalb nie die Adresse des eigenen Servers, sondern die der Filmdatenbank, die der Server nennt
  (`JellyfinClient.PublicPoster`, nur bekannte Datenbanken).
- Nötig ist die Application ID einer App im [Discord Developer Portal](https://discord.com/developers/applications). Ihr Name und Symbol stehen in Discord.
  Sie ist öffentlich und gehört als `DiscordClientId` in `App/PluuuPlayer.csproj`. Ohne sie steht in den Einstellungen „noch nicht freigeschaltet“.

## Formate

| Format | Verhalten |
| --- | --- |
| HDR10, HLG | Ja, wenn HDR in Windows eingeschaltet ist. Sonst Umrechnung auf SDR |
| Dolby Vision 5, 7, 8 | Umrechnung auf HDR10 oder SDR. Kein echtes Dolby-Vision-Signal, bei Profil 7 nur die Grundebene |
| Dolby Atmos | Meldet Windows, dass Receiver oder Soundbar es verstehen, geht die Tonspur von selbst unverändert hinaus (`AudioOutput`). Sonst decodiert, ohne Höhenkanäle |
| TrueHD, DTS-HD, DTS:X | Mit „Ton an Receiver durchreichen“ unverändert über HDMI. Sonst decodiert, ohne Höhenkanäle |
| DTS für Geräte, die es nicht verstehen | Wahl „DTS umwandeln in“: PCM oder Dolby Digital 5.1 (640 kbit/s, rechnet der PC) |
| Untertitel | SRT, ASS mit freier Position und Animation, PGS, DVD, WebVTT |
| Blu-ray-Remux | MKV und m2ts mit TrueHD, DTS-HD und PGS spielt libmpv direkt |
| Hochskalierung | Nur SDR und nur, wenn das Video kleiner als der Bildschirm ist: Lanczos, scharf, Anime4K, NVIDIA RTX Video, Intel Video |

## Daten auf dem PC

| Ort | Inhalt |
| --- | --- |
| `%APPDATA%\Pluuu Player` | Einstellungen und Anmeldung. Das Token ist mit dem Windows-Konto verschlüsselt, das Passwort wird nie gespeichert |
| `%LOCALAPPDATA%\Pluuu Player Speicher` | Gemerkte Listen und Bilder, darf jederzeit gelöscht werden |
| `Videos\Pluuu Player` | Downloads, Ort in den Einstellungen änderbar |
| `%LOCALAPPDATA%\PluuuPlayer` | Die App selbst |

## Bekannte Lücken

- Die Installationsdatei ist nicht signiert. Windows warnt deshalb beim ersten Start („Weitere Informationen“, „Trotzdem ausführen“).
- Keine automatischen Updates. Velopack kann das, es fehlt nur eine Adresse für neue Fassungen.
- Downloads laufen nur, solange die App offen ist. Beim nächsten Start gehen sie an derselben Stelle weiter.
- **Kleiner streamen (0.22.0):** Stufen stehen in `StreamQuality`, neu sind zwei für 4K. `Size` sagt, wie groß das Bild ankommt, `QualityNote`, was nach dem Umstellen daraus wurde. Im Player steht „4K → 1080p“ und „Verkleinert“.
- **Nächste Folge (0.22.0):** `PrepareNext` holt kurz nach dem Start die nächste Folge und in den letzten zehn Minuten auch ihre Quelle samt Probe. Die Vorbereitung gilt einmal und 15 Minuten, danach fragt die App frisch.
- **Puffer (0.22.0):** Zählt Sekunden, nicht Megabyte (`BufferSize.Need`). Große Filme liegen auf der Festplatte. libmpv beachtet dort `demuxer-max-bytes` nicht und gibt Platz erst am Ende frei (gemessen),
  deshalb begrenzt `cache-secs`, und der ganze Film muss darauf passen. Android lädt dafür mit `ReadAhead` auf den Gerätespeicher. Am Apple TV hebt die Engine ihre Grenze von 2 GB erst ab 151 Stücken auf.
- **Suche der Erweiterung (0.22.0):** TMDB verzeiht keine Tippfehler, „gozilla vs kong“ findet dort nichts. `similar_names` fragt mit je einem Wort weniger nach. Eine Zahl am Ende kann eine Folge oder ein Filmtitel sein („Cars 3“), beides wird gesucht.
- **Anmelden am Fernseher (0.23.0):** Der QR-Code führt auf eine Seite des Fernsehers, die schickt das Handy über `vyrex3.github.io/PluuuPlayer/anmelden/` zum Dienst. Die merkt sich im Browser den Fernseher, nimmt die Antwort an
  und ruft ihn damit auf. Sie schickt nur an Adressen im eigenen Netz. Der Prüfwert (`code_verifier`) bleibt auf dem Fernseher, ohne ihn ist die Antwort wertlos. AniList kehrt jetzt immer über diese Seite zurück, auch auf Handy und PC.
- **MyAnimeList (0.21.0):** Die Kennung darf laut MyAnimeList nicht öffentlich stehen. `paket.ps1` liest sie aus einer Datei auf dem PC, ohne sie steht dort „noch nicht freigeschaltet“.
  Am Fernseher meldet man sich über Pluuu Player auf dem Handy an (`Handover`). Der Fernseher bekommt eine eigene Anmeldung samt Erneuerung (`sharesSignIn`), sonst melden sich beide Geräte gegenseitig ab.
- Vor einer Veröffentlichung prüfen, ob libmpv wirklich keine GPL-Teile enthält, oder es selbst bauen. Der Anbieter gibt dafür keine Garantie.
