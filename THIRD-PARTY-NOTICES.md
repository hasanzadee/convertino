# Third-party notices

Convertino is MIT-licensed. It builds on these projects (all used unmodified, via NuGet or as external tools):

| Component | License | Used for |
|---|---|---|
| [Magick.NET](https://github.com/dlemstra/Magick.NET) / ImageMagick | Apache-2.0 / ImageMagick License | image decoding, encoding and processing |
| [PdfPig](https://github.com/UglyToad/PdfPig) | Apache-2.0 | PDF text extraction |
| [PDFsharp](https://github.com/empira/PDFsharp) 6.2.x | MIT | PDF merge / split / rotate / metadata, images → PDF |
| [Markdig](https://github.com/xoofx/markdig) | BSD-2-Clause | Markdown → HTML |
| [SharpCompress](https://github.com/adamhathcock/sharpcompress) 0.50.7 | MIT | reading 7Z, RAR, ZIP, BZ2, XZ archives; writing 7Z |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) 18.1.2 | MIT | reading YAML |
| [ACadSharp](https://github.com/DomCR/ACadSharp) 3.8.67 | MIT | reading and writing DWG / DXF |
| [MimeKitLite](https://github.com/jstedfast/MimeKit) 4.18.1 | MIT | reading mail (EML, MBOX) |
| [OpenMcdf](https://github.com/ironfede/openmcdf) 3.4.0 | MPL-2.0 | reading Outlook MSG containers (unmodified; source at the link) |
| [RtfPipe](https://github.com/erdomke/RtfPipe) 2.0.7677 | MIT | reading RTF |
| [Tomlyn](https://github.com/xoofx/Tomlyn) 2.10.1 | BSD-2-Clause | reading and writing TOML |
| [MiniExcel](https://github.com/mini-software/MiniExcel) 1.46.0 | Apache-2.0 | reading and writing XLSX without an office suite |
| [ZXing.Net](https://github.com/micjahn/ZXing.Net) 0.16.11 | Apache-2.0 | reading QR / Data Matrix / Aztec codes |
| [QRCoder](https://github.com/Shane32/QRCoder) 1.6.0 | MIT | making QR codes (PNG written by QRCoder itself, no System.Drawing) |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) (+ DirectML) | MIT | running the photo and sound models |
| [BiRefNet](https://github.com/ZhengPeng7/BiRefNet) — `BiRefNet_lite` ONNX export by [onnx-community](https://huggingface.co/onnx-community/BiRefNet_lite-ONNX) | MIT | background removal model (downloaded on request, not redistributed) |
| [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) general x4v3 | BSD-3-Clause | upscaling model (downloaded on request) |
| [LaMa](https://github.com/advimman/lama), [OpenCV Zoo](https://github.com/opencv/opencv_zoo) export | Apache-2.0 | erasing model (downloaded on request) |
| [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet), OpenCV Zoo | MIT | face finder (downloaded on request) |
| [LPD-YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/license_plate_detection_yunet), OpenCV Zoo | Apache-2.0 | number plate finder (downloaded on request) |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) 1.9.6 / [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | MIT | running the speech models |
| [Whisper](https://github.com/openai/whisper) | MIT | speech to text models (downloaded on request) |
| [DeepFilterNet3](https://github.com/Rikorose/DeepFilterNet) | MIT / Apache-2.0 | voice clean-up model (downloaded on request) |
| [Spleeter](https://github.com/deezer/spleeter) 2 stems | MIT | vocals and music model (downloaded on request) |
| [Firefox Translations models](https://github.com/mozilla/firefox-translations-models) (Mozilla) | MPL-2.0 | translation on your computer (downloaded on request, not redistributed); Convertino runs them with its own code |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) b13171 | MIT | running the assistant's model (downloaded on request, not bundled; the Windows archive carries LLVM's OpenMP runtime, Apache-2.0 with LLVM exception) |
| [Qwen3.5](https://huggingface.co/Qwen) 2B and 4B, GGUF files by Unsloth | Apache-2.0 | the assistant's models (downloaded on request, not redistributed) |
| [Silero TTS](https://github.com/snakers4/silero-models) v5 CIS base | MIT | Russian and Azerbaijani voices (downloaded on request, not redistributed; `silero-cis.graph` in the app describes the same network without its weights). Their makers don't describe the recordings they were trained on |
| [silero-stress](https://github.com/snakers4/silero-stress) | MIT | stress of Russian words (downloaded on request) |
| Paradee-8M | Apache-2.0 | English voice (downloaded on request) |
| [misaki](https://github.com/hexgrad/misaki) dictionaries | Apache-2.0 | how English words are said (downloaded on request). The project doesn't state where the entries come from |
| [PDFium](https://pdfium.googlesource.com/pdfium/), built by [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) (bblanchon.PDFium.Linux 162.0.8230) | BSD-3-Clause / Apache-2.0; with FreeType, OpenJPEG, libjpeg-turbo, Little CMS, ICU and others, all texts in `licenses/PDFium.txt` beside the program | Linux: drawing PDF pages where poppler-utils isn't installed |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) 0.94.1 | MIT | Linux: talking to the desktop's portals |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | MIT | Linux and macOS user interface |
| [Inter](https://github.com/rsms/inter) (via Avalonia.Fonts.Inter) | OFL-1.1 | Linux / macOS UI font |
| [Catppuccin](https://github.com/catppuccin/catppuccin) palette | MIT | colour themes |
| [Feather icons](https://github.com/feathericons/feather) (style reference, redrawn) | MIT | Linux / macOS tool icons |

External programs Convertino calls when present (not bundled): **ffmpeg** (LGPL/GPL), **poppler-utils** (GPL), **Tesseract** (Apache-2.0), **LibreOffice** (MPL-2.0), **Microsoft Office** (proprietary, user-installed), **espeak-ng** (GPL), **GStreamer** and **PulseAudio** tools (LGPL).

On Windows, Segoe Fluent Icons and Segoe UI Variable are system fonts provided by the operating system. On macOS, PDF rendering (CoreGraphics), text recognition (Vision) and thumbnails (Quick Look) are system frameworks.
