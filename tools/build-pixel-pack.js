// pixtuoid(MIT)의 픽셀 그림(.sprite)과 팔레트(pack.toml)를 픽셀 사무실이 바로 쓰는 JSON으로 바꾼다.
//   node tools/build-pixel-pack.js   →  src/pixelPack.json
// 그림 원본: vendor/pixtuoid/sprites (자세한 출처: vendor/NOTICE.md)
'use strict';
const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const dir = path.join(root, 'vendor', 'pixtuoid', 'sprites');
const toml = fs.readFileSync(path.join(dir, 'pack.toml'), 'utf8');

// [palette] "x" = "#rrggbb" / "transparent", [ramps] "x" = { of = "Y", level = n }
const palette = {}, ramps = {};
let section = '';
for (const raw of toml.split(/\r?\n/)) {
  const line = raw.replace(/\s+#.*$/, '').trim();
  const sec = line.match(/^\[(.+)\]$/);
  if (sec) { section = sec[1]; continue; }
  const m = line.match(/^"(.)"\s*=\s*(.+)$/u);
  if (!m) continue;
  if (section === 'palette') {
    const v = m[2].match(/"([^"]*)"/);
    if (v) palette[m[1]] = v[1] === 'transparent' ? null : v[1];
  } else if (section === 'ramps') {
    const r = m[2].match(/of\s*=\s*"(.)"\s*,\s*level\s*=\s*(-?\d+)/u);
    if (r) ramps[m[1]] = { of: r[1], level: +r[2] };
  }
}
const outline = (toml.match(/\[characters\][^[]*outline\s*=\s*"(.)"/u) || [])[1] || null;

// 머리 모양: [hairstyles."name@4x"] front = { behind = "...", over = "..." } ...
const hair = {};
const hs = /\[hairstyles\."([a-z_]+)@4x"\]\s*([\s\S]*?)(?=\n\[|$)/g;
let hm;
while ((hm = hs.exec(toml))) {
  const style = {};
  for (const view of ['front', 'back', 'side', 'crown']) {
    const vm = hm[2].match(new RegExp('^' + view + '\\s*=\\s*\\{([^}]*)\\}', 'm'));
    if (!vm) continue;
    const layer = {};
    for (const k of ['behind', 'over']) { const lm = vm[1].match(new RegExp(k + '\\s*=\\s*"([^"]+)\\.sprite"')); if (lm) layer[k] = lm[1]; }
    style[view] = layer;
  }
  hair[hm[1]] = style;
}

// .sprite: '#' 주석, '@frame n', '@mark name x y', 이어서 글자 하나 = 픽셀 하나 (공백으로 구분)
function parseSprite(file) {
  const frames = [];
  let cur = null;
  for (const raw of fs.readFileSync(file, 'utf8').split(/\r?\n/)) {
    if (!raw.trim() || raw.startsWith('#')) continue;
    if (raw.startsWith('@frame')) { cur = { rows: [], marks: {} }; frames.push(cur); continue; }
    const mk = raw.match(/^@mark\s+(\S+)\s+(\d+)\s+(\d+)/);
    if (mk) { if (cur) cur.marks[mk[1]] = [+mk[2], +mk[3]]; continue; }
    if (raw.startsWith('@')) continue;
    if (!cur) { cur = { rows: [], marks: {} }; frames.push(cur); }
    cur.rows.push(raw.trim().split(/\s+/).join(''));
  }
  const w = Math.max(...frames.map(f => Math.max(...f.rows.map(r => [...r].length))));
  const h = Math.max(...frames.map(f => f.rows.length));
  return { w, h, frames };
}

const SKIP = /^(building_|christmas|poinsettia|presents|lobster|token_|city)/;
const sprites = {};
for (const f of fs.readdirSync(dir).filter(n => n.endsWith('.sprite')).sort()) {
  const name = f.replace(/\.sprite$/, '');
  if (SKIP.test(name)) continue;
  const hi = name.endsWith('@4x');
  // 큰 그림(@4x)은 전부, 작은 그림(1x)은 아이콘만 (상태 표시용)
  if (!hi && !name.startsWith('icon_')) continue;
  sprites[name] = parseSprite(path.join(dir, f));
}

// 쓰인 글자가 팔레트·음영에 다 있는지 확인
const missing = new Set();
for (const s of Object.values(sprites)) for (const fr of s.frames) for (const r of fr.rows) for (const g of r) if (g !== '.' && !(g in palette) && !(g in ramps)) missing.add(g);
if (missing.size) { console.error('팔레트에 없는 글자: ' + [...missing].join(' ')); process.exit(1); }

const out = { source: 'pixtuoid (MIT) — vendor/NOTICE.md', palette, ramps, outline, hair, sprites };
const dest = path.join(root, 'src', 'pixelPack.json');
fs.writeFileSync(dest, JSON.stringify(out));
console.log('pixelPack.json: 그림 ' + Object.keys(sprites).length + '개, 머리 모양 ' + Object.keys(hair).length + '개, ' + Math.round(fs.statSync(dest).size / 1024) + ' KB');
