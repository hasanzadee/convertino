'use strict';
const $ = s => document.querySelector(s), NS = 'http://www.w3.org/2000/svg';
const stage = $('#stage'), flower = $('#flower'), ghost = $('#ghost'), touchy = matchMedia('(pointer:coarse)').matches;
const size = n => n < 1024 ? n + ' B' : n < 1048576 ? Math.round(n / 1024) + ' KB' : (n / 1048576).toFixed(n < 10485760 ? 2 : 1) + ' MB';
const say = k => $('#hint').innerHTML = t(touchy && TEXT.en[k + 'Touch'] ? k + 'Touch' : k);   // own strings only, never file names
const make = (tag, props) => Object.assign(document.createElement(tag), props);

/* ---- pictures, converted for real ---- */

const canvas = (w, h) => make('canvas', { width: w, height: h });
const blob = (c, type, q) => new Promise(ok => c.toBlob(b => ok(b && b.type === type ? b : null), type, q));   // Safari answers WEBP with a PNG
const png = c => blob(c, 'image/png');
function flat(src) { const c = canvas(src.width, src.height), g = c.getContext('2d'); g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height); g.drawImage(src, 0, 0); return c; }

async function pdf(src) {   // one page, the picture as a JPEG
  const j = new Uint8Array(await (await blob(flat(src), 'image/jpeg', .9)).arrayBuffer()), w = src.width * .75, h = src.height * .75, body = `q ${w} 0 0 ${h} 0 0 cm /I Do Q`;
  const parts = [], at = []; let n = 0;
  const put = x => { const b = typeof x === 'string' ? new TextEncoder().encode(x) : x; parts.push(b); n += b.length; };
  const obj = (i, s, data) => { at[i] = n; put(`${i} 0 obj\n${s}\n`); if (data) { put('stream\n'); put(data); put('\nendstream\n'); } put('endobj\n'); };
  put('%PDF-1.4\n');
  obj(1, '<</Type/Catalog/Pages 2 0 R>>');
  obj(2, '<</Type/Pages/Kids[3 0 R]/Count 1>>');
  obj(3, `<</Type/Page/Parent 2 0 R/MediaBox[0 0 ${w} ${h}]/Contents 4 0 R/Resources<</XObject<</I 5 0 R>>>>>>`);
  obj(4, `<</Length ${body.length}>>`, body);
  obj(5, `<</Type/XObject/Subtype/Image/Width ${src.width}/Height ${src.height}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length ${j.length}>>`, j);
  const x = n;
  put('xref\n0 6\n0000000000 65535 f \n' + at.slice(1).map(o => String(o).padStart(10, '0') + ' 00000 n \n').join('') + `trailer<</Size 6/Root 1 0 R>>\nstartxref\n${x}\n%%EOF`);
  return new Blob(parts, { type: 'application/pdf' });
}

const TOOLS = {
  half(s) { const c = canvas(Math.max(1, s.width >> 1), Math.max(1, s.height >> 1)), g = c.getContext('2d'); g.imageSmoothingQuality = 'high'; g.drawImage(s, 0, 0, c.width, c.height); return c; },
  gray(s) {
    const c = canvas(s.width, s.height), g = c.getContext('2d'); g.drawImage(s, 0, 0);
    const d = g.getImageData(0, 0, c.width, c.height), p = d.data;
    for (let i = 0; i < p.length; i += 4) p[i] = p[i + 1] = p[i + 2] = p[i] * .299 + p[i + 1] * .587 + p[i + 2] * .114;
    g.putImageData(d, 0, 0); return c;
  },
  square(s) {
    const n = Math.max(s.width, s.height), c = canvas(n, n), g = c.getContext('2d'), k = n / Math.min(s.width, s.height) * 1.1;
    const tiny = canvas(24, 24); tiny.getContext('2d').drawImage(s, 0, 0, 24, 24);   // blurred by stretching: canvas filters don't work everywhere
    g.imageSmoothingQuality = 'high'; g.drawImage(tiny, (n - s.width * k) / 2, (n - s.height * k) / 2, s.width * k, s.height * k);
    g.drawImage(s, (n - s.width) / 2, (n - s.height) / 2); return c;
  },
  rounded(s) {
    const w = s.width, h = s.height, r = Math.min(w, h) * .08, c = canvas(w, h), g = c.getContext('2d');
    g.moveTo(r, 0); g.arcTo(w, 0, w, h, r); g.arcTo(w, h, 0, h, r); g.arcTo(0, h, 0, 0, r); g.arcTo(0, 0, w, 0, r); g.clip(); g.drawImage(s, 0, 0); return c;
  },
};

