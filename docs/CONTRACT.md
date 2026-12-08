# AI 팀 사무실 — 화면·서버·픽셀 사무실 연동

- 서버는 `src/*.cs`, 화면은 `src/ui.html`, 픽셀 사무실은 `src/office.js`에 있다.
- 프로젝트 루트에서 `powershell -File build.ps1 -OutputPath <임시경로>\check.exe`로 빌드한다.
(실행 중인 ..\AI팀사무실.exe를 덮어쓰지 않게 -OutputPath로 임시 경로를 줄 것. office.js는 esbuild로 묶여 exe에 들어간다.)

## 1. GET /api/state?since=N (기존 + 추가)
```
phase: idle|planning|approval|working|review|review_waiting|needs_input|summary|elevation|done|stopped|failed
helpRequests[]: 대기 질문. category가 "review"면 답변 후 해당 검토를 이어서 한다.
timings[]: { stage, reason, ms, call }  // 단계 경과시간과 개별 AI 호출, 병렬 호출 시간은 합산해 전체 경과시간과 별도로 표시한다.
fileChanges[]: { path, source }        // 화면에는 최대 200개. fileChangeCount는 전체 목록 크기다.
trackingIncomplete: 감시·초기 조사 한계로 누락 가능성이 있음을 표시한다.
leader: 현재 팀장 id (작업 중 바뀔 수 있음 — 팀장 교대 시 이벤트 kind "leader")
elevation: null | { taskId, agent, what, detail }   // phase=="elevation"일 때 관리자 권한 요청 모달을 띄운다
mcp: { ready: bool, missing: ["hwp", ...], report: "문장" }
agentState[id]: {
  busy, task, taskTitle, current, thought, concern, done, total, role,
  leave: null | { kind: "vacation"|"halfday"|"early"|"rest", reason: "사람 말투 사유", until: ms|0, auto: bool },
  fatigue: 0~100,          // 이번 작업에서 많이 일할수록 올라감. 80 이상 + 대기 중이면 수면실에서 잔다(rest)
  quotaOut: bool,          // 사용량 바닥
  mood: "busy"|"idle"|"away"
}
events[]: { seq, ts, agent, kind, text, detail?, task?, to?, act? }
  to: 말을 건 상대 팀원 id 또는 "all"(회의 전체). 자기 자신에게는 붙지 않는다
  act: 말 — gather·dismiss·present·assign·agree·question·concern·answer·handoff·issue·pass·accept·fixed·rebut·ruling
       도구 — read·edit·run·web·tool·plan (CLI 출력의 실제 도구 호출에서만)
  kind 추가: "meeting"(회의 소집·해산)
meeting: null | { topic, attendees[], speaker?, to?, seq? }   // 서버가 실제 회의를 연 동안만. 픽셀 사무실은 이때만 회의실로 간다
agentState[id] 추가: activity(최근 25초 실제 도구 행동), talkTo(최근 12초 말 건 상대), inMeeting
boardSig: 업무판 서명. GET /api/state?since=N&board=<boardSig>가 같으면 tasks·issues·planSummary·contract·finalSummary·finalReport·finalBrief·fileChanges·timings·helpRequests·violations를 빼고 보낸다(화면은 이전 값을 이어 씀)
  kind 추가: "leader"(팀장 교대), "leave"(휴가·복귀), "elevation"(관리자 권한 요청/결과)
tasks[]: 기존 + effort, effortWhy, prevOwner, denials[], attempts
```

## 2. GET /api/usage (형식 통일)
```
{
  claude: { windows: [ { label: "5시간", used: 0~100, resetsAt: ms }, { label: "주간", used, resetsAt } ], plan, seen: ms },
  codex:  { windows: [...같은 형식...], plan, seen },
  gemini: { windows: [ { label: "Gemini 주간", used, resetsAt }, { label: "Claude·GPT 주간", used, resetsAt } ], seen },
  tokens: { claude: { in, out }, codex: {...}, gemini: {...} }   // 이번 작업
}
```
값을 못 얻은 창은 생략한다. used는 '사용한 %'(남은 % = 100-used).

