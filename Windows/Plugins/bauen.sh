#!/bin/bash
# Baut plugin-laufzeit.js. cheerio und crypto-js stehen unter MIT. Die fertige Datei gehört in alle drei Fassungen.
set -e
here="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
cp "$here/laufzeit.js" "$work/"
cd "$work"
echo '{"private":true,"type":"module"}' > package.json
npm install --silent --no-fund --no-audit --ignore-scripts cheerio@1.0.0-rc.12 crypto-js@4.2.0 esbuild@0.25.0
# ES2018: async und Generatoren kann jeder der drei Motoren selbst.
npx esbuild laufzeit.js --bundle --minify --charset=ascii --format=iife --target=es2018 --platform=browser --external:crypto --legal-comments=none \
  --banner:js="/* Pluuu Player. Enthaelt cheerio, htmlparser2 und crypto-js (MIT) sowie domhandler, domutils, css-select, css-what, entities, nth-check (BSD-2-Clause). */if(!globalThis.crypto)globalThis.crypto={getRandomValues:function(list){for(var place=0;place<list.length;place++)list[place]=Math.floor(Math.random()*4294967296);return list}};" --outfile="$here/plugin-laufzeit.js"
rm -rf "$work"
