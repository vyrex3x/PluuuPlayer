# Add-ons und Plugins mit Fenster (0.24.0). Läuft bei GitHub (windows.yml).
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$windows = Resolve-Path "$PSScriptRoot\..\.."
$data = Join-Path $env:TEMP "pluuu-addons-$PID"
$videos = Join-Path $env:TEMP "pluuu-addon-videos-$PID"
New-Item -ItemType Directory -Force $Output, $data, $videos | Out-Null
& "$PSScriptRoot\videos.ps1" -Folder $videos
$failures = @()

function Use-App { & "$PSScriptRoot\bedienen.ps1" @args }
function Test-That([string]$what, [bool]$isTrue) { if ($isTrue) { "OK      $what" } else { "FEHLER  $what"; $script:failures += $what } }
function Get-Names([string]$verb = 'list') { @(Use-App $verb | ForEach-Object { ($_ -split ' \| ', 2)[1] }) }
function Test-Name([string]$what, [string]$pattern, [string]$verb = 'list') {
    for ($i = 0; $i -lt 20; $i++) { if (@((Get-Names $verb) -match $pattern).Count) { return Test-That $what $true }; Start-Sleep -Milliseconds 700 }
    Test-That $what $false
}
function Get-Asked { @(Invoke-RestMethod http://127.0.0.1:8094/anfragen | ForEach-Object { $_ }) }
function Test-Part([string]$name, [scriptblock]$part) { try { & $part } catch { $script:failures += "$name`: $_"; "FEHLER  $name`: $_"; try { Use-App "shot:$Output\Fehler $name.png" list } catch { "$_" } } }

$server = Start-Process python -ArgumentList '-I', "`"$windows\Scripts\demo_server.py`"", '--videos', "`"$videos`"" -WindowStyle Hidden -PassThru
$addon = Start-Process python -ArgumentList '-I', "`"$windows\Scripts\demo_addon.py`"", '--videos', "`"$videos`"" -WindowStyle Hidden -PassThru
$env:PLUUU_DATEN = $data
$env:PLUUU_TON = 'null'
$player = Start-Process "$windows\App\bin\Release\net10.0-windows\win-x64\PluuuPlayer.exe" -PassThru
try {
    for ($i = 0; $i -lt 60 -and -not (Get-Process -Id $player.Id).MainWindowTitle; $i++) { Start-Sleep -Milliseconds 500 }
    Use-App 'wait:1500' 'set:Adresse, z. B. 192.168.1.5:8096=127.0.0.1:8097' 'click:Verbinden' 'wait:1500' 'set:Benutzername=demo' 'set:Passwort=test' 'click:Anmelden' 'wait:2500'

    Test-Part 'Eintragen' {
        Use-App 'click:Einstellungen' 'wait:1500' 'click:Add-ons und Plugins' 'wait:1200' "shot:$Output\h1 Leer.png"
        Use-App 'set:Adresse des Add-ons=http://beispiel.example/manifest.json' 'click:Hinzufügen' 'wait:1500'
        Test-Name 'Unverschlüsseltes wird abgelehnt' 'muss mit https'
        Use-App 'set:Adresse des Add-ons=http://127.0.0.1:8094/demo/manifest.json' 'click:Hinzufügen' 'wait:2500'
        Test-Name 'Das Add-on steht in der Liste' '^Demo-Add-on$'
        Use-App 'set:Adresse des Add-ons=http://127.0.0.1:8094/plugins/manifest.json' 'click:Hinzufügen' 'wait:2500' "shot:$Output\h2 Eingetragen.png"
        Test-Name 'Die Plugins auch' '^Demo-Plugins$'
        $open = @(Get-ChildItem $data -Recurse -File | Where-Object { Select-String -LiteralPath $_.FullName -Pattern '8094/demo' -SimpleMatch -Quiet } | ForEach-Object FullName)
        $open
        Test-That 'Die Adresse steht nicht lesbar auf der Festplatte' (-not $open.Count)
        Use-App 'click:Demo-Add-on' 'wait:1500' "shot:$Output\h3 Add-on.png"
        Test-Name 'Seine Seite zeigt, was es liefert' 'Quellen'
        Use-App 'click:Zurück' 'wait:800' 'click:Demo-Plugins' 'wait:1500' "shot:$Output\h4 Plugins.png"
        Test-Name 'Jedes Plugin hat einen Schalter' '^Gutes Plugin$'
    }

    Test-Part 'Startseite und Suche' {
        Use-App 'click:Start' 'wait:3000'
        Test-Name 'Die Listen stehen auf der Startseite' '^Alle anzeigen: Frisch vom Add-on · Filme$' 'alle'
        Use-App 'scroll:100' 'wait:2500' "shot:$Output\h5 Startseite.png"
        Use-App 'click:Suche' 'wait:1000' 'set:Suche nach=sternen' 'wait:3500' "shot:$Output\h6 Suche.png"
        Test-Name 'Die Suche findet Titel aus Add-ons' '^Sternenstaub, 2026$'
    }

    Test-Part 'Abspielen' {
        Use-App 'click:Sternenstaub, 2026' 'wait:2500' "shot:$Output\h7 Film.png"
        Test-Name 'Der Film hat eine Seite mit Beschreibung' 'erfundener Titel'
        Test-That 'Ein Download wird nicht angeboten' (-not @((Get-Names) -match 'herunterladen').Count)
        Use-App 'click:Abspielen' 'wait:5000' "shot:$Output\h8 Quellen.png"
        Test-Name 'Quellen des Add-ons stehen zur Wahl' '^Demo 4K$'
        Test-Name 'Und die des Plugins' '^Plugin 720p$' 'alle'
        Use-App 'click:Demo 4K' 'wait:7000' "shot:$Output\h9 Player.png"
        Test-That 'Die Kopfzeile des Add-ons kommt an' (@(Get-Asked | Where-Object { $_.Weg -eq '/datei/vier.mkv' -and $_.Kopf.'x-demo' -eq 'ja' }).Count -gt 0)
        Use-App 'key:D6' 'wait:3000' 'key:Escape' 'wait:3000'
        if (@((Get-Names) -match '^Pause$').Count) { Use-App 'key:Escape' 'wait:2500' }
        Test-Name 'Die Stelle ist gemerkt' '^Weiter ab '
    }

    Test-Part 'Plugin' {
        Use-App 'click:Start' 'wait:1500' 'click:Suche' 'wait:800' 'click:Suche' 'wait:800' 'set:Suche nach=papierboote' 'wait:3500' 'click:Papierboote, 2024' 'wait:2000' 'click:Abspielen' 'wait:5000' 'click:Plugin 720p' 'wait:7000' "shot:$Output\h10 Plugin.png"
        Test-That 'Der Link aus dem Plugin läuft' (@(Get-Asked | Where-Object { $_.Weg -eq '/datei/plugin.mkv' -and $_.Kopf.'x-demo' -eq 'ja' }).Count -gt 0)
        Use-App 'key:Escape' 'wait:2500'
    }

    Test-Part 'Serie' {
        Use-App 'click:Start' 'wait:1500' 'click:Suche' 'wait:800' 'click:Suche' 'wait:800' 'set:Suche nach=leuchtturm' 'wait:3500' 'click:Die Leuchtturmwärter, 2025' 'wait:3000' "shot:$Output\h11 Serie.png"
        Test-Name 'Staffeln sind da' '^Staffel 2$'
        Test-Name 'Folgen auch' 'Nacht 3' 'alle'
        Test-That 'Noch nicht Erschienenes fehlt' (-not @((Get-Names 'alle') -match 'Nacht 4').Count)
    }

    Test-Part 'Torrent' {
        Use-App 'click:Suche' 'wait:800' 'click:Suche' 'wait:800' 'set:Suche nach=nur als' 'wait:3500' 'click:Nur als Torrent, 2023' 'wait:2000' 'click:Abspielen' 'wait:5000'
        # Das Plugin findet trotzdem etwas.
        Test-Name 'Statt Torrents kommt der direkte Link' '(?i)plugin|pause'  'alle'
        Use-App 'key:Escape' 'wait:2000'
    }
    $asked = Get-Asked
    Test-That 'Nichts von Jellyfin ging an das Add-on' (-not @($asked | Where-Object { $_.Kopf.authorization -or $_.Kopf.'x-emby-token' -or ($_ | ConvertTo-Json -Depth 4) -match 'MediaBrowser' }).Count)
}
catch { $failures += "$_"; "FEHLER  $_"; try { Use-App "shot:$Output\Add-ons Start.png" list } catch { "$_" } }
finally {
    $player, $server, $addon | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    if (Test-Path "$data\fehler.log") { Copy-Item "$data\fehler.log" "$Output\addons-fehler.log"; $failures += 'Die App hat einen Fehler gemeldet'; Get-Content "$data\fehler.log" -Encoding UTF8 }
}
if ($failures) { "`n$($failures.Count) Fehler"; exit 1 }
"`nAlles in Ordnung"
