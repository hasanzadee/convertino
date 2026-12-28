#!/usr/bin/env bash
# A .deb of an already published Convertino, for Debian 12+, Ubuntu 22.04+ and what is made from them (x64: also Debian 11, Ubuntu 20.04).
#   dotnet publish src/Convertino.Linux -c Release -r linux-x64 --self-contained -o out/app
#   packaging/linux/make-deb.sh out/app out [x64|arm64]
# Needs dpkg-deb. Everything goes under /usr; there are no maintainer scripts, so nothing ever touches a home folder,
# and a per-user install (install.sh) keeps working beside it: the user's own copy comes first in PATH and in the menu.
. "$(dirname "$0")/common.sh"
DEB_ARCH=amd64; [ "$ARCH" = x64 ] || DEB_ARCH=arm64
R="$T/root"
stage "$R"
# Updates.cs: this copy belongs to dpkg and never replaces itself
echo deb > "$R/usr/lib/convertino/package"

# the name desktop portals know the app by (GNOME refuses one without dots); hidden, the menu has convertino.desktop
printf '[Desktop Entry]\nType=Application\nName=Convertino\nExec=convertino\nTryExec=convertino\nIcon=convertino\nNoDisplay=true\n' > "$R/usr/share/applications/$ID.desktop"
a() { mkdir -p "$(dirname "$R$2")"; sed 's/\r$//' "$HERE/actions/$1" > "$R$2"; }
a convertino.nemo_action /usr/share/nemo/actions/convertino.nemo_action
a dolphin-convertino.desktop /usr/share/kio/servicemenus/convertino.desktop
a pcmanfm-convertino.desktop /usr/share/file-manager/actions/convertino.desktop
a thunar-convertino.desktop /usr/share/Thunar/sendto/convertino.desktop
a convertino-nautilus.py /usr/share/nautilus-python/extensions/convertino.py
a convertino-nautilus.py /usr/share/caja-python/extensions/convertino-caja.py

D="$R/usr/share/doc/convertino"
mkdir -p "$D" "$R/usr/share/man/man1" "$R/usr/share/lintian/overrides" "$R/DEBIAN"
sed 's/\r$//' "$HERE/convertino.1" | gzip -9n > "$R/usr/share/man/man1/convertino.1.gz"
notices | gzip -9n > "$D/THIRD-PARTY-NOTICES.md.gz"
ln -s ../../../lib/convertino/licenses "$D/licenses"
{
  printf 'Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/\nUpstream-Name: Convertino\nSource: https://github.com/hasanzadee/convertino\nComment: The libraries that come with it are listed in THIRD-PARTY-NOTICES.md.gz.\n\nFiles: *\nCopyright: %s\nLicense: Expat\n' \
    "$(sed -n 's/^Copyright (c) //p' "$ROOT/LICENSE" | tr -d '\r' | head -1)"
  sed '1,/^Copyright/d; s/\r$//' "$ROOT/LICENSE" | sed '/./,$!d; s/^$/./; s/^/ /'
} > "$D/copyright"
printf 'convertino (%s) stable; urgency=medium\n\n  * See https://github.com/hasanzadee/convertino/releases/tag/v%s\n\n -- hasanzadee <30472052+hasanzadee@users.noreply.github.com>  %s\n' \
  "$VERSION" "$VERSION" "$(date -u -R -d "@$EPOCH")" | gzip -9n > "$D/changelog.gz"
sed 's/\r$//' "$HERE/lintian-overrides" > "$R/usr/share/lintian/overrides/convertino"

cat > "$R/DEBIAN/control" <<C
Package: convertino
Version: $VERSION
Architecture: $DEB_ARCH
Maintainer: hasanzadee <30472052+hasanzadee@users.noreply.github.com>
Installed-Size: $(du -k -s --apparent-size "$R/usr" | cut -f1)
Section: utils
Priority: optional
Homepage: https://hasanzadee.github.io/convertino/
Depends: libc6 (>= 2.29), libgcc-s1, libgomp1, libstdc++6, zlib1g, libfontconfig1, libx11-6, libxext6, libxi6, libxrandr2, libxcursor1, libice6, libsm6, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66, libssl3t64 | libssl3 | libssl1.1, ca-certificates
Recommends: ffmpeg, poppler-utils, tesseract-ocr, ghostscript, xdg-utils, libglib2.0-bin, xdg-desktop-portal, libsecret-tools
Suggests: libreoffice, python3-nautilus, python3-caja, xclip, wl-clipboard
Description: convert and edit files from a radial menu
 Drag a file and a flower opens under the pointer. Each petal is something you
 can do with that file: another format, crop, compress, merge, sign, trim,
 recognise the text. The result appears beside the original, which is never
 changed, and everything runs on this computer.
 .
 On Wayland files are dragged onto a small tab at the edge of the screen, or
 opened from the file manager or with a shortcut.
C
(cd "$R" && find usr -type f -print0 | sort -z | xargs -0 md5sum > DEBIAN/md5sums)
find "$R" -newermt "@$EPOCH" -exec touch -h -d "@$EPOCH" {} +
F="$OUT/convertino_${VERSION}_$DEB_ARCH.deb"
dpkg-deb --root-owner-group -Zxz --build "$R" "$F" >/dev/null
echo "$F ($(du -h "$F" | cut -f1))"
