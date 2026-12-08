// 픽셀 사무실 — 위에서 내려다본 2D 픽셀 사무실에서 팀원(클로드·코덱스·제미나이)이 지금 '어디서 무엇을' 하는지 보여 준다.
//  · 그림: pixtuoid(MIT)의 픽셀 그림(.sprite)과 팔레트, 음영(OKLab ramp) 방식 → vendor/NOTICE.md
//  · 도구 → 방 매핑·말풍선 문구, 타일 A* 길찾기: AI-office(MIT)의 normalize.js·pathfind.js 를 옮겨 씀 → vendor/NOTICE.md
// 화면(ui.html)과의 약속은 예전 3D 사무실과 같다: window.updateOfficeScene(agentState, events, state, extra), window.officeAPI
import PACK from './pixelPack.json';

(function () {
  'use strict';
  const host = document.getElementById('officeScene');
  if (!host) return;

  // ───────────── 색: pixtuoid 팔레트 + 음영(ramp) ─────────────
  const hex2rgb = h => [parseInt(h.slice(1, 3), 16), parseInt(h.slice(3, 5), 16), parseInt(h.slice(5, 7), 16)];
  const rgb2hex = c => '#' + c.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('');
  const toLin = v => { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const toSrgb = v => 255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.pow(v, 1 / 2.4) - 0.055);
  function oklab([r, g, b]) {
    r = toLin(r); g = toLin(g); b = toLin(b);
    const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b), m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b), s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
    return [0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s, 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s];
  }
  function fromOklab([L, a, b]) {
    const l = Math.pow(L + 0.3963377774 * a + 0.2158037573 * b, 3), m = Math.pow(L - 0.1055613458 * a - 0.0638541728 * b, 3), s = Math.pow(L - 0.0894841775 * a - 1.2914855480 * b, 3);
    return [toSrgb(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s), toSrgb(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s), toSrgb(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s)];
  }
  // pixtuoid Rgb::ramp: 밝은 쪽은 따뜻하게, 어두운 쪽은 차갑게, OKLab에서 같은 밝기 간격으로
  const rampMemo = new Map();
  function ramp(hex, level) {
    if (!level) return hex;
    const key = hex + level; if (rampMemo.has(key)) return rampMemo.get(key);
    const lit = level > 0, base = oklab(hex2rgb(hex));
    let aim = base[0], out = hex;
    for (let k = 1; k <= Math.abs(level); k++) {
      const keep = Math.pow(0.9, k);
      const own = lit ? 1 - (1 - base[0]) * keep : base[0] * keep;
      const hue = (lit ? 80 : 280) * Math.PI / 180, pull = 0.006 * k;
      const room = lit ? 1 - aim : aim, gap = Math.min(0.02, room / (10 - k + 2));
      aim = lit ? Math.max(own, aim + gap) : Math.min(own, aim - gap);
      out = rgb2hex(fromOklab([Math.max(0, Math.min(1, aim)), base[1] + pull * Math.cos(hue), base[2] + pull * Math.sin(hue)]));
    }
    rampMemo.set(key, out); return out;
  }
  const RECOLOR = { H: 'hairColor', S: 'skin', B: 'top', P: 'bottom' };
  function colorOf(g, prof) {
    if (g === '.') return null;
    const r = PACK.ramps[g];
    if (r) return ramp(colorOf(r.of, prof) || '#000000', r.level);
    if (prof && RECOLOR[g] && prof[RECOLOR[g]]) return prof[RECOLOR[g]];
    return PACK.palette[g] || null;
  }

  // ───────────── 그림 → 캔버스 (팀원 색별로 캐시) ─────────────
  const SP = PACK.sprites;
  const cache = new Map();
  function paint(ctx, frame, ox, oy, prof) {
    frame.rows.forEach((row, y) => { let x = 0; for (const g of row) { const c = colorOf(g, prof); if (c) { ctx.fillStyle = c; ctx.fillRect(ox + x, oy + y, 1, 1); } x++; } });
  }
  function spriteCanvas(name, frameIdx = 0, prof = null, flip = false) {
    const key = name + '|' + frameIdx + '|' + (prof ? prof.key : '') + (flip ? '|f' : '');
    let c = cache.get(key); if (c) return c;
    const s = SP[name]; if (!s) return null;
    const fr = s.frames[frameIdx % s.frames.length];
    c = document.createElement('canvas'); c.width = s.w; c.height = s.h;
    const g = c.getContext('2d'); if (flip) { g.translate(s.w, 0); g.scale(-1, 1); }
    paint(g, fr, 0, 0, prof); cache.set(key, c); return c;
  }
  // 캐릭터: 머리 뒤 레이어 → 몸 → 머리 위 레이어를 머리 표시(@mark head.*) 자리에 겹치고, 한 줄 외곽선을 두른다
  const HEAD_PAD = 12;
  function charCanvas(body, frameIdx, prof, view) {
    const key = 'C|' + body + '|' + frameIdx + '|' + prof.key + '|' + view;
    let c = cache.get(key); if (c) return c;
    const s = SP[body + '@4x']; if (!s) return null;
    const fr = s.frames[frameIdx % s.frames.length];
    const W = s.w + 2, H = s.h + HEAD_PAD + 2;
    c = document.createElement('canvas'); c.width = W; c.height = H;
    const g = c.getContext('2d');
    const head = fr.marks['head.' + view] || fr.marks['head.front'];
    const style = PACK.hair[prof.hair] || PACK.hair.crop, layer = style && (style[view] || style.front);
    const put = (name) => { const ls = SP[name + '@4x'] || SP[name]; if (!ls || !head) return; const lf = ls.frames[0], lm = lf.marks['head.' + view] || lf.marks['head.front'] || [0, 0]; paint(g, lf, 1 + head[0] - lm[0], 1 + HEAD_PAD + head[1] - lm[1], prof); };
    if (layer && layer.behind) put(layer.behind.replace(/@4x$/, ''));
    paint(g, fr, 1, 1 + HEAD_PAD, prof);
    if (layer && layer.over) put(layer.over.replace(/@4x$/, ''));
    // 외곽선 (pixtuoid [characters] outline)
    const img = g.getImageData(0, 0, W, H), d = img.data, out = hex2rgb(PACK.palette[PACK.outline] || '#16121a');
    const solid = (x, y) => x >= 0 && y >= 0 && x < W && y < H && d[(y * W + x) * 4 + 3] > 0;
    const marks = [];
    for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if (!solid(x, y) && (solid(x - 1, y) || solid(x + 1, y) || solid(x, y - 1) || solid(x, y + 1))) marks.push((y * W + x) * 4);
    for (const i of marks) { d[i] = out[0]; d[i + 1] = out[1]; d[i + 2] = out[2]; d[i + 3] = 255; }
    g.putImageData(img, 0, 0);
    cache.set(key, c); return c;
  }

  // ───────────── 사무실 배치 (월드 좌표 = 픽셀, 8px 칸 길찾기) ─────────────
  const W = 512, H = 320, CELL = 8, GW = W / CELL, GH = H / CELL, WALL_H = 22;
  const ROOMS = {
    desk: { name: '내 자리', x: 0, y: 0, w: 264, h: 196, floor: 'wood' },
    library: { name: '자료실', icon: '📖', x: 264, y: 0, w: 128, h: 108, floor: 'carpetB' },
    server: { name: '서버실', icon: '🖥', x: 392, y: 0, w: 120, h: 108, floor: 'tile' },
    research: { name: '정보검색실', icon: '🌐', x: 264, y: 108, w: 128, h: 88, floor: 'carpetG' },
    meeting: { name: '회의실', icon: '🤝', x: 392, y: 108, w: 120, h: 88, floor: 'carpetR' },
    lounge: { name: '휴게실', icon: '☕', x: 0, y: 196, w: 512, h: 124, floor: 'wood2' },
  };
  // 문 (벽에 뚫린 칸): [x, y] 칸 좌표
  const DOORS = [[33, 6], [33, 7], [33, 17], [33, 18], [49, 6], [49, 7], [49, 17], [49, 18], [40, 13], [41, 13], [55, 13], [56, 13], [14, 24], [15, 24], [16, 24], [36, 24], [37, 24], [55, 24], [56, 24]];
  const FURN = []; // { sprite, x, y, block: [x,y,w,h] }
  const add = (sprite, x, y, blockH = 8, opt = {}) => { const s = SP[sprite + '@4x']; if (!s) return; FURN.push({ sprite: sprite + '@4x', x, y, w: s.w, h: s.h, blockH, flip: !!opt.flip, wall: !!opt.wall }); };
  // 내 자리: 책상 세 개 (보는 쪽을 향한 책상, 사람은 책상 뒤에 앉음)
  const DESKS = { claude: { x: 22, y: 92 }, codex: { x: 104, y: 92 }, gemini: { x: 186, y: 92 } };
  for (const id in DESKS) { const d = DESKS[id]; add('desk_chair', d.x + 12, d.y - 14, 0); add('desk', d.x, d.y, 12); add('desk_cup', d.x + 6, d.y + 2, 0); }
  add('plant_tall', 4, 26, 8); add('bulletin_board', 96, 4, 0, { wall: true }); add('wall_clock', 60, 4, 0, { wall: true }); add('coat_rack', 238, 30, 8); add('plant', 244, 160, 8); add('printer', 120, 150, 10);
  // 자료실
  add('bookshelf', 272, 18, 10); add('bookshelf', 306, 18, 10); add('bookshelf', 340, 18, 10); add('filing_cabinet', 372, 40, 8); add('plant_succulent', 270, 84, 6);
  // 서버실
  add('filing_cabinet', 398, 20, 8); add('filing_cabinet', 420, 20, 8); add('tv_stand', 446, 22, 10); add('printer', 478, 36, 10); add('standing_desk', 420, 64, 10);
  // 정보검색실
  add('phone_booth', 270, 112, 12); add('standing_desk', 318, 130, 10); add('notice_board', 344, 110, 0, { wall: true }); add('plant_flower', 372, 172, 6);
  // 회의실
  add('whiteboard', 440, 110, 0, { wall: true }); add('meeting_table', 420, 140, 14); add('meeting_chair', 404, 148, 6); add('meeting_chair', 486, 148, 6, { flip: true });
  // 휴게실
  add('vending_machine', 8, 204, 12); add('water_cooler', 44, 212, 8); add('snack_shelf', 70, 206, 10); add('kitchen_island', 130, 250, 14); add('pantry', 200, 204, 12);
  add('meeting_sofa', 296, 272, 10); add('side_table', 362, 278, 8); add('fish_tank', 400, 206, 12); add('floor_lamp', 458, 220, 6); add('plant_tall', 488, 204, 8); add('plant', 270, 214, 6); add('tv_stand', 300, 214, 10);

  const blocked = new Uint8Array(GW * GH);
  const cellOf = (x, y) => [Math.floor(x / CELL), Math.floor(y / CELL)];
  function buildGrid() {
    blocked.fill(0);
    // 바깥·방 사이 벽
    for (let x = 0; x < GW; x++) for (let y = 0; y < GH; y++) {
      const px = x * CELL + 4, py = y * CELL + 4;
      if (py < WALL_H || x === 0 || x === GW - 1 || y === GH - 1) blocked[y * GW + x] = 1;
      if (x === 33 && py < 196) blocked[y * GW + x] = 1;          // 내 자리 | 자료실·정보검색실
      if (x === 49 && py < 196) blocked[y * GW + x] = 1;          // 자료실 | 서버실, 정보검색실 | 회의실
      if (y === 13 && px > 264) blocked[y * GW + x] = 1;          // 위 방들 | 아래 방들
      if (y === 24) blocked[y * GW + x] = 1;                      // 위층 | 휴게실
    }
    for (const [x, y] of DOORS) blocked[y * GW + x] = 0;
    for (const f of FURN) {
      if (!f.blockH || f.wall) continue;
      const [x0, y0] = cellOf(f.x + 2, f.y + f.h - f.blockH), [x1, y1] = cellOf(f.x + f.w - 3, f.y + f.h - 1);
      for (let y = y0; y <= y1; y++) for (let x = x0; x <= x1; x++) if (x >= 0 && y >= 0 && x < GW && y < GH) blocked[y * GW + x] = 1;
    }
  }
  buildGrid();
  const walkable = (x, y) => x >= 0 && y >= 0 && x < GW && y < GH && !blocked[y * GW + x];
  // 타일 A* (AI-office pathfind.js를 옮김)
  function findPath(sx, sy, tx, ty) {
    if (sx === tx && sy === ty) return [];
    if (!walkable(tx, ty)) return null;
    const idx = (x, y) => y * GW + x, start = idx(sx, sy);
    const open = [start], came = new Map(), g = new Map([[start, 0]]), f = new Map([[start, Math.abs(sx - tx) + Math.abs(sy - ty)]]), closed = new Set();
    while (open.length) {
      let bi = 0; for (let i = 1; i < open.length; i++) if ((f.get(open[i]) ?? Infinity) < (f.get(open[bi]) ?? Infinity)) bi = i;
      const cur = open.splice(bi, 1)[0], cx = cur % GW, cy = Math.floor(cur / GW);
      if (cx === tx && cy === ty) { const p = []; let k = cur; while (k !== start) { p.push([k % GW, Math.floor(k / GW)]); k = came.get(k); } return p.reverse(); }
      closed.add(cur);
      for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
        const nx = cx + dx, ny = cy + dy; if (!walkable(nx, ny)) continue;
        const nk = idx(nx, ny); if (closed.has(nk)) continue;
        const ng = g.get(cur) + 1;
        if (ng < (g.get(nk) ?? Infinity)) { came.set(nk, cur); g.set(nk, ng); f.set(nk, ng + Math.abs(nx - tx) + Math.abs(ny - ty)); if (!open.includes(nk)) open.push(nk); }
      }
    }
    return null;
  }
  function nearestWalkable(x, y) {
    if (walkable(x, y)) return [x, y];
    for (let r = 1; r < 8; r++) for (let dx = -r; dx <= r; dx++) for (let dy = -r; dy <= r; dy++) { if (Math.abs(dx) !== r && Math.abs(dy) !== r) continue; if (walkable(x + dx, y + dy)) return [x + dx, y + dy]; }
    return [x, y];
  }
  // 방 안에서 팀원마다 설 자리 (발 위치, 픽셀)
  const SPOTS = {
    exit: [[124, 316]],
    library: [[290, 78], [324, 78], [356, 78]], server: [[410, 60], [448, 84], [486, 78]], research: [[290, 176], [330, 176], [360, 150]],
    meeting: [[412, 186], [452, 188], [494, 186]], lounge: [[310, 301], [336, 301], [362, 301]], mydesk: null,
    coffee: [[60, 262], [92, 262], [180, 300]],
  };

  // ───────────── 팀원 ─────────────
  const AGENTS = ['claude', 'codex', 'gemini'];
  const NAMES = { claude: '클로드', codex: '코덱스', gemini: '제미나이' };
  const COLORS = { claude: '#d97757', codex: '#3fb68b', gemini: '#5b8def' };
  const DEFAULT_PROFILES = {
    claude: { nick: '클로드', hair: 'side_part', hairColor: '#4a2c1a', skin: '#f2c49b', top: '#d97757', bottom: '#2a2e44' },
    codex: { nick: '코덱스', hair: 'messy', hairColor: '#1c1c22', skin: '#e8b58a', top: '#3fb68b', bottom: '#2e3440' },
    gemini: { nick: '제미나이', hair: 'ponytail', hairColor: '#3a2416', skin: '#f6d0b0', top: '#5b8def', bottom: '#2b2f4a' },
  };
  const ROOM_DEFAULT = { light: 'day', floor: 'wood', wall: '#c9b79c', labels: true, bubbles: true, motion: true, shadows: true };
  let room = { ...ROOM_DEFAULT };
  try { room = { ...ROOM_DEFAULT, ...JSON.parse(localStorage.getItem('pixelRoom') || '{}') }; } catch { }
  const profKey = p => [p.hair, p.hairColor, p.skin, p.top, p.bottom].join(',');
  function loadProfile(id) { let p = {}; try { p = JSON.parse(localStorage.getItem('pixelProfile:' + id) || '{}'); } catch { } const r = { ...DEFAULT_PROFILES[id], ...p }; r.key = profKey(r); return r; }
  function saveProfile(w) { const { key, ...p } = w.profile; try { localStorage.setItem('pixelProfile:' + w.id, JSON.stringify(p)); } catch { } }

  const workers = new Map();
  for (const id of AGENTS) {
    const d = DESKS[id];
    const seat = [d.x + 28, d.y + 2]; // 발 위치(책상 뒤)
    workers.set(id, {
      id, name: NAMES[id], color: COLORS[id], profile: loadProfile(id),
      seat, x: seat[0], y: seat[1], path: [], dest: 'desk', pose: 'seated', walkT: 0, facing: 'front',
      busy: false, present: true, inTeam: true, leave: null, leader: false, task: '', taskTitle: '',
      activity: null, bubble: null, status: '', drones: [], mood: 'idle', idleSince: performance.now(),
      inMeeting: false, visit: null, // 실제 회의 참석 여부, 말을 걸러 간 상대 { target, until }
    });
  }

  // ───────────── 도구·말 → 어느 방에서 무슨 말풍선 (AI-office describeTool을 우리 이벤트에 맞게 옮김) ─────────────
  const cut = (s, n) => { s = String(s || '').replace(/\s+/g, ' ').trim(); return s.length > n ? s.slice(0, n - 1) + '…' : s; };
  const base = p => String(p || '').split(/[\\/]/).pop();
  function describe(e) {
    const t = String(e.text || ''), after = t.replace(/^[^:]*:\s*/, '');
    const d = (room, icon, bubble) => ({ room, icon, bubble: cut(bubble, 34), at: performance.now(), seq: e.seq, task: e.task });
    if (e.kind === 'file' || /^파일 (작성|수정|변경)/.test(t)) return d('desk', '✏️', (base(after) || '파일') + ' 고치는 중');
    if (e.kind === 'cmd' || e.kind === 'cmd-ok' || e.kind === 'cmd-fail' || /^명령 실행/.test(t)) return d('server', '🖥️', e.kind === 'cmd-fail' ? '명령이 실패해서 확인 중' : '명령 실행 중: ' + cut(after, 22));
    if (e.kind === 'web' || /^웹 (검색|읽기)/.test(t) || /^mcp__/.test(t)) return d('research', '🌐', /^mcp__/.test(t) ? cut(t.split('__')[1], 14) + ' 조회 중' : '"' + cut(after, 20) + '" 찾는 중');
    if (/^파일 읽기/.test(t)) return d('library', '📖', (base(after) || '파일') + ' 읽는 중');
    if (/^(내용 검색|파일 찾기)/.test(t)) return d('library', '🔍', '"' + cut(after, 18) + '" 찾는 중');
    // 계획·검토는 혼자 하는 생각이라 자기 자리에서. 회의실은 서버가 실제 회의(state.meeting)를 열었을 때만 간다
    if (e.to) return null; // 누군가에게 한 말은 아래 '말 걸기'에서 처리
    if (['plan', 'assign', 'drone'].includes(e.kind) || /^계획:/.test(t)) return d('desk', '📋', e.kind === 'drone' ? '보조에게 맡기는 중' : '계획 세우는 중');
    if (e.kind === 'review') return d('desk', '🔎', '검토하는 중');
    if (e.kind === 'approval' || e.kind === 'elevation') return d('desk', '🙋', '확인이 필요해요');
    if (e.kind === 'tool') return d('desk', '🔧', cut(t, 30));
    return null;
  }

  // ───────────── 캔버스·DOM 겹침(이름표·말풍선·툴팁) ─────────────
  const canvas = document.createElement('canvas');
  canvas.style.imageRendering = 'pixelated';
  host.prepend(canvas);
  const ctx = canvas.getContext('2d');
  const layer = document.createElement('div');
  layer.style.cssText = 'position:absolute;inset:0;pointer-events:none;overflow:hidden;z-index:1;font:12px "Malgun Gothic",sans-serif';
  host.append(layer);
  const tip = document.createElement('div');
  tip.style.cssText = 'position:absolute;z-index:3;display:none;pointer-events:none;background:rgba(20,22,30,.94);color:#eef;border:1px solid #556;border-radius:8px;padding:7px 10px;font:12px/1.5 "Malgun Gothic",sans-serif;max-width:280px;white-space:pre-wrap;box-shadow:0 4px 14px rgba(0,0,0,.35)';
  host.append(tip);
  const style = document.createElement('style');
  style.textContent = `
    .px-label{position:absolute;transform:translate(-50%,0);font-weight:800;font-size:11px;color:#fff;padding:1px 7px;border-radius:99px;white-space:nowrap;text-shadow:0 1px 0 rgba(0,0,0,.4)}
    .px-label .lead{margin-right:3px}
    .px-bub{position:absolute;transform:translate(-50%,-100%);background:#fffdf6;color:#222;border:2px solid #222;border-radius:6px;padding:3px 8px;font-size:11.5px;line-height:1.4;max-width:190px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;box-shadow:2px 2px 0 rgba(0,0,0,.25)}
    .px-bub::after{content:'';position:absolute;left:50%;bottom:-7px;transform:translateX(-50%);border:5px solid transparent;border-top-color:#222}
    .px-bub.concern{background:#fff3cf;border-color:#a7741a}.px-bub.concern::after{border-top-color:#a7741a}
    .px-bub.ask{background:#ffe1dc;border-color:#c0392b;font-weight:700}
    .px-room{position:absolute;font-weight:800;font-size:11px;color:rgba(40,30,20,.62);letter-spacing:.02em;white-space:nowrap}
    .px-sign{position:absolute;transform:translate(-50%,0);background:#2b2b2b;color:#ffe9a8;font-size:11px;font-weight:700;padding:2px 7px;border-radius:4px;white-space:nowrap}`;
  document.head.append(style);
  const roomLabels = {};
  for (const k in ROOMS) { const r = ROOMS[k]; const el = document.createElement('div'); el.className = 'px-room'; el.textContent = (r.icon ? r.icon + ' ' : '') + r.name; layer.append(el); roomLabels[k] = el; }
  for (const w of workers.values()) {
    w.labelEl = document.createElement('div'); w.labelEl.className = 'px-label'; layer.append(w.labelEl);
    w.bubEl = document.createElement('div'); w.bubEl.className = 'px-bub'; w.bubEl.style.display = 'none'; layer.append(w.bubEl);
    w.signEl = document.createElement('div'); w.signEl.className = 'px-sign'; w.signEl.style.display = 'none'; layer.append(w.signEl);
  }

  // 카메라: 기본은 사무실 전체가 들어오게, 휠로 확대, 드래그로 이동, 1인칭(따라가기)
  const cam = { zoom: 1, cx: W / 2, cy: H / 2, follow: null };
  let scale = 2, offX = 0, offY = 0, dpr = 1;
  function resize() {
    dpr = window.devicePixelRatio || 1;
    const r = host.getBoundingClientRect();
    canvas.width = Math.max(1, Math.round(r.width * dpr)); canvas.height = Math.max(1, Math.round(r.height * dpr));
    canvas.style.width = r.width + 'px'; canvas.style.height = r.height + 'px';
  }
  window.addEventListener('resize', resize); new ResizeObserver(resize).observe(host); resize();
  function camera() {
    const cw = canvas.width, ch = canvas.height;
    const fit = Math.min(cw / W, ch / H);
    scale = fit * cam.zoom;
    if (cam.follow) { const w = workers.get(cam.follow); if (w) { cam.cx += (w.x - cam.cx) * 0.12; cam.cy += (w.y - 20 - cam.cy) * 0.12; } }
    offX = Math.round(cw / 2 - cam.cx * scale); offY = Math.round(ch / 2 - cam.cy * scale);
    if (cam.zoom <= 1.001) { offX = Math.round((cw - W * scale) / 2); offY = Math.round((ch - H * scale) / 2); }
  }
  const toScreen = (x, y) => [(offX + x * scale) / dpr, (offY + y * scale) / dpr];
  const toWorld = (sx, sy) => [((sx * dpr) - offX) / scale, ((sy * dpr) - offY) / scale];
  let drag = null;
  canvas.addEventListener('wheel', e => { e.preventDefault(); cam.zoom = Math.max(1, Math.min(4, cam.zoom * (e.deltaY < 0 ? 1.15 : 1 / 1.15))); if (cam.zoom <= 1.001) { cam.cx = W / 2; cam.cy = H / 2; cam.follow = null; } }, { passive: false });
  canvas.addEventListener('mousedown', e => { drag = { x: e.clientX, y: e.clientY, cx: cam.cx, cy: cam.cy, moved: false }; });
  window.addEventListener('mouseup', () => { setTimeout(() => { drag = null; }, 0); });
  canvas.addEventListener('mousemove', e => {
    const r = canvas.getBoundingClientRect(), mx = e.clientX - r.left, my = e.clientY - r.top;
    if (drag && (e.buttons & 1)) {
      const dx = e.clientX - drag.x, dy = e.clientY - drag.y; if (Math.abs(dx) + Math.abs(dy) > 3) drag.moved = true;
      if (drag.moved && cam.zoom > 1) { cam.follow = null; cam.cx = drag.cx - dx * dpr / scale; cam.cy = drag.cy - dy * dpr / scale; }
    }
    const w = hit(mx, my);
    canvas.style.cursor = w ? 'pointer' : (cam.zoom > 1 ? 'grab' : 'default');
    if (w) { tip.style.display = 'block'; tip.textContent = tipText(w); tip.style.left = Math.min(mx + 14, r.width - 290) + 'px'; tip.style.top = Math.max(4, my - 10) + 'px'; }
    else tip.style.display = 'none';
  });
  canvas.addEventListener('mouseleave', () => { tip.style.display = 'none'; });
  canvas.addEventListener('click', e => { if (drag && drag.moved) return; const r = canvas.getBoundingClientRect(); const w = hit(e.clientX - r.left, e.clientY - r.top); if (w && typeof window.openOfficeCard === 'function') window.openOfficeCard(w.id); });
  function hit(mx, my) {
    const [wx, wy] = toWorld(mx, my);
    let best = null;
    for (const w of workers.values()) { if (!w.visible) continue; if (wx > w.x - 16 && wx < w.x + 16 && wy > w.y - 60 && wy < w.y + 2) best = w; }
    return best;
  }
  function tipText(w) {
    const r = ROOMS[w.dest === 'mydesk' ? 'desk' : w.dest] || ROOMS.desk;
    const lines = [(w.leader ? '👑 ' : '') + w.profile.nick + ' · ' + (w.status || '')];
    const visiting = w.dest.startsWith('visit:') && workers.get(w.dest.slice(6));
    lines.push('📍 ' + (w.leave && GONE.has(w.leave.kind) ? '사무실 밖' : visiting ? visiting.profile.nick + '에게 말하러 감' : w.dest === 'meeting' && w.inMeeting ? '회의실 (회의 중)' : r.name));
    if (w.activity) lines.push((w.activity.icon || '·') + ' ' + w.activity.bubble + (w.activity.task ? '  [' + w.activity.task + ']' : ''));
    if (w.taskTitle) lines.push('📌 ' + (w.task ? w.task + ' ' : '') + w.taskTitle);
    if (w.drones.length) lines.push('🛸 보조 ' + w.drones.length + '명: ' + cut(w.drones[w.drones.length - 1], 40));
    lines.push('누르면 신분증이 나와요');
    return lines.join('\n');
  }

  // ───────────── 이동·자세 ─────────────
  const GONE = new Set(['vacation', 'halfday', 'early']);
  const LEAVE_TITLE = { vacation: '🌴 휴가 중', halfday: '반차', early: '조기 퇴근', rest: '☕ 쉬는 중' };
  let loungeAll = false;
  function spotFor(w, dest) {
    if (dest === 'desk' || dest === 'mydesk') return w.seat;
    if (dest.startsWith('visit:')) {
      // 말을 걸러 간 상대 옆 (상대가 책상이면 책상 옆, 다른 방이면 그 자리 옆)
      const o = workers.get(dest.slice(6)); if (!o) return w.seat;
      const side = AGENTS.indexOf(w.id) < AGENTS.indexOf(o.id) ? -20 : 20;
      return nearestWalkable(...cellOf(o.x + side, o.y + 6)).map(c => c * CELL + 4);
    }
    const list = SPOTS[dest] || SPOTS.lounge, i = AGENTS.indexOf(w.id) % list.length;
    return list[i];
  }
  function goTo(w, dest) {
    if (w.dest === dest && (w.path.length || (Math.abs(w.x - spotFor(w, dest)[0]) < 2 && Math.abs(w.y - spotFor(w, dest)[1]) < 2))) return;
    w.dest = dest;
    const [tx, ty] = spotFor(w, dest);
    if (!room.motion) { w.x = tx; w.y = ty; w.path = []; return; }
    const [sx, sy] = nearestWalkable(...cellOf(w.x, w.y)), [gx, gy] = nearestWalkable(...cellOf(tx, ty));
    const p = findPath(sx, sy, gx, gy);
    w.path = (p || []).map(([x, y]) => [x * CELL + 4, y * CELL + 4]);
    w.path.push([tx, ty]);
  }
  function decide(w) {
    if (w.leave && GONE.has(w.leave.kind)) {
      goTo(w, 'exit');
      w.visible = w.present && w.path.length > 0;
      return;
    }
    w.visible = w.present;
    const now = performance.now();
    if (w.leave && w.leave.kind === 'rest') return goTo(w, 'lounge');
    if (loungeAll) return goTo(w, AGENTS.indexOf(w.id) === 2 ? 'coffee' : 'lounge');
    // 실제 회의(서버가 연 회의에 참석) → 회의실
    if (w.inMeeting) return goTo(w, 'meeting');
    // 방금 누군가에게 말을 걸었으면(지적 전달·결과 넘김·답변) 그 사람에게 걸어가서 말한다
    if (w.visit && now < w.visit.until) { const o = workers.get(w.visit.target); if (o && o.visible) return goTo(w, 'visit:' + o.id); }
    const act = w.activity && now - w.activity.at < 25000 ? w.activity : null;
    if (act && w.busy) return goTo(w, act.room === 'desk' ? 'desk' : act.room);
    if (w.busy) return goTo(w, 'desk');
    // 쉬는 중: 오래 쉬면 휴게실에 다녀온다
    if (now - w.idleSince > 45000 && !w.inTeamRun) return goTo(w, (Math.floor(now / 90000) + AGENTS.indexOf(w.id)) % 2 ? 'lounge' : 'coffee');
    goTo(w, 'desk');
  }
  function step(w, dt) {
    if (!w.path.length) { w.walkT = 0; return; }
    let remaining = 46 * dt;
    while (w.path.length && remaining > 0) {
      const [tx, ty] = w.path[0], dx = tx - w.x, dy = ty - w.y, dist = Math.hypot(dx, dy);
      if (dist > 0) w.facing = Math.abs(dy) > Math.abs(dx) ? (dy < 0 ? 'back' : 'front') : 'front';
      if (dist > remaining) {
        w.x += dx / dist * remaining; w.y += dy / dist * remaining;
        break;
      }
      w.x = tx; w.y = ty; w.path.shift(); remaining -= dist;
    }
    w.walkT += dt;
  }
  function poseOf(w, t) {
    const atDesk = !w.path.length && Math.abs(w.x - w.seat[0]) < 2 && Math.abs(w.y - w.seat[1]) < 2;
    if (w.path.length) {
      const f = Math.floor(w.walkT / 0.09) % 8;
      if (w.facing === 'back') return ['walking_back_' + f, 'back'];
      return [(w.dest === 'coffee' || w.dest === 'lounge') && w.carry ? 'walking_coffee_' + f : 'walking_' + f, 'front'];
    }
    if (atDesk) return w.busy ? ['typing_' + (Math.floor(t / 0.13) % 2), 'front'] : ['seated', 'front'];
    if (w.dest === 'lounge' || w.dest === 'meeting') return ['seated', 'front'];
    if (w.dest.startsWith('visit:')) return ['standing', 'front'];
    if (w.dest === 'coffee') return ['holding_coffee', 'front'];
    return ['standing', 'front'];
  }

  // ───────────── 그리기 ─────────────
  const FLOORS = {
    wood: ['#b98a5a', '#ad7f50'], wood2: ['#c49a6c', '#b88e60'], tile: ['#9aa3ad', '#8e97a1'],
    carpetB: ['#5a6f93', '#566a8d'], carpetG: ['#5f8a6a', '#5a8465'], carpetR: ['#8c5a5a', '#855656'], carpet: ['#6b7f86', '#667a81'],
  };
  const LIGHT = { day: null, evening: 'rgba(255,140,60,.13)', night: 'rgba(10,16,48,.42)' };
  let themeTint = null;
  function drawFloor(g) {
    for (const k in ROOMS) {
      const r = ROOMS[k], pal = FLOORS[k === 'desk' && room.floor === 'carpet' ? 'carpet' : r.floor] || FLOORS.wood;
      for (let y = r.y; y < r.y + r.h; y += 8) for (let x = r.x; x < r.x + r.w; x += 16) {
        g.fillStyle = pal[((x / 16 + y / 8) | 0) % 2]; g.fillRect(x, y, 16, 8);
        g.fillStyle = 'rgba(0,0,0,.06)'; g.fillRect(x, y + 7, 16, 1);
      }
    }
    // 위쪽 벽
    g.fillStyle = room.wall; g.fillRect(0, 0, W, WALL_H);
    g.fillStyle = 'rgba(0,0,0,.18)'; g.fillRect(0, WALL_H - 3, W, 3);
    g.fillStyle = 'rgba(255,255,255,.12)'; g.fillRect(0, 0, W, 2);
    // 방 사이 벽 (문 자리는 비움)
    const wallLine = (x0, y0, x1, y1) => { g.fillStyle = '#5b4a3a'; g.fillRect(x0, y0, Math.max(3, x1 - x0), Math.max(3, y1 - y0)); };
    const doorAt = (cx, cy) => DOORS.some(([x, y]) => x === cx && y === cy);
    for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) {
      const v = (x === 33 || x === 49) && y * CELL < 196 && y * CELL >= WALL_H - 2, hz = (y === 13 && x * CELL >= 264) || y === 24;
      if ((v || hz) && !doorAt(x, y)) wallLine(x * CELL + (v ? 2 : 0), y * CELL + (hz ? 3 : 0), x * CELL + (v ? 5 : 8), y * CELL + (hz ? 6 : 8));
    }
    const [exitX] = SPOTS.exit[0];
    g.fillStyle = '#3d3128'; g.fillRect(0, 0, 2, H); g.fillRect(W - 2, 0, 2, H);
    g.fillRect(0, H - 2, exitX - 10, 2);
    g.fillRect(exitX + 10, H - 2, W - exitX - 10, 2);
    g.fillStyle = '#8b6f50'; g.fillRect(exitX - 10, H - 3, 20, 3);
  }
  function drawShadow(g, x, y, w) { if (!room.shadows) return; g.fillStyle = 'rgba(0,0,0,.18)'; g.beginPath(); g.ellipse(x, y, w, 3, 0, 0, Math.PI * 2); g.fill(); }
  let last = performance.now(), clock = 0;
  function frame(now) {
    // 창이 뒤로 가서 프레임이 드물게 와도 실제 걸린 시간만큼 움직인다 (너무 오래 멈췄으면 0.5초까지만)
    const dt = Math.min(0.5, (now - last) / 1000); last = now; clock += dt;
    for (const w of workers.values()) { decide(w); step(w, dt); }
    camera();
    const g = ctx; g.setTransform(1, 0, 0, 1, 0, 0); g.imageSmoothingEnabled = false;
    g.fillStyle = '#1a1c22'; g.fillRect(0, 0, canvas.width, canvas.height);
    g.setTransform(scale, 0, 0, scale, offX, offY);
    drawFloor(g);
    // 벽에 붙은 것 → 나머지는 발 위치(y) 순서로
    const items = [];
    for (const f of FURN) items.push({ z: f.wall ? -1 : f.y + f.h - (f.sprite.startsWith('desk_chair') ? 30 : 0), draw: () => { const c = spriteCanvas(f.sprite, 0, null, f.flip); if (c) g.drawImage(c, f.x, f.y); } });
    for (const w of workers.values()) {
      if (!w.visible) continue;
      const [body, view] = poseOf(w, clock);
      const atDesk = !w.path.length && Math.abs(w.x - w.seat[0]) < 2 && Math.abs(w.y - w.seat[1]) < 2;
      items.push({ z: atDesk ? w.y + 4 : w.y, draw: () => {
        const c = charCanvas(body, 0, w.profile, view); if (!c) return;
        drawShadow(g, w.x, w.y, 10);
        g.drawImage(c, Math.round(w.x - c.width / 2), Math.round(w.y - c.height + 2));
        // 보조 에이전트: 머리 위 작은 아이콘
        w.drones.forEach((_, i) => { const ic = spriteCanvas('icon_child', 0); if (ic) g.drawImage(ic, Math.round(w.x - 4 + (i - (w.drones.length - 1) / 2) * 10), Math.round(w.y - c.height - 6 + Math.sin(clock * 4 + i) * 2)); });
      } });
    }
    items.sort((a, b) => a.z - b.z).forEach(i => i.draw());
    // 인계: 종이 한 장이 날아간다
    for (let i = flights.length - 1; i >= 0; i--) {
      const fl = flights[i], t = (now - fl.start) / 900; if (t >= 1) { flights.splice(i, 1); continue; }
      const x = fl.a[0] + (fl.b[0] - fl.a[0]) * t, y = fl.a[1] + (fl.b[1] - fl.a[1]) * t - Math.sin(t * Math.PI) * 30;
      g.fillStyle = '#fffbe8'; g.fillRect(Math.round(x) - 3, Math.round(y) - 4, 7, 8); g.fillStyle = '#8a8070'; g.fillRect(Math.round(x) - 2, Math.round(y) - 2, 5, 1); g.fillRect(Math.round(x) - 2, Math.round(y), 4, 1);
    }
    const tint = LIGHT[room.light] || themeTint;
    if (tint) { g.fillStyle = tint; g.fillRect(0, 0, W, H); }
    g.setTransform(1, 0, 0, 1, 0, 0);
    overlay();
    requestAnimationFrame(frame);
  }
  const flights = [];
  function overlay() {
    for (const k in roomLabels) { const r = ROOMS[k], el = roomLabels[k]; const [x, y] = toScreen(r.x + 6, r.y + (k === 'desk' || k === 'library' || k === 'server' ? WALL_H + 2 : 4)); el.style.left = x + 'px'; el.style.top = y + 'px'; el.style.display = room.labels ? '' : 'none'; }
    for (const w of workers.values()) {
      const [sx, sy] = toScreen(w.x, w.y);
      const head = toScreen(w.x, w.y - 56)[1];
      const show = w.visible;
      // 이름표는 머리 위, 말풍선은 그 위
      w.labelEl.style.display = show && room.labels ? '' : 'none';
      w.labelEl.style.left = sx + 'px'; w.labelEl.style.top = (head - 18) + 'px'; w.labelEl.style.background = w.color;
      const top = head - (room.labels ? 20 : 2);
      w.labelEl.innerHTML = '';
      if (w.leader) { const s = document.createElement('span'); s.className = 'lead'; s.textContent = '👑'; w.labelEl.append(s); }
      w.labelEl.append(document.createTextNode(w.profile.nick));
      const b = w.bubble && performance.now() < w.bubble.until ? w.bubble : null;
      w.bubEl.style.display = show && b && room.bubbles ? '' : 'none';
      if (b) { w.bubEl.textContent = b.text; w.bubEl.className = 'px-bub' + (b.kind ? ' ' + b.kind : ''); w.bubEl.style.left = sx + 'px'; w.bubEl.style.top = (top - 4) + 'px'; }
      // 사무실 밖이면 책상 위 안내판
      const away = w.leave && GONE.has(w.leave.kind);
      w.signEl.style.display = away ? '' : 'none';
      if (away) { const [dx, dy] = toScreen(w.seat[0], w.seat[1] - 22); w.signEl.style.left = dx + 'px'; w.signEl.style.top = dy + 'px'; w.signEl.textContent = LEAVE_TITLE[w.leave.kind] + (w.leave.until ? ' · ' + untilText(w.leave.until) : ''); }
    }
  }
  const pad2 = n => String(n).padStart(2, '0');
  function untilText(ms) { const d = new Date(ms), now = new Date(); return (d.toDateString() === now.toDateString() ? '' : (d.getMonth() + 1) + '/' + d.getDate() + ' ') + pad2(d.getHours()) + ':' + pad2(d.getMinutes()) + '까지'; }
  function say(w, text, ms, kind) { if (!text) return; w.bubble = { text: cut(text, 60), until: performance.now() + ms, kind }; }
  requestAnimationFrame(frame);

  // ───────────── 화면에서 받는 상태 ─────────────
  // 말의 종류(서버 이벤트 act) → 말풍선 아이콘. 걸어가서 말하는 종류는 WALK_ACTS
  const TALK_ICON = { gather: '📣', dismiss: '👋', present: '🗺', assign: '📌', agree: '👍', question: '❓', concern: '⚠', answer: '💬',
    handoff: '📨', issue: '📝', pass: '👌', accept: '🙆', fixed: '✅', rebut: '🙋', ruling: '⚖' };
  const WALK_ACTS = new Set(['handoff', 'issue', 'pass', 'accept', 'fixed', 'rebut', 'ruling', 'assign']);
  let lastSeq = 0, lastRun = null;
  window.updateOfficeScene = (agentState = {}, events = [], state = null, extra = {}) => {
    const now = performance.now();
    if (state && state.runId !== lastRun) { lastRun = state.runId; lastSeq = 0; }
    for (const w of workers.values()) {
      const s = agentState[w.id] || {};
      w.present = extra.ready ? extra.ready[w.id] !== false : true;
      w.inTeamRun = !!(state && state.runId && ['planning', 'working', 'review', 'summary'].includes(state.phase));
      const was = w.busy; w.busy = !!s.busy; if (was && !w.busy) w.idleSince = now; if (w.busy) w.idleSince = now;
      w.task = s.task || ''; w.taskTitle = s.taskTitle || '';
      w.drones = Array.isArray(s.drones) ? s.drones : [];
      w.leave = s.leave && ['vacation', 'halfday', 'early', 'rest'].includes(s.leave.kind) ? s.leave : null;
      w.leader = !!(state && state.leader === w.id && state.runId);
      w.inMeeting = !!(s.inMeeting || (state && state.meeting && (state.meeting.attendees || []).includes(w.id)));
      if (w.visit && now > w.visit.until) w.visit = null;
      if (s.concern && s.concern !== w.lastConcern) { w.lastConcern = s.concern; say(w, '⚠ ' + s.concern.replace(/^우려\s*:\s*/, ''), 12000, 'concern'); }
      w.status = w.leave ? LEAVE_TITLE[w.leave.kind] : w.busy ? '일하는 중' : '기다리는 중';
    }
    // 새로 온 일만 보고 '어디서 무엇을' 정한다
    for (const e of events) {
      if (!e || e.seq <= lastSeq) continue;
      lastSeq = e.seq;
      const w = workers.get(e.agent); if (!w) {
        if (e.kind === 'handoff') { const m = String(e.text).match(/^(\S+)\s*→\s*(\S+)/); const a = m && [...workers.values()].find(x => x.name === m[1]), b = m && [...workers.values()].find(x => x.name === m[2]); if (a && b && Date.now() - e.ts < 8000) flights.push({ a: [a.x, a.y - 30], b: [b.x, b.y - 30], start: performance.now() }); }
        continue;
      }
      const fresh = Date.now() - e.ts < 15000;
      // 누군가에게 한 말: 상대에게 걸어가서(회의 중이면 그 자리에서) 말풍선으로 보여 준다
      if (e.to && fresh) {
        const o = e.to !== 'all' ? workers.get(e.to) : null;
        const icon = TALK_ICON[e.act] || '💬';
        const line = String(e.text || '').split('\n')[0].replace(/^\S+\s*→\s*\S+\s*·\s*/, '');
        say(w, icon + ' ' + (o ? '→ ' + o.profile.nick + ': ' : '') + line, e.act === 'gather' || e.act === 'dismiss' ? 6000 : 9000, '');
        if (o && !(w.inMeeting && o.inMeeting) && WALK_ACTS.has(e.act)) w.visit = { target: o.id, until: now + 12000 };
        if (o && e.act === 'handoff') flights.push({ a: [w.x, w.y - 30], b: [o.x, o.y - 30], start: performance.now() });
        continue;
      }
      const act = describe(e);
      if (act) { w.activity = act; say(w, act.icon + ' ' + act.bubble, act.icon === '🙋' ? 60000 : 9000, act.icon === '🙋' ? 'ask' : ''); }
      else if ((e.kind === 'say' || e.kind === 'start' || e.kind === 'done') && Date.now() - e.ts < 15000) say(w, String(e.text).split('\n')[0], 8000, '');
    }
    if (state && state.phase === 'needs_input') { const w = workers.get(state.leader); if (w) say(w, '🙋 여쭤볼 게 있어요', 3000, 'ask'); }
  };

  // ───────────── 화면이 쓰는 기능 (예전 3D 사무실과 같은 이름) ─────────────
  function portrait(id) {
    const w = workers.get(id); if (!w) return '';
    const c = charCanvas('seated', 0, w.profile, 'front'); if (!c) return '';
    const p = document.createElement('canvas'); p.width = 64; p.height = 64;
    const g = p.getContext('2d'); g.imageSmoothingEnabled = false; g.fillStyle = w.color; g.fillRect(0, 0, 64, 64);
    g.drawImage(c, 4, 2, 26, 26, 0, 0, 64, 64);
    return p.toDataURL();
  }
  window.officeAPI = {
    agents: AGENTS, pixel: true,
    getProfile: id => { const { key, ...p } = workers.get(id).profile; return p; },
    defaults: id => ({ ...DEFAULT_PROFILES[id] }),
    hairStyles: () => Object.keys(PACK.hair),
    setProfile(id, patch) { const w = workers.get(id); Object.assign(w.profile, patch); w.profile.key = profKey(w.profile); saveProfile(w); },
    resetProfile(id) { const w = workers.get(id); w.profile = { ...DEFAULT_PROFILES[id] }; w.profile.key = profKey(w.profile); saveProfile(w); },
    async uploadModel() { throw new Error('픽셀 사무실에서는 3D 모델을 쓰지 않아요. 머리 모양과 색으로 꾸며 주세요.'); },
    clips: () => [], hasModel: () => false, async clearModel() { },
    room: () => ({ ...room }),
    setRoom(patch) { Object.assign(room, patch); try { localStorage.setItem('pixelRoom', JSON.stringify(room)); } catch { } },
    portrait,
    select(id) { cam.follow = null; },
    view(v) { cam.follow = null; if (v === 'first' && cam.lastFollow) { cam.follow = cam.lastFollow; cam.zoom = 2.6; return; } cam.zoom = 1; cam.cx = W / 2; cam.cy = H / 2; },
    firstPerson(id) { cam.follow = id; cam.lastFollow = id; cam.zoom = 2.6; },
    lounge() { loungeAll = !loungeAll; return loungeAll; },
    restRoom() { cam.follow = null; cam.zoom = 2; cam.cx = 360; cam.cy = 260; },
    xray() { return false; },
    setTheme(name) { themeTint = ['dark', 'navy', 'forest'].includes(name) ? 'rgba(10,16,48,.18)' : null; },
    isLounge: () => loungeAll,
    // 점검용: 팀원 위치·목적지·하는 일
    ...(typeof OFFICE_DEV !== 'undefined' && OFFICE_DEV ? {
      debug: () => [...workers.values()].map(w => ({ id: w.id, x: Math.round(w.x), y: Math.round(w.y), dest: w.dest, path: w.path.length, busy: w.busy, act: w.activity && w.activity.room, visible: w.visible })),
    } : {}),
  };
})();
