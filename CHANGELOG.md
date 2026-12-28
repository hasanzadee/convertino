# Changelog

## Unreleased

- macOS: right after the start, on a busy Mac, the first flower could close before the drag reached it. It waits longer now.

## 1.8.0 — 2026-12-28

**Do it**: write what you want done with the dropped files, in your own words, and get a chain of petals.
- The steps are shown first, and nothing runs before you press Run. If a part of the request isn't covered, it says so and doesn't run.
- Common requests in English, Russian, Azerbaijani and Turkish need no AI model. Save a chain you like as a recipe. Also `convertino do`.

**Data**: a photo, scan or PDF of a receipt, invoice or waybill becomes an Excel workbook with real numbers and dates.
- Doubtful values are marked and sums that don't add up are noted. Photos are much harder than PDFs, and an unmarked value isn't a checked one: look it over.

**Ask**: a summary of a document, and answers with the quoted words and their page.
- What the quotes don't bear out is shown as not confirmed. Also `convertino ask`.
- Needs an AI model: on your computer (1.3 or 2.6 GB, only if you want it) or on a server you choose.

**Pages** of a PDF, by mouse: drag them into order, turn, delete, duplicate, add blank pages, pictures or pages of another PDF, save a selection on its own. Links, bookmarks and form fields stay.

**Certificate**: a digital signature (PAdES) on a PDF, from a `.p12` / `.pfx` file, the Windows certificate store or the macOS keychain. Visible or not, with a time server if you name one. Convertino signs; checking a signature is a PDF viewer's job.

**Read aloud**: a document, book, page, PDF or subtitles becomes MP3, M4A, OPUS, WAV, or an M4B audiobook with chapters.
- Your system's voices, or better ones for Russian, Azerbaijani and English, downloaded once after you agree (20 or 141 MB) and used offline.
- Page numbers, running headers and menus aren't read out, and it says what was left out. Also `convertino speak book.epub --to m4b`.

**Record an area** of the screen to MP4 or GIF: Win+Shift+D (Ctrl+Option+R on macOS), or the tray menu.
- Countdown, pause, the pointer; the computer's sound (not on macOS) and the microphone only when you switch them on.
- A crash or a full disk doesn't lose the recording.

**Hundreds of files at once**: pause, stop, retry what failed, and go on after a restart without making finished files twice. Also `convertino queue`.

**Faster and lighter**
- Video uses the graphics chip's encoder when it really works on your computer (switch it off in the panel). The files come out somewhat bigger; Compress and Fit into a size still use x264.
- Pictures in a batch are converted side by side, and huge Excel files take a fraction of the memory.

**Linux**
- **Wayland**: a drop tab at the edge of the screen opens the flower while you hold files over it, shortcuts come from the desktop on KDE Plasma and GNOME 48+, and screenshots go through the desktop. A one-time note says what works.
- **.deb** and **AppImage** for x64 and arm64, **Flatpak** for x64. The .tar.gz stays.
- PDF pages become pictures without poppler-utils. Starting Convertino a second time opens its panel, and `convertino file…` opens the flower.
- Working files are in a folder only you can read.

**Plugin catalogue**: browse, search and install reviewed plugins from inside the app, nine to start with. Every one shows its commands and waits for your yes. The catalogue is on GitHub and is only asked when you open it.

**Fixes**
- **Send to phone**: when all 24 connections were taken, a new one was closed without an answer. It now waits for a free place.
- Text files in old Japanese, Chinese and Korean encodings are recognised.
- Long texts on a card can be scrolled, and cards no longer run off a small screen.

## 1.7.0 — 2026-12-23

**Translate**: drop a file, pick a language, and get the same file in that language beside it: `contract (ru).docx`.

- **Keeps the document**: styles, tables, pictures, links, formulas, code and subtitle timings stay as they were. Word, Excel, PowerPoint, OpenDocument, HTML, Markdown, TXT, EPUB, SRT / VTT / ASS and PDF.
- **PDF in place**: the words on the page are taken out and the translation is written into the same boxes, a little smaller where it's longer. Its fonts are replaced by similar ones, and a scan needs **Searchable** first.
- **Convert and translate at once**: PDF → translated DOCX, DOCX → translated PDF, and the other conversions you already have.
- **On your computer**: Mozilla's Firefox translation models, 57 languages and English, 26 to 69 MB for each language, downloaded once after you agree. No account, nothing sent, and they run on Intel Macs too. Between two languages other than English the text goes through English, which costs some accuracy.
- **Or online with your own key**: Google Cloud Translation or DeepL; or your own LibreTranslate, Ollama or LM Studio server. Convertino asks before text goes to a company for the first time. Keys are kept encrypted by Windows, in the macOS keychain or the Linux secret service (without one: in a file only you can read), never in the settings.
- **Numbers are checked**: addresses, account numbers and codes are carried over as they are, and a paragraph whose numbers come back different stays as it was, with a note.
- Command line: `convertino translate report.docx --to ru`.

A machine wrote these translations: have someone read a contract before you sign it.

**Also**: `--help` after any command explains that command and does nothing else (`convertino update --help` used to start the update).

