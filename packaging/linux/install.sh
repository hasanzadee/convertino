#!/usr/bin/env bash
# Convertino installer for Linux — per-user, no root needed.
#   ./install.sh            install from this folder (release tarball) or build from source
#   ./install.sh --uninstall
set -euo pipefail

APP_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/convertino"
BIN_DIR="$HOME/.local/bin"
APPS_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICON_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

say() { printf '\033[1;35m✿\033[0m %s\n' "$*"; }

# by the program itself, not its command line: started from the menu it runs as ~/.local/bin/convertino
stop_app() {
  local p exe real pids=""
  real="$(readlink -f "$APP_DIR/convertino" 2>/dev/null || true)"
  [ -n "$real" ] || return 0
  for p in /proc/[0-9]*; do
    exe="$(readlink "$p/exe" 2>/dev/null || true)"
    if [ "${exe% (deleted)}" = "$real" ]; then pids="$pids ${p#/proc/}"; fi
  done
  [ -n "$pids" ] || return 0
  kill $pids 2>/dev/null || true
  for p in 1 2 3 4 5 6 7 8 9 10; do kill -0 $pids 2>/dev/null || return 0; sleep 0.3; done
  kill -9 $pids 2>/dev/null || true
}

# Several copies can live side by side (this one, a .deb, an AppImage), and people write scripts of their own. A file is this
# installer's when it starts the program from here or, for the scripts, holds the line this installer has always written.
starts() { # what a .desktop file starts
  local t
  t="$(sed -n 's/^TryExec=//p' "$1" 2>/dev/null | head -1)"
  [ -n "$t" ] || t="$(sed -n 's/^Exec=//p' "$1" 2>/dev/null | head -1 | sed 's/^"\([^"]*\)".*/\1/; t; s/ .*//')"
  printf '%s\n' "$t"
}
ours() {
  local t
  [ -f "$1" ] || return 1
  t="$(starts "$1")"
  case "$t" in
    "") grep -qsE '^exec convertino menu \$(NAUTILUS|CAJA)_SCRIPT_SELECTED_FILE_PATHS$' "$1" && ! grep -qs "Convertino.AppImage --add-to-menu" "$1";;
    "$BIN_DIR/convertino"|"$APP_DIR/convertino") return 0;;
    *) return 1;;
  esac
}
# ours, or what it starts is gone
dead_or_ours() {
  local t
  if ours "$1"; then return 0; fi
  [ -f "$1" ] || return 1
  t="$(starts "$1")"
  case "$t" in "") return 1;; */*) [ ! -e "$t" ];; *) ! command -v "$t" >/dev/null 2>&1;; esac
}
free() { # may this name be written?
  if { [ ! -e "$1" ] && [ ! -L "$1" ]; } || dead_or_ours "$1"; then return 0; fi
  say "Left as it is, it isn't from this installer: $1"
  return 1
}
take() { if ours "$1"; then rm -f "$1"; fi; }

integrations() {
  local action="$1" f  # install | remove
  local nautilus="$HOME/.local/share/nautilus/scripts/Convertino"
  local nemo="$HOME/.local/share/nemo/actions/convertino.nemo_action"
  local dolphin="$HOME/.local/share/kio/servicemenus/convertino.desktop"
  local caja="$HOME/.config/caja/scripts/Convertino"
  local thunar="$HOME/.local/share/Thunar/sendto/convertino.desktop"
  local pcmanfm="$HOME/.local/share/file-manager/actions/convertino.desktop"
  if [ "$action" = remove ]; then for f in "$nautilus" "$nemo" "$dolphin" "$caja" "$thunar" "$pcmanfm"; do take "$f"; done; return; fi
  mkdir -p "$(dirname "$nautilus")" "$(dirname "$nemo")" "$(dirname "$dolphin")" "$(dirname "$thunar")" "$(dirname "$pcmanfm")"
  if free "$nautilus"; then
  cat > "$nautilus" <<'S'
#!/bin/sh
# Nautilus → right-click → Scripts → Convertino
IFS='
'
exec convertino menu $NAUTILUS_SCRIPT_SELECTED_FILE_PATHS
S
  chmod +x "$nautilus"
  if [ -d "$HOME/.config/caja" ] && free "$caja"; then mkdir -p "$(dirname "$caja")"; cp "$nautilus" "$caja"; sed -i 's/NAUTILUS_SCRIPT/CAJA_SCRIPT/' "$caja"; fi
  fi
  if free "$nemo"; then
  cat > "$nemo" <<S
[Nemo Action]
Name=Convertino
Comment=Convert or edit with Convertino
Exec="$BIN_DIR/convertino" menu %F
Icon-Name=convertino
Selection=notnone
Extensions=any;
S
  fi
  if free "$dolphin"; then
  cat > "$dolphin" <<S
[Desktop Entry]
Type=Service
MimeType=all/allfiles;inode/directory;
Actions=convertino
X-KDE-Priority=TopLevel

[Desktop Action convertino]
Name=Convertino…
Icon=convertino
Exec="$BIN_DIR/convertino" menu %F
S
  chmod +x "$dolphin"
  fi
  if free "$thunar"; then
  cat > "$thunar" <<S
[Desktop Entry]
Type=Application
Name=Convertino
Icon=convertino
Exec="$BIN_DIR/convertino" menu %F
S
  fi
  if free "$pcmanfm"; then
  cat > "$pcmanfm" <<S
[Desktop Entry]
Type=Action
Name=Convertino
Icon=convertino
Profiles=files;

[X-Action-Profile files]
MimeTypes=all/allfiles;inode/directory;
Exec="$BIN_DIR/convertino" menu %F
S
  fi
}

if [ "${1:-}" = "--uninstall" ]; then
  stop_app
  integrations remove
  # start at login, the menu entry and the hidden one the app writes for the desktop's shortcuts: another copy's stay
  for f in "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/convertino.desktop" "$APPS_DIR/convertino.desktop" "$APPS_DIR/io.github.hasanzadee.Convertino.desktop"; do take "$f"; done
  if [ "$(readlink -f "$BIN_DIR/convertino" 2>/dev/null)" = "$(readlink -f "$APP_DIR/convertino" 2>/dev/null)" ]; then rm -f "$BIN_DIR/convertino"; fi
  rm -rf "$APP_DIR"
  [ -e "$APPS_DIR/convertino.desktop" ] || find "$ICON_DIR" -name 'convertino.png' -delete 2>/dev/null || true
  say "Convertino removed (settings kept in ~/.config/convertino)."
  exit 0
fi

# 1. get the binaries: a release tarball has ./app, a source checkout gets built
if [ -x "$HERE/app/convertino" ]; then
  SRC="$HERE/app"
elif [ -f "$HERE/../../src/Convertino.Linux/Convertino.Linux.csproj" ]; then
  command -v dotnet >/dev/null || { echo "Building from source needs the .NET 10 SDK (https://dot.net)."; exit 1; }
  say "Building Convertino…"
  dotnet publish "$HERE/../../src/Convertino.Linux/Convertino.Linux.csproj" -c Release -r linux-x64 --self-contained true -o "$HERE/../../dist/linux-x64" -v q -nologo
  SRC="$HERE/../../dist/linux-x64"
else
  echo "Can't find Convertino binaries next to this script."; exit 1
fi

stop_app
say "Installing to $APP_DIR"
rm -rf "$APP_DIR"; mkdir -p "$APP_DIR" "$BIN_DIR" "$APPS_DIR"
cp -r "$SRC/." "$APP_DIR/"
chmod +x "$APP_DIR/convertino"
ln -sf "$APP_DIR/convertino" "$BIN_DIR/convertino"

for s in 64 128 256 512; do
  if [ -f "$HERE/icons/convertino-$s.png" ]; then
    mkdir -p "$ICON_DIR/${s}x${s}/apps"
    cp "$HERE/icons/convertino-$s.png" "$ICON_DIR/${s}x${s}/apps/convertino.png"
  fi
done
if free "$APPS_DIR/convertino.desktop"; then
  cp "$HERE/convertino.desktop" "$APPS_DIR/convertino.desktop"
  sed -i "s|^Exec=convertino|Exec=\"$BIN_DIR/convertino\"|" "$APPS_DIR/convertino.desktop"
fi
command -v update-desktop-database >/dev/null && update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q "$ICON_DIR" >/dev/null 2>&1 || true
integrations install

# 2. optional helpers
missing=()
for t in ffmpeg:ffmpeg pdftoppm:poppler-utils tesseract:tesseract-ocr soffice:libreoffice; do
  command -v "${t%%:*}" >/dev/null || missing+=("${t##*:}")
done
# speech to text runs on OpenMP
{ ldconfig -p 2>/dev/null || /sbin/ldconfig -p 2>/dev/null || echo libgomp.so.1; } | grep -q "libgomp\.so\.1" || missing+=(libgomp1)
if [ ${#missing[@]} -gt 0 ]; then
  say "Optional extras not found: ${missing[*]}"
  echo "   Debian/Ubuntu: sudo apt install ${missing[*]}"
  fedora="${missing[*]}"; fedora="${fedora/tesseract-ocr/tesseract}"; fedora="${fedora/libgomp1/libgomp}"
  arch="${missing[*]}"; arch="${arch/poppler-utils/poppler}"; arch="${arch/tesseract-ocr/tesseract tesseract-data-eng}"; arch="${arch/libreoffice/libreoffice-fresh}"; arch="${arch/libgomp1/gcc-libs}"
  echo "   Fedora:        sudo dnf install $fedora"
  echo "   Arch:          sudo pacman -S $arch"
fi

case ":$PATH:" in *":$BIN_DIR:"*) ;; *) say "Add $BIN_DIR to your PATH to use the 'convertino' command.";; esac
if [ "${XDG_SESSION_TYPE:-}" = "wayland" ]; then
  say "Wayland session: drag + Shift works over X11 (XWayland) apps; right-click files → Convertino works everywhere."
fi
nohup "$APP_DIR/convertino" >/dev/null 2>&1 &
say "Convertino is running — drag any file and tap Shift."
