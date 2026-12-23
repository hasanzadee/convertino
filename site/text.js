'use strict';
// the page's own English is in the HTML; everything the demo says is here
const TEXT = {
en: {
  start: 'Drag a file, or drop in a picture of your own', startTouch: 'Drag one of the files with your finger',
  tap: 'Now tap <kbd>Shift</kbd> without letting go', tapTouch: 'Hold still, or tap Shift with another finger',
  pick: 'Let go on a petal. <kbd>Shift</kbd> again shows more', pickTouch: 'Let go on a petal',
  only: 'Drop a picture here: PNG, JPG, WEBP, GIF or BMP', big: 'That picture is too big for a browser. The app takes it.',
  save: 'Save', demo: 'The app puts this next to the original', app: 'in the app', ring1: 'Convert', ring2: 'Tools',
  can: '.{0} becomes', tools: 'And also', none: 'Convertino doesn’t know .{0} yet. Any file still gets Zip, 7Z, checksums, splitting and Copy path.',
  half: 'Half', gray: 'B&W', square: 'Square', rounded: 'Rounded', photo: 'photo.png', aria: '{0}: press Enter to open the flower',
},
ru: {
  navFormats: 'Форматы', navInstall: 'Установить', title: 'Convertino: тяни файл, нажми Shift, выбери лепесток',
  h1: 'Тяни файл. Нажми Shift. Выбери лепесток.',
  lead: 'Convertino конвертирует и правит файлы тем жестом, который ты и так делаешь. Попробуй прямо здесь: на этих файлах или на картинке со своего компьютера.',
  under: 'Картинки здесь конвертируются по-настоящему, внутри браузера, и никуда не отправляются. PDF, видео и Word только показывают жест: саму работу делает приложение.',
  fmtH: 'Что у тебя за файл?', fmtP: 'Введи расширение и увидишь, во что его можно превратить.',
  cap1: 'Наведи на лепесток, и в центре появится результат с настоящим размером, пока файл ещё в руке.', cap2: 'Четыре темы, одиннадцать языков.',
  f1b: 'Всё остаётся на твоём компьютере.', f1: 'Конвертация, распознавание текста и ИИ работают офлайн. Без аккаунта, загрузок на сервер и телеметрии.',
  f2b: 'Оригинал не меняется.', f2: 'Результат появляется рядом новым файлом.', f3b: 'Бесплатно и открыто.', f3: 'Лицензия MIT, весь код на GitHub.',
  insH: 'Установка', winBtn: 'Скачать для Windows 10 и 11',
  winP: 'Ставится для твоего пользователя, права администратора не нужны. Установщик пока без подписи, поэтому Windows может показать «Система Windows защитила ваш компьютер»: нажми «Подробнее», потом «Выполнить в любом случае».',
  macP: 'Вставь в Терминал. macOS 13 или новее, Apple silicon и Intel.', linP: 'x64, нужна сессия X11. Ставится в домашнюю папку, без root.',
  ftRel: 'Все версии', ftBug: 'Сообщить о проблеме',
  start: 'Потяни файл или брось сюда свою картинку', startTouch: 'Потяни один из файлов пальцем',
  tap: 'Теперь нажми <kbd>Shift</kbd>, не отпуская', tapTouch: 'Замри или нажми Shift другим пальцем',
  pick: 'Отпусти на лепестке. Ещё раз <kbd>Shift</kbd> покажет другие', pickTouch: 'Отпусти на лепестке',
  only: 'Сюда можно бросить картинку: PNG, JPG, WEBP, GIF или BMP', big: 'Картинка слишком большая для браузера. Приложение с ней справится.',
  save: 'Скачать', demo: 'Приложение кладёт это рядом с оригиналом', app: 'в приложении', ring1: 'Форматы', ring2: 'Инструменты',
  can: '.{0} превращается в', tools: 'А ещё', none: 'Формат .{0} Convertino пока не знает. Но любой файл можно сжать в Zip и 7Z, разбить на части или проверить по контрольной сумме.',
  half: 'Вдвое', gray: 'Ч/Б', square: 'Квадрат', rounded: 'Углы', photo: 'фото.png', aria: '{0}: нажми Enter, чтобы открыть цветок',
},
az: {
  navFormats: 'Formatlar', navInstall: 'Quraşdır', title: 'Convertino: faylı sürüklə, Shift bas, ləçək seç',
  h1: 'Faylı sürüklə. Shift bas. Ləçək seç.',
  lead: 'Convertino faylları onsuz da etdiyin hərəkətlə çevirir və redaktə edir. Elə burada yoxla: bu fayllarla və ya öz kompüterindəki şəkillə.',
  under: 'Şəkillər burada həqiqətən çevrilir, brauzerin içində, heç yerə göndərilmir. PDF, video və Word yalnız hərəkəti göstərir: işi proqram görür.',
  fmtH: 'Hansı faylın var?', fmtP: 'Uzantını yaz və nəyə çevrilə biləcəyini gör.',
  cap1: 'Ləçəyin üstünə gəl: faylı buraxmamışdan əvvəl mərkəzdə nəticə və onun həqiqi ölçüsü görünür.', cap2: 'Dörd mövzu, on bir dil.',
  f1b: 'Hər şey kompüterində qalır.', f1: 'Çevirmə, mətn tanıma və Sİ oflayn işləyir. Hesab, serverə yükləmə və telemetriya yoxdur.',
  f2b: 'Orijinala toxunmur.', f2: 'Nəticə onun yanında yeni fayl kimi yaranır.', f3b: 'Pulsuz və açıq.', f3: 'MIT lisenziyası, bütün kod GitHub-dadır.',
  insH: 'Quraşdırma', winBtn: 'Windows 10 və 11 üçün yüklə',
  winP: 'Yalnız sənin istifadəçin üçün quraşdırılır, administrator hüququ lazım deyil. Quraşdırıcı hələ imzalanmayıb, ona görə Windows xəbərdarlıq göstərə bilər: “More info”, sonra “Run anyway” seç.',
  macP: 'Terminala yapışdır. macOS 13 və yuxarı, Apple silicon və Intel.', linP: 'x64, X11 sessiyası lazımdır. Ev qovluğuna quraşdırılır, root lazım deyil.',
  ftRel: 'Bütün versiyalar', ftBug: 'Problem bildir',
  start: 'Faylı sürüklə və ya öz şəklini bura at', startTouch: 'Fayllardan birini barmağınla sürüklə',
  tap: 'İndi buraxmadan <kbd>Shift</kbd> bas', tapTouch: 'Bir az gözlə və ya başqa barmaqla Shift bas',
  pick: 'Ləçəyin üstündə burax. Yenə <kbd>Shift</kbd> başqalarını göstərir', pickTouch: 'Ləçəyin üstündə burax',
  only: 'Bura şəkil at: PNG, JPG, WEBP, GIF və ya BMP', big: 'Şəkil brauzer üçün çox böyükdür. Proqram bacarır.',
  save: 'Yüklə', demo: 'Proqram bunu orijinalın yanına qoyur', app: 'proqramda', ring1: 'Çevirmə', ring2: 'Alətlər',
  can: '.{0} buna çevrilir:', tools: 'Həmçinin', none: 'Convertino .{0} formatını hələ tanımır. Amma istənilən faylı Zip və 7Z ilə sıxmaq, hissələrə bölmək və ya yoxlama cəmini hesablamaq olar.',
  half: 'Yarı', gray: 'Ağ-qara', square: 'Kvadrat', rounded: 'Künclər', photo: 'şəkil.png', aria: '{0}: çiçəyi açmaq üçün Enter bas',
}};
document.querySelectorAll('[data-t]').forEach(e => TEXT.en[e.dataset.t] = e.textContent);
TEXT.en.title = document.title;
let lang = (() => { try { return localStorage.lang; } catch { return null; } })() || (navigator.languages || []).map(l => l.slice(0, 2)).find(l => TEXT[l]);
if (!TEXT[lang]) lang = 'en';
const t = (k, a) => (TEXT[lang][k] ?? TEXT.en[k] ?? k).replace('{0}', a ?? '');