## 3. 휴가·반차·조기퇴근·휴식
- GET /api/leave → `{ claude: leave|null, codex: ..., gemini: ... }` (leave 형식은 위와 같음)
- POST /api/leave `{ agent, kind: "vacation"|"halfday"|"early"|"rest"|"back", until?: ms, reason?: string }`
  - vacation/halfday/early: 그 시각까지 팀에서 빠짐 (until 없으면 서버가 사용량 초기화 시각으로 채움)
  - rest: 수면실에서 쉬게 함 (작업 배정은 계속 가능, 일 생기면 깨어나서 자리로)
  - back: 복귀
- 서버가 자동으로 거는 경우(auto=true): 사용량 바닥 → 초기화 시각까지 휴가/반차/조기퇴근(남은 시간에 따라), 과로(fatigue≥80) → 대기 중일 때 rest

## 4-0. (변경) 세션 규칙 — 2026-11-25
- 모든 작업(run)에는 `sessionId`가 있다. GET /api/state 의 `state.sessionId` = 지금 작업의 세션.
- 기본 실행은 단독(`mode: "solo"` 또는 생략)이다. 결과 파일이 있으면 다른 AI 한 명이 `soloReviewEffort: "low"|"medium"|"high"`(기본 `medium`)로 교차 검토한다. 미완료 응답은 같은 검토자가 한 번 이어서 확인한다.
- 진행 중 추가 지시는 POST /api/note `{ text }`로 전달하고 기록에는 `agent: "user", kind: "note"` 이벤트가 남는다. 지난 대화 조회에서는 `role: "user"`로 반환한다.
- POST /api/run의 `preset`은 작업 유형 프리셋과 도구 목록을 고른다. POST /api/preset-suggest는 준비된 클로드 또는 코덱스로 추천한다.
- 프로그램 자체 폴더로 새 작업을 요청하면 POST /api/run은 `error`와 `pickFolder: true`를 반환한다.
- 새 지시(이어서가 아님) = **새 대화**: POST /api/run 에 `previous`를 보내지 않는다 → 서버가 새 sessionId를 만들고, 이전 기록을 전혀 기억하지 않는다.
- 세션을 이어서 지시 = POST /api/run `{ previous: 그 세션의 lastRun, remember: true, ... }` → 서버는 **그 세션 안의 작업들만** 기억한다(다른 세션 내용은 섞지 않음).
- GET /api/sessions 는 **오래된 것 → 최신 순(최신이 맨 아래)**. team 세션에 `lastRun`(이어서 지시할 때 previous로 보낼 runId)과 `runs[]`가 있다.
- GET /api/session?id=<sessionId>&kind=team → messages 오름차순. 진행 중인 작업이 그 세션이면(state.sessionId == id) 화면은 state.events 를 실시간으로 이어 붙인다.

## 4-1. (추가) 대체 모델 표시
- agentState[id]: `activeModel`, `activeModelName`, `modelNote`(대체 중이면 "Gemini 한도를 다 써서 Claude Sonnet 4.6로 대신 일해요"), `activeGroup`("gemini"|"thirdparty"|null)
- GET /api/usage: 각 `windows[]`에 `active: bool`(지금 쓰는 모델이 쓰는 한도면 true), 각 에이전트에 `activeModel: {model, name, note, group}`.

## 4. 업무 이력 = 세션
- GET /api/sessions?dir=작업폴더 →
  `[ { id, kind: "team"|"claude", title, startTs, lastTs, status, count } ]` 최신순
  - team: 이어서 지시로 연결된 AI 팀 작업 묶음(같은 폴더의 작업들을 시간순으로 한 세션으로)
  - claude: 이 PC의 Claude Code 대화 중 작업 폴더가 같은 것(사용자와 클로드가 나눈 대화)
- GET /api/session?dir=&id=&kind= →
  `{ id, kind, title, messages: [ { ts, role: "user"|"agent"|"system", agent?, text, kind?, runId? } ], runs: [runId...] }`
  - team 세션: 사용자 요청(user) → 팀원들의 말(agent, 자연어 이벤트만) → 최종 보고(agent, kind "report")
  - claude 세션: 사용자/클로드 메시지 텍스트만 (도구 호출 제외)
