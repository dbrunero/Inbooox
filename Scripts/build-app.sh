#!/bin/bash
# Compila Inbooox e assembla Inbooox.app in ./build
set -euo pipefail
cd "$(dirname "$0")/.."

CONFIG="${1:-release}"
swift build -c "$CONFIG" --product Inbooox

APP="build/Inbooox.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$(swift build -c "$CONFIG" --show-bin-path)/Inbooox" "$APP/Contents/MacOS/Inbooox"
cp Scripts/Info.plist "$APP/Contents/Info.plist"
if [ -f Scripts/AppIcon.icns ]; then cp Scripts/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"; fi

# Firma locale (ad hoc): basta per usare l'app su questo Mac.
codesign --force --sign - "$APP"
echo "Creata $APP"