// rings of petals: { label or key, ext, run }. No run: only the app does it
const plain = (...names) => names.map(l => ({ label: l }));
const PETALS = {
  img: [[
    { label: 'JPG', ext: 'jpg', run: s => blob(flat(s), 'image/jpeg', .9) }, { label: 'WEBP', ext: 'webp', run: s => blob(s, 'image/webp', .85) }, { label: 'AVIF', ext: 'avif' },
    { label: 'PDF', ext: 'pdf', run: pdf }, { label: 'PNG', ext: 'png', run: png }, { label: 'GIF', ext: 'gif' },
  ], Object.keys(TOOLS).map(key => ({ key, ext: 'png', run: s => png(TOOLS[key](s)) }))],
  pdf: [plain('DOCX', 'JPG', 'TXT', 'PNG').map(ext), plain('Split', 'Rotate', 'Compress', 'Numbers', 'Clean')],
  mp4: [plain('WEBM', 'GIF', 'MP3', 'MOV', 'MKV', 'WAV').map(ext), plain('Compress', '720p', 'Mute', 'Frame')],
  docx: [plain('PDF', 'TXT', 'PNG', 'ODT', 'HTML', 'EPUB').map(ext)],
};
function ext(p) { return { ...p, ext: p.label.toLowerCase() }; }
const name = p => p.key ? t(p.key) : p.label;

function paint() {   // the sample photo, drawn here
  const c = canvas(1600, 1200), g = c.getContext('2d'), s = g.createLinearGradient(0, 0, 0, 900);
  s.addColorStop(0, '#23366f'); s.addColorStop(.55, '#d9759a'); s.addColorStop(1, '#ffc98a'); g.fillStyle = s; g.fillRect(0, 0, 1600, 1200);
  let r = 7; const rnd = () => (r = r * 16807 % 2147483647) / 2147483647;
  g.fillStyle = '#fff'; for (let i = 0; i < 170; i++) { g.globalAlpha = rnd() * .7; g.fillRect(rnd() * 1600, rnd() * 420, 2.4, 2.4); }
  g.globalAlpha = 1; g.fillStyle = '#fff3cf'; g.beginPath(); g.arc(1080, 560, 92, 0, 7); g.fill();
  [['#8a4f86', 720, 120], ['#573a72', 830, 95], ['#30264f', 960, 70]].forEach(([col, y, h], k) => {
    g.fillStyle = col; g.beginPath(); g.moveTo(0, 1200);
    for (let x = 0; x <= 1600; x += 8) g.lineTo(x, y + Math.sin(x / (170 - k * 30) + k * 2) * h * .6 + Math.sin(x / 47 + k) * h * .25 + rnd() * 5);
    g.lineTo(1600, 1200); g.fill();
  });
  return c;
}
function thumb(src) { const k = 160 / Math.max(src.width, src.height), c = canvas(Math.max(1, src.width * k), Math.max(1, src.height * k)); c.getContext('2d').drawImage(src, 0, 0, c.width, c.height); return c.toDataURL('image/jpeg', .8); }

/* ---- the desktop and the flower ---- */

let files = [], cur = null;   // cur: the drag in progress { f, x, y, open, ring, sel, cx, cy, r, sizes, keys }

function pic(f) { const d = make('div', { className: 'pic ' + f.kind }); if (f.kind === 'img') d.style.backgroundImage = `url(${f.thumb})`; else d.textContent = f.kind.toUpperCase(); return d; }
function draw() {
  $('#files').replaceChildren(...files.map(f => {
    const b = make('button', { className: 'file', type: 'button' });
    b.setAttribute('aria-label', t('aria', f.name()));
    b.append(pic(f), make('span', { textContent: f.name() }));
    b.addEventListener('pointerdown', e => grab(e, f, b));
    b.addEventListener('keydown', e => {
      if (e.key !== 'Enter' || cur) return;
      e.preventDefault(); e.stopPropagation(); start(f, stage.clientWidth / 2, stage.clientHeight / 2); cur.keys = true; open(); choose(0);
    });
    return b;
  }));
}