- (기존) GET /api/runs, /api/runlog 는 그대로 둔다.

## 4-2. 스킬 (SKILL.md 폴더)
- GET /api/skills → `{ dir, library: [ { name, description, dir, on: { claude, codex, gemini } } ], found: [ { agent, name, description, dir, inLibrary } ] }`
- POST /api/skills/import `{ path }` (스킬 폴더·SKILL.md·스킬 여러 개가 든 상위 폴더) · /api/skills/create `{ name, description }` · /api/skills/toggle `{ name, agent, on }` · /api/skills/remove `{ name }` → `{ skills, error?, report? }`
- 보관함: %LOCALAPPDATA%\AITeam\skills, 켜고 끈 상태: skills.json. 클로드는 %LOCALAPPDATA%\AITeam\claude-skills-plugin 을 --plugin-dir로, 코덱스 ~/.agents/skills, 제미나이 ~/.gemini/config/skills 에 복사(.aiteam-managed 표시 파일)
- POST /api/run 추가: `meeting: bool`(착수 회의, 기본 true), `soloReviewEffort`에 "auto"(결과물이 작으면 low, 아니면 medium)

## 5. MCP
- GET /api/mcp → `{ ready, missing: [...], python: bool, report }`
- POST /api/mcp-install → 설치·등록 후 `{ ok, report }` (오래 걸릴 수 있음 → 화면은 진행 표시)

## 6. 관리자 권한
- phase=="elevation"이면 기존 작업을 보존하고 관리자 권한으로 이어서 할지 묻는 모달을 표시한다.
- POST /api/elevate `{ ok: true|false }` → ok면 서버가 UAC 창을 띄워 관리자 권한으로 프로그램을 다시 열고 같은 작업을 이어서 한다(화면은 새로 열린 창으로 넘어감).

## 7. 규칙 파일
- GET /api/rules → `{ team: 경로, pc: 경로 }` ; POST /api/open-file `{ path }` (메모장으로 열기)

## 8. 사무실 API (office.js가 제공, ui.html이 호출) — 2026-12-04부터 픽셀 2D 사무실
- 픽셀 사무실은 `officeAPI.pixel = true`와 `officeAPI.hairStyles()`(머리 모양 목록)를 제공한다. 개발 빌드(`-Development`)에서만 `officeAPI.debug()`로 위치와 목적지를 확인할 수 있다.
- 휴가·반차·조기 퇴근 때 캐릭터는 출입구에 도착하면 사라진다. 움직임을 끈 경우는 즉시 이동한다. 버튼 줄은 사무실 머리말 아래에 배치한다.
- `node tools/serve-office-smoke.cjs`로 로컬 화면 검증 서버를 연다. 첫 보내기는 폴더 선택 취소, 두 번째는 검토 대기와 답변 재개를 재현한다. 휴가 버튼으로 이동과 숨김을 확인할 수 있다. 이 서버는 실제 AI나 사용자 세션에 연결하지 않는다.
- 그림 데이터: `src/pixelPack.json` (원본 `vendor/pixtuoid/sprites`, 다시 만들기: `node tools/build-pixel-pack.js`)
- `window.updateOfficeScene(agentState, events, state, extra)` — 기존. agentState[id].leave / fatigue / quotaOut / busy 를 보고 행동을 정한다.
- `window.officeAPI` 기존 기능 유지(getProfile, setProfile, resetProfile, uploadModel, clips, hasModel, clearModel, room, setRoom, view, firstPerson, lounge, isLounge, xray, portrait, select, defaults, agents)
- 추가: `officeAPI.setTheme(name)` — 화면 테마(dark|light|warm|navy|forest)에 맞춰 사무실 분위기(조명·바닥·벽)를 바꾼다.
- 추가: `officeAPI.restRoom()` — 카메라를 수면실로.
- `window.openOfficeCard(id)` — ui.html이 제공 (캐릭터 클릭 시 신분증)
