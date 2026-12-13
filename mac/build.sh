#!/bin/bash
# Builds "5D III Remote.app" in the project folder, with the camera
# libraries inside so it runs without Homebrew or Python.
# Needs: Xcode command line tools, and: brew install libgphoto2 pkgconf
set -euo pipefail
cd "$(dirname "$0")"

NAME="5D III Remote"
OUT="${1:-$(cd .. && pwd)}/$NAME.app"
GPHOTO="$(brew --prefix libgphoto2)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
APP="$WORK/$NAME.app"
FW="$APP/Contents/Frameworks"

echo "Compiling…"
if ! swift build -c release --product FiveDMarkIII > "$WORK/build.log" 2>&1; then
    cat "$WORK/build.log"; echo "Compiling failed."; exit 1
fi
BIN="$(swift build -c release --show-bin-path)/FiveDMarkIII"
test -x "$BIN"

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources/Licenses" "$FW/camlibs" "$FW/iolibs"
cp "$BIN" "$APP/Contents/MacOS/$NAME"
# Only the two drivers this camera needs: PTP cameras, over USB.
cp "$GPHOTO"/lib/libgphoto2/*/ptp2.so "$FW/camlibs/"
cp "$GPHOTO"/lib/libgphoto2_port/*/usb1.so "$FW/iolibs/"
chmod -R u+w "$APP"

echo "Bundling camera libraries…"
homebrew_deps() { otool -L "$1" | awk 'NR>1 && $1 ~ /^\/(opt\/homebrew|usr\/local)\// {print $1}'; }
# Copies every Homebrew library $1 uses (and theirs) into Frameworks, and points $1 at the copies.
bundle() {
    local file="$1" dep base
    for dep in $(homebrew_deps "$file"); do
        base="$(basename "$dep")"
        if [ ! -e "$FW/$base" ]; then
            cp -L "$dep" "$FW/$base"
            chmod u+w "$FW/$base"
            local formula
            formula="$(cd "$(dirname "$dep")/.." && pwd -P)"
            find "$formula" -maxdepth 1 -type f \( -iname 'COPYING*' -o -iname 'LICENSE*' \) \
                -exec sh -c 'cp "$1" "$2-$(basename "$1")"' _ {} "$APP/Contents/Resources/Licenses/${base%%.*}" \;
            bundle "$FW/$base"
        fi
        install_name_tool -change "$dep" "@rpath/$base" "$file" 2>/dev/null
    done
    case "$file" in *.dylib) install_name_tool -id "@rpath/$(basename "$file")" "$file" 2>/dev/null ;; esac
}
MAIN="$APP/Contents/MacOS/$NAME"
bundle "$MAIN"
bundle "$FW/camlibs/ptp2.so"
bundle "$FW/iolibs/usb1.so"
install_name_tool -add_rpath "@executable_path/../Frameworks" "$MAIN" 2>/dev/null

if leftovers="$(find "$APP" -type f \( -name '*.dylib' -o -name '*.so' -o -path '*/MacOS/*' \) -exec otool -L {} + | grep -E '^\s+/(opt/homebrew|usr/local)/')"; then
    echo "Still linked to Homebrew:"; echo "$leftovers"; exit 1
fi

echo "Drawing icon…"
swift icon.swift "$WORK/AppIcon.iconset"
iconutil -c icns "$WORK/AppIcon.iconset" -o "$APP/Contents/Resources/AppIcon.icns"

# The bundled libraries only run on the macOS version they were built for, or later.
MINOS="$(for f in "$MAIN" "$FW"/*.dylib; do otool -l "$f" | awk '/minos/{print $2; exit}'; done | sort -V | tail -1)"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
    <key>CFBundleName</key><string>$NAME</string>
    <key>CFBundleDisplayName</key><string>$NAME</string>
    <key>CFBundleExecutable</key><string>$NAME</string>
    <key>CFBundleIdentifier</key><string>io.github.arupkamal.fivedmarkiii</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundleShortVersionString</key><string>2.2</string>
    <key>CFBundleVersion</key><string>3</string>
    <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
    <key>LSMinimumSystemVersion</key><string>$MINOS</string>
    <key>LSApplicationCategoryType</key><string>public.app-category.photography</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
    <key>NSAppTransportSecurity</key><dict><key>NSAllowsArbitraryLoads</key><true/></dict>
</dict></plist>
PLIST

echo "Signing…"
find "$FW" -type f -exec codesign --force --sign - {} + 2>/dev/null
codesign --force --sign - "$APP" 2>/dev/null
codesign --verify --deep --strict "$APP"

rm -rf "$OUT"
ditto "$APP" "$OUT"
echo "Built: $OUT ($(du -sh "$OUT" | cut -f1 | tr -d ' '), needs macOS $MINOS or later)"