## 1.6.0 — 2026-12-23

The things you'd otherwise open another program for: sign, unlock, trim, transcribe, erase, straighten, rename, send to the phone.

**Video and sound** (with ffmpeg)
- **Fit into a size**: 10, 20 (Discord), 25 (e-mail), 50, 100 MB or your own number, for videos, photos and PDFs. The result is really under the limit, or it says that it can't be done.
- **Trim** on a timeline (keep a piece or cut it out, exact or fast), **Join** videos of any size and format, **Burn in** subtitles, **9:16** for Reels and TikTok (cropped, or whole on a blurred background).
- **Speech → TXT, SRT, VTT**, offline, with Whisper. **Denoise**, **Clean voice**, and a song split into **vocals and music**.

**PDF and documents**
- **Searchable**: a scan gets an invisible text layer you can select and search; the pages themselves stay as they were.
- **Sign** (a picture of your signature or a stamp, not a digital certificate), **Watermark** (pictures too), **Password** (AES-256) and **Unlock** when you know it, **Fill in** forms.
- Tables from a PDF → **XLSX**. Two documents dropped together → **Compare**, with every added and removed word marked.
- Charts in Word, Excel and PowerPoint files are drawn as charts without an office suite.

**Photos**
- **Upscale** ×2 and ×4, **Erase** an object with a brush, **Blur faces** and number plates (check the result before you share it: small or covered plates can be missed).
- **ID photo**: eight formats, a head-height guide, a white background, a 10×15 cm print sheet.
- **Scan**: a photographed page straightened and evened out, by hand or automatically.

**Handling**
- **Type to search** the petals while the flower is open. **Your own petals**: reorder, hide, star favourites.
- **Rename** many files by a pattern, with a preview and Undo. **Shelf**: collect files from several folders, then open one flower for all of them.
- **To phone**: a QR code, and the phone fetches the files over your own network; it can send files back too.
- **Plugins** made by other people ([how to write one](docs/PLUGINS.md)). Convertino shows what a plugin would run and asks first.
- Windows: an optional **Convertino** menu in Explorer's right-click menu, with the conversions for that type of file.

**AI models are optional.** None comes with the app: the petal tells you the size and asks before the first download, then works offline. **AI petals** in the panel hides them, and lists the downloaded ones with a button to remove them.

## 1.5.0 — 2026-12-23

Twice as many formats, and documents that convert with nothing else installed.

- **HTML → PDF**, and several pages → **One PDF** with bookmarks, in natural order (`page2` before `page10`). Also → PNG, DOCX, Markdown, TXT and EPUB. **One PDF** works for any mix of documents that can print.
- **DOCX, XLSX, PPTX, ODT, ODS, ODP and RTF → PDF without Microsoft Office or LibreOffice**, on Windows, Linux and macOS, through the Chromium browser you already have (hidden, offline, with a throwaway profile). If you do have an office suite, it still does the job. Charts come out as tables of their numbers.
- **Books**: EPUB, FB2, MOBI / AZW → PDF, DOCX, EPUB, TXT, Markdown; documents → EPUB. **Comics**: CBZ / CBR / CB7 → PDF, pictures → CBZ. Copy-protected books can't be read.
- **Mail**: EML, MSG (Outlook) and MBOX → PDF, HTML, TXT, and **Attachments** saves the attached files. Scripts and remote pictures in a message never load.
- **AutoCAD**: DWG ⇄ DXF, and either → PDF, SVG, PNG.
- **Fonts**: TTF / OTF ⇄ WOFF2 ⇄ WOFF, TTC → its fonts, a PDF specimen.
- **3D models**: STL, OBJ, PLY, OFF, 3MF, GLB between each other, glTF in, a shaded PNG out.
- **Maps, contacts, calendars**: GPX ⇄ KML ⇄ GeoJSON ⇄ CSV and the track drawn; vCard and iCalendar ⇄ CSV.
- **Also**: Jupyter notebooks → PDF / Markdown / Python, highlighted source code → PDF, INI / ENV / PLIST → JSON / YAML / TOML / XML, JPEG 2000, PSD, DDS, TGA, EXR and PPM output, camera RAW of every big maker, more video, audio and archive types (JAR, APK…).
- **Updates install themselves**: the "new version" card has an **Update** button (it asks first; the download is checked against its SHA-256). On the command line, `convertino update`. 1.4 and older still need this one installed by hand.
- **Windows**: a normal `Convertino-Setup.exe`, per user and without admin rights, next to the ZIP.
- An HTML page is printed from a small loopback server, not from the disk, so it cannot reach network shares or read other files of yours.
- YamlDotNet 18.1.2 (security fix).

## 1.4.2 — 2026-10-22

- macOS: Word documents convert with nothing installed. Without LibreOffice, DOCX · DOC · RTF · ODT → **PDF**, DOCX, TXT, RTF, ODT, HTML and PNG pages (and TXT / Markdown → PDF, DOCX) go through macOS's own text system: `textutil`, and AppKit's print engine for PDF (paginated like TextEdit prints). Plain layouts come out well; LibreOffice is still used, and looks better for complex layouts, whenever it's installed.
- Word, Excel and PowerPoint files with no converter on the computer get a **LibreOffice** petal (its download page) instead of a ring without any conversion.