function start(f, x, y) { cur = { f, x, y, open: false, ring: 0, sel: -1, sizes: {} }; say('tap'); }
function open() {
  const w = stage.clientWidth, h = stage.clientHeight, r = cur.r = innerWidth <= 760 ? 165 : 210;
  cur.cx = w < r * 2 ? w / 2 : Math.min(Math.max(cur.x, r), w - r); cur.cy = Math.min(Math.max(cur.y, r), h - r);
  cur.open = true; flower.style.left = cur.cx + 'px'; flower.style.top = cur.cy + 'px';
  flower.removeAttribute('hidden'); render(); say('pick'); weigh();
}
function flip() {
  if (!cur.open) return open();
  cur.ring = (cur.ring + 1) % PETALS[cur.f.kind].length; cur.sel = -1; render(); weigh();
  if (cur.keys) choose(0); else aim(cur.x, cur.y);
}
function close() {
  cur = null; flower.setAttribute('hidden', ''); ghost.hidden = true; $('#shift').hidden = true; stage.classList.remove('over');
  document.querySelectorAll('.away').forEach(e => e.classList.remove('away')); say('start');
}

function svg(tag, attrs, text) { const e = document.createElementNS(NS, tag); for (const k in attrs) e.setAttribute(k, attrs[k]); if (text != null) e.textContent = text; return e; }
function render() {
  const { f, ring, sel, sizes } = cur, ps = PETALS[f.kind][ring], n = ps.length, out = [];
  ps.forEach((p, i) => {
    const mid = -Math.PI / 2 + i * 2 * Math.PI / n, R = 190, q = 88, gap = 13;
    // edges run parallel to the spokes, so the gap between petals keeps one width
    const at = (r, side) => { const a = mid + side * (Math.PI / n - Math.asin(gap / r)); return (r * Math.cos(a)).toFixed(1) + ' ' + (r * Math.sin(a)).toFixed(1); };
    const g = svg('g', { class: 'petal' + (i === sel ? ' on' : '') }), x = 141 * Math.cos(mid), y = 141 * Math.sin(mid), b = sizes[ring + ':' + i];
    const sub = f.kind !== 'img' ? '' : !p.run || b === null ? t('app') : b ? size(b.size) : f.src ? '…' : '';
    g.append(svg('path', { d: `M${at(q, -1)}L${at(R, -1)}A${R} ${R} 0 0 1 ${at(R, 1)}L${at(q, 1)}A${q} ${q} 0 0 0 ${at(q, -1)}Z` }), svg('text', { x, y: y + (sub ? 0 : 6), class: 'l' }, name(p)));
    if (sub) g.append(svg('text', { x, y: y + 18, class: 's' }, sub));
    out.push(g);
  });
  const p = ps[sel], b = sizes[ring + ':' + sel];
  out.push(svg('circle', { r: 62, class: 'hub' }), svg('text', { y: b ? -2 : 5, class: 'ht' }, p ? (p.ext && !p.key ? '→ ' : '') + name(p) : t('ring' + (ring + 1))));
  if (b) out.push(svg('text', { y: 18, class: 'hs' }, `${size(b.size)} · ${b.size <= f.bytes ? '−' : '+'}${Math.abs(Math.round((b.size / f.bytes - 1) * 100))}%`));
  flower.replaceChildren(...out);
}

