#!/usr/bin/env bash
# Point the package files at a published release: version and SHA-256, taken from the release's own files.
#   packaging/bump.sh 1.6.0 [homebrew-tap folder] [scoop-bucket folder]
set -euo pipefail
V="${1:?version}"; TAP="${2:-}"; SCOOP="${3:-}"
cd "$(dirname "$0")"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
gh release download "v$V" -R hasanzadee/convertino -D "$T"
sum() { sha256sum "$T/$1" | cut -d' ' -f1; }

sed -i "s|<version>.*</version>|<version>$V</version>|" chocolatey/convertino.nuspec
sed -i "s|/download/v[0-9.]*/|/download/v$V/|; s|^\( *checksum64 *= \).*|\1'$(sum Convertino-Setup.exe)'|" chocolatey/tools/chocolateyinstall.ps1
sed -i "s|^pkgver=.*|pkgver=$V|; s|^pkgrel=.*|pkgrel=1|; s|^sha256sums=('[0-9a-f]*'|sha256sums=('$(sum convertino-linux-x64.tar.gz)'|" aur/PKGBUILD
if [ -n "$TAP" ]; then
  sed -i "s|^  version \".*\"|  version \"$V\"|; s|arm:   \"[0-9a-f]*\"|arm:   \"$(sum convertino-macos-arm64.zip)\"|; s|intel: \"[0-9a-f]*\"|intel: \"$(sum convertino-macos-x64.zip)\"|" "$TAP/Casks/convertino.rb"
fi
if [ -n "$SCOOP" ]; then
  sed -i "s|\"version\": \".*\"|\"version\": \"$V\"|; s|/download/v[0-9.]*/|/download/v$V/|; s|\"hash\": \"[0-9a-f]*\"|\"hash\": \"$(sum convertino-win-x64.zip)\"|" "$SCOOP/bucket/convertino.json"
fi
echo "package files now point at $V"