## 1.4.1 — 2026-10-21

- The panel's header shows the version you run (`v1.4.1`); click it for that release's notes.
- macOS: a one-line installer that also updates — `curl -fsSL https://raw.githubusercontent.com/hasanzadee/convertino/main/packaging/macos/get.sh | bash`. It downloads with curl, so macOS never asks *"Apple could not verify Convertino"* (Convertino isn't notarized). `install.sh` now also clears that flag on a copy someone dragged into /Applications by hand and points it out.

## 1.4.0 — 2026-10-21

Five big pieces, built in parallel and each reviewed for safety before release: see a petal's result before you drop (and get it instantly when you do), chain petals into recipes and add your own programs, drag straight out of a browser, use the flower without dragging at all (clipboard and screen capture), and the whole interface in 11 languages.

- **Live preview.** Hover a petal and the flower's centre turns into a lens showing the result (B&W, Square, Rounded, Half, the AI cut-out on a checkerboard…), with its size and change (`249 KB · −84%`, `3840×3840 · 1.04 MB`); format petals show what each file would weigh, so you can see that AVIF is 127 KB and PNG 4.4 MB before choosing. Estimates (`≈`) appear within ~0.1 s from the real action run on small copies; exact sizes follow from a full run in a temporary sandbox, which starts by itself for format petals on ordinary photos and after a short hover for the rest (Cut out after a longer one). Dropping on a petal whose run is done moves its result into place at once (9 ms instead of seconds); a run still going is picked up instead of starting over. Pictures only for now; on all three platforms. **Live preview** in the panel turns it off; `convertino preview <images> [--full] [--take <petal>]` shows the same from the command line.
- **Recipes**: a chain of petals as one petal, e.g. *Web-ready* = Full HD → WEBP → Clean, *Email PDF* = PDF → Compress, *Insta square* = Square → JPG. They sit on a **Recipes** ring right after Convert, showing only those whose every step works on the dragged files. The steps run on copies in a temporary folder, so only the final result lands (`photo (Web-ready).webp`); progress is split across the steps, cancelling removes everything, and a failing step names itself (*Web-ready stopped at step 2: WEBP*). A recipe is checked when it's saved: each step has to take what the one before makes (no image tool after → PDF, clipboard petals only last), and without a file type it's worked out from the steps.
- **Recipes card** in the tray / menu-bar panel (Windows, Linux, macOS): your recipes with their steps as chips, one-click templates (*Web-ready*, *Email PDF*, *Insta square*, *Podcast*; only those that work on this computer), a builder (pick a kind of file, add steps from the ones that fit at that point, name, icon), change or delete, and **recipes.json** for custom commands. The card stays folded until clicked.
- **Custom commands**: your own programs as petals, in `recipes.json`: `program` (on PATH or a full path), `args` with `{in}` `{name}` `{ext}` `{dir}` `{out}`, the `output` it makes, `for` and `timeout`. Run once per file with the arguments passed one by one (no shell, no command line built from strings, so file names can't inject anything; on Windows only `.exe` / `.com`, nothing that goes through cmd.exe). A result has to be new: a command whose output would be the file itself, its folder or an existing file isn't run, so cancelling or Save results never touches anything that was already there, output to the log, a non-zero exit shows its last line, a missing program says *ffmpeg not found*. A command that makes a file can be a recipe step.
- **Save results**: next to the original (default), in a subfolder of its folder, or in one fixed folder, for every petal that makes a file when you drop on it; a recipe can pick its own place (`"out"`). On the command line results stay next to the original unless `--out <subfolder|path>` is given (`convert`, `run`, `recipe run`). Editors, clipboard petals, *Extract here* and *Join* keep their place; watch folders keep their own `Converted` folder.
- Command line: `convertino recipe list | add <name> --steps a,b,c [--for jpg,png] [--out …] [--icon …] | remove <name> | run <name> <files…>`; `convertino actions` lists the `recipes:` that fit (custom commands too), and `convertino run recipe-<name> …` works like any petal.
- `CONVERTINO_APPDATA=<folder>` keeps the settings, lists and log in another folder (tests, a portable copy).
- Linux: text boxes in the panel get the keyboard (the panel is an override-redirect window that no window manager focuses).
- **Drag from the browser**: pictures, file links and links dragged straight out of Chrome, Edge, Firefox and Safari open the flower like files do. The petals are picked before anything is downloaded, from what the drag says (the picture's type, the virtual file's or `DownloadURL`'s name, the link's extension, a `data:` type): a picture gets **Save** in front of the image rings, a file link the petals for its kind, and a link to a page **Download** · **QR** · **Shortcut** (`.url` / `.webloc` / `.desktop`). The original file the browser hands over with the drag is used when there is one (Chrome / Edge virtual files, Firefox's temp copy, macOS file promises, X11 direct save — Firefox writes the file itself, Chromium hands it over as application/octet-stream), so most pictures need no download. Picture data a drag also carries (X11 image/png, public.tiff, PNG / DIB) is the browser's re-encoding, so it's only used when the original can't be had (a picture behind a sign-in, a dead link). Windows: CF_HDROP, FileGroupDescriptorW + FileContents (HGLOBAL and IStream), DownloadURL (also inside Chrome's custom data), UniformResourceLocatorW, text/x-moz-url, text/uri-list and CF_HTML `<img>`; Outlook attachments work too. Linux (XDND): text/x-moz-url, _NETSCAPE_URL, text/uri-list with http(s) / data: links, text/html, XdndDirectSave0 and image/png. macOS: public.url, public.html, raw public.png / public.tiff and file promises (NSFilePromiseReceiver).
- Downloads are treated as untrusted: http, https and `data:` only, every redirect re-checked (at most 5; never to `file:`, `ftp:` or `data:`, never from https down to http, and a link from the web never reaches loopback, the local network or link-local addresses such as 169.254.169.254, not even through DNS), no cookies, passwords or proxy credentials sent, 30 s to connect and at most 30 s of silence, 2 GB at most with progress and cancel on the card. The real type is sniffed from the bytes (a `photo.jpg` that is a PNG is saved as `photo.png`; nothing is ever renamed to an executable), and names from `Content-Disposition` or the URL lose folders (`../`), Windows device names (`CON` → `_CON`), leading dots, control and direction-override characters, and are cut to 120 characters. A 401 / 403 or a sign-in page instead of the file says *This site needs a sign-in — save the file first*. The server can't change the type of what you picked: the name the flower showed keeps its extension unless the bytes prove a harmless type, bytes that are a program (Windows, Linux or macOS executables, shortcuts, `#!` scripts) under any other name are refused, a program type the flower didn't show and any type that acts just by sitting in a folder (`.url`, `.scf`, `.lnk`, `.library-ms`, `desktop.ini`, `.desktop` …) is kept as `name.ext.download`, and a page sent instead of a picture is refused (or replaced by the picture data the drag carries). On Windows, virtual files are copied after the drop when the source allows it (Chrome, Firefox, Explorer's async protocol) and always a slice at a time, with the announced size checked first, so a big Outlook attachment doesn't freeze anything; Outlook mails themselves (IStorage) are saved as `.msg`. Editor petals download first (with the card and cancel) and then open.
- Downloaded files and what the petals make from them go to the Downloads folder (the Downloads known folder on Windows, `XDG_DOWNLOAD_DIR` on Linux, `~/Downloads` on macOS) under free names, the original kept too, and are marked as coming from the internet: a Zone.Identifier stream (Mark-of-the-Web) on Windows, `com.apple.quarantine` on macOS, `user.xdg.origin.url` on Linux.
- `convertino fetch <url> [--to <format> | --run <action>] [--out <folder>]` downloads with the same rules and optionally converts.
- `--browser-drop-selftest <dir>` (all platforms) plays drags shaped like Chrome's, Edge's, Firefox's and Safari's through the real parse → petals → download → petal path against a local web server that redirects, lies about types, sends hostile names, wants a sign-in, stalls, breaks off and sends too much; results go to `<dir>/Downloads`. CI runs it on Windows, Linux and both Macs.
- **The flower without dragging a file.** <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd> (macOS <kbd>⌃</kbd><kbd>⌥</kbd><kbd>X</kbd>, Linux <kbd>Super</kbd>+<kbd>Shift</kbd>+<kbd>X</kbd>) opens it at the cursor for whatever is on the clipboard: files copied in Explorer / Finder / a file manager get their normal flower (so Convertino now works on Wayland and without drag + key), a picture gets the image flower, text gets TXT · MD · QR (JSON when it is JSON, CSV for spreadsheet cells), a link gets a QR code first, with a hook for a Download petal. A picture copied together with document text (Office, LibreOffice, Pages) counts as text. Text a password manager marked (Windows `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory`, macOS `org.nspasteboard.ConcealedType`, KDE `x-kde-passwordManagerHint`) shows as *Hidden text · N chars* and is never quoted.
- **Capture an area**: <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>A</kbd> (macOS <kbd>⌃</kbd><kbd>⌥</kbd><kbd>A</kbd>) dims every screen; drag a rectangle with a live W × H, click for the whole screen, <kbd>Esc</kbd> or right-click cancels. The capture is saved as PNG and the image flower blooms where you let go, starting with a new **Quick** ring: Copy · Text · Read QR · Annotate · Crop · Redact · JPG · WEBP · PDF · Cut out. Windows freezes all monitors with one BitBlt in physical pixels and gives each monitor its own overlay, so mixed DPI is exact; Linux X11 freezes the root window (XGetImage) under one override-redirect overlay; Wayland uses `grim` + `slurp`, `gnome-screenshot`, Spectacle or Flameshot; macOS uses `screencapture -i` (Screen Recording permission the first time).
- Captures land in **Pictures/Convertino** (`Screenshot 2026-10-20 14.32.05.png`; the Pictures known folder on Windows, `XDG_PICTURES_DIR` on Linux), and so does a pasted picture once a petal uses it (`Clipboard …png`); results go next to them. Until then a pasted picture waits in a private temp folder (`$XDG_RUNTIME_DIR` / a 0700 folder) and is removed when the flower closes unused; copied text is never written anywhere until a petal writes its result. Clipboard pictures are decoded off the UI thread.
- Every result card has a **Copy** button: a picture goes back to the clipboard as a picture, a text file as text, anything else as files.
- Shortcuts are real system hot keys — RegisterHotKey on Windows, XGrabKey on X11 (with NumLock / CapsLock variants), Carbon hot keys on macOS (no permission needed) — and a card says when another app already owns one. *Clipboard & screenshots* in the tray / menu-bar panel switches each one off or steps through alternatives (Win+Shift+Z / Q; ⌃⌥V / S); `settings.json` takes any combination with Ctrl or Win / Super / Command (Shift- or Alt-only ones would eat typed characters). Paused Convertino releases them. macOS maps the letter through the current keyboard layout (AZERTY, Dvorak …). Both actions are also in the tray / menu-bar menu and in `convertino menu --clipboard` / `--capture` (for Wayland, where only the desktop can bind keys). Defaults avoid Snipping Tool, PowerToys, Office / browser / IDE shortcuts and Ctrl+Alt+letter, which is AltGr on many European keyboards.
- `convertino clip [--to png|jpg|webp|txt|md|json|csv|qr] [--out dir]` saves the clipboard from the command line (copied files: listed, copied with `--out`, converted with `--to`).
- Developer: `Convertino.exe --clip-selftest <dir>` runs synthetic clipboard payloads (PNG, DIB, CF_HDROP, text, link, JSON, cells) through the real reader and flowers and renders them; `--capture-selftest out.png` renders the capture overlay. CI runs both, plus `tools/clip-smoke.sh` against a real X11 clipboard (Xvfb + xclip) on Linux and pasteboard / IPC / hot-key steps on macOS.
- **11 languages**: English, Russian, Azerbaijani, Turkish, Ukrainian, German, Spanish, French, Portuguese (Brazil), Chinese (Simplified) and Japanese. Convertino follows the system language (English when there's no translation) and switches live from **Language** in the tray panel or the tray / menu-bar menu: the panel and menus rebuild, the next flower uses the new labels. Everything you see is translated: petals, ring names, the hub, Windows' drag captions, progress and result cards with their errors, toasts, the panels, the menus, the update and first-run cards and the image editors. Plurals follow each language's rules (*1 файл · 2 файла · 5 файлов*), dates and numbers in the Activity card follow the language, file sizes keep KB / MB. The command line and the log stay English.
- Petal captions that don't fit their petal lose their letter spacing, then shrink; the hub's lines shrink a little before they're cut off. Capitals follow the language (Turkish and Azerbaijani *i* → *İ*), and Chinese and Japanese captions aren't letter-spaced.
- Recent files and the Activity card's favourite actions are saved in English and shown in the current language, so `stats.json` doesn't split when you switch.
- Adding a language is one JSON file: `src/Convertino.Core/Lang/<code>.json`, English text → translation (see CONTRIBUTING). `convertino lang-check` lists what each language still lacks and fails on broken files, placeholders that don't match the English, and texts no longer in the code; CI runs it.

## 1.3.0 — 2026-10-20

The biggest release so far: new formats, a ring of one-tap image tools, data and subtitle conversions, archives beyond ZIP, PDF tools and folders that convert by themselves. Every part was reviewed for safety (path traversal and decompression bombs in archives, alias bombs and deep nesting in YAML/XML, formula injection in CSV) before release.

- Images get two more rings after Tools: **More tools**, with **Half**, **Full HD** (shrinks to fit 1920 × 1080, or 1080 × 1920 for portrait; never enlarges) and **B&W** in one tap, and **More formats**: **HEIC** (where the codec allows), **TIFF**, **ICO**, **BMP**, **JPEG XL** and **QOI**. Half, Full HD and B&W keep the source's format (PNG for SVG/PSD/TGA, JPG for camera RAW), keep animated GIF / WebP animated, and write beside it as `photo (2016x1512).jpg` / `photo (grayscale).jpg`. The Convert ring now holds the everyday formats: PNG · JPG · WEBP · AVIF · PDF · **GIF**. `.qoi` files are recognised as images.
- Flip the rings with **Tab** / **Shift+Tab** and the **mouse wheel** (down = next, up = previous) as well as the trigger key, on all three platforms, mid-drag and in click mode. The rings wrap around (Convert → Tools → More tools → More formats → Convert, so wheel up from Convert reaches the rarer formats), the centre names the ring for a moment after each flip, and a touchpad swipe or a fast spin counts as one flip. No ring shows more than 10 petals: a longer list carries on in a second ring. The trigger key now flips when it comes back up, so Shift+Tab goes back instead of also counting the Shift. Windows: Tab and the wheel over the flower don't reach the window behind it, while Alt+Tab, Win+Tab and Ctrl+Tab stay the system's (unless that modifier is the trigger key). Linux and macOS only watch Tab and the wheel, so the app behind sees them too (in Linux click mode Tab also moves the file manager's focus). Linux: the wheel is read through XInput2 raw events, so it works while the file manager holds the drag. macOS: Tab during a drag needs Input Monitoring (like Esc); the flower's own window always sees it in click mode.
- `convertino actions` lists the new rings (`more:`, `formats:`); `Convertino.exe --snapshot out.png <theme> more|formats` renders them, and `Convertino.exe --paging-selftest <dir>` runs the wheel / Tab / Shift paging through the real hook callbacks and overlay without touching the desktop.
- PDF tools ring: **Compress** (re-distilled with Ghostscript when it's installed; the result is kept only if it's smaller), **Images** (every embedded picture at its original quality, duplicates skipped), **Numbers** ("3 / 12" at the bottom of each page, upright on rotated pages, no font files needed) and **Cover** (the first page as PNG).
- Watch folders: pick a folder in the panel ("Watch a folder…") and what new files become (PDF, JPG, PNG, WEBP, Compress, Clean); everything that lands there is converted into its `Converted` subfolder, with a result card. Partial downloads (`.part`, `.crdownload`, …) are waited out. Also from the command line: `convertino watch <folder> --to pdf` in the foreground, or `convertino watch add | list | remove` for the desktop app, which picks up changes immediately.
- Fixed: images → PDF failed with "Unsupported image format" for JPEGs that don't start with a JFIF/Exif segment (Windows' own wallpapers, many camera exports).
- Subtitles: SRT, WebVTT, ASS and SSA files (and LRC lyrics) convert into each other and to plain text. Timestamps stay to the millisecond (ASS itself counts hundredths); line breaks, italics, bold and top-of-screen cues ({\an8}, `line:0`) carry over, and ASS styles, positions and drawings are dropped. Each conversion is written as UTF-8 and reads legacy encodings correctly.
- **UTF-8** tool for every plain-text file (TXT, Markdown, CSV/TSV, JSON, YAML, XML, INI, HTML, scripts, subtitles…): re-encodes Windows-1251/1252/1254, KOI8-R, DOS 866, the system code page and UTF-16/32 as UTF-8 (BOMs are honoured; otherwise the encoding is detected, and a UTF-8 file with a stray invalid byte stays UTF-8). Only the encoding changes, line endings included. It writes `notes (UTF-8).txt` and says *Already UTF-8* when there's nothing to fix; a UTF-8 CSV without a BOM gets one so that Excel reads it as UTF-8. **Copy contents** uses the same detection, so legacy text pastes correctly.
- **LF** / **CRLF** tools for the same files: the petal offers the line ending the file doesn't use (both when it mixes them) and writes `run (LF).sh`; the encoding is left exactly as it was, UTF-16 included, and on Linux and macOS the copy keeps the file's permissions (a script stays executable). Files on network shares, offline files and cloud placeholders aren't read while the flower opens; they get both petals.
- Files with NUL bytes (anything but UTF-16/32) count as binary: the text tools aren't offered for them and refuse to touch them.
- **Subtitles** tool for videos (with ffmpeg): saves the first text subtitle track beside the video as SRT (`movie.eng.srt`), with ASS styles dropped. It says so clearly when the video has no subtitle track, or only picture-based ones (PGS, VobSub).
- **Archives**: Extract now opens 7Z, RAR (RAR4, RAR5, solid and multi-volume `.part1.rar`), TAR, TAR.GZ / TGZ, TAR.BZ2, TAR.XZ and single GZ / BZ2 / XZ files, besides ZIP, with progress and cancel. Archives unpack into a new folder beside them (`foo.zip` holding just `foo/` gives `foo`, not `foo/foo`); a single compressed file (`notes.txt.gz`) lands beside it as `notes.txt`. Entries that would land outside the folder (`../`, absolute paths, drive letters, UNC) are refused, symbolic and hard links in archives are skipped, and both are counted on the card (*2 unsafe entries refused · 1 link skipped*). Names Windows can't store (`con.txt`, `CONIN$`, `what?.txt`) get a safe name, and two entries that end up with the same name (`A.txt` / `a.txt`) both survive as `a (2).txt`. An archive that would unpack to more than 200 times its size (at least 4 GB), or leave less than 1 GB free on the disk, is stopped as a decompression bomb. Archives unpack into a hidden working folder that is renamed at the end, so nothing that was already there is ever touched or cleaned up. Password-protected archives say so.
- **Pack as 7Z or TAR.GZ**: folders (and several files) get **7Z** (LZMA2, the smallest, slower) and **TAR.GZ** (keeps links and Unix permissions) next to **Zip**.
- **Split / Join**: big files (over 10 MB) get split petals on the Tools ring with sizes that fit them (25 MB · 50 MB · 100 MB …, 4 GB for FAT32), writing `name.ext.001`, `.002` … and a `name.ext.sha256` of the whole file beside it. Drop the `.001` and **Join** puts the original back together after checking that no part is missing or cut short, and that the result matches that `.sha256` (without one, a full-size last part is refused, since parts after it may be missing).
- **Duplicates**: drop a folder (or several files) on **Duplicates** to find identical files (same size, then same SHA-256). The card shows *N duplicate groups · X MB* and an HTML report beside the folder lists every group and the space it wastes. Nothing is ever deleted; hidden / system files, links and online-only OneDrive files are left out.
- **Checksums**: drop a file together with its `.sha256` / `.sha1` / `.md5` / `.sha512` or a `SHA256SUMS`-style list and **Verify** shows *Matches ✓* or *Doesn't match ✗* (a list on its own checks the files it lists in its own folder, like `sha256sum -c`, ignoring any line that points elsewhere: `../`, absolute, drive or UNC paths; GNU, BSD and bare-hash formats). SHA3, BLAKE2 and SHA-224 lines say they can't be checked instead of failing. Archives and other files get **MD5**, **SHA-1** and **SHA-512** on the Tools ring next to the SHA-256 petal. `convertino run verify` exits with 1 on a mismatch.
- **CSV / XLSX → Markdown and HTML tables**: one table per non-empty sheet under its name, number columns right-aligned, pipes and Markdown punctuation escaped, and UTF-8 kept (no HTML entities for non-ASCII). With an office suite, *HTML* on CSV / XLSX is now this clean table rather than Excel's export.
- **Pretty** and **Minify** for **CSS**. They touch only whitespace and comments (licence `/*! */` comments stay), so `a :hover`, `calc(1px + 2px)`, strings and `url(…)` keep their meaning.
- Data files get their own rings: **JSON, JSON Lines, YAML, TOML and XML** convert into one another and to **CSV** and **XLSX**, and JSON and XML get **Pretty** and **Minify**. Round trips keep the data: YAML is read as YAML 1.2 (`yes` / `no` stay text) and written so YAML 1.1 readers agree, TOML dates stay dates, numbers keep their spelling, and XML attributes, repeated elements and namespaces map to `@name`, lists and `p:name`. The rules are in [docs/data-formats.md](docs/data-formats.md).
- CSV output neutralises formulas: text cells starting with `=`, `+`, `-`, `@`, a tab or a CR get a leading `'`, so they open as text in Excel and LibreOffice instead of running. Numbers such as `-5` are untouched, and Convertino's own CSV reader removes the `'` again.
- Malicious data files can't hang or crash the app. A YAML "alias bomb" is refused once it expands past 2 million values. JSON, YAML and XML trees nest at most 512 levels, and XML entity expansion is capped.
- **CSV ⇄ XLSX** and **CSV / XLSX → JSON** now work without Microsoft Office or LibreOffice, on every platform. They keep UTF-8 (Excel reads a CSV without a BOM in the ANSI code page) and every sheet: one CSV per sheet, or `{"Sheet1": […], "Sheet2": […]}` in JSON. Office still handles PDF, ODS and HTML.
- **Image tools**, one tap each, no questions asked, results saved beside the source:
  - **Messenger**: long side at most 2560 px, JPEG quality 85, turned upright from EXIF, colours baked into sRGB, every tag removed including the GPS location (the card says so).
  - **Square**: a 1:1 canvas with the photo centred over a blurred, enlarged copy of itself.
  - **Rounded**: rounded corners and a soft drop shadow on a transparent PNG, for screenshots in docs and READMEs. A window capture with a transparent margin is trimmed first, so the shadow follows the window.
  - **Palette**: the 5–8 dominant colours as HEX on the clipboard, one per line, plus a swatch strip PNG. A flat logo gives just its own colours, not the blends along its edges.
  - **Favicon**: a folder with `favicon.ico` (16/32/48), `apple-touch-icon.png` (180, on white since iOS paints transparency black), `icon-192.png`, `icon-512.png`, `site.webmanifest` and `snippet.html` with the `<link>` tags. SVG logos are rendered sharp at every size.
  - **Copy** (image): puts the picture itself on the clipboard, not the file, so it pastes straight into chats and documents. Windows offers PNG (keeps transparency) plus a plain bitmap, macOS PNG plus TIFF; Linux hands it to `wl-copy` (Wayland) or `xclip` (X11). Pictures longer than 4096 px are scaled down to that first, and the card says so.
  - **Read QR**: copies the text of the QR code(s) in an image, also small, inverted (dark mode) or photographed ones; Data Matrix and Aztec codes too. **QR** on a `.txt`, `.url` or `.webloc` makes a QR code PNG of its text or link (UTF-8, so non-Latin text scans correctly).
  - For several images: **Contact sheet** (one JPG grid of thumbnails with file names, up to 400 images), **Slideshow** (a GIF and an animated WEBP of up to 60 pictures, sorted by name, 1 s per frame, letterboxed to one size) and, for exactly two of the same proportions, **Compare** (the changes in red and boxed, and *N% of pixels differ* on the card). When files are left out, the card says *first 60 of N*.
- 1-bit images (QR codes, line-art scans) reached the editors and tools bit-packed; they're read as normal 8-bit pixels now.
- Windows: when the clipboard can't be opened (another app holds it, or the screen is locked) the card now says so instead of claiming the text was copied.

## 1.2.0 — 2026-10-20

Thanks again to [@AliverdiSultanli](https://github.com/AliverdiSultanli) for the trigger keys, the update check and the macOS Quit fix, all tested on his Mac.

- Choose the key that opens the flower: **Open with** → Shift (default), Shift twice, Ctrl or Alt (Control / Option on macOS), in the tray panel and the tray / menu-bar menu. Hints and the Explorer drag caption follow the key. *Shift twice* leaves a single Shift to apps that use it on drop, such as Claude, which attaches a file on Shift + drop (#6).
- Know when a new version is out: **Check for updates…** in the menus and **Updates** in the panel footer, plus an optional daily check. It's off until you answer a one-time *Notify about updates?* card; it only reads the latest release from GitHub, sends nothing else, and never downloads or installs anything (#11).
- macOS: **Quit Convertino** froze the app until it was killed (#8).
- macOS: Activity Monitor and Force Quit listed the app as *Avalonia*; it's *Convertino* now (#10).
- Activity card on Linux and macOS: a new panel opens from the tray icon (Linux) or **Open panel** in the tray / menu-bar menu, with the same counting-up numbers, a bar per day that shows that day's numbers on hover, and your most used actions; until you've converted something it shows how to start. It closes on Esc, a click outside or ✕. `CONVERTINO_PANEL=1` (or `=demo`) opens it at start, for screenshots.
- The Linux and macOS panel now has everything the Windows one has: the four theme swatches (switching restyles everything at once and is remembered), the Enabled / Notifications / Tell me about new versions / Start at login (Open at login on macOS) switches, the **Open with** key picker (Shift, Shift ×2, Ctrl/Control, Alt/Option), your recent files with thumbnails, and Log / Updates / Quit. **Open panel** is now the first item of the tray / menu-bar menu, and the menu follows what you change in the panel (it is refreshed in place; the tray icon is no longer re-created on a theme change).
- macOS: a click on the menu-bar icon opens the panel straight away, like the tray icon on Windows; right-click or Control-click it for the menu. Avalonia's status item can only open its menu, so Convertino takes the plain click itself.

## 1.1.1 — 2026-10-20

Fixes from [@AliverdiSultanli](https://github.com/AliverdiSultanli), who also ran the first test of Convertino on a real Mac (M4, macOS 27). Thank you!

- Zip: a folder passed with a trailing slash (`photos/`, shell tab completion on Linux and macOS) was zipped into itself as `.zip` and its entries lost the folder prefix; a folder with dots in its name (`release.v2`) came out as `release.zip`. Both fixed (#2).
- Compress: images with real transparency (ICO, TGA, PSD, SVG, …) came back as JPEG on white; they now stay PNG with their alpha. Images with an alpha channel that is fully opaque go to the smaller JPEG (#3).
- Settings: `settings.json` is written to a temporary file and swapped in, behind one lock, so a crash or a second process can never see half a file and reset your theme, toggles and recent list (#4).

## 1.1.0 — 2026-10-20

- Activity card in the Windows tray panel: files handled, space saved and your day streak for the last two weeks (the numbers count up as the panel opens), a bar per day that shows that day's numbers on hover, and your most used actions. It takes the place of the how-to card once you've converted something.
- Every finished job is tallied per day in `stats.json` next to the settings (all platforms; nothing leaves your machine).
- `Convertino.exe --panel out.png [theme] [demo]` renders the panel to a PNG (used for the README).

## 1.0.1 — 2026-10-20

- Windows tray panel: it opened only once — changing the theme or a toggle crashed the rebuild, and every later click on the tray icon did nothing. Fixed.
- Windows tray panel: it grew taller on every reopen until the header went off screen. It now keeps its size, stays inside the work area and scrolls when the screen is short.
- Windows tray panel: closes on Esc, a click anywhere outside it, or the new ✕ button, even when Windows didn't give it focus.
- Windows tray icon: right-click menu with Open panel, Enabled, Theme, Notifications, Start with Windows, Open log and Quit Convertino.

## 1.0.0 — 2026-10-19

First public release.

- Drag any file and tap Shift: the radial menu blooms under the cursor (Windows OLE drag & drop, Linux XDND, macOS Finder drops).
- Convert and Tools rings, flip with Shift; drag captions in Explorer; drops always copy, never move.
- Images, PDF, Word/Excel/PowerPoint (Microsoft Office or LibreOffice), Markdown, text, video, audio, ZIP, folders.
- Editors: Crop, Add BG, Annotate, Redact (with automatic text detection), Adjust.
- Cut out: offline AI background removal (BiRefNet-lite; DirectML GPU on Windows, CPU on Linux and Apple silicon).
- OCR to clipboard (Windows OCR / Vision / Tesseract), lossless metadata cleaning, smart compression.
- Double-tap Shift in Explorer and Send to → Convertino (Windows); right-click → Convertino in Nautilus, Nemo, Dolphin, Caja (Linux); Finder Quick Action (macOS).
- macOS app (13 Ventura or later, Apple silicon and Intel): system blur glass, CoreGraphics PDF rendering, Vision OCR, menu-bar icon, LaunchAgent. Ad-hoc signed, not notarized. **Beta:** the drag + Shift gesture is verified in CI with synthetic input, not yet on real hardware.
- Command line: `convertino convert | run | actions | menu | model`.
- Themes: Catppuccin Mocha & Latte, Sunset, Graphite.
