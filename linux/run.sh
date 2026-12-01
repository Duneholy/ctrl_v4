#!/bin/bash
cd "$(dirname "$0")/.."
python3 -m pip install --user -r linux/requirements.txt
exec python3 linux/CtrlWheel.py