/* like the app's live preview: every petal is worked out while you aim */
async function weigh() {
  const c = cur, ring = c.ring, src = c.f.src;
  if (!src || src.width * src.height > 2.5e7) return;
  for (const [i, p] of PETALS.img[ring].entries()) {
    const key = ring + ':' + i;
    if (!p.run || c.sizes[key] !== undefined) continue;
    const b = await p.run(src).catch(() => null);
    if (cur !== c) return;
    c.sizes[key] = b; render();
    await new Promise(r => setTimeout(r));
    if (cur !== c || c.ring !== ring) return;
  }
}
function choose(i) { if (i !== cur.sel) { cur.sel = i; render(); } }
function aim(x, y) {
  cur.x = x; cur.y = y; if (!cur.open) return;
  const dx = x - cur.cx, dy = y - cur.cy, d = Math.hypot(dx, dy) * 210 / cur.r, n = PETALS[cur.f.kind][cur.ring].length;
  choose(d < 64 || d > 250 ? -1 : (Math.round((Math.atan2(dy, dx) + Math.PI / 2) / (2 * Math.PI / n)) + n) % n);
}
async function drop() {
  const c = cur, p = c.open && PETALS[c.f.kind][c.ring][c.sel], b = c.sizes[c.ring + ':' + c.sel];
  close();
  if (p) card(c.f, p, b || (p.run && c.f.src ? await p.run(c.f.src).catch(() => null) : null));
}
function card(f, p, b) {
  const [, base, old] = f.name().match(/^(.*?)(?:\.([^.]*))?$/), out = base + (p.ext && !p.key && p.ext !== old ? '' : ` (${name(p).toLowerCase()})`) + '.' + (p.ext || old);
  const d = make('div', { className: 'card' }), txt = make('div');
  txt.append(make('b', { textContent: out }), make('small', { textContent: b ? `${size(f.bytes)} → ${size(b.size)}` : t('demo') }));
  d.append(pic(f), txt);
  if (b) d.append(make('a', { href: URL.createObjectURL(b), download: out, textContent: t('save') }));
  const box = $('#cards'); box.prepend(d);
  while (box.children.length > 3) { const a = box.lastChild.querySelector('a'); if (a) URL.revokeObjectURL(a.href); box.lastChild.remove(); }
}

/* ---- dragging a file of the page ---- */

