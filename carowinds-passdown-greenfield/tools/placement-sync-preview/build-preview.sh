#!/usr/bin/env bash
# Phase 43D3: builds the developer check of the synchronization screens as one Windows program. Never part of the application package.
set -euo pipefail
cd "$(dirname "$0")/../.."
out="${1:?usage: build-preview.sh <output folder> [win-x64|win-arm64]}"
rid="${2:-win-x64}"
dotnet publish tools/placement-sync-preview -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$out"
