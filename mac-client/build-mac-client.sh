#!/bin/bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
OUT="$ROOT/dist"
APP="$OUT/Elevate Print Server.app"
CACHE="${TMPDIR:-/private/tmp}/elevate-print-swift-module-cache"

rm -rf "$APP" "$OUT/Elevate-Print-Server-macOS.zip"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$CACHE"

swiftc -parse-as-library -module-cache-path "$CACHE" \
  -target arm64-apple-macosx13.0 -framework AppKit -framework Network \
  -o "$OUT/ElevatePrintClient-arm64" \
  "$ROOT/Sources/Client/main.swift" "$ROOT/Sources/Client/IppGateway.swift"
swiftc -parse-as-library -module-cache-path "$CACHE" \
  -target x86_64-apple-macosx13.0 -framework AppKit -framework Network \
  -o "$OUT/ElevatePrintClient-x86_64" \
  "$ROOT/Sources/Client/main.swift" "$ROOT/Sources/Client/IppGateway.swift"
lipo -create "$OUT/ElevatePrintClient-arm64" "$OUT/ElevatePrintClient-x86_64" \
  -output "$APP/Contents/MacOS/ElevatePrintClient"
rm "$OUT/ElevatePrintClient-arm64" "$OUT/ElevatePrintClient-x86_64"

cp "$ROOT/Sources/Client/install-printer.sh" "$APP/Contents/Resources/install-printer.sh"
cp "$ROOT/Sources/Client/elevate-pdf.ppd" "$APP/Contents/Resources/elevate-pdf.ppd"
chmod 755 "$APP/Contents/Resources/install-printer.sh"
cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>ElevatePrintClient</string>
  <key>CFBundleIdentifier</key><string>com.elevatesocial.printclient</string>
  <key>CFBundleName</key><string>Elevate Print Server</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
</dict></plist>
PLIST
codesign --force --deep --sign - "$APP"
ditto -c -k --sequesterRsrc --keepParent "$APP" "$OUT/Elevate-Print-Server-macOS.zip"
echo "Built $OUT/Elevate-Print-Server-macOS.zip"
