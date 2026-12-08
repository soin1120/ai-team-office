// Local browser smoke fixture. It serves the real UI with deterministic responses and no AI calls.
const http = require('node:http');
const path = require('node:path');
const fs = require('node:fs');
const esbuild = require('esbuild');

const root = path.join(__dirname, '..');
const port = Number(process.argv[2] || '47831');
const ids = ['claude', 'codex', 'gemini'];
let phase = 'idle';
let sendCount = 0;
const leaves = {};
const started = Date.now();
const runId = '20261204-120000-001';
const bundle = esbuild.buildSync({
  entryPoints: [path.join(root, 'src/office.js')],
  bundle: true, write: false, define: { OFFICE_DEV: 'true' }
}).outputFiles[0].text;
const probe = `<output id="officeSmokeProbe" aria-label="휴가 이동 테스트"></output><script>
setInterval(() => {
  const worker = window.officeAPI?.debug?.().find(w => w.id === 'claude');
  if (!worker) return;
  const out = document.getElementById('officeSmokeProbe');
  if (worker.dest === 'exit' && worker.visible && worker.path) out.dataset.walked = 'true';
  out.textContent = worker.dest + ':' + (worker.visible ? 'visible' : 'hidden');
  out.dataset.position = worker.x + ',' + worker.y + ',' + worker.path;
}, 50);
</script>`;

http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://127.0.0.1');
  const send = value => { res.setHeader('Content-Type', 'application/json; charset=utf-8'); res.end(JSON.stringify(value)); };
  if (url.pathname === '/') {
    res.setHeader('Content-Type', 'text/html; charset=utf-8');
    return res.end(fs.readFileSync(path.join(root, 'src/ui.html'), 'utf8').replace('</body>', probe + '</body>'));
  }
  if (url.pathname === '/office.js') { res.setHeader('Content-Type', 'text/javascript; charset=utf-8'); return res.end(bundle); }
  if (url.pathname === '/api/run') {
    if (++sendCount === 1) return send({ error: '다른 작업 폴더를 골라 주세요.', pickFolder: true });
    phase = 'review_waiting'; return send({ error: null });
  }
  if (url.pathname === '/api/pickfolder') return send({ path: null });
  if (url.pathname === '/api/help') { phase = 'done'; return send({ error: null }); }
  if (url.pathname === '/api/leave' && req.method === 'POST') {
    let body = ''; for await (const chunk of req) body += chunk;
    const data = JSON.parse(body);
    leaves[data.agent] = { kind: data.kind, until: Date.now() + 3600000, reason: 'fixture' };
    return send({ error: null });
  }
  if (url.pathname === '/api/leave') return send(leaves);
  if (url.pathname === '/api/agents') return send({ defaultDir: 'D:\\fixture', agents: ids.map(id => ({ id, ready: true, installed: true, loggedIn: true, models: [], efforts: [] })) });
  if (url.pathname === '/api/mcp') return send({ ready: true, python: true, report: 'fixture' });
  if (url.pathname === '/api/version') return send({ version: '0.0.11', changelog: '' });
  if (url.pathname === '/api/state') return send({
    phase, now: Date.now(), runId: phase === 'idle' ? null : runId, sessionId: phase === 'idle' ? null : runId,
    startTs: phase === 'idle' ? 0 : started, endTs: phase === 'done' ? Date.now() : 0, request: '화면 검증',
    leader: 'claude', tasks: [], events: [], issues: [], members: ids,
    agentState: Object.fromEntries(ids.map(id => [id, { busy: false, leave: leaves[id] || null }])),
    helpRequests: phase === 'review_waiting' ? [{ id: 'fixture-review', taskId: '검토', category: 'review', question: '작업 완료 · 검토 대기', detail: '파일 열기 확인 필요' }] : [],
    timings: phase === 'idle' ? [] : [{ stage: '재검토 호출', reason: '확인하지 못한 항목', ms: 1200, call: true }],
    fileChanges: phase === 'idle' ? [] : [{ path: 'D:\\fixture\\output.txt', source: '파일 변경 감지' }], trackingIncomplete: phase !== 'idle'
  });
  return send(['/api/projects', '/api/presets', '/api/runs', '/api/sessions'].includes(url.pathname) ? [] : {});
}).listen(port, '127.0.0.1', () => console.log('Office smoke fixture: http://127.0.0.1:' + port + '/'));
