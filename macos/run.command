#!/bin/bash
cd "$(dirname "$0")/.."
python3 -m pip install --user -r macos/requirements.txt
exec python3 macos/CtrlWheel.py
