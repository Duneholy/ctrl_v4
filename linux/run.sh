#!/bin/bash
set -e
cd "$(dirname "$0")/.."
venv="${XDG_CACHE_HOME:-$HOME/.cache}/CtrlWheel/venv"
if [[ ! -x "$venv/bin/python" ]]; then
  python3 -m venv "$venv"
fi
"$venv/bin/python" -m pip install -r linux/requirements.txt
exec "$venv/bin/python" linux/CtrlWheel.py
