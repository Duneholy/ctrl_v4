#!/bin/bash
set -e
VOLUME="$(cd "$(dirname "$0")" && pwd)"
APP_SRC="$VOLUME/ctrl_v4.app"
DEST="/Applications/ctrl_v4.app"

if [ ! -d "$APP_SRC" ]; then
  echo "  ctrl_v4.app should sit next to this installer inside the disk image."
  echo "  Рядом с этим файлом должен лежать ctrl_v4.app. Откройте образ и запустите установку снова."
  read -r -p "  Enter"
  exit 1
fi

echo ""
echo "  Installing ctrl_v4 into Applications…"
echo "  Копирую ctrl_v4 в «Программы»…"
rm -rf "$DEST"
ditto "$APP_SRC" "$DEST"
xattr -cr "$DEST"

echo "  Opening ctrl_v4…"
echo "  Открываю ctrl_v4…"
open "$DEST"
echo ""
