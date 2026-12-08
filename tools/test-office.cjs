const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const esbuild = require('esbuild');

const root = path.join(__dirname, '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const ui = read('src/ui.html');
const office = read('src/office.js');

assert.match(ui, /max-width: 1150px[^\n]+grid-auto-rows: max-content[^\n]+overflow: visible/);
assert.match(ui, /class="scene-bar">[\s\S]*?btnCustom[\s\S]*?<\/div>\s*<div id="officeScene">/);
assert.match(ui, /r\.pickFolder[\s\S]{0,160}await \$\('pick'\)\.onclick/);
assert.match(ui, /soloReviewEffort: \$\('soloReviewEffort'\)\.value/);
for (const [, script] of ui.matchAll(/<script>([\s\S]*?)<\/script>/g)) new vm.Script(script);

const exit = vm.runInNewContext(
  'const GONE = new Set(["vacation"]); const goTo = (worker, dest) => { worker.dest = dest; };' +
  office.slice(office.indexOf('  function decide('), office.indexOf('  function poseOf(')) +
  '({decide, step})'
);
const worker = { present: true, leave: { kind: 'vacation' }, x: 120, y: 316, path: [[122, 316], [124, 316]], walkT: 0 };
exit.decide(worker);
assert.equal(worker.dest, 'exit');
assert.equal(worker.visible, true);
exit.step(worker, 1);
exit.decide(worker);
assert.equal(worker.x, 124);
assert.equal(worker.visible, false);

for (const dev of [false, true]) {
  const out = esbuild.buildSync({
    entryPoints: [path.join(root, 'src', 'office.js')],
    bundle: true, minify: true, write: false, define: { OFFICE_DEV: String(dev) }
  }).outputFiles[0].text;
  assert.equal(/\bdebug:/.test(out), dev);
}
const manifest = JSON.parse(read('package.json'));
const lock = JSON.parse(read('package-lock.json'));
assert.equal(manifest.dependencies?.three, undefined);
assert.equal(lock.packages['node_modules/three'], undefined);
for (const doc of ['docs/README.txt', 'docs/CONTRACT.md']) {
  const body = read(doc);
  for (const term of ['픽셀 사무실', '교차 검토', '추가 지시', '프리셋']) assert.ok(body.includes(term), doc + ' ' + term);
  assert.doesNotMatch(body, /3D 사무실/);
}
console.log('폭 1150px 미만, 머리말 버튼, 출입구 이동, 개발 전용 debug, 의존성 및 문서');
