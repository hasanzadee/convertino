#!/usr/bin/env bash
# The Flatpak of this checkout as one file to install, built from source and offline as on Flathub.
#   packaging/linux/make-flatpak.sh <output folder>
# Needs flatpak, flatpak-builder and elfutils, with flathub added; what the manifest names is installed for this user (2 GB).
# Its build folders are kept in $FLATPAK_BUILD (default: a temporary folder, removed at the end).
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
ID=io.github.hasanzadee.Convertino
mkdir -p "${1:?usage: make-flatpak.sh <output folder>}"; OUT="$(cd "$1" && pwd)"
VERSION="$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' "$ROOT/src/Directory.Build.props")"
if [ -n "${FLATPAK_BUILD:-}" ]; then B="$FLATPAK_BUILD"; mkdir -p "$B"
else B="$(mktemp -d "${TMPDIR:-/tmp}/convertino-flatpak.XXXXXX")"; trap 'rm -rf "$B"' EXIT; fi
rm -rf "$B/source" "$B/manifest"; mkdir -p "$B/source" "$B/manifest"
# only what the build reads: not dist/, bin/, obj/
tar -C "$ROOT" -c --exclude=bin --exclude=obj src/Directory.Build.props src/Directory.Build.targets src/Convertino.Core src/Convertino.Linux packaging/linux LICENSE THIRD-PARTY-NOTICES.md | tar -C "$B/source" -x
tr -d '\r' < "$HERE/flatpak/$ID.yml" | sed "s|path: ../../..|path: $B/source|" > "$B/manifest/$ID.yml"
cp "$HERE/flatpak/nuget-sources.json" "$B/manifest/"
export SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-$(git -C "$ROOT" log -1 --format=%ct 2>/dev/null || date +%s)}"
flatpak-builder --user --force-clean --disable-rofiles-fuse --install-deps-from=flathub --state-dir="$B/state" --repo="$B/repo" "$B/app" "$B/manifest/$ID.yml"
F="$OUT/Convertino-$VERSION-$(flatpak --default-arch).flatpak"
flatpak build-bundle --runtime-repo=https://dl.flathub.org/repo/flathub.flatpakrepo "$B/repo" "$F" "$ID"
echo "$F ($(du -h "$F" | cut -f1))"