// extensions, what they convert to, tools
const FORMATS = [
  ['heic heif avif jxl jpg jpeg png webp gif bmp tiff tif ico psd svg qoi dng cr2 nef arw', ['JPG', 'PNG', 'WEBP', 'AVIF', 'GIF', 'PDF', 'TIFF', 'ICO', 'BMP', 'JPEG XL', 'QOI', 'PSD'], ['Crop', 'Annotate', 'Redact', 'Cut out', 'Compress', 'OCR', 'Strip GPS']],
  ['docx doc odt rtf', ['PDF', 'DOCX', 'TXT', 'HTML', 'Markdown', 'EPUB'], ['One PDF']],
  ['xlsx xls ods', ['PDF', 'CSV', 'JSON', 'Markdown', 'HTML'], ['One PDF']],
  ['pptx ppt odp', ['PDF', 'PNG', 'TXT'], ['One PDF']],
  ['pdf', ['DOCX', 'JPG', 'PNG', 'TXT'], ['Merge', 'Split', 'Rotate', 'Compress', 'Page numbers', 'Extract images', 'OCR']],
  ['html htm mhtml', ['PDF', 'PNG', 'DOCX', 'Markdown', 'EPUB'], ['One PDF']],
  ['md', ['PDF', 'DOCX', 'HTML', 'EPUB'], ['One PDF']],
  ['epub fb2 mobi azw azw3', ['PDF', 'DOCX', 'EPUB', 'TXT', 'Markdown'], []],
  ['cbz', ['PDF'], []],
  ['eml msg mbox', ['PDF', 'HTML', 'TXT'], ['Attachments']],
  ['dwg dxf', ['DXF', 'DWG', 'PDF', 'SVG', 'PNG'], []],
  ['stl obj ply off 3mf glb gltf', ['STL', 'OBJ', 'PLY', '3MF', 'GLB', 'PNG'], []],
  ['ttf otf woff woff2 ttc', ['TTF', 'OTF', 'WOFF2', 'WOFF', 'PDF'], []],
  ['gpx kml kmz geojson', ['GPX', 'KML', 'GeoJSON', 'CSV'], []],
  ['vcf ics', ['CSV'], []],
  ['mp4 mov mkv webm avi', ['MP4', 'WEBM', 'GIF', 'MP3', 'MOV', 'MKV', 'WAV'], ['Compress', '720p', 'Mute', 'Grab frame']],
  ['mp3 wav flac ogg opus m4a', ['MP3', 'WAV', 'FLAC', 'OGG', 'OPUS', 'M4A'], ['Loudness', 'Trim silence']],
  ['srt vtt ass ssa lrc', ['SRT', 'VTT', 'ASS'], ['UTF-8']],
  ['json yaml yml toml xml csv', ['JSON', 'YAML', 'TOML', 'XML', 'CSV', 'XLSX'], ['Pretty', 'Minify']],
  ['zip 7z rar tar gz bz2 xz', [], ['Extract', 'Zip', '7Z', 'TAR.GZ']],
];
