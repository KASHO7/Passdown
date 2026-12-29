#!/usr/bin/env bash
# Phase 43D2B: builds the developer check as one Windows program (win-x64, like the app; win-arm64 only to rule emulation in or out). It is never part of the application package.
set -euo pipefail
cd "$(dirname "$0")/../.."
out="${1:?usage: build-check.sh <output folder> [win-x64|win-arm64]}"
rid="${2:-win-x64}"
dotnet publish tools/placement-sync-check -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$out"
