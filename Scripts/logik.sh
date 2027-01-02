#!/bin/bash
# Kompiliert die Teile der App, die ohne SwiftUI auskommen, auf Linux. So fallen Fehler auf, auch wenn gerade kein Mac frei ist.
# Mit einer Datei als Angabe entsteht daraus ein Programm, das sie benutzt, und es läuft gleich.
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
program=${1:-}
# Schreibfehler in allen Dateien der App, auch in denen mit SwiftUI. Ob die Namen stimmen, zeigt erst ein Mac.
[ -n "$program" ] || find "$root/App" -name '*.swift' -print0 | xargs -0 swiftc -frontend -parse -swift-version 5
work=$(mktemp -d)
mkdir -p "$work/Sources/Logik"
cat > "$work/Package.swift" <<EOF
// swift-tools-version: 5.9
import PackageDescription
let package = Package(
    name: "Logik", platforms: [.macOS(.v14)], dependencies: [.package(path: "$root/JellyfinKit")],
    targets: [.$([ -n "$program" ] && echo executableTarget || echo target)(name: "Logik", dependencies: [.product(name: "JellyfinKit", package: "JellyfinKit"), .product(name: "TrackerKit", package: "JellyfinKit")])]
)
EOF
for file in Discover Trackers Resume Library/LiveModel Library/Category Library/DiskCache Library/TitleIndex Player/TimeFormat Player/StartWatch \
  Together/Party Together/Connect Together/Recordings Together/Characters Wishes OfflineProgress ReportLine Catalog Addons; do
  # Netzwerk liegt auf Linux in einem eigenen Modul, SwiftUI und Apples Frameworks gibt es dort nicht.
  { echo 'import FoundationNetworking'; grep -vE '^import (SwiftUI|UIKit)$' "$root/App/Shared/$file.swift"; } > "$work/Sources/Logik/$(basename "$file").swift"
done
# Ersatz für das, was es nur auf Apple-Geräten gibt
cat > "$work/Sources/Logik/Ersatz.swift" <<'EOF'
import Foundation

extension URL {
    static var cachesDirectory: URL { FileManager.default.temporaryDirectory }
}
enum Keychain {
    static func load<Value: Decodable>(_: String) -> Value? { nil }
    static func save(_: some Encodable, _: String) {}
    static func delete(_: String) {}
}
struct StyleWords { let resume, nextUp, latest: String }
extension Error {
    var isCancellation: Bool { self is CancellationError }
}
EOF
{ echo 'import Foundation'; sed -n '/^enum Preferences {/,/^}/p' "$root/App/Shared/Player/PlayerSettings.swift"; } > "$work/Sources/Logik/Einstellungen.swift"
{ echo 'import JellyfinKit'; sed -n '/^extension JellyfinItem {/,/^}/p' "$root/App/Shared/Views/HomeView.swift"; } > "$work/Sources/Logik/Mediathek.swift"
[ -n "$program" ] || { swift build --package-path "$work"; exit; }
cp "$program" "$work/Sources/Logik/"
swift run --package-path "$work" Logik