const local = e => { const r = stage.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
function grab(e, f, el) {
  if (e.button || cur) return;
  e.preventDefault(); el.focus({ preventScroll: true });
  const [x0, y0] = local(e), id = e.pointerId, off = new AbortController(), on = (ev, fn) => addEventListener(ev, v => v.pointerId === id && fn(v), { signal: off.signal });
  let hold, moved = false;
  on('pointermove', ev => {
    const [x, y] = local(ev);
    if (!moved) {
      if (Math.hypot(x - x0, y - y0) < 6) return;
      moved = true; start(f, x, y); el.classList.add('away'); ghost.replaceChildren(pic(f)); ghost.hidden = false; $('#shift').hidden = !touchy;
    }
    if (!cur) return;
    ghost.style.left = x + 'px'; ghost.style.top = y + 'px'; aim(x, y);
    if (touchy && !cur.open) { clearTimeout(hold); hold = setTimeout(() => cur && !cur.open && open(), 600); }
  });
  on('pointerup', () => { clearTimeout(hold); off.abort(); if (moved && cur) drop(); });
  on('pointercancel', () => { clearTimeout(hold); off.abort(); if (cur) close(); });
}
$('#shift').addEventListener('pointerdown', e => { e.preventDefault(); if (cur) flip(); });
addEventListener('keydown', e => {
  if (!cur) return;
  if (e.key === 'Shift') { if (!e.repeat) flip(); return; }
  if (e.key === 'Escape') return close();
  if (!cur.keys) return;
  const n = PETALS[cur.f.kind][cur.ring].length;
  if (e.key === 'ArrowRight' || e.key === 'ArrowDown') choose((cur.sel + 1) % n);
  else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') choose((cur.sel - 1 + n) % n);
  else if (e.key === 'Enter') drop();
  else return;
  e.preventDefault();
});

/* ---- a real picture from the computer: the same gesture, Shift is read off the drag itself ---- */

let shift = false;
addEventListener('dragover', e => e.preventDefault());
addEventListener('drop', e => e.preventDefault());
stage.addEventListener('dragover', e => {
  if (![...e.dataTransfer.types].includes('Files')) return;
  e.dataTransfer.dropEffect = 'copy';
  const [x, y] = local(e);
  if (!cur) { start({ kind: 'img', name: () => '', thumb: '', bytes: 1 }, x, y); stage.classList.add('over'); shift = e.shiftKey; }   // the file itself is readable only once dropped
  if (e.shiftKey && !shift) flip();
  shift = e.shiftKey; aim(x, y);
});
stage.addEventListener('dragleave', e => { if (cur && !stage.contains(e.relatedTarget)) close(); });
stage.addEventListener('drop', async e => {
  const file = e.dataTransfer.files[0], c = cur;
  close(); if (!file) return;
  if (!/^image\/(png|jpeg|webp|gif|bmp|avif)$/.test(file.type)) return say('only');
  let bmp; try { bmp = await createImageBitmap(file); } catch { return say('only'); }
  if (bmp.width * bmp.height > 5e7) return say('big');
  const src = canvas(bmp.width, bmp.height); src.getContext('2d').drawImage(bmp, 0, 0); bmp.close();
  const f = { kind: 'img', name: () => file.name, bytes: file.size, src, thumb: thumb(src) };
  files.length = Math.min(files.length, 4); files.push(f); draw();
  const p = c?.open && PETALS.img[c.ring][c.sel];
  if (p) card(f, p, p.run ? await p.run(src).catch(() => null) : null);
});

/* ---- formats, install, language ---- */

function answer(q) {
  const x = q.trim().toLowerCase().replace(/^\./, ''), box = $('#answer'), exts = r => r[0].split(' ');
  const row = FORMATS.find(r => exts(r).includes(x)) || FORMATS.find(r => exts(r).some(k => k.startsWith(x)));
  if (!row) return box.replaceChildren(make('h3', { textContent: t('none', x) }));
  const shown = exts(row).find(k => k === x) || exts(row).find(k => k.startsWith(x)), same = { jpg: 'jpeg', tiff: 'tif', markdown: 'md', yaml: 'yml' };
  const to = row[1].filter(k => k.toLowerCase() !== shown && same[k.toLowerCase()] !== shown);
  const list = (a, cls) => { const u = make('ul', { className: cls }); u.append(...a.map(k => make('li', { textContent: k }))); return u; };
  box.replaceChildren(make('h3', { textContent: to.length ? t('can', shown) : '.' + shown }));
  if (to.length) box.append(list(to, ''));
  if (row[2].length) { if (to.length) box.append(make('p', { textContent: t('tools') })); box.append(list(row[2], to.length ? 'tools' : '')); }
}
$('#ext').addEventListener('input', e => answer(e.target.value || 'dwg'));
$('#chips').append(...['heic', 'docx', 'dwg', 'epub', 'msg', 'mp4', 'stl', 'woff2', 'json'].map(x => make('button', { type: 'button', textContent: x, onclick: () => { $('#ext').value = x; answer(x); } })));

function os(k) { document.querySelectorAll('#tabs button').forEach(b => b.setAttribute('aria-pressed', b.dataset.os === k)); document.querySelectorAll('.panel').forEach(p => p.hidden = p.dataset.os !== k); }
$('#tabs').addEventListener('click', e => e.target.dataset.os && os(e.target.dataset.os));
os(/Mac|iPhone|iPad/.test(navigator.userAgent) ? 'mac' : /Linux/.test(navigator.userAgent) && !/Android/.test(navigator.userAgent) ? 'linux' : 'win');

function speak(l) {
  lang = l; document.documentElement.lang = l; document.title = t('title');
  document.querySelectorAll('[data-t]').forEach(e => e.textContent = t(e.dataset.t));
  draw(); say('start'); answer($('#ext').value || 'dwg');
}
$('#lang').value = lang;
$('#lang').addEventListener('change', e => { try { localStorage.lang = e.target.value; } catch { } speak(e.target.value); });

png(paint()).then(async b => {
  const src = paint();
  files = [{ kind: 'img', name: () => t('photo'), src, bytes: b.size, thumb: thumb(src) }, ...['report.pdf', 'holiday.mp4', 'letter.docx'].map(n => ({ kind: n.split('.')[1], name: () => n }))];
  speak(lang);
});
