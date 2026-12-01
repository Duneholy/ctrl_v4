#!/bin/bash
set -e
VOLUME="$(cd "$(dirname "$0")" && pwd)"
APP_SRC="$VOLUME/CtrlWheel.app"
DEST="/Applications/CtrlWheel.app"
CERT="CtrlWheel Local Codesign"

if [ ! -d "$APP_SRC" ]; then
  echo "  CtrlWheel.app should sit next to this installer inside the disk image."
  echo "  Рядом с этим файлом должен лежать CtrlWheel.app. Откройте образ и запустите установку снова."
  read -r -p "  Enter"
  exit 1
fi

echo ""
echo "  Installing CtrlWheel into Applications…"
echo "  Копирую CtrlWheel в «Программы»…"
osascript -e 'quit app "CtrlWheel"' 2>/dev/null || true
pkill -x CtrlWheel 2>/dev/null || true
sleep 1
rm -rf "$DEST"
ditto "$APP_SRC" "$DEST"
xattr -cr "$DEST"

# The disk image is unsigned on purpose, so nothing from this Mac is inside it.
# macOS only attaches Accessibility and Input Monitoring to a real signature.
# A copied unsigned app stays "Electron" and ignores switches that look enabled.
# The certificate is created in this Mac's login keychain and never leaves it.
if ! security find-identity -v -p codesigning | grep -q "\"$CERT\""; then
  echo "  Creating a code-signing certificate in this Mac's login keychain…"
  echo "  Создаю сертификат подписи в связке ключей этого Mac…"
  WORK="$(mktemp -d)"
  trap 'rm -rf "$WORK"' EXIT
  openssl req -x509 -newkey rsa:2048 -keyout "$WORK/key.pem" -out "$WORK/cert.pem" -days 3650 -nodes \
    -subj "/CN=$CERT" -addext "extendedKeyUsage=codeSigning" >/dev/null 2>&1
  openssl pkcs12 -export -inkey "$WORK/key.pem" -in "$WORK/cert.pem" -out "$WORK/cert.p12" -passout pass: >/dev/null 2>&1
  security import "$WORK/cert.p12" -k "$HOME/Library/Keychains/login.keychain-db" -P "" -T /usr/bin/codesign -T /usr/bin/security >/dev/null
  security add-trusted-cert -d -r trustRoot -p codeSign "$WORK/cert.pem" >/dev/null
  rm -rf "$WORK"
  trap - EXIT
fi

echo "  Signing the installed copy so macOS can apply the privacy grant…"
echo "  Подписываю копию в «Программах», чтобы разрешение относилось к ней…"
# Every Mach-O first, then bundles from the inside out. A linker signature does not count.
while IFS= read -r -d '' item; do
  file -b "$item" | grep -q "Mach-O" || continue
  # The outer executable cannot be signed until the frameworks inside it are. The bundle pass below does that.
  codesign --force --sign "$CERT" --timestamp=none "$item" >/dev/null 2>&1 || true
done < <(find "$DEST" -type f -print0)

while IFS= read -r -d '' item; do
  codesign --force --sign "$CERT" --timestamp=none "$item" >/dev/null
done < <(find "$DEST" -depth -type d \( -name "*.framework" -o -name "*.app" \) -print0)

codesign --verify --deep --strict "$DEST"
echo "  Signed as $(codesign -dv "$DEST" 2>&1 | awk -F= '/^Authority=/{print $2; exit}')"

echo ""
echo "  macOS keeps the permission for one exact signature."
echo "  If Command+V still does nothing, select CtrlWheel, press minus, then plus,"
echo "  and add /Applications/CtrlWheel.app again in both sections:"
echo "  «Управление устройством и доступ к данным» and «Мониторинг ввода»."
echo "  A switch that was already on for an older copy does not count."
echo "  Если CtrlWheel уже в списке — удалите строку кнопкой «−» и добавьте заново через «+»."
echo ""
open "$DEST"
echo ""
