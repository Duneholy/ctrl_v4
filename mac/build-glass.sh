#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
mkdir -p dist/native
xcrun clang -dynamiclib -fobjc-arc -framework AppKit -framework CoreServices -arch arm64 -arch x86_64 \
  -mmacosx-version-min=11.0 mac/WheelGlass.m -o dist/native/WheelGlass.dylib
