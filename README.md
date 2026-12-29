<div align="center">

<img src="packaging/linux/icons/convertino-256.png" width="112" alt="Convertino logo" />

# Convertino

**Drag a file. Tap Shift. Pick a petal.**

A radial converter & quick editor for Windows, Linux and macOS. Start dragging any file, tap <kbd>Shift</kbd> (or the key you pick: <kbd>Shift</kbd> twice, <kbd>Ctrl</kbd>, <kbd>Alt</kbd>), and a glass flower blooms under your cursor. Drop the file on a petal and the result lands right next to the original.

[![Build](https://github.com/hasanzadee/convertino/actions/workflows/ci.yml/badge.svg)](https://github.com/hasanzadee/convertino/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/hasanzadee/convertino?color=cba6f7&label=release)](https://github.com/hasanzadee/convertino/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-f5c2e7.svg)](LICENSE)
![Platforms](https://img.shields.io/badge/platforms-Windows%2010%2F11%20%C2%B7%20Linux%20%C2%B7%20macOS%2013%2B-89b4fa)

<img src="docs/demo.gif" width="860" alt="Dragging a photo and tapping Shift: the Convertino flower opens, Shift turns to the tools, typing finds Erase, and an island is painted out of the photo" />

<sub>The wait while it erases is cut. Photo: <a href="https://www.flickr.com/photos/danielbuechele/6061409035/">danielbuechele</a>, CC BY 2.0</sub>

</div>

---

**[Try the gesture in your browser →](https://hasanzadee.github.io/convertino/)**

## Why

Converting a file usually means opening an app, finding *Export…*, picking a format, picking a folder. Convertino turns that into one gesture you're already halfway through: you were dragging the file anyway.

- **No windows to open.** The flower appears where your cursor is, and only while you drag.
- **Nothing to configure.** The output goes beside the source (`photo.heic` → `photo.jpg`), never overwriting anything.
- **Offline.** Every conversion, OCR and the AI models run on your machine. Only translation, the assistant petals and the time stamp of a signature can use a server, if you choose one.
- **Fast.** Most image conversions finish in under 100 ms. Long jobs (video, office documents) show a progress card you can cancel.

## Highlights

| | |
|---|---|
| 🔮 **Live preview** | Hover a petal and the centre shows the result — the B&W version, the square, the cut-out on a checkerboard — and every format petal shows what the file would weigh (`AVIF 127 KB`, `PNG 4.4 MB`). Estimated within a blink, exact a moment later: the petals run while you aim, so the drop is instant |
| 📋 **No drag needed** | <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd> opens the flower for **whatever you copied**: files from Explorer / Finder / a file manager, a picture, text or a link. <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>A</kbd> **captures an area of the screen** and opens the flower for it (Copy, Text, Read QR, Annotate, JPG, PDF…). Every result card has **Copy**, straight back to the clipboard ([more](#clipboard--screenshots)) |
| ✿ **Rings** | **Convert** (formats), **Tools** (editors & actions) and, for images, **More tools** (one tap: Half, Full HD, B&W) and **More formats** (TIFF, ICO, BMP, JPEG XL, QOI…). Tap the key again, press <kbd>Tab</kbd> or turn the mouse wheel mid-drag to flip between them. |
| 🖼 **Images** | PNG · JPG · WEBP · AVIF · GIF · PDF · TIFF · ICO · BMP · JPEG XL · QOI, from anything ImageMagick reads (HEIC, PSD, RAW, SVG…); **Half**, **Full HD** (fit in 1920 × 1080) and **B&W** in one tap |
| 🌐 **From the browser** | Drag a picture, a file or a link straight out of Chrome, Edge, Firefox or Safari and tap <kbd>Shift</kbd>: **Save** it, convert it, edit it — or for a link **Download**, **QR** and **Shortcut**. Results land in Downloads, marked as coming from the internet |
| 📄 **Documents** | DOCX · XLSX · PPTX · ODT · ODS · ODP · RTF → PDF **without an office suite** (with Microsoft Office or LibreOffice installed, those do it), PDF ⇄ DOCX, slides → PNG, Markdown → PDF/DOCX/EPUB |
| 🌍 **Web pages** | HTML / MHTML → PDF, PNG, DOCX, Markdown, EPUB; drop several and **One PDF** joins them, with bookmarks |
| 📚 **Books & comics** | EPUB · FB2 · MOBI/AZW → PDF, DOCX, EPUB, TXT, Markdown; CBZ → PDF, pictures → CBZ |
| ✉️ **Mail** | EML · MSG · MBOX → PDF, HTML, TXT, and **Attachments** saves what's attached. Scripts and remote pictures (trackers) in a message never load |
| 📐 **AutoCAD** | DWG ⇄ DXF, → PDF, SVG, PNG (no AutoCAD needed) |
| 🧊 **3D models** | STL · OBJ · PLY · OFF · 3MF · GLB between each other, or a shaded PNG; glTF is read too |
| 🅰️ **Fonts** | TTF / OTF ⇄ WOFF2 ⇄ WOFF, TTC → its fonts, a PDF specimen |
| 🗺 **Maps & contacts** | GPX ⇄ KML/KMZ ⇄ GeoJSON ⇄ CSV, or the track drawn; vCard and iCalendar ⇄ CSV |
| 🧾 **Data** | JSON ⇄ YAML ⇄ TOML ⇄ XML, JSON / CSV ⇄ XLSX (every sheet), CSV / XLSX → Markdown and HTML tables, JSON Lines, Pretty / Minify for JSON, XML and CSS; no office suite needed ([rules](docs/data-formats.md)) |
| 🎞 **Video & audio** | MP4 · WEBM · GIF · MOV · MKV · MP3 · WAV · FLAC · OGG · OPUS · M4A, plus compress, 720p, mute, grab frame, loudness, trim silence |
| 💬 **Subtitles** | SRT ⇄ VTT ⇄ ASS/SSA (and LRC) with exact timings and italics, a video's subtitle track → SRT |
| 🔡 **Encodings** | Any text file (TXT, MD, CSV, JSON, SRT…) → UTF-8 from Windows-1251/1252/1254, KOI8-R, DOS 866 or UTF-16; LF ⇄ CRLF |
| ✂️ **Editors** | **Crop**, **Add BG** (screenshot beautifier), **Annotate** (arrows, text, numbered steps, highlighter), **Redact** (pixelate / blur / black, *find text automatically*), **Adjust** (light, colour, sharpen, vignette, rotate, resize) |
| 🤖 **Photo AI** | **Cut out** the background, **Upscale** ×2 / ×4, **Erase** an object, **Blur faces** and number plates. Offline; each model is [downloaded only if you want it](#ai-models-optional) |
| 🪪 **ID photo & Scan** | Passport and ID formats with a head-height guide and a 10×15 cm print sheet; a photographed page straightened into a clean scan |
| 🎯 **Fit into a size** | A video, photo or PDF under 10 / 20 / 25 / 50 / 100 MB or your own limit, for chats and e-mail |
| ✂️ **Video** | **Trim** on a timeline, **Join**, **Burn in** subtitles, **9:16** for Reels and TikTok |
| 🎙 **Speech & sound** | Speech → TXT / SRT / VTT with Whisper, offline; **Denoise**, **Clean voice**, vocals and music apart |
| 🌐 **Translate** | Word, Excel, PowerPoint, OpenDocument, PDF, HTML, Markdown, EPUB, subtitles and text into another language, with layout and formatting kept, or straight into another format. Offline, or with your own Google Cloud, DeepL, LibreTranslate or Ollama ([how](#translating)) |
| 💬 **Do it** | Say what you want in your own words (`under 5 MB, without the GPS, as a PDF`, `в вебп и поменьше`). Convertino shows the steps first; nothing runs before you press Run. Common requests in English, Russian, Azerbaijani and Turkish need no AI model |
| 🧮 **Data** | A photo, scan or PDF of a receipt, invoice or waybill → an Excel workbook: seller, tax number, date, totals, VAT and the lines, with sums checked and doubtful places marked. Look it over before you use the numbers |
| ❓ **Ask** | A short summary of a document and answers to your questions, with the page and the quoted words they rest on. Needs an AI model, on your computer or on a server you choose ([how](#the-assistant)) |
| 🔊 **Read aloud** | A document, book, web page, PDF, text or subtitles → MP3, M4A, OPUS, WAV or an M4B audiobook with chapters. The voices of your system, or better ones downloaded only if you want them ([more](#read-aloud)) |
| 🔴 **Screen recording** | An area, a window or the whole screen as MP4 or GIF, with pause, the pointer, and on request the computer's sound and the microphone ([more](#recording-the-screen)) |
| 🔤 **Text** | Copy text from images and scanned PDFs (Windows OCR / Apple Vision / Tesseract) |
| 🧹 **Clean** | Strip EXIF & GPS — losslessly for JPEGs; strip PDF metadata |
| 🗜 **Compress** | Smart image compression with the savings shown: `1.2 MB → 340 KB (−72%)` |
| 📑 **PDF tools** | Merge, split, rotate, page numbers, cover image, extract every image at original quality, compress (with Ghostscript); **Searchable** scans, **Sign** with a picture or stamp, or with a **Certificate** ([a digital signature](#digital-signatures)), **Watermark**, **Password** / **Unlock**, **Fill in** forms, tables → XLSX |
| 🗐 **Pages of a PDF** | See every page of one or several PDFs, drag them into order, turn, delete, duplicate, add blank pages, pictures or pages of another PDF, save a selection on its own. Links, bookmarks, form fields and picture quality stay; undo and the keyboard work |
| 🔍 **Compare** | Drop two documents together: a report with every added and removed word marked |
| ✍️ **Rename** | Many files by a pattern (`{taken}_{n:3}`), with a live preview and Undo |
| 📱 **To phone** | A QR code, and the phone fetches the files over your own Wi-Fi, or sends you some |
| 🗂 **Shelf** | Collect files from several folders, then open one flower for all of them |
| 🔎 **Search & favourites** | Type `pdf` while the flower is open; reorder, hide and star petals in the panel |
| 🧩 **Plugins** | Petals made by other people. A catalogue to browse, search and install from; every plugin shows its commands and waits for your yes. Nine to start with: subtitle shift, file list, folder checksums, CSV check, log digest, link tools, text tidy, sound picture, playback speed ([docs](docs/PLUGINS.md)) |
| 📥 **Watch folders** | New files in a folder convert by themselves into its `Converted` subfolder (panel, or `convertino watch`) |
| 🧪 **Recipes** | Chain petals into one: *Web-ready* = Full HD → WEBP → Clean, *Email PDF* = PDF → Compress, *Insta square* = Square → JPG. They get a ring of their own right after Convert; make them in the panel (one-click templates or a small builder), with `convertino recipe add` or in `recipes.json`. Only the final result lands ([how](#recipes-and-your-own-commands)) |
| ⚙️ **Your commands** | Your own programs as petals (`optipng`, `ffmpeg`, an upload script…) with `{in}` / `{out}` placeholders, run without a shell so file names can't inject anything; they can be recipe steps too |
| 📂 **Save results** | Next to the original, in a subfolder, or in one fixed folder, for every petal; a recipe can pick its own place |
| 🚦 **Hundreds of files** | Drop a whole folder's worth on a petal and it becomes a queue: pause it, stop it, retry what failed. One bad file doesn't stop the rest. After a restart Convertino asks whether to go on, and files that are done aren't made twice |
| ⚡ **Video on the graphics chip** | MP4, MOV, 720p, vertical video and burned-in subtitles use the hardware encoder when it really works on your computer, and x264 otherwise. The files come out somewhat bigger; Compress and Fit into a size always use x264. Switch it off in the panel |
| 🗃 **Archives** | Extract ZIP · 7Z · RAR · TAR · TAR.GZ / BZ2 / XZ · GZ · BZ2 · XZ into a new folder, refusing `../` and absolute paths, skipping links and stopping decompression bombs; pack folders as ZIP · 7Z · TAR.GZ |
| 🧰 **File tools** | Split big files into 25 / 50 / 100 MB… parts and join the `.001` back; find duplicates (an HTML report, nothing is deleted); verify a `.sha256` / `SHA256SUMS` (*Matches ✓*); copy MD5 · SHA-1 · SHA-256 · SHA-512 |
| 🧰 **Image tools** | One tap, no questions: **Messenger** (≤ 2560 px JPEG, GPS gone), **Square** (blurred fill), **Rounded** (corners + shadow), **Palette**, **Favicon** set, **Copy** the picture itself, **Read QR** / make a **QR** from a text or link file; for several images **Contact sheet**, **Slideshow** (GIF + WEBP) and **Compare** |
| 📦 **Everything else** | Copy path, data URI |
| 🎨 **Themes** | Catppuccin **Mocha** & **Latte**, **Sunset**, **Graphite** |
| 🌍 **Languages** | English · Русский · Azərbaycanca · Türkçe · Українська · Deutsch · Español · Français · Português (Brasil) · 简体中文 · 日本語 — follows your system language, switch any time under **Language** in the panel or the tray / menu-bar menu |
| 📊 **Activity** | The tray / menu-bar panel charts your last two weeks: files handled, space saved, day streak, favourite actions |
| ⌨️ **CLI** | `convertino convert IMG_0042.HEIC --to jpg` — the same engine without the UI; `convertino clip` saves what's on the clipboard |

<div align="center">
<img src="docs/live-preview.png" width="100%" alt="Live preview: the WEBP petal shows 249 KB (−84%) in the centre with the other formats' sizes on their petals; Cut out shows the result on a checkerboard; Square shows 3840×3840 · 1.04 MB" />
<sub>Live preview: real sizes on the format petals · the cut-out before you drop · Square's result and size</sub>
</div>

<div align="center">
<img src="docs/themes.png" width="100%" alt="The four themes: Mocha, Sunset (tools ring), Latte (PDF ring), Graphite" />
<sub>Mocha · Sunset (Tools ring) · Latte (PDF ring) · Graphite</sub>
</div>

## Install

### Windows 10 / 11

Get it from the [**Microsoft Store**](https://apps.microsoft.com/detail/9NMJVM0X1043): signed by Microsoft, and the Store keeps it up to date.

Or download **`Convertino-Setup.exe`** from the [latest release](https://github.com/hasanzadee/convertino/releases/latest) and run it. It isn't code-signed, so SmartScreen may ask first (*More info → Run anyway*).

Or with [Chocolatey](https://community.chocolatey.org/packages/convertino):

```powershell
choco install convertino
```

Or with [Scoop](https://scoop.sh):

```powershell
scoop bucket add hasanzadee https://github.com/hasanzadee/scoop-bucket
scoop install hasanzadee/convertino
```

Or without a setup program:

1. Download **`convertino-win-x64.zip`** from the same page and unzip it.
2. Run `install.ps1` (right-click → *Run with PowerShell*, or):

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```

Convertino installs per-user to `%LOCALAPPDATA%\Programs\Convertino` (no admin rights), adds a Start-menu entry and **Send to → Convertino**, starts in the tray and launches with Windows (toggle it in the tray panel). Click the tray icon for the panel (theme, options, recent files; closes on Esc or a click outside); right-click it for a quick menu with **Quit Convertino**. For video and audio petals install ffmpeg: `winget install Gyan.FFmpeg`; for PDF compression, Ghostscript: `winget install ArtifexSoftware.GhostScript`.

<div align="center">
<img src="docs/panel.png" width="320" alt="The tray panel: two weeks of activity, themes and options" />
</div>

### Linux

Take one file from the [latest release](https://github.com/hasanzadee/convertino/releases/latest) (`X` is the version):

| File | For | How |
|---|---|---|
| `convertino_X_amd64.deb`, `_arm64.deb` | Debian 12+, Ubuntu 22.04+ (x64 also Ubuntu 20.04, without speech to text) | `sudo apt install ./convertino_X_amd64.deb`; for an update install the next one over it |
| `Convertino-X-x86_64.AppImage`, `-aarch64` | any distribution with glibc 2.29 or later (speech to text needs 2.34) | make it executable and start it; `--add-to-menu` puts it into the menu and the file managers |
| `Convertino-X-x86_64.flatpak` | everything with Flatpak | `flatpak install --user Convertino-X-x86_64.flatpak`; the same with the next file for an update |
| `convertino-linux-x64.tar.gz` | per user, no root, updates itself | `tar xf convertino-linux-x64.tar.gz && cd convertino && ./install.sh` |

- **AppImage** without FUSE: `APPIMAGE_EXTRACT_AND_RUN=1 ./Convertino-X-x86_64.AppImage`. `--remove-from-menu` takes it out of the menu again.
- **Flatpak** sees Desktop, Documents, Downloads, Pictures, Videos, Music and mounted drives; for another folder run `flatpak override --user --filesystem=/that/folder io.github.hasanzadee.Convertino`. ffmpeg and text recognition (12 languages) are inside. It can't use Ghostscript, LibreOffice or a browser, so no smaller PDFs, no HTML → PDF and no exact office layout. On sway the flower opened from a Flatpak appears where the pointer was last seen, not always where it is now.
- Convertino never makes itself the program that opens your files by double click.

The `install.sh` of the `.tar.gz` adds the `convertino` command, a desktop entry, autostart, and a **Convertino** entry in the right-click menu of Nautilus, Nemo, Dolphin, Caja, Thunar (Send To) and PCManFM; the .deb and the AppImage bring the same. Click the tray icon (or **Open panel**, the first item of its menu) for the panel: activity, theme, options, recent files. Optional helpers it will offer to install:

```bash
sudo apt install ffmpeg poppler-utils tesseract-ocr libreoffice ghostscript   # Debian / Ubuntu
sudo dnf install ffmpeg poppler-utils tesseract libreoffice       # Fedora
sudo pacman -S ffmpeg poppler tesseract tesseract-data-eng libreoffice-fresh   # Arch
```

**Copy image** hands the picture to `wl-copy` on Wayland (package `wl-clipboard`) or `xclip` on X11; the card tells you which one is missing.

<img src="docs/linux-tools.png" width="300" align="right" alt="The Tools ring on Linux (Avalonia build) over a file manager" />

> **Wayland.** The drag + <kbd>Shift</kbd> gesture needs to see the pointer and keyboard everywhere, which X11 allows and Wayland (by design) does not, so there it works only over X11 apps. Instead: a **drop tab** at the edge of the screen that opens the flower while you hold files over it (panel → *Drop tab at the edge*, or `convertino menu --tab`); **shortcuts** given by the desktop (KDE Plasma 6, GNOME 48+), or bound by hand to `convertino menu --clipboard`, `--capture` and `--record`; and **right-click → Convertino**. A note at the first start says what works on your desktop. sway and other wlroots desktops need `wl-clipboard` for the clipboard.

### macOS 13 or later (Apple silicon or Intel)

> **Status: tested on a real Mac** (MacBook M4, macOS 27): conversions, HEIC, video, PDF rendering, Vision OCR, Cut out, the glass flower on Retina and an external display, and dragging from Finder with the trigger key. Every CI run also tests the build on GitHub's macOS runners (Apple silicon and Intel), including the gesture with synthetic input. If something doesn't work on your Mac, please [send a macOS report](https://github.com/hasanzadee/convertino/issues/new?template=macos_report.yml).

Paste this into Terminal (it picks the build for your chip, and the same line updates it later):

```bash
curl -fsSL https://raw.githubusercontent.com/hasanzadee/convertino/main/packaging/macos/get.sh | bash
```

Or with [Homebrew](https://brew.sh):

```bash
brew install --cask hasanzadee/tap/convertino
```

Or by hand: download **`convertino-macos-arm64.zip`** (Apple silicon: M1 and later) or **`convertino-macos-x64.zip`** (Intel) from the [latest release](https://github.com/hasanzadee/convertino/releases/latest), unzip it and run `cd ~/Downloads/convertino && ./install.sh`. Use the installer rather than dragging `Convertino.app` into Applications yourself: Convertino isn't notarized by Apple (that needs a paid developer account), so a copy downloaded with a browser gets *"Apple could not verify Convertino"*; the installer and the line above don't.

The installer copies `Convertino.app` to `~/Applications`, adds the `convertino` command (`~/.local/bin`) and a **Quick Actions → Convertino** entry to Finder's right-click menu, and starts Convertino in the menu bar; it opens at login (toggle it in the panel). Click the menu-bar icon for the panel: activity, theme, options, recent files; right-click (or Control-click) it for the menu. `./install.sh --uninstall` removes it again. Optional helpers:

```bash
brew install ffmpeg-full             # video & audio petals (plain ffmpeg works too, without Burn in and HDR colours)
brew install ghostscript             # PDF compression
brew install --cask libreoffice      # Excel / PowerPoint petals (Word works without it, via macOS's own text system)
```

On an Intel Mac Homebrew no longer has ready-made ffmpeg builds and compiles it for an hour or more; [MacPorts](https://www.macports.org) (`sudo port install ffmpeg`) is found too.

PDF rendering and OCR use what's built into macOS (CoreGraphics, the Vision framework), so they need nothing extra.

**Permissions.** Convertino watches the mouse buttons and the trigger key by polling their state (no keyboard tap). That works without any permission (seen on a MacBook M4 with macOS 27 and in CI), and no Accessibility or Screen Recording access is needed either: the frosted glass is the system's own blur. Only *Capture an area* and *Record an area* ask for Screen Recording, the first time you use them, and the microphone is asked for only when you switch it on for a recording. If the flower doesn't open on your Mac, macOS may be holding back the Shift key: click the first-start card (or *Input Monitoring…* in the menu you get by right-clicking the menu-bar icon), switch Convertino on in *System Settings → Privacy & Security → Input Monitoring*, then quit and reopen Convertino.

**Gatekeeper.** Convertino isn't signed with an Apple Developer ID or notarized. `install.sh` clears the download quarantine for the copy it installs, so it opens normally. If you move `Convertino.app` somewhere yourself instead, macOS says it *can't verify* the app: click *Done*, open *System Settings → Privacy & Security*, scroll down to *"Convertino" was blocked…* and click **Open Anyway** (once). Or, in Terminal: `xattr -dr com.apple.quarantine /path/to/Convertino.app`.

Intel Macs get every petal except **Cut out**: ONNX Runtime ships no Intel-Mac build.

### AI models (optional)

No model comes with Convertino. A petal that needs one says how big it is and asks before the first download; after that it works offline. Or fetch them ahead:

```bash
convertino model list
convertino model install cutout
```

| For | Model | Size |
|---|---|---|
| Cut out | BiRefNet-lite (MIT) | 214 MB |
| Upscale | Real-ESRGAN x4v3 (BSD-3) | 5 MB |
| Erase | LaMa (Apache-2.0) | 88 MB |
| Blur faces, plates | YuNet (MIT), LPD-YuNet (Apache-2.0) | 4 MB |
| Speech to text | Whisper base / small / large (MIT) | 141 / 465 / 547 MB |
| Clean voice | DeepFilterNet3 (MIT) | 8 MB |
| Vocals and music | Spleeter (MIT) | 38 MB |
| Translate | Firefox Translations (MPL-2.0), one for each language | 26–69 MB |
| Read aloud: Russian and Azerbaijani | Silero v5 CIS (MIT) | 141 MB |
| Read aloud: English | Paradee-8M (Apache-2.0) | 20 MB |
| Do it, Data, Ask | Qwen3.5 2B / 4B (Apache-2.0), run by llama.cpp (MIT) | 1.3 / 2.6 GB |

Speech: *small* is fine for the big languages; for Azerbaijani and other smaller ones take *large*. Models that run on ONNX Runtime need Apple silicon on a Mac; Whisper, Translate and the assistant also run on Intel, and Read aloud uses the system's voices there. On Linux speech needs `libgomp1`. Don't want any of it? Turn off **AI petals** in the panel.

## Using it

| Gesture | What happens |
|---|---|
| Drag file(s) · tap <kbd>Shift</kbd> | The flower opens under the cursor on the **Convert** ring |
| <kbd>Shift</kbd> again, <kbd>Tab</kbd> or the mouse wheel | Next ring: **Convert** → **Tools** → **More tools** → **More formats** (images) → Convert; the centre names the ring for a moment. <kbd>Shift</kbd>+<kbd>Tab</kbd> or wheel up goes back, so the rarer formats are one step back from Convert |
| Hover a petal *(pictures)* | The centre shows the result and its size; format petals show what each file would weigh — `≈` while estimated, exact once worked out |
| Drop on a petal | Runs it; the result appears beside the source and a card shows the outcome. If the preview already worked it out, it's there the instant you drop |
| Drop on the centre · drag away · <kbd>Esc</kbd> | Cancel — nothing happens, the flower fades |
| Double-tap <kbd>Shift</kbd> in Explorer / on the desktop *(Windows)* | Same flower for the selected files — click a petal |
| Right-click → **Send to → Convertino** *(Windows)* | Same flower for the selected files |
| Right-click → **Convertino** *(Linux file managers)* | Same flower for the selected files |
| Right-click → **Quick Actions → Convertino** *(macOS Finder)* | Same flower for the selected files |
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd> (<kbd>⌃</kbd><kbd>⌥</kbd><kbd>X</kbd> on macOS) | The flower for what's on the clipboard, at the cursor — click a petal |
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>A</kbd> (<kbd>⌃</kbd><kbd>⌥</kbd><kbd>A</kbd> on macOS) | Capture an area of the screen, then its flower where you let go |
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>D</kbd> (<kbd>⌃</kbd><kbd>⌥</kbd><kbd>R</kbd> on macOS) | Record an area of the screen; the same keys stop it |
| Click the result card | Open the file · folder icon reveals it · copy icon puts the result on the clipboard · × cancels a running job |

The interface speaks your system's language when there's a translation for it (English otherwise). To pick another one, open **Language** in the tray panel or the tray / menu-bar menu: the panel, the menus and the next flower switch at once, no restart. The command line always speaks English.

<kbd>Shift</kbd> is the default. To use another key, pick it under **Open with** in the tray panel or the tray / menu-bar menu: <kbd>Shift</kbd>, <kbd>Shift</kbd> twice, <kbd>Ctrl</kbd> or <kbd>Alt</kbd> (<kbd>⌃ Control</kbd> / <kbd>⌥ Option</kbd> on macOS). The gestures above then use that key.

The wheel flips the rings while the pointer is over the flower; a touchpad swipe or a quick spin counts as one flip. On Windows, Tab and the wheel don't reach the window behind the flower while it's open; <kbd>Alt</kbd>+<kbd>Tab</kbd>, <kbd>Win</kbd>+<kbd>Tab</kbd> and <kbd>Ctrl</kbd>+<kbd>Tab</kbd> stay the system's (unless that modifier is your trigger key). On Linux and macOS Convertino only watches them, so they reach the app behind as well: in Linux click mode, Tab also moves the focus in the file manager. On macOS, Tab during a drag needs Input Monitoring (like <kbd>Esc</kbd>, see *Permissions* above); in the Quick Action's flower it always works.

While dragging over a petal, the caption under the Explorer drag image says what will happen (*Convert to DOCX*, *Crop*…). Convertino always copies — even though <kbd>Shift</kbd> normally means *move*, the source file is never touched.

### Dragging from the browser

Drag a picture, a file link or any link out of a web page, tap <kbd>Shift</kbd> and the flower opens just like for a file. Its petals are picked before anything is downloaded, from what the drag says (the picture's type, the file name, the link's extension): a picture gets **Save** followed by the image rings, a PDF link gets **Save** and the PDF petals, and a link to a page gets **Download** · **QR** (a QR code of the link) · **Shortcut** (`.url` on Windows, `.webloc` on macOS, a `.desktop` link on Linux).

Drop on a petal and Convertino takes the original file the browser hands over with the drag (most pictures need no download at all: a virtual file on Windows, a file promise on macOS, a direct save on Linux), or downloads it: http, https and `data:` only, up to 2 GB, no cookies or passwords sent, every redirect checked, with progress and cancel on the card. The real type is read from the file itself, so a `photo.jpg` that is a PNG becomes `photo.png`, and file names from the server lose folders, device names (`CON`) and look-alike tricks. The server can't turn what you picked into another type: a program sent in place of a picture is refused, and program or Explorer-active types you didn't see before the drop (`.exe`, `.url`, `.scf`, `.library-ms` …) are kept as `name.ext.download`. Links from the web never reach your local network. The file is kept in your **Downloads** folder and the petal's result lands beside it; both are marked as coming from the internet (Mark-of-the-Web on Windows, quarantine on macOS, `user.xdg.origin.url` on Linux). A page that needs a sign-in says so: *save the file first* and drag it from there.

| Browser | Windows | Linux (X11) | macOS *(beta)* |
|---|---|---|---|
| **Chrome · Edge** | pictures (taken from the drag), links, attachments that pages offer for dragging (`DownloadURL`) | pictures (taken from the drag), links | pictures (file promise, else the picture's address), links |
| **Firefox** | pictures (taken from the drag), links | pictures (Firefox saves the original itself), links | pictures, links |
| **Safari** | | | pictures (file promise, else the picture's address), links |

On Windows, files dragged out of Outlook (attachments, and mails as `.msg`) open the flower the same way.

<div align="center">
<img src="docs/addbg-example.png" width="720" alt="Example output of the Add BG editor: a screenshot on a gradient with a window frame, rounded corners and shadow" />
<br/><sub>Add BG: any screenshot on a gradient, with padding, corners, shadow and an optional window frame</sub>
</div>

## Clipboard & screenshots

No file to drag? Three global shortcuts open the same flower anyway (on Linux, <kbd>Win</kbd> is <kbd>Super</kbd>):

| Shortcut | What you get |
|---|---|
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd> · macOS <kbd>⌃ Control</kbd>+<kbd>⌥ Option</kbd>+<kbd>X</kbd> | The flower for **what's on the clipboard**, at the cursor. **Files** copied in Explorer, Finder or a file manager get their usual flower — handy on Wayland or whenever drag + key is awkward. A **picture** (a copied image, a screenshot tool's output) gets the image flower. **Text** gets TXT · MD · QR, plus JSON when it is JSON and CSV for cells copied from a spreadsheet; a **link** gets a QR code first. A password copied from a password manager shows as *Hidden text · 16 chars*, never as itself. |
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>A</kbd> · macOS <kbd>⌃ Control</kbd>+<kbd>⌥ Option</kbd>+<kbd>A</kbd> | **Capture an area**: the screens dim, drag a rectangle (its size shows live), click for the whole screen, <kbd>Esc</kbd> or right-click to cancel. Works across monitors with different scaling. The capture is saved as PNG and the image flower opens where you let go, starting with a **Quick** ring: Copy · Text (OCR to the clipboard) · Read QR · Annotate · Crop · Redact · JPG · WEBP · PDF · Cut out. |
| <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>D</kbd> · macOS <kbd>⌃ Control</kbd>+<kbd>⌥ Option</kbd>+<kbd>R</kbd> | **Record an area**: drag a rectangle, click for the whole screen (<kbd>Ctrl</kbd>+click for one window on Windows and X11), then **Record**. The same shortcut stops. Saved in Videos/Convertino, and the flower opens for it. |

- Captures, and pasted pictures once you pick a petal, are real files, not temp: `Pictures/Convertino/Screenshot 2026-10-20 14.32.05.png`, `Clipboard 2026-10-20 14.32.05.png` (the Pictures folder wherever Windows or `XDG_PICTURES_DIR` put it). Results land next to them, as always. Until then a pasted picture waits in a private temp folder and is gone when the flower closes unused, so nothing reaches a synced Pictures folder just because the flower opened. Copied text stays in memory until a petal writes its own result.
- Password managers mark what they copy (KeePass, KeePassXC, Bitwarden, 1Password …: `ExcludeClipboardContentFromMonitorProcessing` on Windows, `org.nspasteboard.ConcealedType` on macOS, `x-kde-passwordManagerHint` on Linux). Such text is shown as *Hidden text* with its length, and cards never quote it.
- Every result card has a **copy** button: a picture goes onto the clipboard as a picture, a text file as its text, anything else as files to paste into a folder or a chat.
- **Why these keys:** the obvious ones are taken — <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd> / <kbd>V</kbd> / <kbd>C</kbd> / <kbd>T</kbd> belong to Snipping Tool and PowerToys, <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+letter to browsers, Office and IDEs, and <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+letter *is* <kbd>AltGr</kbd> on Polish, German, Czech… keyboards, where it types ą, €, @. On macOS, <kbd>⌘</kbd>+<kbd>⇧</kbd>+letter belongs to apps and <kbd>⌥</kbd> alone types characters, so it's <kbd>⌃</kbd><kbd>⌥</kbd>.
- **Change or switch off** any of them under *Clipboard & screenshots* in the tray / menu-bar panel (click a shortcut to step through the alternatives: <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>Z</kbd>, <kbd>Q</kbd>; macOS <kbd>⌃</kbd><kbd>⌥</kbd><kbd>V</kbd>, <kbd>S</kbd>), or set any combination in `settings.json` (`"ClipboardHotkey": "Super+Shift+J"`, `"CaptureHotkey"`, `…HotkeyOn`) — with <kbd>Ctrl</kbd> or <kbd>Win</kbd> in it, since <kbd>Shift</kbd> or <kbd>Alt</kbd> alone with a letter types characters. If another app already owns a shortcut, a card and the panel say so. While Convertino is paused (*Enabled* off) the shortcuts are released. On macOS the letter follows your keyboard layout (on AZERTY, <kbd>⌃</kbd><kbd>⌥</kbd><kbd>A</kbd> is the A key). The tray / menu-bar menu has both actions too.
- **Linux:** the shortcuts are X11 key grabs, and the capture freezes the screen with XGetImage. On **Wayland**, the desktop only lets its own settings bind keys: add shortcuts there for `convertino menu --clipboard` and `convertino menu --capture`. The capture then uses the desktop's own picker: Spectacle on KDE, `gnome-screenshot` on GNOME, `grim` + `slurp` on Sway, Hyprland and other wlroots compositors, otherwise whichever of them or Flameshot is installed. Reading the clipboard from the command line needs `wl-clipboard` (Wayland) or `xclip` (X11); the app itself needs neither on X11.
- **macOS:** the capture is macOS's own `screencapture -i`; the first time, macOS asks for *Screen Recording* permission. The shortcuts need no permission.

## What's on each ring

| Files | Convert ring | Tools ring |
|---|---|---|
| **Image** | PNG · JPG · WEBP · AVIF · PDF · GIF | Cut out · Compress · Clean · Adjust · Annotate · Add BG · Crop · Redact · Text |
| **Several images** | same, as a batch; PDF merges them | Compress · Clean · Cut out · Text · Zip |
| **Images + PDFs** | Merge into one PDF · Zip · Path | |
| **PDF** | DOCX · JPG · TXT · PNG · XLSX | Pages · Sign · Certificate · Fill in · Searchable · Password · Watermark · Text (OCR) · Split · Rotate · Clean · Merge · Zip |
| **Word / RTF / ODT** | PDF · DOCX · TXT · PNG pages · HTML · MD · EPUB *(RTF · ODT with an office suite)* | Zip · Path · SHA-256 |
| **Excel / CSV / ODS** | PDF · XLSX · CSV · ODS · HTML · JSON · MD *(CSV ⇄ XLSX, JSON and the HTML / Markdown tables without an office suite)* | Zip · Path · SHA-256 |
| **JSON / YAML / TOML / XML** | JSON · YAML · TOML · XML · CSV · XLSX *(+ JSONL for JSON)* | Pretty · Minify *(JSON, XML)* · Copy · Zip · Path · SHA-256 · Base64 |
| **CSS** | Pretty · Minify · Copy | Zip · Path · SHA-256 · Base64 |
| **PowerPoint / ODP** | PDF · PNG slides · PPTX · ODP | Zip · Path · SHA-256 |
| **Markdown** | HTML · PDF · DOCX · Copy | UTF-8 · LF/CRLF · Zip · Path · SHA-256 |
| **Text** | PDF · DOCX · Copy | UTF-8 · LF/CRLF · Zip · Path · SHA-256 · Base64 |
| **Video** | MP4 · WEBM · GIF · MP3 · MOV · MKV · WAV · TXT / SRT / VTT | Trim · Join · Burn in · Speech · Denoise · Compress · 720p · Mute · Frame · Subtitles |
| **Audio** | MP3 · M4A · WAV · FLAC · OGG · OPUS | Loudness · Trim silence · Zip · Path |
| **Subtitles** (SRT / VTT / ASS / SSA / LRC) | SRT · VTT · ASS · TXT | UTF-8 · LF/CRLF · Zip · Path · SHA-256 |
| **Archive** (ZIP, 7Z, RAR, TAR, TAR.GZ…) | Extract · Path · SHA-256 | Split · MD5 · SHA-1 · SHA-512 |
| **Split part** (`.001`) | Join · Path · SHA-256 | |
| **Checksum** (`.sha256`, `.md5`, `SHA256SUMS`…) | Verify · Copy · Path | |
| **File + its checksum** | Verify · Zip · Path | |
| **Folder** | Zip · 7Z · TAR.GZ · Duplicates · Path · Copy | |
| **Anything else** | Zip · Path · SHA-256 · Base64 | Split into 25 / 50 / 100 MB… *(files over 10 MB)* · MD5 · SHA-1 · SHA-512 |
| **Several files** | the ring for their kind, plus Duplicates; mixed kinds: Zip · 7Z · TAR.GZ · Duplicates · Path · Copy | |
| **Picture or file from a browser** | Save, then the ring for its kind | the ring for its kind |
| **Link from a browser** | Download · QR · Shortcut | |

Images (one or several) also get **More tools**: Half · Full HD · B&W, and **More formats**: HEIC *(where the codec allows)* · TIFF · ICO · BMP · JXL · QOI. Half, Full HD and B&W keep the source's format and write beside it: `photo (2016x1512).jpg`, `photo (1920x1080).jpg`, `photo (grayscale).jpg`. Full HD only ever shrinks (portrait images fit in 1080 × 1920), and animated GIF / WebP stay animated. No ring shows more than 10 petals; a longer list carries on in a second ring of the same name.

Newer kinds:

| Files | Becomes |
|---|---|
| **HTML / MHTML** | PDF · PNG · DOCX · TXT · MD · EPUB; several → **One PDF** (also for any mix of documents that can print) |
| **EPUB · FB2 · MOBI · AZW** | PDF · DOCX · EPUB · TXT · MD · HTML *(copy-protected books can't be read)* |
| **CBZ · CBR · CB7** | PDF · CBZ; pictures → CBZ |
| **EML · MSG · MBOX** | PDF · HTML · TXT · Attachments |
| **DWG · DXF** | PDF · DXF / DWG · SVG · PNG *(the model space; DWG is written as AutoCAD 2010 or newer)* |
| **STL · OBJ · PLY · OFF · 3MF · GLB · GLTF** | each other · PNG *(shape only: no colours or textures)* |
| **TTF · OTF · TTC · WOFF · WOFF2** | TTF / OTF · WOFF2 · WOFF · PDF specimen |
| **GPX · KML · KMZ · GeoJSON** | each other · CSV · SVG · PDF |
| **VCF · ICS** | CSV · PDF; a CSV of contacts → VCF |
| **Jupyter notebook** | PDF · HTML · MD · PY |
| **Source code** | PDF · HTML, highlighted |
| **SVG** | PDF and the picture formats, still sharp in the PDF |
| **INI · ENV · PLIST** | JSON · YAML · TOML · XML |
| **Pictures, also to** | JPEG 2000 · PSD · DDS · TGA · EXR · PPM, from camera RAW of every big maker |

Petals only appear when the engine behind them is available. Without Microsoft Office or LibreOffice, Convertino lays documents out itself and prints them with the Chromium browser you already have (Chrome, Edge, Brave…; hidden, offline and with a throwaway profile). That keeps text, styles, tables, pictures and slides; common charts are drawn, rarer ones become tables of their numbers, and PDF → DOCX carries the text only.
Plain-text files of any kind (TXT, Markdown, CSV/TSV, JSON, YAML, XML, INI, HTML, scripts, subtitles…) also get **UTF-8** and **LF** or **CRLF** (whichever the file doesn't use) at the front of their tools; files with NUL bytes are treated as binary and never get them.

## Translating

**Translate** is in the Tools ring of every file with words in it. Choose the language, what translates, and the format of the result; the language of the file is found out. The original is never changed.

| Translate with | Needs | Your text |
|---|---|---|
| **On this computer** | a download of 26–69 MB for each language | stays here |
| **Google Cloud**, **DeepL** (free or pro) | your own API key; their prices | goes to that company |
| **LibreTranslate** | the address of a server, sometimes a key | goes to that server |
| **AI model server** (Ollama, LM Studio, anything with an OpenAI-compatible address) | its address and a model | goes to that server |

Convertino asks before text goes to a company for the first time. Addresses must be https, except on this computer or your local network. Keys are encrypted by Windows, or kept in the macOS keychain or the Linux secret service (without one: in a file only you can read). The key of a LibreTranslate or AI model server belongs to that server: enter another address, and it gets no key until you type one. For the command line keys can also come from `CONVERTINO_GOOGLE_KEY` and `CONVERTINO_DEEPL_KEY`, and `CONVERTINO_LIBRE_KEY` or `CONVERTINO_LLM_KEY`, which go only to the server in `CONVERTINO_LIBRE_URL` or `CONVERTINO_LLM_URL`.

What to expect:

- The offline models know 57 languages and English. They are good between English and the big languages, weaker for smaller ones. Between two others (Russian → Azerbaijani) the text goes through English and loses some meaning.
- Excel: only text cells; formulas, numbers and sheet names stay. Markdown: code, addresses and tables drawn with `+` and `-` stay. Subtitles keep their timings.
- PDF: the translation is written into the boxes of the original with similar fonts, smaller where it's longer. A scan has no text: run **Searchable** on it first. Languages whose letters join or stack (Arabic, Hebrew, Hindi, Thai and their neighbours) can't be written into PDF pages; choose DOCX.
- Addresses, paths, account and phone numbers, hashes and codes are carried over as they are, and every number of three digits and more is compared with the original. A paragraph whose numbers don't come through stays untranslated, and the result says how many there are; the same for paragraphs that may have lost words (on this computer only).
- It's a machine's translation. Have someone read anything that matters.

## The assistant

**Do it** turns a sentence into a chain of petals and shows it before anything runs. If a part of what you asked for isn't covered, it doesn't run at all and says which part. Common requests work without a model; a freer wording needs one. A chain you like can be saved as a recipe.

**Data** reads a receipt, an invoice or a waybill into Excel with real numbers and dates. It needs no model. Values it isn't sure of are marked, sums that don't add up are noted, and missing lines are mentioned when the total shows it. Photos of till receipts are hard: expect to fix some. An unmarked value isn't a checked one, so look it over before it goes into your books.

**Ask** gives a summary or answers a question, and shows the quoted words and where they stand. What the quotes don't bear out is shown as *Not confirmed*. It can still be wrong: read the quote.

The model runs on your computer (Qwen3.5 with llama.cpp, 1.3 or 2.6 GB, downloaded after you agree) or on a server you choose, such as Ollama, LM Studio or a company's with your own key. Before anything goes to a server Convertino says what would be sent and asks.

## Read aloud

The downloaded voices say numbers, amounts, dates and common abbreviations in words. Page numbers, running headers and menus are left out, and Convertino says what it left out. Scans and pictures with text are read with text recognition.

The language is found out by itself. Windows, macOS and Linux (with `espeak-ng`, which you install) bring their own voices; for Russian, Azerbaijani and English there are better ones to download. If there is no voice for a language, Convertino says how to add one. A machine speaks: names and rare words can come out wrong.

## Recording the screen

- 30 pictures a second. A video ends after 3 hours, a GIF after 2 minutes. Areas above 4096 × 2304 are saved at half size.
- The computer's sound and the microphone are off every time, and the bar shows when they are on. On macOS the computer's sound can't be recorded.
- Choosing a window records its place on the screen, so whatever covers it is recorded too.
- After a crash the unfinished recording is put together at the next start.
- Windows needs ffmpeg only for GIF. Linux needs it for everything. On macOS you get a MOV without it, and no pause.
- On X11 the bar stands beside the area; if there's no room, it's in the picture, and says so. On Wayland the desktop asks what to record; this needs GStreamer with its PipeWire and "good" plugins.

## Digital signatures

- **Certificate** adds a PAdES signature with a certificate from a `.p12` / `.pfx` file, the Windows certificate store (smart cards too: Windows asks for the PIN) or the macOS keychain. Earlier signatures aren't touched. It can be visible (picture, name, date) or not, with a reason and a place.
- A time server is asked only if you name one. It gets a fingerprint of the signature and sees your internet address.
- You can make a certificate in the app. It shows that a file wasn't changed since you signed it, not who you are: other programs will say they don't know the signer.
- Convertino signs, it doesn't check signatures: a PDF viewer such as Adobe Reader or Okular does.

## Recipes and your own commands

A **recipe** is a chain of petals that shows up as one petal, on a **Recipes** ring right after Convert (one more tap of the key, <kbd>Tab</kbd> or a turn of the wheel). Drop a photo on *Web-ready* and you get `photo (Web-ready).webp`: shrunk to fit Full HD, saved as WEBP, metadata gone. The steps work on copies in a temporary folder, so nothing half-done appears next to your files and only the final result lands; cancelling cleans up, and a step that fails says which one it was (*Web-ready stopped at step 2: WEBP*). The ring only shows the recipes whose every step works on the files you're dragging.

Make one in the panel (**Recipes → New recipe…**: pick a kind of file, add steps — only those that can take the previous step's result are offered — then a name and an icon), click a template (*Web-ready*, *Email PDF*, *Insta square*, *Podcast*; without Ghostscript *Email PDF* compresses the pictures before they go into the PDF), or from the command line:

```bash
convertino recipe add Web-ready --steps fithd,to-webp,meta           # for images: worked out from the steps
convertino recipe add "Email PDF" --steps to-pdf,compress --for jpg,png,heic --out Mail
convertino recipe list
convertino recipe run Web-ready *.jpg --out Web                        # or: convertino run recipe-web-ready *.jpg
convertino recipe remove Web-ready
```

Steps are the petal ids `convertino actions <file>` lists. Each one has to work on what the step before it makes (an image tool can't follow → PDF, a clipboard petal like Path can only come last), or the recipe isn't saved.

**Custom commands** put your own programs on the same ring. They live in `recipes.json`, next to the settings (**Recipes → recipes.json** in the panel opens it; comments and trailing commas are fine):

```jsonc
{
  "recipes": [
    { "name": "Web-ready", "icon": "globe", "steps": ["fithd", "to-webp", "meta"], "for": ["image"] },
    { "name": "Email PDF", "icon": "send", "steps": ["to-pdf", "compress"], "for": ["jpg", "png"], "out": "Mail" },
    { "name": "Tiny PNG", "steps": ["cmd-optipng", "to-webp"], "for": ["png"] }
  ],
  "commands": [
    { "name": "optipng", "for": ["png"], "program": "optipng", "args": ["-o5", "-out", "{out}", "{in}"], "output": "{name}.min.png" },
    { "name": "Opus", "icon": "volume", "for": ["audio"], "program": "ffmpeg",
      "args": ["-i", "{in}", "-c:a", "libopus", "-b:a", "96k", "{out}"], "output": "{name}.opus", "timeout": 600 },
    { "name": "Upload", "program": "/usr/local/bin/my-upload", "args": ["{in}"] }
  ]
}
```

- **`program`** is a name on `PATH` or a full path. **`args`** is a list, one entry per argument, with `{in}` (the file's full path), `{name}` (its name without the extension), `{ext}`, `{dir}` and `{out}` filled in. The arguments are handed to the program as they are, never through a shell, so a file called `a & del *.jpg` is only a name. For the same reason Windows only runs `.exe` and `.com` programs (batch files and scripts would go through `cmd.exe`): for a script, run e.g. `powershell.exe` with `-File script.ps1 {in}`, or `python.exe`.
- **`output`** names the file it makes, relative to the file's folder; `{out}` is that path, with ` (2)` added if the name is taken (with `{out}` in `args` but no `output`, it's `name (Command).ext`). Leave both out for a command that makes no file, or that changes the file in place. A result has to be new: a command whose `output` is the file itself, the folder it's in, or a file that's already there (and no `{out}` in `args` to pick a free name) isn't run, so nothing of yours is ever treated as its result, moved or removed. A command that makes a file can also be a recipe step (`cmd-<name>`).
- **`for`** takes extensions (`"png"`) or kinds (`"image"`, `"video"`, `"audio"`, `"pdf"`, `"document"`, `"text"`, `"data"`…); without it a command is offered for any file. **`timeout`** is in seconds (300 by default). The program runs once per file; what it prints goes to the log, and a non-zero exit shows its last line on the card.
- **`icon`**: `recipe`, `terminal`, `globe`, `send`, `squareimg`, `compress`, `picture`, `volume`, `zip`, or any other petal's icon.

> ⚠️ **`recipes.json` runs programs.** Convertino only ever reads it from your settings folder, never from the files you convert, and only you (or the panel and CLI on your behalf) write it. Don't paste in commands you don't understand.

### Where results go

**Save results** in the panel: *Beside it* (the default), in a *Subfolder* of the original's folder (`Converted`, or a name you type), or in a *Fixed folder*. It applies to every petal that makes a new file when you drop on it; a taken name gets ` (2)`. On the command line results stay next to the original unless you say otherwise with `--out <subfolder|full path>` (`convert`, `run`, `recipe run`). Editors, clipboard petals and *Extract here* / *Join* keep their place, and watch folders keep their own `Converted` folder. A recipe can choose its own: `"out": "Mail"` (a subfolder), `"beside"`, or a full folder path (`recipe add … --out`).

## Command line

```bash
convertino convert IMG_0042.HEIC --to jpg        # → IMG_0042.jpg
convertino convert slides.pptx --to pdf
convertino convert config.yaml --to json        # JSON · YAML · TOML · XML · CSV · XLSX
convertino run compress *.png                     # any petal id
convertino run ocr scan.pdf                       # text → clipboard
convertino convert movie.srt --to vtt             # also ass, srt, txt
convertino run utf8 old-cyrillic.txt              # → old-cyrillic (UTF-8).txt (any text file)
convertino run lf deploy.sh                       # → deploy (LF).sh; crlf the other way
convertino run subtitles movie.mkv                # first subtitle track → movie.eng.srt
convertino run extract backup.tar.xz              # → backup/
convertino run split-100mb video.mkv              # → video.mkv.001, .002 …  (join: convertino run join video.mkv.001)
convertino run verify ubuntu.iso SHA256SUMS       # Matches ✓ / Doesn't match ✗ (exit code 1)
convertino actions report.pdf                     # what's possible for these files
convertino preview photo.jpg --full               # what each petal would give: look + estimated, then exact size
convertino menu photo.png notes.md                # open the flower for them (used by file-manager menus)
convertino menu --clipboard                       # the flower for the clipboard (bind it to a key on Wayland); --capture: an area
convertino clip                                   # save the clipboard: a picture → PNG, text → .txt, copied files listed
convertino clip --to jpg --out ~/Desktop          # also webp, pdf…; text: md, json, csv, qr; copied files: --to <format> converts them
convertino convert page.html --to pdf             # web pages, books, mail, DWG, fonts, 3D…
convertino run mergepdf *.html                    # one PDF, in page1, page2, page10 order
convertino update                                 # install the latest release (--check: only look)
convertino model list | install | remove <id>     # the optional AI models
convertino run fit-20 clip.mp4                    # under 20 MB (any number)
convertino media trim | speech | join …           # options: convertino media
convertino pdf lock | unlock | sign | watermark | form …
convertino translate report.docx --to ru           # → report (ru).docx; --as pdf, --engine deepl, --from en, --languages
convertino rename *.jpg --pattern "{taken}_{n:3}"   # shows the names; --apply renames, --undo takes it back
convertino send <files> · convertino receive      # QR code for a phone on the same network
convertino petals image
convertino plugin search subtitles                # the catalogue; also: plugin install <id> | update | list
convertino do "under 5 MB, without the GPS, as a PDF" photo.jpg --dry-run   # show the steps, run nothing
convertino run data-xlsx receipt.jpg invoice.pdf  # receipts and invoices → Excel
convertino ask contract.pdf "When is the deposit returned?"   # exit code 3: not in the document, 4: not confirmed
convertino speak book.epub --to m4b               # also --voice, --speed, --split; --voices lists them
convertino menu --record                          # start or stop a screen recording
convertino pdf pages | sign | certificate --help  # passwords come from the environment or standard input
convertino queue list | pause | resume | retry | cancel
convertino watch ~/Inbox --to pdf                 # convert every new file there, until Ctrl+C
convertino watch add ~/Inbox --to webp            # same, run by the desktop app (also: watch list | remove)
convertino recipe add Web-ready --steps fithd,to-webp,meta   # a chain of petals as one (also: recipe list | run | remove)
convertino fetch https://example.com/a.heic --to jpg   # download into Downloads (same checks as a browser drop), then convert
convertino fetch https://example.com/report --out .    # --out: another folder; the name comes from the server or the link
```

On Windows the executable is `Convertino.exe` (in `%LOCALAPPDATA%\Programs\Convertino`); on macOS the installer puts a `convertino` wrapper for `~/Applications/Convertino.app` in `~/.local/bin`.

## Engines

| Job | Windows | Linux | macOS |
|---|---|---|---|
| Images | [Magick.NET](https://github.com/dlemstra/Magick.NET) | Magick.NET | Magick.NET |
| PDF render | Windows.Data.Pdf | poppler `pdftoppm`, Ghostscript or the built-in PDFium | CoreGraphics (poppler / Ghostscript fallback) |
| PDF text / merge / split | PdfPig · PDFsharp | PdfPig · PDFsharp | PdfPig · PDFsharp |
| Office documents | Microsoft Office (COM), else LibreOffice | LibreOffice (headless) | LibreOffice (headless); Word, RTF, ODT, TXT, Markdown without it: `textutil` + AppKit printing |
| Documents without one, HTML, books, mail | built in, printed by Chrome / Edge / Brave… | same (Chromium) | same; else `textutil` + AppKit |
| Mail · AutoCAD · RTF | MimeKit · OpenMcdf · ACadSharp · RtfPipe | same | same |
| Data (JSON, YAML, TOML, XML, CSV, XLSX) | System.Text.Json · YamlDotNet · Tomlyn · LINQ to XML · MiniExcel | same | same |
| OCR | Windows OCR (installed language packs), else Tesseract | Tesseract | Vision framework, else Tesseract |
| QR codes | ZXing.Net (read) · QRCoder (make) | ZXing.Net · QRCoder | ZXing.Net · QRCoder |
| Picture on the clipboard | WPF clipboard (PNG + bitmap) | `wl-copy` (Wayland) or `xclip` (X11) | NSPasteboard (PNG + TIFF) |
| Video / audio | ffmpeg | ffmpeg | ffmpeg (Homebrew) |
| Subtitles | built in (ffmpeg for a video's track) | built in | built in |
| Translate on this computer | built in (C#), Firefox Translations models | same | same |
| Cut out | ONNX Runtime + DirectML (GPU), CPU fallback | ONNX Runtime (CPU) | ONNX Runtime (CPU, Apple silicon) |
| UI | WPF, Win32 hooks, OLE drag & drop | Avalonia, X11 polling, XDND | Avalonia, Quartz polling, AppKit drag & drop |

## How it works

- **Seeing the gesture.** On Windows, low-level keyboard/mouse hooks run on their own thread (so the system cursor never waits on the UI). On X11, a thread polls the pointer and keymap — no root, no extensions, and it keeps working while a file manager holds the pointer grab during a drag. On macOS, a thread polls Quartz's mouse-button and modifier state the same way (no event tap, so nothing ever waits on Convertino).
- **Catching the drop.** The flower is a transparent, topmost, non-activating window that *is* a drop target: Explorer's OLE drag (or the file manager's XDND drag, or Finder's drag session) hands it the file list the moment the cursor enters. Hit-testing follows the petal shapes; on Windows and X11 the corners pass drops through to whatever is underneath.
- **The glass.** On Windows and X11 the screen behind the flower is captured just before it appears, downscaled, blurred and saturated on the CPU, then drawn under each petal — real frosted glass without compositor tricks. On macOS the window server does it: a behind-window `NSVisualEffectView`, masked to the petal shapes.
- **The motion.** Every petal, the hub and the hover state are damped springs, so the bloom overshoots slightly and settles like something physical.
- **Working ahead.** While the flower is open, the petals' own actions run in the background: first on a 640 px copy (and a 320 px one — two sizes give the curve to scale the file size up to the real picture), so the centre can show the result and the petals an estimate within ~0.1 s; then on a full copy in a temporary sandbox, for the exact size. Dropping on a petal whose run has finished just moves its result beside the source (named as a normal run would name it, and only if the source hasn't changed). Nothing is written next to your files until you drop, the sandbox is removed when the flower closes, and only one-tap actions that create a new file take part (no clipboard, no editors). Switch it off with **Live preview** in the panel.
- **The work.** Actions run in the background and report progress to a card in the corner. Office conversions work on a private copy, so a document you have open is never touched.

```
src/
  Convertino.Core/      shared engine: catalog of petals, converters, editors' pixel ops, CLI   (net10.0)
  Convertino.Windows/   WPF app: hooks, OLE drop target, flower, toasts, tray panel, editors     (net10.0-windows)
  Convertino.Linux/     Avalonia app: X11 input, XDND drop target, flower, toasts, tray panel, editors (net10.0)
  Convertino.Mac/       macOS app on the same Avalonia UI: Quartz input, AppKit glass, Vision OCR  (net10.0)
packaging/          installers, desktop entry, icons, file-manager integrations
```

## Build from source

You need the [.NET 10 SDK](https://dot.net).

```bash
git clone https://github.com/hasanzadee/convertino && cd convertino
# Windows: build + install
powershell -ExecutionPolicy Bypass -File packaging/windows/install.ps1
# Linux: build + install
./packaging/linux/install.sh
# macOS: build Convertino.app + install
./packaging/macos/install.sh
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for developer flags (render the flower to a PNG, run one action headless, open an editor directly) and a throw-away X11 desktop for testing the Linux build.

## FAQ

**Does it upload anything?** Not unless you choose an online engine for [Translate](#translating) or a server for [the assistant](#the-assistant): then the text of that file, or your request, goes to it, after you agree. A time server you name for a [digital signature](#digital-signatures) gets a fingerprint of the signature. Otherwise nothing leaves your machine, except a one-time download of each AI model you ask for, the plugin catalogue on GitHub when you open it, and, if you say yes when Convertino asks, a daily check of the latest release on GitHub. That check is one anonymous request, with no ID or usage data, and it only shows a card when a new version is out. Press **Update** on that card and Convertino downloads the release from GitHub, checks it against the SHA-256 GitHub lists for it, and installs it; nothing is downloaded before you do. Your own HTML page printed to PDF may load what it links to, as in a browser; books, mail and documents may not. Turn it off any time with *Tell me about new versions* in the tray panel or menu, or check by hand with *Check for updates…*.

**Shift-drag already means "move" in Explorer — does Convertino break that?** No. The flower only takes the drop if you release over a petal. Drag away from the flower and it fades after half a second, so a normal Shift-move carries on.

**An app I drop files into uses Shift too (Claude attaches a file on Shift + drop).** Set **Open with** to *Shift twice*. A single Shift then goes to the app, and a quick double-tap during the drag opens the flower. Or pick <kbd>Ctrl</kbd> or <kbd>Alt</kbd>.

**Where are my settings?** `%APPDATA%\Convertino` on Windows, `~/.config/convertino` on Linux, `~/Library/Application Support/Convertino` on macOS (`settings.json`, `recipes.json`, `watch.json`, `convertino.log`, `models/`). Set `CONVERTINO_APPDATA` to a folder to keep them there instead (a portable copy, tests).

**macOS says "Apple could not verify Convertino".** That copy was downloaded with a browser and dragged into Applications by hand. Install with the [one-line installer](#macos-13-or-later-apple-silicon-or-intel) instead, or clear the flag once: `xattr -dr com.apple.quarantine /Applications/Convertino.app` (or System Settings → Privacy & Security → *Open Anyway*). The panel's header shows which version you run; click it for that release's notes.

**macOS?** Yes — see [Install](#macos-13-or-later-apple-silicon-or-intel). It's the newest port; it has been tested on a MacBook M4 with macOS 27, and CI runs it on Apple silicon and Intel.

## Credits

Inspired by a macOS "drag + Shift" converter demo that went around social media. Icons on Linux are drawn in the style of [Feather](https://feathericons.com); colours follow [Catppuccin](https://catppuccin.com). The cut-out model is [BiRefNet](https://github.com/ZhengPeng7/BiRefNet) (MIT). Full list in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

[MIT](LICENSE)
