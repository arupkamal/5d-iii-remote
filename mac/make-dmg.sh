#!/bin/bash
# Builds the app and packs it into "5D III Remote <version>.dmg" in the project folder.
set -euo pipefail
cd "$(dirname "$0")"

NAME="5D III Remote"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir "$WORK/disk"
./build.sh "$WORK/disk"
VERSION="$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' "$WORK/disk/$NAME.app/Contents/Info.plist")"
DMG="$(cd .. && pwd)/$NAME $VERSION.dmg"

ln -s /Applications "$WORK/disk/Applications"  # drag the app onto this to install it
hdiutil create -quiet -volname "$NAME" -srcfolder "$WORK/disk" -fs HFS+ -format UDZO -ov "$DMG"
hdiutil verify -quiet "$DMG"
echo "Created: $DMG ($(du -h "$DMG" | cut -f1 | tr -d ' '))"
