#!/bin/bash
set -euo pipefail

if [[ $(uname -s) != Darwin ]]; then
  echo "Build Puppy Quick Log on macOS with the Xcode Command Line Tools." >&2
  exit 1
fi

source_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
app="$source_dir/build/Puppy Quick Log Preview.app"
mkdir -p "$app/Contents/MacOS"
cp "$source_dir/Info.plist" "$app/Contents/Info.plist"
MACOSX_DEPLOYMENT_TARGET=13.0 xcrun swiftc "$source_dir/main.swift" \
  -framework AppKit -framework WebKit -o "$app/Contents/MacOS/PuppyQuickLog"
codesign --force --sign - "$app"
printf 'Built %s\n' "$app"
