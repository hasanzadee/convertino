#!/bin/sh
# Desktop entry, icons, AppStream and licences under the names a Flatpak needs. Run by the manifest: share.sh <share folder> <app id>
set -eu
S="$1"; ID="$2"; L=packaging/linux
V="$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' src/Directory.Build.props)"
D="$(date -u -d "@${SOURCE_DATE_EPOCH:-$(date +%s)}" +%F)"
mkdir -p "$S/applications" "$S/metainfo" "$S/licenses/$ID"
sed "s/\r\$//; s/^Icon=.*/Icon=$ID/" $L/convertino.desktop > "$S/applications/$ID.desktop"
for s in 64 128 256 512; do install -Dm644 $L/icons/convertino-$s.png "$S/icons/hicolor/${s}x$s/apps/$ID.png"; done
sed "s/\r\$//; s/@VERSION@/$V/g; s/@DATE@/$D/; s/>convertino.desktop</>$ID.desktop</" $L/$ID.metainfo.xml > "$S/metainfo/$ID.metainfo.xml"
install -m644 LICENSE "$S/licenses/$ID/"
cat THIRD-PARTY-NOTICES.md $L/notices/linux.md | tr -d '\r' > "$S/licenses/$ID/THIRD-PARTY-NOTICES.md"
