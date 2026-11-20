#!/bin/bash
# Geçit macOS uygulaması — derleme ve paketleme (yalnızca macOS'un kendi araçları)
#
#   ./build.sh            universal .app (arm64 + x86_64), build/Geçit.app
#   ./build.sh --dmg      ayrıca dist/Gecit-<sürüm>.dmg
#   ./build.sh --native   yalnızca bu Mac'in mimarisi (hızlı geliştirme derlemesi)
#
# İmza: GECIT_SIGN_ID ortam değişkeni verilirse o kimlikle (ör. "Developer ID Application: ..."
# ya da Anahtar Zinciri'ndeki yerel bir sertifika) imzalanır; verilmezse ad-hoc ("-") imza.
# Ad-hoc imza her derlemede değiştiği için macOS Erişilebilirlik iznini sıfırlar.
set -euo pipefail
cd "$(dirname "$0")"

VERSION="${GECIT_VERSION:-$(tr -d "[:space:]" < VERSION)}"
BUILD="$(git rev-list --count HEAD 2>/dev/null || echo 1)"
APP="build/Geçit.app"
MIN=12.0
DMG=0; NATIVE=0
for a in "$@"; do
  case "$a" in
    --dmg) DMG=1 ;;
    --native) NATIVE=1 ;;
    *) echo "Bilinmeyen seçenek: $a"; exit 2 ;;
  esac
done

rm -rf build
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" build/obj

if [ "$NATIVE" = 1 ]; then
  ARCHS="$(uname -m)"
else
  ARCHS="arm64 x86_64"
fi

BINS=()
for arch in $ARCHS; do
  echo "• swiftc ($arch)"
  swiftc -O -whole-module-optimization -target "$arch-apple-macos$MIN" \
    -module-name Gecit Sources/*.swift -o "build/obj/Gecit-$arch"
  BINS+=("build/obj/Gecit-$arch")
done
lipo -create "${BINS[@]}" -output "$APP/Contents/MacOS/Gecit"

sed -e "s/__VERSION__/$VERSION/" -e "s/__BUILD__/$BUILD/" Info.plist > "$APP/Contents/Info.plist"
printf 'APPL????' > "$APP/Contents/PkgInfo"

# Simge: Resources/icon.png → AppIcon.icns
ICONSET=build/obj/AppIcon.iconset
mkdir -p "$ICONSET"
for s in 16 32 128 256; do
  sips -z $s $s Resources/icon.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
done
for s in 16 32 128; do
  d=$((s * 2))
  sips -z $d $d Resources/icon.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

SIGN_ID="${GECIT_SIGN_ID:--}"
echo "• codesign ($SIGN_ID)"
if [ "$SIGN_ID" = "-" ]; then
  codesign --force --sign - --identifier com.gecit.mac --timestamp=none "$APP"
else
  # Developer ID: noterlik için sertleştirilmiş çalışma ortamı ve zaman damgası gerekir
  codesign --force --sign "$SIGN_ID" --identifier com.gecit.mac --options runtime --timestamp "$APP"
fi
codesign --verify --strict "$APP"
lipo -info "$APP/Contents/MacOS/Gecit"
echo "✓ $APP ($VERSION, yapı $BUILD)"

if [ "$DMG" = 1 ]; then
  mkdir -p dist
  STAGE=build/dmg
  rm -rf "$STAGE"; mkdir -p "$STAGE"
  cp -R "$APP" "$STAGE/"
  ln -s /Applications "$STAGE/Uygulamalar"
  cp BENIOKU.txt "$STAGE/BENİ OKU.txt"
  OUT="dist/Gecit-$VERSION.dmg"
  rm -f "$OUT"
  hdiutil create -volname "Geçit" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$OUT" >/dev/null
  if [ "$SIGN_ID" != "-" ]; then
    codesign --force --sign "$SIGN_ID" --timestamp "$OUT"
  fi
  # Noterlik (Apple onayı): GECIT_NOTARY_PROFILE = "xcrun notarytool store-credentials" ile
  # Anahtar Zinciri'ne kaydedilmiş profil adı. Onaylanan dmg'de macOS uyarı göstermez.
  if [ -n "${GECIT_NOTARY_PROFILE:-}" ]; then
    echo "• noterlik (Apple onayı bekleniyor, birkaç dakika sürebilir)"
    xcrun notarytool submit "$OUT" --keychain-profile "$GECIT_NOTARY_PROFILE" --wait
    xcrun stapler staple "$OUT"
    spctl --assess --type open --context context:primary-signature -v "$OUT"
  fi
  echo "✓ $OUT ($(du -h "$OUT" | cut -f1))"
fi
