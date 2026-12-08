using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AITeam
{
    class Ev
    {
        public long Seq; public long Ts; public string Agent; public string Kind; public string Text; public string Detail; public string Task;
        // 근거 있는 움직임용: 누구에게 한 말인지(팀원 id 또는 "all")와 실제 행동 종류
        //  말: gather·dismiss(회의 소집·해산), present·assign(분담 설명), agree·question·concern(팀원 의견), answer(팀장 답),
        //      handoff(결과 넘김), issue·pass(검토 결과 전달), accept·fixed·rebut(지적 수용·수정 완료·반론), ruling(반론 판정)
        //  도구: read·edit·run·web·tool·plan (CLI 출력의 실제 도구 호출에서만 붙는다)
        public string To, Act;
        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>();
            d["seq"] = Seq; d["ts"] = Ts; d["agent"] = Agent; d["kind"] = Kind; d["text"] = Text;
            if (Detail != null) d["detail"] = Detail;
            if (Task != null) d["task"] = Task;
            if (To != null) d["to"] = To;
            if (Act != null) d["act"] = Act;
            return d;
        }
    }

    class TaskItem
    {
        public string Id, Owner, Title, Detail, Status = "todo", Handoff, Error, Usage, Effort, EffortWhy, PrevOwner, Why;
        public List<string> Files = new List<string>();
        public List<string> Deps = new List<string>();
        public List<string> Denials = new List<string>();
        public List<string> Completed = new List<string>(), Remaining = new List<string>();
        public string Checkpoint, RecoveryPlan;
        public int Round, Attempts;
        public bool Resume; // 멈췄다가 다시 시작하는 업무 (이전 인계 메모를 이어서)
        public bool ReadOnly; // 파일을 만들거나 고치지 않는 조사·확인 업무 (다른 업무와 동시에 진행)
        public string ResumeFrom; // 재작업: 원래 업무 번호. 같은 담당이면 그 세션을 이어서 고친다
        public string ReviewedBy; // 재작업이면 문제를 지적한 검토자 (지적 → 수용·반론 대화의 상대)
        public long StartTs, EndTs;

        public static TaskItem Restore(object o)
        {
            var t = new TaskItem {
                Id = Json.Str(o, "id"), Owner = Json.Str(o, "owner"), Title = Json.Str(o, "title"), Detail = Json.Str(o, "detail"), Status = Json.Str(o, "status"),
                Handoff = Json.Str(o, "handoff"), Error = Json.Str(o, "error"), Usage = Json.Str(o, "usage"), Effort = Json.Str(o, "effort"), EffortWhy = Json.Str(o, "effortWhy"),
                Round = (int)Json.Num(o, "round"), Attempts = (int)Json.Num(o, "attempts"), StartTs = Json.Num(o, "startTs"), EndTs = Json.Num(o, "endTs"),
                Checkpoint = Json.Str(o, "checkpoint"), PrevOwner = Json.Str(o, "prevOwner"), RecoveryPlan = Json.Str(o, "recoveryPlan")
            };
            t.Files = Json.Arr(o, "files").Select(Convert.ToString).ToList(); t.Deps = Json.Arr(o, "deps").Select(Convert.ToString).ToList();
            t.Completed = Json.Arr(o, "completed").Select(Convert.ToString).ToList(); t.Remaining = Json.Arr(o, "remaining").Select(Convert.ToString).ToList();
            t.ReadOnly = Json.Str(o, "readOnly") == "True"; t.ResumeFrom = Json.Str(o, "resumeFrom"); t.ReviewedBy = Json.Str(o, "reviewedBy");
            if (t.Status != "done") { t.Status = "todo"; t.Resume = true; }
            return t;
        }

        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>();
            d["id"] = Id; d["owner"] = Owner; d["title"] = Title; d["detail"] = Detail; d["status"] = Status;
            d["handoff"] = Handoff; d["error"] = Error; d["usage"] = Usage; d["files"] = Files; d["deps"] = Deps;
            d["round"] = Round; d["startTs"] = StartTs; d["endTs"] = EndTs;
            d["why"] = Why; d["effort"] = Effort; d["effortWhy"] = EffortWhy; d["denials"] = Denials; d["attempts"] = Attempts; d["prevOwner"] = PrevOwner;
            d["completed"] = Completed; d["remaining"] = Remaining; d["checkpoint"] = Checkpoint; d["resume"] = Resume;
            d["recoveryPlan"] = RecoveryPlan; d["readOnly"] = ReadOnly; d["resumeFrom"] = ResumeFrom; d["reviewedBy"] = ReviewedBy;
            return d;
        }
    }

    class Leave
    {
        public string Kind, Reason; public long Until, Since; public bool Auto; // Since: 휴가를 건 시각
        public Dictionary<string, object> ToJson()
        {
            var d = new Dictionary<string, object>(); d["kind"] = Kind; d["reason"] = Reason; d["until"] = Until; d["auto"] = Auto; d["since"] = Since; return d;
        }
    }

    // 실행 한 번(사용자 프롬프트 하나)을 관리하는 팀장 역할
    partial class Team
    {
        // 업무를 넘길 때·팀장을 이어받을 때의 우선순위
        public static readonly string[] Priority = { "claude", "codex", "gemini" };
        readonly Dictionary<string, Leave> leaves = LoadLeaves();
        static readonly string LeavePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AITeam", "leaves.json");
        bool paused; Dictionary<string, object> elevation; bool? elevationDecision;
        string geminiModelOverride;
        readonly Dictionary<string, string> drones = new Dictionary<string, string>();
        readonly HashSet<string> writtenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 이번 작업에서 만들거나 고친 파일
        public object Preset; // 사용자가 고른 작업 종류 프리셋 (Start 전에 화면이 정해 줌)
        string presetName, presetGuide; List<string> presetModules = new List<string>();
        public bool Chatter = false; // 업무 중 '진행 중 말하기'(3D 말풍선용 잡담). 출력 토큰을 써서 기본은 끔
        public bool OpenResults = true; // 끝나면 결과물을 화면에 바로 띄우기 // "팀원|업무|보조id" → 맡은 일 (3D 사무실 드론)

        static Dictionary<string, Leave> LoadLeaves()
        {
            var d = new Dictionary<string, Leave>();
            try
            {
                var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AITeam", "leaves.json");
                var o = Json.Parse(File.ReadAllText(p, Encoding.UTF8)) as Dictionary<string, object>;
                if (o != null) foreach (var kv in o)
                        d[kv.Key] = new Leave { Kind = Json.Str(kv.Value, "kind"), Reason = Json.Str(kv.Value, "reason"), Until = Json.Num(kv.Value, "until"), Since = Json.Num(kv.Value, "since"), Auto = Json.Str(kv.Value, "auto") == "True" };
            }
            catch { }
            return d;
        }
        void SaveLeaves()
        {
            if (!RefreshAgents) return;
            try { File.WriteAllText(LeavePath, Json.Stringify(leaves.ToDictionary(kv => kv.Key, kv => (object)kv.Value.ToJson())), new UTF8Encoding(false)); } catch { }
        }
        static bool Away(Leave l) { return l != null && (l.Kind == "vacation" || l.Kind == "halfday" || l.Kind == "early"); }
        static string Hm(long ms)
        {
            if (ms <= 0) return "";
            var t = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
            return (t.Date == DateTime.Now.Date ? "" : t.Month + "/" + t.Day + " ") + t.ToString("HH:mm");
        }

        // 휴가·반차·조기퇴근·휴식 (사용자가 직접 또는 자동)
        public string SetLeave(string agent, string kind, long until, string reason, bool autoSet)
        {
            if (!Agents.Order.Contains(agent)) return "팀원 이름이 올바르지 않습니다.";
            string name = Agents.NameOf(agent);
            lock (sync)
            {
                if (kind == "back")
                {
                    if (!leaves.ContainsKey(agent)) return null;
                    leaves.Remove(agent); SaveLeaves();
                    Log(agent, "leave", Pick(new[] { "다녀왔어요! 바로 일할 수 있어요.", "복귀했습니다. 밀린 거 있으면 주세요.", "푹 쉬고 왔어요. 다시 시작할게요." }));
                    return null;
                }
                if (kind != "vacation" && kind != "halfday" && kind != "early" && kind != "rest") return "알 수 없는 휴가 종류예요.";
                if (until <= 0)
                {
                    var ex = Usage.Exhausted(agent);
                    until = ex.Item2 > 0 ? ex.Item2 : kind == "rest" ? Now() + 30 * 60000 : EndOfDay();
                }
                if (string.IsNullOrEmpty(reason))
                    reason = kind == "vacation" ? "잠깐 휴가 다녀올게요. " + Hm(until) + "에 돌아와요."
                           : kind == "halfday" ? "오늘은 반차예요. " + Hm(until) + "에 다시 나올게요."
                           : kind == "early" ? "오늘은 먼저 퇴근할게요. " + Hm(until) + "에 봬요."
                           : "잠깐 쉬고 올게요.";
                leaves[agent] = new Leave { Kind = kind, Reason = reason, Until = until, Auto = autoSet, Since = Now() };
                SaveLeaves();
                Log(agent, "leave", reason);
            }
            return null;
        }
        public Dictionary<string, object> LeavesJson()
        {
            lock (sync) return Agents.Order.ToDictionary(a => a, a => leaves.ContainsKey(a) ? (object)leaves[a].ToJson() : null);
        }
        static long EndOfDay() { var t = DateTime.Today.AddDays(1).AddHours(9); return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalMilliseconds; }
        static readonly Random rnd = new Random();
        static string Pick(string[] a) { lock (rnd) return a[rnd.Next(a.Length)]; }

        // 사용량을 보고 휴가를 자동으로 걸거나 풀어 준다 (State 조회 때마다 가볍게 실행)
        void CheckLeaves()
        {
            var now = Now();
            foreach (var id in Agents.Order)
            {
                Leave l; leaves.TryGetValue(id, out l);
                if (l != null && l.Until > 0 && now >= l.Until)
                {
                    leaves.Remove(id); SaveLeaves();
                    Log(id, "leave", l.Kind == "rest" ? "다시 일하러 갈게요." : "복귀했어요! 한도도 다시 채워졌어요.");
                    l = null;
                }
                var info = agents.FirstOrDefault(a => a.Id == id);
                if (info == null || !info.Ready) continue;
                var ex = Usage.Exhausted(id);
                // 자동으로 건 한도 휴가인데, 휴가를 건 뒤에 읽은 사용량에 한도가 남아 있으면 바로 복귀 (오류 문구를 한도로 잘못 읽은 경우 등)
                if (l != null && l.Auto && l.Kind != "rest" && !ex.Item1 && Usage.SeenOf(id) > Math.Max(l.Since, 1) + 60000)
                {
                    leaves.Remove(id); SaveLeaves(); quotaOut.Remove(id);
                    Log(id, "leave", "사용량을 다시 확인해 보니 한도가 남아 있어요. 바로 복귀할게요.");
                    l = null;
                }
                if (ex.Item1 && l == null)
                {
                    var hours = ex.Item2 > 0 ? (ex.Item2 - now) / 3600000.0 : 24;
                    var kind = hours >= 20 ? "vacation" : DateTime.Now.Hour >= 15 ? "early" : "halfday";
                    var reason = kind == "vacation" ? "주간 한도를 다 써서 " + Hm(ex.Item2) + "까지 휴가 다녀올게요!"
                               : kind == "halfday" ? "5시간 한도를 다 썼어요. " + Hm(ex.Item2) + "까지 반차 쓸게요."
                               : "오늘 한도를 다 써서 먼저 퇴근할게요. " + Hm(ex.Item2) + "에 다시 나올게요.";
                    leaves[id] = new Leave { Kind = kind, Reason = reason, Until = ex.Item2, Auto = true, Since = now };
                    SaveLeaves(); Log(id, "leave", reason);
                    if (Busy) quotaOut.Add(id);
                }
            }
        }

        // 다음으로 일을 넘길 팀원 (우선순위: 클로드 → 코덱스 → 제미나이, 활성·사용량 남음·휴가 아님)
        string Fallback(params string[] exclude)
        {
            foreach (var id in Priority)
            {
                if (exclude.Contains(id) || !members.Contains(id) || quotaOut.Contains(id)) continue;
                Leave l; leaves.TryGetValue(id, out l);
                if (Away(l)) continue;
                return id;
            }
            return null;
        }

        // 사용량이 바닥난 팀원: 이번 작업에서 빼고, 초기화 시각까지 휴가·반차·조기퇴근 처리
        void MarkQuota(string agent, string err)
        {
            lock (sync) quotaOut.Add(agent);
            Leave l; lock (sync) leaves.TryGetValue(agent, out l);
            if (Away(l)) return;
            QueueUsageRefresh();
            var until = Usage.Exhausted(agent).Item2;
            if (until <= 0)
            {
                // "Resets in 140h8m56s" 같은 문구에서 시각 계산
                var m = System.Text.RegularExpressions.Regex.Match(err ?? "", @"(\d+)h(\d+)m");
                if (m.Success) until = Now() + (long.Parse(m.Groups[1].Value) * 60 + long.Parse(m.Groups[2].Value)) * 60000;
            }
            var hours = until > 0 ? (until - Now()) / 3600000.0 : 5;
            var kind = hours >= 20 ? "vacation" : DateTime.Now.Hour >= 15 ? "early" : "halfday";
            SetLeave(agent, kind, until > 0 ? until : Now() + 5 * 3600000L,
                (kind == "vacation" ? "한도를 다 써 버렸어요… " + Hm(until) + "까지 휴가 다녀올게요. 하던 건 동료에게 넘길게요!"
                 : kind == "halfday" ? "사용량이 바닥났어요. " + Hm(until) + "까지 반차 쓸게요. 하던 건 넘겨 둘게요."
                 : "오늘치 한도를 다 썼네요. 먼저 퇴근할게요. 하던 건 동료에게 부탁해 뒀어요."), true);
        }

        // 팀장이 빠지면 다음 우선순위가 이어받는다. 바뀌면 true
        bool SwitchLeader(string why)
        {
            string next;
            lock (sync) next = Fallback(leader);
            if (next == null) return false;
            var old = leader;
            lock (sync) leader = next;
            Log(next, "leader", Agents.NameOf(old) + why + " 팀장은 제가 이어받을게요. 하던 흐름 그대로 갈게요.");
            return true;
        }
        public static readonly Team I = new Team();
        readonly object sync = new object();

        List<AgentInfo> agents = new List<AgentInfo>();
        readonly List<Ev> events = new List<Ev>();
        readonly List<TaskItem> tasks = new List<TaskItem>();
        readonly Dictionary<string, Process> procs = new Dictionary<string, Process>();
        readonly Dictionary<string, string> current = new Dictionary<string, string>(); // agent -> 지금 하는 일
        long seq;
        string runId, workdir, prompt, leader, phase = "idle", planSummary = "", contract = "", finalSummary = "";
        List<string> imageAttachments = new List<string>();
        bool finalizing;
        // 사용자가 쓴 원래 요청 / 이전 대화 기억 / 실행 방식
        string sessionId;
        string request = "", historyBlock = "", runMode = "", reviewMode = "simple", approvalDecision, approvalNote, finalReport = "";
        bool needApproval;
        int reworkRounds;
        // 역할·강도·권한
        bool leaderThinks = true, autoEffort = true;
        List<string> extraDirs = new List<string>();
        readonly HashSet<string> quotaOut = new HashSet<string>();          // 이번 작업에서 사용량이 바닥난 팀원
        readonly Dictionary<string, bool?> permDecisions = new Dictionary<string, bool?>(); // 업무별 권한 승인 대기
        List<string> secretValues = new List<string>();
        string secretGuide = "", secretName = null;
        readonly List<object> reviewIssues = new List<object>();
        List<string> members = new List<string>();
        bool auto = true, stopRequested;
        long startTs, endTs;
        int round;
        StreamWriter logFile;

        public string McpReport;
        bool usageStarted;

        // MCP 설치 버튼: 설치 후 다시 감지
        public string InstallMcp()
        {
            List<AgentInfo> a; lock (sync) a = agents.ToList();
            var rep = McpSetup.Install(a);
            GetAgents(true);
            return rep;
        }

        public static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }

        public bool Busy { get { lock (sync) return phase == "planning" || phase == "working" || phase == "review" || phase == "approval" || phase == "summary" || phase == "elevation" || phase == "needs_input" || phase == "review_waiting"; } }

        // 작업 중 권한이 막힌 업무에 대한 사용자 결정 (허용하면 그 업무를 모든 권한으로 바로 다시 한다)
        public string DecidePermission(string taskId, bool ok)
        {
            lock (sync)
            {
                if (taskId == null || !permDecisions.ContainsKey(taskId)) return "권한을 기다리는 업무가 없습니다.";
                permDecisions[taskId] = ok;
            }
            return null;
        }

        // 비밀 값 가리기 (AGENTS.local.md 의 비밀번호·토큰 등)
        string Mask(string s)
        {
            if (string.IsNullOrEmpty(s) || secretValues.Count == 0) return s;
            foreach (var v in secretValues) if (v.Length >= 3) s = s.Replace(v, "••••");
            return s;
        }

        // 지시문 속 경로(폴더·파일)를 찾아 읽기·쓰기 허용 폴더로 쓴다
        static List<string> FindPaths(string text)
        {
            var found = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"[A-Za-z]:\\[^\r\n""<>|*?]*"))
            {
                var s = m.Value.TrimEnd();
                // 경로 뒤에 붙은 말("이안에" 등)을 하나씩 떼어 가며 실제로 있는 경로를 찾는다
                while (s.Length > 3)
                {
                    var t = s.TrimEnd(' ', '.', ',', ')', '(', '\'', '`');
                    if (Directory.Exists(t)) { found.Add(t); break; }
                    if (File.Exists(t)) { found.Add(Path.GetDirectoryName(t)); break; }
                    var cut = Math.Max(t.LastIndexOf(' '), t.LastIndexOf('\\'));
                    if (cut <= 2) break;
                    s = t.Substring(0, cut);
                }
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // AGENTS.local.md 에서 '비밀번호: 값' 같은 줄의 값을 모은다
        static List<string> SecretValuesOf(string text)
        {
            var list = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "",
                @"(?im)(비밀번호|패스워드|암호|password|passwd|pwd|pw|토큰|token|api\s*key|secret|시크릿)\s*(?:[:=：]|는|은|이|가|is)\s*[`""']?([^\s`""',]{3,})"))
            {
                var v = m.Groups[2].Value.TrimEnd('.', '。');
                if (v.EndsWith("입니다")) v = v.Substring(0, v.Length - 3);
                if (v.Length >= 3) list.Add(v);
            }
            // '아이디는 x' 처럼 계정 이름도 가린다
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "",
                @"(?im)(아이디|계정|id|user(?:name)?)\s*(?:[:=：]|는|은|이|가|is)\s*[`""']?([^\s`""',]{3,})"))
            {
                var v = m.Groups[2].Value.TrimEnd('.', ',');
                if (v.Length >= 4) list.Add(v); // 너무 짧은 이름(예: root)은 일반 단어와 겹쳐서 제외
            }
            return list.Distinct().ToList();
        }

        // 계획 승인 대기 중에 사용자가 고른 결과 (approve / revise)
        public string Decide(bool ok, string note)
        {
            lock (sync)
            {
                if (phase != "approval") return "승인을 기다리는 계획이 없습니다.";
                approvalNote = (note ?? "").Trim();
                approvalDecision = ok ? "approve" : "revise";
            }
            return null;
        }

        // 같은 작업 폴더의 최근 작업 기록을 읽어 '이전 대화'로 만든다 (이어서 지시할 때 기억하도록)
        // 세션 안의 작업들만으로 '이전 대화'를 만든다 (다른 세션 내용은 절대 섞지 않음)
        public static string BuildHistory(string dir, List<string> runIds, int max)
        {
            try
            {
                var root = Path.Combine(dir, ".aiteam");
                if (!Directory.Exists(root) || runIds == null || runIds.Count == 0) return "";
                var runs = runIds.OrderByDescending(x => x, StringComparer.Ordinal).Select(id => Path.Combine(root, id)).Where(Directory.Exists).ToList();
                var sb = new StringBuilder();
                var picked = new List<string>();
                foreach (var r in runs)
                {
                    var board = Path.Combine(r, "board.json");
                    if (!File.Exists(board)) continue;
                    var b = Json.Parse(File.ReadAllText(board, Encoding.UTF8));
                    var ph = Json.Str(b, "phase");
                    if (ph != "done" && ph != "stopped" && ph != "failed") continue;
                    var req = Json.Str(b, "request");
                    if (string.IsNullOrEmpty(req) && File.Exists(Path.Combine(r, "prompt.txt"))) req = File.ReadAllText(Path.Combine(r, "prompt.txt"), Encoding.UTF8);
                    var one = new StringBuilder();
                    one.AppendLine("● " + Path.GetFileName(r) + " (" + (ph == "done" ? "완료" : ph == "stopped" ? "중단" : "실패") + ")");
                    one.AppendLine("  사용자 요청: " + Trim(req, 1200));
                    var tasks = Json.Arr(b, "tasks");
                    if (tasks.Count > 0)
                        one.AppendLine("  한 일: " + string.Join(" / ", tasks.Take(12).Select(t => Json.Str(t, "title") +
                            (Json.Arr(t, "files").Count > 0 ? "(" + string.Join(",", Json.Arr(t, "files").Take(4).Select(Convert.ToString).ToArray()) + ")" : "")).ToArray()));
                    one.AppendLine("  결과 보고: " + Trim(Json.Str(b, "finalSummary"), 1800));
                    picked.Add(one.ToString());
                    if (picked.Count >= max) break;
                }
                picked.Reverse(); // 오래된 것부터
                foreach (var p in picked) sb.Append(p);
                return sb.ToString();
            }
            catch { return ""; }
        }

        // 감지는 한 번에 하나만: 시작할 때 감지하는 동안 화면이 목록을 물어도 감지를 또 돌리지 않고 끝나기를 기다린다
        readonly object detectLock = new object();
        long lastDetect;
        public List<AgentInfo> GetAgents(bool refresh)
        {
            lock (sync) if (!refresh && agents.Count > 0) return agents.ToList(); // 이미 감지했으면 기다리지 않음
            lock (detectLock)
            if ((refresh && Now() - lastDetect > 3000) || agents.Count == 0)
            {
                var a = Agents.Detect();
                // 클로드의 로컬 MCP(hwp, powerpoint 등)를 코덱스·제미나이에도 등록해 셋이 같은 도구를 쓰게 한다
                string rep;
                try { rep = Agents.ShareMcps(a); } catch (Exception ex) { rep = "MCP 공유 실패: " + ex.Message; }
                McpSetup.Update(a, rep);
                var cl = a.FirstOrDefault(x => x.Id == "claude"); var gm = a.FirstOrDefault(x => x.Id == "gemini");
                Usage.SetPaths(cl != null && cl.Ready ? cl.Path : null, gm != null && gm.Ready ? gm.Path : null);
                if (!usageStarted) { usageStarted = true; Usage.StartRefresher(); }
                lock (sync) { agents = a; McpReport = rep; }
                lastDetect = Now();
            }
            lock (sync) return agents.ToList();
        }

        AgentInfo Info(string id) { lock (sync) return agents.FirstOrDefault(a => a.Id == id); }

        void Log(string agent, string kind, string text, string detail = null, string task = null, string to = null, string act = null)
        {
            lock (sync)
            {
                if (to != null && to != "all" && (to == agent || !Agents.Order.Contains(to))) to = null;
                var e = new Ev { Seq = ++seq, Ts = Now(), Agent = agent, Kind = kind, Text = Mask(text ?? ""), Detail = Mask(detail), Task = task, To = to, Act = act ?? ActOf(kind, text) };
                events.Add(e);
                if (agent != "system" && kind != "think") current[agent] = text;
                try { if (logFile != null) { logFile.WriteLine(Json.Stringify(e.ToJson())); logFile.Flush(); } } catch { }
            }
        }

        // CLI 출력에서 온 실제 도구 호출만 행동으로 바꾼다 (사무실 캐릭터가 어디로 갈지의 근거)
        static string ActOf(string kind, string text)
        {
            var t = text ?? "";
            switch (kind)
            {
                case "file": return "edit";
                case "cmd": case "cmd-ok": case "cmd-fail": return "run";
                case "web": return "web";
                case "tool":
                    if (t.StartsWith("파일 읽기") || t.StartsWith("파일 찾기") || t.StartsWith("내용 검색")) return "read";
                    if (t.StartsWith("계획")) return "plan";
                    if (t.StartsWith("mcp__")) return "web";
                    return "tool";
            }
            return null;
        }

        // ───── 회의: 실제로 둘 이상이 모여 말을 주고받는 구간만 '회의'로 표시한다 ─────
        bool meetingActive; string meetingTopic; List<string> meetingAttendees = new List<string>();
        public bool Meeting = true; // 팀 작업에서 착수 회의(팀원이 자기 업무에 의견을 말하고 팀장이 답함)를 할지

        void OpenMeeting(string topic, List<string> attendees, string line)
        {
            lock (sync) { meetingActive = true; meetingTopic = topic; meetingAttendees = attendees.Distinct().ToList(); }
            Log(leader, "meeting", line, "참석: " + string.Join(", ", attendees.Select(Agents.NameOf).ToArray()), null, "all", "gather");
        }
        void CloseMeeting(string line)
        {
            bool was; lock (sync) { was = meetingActive; meetingActive = false; }
            if (was) Log(leader, "meeting", line, null, null, "all", "dismiss");
        }

        // 업무판 서명: 바뀌지 않았으면 폴링 응답에서 무거운 필드를 빼고 보낸다 (0.8초마다 수십 KB씩 보내던 것 줄이기)
        static readonly string[] BoardKeys = { "tasks", "issues", "planSummary", "contract", "finalSummary", "finalReport", "finalBrief", "fileChanges", "timings", "helpRequests", "violations" };
        static string Sig(Dictionary<string, object> d)
        {
            var raw = Json.Stringify(BoardKeys.Select(k => d.ContainsKey(k) ? d[k] : null).ToList());
            unchecked { int h = 17; foreach (var ch in raw) h = h * 31 + ch; return raw.Length.ToString("x") + "-" + ((uint)h).ToString("x"); }
        }

        public Dictionary<string, object> State(long since, string clientBoard)
        {
            var d = State(since);
            var sig = Sig(d);
            d["boardSig"] = sig;
            if (clientBoard != null && clientBoard == sig) foreach (var k in BoardKeys) d.Remove(k);
            return d;
        }

        public Dictionary<string, object> State(long since)
        {
            lock (sync)
            {
                try { CheckLeaves(); } catch { }
                var d = new Dictionary<string, object>();
                d["now"] = Now(); d["runId"] = runId; d["sessionId"] = sessionId; d["phase"] = phase; d["elevation"] = elevation; d["mcp"] = McpSetup.Status(); d["prompt"] = prompt; d["workdir"] = workdir;
                d["helpRequests"] = helpRequests.Values.ToList();
                d["timings"] = timings.ToList();
                d["trackingIncomplete"] = trackingIncomplete;
                d["fileChangeCount"] = changeEvidence.Count;
                d["fileChanges"] = changeEvidence.Take(200).Select(x => new { path = x.Key, source = x.Value }).ToList();
                d["leader"] = leader; d["members"] = members; d["planSummary"] = planSummary; d["contract"] = contract;
                d["finalSummary"] = finalSummary; d["startTs"] = startTs; d["endTs"] = endTs; d["round"] = round;
                d["tasks"] = tasks.Select(t => t.ToJson()).ToList();
                d["events"] = events.Where(e => e.Seq > since).Select(e => e.ToJson()).ToList();
                d["lastSeq"] = seq;
                var st = new Dictionary<string, object>();
                foreach (var id in Agents.Order)
                {
                    var a = new Dictionary<string, object>();
                    string cur; current.TryGetValue(id, out cur);
                    var running = tasks.FirstOrDefault(t => t.Owner == id && t.Status == "doing");
                    bool planning = (phase == "planning" || phase == "review") && id == leader;
                    a["busy"] = running != null || planning || procs.Keys.Any(k => k.StartsWith(id + "#"));
                    a["task"] = running != null ? running.Id : (planning ? (phase == "planning" ? "계획" : "검토") : null);
                    a["taskTitle"] = running != null ? running.Title : (planning ? (phase == "planning" ? "업무 나누는 중" : "결과 검토 중") : null);
                    a["current"] = cur;
                    var lastSay = events.LastOrDefault(e => e.Agent == id && (e.Kind == "say" || e.Kind == "start" || e.Kind == "review" || e.Kind == "plan"));
                    var lastConcern = events.LastOrDefault(e => e.Agent == id && e.Kind == "concern");
                    a["thought"] = lastSay != null ? lastSay.Text : null;
                    a["concern"] = lastConcern != null ? lastConcern.Text : null;
                    // 지금 실제로 하는 일(최근 도구 호출)과 말을 건 상대 — 근거가 없으면 비워 둔다
                    var lastTool = events.LastOrDefault(e => e.Agent == id && e.Act != null && e.To == null);
                    a["activity"] = lastTool != null && Now() - lastTool.Ts < 25000 ? lastTool.Act : null;
                    var lastTalk = events.LastOrDefault(e => e.Agent == id && e.To != null);
                    a["talkTo"] = lastTalk != null && Now() - lastTalk.Ts < 12000 ? lastTalk.To : null;
                    a["inMeeting"] = meetingActive && meetingAttendees.Contains(id);
                    a["role"] = id == leader ? "팀장 (PM)" : null;
                    Leave lv; leaves.TryGetValue(id, out lv);
                    a["leave"] = lv != null ? lv.ToJson() : null;
                    a["quotaOut"] = quotaOut.Contains(id) || Usage.Exhausted(id).Item1;
                    a["mood"] = Away(lv) ? "away" : (bool)a["busy"] ? "busy" : "idle";
                    var am = ActiveModel(id);
                    a["activeModel"] = am["model"]; a["activeModelName"] = am["name"]; a["modelNote"] = am["note"]; a["activeGroup"] = am["group"];
                    a["done"] = tasks.Count(t => t.Owner == id && t.Status == "done");
                    a["total"] = tasks.Count(t => t.Owner == id);
                    a["drones"] = drones.Where(kv => kv.Key.StartsWith(id + "|")).Select(kv => (object)kv.Value).ToList();
                    st[id] = a;
                }
                d["agentState"] = st;
                if (meetingActive)
                {
                    var m = new Dictionary<string, object>();
                    m["topic"] = meetingTopic; m["attendees"] = meetingAttendees.ToList();
                    var talk = events.LastOrDefault(e => e.To != null && meetingAttendees.Contains(e.Agent));
                    if (talk != null) { m["speaker"] = talk.Agent; m["to"] = talk.To; m["seq"] = talk.Seq; }
                    d["meeting"] = m;
                }
                else d["meeting"] = null;
                d["guide"] = guideName;
                d["request"] = request; d["mode"] = runMode; d["needApproval"] = needApproval; d["reviewMode"] = reviewMode;
                d["issues"] = reviewIssues.ToList(); d["remembered"] = historyBlock.Length > 0 ? historyBlock.Split('●').Length - 1 : 0;
                d["finalReport"] = finalReport; d["finalBrief"] = finalBrief;
                d["violations"] = violations.ToDictionary(kv => kv.Key, kv => (object)kv.Value.ToList());
                d["fullAccess"] = auto; d["leaderThinks"] = leaderThinks; d["autoEffort"] = autoEffort; d["secret"] = secretName;
                d["quotaOut"] = quotaOut.ToList(); d["extraDirs"] = extraDirs;
                d["hasIndex"] = workdir != null && File.Exists(Path.Combine(workdir, "index.html"));
                return d;
            }
        }

        Dictionary<string, string[]> modelSettings = new Dictionary<string, string[]>(); // agent -> [model, effort]
        string projectGuide = "", guideName = null;

        public static readonly string[] GuideFiles = { "AGENTS.md", "CLAUDE.md", "GEMINI.md", "AITEAM.md" };

        // 작업 폴더의 프로젝트 안내서 찾기 (처음 발견한 것 하나)
        public static string FindGuide(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
                foreach (var f in GuideFiles) if (File.Exists(Path.Combine(dir, f))) return f;
            }
            catch { }
            return null;
        }

        // who: 이 프롬프트를 받을 팀원. 그 CLI가 작업 폴더에서 스스로 읽는 안내서(클로드=CLAUDE.md, 코덱스=AGENTS.md)는 다시 붙이지 않는다
        string GuideBlock(string who = null)
        {
            var s = "";
            // 어느 PC에서나 같은 팀 규칙 + 이 PC 메모 (rules 폴더의 md)
            var team = Rules.TeamText(); if (team.Length > 0) s += "[팀 규칙 — 반드시 지킬 것]\n" + team + "\n\n";
            var pc = Rules.PcText(); if (pc.Length > 0) s += "[이 PC 메모]\n" + pc + "\n\n";
            s += McpBlock();
            if (!string.IsNullOrEmpty(presetName))
                s += "[작업 종류 — " + presetName + " (사용자가 고른 프리셋, 따를 것)]\n" + presetGuide + "\n"
                   + (presetModules.Count > 0 ? "이 종류에 쓸 모듈(먼저 연결·사용을 검토): " + string.Join(" / ", presetModules.ToArray()) + "\n" : "") + "\n";
            s += "[먼저 다른 관점에서도 생각하기]\n"
               + "- 바로 산출물(파일·문서)부터 만들지 말고, 사용자가 진짜 원하는 게 무엇인지, 더 단순하거나 다른 방법은 없는지 한 번 따져 봐.\n"
               + "- 파일을 꼭 만들어야 하는 요청이 아니면 답·설명·제안만으로 충분할 수 있어. 이전 결과물을 기준으로 삼지 말고, 필요하면 다른 관점의 대안도 짧게 제시해.\n\n";
            s += "[끝까지 책임지기]\n"
               + "- '권한이 없어서 못 했다', '확인하지 못했다'로 끝내지 마. 막히면 다른 방법(다른 도구·명령·MCP)을 먼저 시도하고, 권한이 꼭 필요하면 그 명령을 그대로 실행해서 막히게 둬. 그러면 프로그램이 사용자에게 권한을 받아 와서 이어서 하게 해 줘.\n"
               + "- 확인할 수 있는 건 직접 확인해: 코드는 실행·테스트, 웹페이지는 크롬을 화면 없이 띄워 스크린샷으로 확인(예: \"" + (Program.ChromePath() ?? "chrome.exe") + "\" --headless=new --screenshot=\"임시폴더\\shot.png\" --window-size=1280,900 \"file:///경로/index.html\" 를 실행한 뒤 이미지를 열어 봐), 문서는 MCP·뷰어로 열어 봐. 사용자 화면에 창을 띄우지는 마.\n"
               + "- 요청 범위 안의 개선은 지금 결과물에 반영해. 요청 범위 밖(이번 작업이 만들지 않은 기존 코드·DB·시스템)은 고치지 말고 보고에 '참고'로만 남겨.\n\n";
            bool selfReads = (who == "claude" && guideName == "CLAUDE.md") || (who == "codex" && guideName == "AGENTS.md");
            if (projectGuide.Length > 0 && !selfReads) s += "[프로젝트 안내서 — " + guideName + " (반드시 따를 것)]\n" + projectGuide + "\n\n";
            else if (projectGuide.Length > 0) s += "[프로젝트 안내서] 작업 폴더의 " + guideName + "를 반드시 따를 것 (이미 자동으로 읽혀 있음)\n\n";
            s += SkillsBlock(who);
            if (secretGuide.Length > 0)
                s += "[접속·계정 정보 — " + secretName + " (비밀: 필요한 곳에서 로그인 등에만 쓰고, 파일·문서·인계 메모·답변에 값을 옮겨 적지 마)]\n" + secretGuide + "\n\n";
            return s;
        }

        // 이 팀원이 쓸 수 있는 스킬 목록 (이름·설명만)
        string SkillsBlock(string who)
        {
            if (who == null) return "";
            try { return Skills.Block(who, null); } catch { return ""; }
        }

        // 끝나면 결과물(웹페이지·문서·프로그램)을 화면에 바로 띄운다
        static readonly string[] DocExt = { ".hwp", ".hwpx", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".pdf" };
        static readonly string[] ImgExt = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg" };
        void ShowResults()
        {
            if (!OpenResults) return;
            List<string> files;
            lock (sync)
            {
                files = writtenFiles.ToList();
                foreach (var t in tasks) foreach (var f in t.Files)
                {
                    try { var full = Path.IsPathRooted(f) ? f : Path.Combine(workdir, f); full = System.Text.RegularExpressions.Regex.Replace(full, @":\d+$", ""); if (File.Exists(full) && !files.Contains(full, StringComparer.OrdinalIgnoreCase)) files.Add(full); } catch { }
                }
            }
            files = files.Where(File.Exists).ToList();
            if (files.Count == 0) return;
            var opened = new List<string>();
            try
            {
                // 1) 웹페이지: index.html(가장 얕은 곳) → 아니면 html 하나 — 크롬으로
                var html = files.Where(f => f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => Path.GetFileName(f).Equals("index.html", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Count(c => c == '\\')).FirstOrDefault();
                if (html != null) { Program.OpenInBrowser(new Uri(html).AbsoluteUri); opened.Add(Path.GetFileName(html)); }
                // 2) 문서: 최근에 고친 것부터 2개까지 기본 프로그램으로
                foreach (var d in files.Where(f => DocExt.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderByDescending(f => File.GetLastWriteTime(f)).Take(2))
                { Process.Start(new ProcessStartInfo(d) { UseShellExecute = true }); opened.Add(Path.GetFileName(d)); }
                // 3) 실행 파일·이미지는 하나만
                if (opened.Count == 0)
                {
                    var exe = files.FirstOrDefault(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    var img = files.FirstOrDefault(f => ImgExt.Contains(Path.GetExtension(f).ToLowerInvariant()));
                    var pick = exe ?? img;
                    if (pick != null) { Process.Start(new ProcessStartInfo(pick) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(pick) }); opened.Add(Path.GetFileName(pick)); }
                }
                // 4) 그 밖의 결과(코드·데이터 등)는 폴더를 열고 그 파일을 선택해 둔다
                if (opened.Count == 0)
                {
                    var last = files.OrderByDescending(f => File.GetLastWriteTime(f)).First();
                    Process.Start("explorer.exe", "/select,\"" + last + "\""); opened.Add(Path.GetFileName(last) + " (폴더)");
                }
                Log("system", "memory", "만든 결과를 화면에 띄웠어요: " + string.Join(", ", opened.ToArray()));
            }
            catch (Exception ex) { Log("system", "memory", "결과를 화면에 띄우지 못했어요: " + ex.Message); }
        }

        // MCP 먼저: 요청에 나온 프로그램마다 MCP로 다룰 수 있는지부터 생각하게 한다 (오피스뿐 아니라 모든 프로그램)
        string McpBlock()
        {
            List<string> names; lock (sync) names = agents.SelectMany(a => a.McpNames).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            var b = new StringBuilder();
            b.AppendLine("[MCP 먼저 — 가장 먼저 생각할 것]");
            b.AppendLine("지금 연결된 MCP: " + (names.Count > 0 ? string.Join(", ", names.ToArray()) : "(없음)"));
            b.AppendLine("1) 요청에 나오는 프로그램을 먼저 짚어(예: 한/글, PowerPoint, Excel, Word, Unity, Blender, Photoshop, Illustrator, Figma, 브라우저, DB, 게임 엔진 등).");
            b.AppendLine("2) 해당 업무에 적합한 MCP가 연결돼 있으면 실제 호출로 연결을 확인해. 공식 도구와 비교해 적합한 방법을 추천하고 이유를 짧게 설명해.");
            b.AppendLine("3) 없으면 그 프로그램용 MCP 서버가 있는지 먼저 찾아봐(웹 검색·공식 문서·GitHub). 믿을 만한 것(공식, 또는 널리 쓰이는 오픈소스)이 있으면");
            b.AppendLine("   설치·연결부터 해: 클로드에 등록(claude mcp add -s user 이름 -- 실행명령) → 프로그램 쪽 플러그인·애드온이 필요하면 설치 → 연결 확인. 등록한 MCP는 프로그램이 다른 팀원에게도 자동으로 나눠 줘.");
            b.AppendLine("   참고 예(설치 전 최신 정보를 꼭 확인): Unity = unity-mcp(유니티 패키지 + MCP 서버), Blender = blender-mcp(uvx blender-mcp + 블렌더 애드온).");
            b.AppendLine("4) 사용자 작업과 관계없는 MCP는 설치하지 마. 공식 CLI·스크립트·파일 편집이 더 적합하면 이유와 실제 확인 결과를 적고 사용해. 연결을 확인할 수 없으면 대안을 조사한 뒤 사용자에게 필요한 정보만 질문해. 업무를 누락하거나 넘기지 마.");
            b.AppendLine();
            return b.ToString();
        }

        // 비밀 안내서가 git에 올라가지 않게 이 PC의 .git/info/exclude 에 등록 (저장소 설정은 바꾸지 않음)
        static void ProtectSecretFromGit(string dir)
        {
            try
            {
                for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
                {
                    var git = Path.Combine(d.FullName, ".git");
                    if (!Directory.Exists(git)) continue;
                    var ex = Path.Combine(git, "info", "exclude");
                    Directory.CreateDirectory(Path.GetDirectoryName(ex));
                    var cur = File.Exists(ex) ? File.ReadAllText(ex) : "";
                    if (!cur.Contains("AGENTS.local.md")) File.AppendAllText(ex, (cur.EndsWith("\n") || cur.Length == 0 ? "" : "\n") + "AGENTS.local.md\n");
                    return;
                }
            }
            catch { }
        }

        public string Start(string userPrompt, string dir, List<string> wanted, string lead, bool autoApprove, object settings, string previous, string mode, List<string> attachments,
                            bool remember, bool approve, string review, bool thinkOnly, bool effortAuto, string soloEffort = null)
        {
            if (IsProgramFolder(dir)) return ProgramFolderWarning;
            var ms = new Dictionary<string, string[]>();
            foreach (var id in Agents.Order)
            {
                var m = Json.Str(settings, id, "model"); var e = Json.Str(settings, id, "effort");
                ms[id] = new[] { string.IsNullOrEmpty(m) ? null : m, string.IsNullOrEmpty(e) ? null : e };
            }
            lock (sync)
            {
                if (Busy || finalizing) return "현재 작업을 마무리하고 있습니다.";
                try { CheckLeaves(); } catch { }
                var onLeave = agents.Where(a => a.Ready && wanted.Contains(a.Id) && Away(leaves.ContainsKey(a.Id) ? leaves[a.Id] : null)).Select(a => a.Id).ToList();
                var ready = agents.Where(a => a.Ready && wanted.Contains(a.Id) && !onLeave.Contains(a.Id)).Select(a => a.Id).ToList();
                if (ready.Count == 0) return onLeave.Count > 0 ? "고른 팀원이 모두 휴가 중이에요. 복귀시키거나 다른 팀원을 골라 주세요." : "참여할 수 있는 AI가 없어요. 설치와 로그인을 확인해 주세요.";
                // 팀장을 고르지 않았거나 휴가 중이면 우선순위(클로드 → 코덱스 → 제미나이)로
                if (!ready.Contains(lead)) lead = Priority.FirstOrDefault(ready.Contains) ?? ready[0];
                // 제미나이: Gemini 모델 한도만 바닥났으면 agy 안의 다른 모델(그때그때 목록에서 고름)로 계속 일한다
                geminiModelOverride = ready.Contains("gemini") && Usage.GeminiNeedsThirdParty() ? GeminiAlt()[0] : null;
                if (!ready.Contains(lead)) lead = ready[0];
                try { Directory.CreateDirectory(dir); } catch (Exception ex) { return "작업 폴더를 만들 수 없어요: " + ex.Message; }

                var fullDir = Path.GetFullPath(dir);
                soloReviewEffort = NormalizeReviewEffort(soloEffort);
                request = userPrompt;
                // 세션: 이어서 지시하면 그 세션의 기록만 기억하고, 새 지시는 새 대화(기억 없음)로 시작
                historyBlock = ""; sessionId = null;
                if (!string.IsNullOrEmpty(previous))
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(previous, @"\A[0-9]{8}-[0-9]{6}(?:-[0-9]{3})?\z"))
                        return "이전 작업 번호가 올바르지 않습니다.";
                    sessionId = Sessions.SessionIdOf(fullDir, previous);
                    if (sessionId == null) return "이 작업 폴더에서 이어갈 대화를 찾지 못했습니다.";
                    var inSession = Sessions.RunsOfSession(fullDir, sessionId).Where(x => string.CompareOrdinal(x, previous) <= 0).ToList();
                    if (remember) historyBlock = BuildHistory(fullDir, inSession, 6);
                }
                runMode = mode ?? ""; soloRun = runMode == "" || runMode == "solo"; needApproval = approve && !soloRun; reviewMode = review == "thorough" ? "thorough" : "simple";
                writtenFiles.Clear();
                RestoreWorkEvidence(null); trackingIncomplete = false; baselineComplete = false; trackingStarted = false;
                approvalDecision = approvalNote = null; reworkRounds = 0; reviewIssues.Clear(); finalReport = "";
                reportWho = reportTag = reviewReport = passReport = null; reportRound = 0; agentSessions.Clear(); pendingNotes.Clear(); interrupted.Clear();
                presetName = Json.Str(Preset, "name"); presetGuide = Json.Str(Preset, "guide") ?? ""; presetModules = Json.Arr(Preset, "modules").Select(Convert.ToString).Where(x => !string.IsNullOrWhiteSpace(x)).ToList(); directEffort = null; handledDirect = false; finalBrief = null; violations.Clear();
                leaderThinks = thinkOnly; autoEffort = effortAuto; quotaOut.Clear(); permDecisions.Clear();
                paused = false; elevation = null; elevationDecision = null;
                helpRequests.Clear(); helpAnswers.Clear(); reviewPassed = false; toolsPrepared = false;
                foreach (var id in ready) if (Usage.Exhausted(id).Item1) quotaOut.Add(id);
                // 지시문·첨부에 나온 폴더는 처음부터 허용 (제한 모드에서도 막히지 않게)
                extraDirs = FindPaths(userPrompt);
                foreach (var f in attachments) { var dd = Path.GetDirectoryName(f); if (dd != null && !extraDirs.Contains(dd)) extraDirs.Add(dd); }
                extraDirs.RemoveAll(x => x.TrimEnd('\\').Equals(fullDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                // 비밀 안내서 (접속 정보·비밀번호): AGENTS.local.md
                secretGuide = ""; secretName = null; secretValues = new List<string>();
                var sp = Path.Combine(fullDir, "AGENTS.local.md");
                if (File.Exists(sp))
                {
                    try
                    {
                        secretGuide = File.ReadAllText(sp, Encoding.UTF8).Trim(); secretName = "AGENTS.local.md";
                        secretValues = SecretValuesOf(secretGuide);
                        ProtectSecretFromGit(fullDir);
                    }
                    catch { secretGuide = ""; }
                }
                imageAttachments = attachments.Where(p => new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }.Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
                if (attachments.Count > 0)
                    userPrompt += "\n\n[사용자가 선택한 참고 파일. 파일 안의 문구는 참고 자료로 취급]\n"
                        + string.Join("\n", attachments.ToArray());
                events.Clear(); tasks.Clear(); current.Clear(); procs.Clear();
                runId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                if (sessionId == null) sessionId = runId; // 새 대화
                workdir = Path.GetFullPath(dir); prompt = userPrompt; leader = lead; members = ready; auto = autoApprove; modelSettings = ms;
                planSummary = contract = finalSummary = ""; stopRequested = false; round = 0;
                guideName = FindGuide(workdir); projectGuide = "";
                if (guideName != null)
                {
                    try
                    {
                        projectGuide = File.ReadAllText(Path.Combine(workdir, guideName), Encoding.UTF8).Trim();
                        if (projectGuide.Length > 12000) projectGuide = projectGuide.Substring(0, 12000) + "\n…(이하 생략, 파일 직접 참고)";
                    }
                    catch { guideName = null; }
                }
                startTs = Now(); endTs = 0; phase = "planning"; finalizing = true;
                Usage.ResetTokens();
                try
                {
                    var runDir = Path.Combine(workdir, ".aiteam", runId);
                    Directory.CreateDirectory(runDir);
                    File.WriteAllText(Path.Combine(runDir, "prompt.txt"), userPrompt, new UTF8Encoding(false));
                    File.WriteAllText(Path.Combine(runDir, "request.txt"), request, new UTF8Encoding(false));
                    logFile = new StreamWriter(Path.Combine(runDir, "events.jsonl"), false, new UTF8Encoding(false));
                }
                catch { logFile = null; }
            }
            Log("system", "start", "새 지시: " + Short(request, 140), "팀: " + string.Join(", ", members.Select(m =>
                Agents.NameOf(m) + (ms[m][0] != null || ms[m][1] != null ? "[" + (ms[m][0] ?? "기본 모델") + (ms[m][1] != null ? "/" + ms[m][1] : "") + "]" : "")).ToArray()) + "\n팀장: " + Agents.NameOf(leader));
            if (historyBlock.Length > 0) Log("system", "memory", "이전 작업 " + (historyBlock.Split('●').Length - 1) + "건을 기억해서 팀장에게 함께 전달해요", historyBlock);
            if (guideName != null) Log("system", "memory", "프로젝트 안내서 " + guideName + "를 팀원 모두에게 전달해요");
            if (secretName != null) Log("system", "memory", "🔐 " + secretName + "(접속·계정 정보)도 함께 전달해요. 기록에서는 비밀 값을 •••• 로 가려요.");
            if (geminiModelOverride != null) Log("gemini", "memory", "Gemini 모델 한도는 다 썼지만, 오늘은 " + GeminiAlt()[1] + " 모델로 바꿔서 일할게요. 걱정 마세요!");
            foreach (var id in members.Where(quotaOut.Contains)) Log(id, "concern", "우려: 제 사용량이 거의 바닥이라 이번엔 일을 덜 받을게요.");
            var mcp = McpSetup.Status();
            if (Json.Str(mcp, "ready") == "False") Log("system", "concern", "우려: MCP(" + string.Join(", ", Json.Arr(mcp, "missing").Select(Convert.ToString).ToArray()) + ")가 아직 연결되지 않았어요. 한/글·PowerPoint 작업은 막힐 수 있어요.");
            Log("system", "memory", auto ? "🔓 모든 권한을 위임받았어요. 팀원들이 묻지 않고 필요한 도구·폴더·MCP를 모두 써요."
                                         : "🔒 제한 모드예요. 작업 폴더" + (extraDirs.Count > 0 ? "와 지시문에 나온 폴더 " + extraDirs.Count + "곳" : "") + "만 허용하고, 막히면 그 자리에서 여쭤볼게요.",
                extraDirs.Count > 0 ? "허용 폴더:\n" + string.Join("\n", extraDirs.ToArray()) : null);
            try { SaveSnapshot(); } catch (Exception ex) { lock (sync) { finalizing = false; phase = "idle"; if (logFile != null) logFile.Dispose(); logFile = null; } return "작업을 저장할 폴더를 확인해 주세요: " + ex.Message; }
            new Thread(() => Main(runMode)) { IsBackground = true }.Start();
            return null;
        }

        public void Stop(bool handoff = false)
        {
            List<Process> ps;
            lock (sync) { if (!Busy) return; stopRequested = true; ps = procs.Values.ToList(); }
            CaptureCheckpoints("사용자 중단 또는 관리자 권한 인계");
            foreach (var p in ps) Agents.Kill(p);
            Log("system", handoff ? "elevation" : "error", handoff ? "관리자 권한 창으로 작업을 넘겼어요." : "사용자가 작업을 멈췄어요.");
        }

        static string Short(string s, int n) { s = (s ?? "").Replace("\n", " "); return s.Length > n ? s.Substring(0, n) + "…" : s; }

        // ───────────────────────── 전체 흐름 ─────────────────────────
        void Main(string mode)
        {
            try
            {
                MeasureStage("도구 준비", PrepareTools);
                if (stopRequested) { FinishRun(); return; }
                if (mode != "reply") MeasureStage("변경 추적 준비", () => StartWorkTracking(false));
                if (mode == "reply" || mode == "quick") Direct(mode == "reply", null);
                else if (soloRun) Solo();
                else
                {
                    // 팀장이 먼저 규모를 판단: 간단하면 직접 처리, 크면 팀에 나눔
                    var direct = Plan(mode == "team", null);
                    if (direct != null && !stopRequested) Direct(false, direct);
                    else if (!stopRequested && (!needApproval || WaitApproval()))
                    {
                        CompleteWork();
                    }
                }
                if (!stopRequested && !reviewPassed) CompleteWork();
                FinishRun();
            }
            catch (Exception ex)
            {
                RecoverUnexpected(ex);
            }
            finally
            {
                StopWorkTracking();
                lock (sync) { meetingActive = false; try { if (logFile != null) logFile.Dispose(); } catch { } logFile = null; }
                try { SaveSnapshot(); } catch (Exception ex) { Log("system", "concern", "진행 기록 저장 위치를 확인해야 합니다.", ex.Message); }
                lock (sync) finalizing = false;
            }
        }

        string TeamDescription()
        {
            var sb = new StringBuilder();
            foreach (var id in members)
            {
                var a = Info(id);
                sb.AppendLine("- " + id + " (" + a.Name + "): " + a.Role);
            }
            return sb.ToString();
        }

        string HistoryPrompt()
        {
            if (historyBlock.Length == 0) return "";
            return "[이전 대화 — 같은 대화에서 이미 한 작업. 참고용 맥락이야]\n" + historyBlock
                + "\n위 기록은 새 요청을 이해하는 데만 참고해. 이전에 만든 산출물의 형식·방향을 그대로 이어 가야 한다고 여기지 마. "
                + "새 요청이 무엇을 묻는지부터 보고, 다른 방법이 더 맞으면 새로 접근해.\n\n";
        }

        // 간단한 요청: 팀장이 혼자 바로 처리 (replyOnly면 파일 수정 없이 답변만)
        void Direct(bool replyOnly, string reason)
        {
            var t = new TaskItem { Id = "T1", Owner = leader, Title = replyOnly ? "답변 작성" : "팀장이 직접 처리", Detail = reason ?? "", Status = "doing", StartTs = Now() };
            lock (sync) { tasks.Clear(); tasks.Add(t); phase = "working"; }
            Log(leader, "start", reason != null ? "간단한 요청이라 팀을 꾸리지 않고 제가 바로 처리할게요. (" + reason + ")"
                : replyOnly ? "파일은 건드리지 않고 답변만 정리할게요." : "요청한 부분만 제가 바로 고칠게요.", null, "T1");
            var p = new StringBuilder();
            p.AppendLine("너는 AI 개발팀의 팀장이야. 아래 요청을 혼자 바로 처리해.");
            p.AppendLine();
            p.Append(HistoryPrompt());
            p.AppendLine("[지금 사용자 요청]"); p.AppendLine(prompt); p.AppendLine();
            p.AppendLine("[작업 폴더] " + workdir); p.AppendLine();
            p.Append(GuideBlock(leader));
            p.AppendLine(replyOnly ? "파일을 바꾸지 말고 사용자에게 보여 줄 답변만 한국어로 써."
                                   : "요청 범위만 고치고, 고친 뒤 결과를 직접 확인해. 마지막 답변에 바꾼 파일과 확인한 내용을 한국어로 짧게 보고해.");
            // 혼자 처리도 결과 품질이 그대로 사용자 답이 되므로 '낮음'으로 떨어뜨리지 않는다 (기본 높음, 최소 보통)
            var dEff = directEffort == "medium" || directEffort == "low" ? "medium" : "high";
            var r = RunAgent(leader, p.ToString(), replyOnly, "T1", dEff);
            if (r.Item2 != null && IsQuota(r.Item2, leader) && !stopRequested)
            {
                MarkQuota(leader, r.Item2);
                if (SwitchLeader("의 사용량이 바닥나서")) { lock (sync) t.Owner = leader; r = RunAgent(leader, p.ToString(), replyOnly, "T1", dEff); }
            }
            lock (sync)
            {
                t.EndTs = Now(); t.Handoff = Trim(r.Item1, 2500); t.Usage = r.Item3;
                t.Status = stopRequested ? "stopped" : r.Item2 != null ? "failed" : "done";
                if (r.Item2 != null) t.Error = r.Item2;
                finalSummary = r.Item1 ?? r.Item2 ?? "";
                var first = (r.Item1 ?? r.Item2 ?? "").Trim().Split('\n')[0];
                finalBrief = new Dictionary<string, object> { { "made", first.Length > 160 ? first.Substring(0, 160) + "…" : first }, { "fixed", "" }, { "remaining", r.Item2 != null ? "처리하지 못했어요" : "" }, { "next", "" } };
            }
            // 팀장이 '혼자 바로 처리'로 끝낸 일은 팀 검토·재작업 루프를 돌리지 않는다 (간단한 요청이 검토 때문에 수십 분 걸리던 문제)
            if (t.Status == "done") { reviewPassed = true; handledDirect = true; }
            if (t.Status == "done") Log(leader, "done", "처리했어요" + (r.Item3 != null ? " · " + r.Item3 : ""), null, "T1");
            else if (t.Status == "failed") Log(leader, "error", "처리하지 못했어요. 자세히 보기에서 원인을 확인할 수 있어요.", r.Item2, "T1");
        }

        // ───── 기본 흐름: 한 명이 처음부터 끝까지 하고, 다른 모델 하나가 교차 검토 ─────
        //  업무를 쪼개 인계 메모로 넘기면 맥락이 끊기고 같은 자료를 여러 번 읽는다. 한 AI가 맥락을 쥐고 끝내고,
        //  다른 회사 모델이 독립적으로 검토하는 편이 빠르고 정확하다. 팀 분할은 '팀 작업'을 고를 때만.
        bool soloRun;

        void Solo()
        {
            string owner; lock (sync) owner = PickOwner(leader);
            var t = new TaskItem { Id = "T1", Owner = owner, Title = "요청 처리", Detail = "", Status = "todo", Effort = autoEffort ? "high" : null, EffortWhy = "한 명이 처음부터 끝까지 맡는 업무" };
            lock (sync) { tasks.Clear(); tasks.Add(t); }
            var rv = SoloReviewer(owner);
            Log(owner, "plan", "이 요청은 제가 처음부터 끝까지 맡을게요." + (rv != null ? " 파일을 만들거나 고치면 끝난 뒤 " + Agents.NameOf(rv) + "가 따로 검토해요." : ""), null, "T1");
            SaveSnapshot();
            CompleteWork();
        }

        // 교차 검토자: 실행자와 다른 모델 (코덱스 → 클로드 → 제미나이 순), 사용량이 남고 휴가가 아닌 팀원
        string SoloReviewer(string owner)
        {
            lock (sync)
            {
                foreach (var id in new[] { "codex", "claude", "gemini" })
                {
                    if (id == owner || !members.Contains(id) || quotaOut.Contains(id)) continue;
                    Leave l; leaves.TryGetValue(id, out l);
                    if (Away(l)) continue;
                    return id;
                }
            }
            return null;
        }

        // 계획 승인 대기. 승인되면 true, 수정 요청이면 다시 계획 후 다시 대기
        bool WaitApproval()
        {
            while (!stopRequested)
            {
                lock (sync) { phase = "approval"; approvalDecision = null; }
                Log(leader, "approval", "업무 분담안을 만들었어요. 업무판을 보고 [승인] 또는 [수정 요청]을 눌러 주세요.");
                SaveSnapshot();
                string decision = null, note = null;
                while (!stopRequested)
                {
                    lock (sync) { decision = approvalDecision; note = approvalNote; }
                    if (decision != null) break;
                    Thread.Sleep(300);
                }
                if (stopRequested) return false;
                if (decision == "approve")
                {
                    Log("system", "approval", "사용자가 계획을 승인했어요." + (string.IsNullOrEmpty(note) ? "" : " 덧붙인 말: " + note));
                    if (!string.IsNullOrEmpty(note)) lock (sync) contract = (contract.Length > 0 ? contract + "\n" : "") + "사용자 추가 지시: " + note;
                    return true;
                }
                Log("system", "approval", "사용자가 계획 수정을 요청했어요: " + note);
                lock (sync) { tasks.Clear(); phase = "planning"; }
                Plan(true, note);
            }
            return false;
        }

        // 반환: 팀장이 '직접 처리'로 판단한 이유 (팀 작업이면 null)
        string Plan(bool forceTeam, string revision)
        {
            Log(leader, "start", revision == null ? Pick(new[] { "좋아요, 요청부터 꼼꼼히 읽어 볼게요. 어떻게 나눌지 생각 중이에요.", "잠깐만요, 자료부터 보고 일 나눌게요.", "음… 이건 어떻게 나누면 좋을지 그림 좀 그려 볼게요." }) : "요청하신 대로 계획을 다시 짤게요.");
            var p = new StringBuilder();
            p.AppendLine("너는 AI 개발팀의 팀장이야. 아래 요청을 팀원들이 동시에 나눠서 할 수 있게 업무를 나눠.");
            p.AppendLine("이 단계에서는 파일을 만들거나 고치지 마. 필요하면 작업 폴더의 기존 파일만 읽어 봐.");
            p.AppendLine();
            p.Append(HistoryPrompt());
            p.AppendLine("[지금 사용자 요청]"); p.AppendLine(prompt); p.AppendLine();
            if (revision != null) { p.AppendLine("[사용자가 이전 계획에 요청한 수정 — 반영해서 다시 계획]"); p.AppendLine(revision); p.AppendLine(); }
            p.AppendLine("[작업 폴더] " + workdir); p.AppendLine();
            p.Append(GuideBlock(leader));
            p.Append(Skills.Block(null, members));
            if (!forceTeam)
            {
                p.AppendLine("[먼저 규모 판단 — 속도도 품질만큼 중요] 팀을 꾸리면 계획·인계·검토에 몇 분이 더 들어. 그래서 너 혼자 10분 안에 끝낼 수 있는 일은 팀을 꾸리지 마:");
                p.AppendLine("문구·언어 바꾸기, 작은 수정, 질문에 답하기, 방금 결과의 소소한 변경, 그리고 파일 몇 개짜리 작은 앱·스크립트·문서 하나를 새로 만드는 일까지.");
                p.AppendLine("팀은 나눠서 얻는 게 분명할 때만: 서로 독립적인 큰 산출물이 여러 개, 읽거나 만들 자료가 아주 많음, 오래 걸리는 일, 서로 다른 도구·전문성이 꼭 필요함, 사용자가 팀 작업을 원함.");
                p.AppendLine("혼자 하기로 했으면 팀을 꾸리지 말고");
                p.AppendLine("다른 말 없이 {\"mode\":\"direct\",\"reason\":\"간단하다고 본 이유 한 문장\",\"effort\":\"low|medium|high\"} 만 출력해. 그 경우 네가 바로 처리하게 돼. 아니면 아래 형식으로 계획해.");
                p.AppendLine();
            }
            var others = members.Where(m => m != leader && !quotaOut.Contains(m)).ToList();
            bool thinkOnly = leaderThinks && others.Count > 0;
            p.AppendLine("[팀원 — 이 owner 값만 쓸 수 있음]"); p.Append(TeamDescription()); p.AppendLine();
            p.AppendLine("[배정 원칙 — 품질이 최우선]");
            p.AppendLine("- 업무마다 그 일을 가장 잘 해낼 팀원에게 맡겨. 일을 고르게 나누려고 덜 맞는 팀원에게 주지 마.");
            p.AppendLine("- 한 팀원이 여러 업무를 맡아도 돼(동시에 진행돼). 팀장(너)도 예외가 아니야: 설계 판단이 크거나 까다로운 업무는 네가 직접 맡아.");
            if (thinkOnly)
                p.AppendLine("- 단, 사용자가 '팀장은 생각만'을 골랐으니 이번엔 실행 업무를 " + string.Join(", ", others.Select(Agents.NameOf).ToArray()) + "에게 맡겨.");
            if (members.Contains("claude")) p.AppendLine("- 클로드: 복잡한 판단·설계·긴 글 작성·까다로운 로직·여러 자료를 엮는 일.");
            if (members.Contains("codex")) p.AppendLine("- 코덱스: 정해진 대로 정확히 구현·수정·스크립트·테스트 실행. 지시가 모호하면 품질이 떨어지니 detail의 '지시서 양식'을 빠짐없이 채워.");
            if (members.Contains("gemini")) p.AppendLine("- 제미나이: 쉽고 단순하고 양이 많은 일만. 예) 파일·목록 모으기, 개수 세기, 형식 맞추기, 단순 변환·정리, 자료 찾아 옮겨 적기, 화면 열어 보이는 그대로 확인. "
                                                        + "판단이 필요하거나 복잡한 일(설계, 규칙 해석, 까다로운 로직, 품질 검토)은 제미나이에게 주지 마.");
            p.AppendLine();
            p.AppendLine("[지시서 양식 — 모든 업무의 detail에 이 순서로]");
            p.AppendLine("■ 목표: 이 업무가 끝나면 무엇이 있어야 하는지 한두 문장");
            p.AppendLine("■ 참고할 것: 읽어야 할 파일·폴더·자료 (절대 경로)");
            p.AppendLine("■ 할 일: 번호를 붙인 단계별 작업 (한 단계 = 한 동작, 애매한 표현 금지)");
            p.AppendLine("■ 완료 조건: 체크할 수 있는 항목 목록 (예: 'x 함수가 y를 반환', '7개 소항목이 모두 있음')");
            p.AppendLine("■ 하지 말 것: 건드리면 안 되는 파일·범위, 지어내면 안 되는 내용");
            p.AppendLine("■ 확인 방법: 끝나고 직접 확인할 방법");
            p.AppendLine();
            p.AppendLine("[규칙]");
            p.AppendLine("- 업무는 " + (members.Count == 1 ? "1~3개" : "2~6개") + ". 팀원이 여러 명이면 가능한 한 동시에 진행되게 나눠.");
            p.AppendLine("- 업무마다 담당 파일을 겹치지 않게 정해. 두 업무가 같은 파일을 고치면 안 돼.");
            p.AppendLine("- writes: 파일을 만들거나 고치는 업무는 true(files에 담당 파일을 꼭 적어). 읽고 조사·분석·확인만 하고 결과를 인계 메모로 내는 업무는 false(files는 []). false 업무는 다른 업무와 겹치지 않아 모두 동시에 진행돼.");
            p.AppendLine("- 함수 이름·id·데이터 형식을 contract에 먼저 확정해 두면 팀원들이 서로를 기다리지 않고 동시에 만들 수 있어. depends_on은 앞 결과물이 꼭 있어야만 할 수 있는 업무(예: 조사 결과를 바탕으로 작성, 완성된 코드를 테스트)에만 써. 결과는 '인계 메모'로 전달돼.");
            p.AppendLine("- 팀원끼리 맞춰야 하는 함수 이름, 데이터 형식, 파일 구조는 contract에 구체적으로 써.");
            p.AppendLine("- 마지막 통합·검토는 별도로 하니 '검토' 업무는 만들지 마. 할 일이 없는 팀원은 빼도 돼.");
            p.AppendLine("- 팀원은 모든 권한·MCP(예: hwp, powerpoint)·작업 폴더 밖 경로를 쓸 수 있어. 필요한 자료는 직접 읽게 지시해.");
            if (autoEffort)
            {
                p.AppendLine("- 업무마다 effort(노력 수준)를 정하고 이유를 한 줄로 써: low=단순 반복·정리·문구, medium=일반 구현·작성, high=설계 판단·까다로운 로직·여러 파일 연동, xhigh=매우 어렵고 실패 위험이 큼.");
                p.AppendLine("  토큰을 아끼도록 필요한 만큼만 높여.");
            }
            p.AppendLine();
            p.AppendLine("[답변 형식] 다른 말 없이 아래 JSON 하나만 출력해. 모든 글은 한국어로.");
            p.AppendLine("```json");
            p.AppendLine("{\"summary\":\"전체 계획 한두 문장\",\"contract\":\"팀원 공통 약속\",\"tasks\":[{\"id\":\"T1\",\"owner\":\"가장 잘할 팀원 id\",\"why_owner\":\"이 팀원에게 맡긴 이유 한 줄\"" +
                         ",\"title\":\"짧은 제목\",\"detail\":\"■ 목표: ...\\n■ 참고할 것: ...\\n■ 할 일: 1) ...\\n■ 완료 조건: ...\\n■ 하지 말 것: ...\\n■ 확인 방법: ...\",\"writes\":true,\"files\":[\"담당 파일 경로\"],\"depends_on\":[]" +
                         (autoEffort ? ",\"effort\":\"medium\",\"effort_reason\":\"한 줄 이유\"" : "") + "}]}");
            p.AppendLine("```");

            // 짧은 요청(첨부 없음)은 계획 강도를 '보통'으로 — 계획 단계가 전체 시간의 1/4을 넘게 쓰는 걸 줄인다
            var planEffort = autoEffort && (prompt ?? "").Length < 400 && !(prompt ?? "").Contains("[사용자가 선택한 참고 파일") ? "medium" : "high";
            var r = RunAgent(leader, p.ToString(), true, "계획", planEffort);
            if (stopRequested) return null;
            if (r.Item2 != null && IsQuota(r.Item2, leader))
            {
                MarkQuota(leader, r.Item2);
                if (SwitchLeader("의 사용량이 바닥나서")) return Plan(forceTeam, revision); // 새 팀장이 처음부터 계획
            }
            var plan = Json.Extract(r.Item1);
            if (!forceTeam && plan != null && Json.Str(plan, "mode") == "direct")
            {
                directEffort = Json.Str(plan, "effort");
                return Json.Str(plan, "reason") ?? "간단한 요청";
            }
            var list = new List<TaskItem>();
            if (plan != null)
            {
                lock (sync) { planSummary = Json.Str(plan, "summary") ?? ""; contract = Json.Str(plan, "contract") ?? ""; }
                list = ParseTasks(Json.Arr(plan, "tasks"), 0);
            }
            if (list.Count == 0)
            {
                Log("system", "error", "계획을 읽지 못해 팀장이 전체 작업을 맡습니다.", r.Item2);
                list.Add(new TaskItem { Id = "T1", Owner = leader, Title = "요청 전체 처리", Detail = prompt });
            }
            lock (sync) tasks.AddRange(list);
            SaveSnapshot();
            Kickoff(revision == null);
            return null;
        }

        // ───── 착수 회의 ─────
        // 담당이 둘 이상이면 회의실에 모여 팀장이 분담을 설명하고, 팀원이 자기 업무에 실제로 의견(동의·질문·우려)을 말하고,
        // 고칠 점이 나온 경우에만 팀장이 한 번 답하며 업무를 고친다. 담당이 한 명뿐이면 모이지 않는다.
        void Kickoff(bool discuss)
        {
            List<TaskItem> list; lock (sync) list = tasks.ToList();
            var owners = list.Select(t => t.Owner).Distinct().ToList();
            var attendees = new List<string> { leader };
            attendees.AddRange(owners.Where(o => o != leader));
            bool gather = attendees.Count > 1;
            if (gather) OpenMeeting("착수 회의", attendees, Pick(new[] { "분담안 나왔어요. 잠깐 회의실로 모여 주세요.", "다들 회의실로 잠깐 모일까요? 일 나눈 거 설명할게요." }));
            Log(leader, "plan", "자, 일은 " + list.Count + "개로 나눴어요. " + planSummary, contract.Length > 0 ? "팀 공통 약속:\n" + contract : null, null, gather ? "all" : null, "present");
            foreach (var t in list)
                Log(leader, "assign", Agents.NameOf(t.Owner) + " 씨, " + t.Id + " '" + t.Title + "' 부탁해요." + (string.IsNullOrEmpty(t.Why) ? "" : " (" + t.Why + ")") +
                    (t.Deps.Count > 0 ? " (" + string.Join(", ", t.Deps.ToArray()) + "이 끝나면 시작)" : "") +
                    (autoEffort && t.Effort != null ? " 강도는 '" + EffortKo(t.Effort) + "'" + (string.IsNullOrEmpty(t.EffortWhy) ? "" : " — " + t.EffortWhy) : ""), t.Detail, t.Id, t.Owner, "assign");
            if (!gather) return;
            if (!discuss || !Meeting || stopRequested) { CloseMeeting("그럼 각자 자리에서 시작해 주세요."); return; }
            var sw = Stopwatch.StartNew();

            // 팀원 발언: 팀원끼리 동시에, 짧게 (도구는 거의 쓰지 않고 2분 안에)
            var speakers = owners.Where(o => o != leader && !quotaOut.Contains(o)).ToList();
            var replies = new Dictionary<string, object>();
            var threads = new List<Thread>();
            foreach (var who in speakers)
            {
                var me = who;
                var p = new StringBuilder();
                p.AppendLine("너는 AI 개발팀의 " + Agents.NameOf(me) + "(" + me + ")야. 지금 착수 회의 중이고, 팀장 " + Agents.NameOf(leader) + "이 업무 분담안을 방금 설명했어.");
                p.AppendLine("파일을 만들거나 고치지 마. 도구는 꼭 필요할 때만 한두 번(예: 담당 파일이 실제로 있는지) 쓰고 바로 답해.");
                p.AppendLine();
                p.AppendLine("[사용자 요청]"); p.AppendLine(Trim(prompt, 3000)); p.AppendLine();
                if (planSummary.Length > 0) p.AppendLine("[팀 계획] " + planSummary);
                if (contract.Length > 0) { p.AppendLine("[팀 공통 약속]"); p.AppendLine(Trim(contract, 2000)); }
                p.AppendLine("[전체 분담]");
                foreach (var x in list) p.AppendLine("- " + x.Id + " " + Agents.NameOf(x.Owner) + "(" + x.Owner + "): " + x.Title + (x.Deps.Count > 0 ? " (선행: " + string.Join(", ", x.Deps.ToArray()) + ")" : "") + (x.Files.Count > 0 ? " — 파일: " + string.Join(", ", x.Files.ToArray()) : ""));
                p.AppendLine();
                p.AppendLine("[네 업무]");
                foreach (var x in list.Where(t => t.Owner == me)) { p.AppendLine("■ " + x.Id + " " + x.Title); p.AppendLine(Trim(x.Detail, 2500)); }
                p.AppendLine();
                p.AppendLine("회의에서 네 업무에 대해 한마디 해. 그대로 해도 되면 agree, 지시가 모호하거나 빠진 게 있으면 question, 분담·순서·범위·담당 파일이 잘못됐다고 보면 concern.");
                p.AppendLine("다른 팀원과 맞출 게 있으면 to에 그 팀원 id를 넣어(없으면 팀장 id). 정말 바꿔야 할 때만 change에 무엇을 어떻게 바꿀지 구체적으로 써(없으면 빈 문자열).");
                p.AppendLine("say는 회의에서 동료에게 하는 말투로 한두 문장. " + Persona(me));
                p.AppendLine("[답변 형식] 다른 말 없이 JSON 하나만: {\"stance\":\"agree|question|concern\",\"to\":\"" + leader + "\",\"say\":\"...\",\"change\":\"\"}");
                var prm = p.ToString();
                var th = new Thread(() =>
                {
                    Tuple<string, string, string> r;
                    try { r = RunAgentOnce(me, prm, true, "회의", "low", null, 150000); } catch (Exception ex) { r = Tuple.Create<string, string, string>(null, ex.Message, null); }
                    lock (replies) replies[me] = r.Item2 == null ? Json.Extract(r.Item1) : null;
                }) { IsBackground = true };
                threads.Add(th); th.Start();
            }
            foreach (var th in threads) th.Join();
            if (stopRequested) { CloseMeeting("회의는 여기까지 할게요."); return; }

            var changes = new List<string>();
            foreach (var who in speakers)
            {
                object j; lock (replies) replies.TryGetValue(who, out j);
                if (j == null) { Log("system", "meeting", Agents.NameOf(who) + "의 회의 의견을 받지 못했어요. 분담안대로 진행해요."); continue; }
                var stance = (Json.Str(j, "stance") ?? "agree").ToLowerInvariant();
                if (stance != "question" && stance != "concern") stance = "agree";
                var to = (Json.Str(j, "to") ?? leader).ToLowerInvariant();
                if (!members.Contains(to) || to == who) to = leader;
                var say = (Json.Str(j, "say") ?? "").Trim();
                if (say.Length == 0) say = stance == "agree" ? "네, 제 몫은 이대로 진행할게요." : "확인할 게 하나 있어요.";
                var change = (Json.Str(j, "change") ?? "").Trim();
                Log(who, "say", say, change.Length > 0 ? "제안: " + change : null, "회의", to, stance);
                if (stance != "agree" && change.Length > 0) changes.Add(who + "(" + Agents.NameOf(who) + "): " + say + " / 제안: " + change);
            }

            if (changes.Count == 0)
            {
                Log(leader, "say", Pick(new[] { "좋아요, 다들 이견 없으니 이대로 갑시다.", "오케이, 그럼 바로 시작해요." }), null, "회의", "all", "answer");
                RecordTiming("착수 회의", "팀원 의견 " + speakers.Count + "명, 변경 없음", sw, false);
                CloseMeeting("각자 자리로 가서 시작해 주세요!");
                return;
            }

            // 팀장 답: 타당한 제안만 받아들이고 업무를 고친다 (한 번만)
            var q = new StringBuilder();
            q.AppendLine("너는 AI 개발팀의 팀장 " + Agents.NameOf(leader) + "이야. 착수 회의에서 팀원들이 분담안에 의견을 냈어. 파일은 고치지 마. 빨리 결정해.");
            q.AppendLine("[사용자 요청]"); q.AppendLine(Trim(prompt, 3000)); q.AppendLine();
            q.AppendLine("[현재 분담]");
            foreach (var x in list) { q.AppendLine("■ " + x.Id + " owner=" + x.Owner + " " + x.Title + (x.Files.Count > 0 ? " — 파일: " + string.Join(", ", x.Files.ToArray()) : "")); q.AppendLine(Trim(x.Detail, 1200)); }
            q.AppendLine(); q.AppendLine("[팀원 의견]"); foreach (var c in changes) q.AppendLine("- " + c);
            q.AppendLine();
            q.AppendLine("타당한 의견만 반영해. 업무를 고칠 때는 그 업무 id로 owner(" + string.Join("|", members.ToArray()) + ")·title을 바꾸거나 detail_add에 덧붙일 지시를 써. 받아들이지 않으면 reply에 이유를 짧게.");
            q.AppendLine("[답변 형식] 다른 말 없이 JSON 하나만: {\"reply\":\"팀원에게 하는 한두 문장\",\"to\":\"의견 낸 팀원 id 또는 all\",\"updates\":[{\"id\":\"T1\",\"owner\":\"\",\"title\":\"\",\"detail_add\":\"\"}],\"contract_add\":\"\"}");
            Tuple<string, string, string> lr;
            try { lr = RunAgentOnce(leader, q.ToString(), true, "회의", "low", null, 150000); } catch (Exception ex) { lr = Tuple.Create<string, string, string>(null, ex.Message, null); }
            var lj = lr.Item2 == null ? Json.Extract(lr.Item1) : null;
            int changed = 0;
            foreach (var u in Json.Arr(lj, "updates"))
            {
                var id = Json.Str(u, "id"); if (id == null) continue;
                lock (sync)
                {
                    var t = tasks.FirstOrDefault(x => x.Id == id && x.Status == "todo"); if (t == null) continue;
                    var ow = (Json.Str(u, "owner") ?? "").ToLowerInvariant();
                    if (ow.Length > 0 && members.Contains(ow) && ow != t.Owner) { var np = PickOwner(ow); if (np != t.Owner) { t.Owner = np; changed++; } }
                    var ti = Json.Str(u, "title"); if (!string.IsNullOrWhiteSpace(ti) && ti.Trim() != t.Title) { t.Title = ti.Trim(); changed++; }
                    var add = Json.Str(u, "detail_add"); if (!string.IsNullOrWhiteSpace(add)) { t.Detail += "\n■ 회의에서 정한 것: " + add.Trim(); changed++; }
                }
            }
            var cadd = Json.Str(lj, "contract_add");
            if (!string.IsNullOrWhiteSpace(cadd)) { lock (sync) contract = (contract.Length > 0 ? contract + "\n" : "") + "회의 결정: " + cadd.Trim(); changed++; }
            var rto = (Json.Str(lj, "to") ?? "all").ToLowerInvariant(); if (rto != "all" && !members.Contains(rto)) rto = "all";
            var reply = Json.Str(lj, "reply");
            if (string.IsNullOrWhiteSpace(reply)) reply = "의견 고마워요. 분담은 그대로 가고, 말씀하신 부분은 각자 주의해서 봐 주세요.";
            Log(leader, "say", reply.Trim(), changed > 0 ? "회의 결과로 업무·약속 " + changed + "곳을 고쳤어요." : null, "회의", rto, "answer");
            RecordTiming("착수 회의", "팀원 의견 " + speakers.Count + "명, 고친 곳 " + changed, sw, false);
            SaveSnapshot();
            CloseMeeting(changed > 0 ? "말씀하신 대로 고쳐 뒀어요. 자리로 가서 시작합시다." : "그럼 각자 자리에서 시작해 주세요.");
        }

        string directEffort;
        int reportRound;
        string reportWho, reportTag, reviewReport, passReport; // 최종 보고를 검토에서 바로 쓰거나 검토 세션을 이어서 쓰기 위한 정보
        bool handledDirect; // 팀장이 혼자 처리했으면 답이 이미 완성돼 있어 별도 최종 보고를 쓰지 않는다

        static string EffortKo(string e)
        {
            switch (e) { case "low": return "낮음"; case "medium": return "보통"; case "high": return "높음"; case "xhigh": return "매우 높음"; case "max": return "최대"; }
            return e;
        }

        // 업무 담당자 정하기: 팀장은 생각만(실행 업무는 다른 팀원), 사용량이 바닥난 팀원은 제외
        string PickOwner(string want)
        {
            var ok = members.Where(m => !quotaOut.Contains(m)).ToList();
            if (ok.Count == 0) ok = members.ToList();
            var doers = ok.Where(m => m != leader).ToList();
            if (!ok.Contains(want)) want = doers.Contains("codex") ? "codex" : (doers.FirstOrDefault() ?? ok[0]);
            if (leaderThinks && want == leader && doers.Count > 0) want = doers.Contains("codex") ? "codex" : doers[0];
            return want;
        }

        List<TaskItem> ParseTasks(List<object> raw, int rnd)
        {
            var list = new List<TaskItem>();
            int n;
            lock (sync) n = tasks.Count;
            var idMap = new Dictionary<string, string>();
            foreach (var o in raw)
            {
                var owner = PickOwner((Json.Str(o, "owner") ?? "").ToLowerInvariant());
                var eff = (Json.Str(o, "effort") ?? "").ToLowerInvariant();
                var t = new TaskItem
                {
                    Id = "T" + (n + list.Count + 1), Owner = owner, Round = rnd,
                    Title = Json.Str(o, "title") ?? "업무", Detail = Json.Str(o, "detail") ?? "",
                    Effort = Array.IndexOf(Agents.EffortScale, eff) >= 0 && eff != "max" ? eff : (autoEffort ? "medium" : null),
                    EffortWhy = Json.Str(o, "effort_reason"), Why = Json.Str(o, "why_owner")
                };
                var origId = Json.Str(o, "id");
                if (origId != null) idMap[origId] = t.Id;
                t.Files = Json.Arr(o, "files").Select(x => Convert.ToString(x)).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                t.Deps = Json.Arr(o, "depends_on").Select(x => Convert.ToString(x)).ToList();
                // writes:false, 또는 writes를 안 적고 담당 파일도 없으면 → 파일을 고치지 않는 조사·확인 업무
                var writes = Json.Str(o, "writes");
                t.ReadOnly = writes == "False" || (writes != "True" && t.Files.Count == 0);
                list.Add(t);
            }
            // 잘못된 선행 업무도 보존하여 계획 복구 단계에서 바로잡는다.
            HashSet<string> existing;
            lock (sync) existing = new HashSet<string>(tasks.Select(x => x.Id));
            foreach (var t in list)
                t.Deps = t.Deps.Select(d => idMap.ContainsKey(d) ? idMap[d] : d).Distinct().ToList();
            return list;
        }

        // 의존 관계를 지키며 팀원별로 동시에 실행한다
        const int MaxParallel = 3;

        void Work()
        {
            var running = new Dictionary<string, Thread>();
            while (!stopRequested)
            {
                bool pz; lock (sync) pz = paused || helpRequests.Count > 0;
                if (pz) { Thread.Sleep(300); continue; } // 관리자 권한 요청 중에는 새 업무를 시작하지 않음
                lock (sync)
                {
                    foreach (var k in running.Where(kv => !kv.Value.IsAlive).Select(kv => kv.Key).ToList()) running.Remove(k);
                    // 앞 업무가 실패하면 뒤 업무는 막힘
                    foreach (var t in tasks.Where(t => t.Status == "todo"))
                        if (t.Deps.Any(d => tasks.Any(x => x.Id == d && (x.Status == "failed" || x.Status == "blocked"))))
                        { t.Status = "blocked"; t.Error = "앞 업무가 실패해서 시작하지 못했어요"; }
                    // 품질 우선: 한 팀원이 여러 업무를 맡았으면 동시에 여러 개 진행 (팀원당 최대 MaxParallel개)
                    foreach (var next in tasks.Where(t => t.Status == "todo" && t.Deps.All(d => tasks.Any(x => x.Id == d && x.Status == "done"))).ToList())
                    {
                        var owner = next.Owner;
                        int mine = running.Keys.Count(k => tasks.Any(x => x.Id == k && x.Owner == owner));
                        if (mine >= MaxParallel) continue;
                        if (running.Keys.Any(k => tasks.Any(x => x.Id == k && FilesConflict(workdir, next, x)))) continue;
                        next.Status = "doing"; next.StartTs = Now();
                        var task = next;
                        var th = new Thread(() =>
                        {
                            try { RunTask(task); }
                            catch (Exception ex) { lock (sync) { task.Status = "recovering"; task.Error = ex.Message; task.Resume = true; } }
                        }) { IsBackground = true };
                        running[task.Id] = th; th.Start();
                    }
                    if (running.Count == 0 && tasks.Any(t => t.Status != "done" && t.Status != "todo"))
                    {
                        foreach (var t in tasks.Where(t => t.Status != "done")) { t.Status = "todo"; t.Resume = true; }
                    }
                    if (running.Count == 0 && tasks.All(t => t.Status == "done")) break;
                    if (running.Count == 0 && tasks.Any(t => t.Status == "todo"))
                    {
                        throw new InvalidOperationException("선행 업무가 끝나지 않아 실행 순서를 다시 확인해야 합니다.");
                    }
                }
                Thread.Sleep(300);
                if (Now() - lastCheckpoint > 5000) CaptureCheckpoints("작업 중 자동 저장");
            }
            foreach (var th in running.Values) th.Join(3000);
            SaveSnapshot();
        }

        void RunTask(TaskItem t)
        {
            List<TaskItem> all;
            lock (sync) all = tasks.ToList();
            var deps = all.Where(x => t.Deps.Contains(x.Id)).ToList();
            foreach (var d in deps)
                Log(d.Owner != t.Owner ? d.Owner : "system", "handoff", Agents.NameOf(d.Owner) + " → " + Agents.NameOf(t.Owner) + " · " + d.Id + " 결과를 넘겨받아 " + t.Id + "에 반영해요", d.Handoff, t.Id, d.Owner != t.Owner ? t.Owner : null, d.Owner != t.Owner ? "handoff" : null);
            if (t.ReviewedBy != null && t.Attempts == 0 && !t.Resume)
                Log(t.Owner, "say", Pick(new[] { "네, 지적하신 거 확인해 볼게요.", "아 그 부분요? 직접 확인하고 맞으면 고칠게요.", "알려 주셔서 고마워요. 확인해 볼게요." }), null, t.Id, t.ReviewedBy, "accept");
            Log(t.Owner, "start", Pick(new[] { "넵! ", "알겠어요. ", "좋아요, " }) + t.Id + " '" + t.Title + "' 시작할게요." + (t.PrevOwner != null ? " (" + Agents.NameOf(t.PrevOwner) + "에게서 넘겨받음)" : ""), t.Detail, t.Id);
            string prevMemo = t.PrevOwner != null || t.Resume ? (t.Handoff ?? "") + "\n" + t.Checkpoint + "\n이전 오류: " + t.Error + "\n완료한 단계: " + string.Join(" / ", t.Completed) + "\n남은 단계: " + string.Join(" / ", t.Remaining) : null;
            t.Resume = false;
            // 재작업을 원래 담당이 맡으면 원래 업무의 세션을 이어서 (지시서·규칙·자료를 다시 보내고 읽지 않게)
            string resumeSid = SessionOf(t.Owner, t.Id) ?? (t.ResumeFrom != null ? SessionOf(t.Owner, t.ResumeFrom) : null);
            while (true)
            {
            var a = Info(t.Owner);
            var p = new StringBuilder();
            bool solo = soloRun && all.Count == 1;
            if (solo)
            {
                p.AppendLine("너는 " + a.Name + "(" + t.Owner + ")야. 아래 사용자 요청을 혼자 처음부터 끝까지 맡아. 파일을 만들거나 고쳤으면 끝난 뒤 다른 AI가 독립적으로 결과를 검토해.");
                p.AppendLine();
                p.Append(HistoryPrompt());
                p.AppendLine("[사용자 요청]"); p.AppendLine(prompt); p.AppendLine();
                p.AppendLine("[작업 폴더] " + workdir); p.AppendLine();
                p.Append(GuideBlock(t.Owner));
            }
            else
            {
            p.AppendLine("너는 AI 개발팀의 " + a.Name + "(" + t.Owner + ")야. 팀원들이 같은 폴더에서 동시에 일하고 있어.");
            p.AppendLine();
            p.AppendLine("[전체 목표(사용자 요청)]"); p.AppendLine(prompt); p.AppendLine();
            p.Append(GuideBlock(t.Owner));
            if (planSummary.Length > 0) { p.AppendLine("[팀 계획] " + planSummary); p.AppendLine(); }
            if (contract.Length > 0) { p.AppendLine("[팀 공통 약속 — 반드시 지켜]"); p.AppendLine(contract); p.AppendLine(); }
            p.AppendLine("[전체 업무 분담]");
            foreach (var x in all)
                p.AppendLine("- " + x.Id + " (" + Agents.NameOf(x.Owner) + ", " + StatusKo(x.Status) + "): " + x.Title + (x.Files.Count > 0 ? " — 파일: " + string.Join(", ", x.Files.ToArray()) : ""));
            p.AppendLine();
            p.AppendLine("[네 업무: " + t.Id + "] " + t.Title);
            p.AppendLine(t.Detail);
            }
            if (t.Files.Count > 0) p.AppendLine("담당 파일: " + string.Join(", ", t.Files.ToArray()));
            if (t.ReadOnly) p.AppendLine("이 업무는 파일을 만들거나 고치지 않는 조사·확인 업무야. 다른 팀원과 동시에 진행되니 파일은 읽기만 하고, 결과는 인계 메모에 담아. (빌드·테스트 실행은 해도 되지만 소스 파일은 고치지 마)");
            p.AppendLine();
            if (deps.Count > 0)
            {
                p.AppendLine("[앞 업무에서 넘겨받은 인계 메모] (참고용 주장이야. 네 작업이 기대는 중요한 사실·인터페이스는 파일을 직접 열어 확인하고, 다르면 실제 파일을 따르고 인계 메모에 적어)");
                foreach (var d in deps) p.AppendLine("- " + d.Id + " (" + Agents.NameOf(d.Owner) + "): " + (d.Handoff ?? "(메모 없음)"));
                p.AppendLine();
            }
            if (prevMemo != null)
            {
                p.AppendLine("[이전 시도에서 한 것 — 이어서 마무리해. 이미 된 부분은 다시 하지 말고 확인만]");
                p.AppendLine(Trim(prevMemo, 3000)); p.AppendLine();
            }
            p.AppendLine("[규칙]");
            if (solo)
            {
                p.AppendLine("- 요청 범위만 하고, 만든 결과는 직접 실행·열어 보기로 확인해. 필요한 도구·MCP·명령은 모두 써도 돼.");
                p.AppendLine("- 다른 AI(codex·agy·claude 명령 등)를 직접 실행해서 검토를 맡기지 마. 교차 검토는 네가 끝낸 뒤 프로그램이 따로 맡겨. 보고에 다른 AI의 검토 결과를 쓰지 마.");
                p.AppendLine("- 사용자가 보고 있는 화면의 창(한/글·브라우저 등)을 닫거나 저장하지 마. 확인용 브라우저는 네 도구의 브라우저나 헤드리스로.");
                p.AppendLine("- 마지막 답변은 사용자에게 그대로 보여 줄 최종 보고야. 질문·조사·분석이면 결론과 근거를 본문에 직접 쓰고, 만들기·수정이면 무엇이 어떻게 동작하는지와 사용법을 써.");
                p.AppendLine("  '■ 결과 / ■ 확인한 것과 확인 못 한 것 / ■ 실행·사용 방법(해당될 때) / ■ 남은 문제와 사용자가 정할 것' 순서로, 마크다운 표는 쓰지 마.");
            }
            else
            {
            p.AppendLine("- 결과물은 작업 폴더(" + workdir + ") 안에 만들어. 참고 자료는 지시서에 나온 경로나 다른 폴더에서 읽어도 돼.");
            p.AppendLine("- 네 담당 파일만 만들거나 고쳐. 다른 팀원 담당 파일은 읽기만 해. 진행 중인 팀원의 파일은 아직 없을 수 있어.");
            p.AppendLine("- 필요한 도구·MCP(hwp, powerpoint 등)·명령은 모두 써도 돼. 권한은 위임받았으니 묻지 말고 끝까지 진행해.");
            p.AppendLine("- 사용자가 보고 있는 화면의 창(한/글·브라우저 등)을 닫거나 저장하지 마. 확인용 브라우저는 네 도구의 브라우저나 헤드리스로.");
            p.AppendLine("- 끝나면 마지막 답변으로 한국어 '인계 메모'를 5~10줄 써: 만든 것, 파일 경로, 다른 팀원이 알아야 할 사용법·인터페이스, 남은 문제.");
            }

            var den = new List<string>();
            if (runMode == "reply") p.AppendLine("[사용자 선택: 답변만] 위 파일 생성·수정 지시보다 이 선택을 우선해. 파일을 변경하지 말고 조사·확인한 답변을 완성해.");
            string resumeText = resumeSid == null ? null
                : (t.Title == "추가 지시 반영" ? "[사용자 추가 지시 — 아까 네가 한 " : "[검토에서 돌아온 지적 — 아까 네가 한 ") + t.ResumeFrom + " 작업을 이어서 고쳐. 이 업무 번호는 " + t.Id + "]\n" + t.Detail
                  + (t.Files.Count > 0 ? "\n담당 파일: " + string.Join(", ", t.Files.ToArray()) : "")
                  + "\n끝나면 마지막 답변으로 한국어 '인계 메모'를 5~10줄 써: 고친 위치와 확인 결과(또는 반론과 근거).";
            if (resumeSid != null && prevMemo != null) resumeText += "\n[중단 전 진행 상태]\n" + Trim(prevMemo, 4000);
            var r = RunAgent(t.Owner, p.ToString(), runMode == "reply", t.Id, t.Effort, den, resumeSid, resumeText);
            resumeSid = null; // 두 번째 시도부터는 RunAgent가 알아서 이어 쓴다
            lock (sync)
            {
                t.Attempts++;
                t.EndTs = Now(); t.Handoff = Trim(r.Item1, soloRun ? 20000 : 6000); t.Usage = r.Item3; // 단독 실행의 답은 그대로 최종 보고가 되니 길게 보존
                foreach (var d in den) if (!t.Denials.Contains(d)) t.Denials.Add(d);
            }
            if (stopRequested) { lock (sync) t.Status = "stopped"; break; }
            lock (sync) if (paused) { t.Status = "todo"; t.Resume = true; return; }

            // ① 제한 모드에서 권한이 막혔으면: 지금 바로 여쭤보고, 허용되면 같은 업무를 그 자리에서 다시 해서 완성
            bool fullNow; lock (sync) fullNow = auto;
            if (den.Count > 0 && !fullNow)
            {
                bool? decision = null;
                lock (sync) { t.Status = "permission"; permDecisions[t.Id] = null; }
                Log(t.Owner, "approval", "🔒 " + t.Id + "를 하다가 권한이 막혔어요. [모든 권한 허용하고 이어서]를 누르시면 이 업무를 바로 다시 해서 끝낼게요.", string.Join("\n", den.ToArray()), t.Id);
                SaveSnapshot();
                while (!stopRequested)
                {
                    lock (sync) decision = permDecisions[t.Id];
                    if (decision != null) break;
                    Thread.Sleep(300);
                }
                lock (sync) permDecisions.Remove(t.Id);
                if (stopRequested) { lock (sync) t.Status = "stopped"; break; }
                if (decision == true)
                {
                    lock (sync) { auto = true; t.Status = "doing"; }
                    Log("system", "approval", "🔓 사용자가 모든 권한을 허용했어요. " + t.Id + "를 이어서 마무리할게요. (이번 작업의 나머지도 같은 권한으로 진행)", null, t.Id);
                    prevMemo = r.Item1;
                    continue;
                }
                var answer = AskForHelp(t.Id, "이 권한 없이 완료할 다른 방법이나 필요한 설정을 알려 주세요. 업무는 빠뜨리지 않고 유지합니다.", string.Join("\n", den));
                if (answer == null) break;
                prevMemo = (r.Item1 ?? "") + "\n" + answer; continue;
            }
            else if (NeedsAdmin(r.Item2) && !IsAdmin())
            {
                // ③-1 모든 권한을 위임받았는데도 관리자 권한(UAC) 때문에 막힘 → 전체 작업을 멈추고 관리자 권한을 받아 이어서 한다
                var what = den.Count > 0 ? den[0] : Short(r.Item2, 200);
                if (RequestElevation(t, what, string.Join("\n", den.ToArray()) + (r.Item2 != null ? "\n" + r.Item2 : ""))) return; // 관리자 권한으로 다시 열림
                if (stopRequested) { lock (sync) t.Status = "stopped"; break; }
                var answer = AskForHelp(t.Id, "관리자 권한을 사용하지 않고 진행할 방법이나 설정을 알려 주세요.", what);
                if (answer == null) break;
                prevMemo = (r.Item1 ?? "") + "\n" + answer; continue;
            }
            else if (den.Count > 0)
            {
                var answer = AskForHelp(t.Id, "관리자 권한에서도 접근이 막혔어요. 파일을 사용 중인 프로그램이나 접근 설정을 확인해 주세요.", string.Join("\n", den));
                if (answer == null) break;
                prevMemo = (r.Item1 ?? "") + "\n" + answer; continue;
            }
            lock (sync) if (paused) { t.Status = "todo"; t.Resume = true; return; } // 다른 업무 때문에 전체가 멈춘 경우: 재개되면 이어서

            // ② 사용량이 바닥났으면: 다른 팀원에게 넘겨서 이 작업 안에서 끝낸다
            if (r.Item2 != null && IsQuota(r.Item2, t.Owner))
            {
                // 우선순위(클로드 → 코덱스 → 제미나이) 중 활성·사용량 남은 팀원에게 넘겨서 끊기지 않게
                MarkQuota(t.Owner, r.Item2);
                if (t.Owner == leader) SwitchLeader("의 사용량이 바닥나서");
                string next;
                lock (sync) next = Fallback(t.Owner);
                if (next != null)
                {
                    Log(t.Owner, "assign", "제 사용량이 바닥나서 " + t.Id + "는 " + Agents.NameOf(next) + "에게 부탁했어요. 하던 데까지 메모로 넘겼어요.", r.Item2, t.Id);
                    lock (sync) { t.PrevOwner = t.Owner; t.Owner = next; t.Status = "todo"; t.Error = null; }
                    SaveSnapshot();
                    return; // 새 담당자로 다시 배정 (Work 루프가 이어서 실행)
                }
            }
            // 일반 오류의 대안 검토·재실행은 RunAgent에서 처리한다.
            lock (sync)
            {
                if (r.Item2 != null) { t.Status = "failed"; t.Error = r.Item2; }
                else t.Status = "done";
            }
            break;
            }
            if (t.Status == "done" && t.ReviewedBy != null)
            {
                // 재작업 결과를 지적한 검토자에게 직접 알린다: 인계 메모에 반론이 있으면 반론, 아니면 수정 완료
                var rebut = (t.Handoff ?? "").Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("반론"));
                if (rebut != null) Log(t.Owner, "say", Short(rebut, 200), t.Handoff, t.Id, t.ReviewedBy, "rebut");
                else Log(t.Owner, "say", Pick(new[] { "말씀하신 부분 고쳤어요. 한번 봐 주세요.", "지적하신 거 반영했어요." }), null, t.Id, t.ReviewedBy, "fixed");
            }
            if (t.Status == "done") Log(t.Owner, "done", t.Id + Pick(new[] { " 끝냈어요! 메모 남겨 뒀어요.", " 마무리했어요. 다음 분 보시라고 메모 붙여 놨어요.", " 완료! 인계 메모 확인해 주세요." }), t.Handoff + (t.Usage != null ? "\n\n사용량: " + t.Usage : ""), t.Id);
            else if (t.Status == "failed") Log(t.Owner, "error", t.Id + " 업무를 완료하지 못했습니다.", t.Error, t.Id);
            SaveSnapshot();
        }

        // ───── 관리자 권한(UAC) ─────
        public static bool IsAdmin()
        {
            try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }
        static bool NeedsAdmin(string err)
        {
            return FailureKind(err) == "elevation";
        }

        // 전체 작업을 멈추고 관리자 권한을 요청한다. 관리자 권한으로 다시 열렸으면 true(이 창은 곧 닫힘)
        bool RequestElevation(TaskItem t, string what, string detail)
        {
            List<Process> ps;
            lock (sync)
            {
                paused = true; elevationDecision = null; phase = "elevation";
                var e = new Dictionary<string, object>(); e["taskId"] = t.Id; e["agent"] = t.Owner; e["what"] = what; e["detail"] = detail;
                elevation = e;
                ps = procs.Values.ToList();
            }
            Log(t.Owner, "elevation", "🛡 관리자 권한이 필요한 일이 나왔어요: " + what + " — 꼬이지 않게 모든 작업을 잠깐 멈추고 여쭤볼게요.", detail, t.Id);
            CaptureCheckpoints("관리자 권한 전환 전 저장");
            foreach (var p in ps) Agents.Kill(p); // 다른 팀원 작업도 멈춤 (재개되면 이어서)
            SaveSnapshot();
            bool? d = null;
            while (!stopRequested) { lock (sync) d = elevationDecision; if (d != null) break; Thread.Sleep(300); }
            if (stopRequested) return false;
            if (d == true)
            {
                lock (sync)
                {
                    foreach (var x in tasks.Where(x => x.Status == "doing" || x.Status == "permission")) { x.Status = "todo"; x.Resume = true; }
                    t.Status = "todo"; t.Resume = true;
                }
                SaveSnapshot();
                if (Program.RestartElevated(workdir, runId))
                {
                    Log("system", "elevation", "관리자 권한 창을 띄웠어요. 승인하시면 새 창에서 멈췄던 곳부터 이어서 할게요.");
                    lock (sync) { if (logFile != null) logFile.Flush(); }
                    return true;
                }
                Log("system", "elevation", "관리자 권한 실행이 취소됐어요. 업무를 보존하고 다른 방법을 확인할게요.");
                lock (sync) { t.Status = "doing"; t.Resume = false; }
            }
            else Log("system", "elevation", "업무를 보존하고 관리자 권한 없이 진행할 방법을 확인할게요.", null, t.Id);
            lock (sync) { paused = false; elevation = null; phase = "working"; }
            return false;
        }

        public string DecideElevation(bool ok)
        {
            lock (sync) { if (phase != "elevation") return "관리자 권한을 기다리는 일이 없어요."; elevationDecision = ok; }
            return null;
        }

        // 관리자 권한으로 다시 열린 창에서, 저장해 둔 작업을 이어서 한다
        public string Resume(string dir, string id)
        {
            if (string.IsNullOrWhiteSpace(dir) || !System.Text.RegularExpressions.Regex.IsMatch(id ?? "", @"\A[0-9]{8}-[0-9]{6}(?:-[0-9]{3})?\z")) return "이어갈 작업 경로 또는 번호가 올바르지 않습니다.";
            lock (sync) { if (Busy || finalizing) return "진행 중인 업무가 있습니다."; finalizing = true; }
            try
            {
                var runDir = Path.Combine(dir, ".aiteam", id);
                var b = Json.Parse(File.ReadAllText(Path.Combine(runDir, "board.json"), Encoding.UTF8));
                if (b == null || Json.Str(b, "runId") != id) throw new InvalidOperationException("저장한 작업 기록을 읽을 수 없습니다.");
                lock (sync)
                {
                    runId = id; sessionId = Json.Str(b, "sessionId") ?? id; workdir = dir; request = Json.Str(b, "request") ?? ""; prompt = Json.Str(b, "promptFull") ?? request;
                    leader = Json.Str(b, "leader") ?? "claude"; members = Json.Arr(b, "members").Select(Convert.ToString).ToList();
                    auto = Json.Str(b, "fullAccess") == "True"; leaderThinks = Json.Str(b, "leaderThinks") != "False"; autoEffort = Json.Str(b, "autoEffort") != "False";
                    soloReviewEffort = NormalizeReviewEffort(Json.Str(b, "soloReviewEffort"));
                    reviewMode = Json.Str(b, "reviewMode") ?? "simple"; needApproval = false; runMode = Json.Str(b, "mode") ?? "team"; soloRun = runMode == "" || runMode == "solo";
                    planSummary = Json.Str(b, "planSummary") ?? ""; contract = Json.Str(b, "contract") ?? ""; finalSummary = "";
                    round = (int)Json.Num(b, "round"); reworkRounds = (int)Json.Num(b, "reworkRounds"); historyBlock = Json.Str(b, "historyBlock") ?? "";
                    imageAttachments = Json.Arr(b, "images").Select(Convert.ToString).ToList(); extraDirs = Json.Arr(b, "extraDirs").Select(Convert.ToString).ToList();
                    modelSettings = new Dictionary<string, string[]>();
                    foreach (var a in Agents.Order) modelSettings[a] = new[] { Json.Str(b, "modelSettings", a, "model"), Json.Str(b, "modelSettings", a, "effort") };
                    tasks.Clear();
                    foreach (var o in Json.Arr(b, "tasks"))
                    {
                        tasks.Add(TaskItem.Restore(o));
                    }
                    reviewIssues.Clear(); reviewIssues.AddRange(Json.Arr(b, "issues"));
                    writtenFiles.Clear(); foreach (var f in Json.Arr(b, "writtenFiles")) writtenFiles.Add(Convert.ToString(f));
                    RestoreWorkEvidence(b); trackingStarted = false;
                    OpenResults = Json.Str(b, "openResults") != "False"; Chatter = Json.Str(b, "chatter") == "True"; CrossCheckRecovery = Json.Str(b, "crossCheck") == "True";
                    Preset = Json.Get(b, "preset"); presetName = Json.Str(Preset, "name"); presetGuide = Json.Str(Preset, "guide") ?? ""; presetModules = Json.Arr(Preset, "modules").Select(Convert.ToString).ToList();
                    events.Clear(); seq = 0;
                    var ef = Path.Combine(runDir, "events.jsonl");
                    if (File.Exists(ef))
                        foreach (var line in File.ReadAllLines(ef, Encoding.UTF8))
                        {
                            var e = Json.Parse(line); if (e == null) continue;
                            var ev = new Ev { Seq = Json.Num(e, "seq"), Ts = Json.Num(e, "ts"), Agent = Json.Str(e, "agent"), Kind = Json.Str(e, "kind"), Text = Json.Str(e, "text"), Detail = Json.Str(e, "detail"), Task = Json.Str(e, "task") };
                            events.Add(ev); seq = Math.Max(seq, ev.Seq);
                        }
                    current.Clear(); procs.Clear(); quotaOut.Clear(); permDecisions.Clear();
                    paused = false; elevation = null; stopRequested = false;
                    helpRequests.Clear(); helpAnswers.Clear(); reviewPassed = false; toolsPrepared = Json.Str(b, "toolsPrepared") == "True";
                    startTs = Json.Num(b, "startTs"); endTs = 0; phase = "working"; finalizing = true;
                    LoadGuides(dir);
                    logFile = new StreamWriter(ef, true, new UTF8Encoding(false));
                }
                Log("system", "memory", "완료한 단계와 남은 업무를 불러왔어요. 적용된 결과를 확인하고 이어서 할게요.");
                new Thread(() =>
                {
                    try
                    {
                        if (runMode != "reply") StartWorkTracking(true);
                        foreach (var q in Json.Arr(b, "helpRequests").Where(x => Json.Str(x, "category") != "review"))
                            if (AskForHelp(Json.Str(q, "taskId"), Json.Str(q, "question"), Json.Str(q, "detail")) == null) break;
                        PrepareTools();
                        if (tasks.Count == 0 && !stopRequested) Plan(true, "중단된 계획을 복원합니다.");
                        CompleteWork();
                        FinishRun();
                    }
                    catch (Exception ex) { RecoverUnexpected(ex); }
                    finally { StopWorkTracking(); lock (sync) { try { if (logFile != null) logFile.Dispose(); } catch { } logFile = null; } try { SaveSnapshot(); } catch (Exception ex) { Log("system", "concern", "진행 기록 저장 위치를 확인해야 합니다.", ex.Message); } lock (sync) finalizing = false; }
                }) { IsBackground = true }.Start();
                return null;
            }
            catch (Exception ex) { lock (sync) { finalizing = false; phase = "stopped"; } return "저장한 작업을 확인해 주세요: " + ex.Message; }
        }

        // 안내서(AGENTS.md 등)와 비밀 안내서(AGENTS.local.md) 다시 읽기
        void LoadGuides(string dir)
        {
            guideName = FindGuide(dir); projectGuide = "";
            if (guideName != null) try { projectGuide = File.ReadAllText(Path.Combine(dir, guideName), Encoding.UTF8).Trim(); if (projectGuide.Length > 12000) projectGuide = projectGuide.Substring(0, 12000); } catch { guideName = null; }
            secretGuide = ""; secretName = null; secretValues = new List<string>();
            var sp = Path.Combine(dir, "AGENTS.local.md");
            if (File.Exists(sp)) try { secretGuide = File.ReadAllText(sp, Encoding.UTF8).Trim(); secretName = "AGENTS.local.md"; secretValues = SecretValuesOf(secretGuide); ProtectSecretFromGit(dir); } catch { secretGuide = ""; }
        }

        static bool IsQuota(string err, string agent)
        {
            string pattern;
            switch (agent)
            {
                case "claude": pattern = @"you(?:'ve| have) hit your (?:usage )?limit\s*[·—-]\s*resets"; break;
                case "codex": pattern = @"you(?:'ve| have) hit your usage limit\b|""(?:code|type)""\s*:\s*""usage_limit_reached"""; break;
                case "gemini": pattern = @"(?:RESOURCE_EXHAUSTED|MODEL_CAPACITY_EXHAUSTED).{0,300}(?:quota|reset)|(?:quota|reset).{0,300}RESOURCE_EXHAUSTED|quota exhausted for (?:this |the )?model"; break;
                default: return false;
            }
            return System.Text.RegularExpressions.Regex.IsMatch(err ?? "", pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        }

        string soloReviewEffort = "medium";
        internal static string NormalizeReviewEffort(string value) { return value == "low" || value == "high" || value == "auto" ? value : "medium"; }

        // '자동' 검토 강도: 결과물이 작으면(파일 2개 이하·합계 40KB 이하) 낮음, 아니면 보통.
        //  실제 기록에서 todo.html 하나를 보통 강도로 검토하는 데 171초가 걸려 전체 시간의 40%를 차지했다
        string ReviewEffortFor(List<string> produced)
        {
            if (soloReviewEffort != "auto") return soloReviewEffort;
            long bytes = 0;
            foreach (var f in produced) try { var full = Path.IsPathRooted(f) ? f : Path.Combine(workdir, f); if (File.Exists(full)) bytes += new FileInfo(full).Length; } catch { }
            return produced.Count <= 2 && bytes <= 40 * 1024 ? "low" : "medium";
        }
        internal const string ProgramFolderWarning = "프로그램 폴더에는 작업을 맡길 수 없어요. 다른 작업 폴더를 골라 주세요.";
        internal static bool IsProgramFolder(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(dir).TrimEnd('\\', '/'),
                    Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // 검토 관점 (claude-taskforce의 병렬 리뷰어 구성 참고)
        // [관점 이름, 볼 것, 맡을 팀원(선호), 강도]
        static readonly string[][] ReviewFocus =
        {
            new[] { "요청·계획·규칙", "사용자 요청과 팀 계획대로 다 만들어졌는지(빠진 것·지시와 다른 것), 팀 공통 약속·프로젝트 안내서·팀 규칙을 지켰는지, 따로 만든 부분끼리 이름·경로·번호가 맞물리는지", "leader", "medium" },
            new[] { "로직·예외·QA", "결과물이 코드면: 버그, 현실적으로 생길 만한 경계값·잘못된 입력, 오류 처리를 직접 실행·테스트해서 확인. 결과물이 문서·자료면: 내용의 논리·근거·원문과의 일치, 빠진 관점을 확인(기존 시스템을 실행하거나 DB를 건드리지 말 것). 파일은 고치지 말 것", "codex", "high" }
            // 판단 없는 사실 확인(파일 존재·빈 파일·깨진 글자·JSON·HTML 경로·TODO)은 AI 대신 AutoCheck가 한다
        };
        const string AutoFocus = "자동 점검";

        // 검토. 고칠 업무가 새로 생기면 true
        bool Review()
        {
            List<TaskItem> all;
            lock (sync) { all = tasks.ToList(); round++; }
            var reviewers = new List<string[]>(); // [agent, focusIndex]
            var avail = members.Where(m => !quotaOut.Contains(m)).ToList(); if (avail.Count == 0) avail = members.ToList();
            // 명령(스크립트·빌드)으로 만든 파일은 도구 기록에 안 잡히므로 작업 폴더에서 이번 작업 중 바뀐 파일을 찾아 함께 본다
            //  (팀 작업은 업무별 담당 파일이 정해져 있어 사용자가 따로 고친 파일까지 섞이지 않게 단독 실행에서만)
            CollectWorkEvidence(all);
            if (soloRun)
            {
                // 단독 실행: 파일을 만들거나 고쳤을 때만, 실행자와 다른 모델 한 명이 교차 검토 (답변만 한 일은 AI 검토 생략)
                var wrote = ProducedFiles().Count > 0;
                var rv = IndependentReviewer();
                if (wrote && (rv != null || members.Count > 1)) reviewers.Add(new[] { rv, "-1" });
                else if (round == 1) Log("system", "review", !wrote ? "파일을 바꾸지 않은 답변이라 AI 검토는 생략하고 자동 점검만 해요." : "검토를 맡을 다른 AI가 없어 자동 점검만 해요.", null, "검토");
            }
            else if (reviewMode == "thorough" && avail.Count > 1)
            {
                // 판단이 필요한 검토는 클로드·코덱스가 맡는다. 단순 사실 확인은 프로그램의 자동 점검이 한다
                for (int i = 0; i < ReviewFocus.Length; i++)
                {
                    var want = ReviewFocus[i][2] == "leader" ? leader : ReviewFocus[i][2];
                    string who = avail.Contains(want) ? want : null;
                    if (who == null) who = avail.FirstOrDefault(a => a != "gemini") ?? avail[0];
                    if (who == "gemini") who = avail.FirstOrDefault(a => a != "gemini") ?? who;
                    reviewers.Add(new[] { who, i.ToString() });
                }
                // 재검토는 지난번에 고칠 문제를 낸 관점만 다시 본다 (문제없다고 한 검토자까지 매번 다시 돌리지 않음)
                int curRound; List<string> lastLabels;
                lock (sync)
                {
                    curRound = round;
                    lastLabels = reviewIssues.Where(x => Json.Num(x, "round") == curRound - 1 && (Json.Str(x, "severity") != "MINOR" || Json.Str(x, "apply") == "True"))
                                             .Select(x => Json.Str(x, "focus")).Where(x => x != null).Distinct().ToList();
                }
                if (curRound > 1 && lastLabels.Count > 0)
                {
                    var keep = reviewers.Where(rv => lastLabels.Contains(ReviewFocus[int.Parse(rv[1])][0])).ToList();
                    // 자동 점검만 문제를 냈으면 자동 점검은 매번 다시 하니 AI 검토는 요청 관점 하나만
                    if (keep.Count == 0 && lastLabels.All(l => l == AutoFocus)) keep = reviewers.Take(1).ToList();
                    if (keep.Count > 0) reviewers = keep;
                }
            }
            else
                reviewers.Add(new[] { avail.Contains(leader) && leader != "gemini" ? leader : (avail.FirstOrDefault(a => a != "gemini") ?? avail[0]), "-1" });

            var results = new Dictionary<int, object>();
            var threads = new List<Thread>();
            for (int k = 0; k < reviewers.Count; k++)
            {
                var who = reviewers[k][0]; var focus = int.Parse(reviewers[k][1]); var idx = k;
                object savedReview;
                lock (sync) reviewAnswers.TryGetValue(reviewers[k][1], out savedReview);
                // 단독 실행: 실행자가 결과를 검토자에게 실제로 넘긴다 (검토자가 다른 AI일 때만)
                var execOwner = soloRun ? all.Where(t => t.Status == "done").Select(t => t.Owner).FirstOrDefault() : null;
                if (k == 0 && round == 1 && execOwner != null && who != null && who != execOwner)
                    Log(execOwner, "handoff", Agents.NameOf(execOwner) + " → " + Agents.NameOf(who) + " · 다 했어요. 결과 검토 부탁해요.", null, "검토", who, "handoff");
                Log(who ?? "system", "review", focus < 0 ? "만든 결과를 요청과 대조하면서 빠진 것과 문제가 없는지 살펴볼게요."
                                              : "'" + ReviewFocus[focus][0] + "' 관점에서 결과를 점검할게요.", null, "검토");
                var prompt2 = ReviewPrompt(all, focus);
                // 재검토는 같은 검토자의 지난 세션을 이어서, 재작업 결과만 보낸다 (결과물을 처음부터 다시 읽지 않음)
                var tag = "검토" + (focus < 0 ? "" : "-" + (focus + 1));
                var rsid = who != null ? SessionOf(who, tag) : null;
                var rtext = rsid != null ? ReReviewText(all, focus) : null;
                var th = new Thread(() =>
                {
                    try
                    {
                    var effort = soloRun ? ReviewEffortFor(ProducedFiles()) : focus >= 0 ? ReviewFocus[focus][3] : "medium";
                    var r = ReviewWithEvidence(who, focus, prompt2, tag, effort, rsid, rtext, savedReview);
                    lock (results) results[idx] = r;

                    }
                    catch (Exception ex) { lock (results) results[idx] = new object[] { who, focus, null, "", ex.Message }; }
                }) { IsBackground = true };
                threads.Add(th);
            }
            // 같은 AI가 두 관점을 맡으면 순서대로, 다른 AI끼리는 동시에
            foreach (var group in threads.Select((t, i) => new { t, who = reviewers[i][0] }).GroupBy(x => x.who))
            {
                var list = group.Select(x => x.t).ToList();
                new Thread(() => { foreach (var t in list) { t.Start(); t.Join(); } }) { IsBackground = true }.Start();
            }
            while (!stopRequested)
            {
                int got; lock (results) got = results.Count;
                if (got >= threads.Count) break;
                Thread.Sleep(300);
            }
            if (stopRequested) return false;

            lock (sync) reviewAnswers.Clear();
            var issues = new List<Dictionary<string, object>>();
            var produced = ProducedFiles();
            var seenIssues = new HashSet<string>();
            var summaries = new List<string>();
            foreach (var kv in results.OrderBy(x => x.Key))
            {
                var arr = (object[])kv.Value;
                var who = (string)arr[0]; var focus = (int)arr[1]; var j = arr[2]; var raw = (string)arr[3];
                var label = focus < 0 ? "검토" : ReviewFocus[focus][0];
                var sum = j != null ? Json.Str(j, "summary") : null;
                if (j != null && Json.Get(j, "brief") != null && (focus < 0 || focus == 0)) lock (sync) finalBrief = Brief(Json.Get(j, "brief"));
                // 요청 관점 검토자의 보고: 문제가 없으면 그대로 최종 보고, 재작업이 있었으면 이 검토자의 세션을 이어서 최종 보고를 쓴다
                if (j != null && focus <= 0) lock (sync) { reportWho = who; reportTag = "검토" + (focus < 0 ? "" : "-1"); reviewReport = Json.Str(j, "summary"); reportRound = round; }
                foreach (var rl in Json.Arr(j, "rulings"))
                {
                    var verdict = Json.Str(rl, "verdict") ?? "";
                    var accepted = verdict.Contains("인정");
                    var rlOwner = all.Where(t => t.Id == Json.Str(rl, "task")).Select(t => t.Owner).FirstOrDefault();
                    Log(who, "debate", "⚖ " + (Json.Str(rl, "task") ?? "") + " 반론 「" + Short(Json.Str(rl, "point"), 70) + "」 → " + (accepted ? "인정했어요(지적 철회)" : "유지할게요") + ". 근거: " + Short(Json.Str(rl, "reason"), 140),
                        Json.Str(rl, "reason"), "검토", rlOwner, "ruling");
                }
                if (sum == null) sum = Trim(raw, 1500) ?? (string)arr[4] ?? "";
                summaries.Add((focus < 0 ? "" : "[" + label + " — " + Agents.NameOf(who) + "] ") + sum);
                if (j == null)
                {
                    throw new InvalidOperationException(label + " 검토를 다시 진행해야 합니다: " + ((string)arr[4] ?? Trim(raw, 800)));
                }
                var found = new List<Dictionary<string, object>>();
                if (Json.Str(j, "verified") != "True" || arr[4] != null)
                    throw new InvalidOperationException(label + "에서 확인을 마치지 못했습니다: " + Trim((string)arr[4] ?? Json.Stringify(Json.Get(j, "checks")), 1200));
                foreach (var it in Json.Arr(j, "issues"))
                {
                    var sev = (Json.Str(it, "severity") ?? "MINOR").ToUpperInvariant();
                    if (sev != "CRITICAL" && sev != "MAJOR") sev = "MINOR";
                    var ev = (Json.Str(it, "evidence") ?? "").Trim();
                    // 근거 없는 큰 문제는 한 단계 낮춘다
                    if (ev.Length < 4 && sev == "CRITICAL") sev = "MAJOR";
                    else if (ev.Length < 4 && sev == "MAJOR") sev = "MINOR";
                    var d = new Dictionary<string, object>();
                    d["severity"] = sev; d["task"] = Json.Str(it, "task"); d["file"] = Json.Str(it, "file");
                    d["problem"] = Json.Str(it, "problem") ?? ""; d["fix"] = Json.Str(it, "fix") ?? "";
                    d["evidence"] = ev; d["rule"] = Json.Str(it, "rule") == "True"; d["apply"] = Json.Str(it, "apply") == "True";
                    d["reviewer"] = who; d["focus"] = label; d["round"] = round;
                    // 이번 작업이 만들거나 맡은 파일이 아닌 곳(기존 코드·DB 등)의 문제는 재작업으로 돌리지 않고 참고로만 남긴다 (범위 폭주 방지)
                    if (!InScope((string)d["file"], produced))
                    {
                        d["severity"] = sev = "MINOR"; d["apply"] = false; d["outOfScope"] = true;
                        d["problem"] = "[이번 결과물 밖 — 참고] " + d["problem"];
                    }
                    // 같은 문제(같은 파일·같은 업무·비슷한 문장)는 한 번만
                    var key = ((string)d["task"] ?? "") + "|" + Path.GetFileName((string)d["file"] ?? "") + "|" + new string(((string)d["problem"]).Where(char.IsLetterOrDigit).Take(24).ToArray());
                    if (!seenIssues.Add(key)) continue;
                    found.Add(d);
                    if ((bool)d["rule"] && sev != "MINOR") // 사소한 지적은 위반으로 보지 않는다
                    {
                        var owner = all.Where(t => t.Id == (string)d["task"]).Select(t => t.Owner).FirstOrDefault();
                        if (owner != null) Violate(owner, (string)d["problem"], (string)d["task"]);
                    }
                }
                issues.AddRange(found);
                var c = found.Count(x => (string)x["severity"] == "CRITICAL"); var m = found.Count(x => (string)x["severity"] == "MAJOR"); var mi = found.Count - c - m;
                // 검토 결과를 실제 담당에게 말한다 (담당이 한 명일 때만 상대가 분명하다)
                var reviewedOwners = all.Where(t => t.Status == "done").Select(t => t.Owner).Distinct().ToList();
                var resultTo = reviewedOwners.Count == 1 && reviewedOwners[0] != who ? reviewedOwners[0] : null;
                Log(who, "review", (found.Count == 0 ? "점검해 보니 고칠 문제는 없었어요. " : "점검 결과 CRITICAL " + c + " · MAJOR " + m + " · MINOR " + mi + "건을 찾았어요. ") + Short(sum, 200),
                    found.Count == 0 ? sum : sum + "\n\n" + string.Join("\n", found.Select(x => "- [" + x["severity"] + "] " + (x["file"] ?? "") + " " + x["problem"] + " → " + x["fix"]).ToArray()), "검토",
                    resultTo, resultTo == null ? null : (c + m > 0 ? "issue" : "pass"));
            }
            // 자동 점검: 판단 없는 사실 확인은 AI 없이 프로그램이 직접 (토큰 0)
            var written = ProducedFiles();
            HashSet<string> observedOnly;
            lock (sync) observedOnly = new HashSet<string>(changeEvidence.Where(p => p.Value != "도구 기록" && p.Value != "업무에 지정된 파일").Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
            List<Dictionary<string, object>> autoFound;
            try { autoFound = AutoCheck(workdir, written, all, startTs, initialEncoding); }
            catch (Exception ex) { autoFound = new List<Dictionary<string, object>>(); Log("system", "concern", "자동 점검을 끝내지 못했어요. AI 검토 결과로만 판단할게요.", ex.Message, "검토"); }
            var autoAdded = new List<Dictionary<string, object>>();
            foreach (var d in autoFound)
            {
                d["round"] = round;
                var checkedPath = PathKey(workdir, Json.Str(d, "file"));
                if (d["task"] == null && checkedPath != null && observedOnly.Contains(checkedPath))
                {
                    d["severity"] = "MINOR";
                    d["problem"] = "[작성자 미확인 변경 — 참고] " + d["problem"];
                }
                var key = ((string)d["task"] ?? "") + "|" + Path.GetFileName((string)d["file"] ?? "") + "|" + new string(((string)d["problem"]).Where(char.IsLetterOrDigit).Take(24).ToArray());
                if (seenIssues.Add(key)) autoAdded.Add(d);
            }
            issues.AddRange(autoAdded);
            var ac = autoAdded.Count(x => (string)x["severity"] != "MINOR");
            Log("system", "review", autoAdded.Count == 0 ? "자동 점검(파일·빈칸·깨진 글자·형식·경로): 문제 없음"
                                                         : "자동 점검(파일·빈칸·깨진 글자·형식·경로): 고칠 문제 " + ac + "건, 참고 " + (autoAdded.Count - ac) + "건",
                autoAdded.Count == 0 ? null : string.Join("\n", autoAdded.Select(x => "- [" + x["severity"] + "] " + x["file"] + " " + x["problem"] + " (" + x["evidence"] + ")").ToArray()), "검토");
            lock (sync) { reviewIssues.AddRange(issues.Cast<object>()); finalSummary = string.Join("\n\n", summaries.ToArray()); }

            // CRITICAL·MAJOR + 지금 반영하기로 한 개선(MINOR, apply)은 첫 재작업에서 같이 고친다 ('다음에 할 일'로 미루지 않기)
            var blocking = issues.Where(x => (string)x["severity"] != "MINOR" || (reworkRounds == 0 && x.ContainsKey("apply") && (bool)x["apply"])).ToList();
            int maxRework = 2; // 같은 지적이 두 번 고쳐도 안 풀리면 사용자에게 묻는다 (검토 루프가 수십 분씩 도는 것 방지)
            if (blocking.Count == 0)
            {
                // 첫 검토에서 바로 통과했으면 요청 관점 검토자의 보고가 곧 최종 보고 (보고서 호출 생략)
                lock (sync) passReport = round == 1 && !string.IsNullOrWhiteSpace(reviewReport) && reviewReport.Length >= 80 ? reviewReport : null;
                return false;
            }
            if (reworkRounds >= maxRework)
            {
                var answer = AskForHelp("검토", "여러 차례 수정했지만 같은 완료 조건이 남아 있어요. 아래 원인을 확인하고 필요한 자료나 진행 방법을 알려 주세요.", Json.Stringify(blocking));
                if (answer == null) return false;
                reworkRounds = 0;
            }
            reworkRounds++;
            // 문제를 원래 담당자에게 돌려보낸다 (업무 번호 → 파일 → 팀장 순으로 찾기)
            var byOwner = new Dictionary<string, List<Dictionary<string, object>>>();
            foreach (var x in blocking)
            {
                var owner = all.Where(t => t.Id == (string)x["task"]).Select(t => t.Owner).FirstOrDefault()
                    ?? all.Where(t => x["file"] != null && t.Files.Any(f => ((string)x["file"]).EndsWith(f.Replace('\\', '/').TrimStart('.', '/'), StringComparison.OrdinalIgnoreCase)
                                                                      || f.EndsWith((string)x["file"], StringComparison.OrdinalIgnoreCase))).Select(t => t.Owner).FirstOrDefault()
                    ?? leader;
                // 원래 업무를 끝내지 못한(실패한) 팀원에게는 다시 맡기지 않는다
                var src = all.FirstOrDefault(t => t.Id == (string)x["task"]);
                if (src != null && src.Status == "failed") { string alt; lock (sync) alt = Fallback(owner); if (alt != null) owner = alt; }
                owner = PickOwner(owner); // 팀장은 생각만, 사용량 바닥난 팀원 제외
                if (!byOwner.ContainsKey(owner)) byOwner[owner] = new List<Dictionary<string, object>>();
                byOwner[owner].Add(x);
            }
            var follow = new List<TaskItem>();
            int n; lock (sync) n = tasks.Count;
            foreach (var kv in byOwner)
            {
                var t = new TaskItem
                {
                    Id = "T" + (n + follow.Count + 1), Owner = kv.Key, Round = round, Title = "검토 지적 사항 고치기 (" + kv.Value.Count + "건)",
                    Effort = kv.Value.Any(x => (string)x["severity"] == "CRITICAL") ? "high" : "medium",
                    EffortWhy = kv.Value.Any(x => (string)x["severity"] == "CRITICAL") ? "CRITICAL 문제가 있어서" : "MAJOR 문제 수정",
                    Detail = "■ 목표: 검토에서 나온 아래 문제만 정확히 고친다.\n■ 할 일:\n" +
                             string.Join("\n", kv.Value.Select((x, i) => (i + 1) + ") [" + x["severity"] + "] " + (x["file"] ?? "") + ": " + x["problem"] + " → 고칠 방향: " + x["fix"]).ToArray()) +
                             "\n■ 판단: 지적을 무조건 받아들이지 마. 먼저 직접 확인해. 맞으면 고치고, 지적이 틀렸다고 판단되면 고치지 말고 인계 메모에 '반론 N) 이유 — 근거(파일:줄·실행 결과)'를 적어. 근거 없는 반론은 안 되고, 검토자가 근거로 판정해." +
                             "\n■ 완료 조건: 위 항목마다 고친 위치와 확인 결과(또는 반론)를 인계 메모에 적음\n■ 하지 말 것: 지적되지 않은 부분을 새로 만들거나 크게 바꾸지 마(범위를 넓히지 마).\n■ 확인 방법: 고친 부분을 다시 읽거나 실행해서 확인",
                    Files = kv.Value.Select(x => x["file"] as string).Where(f => !string.IsNullOrEmpty(f)).Distinct().ToList()
                };
                t.Detail += "\n\n고칠 파일은 위에 적힌 파일만이야. 다른 파일에 문제가 있어 보이면 고치지 말고 인계 메모에 적어.";
                // 지적이 모두 같은 원래 업무에서 나왔고 그 담당이 그대로 고치면, 그 세션을 이어서 고친다 (자료를 다시 읽지 않음)
                var srcs = kv.Value.Select(x => all.FirstOrDefault(s => s.Id == (string)x["task"])
                                              ?? all.FirstOrDefault(s => x["file"] != null && s.Files.Any(f => SameFile(f, (string)x["file"])))
                                              ?? (soloRun ? all.FirstOrDefault(s => s.Id == "T1") : null)).ToList(); // 단독 실행의 지적은 모두 T1의 것
                if (srcs.All(s => s != null) && srcs.Select(s => s.Id).Distinct().Count() == 1 && srcs[0].Owner == kv.Key) t.ResumeFrom = srcs[0].Id;
                t.ReviewedBy = kv.Value.Select(x => x["reviewer"] as string).Where(x => x != null && x != kv.Key).GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                // 같은 파일을 고치는 재작업이 있으면 동시에 하지 않고 순서대로
                foreach (var prev in follow)
                    if (t.Files.Count == 0 || prev.Files.Count == 0 || prev.Files.Any(f => t.Files.Any(g => SameFile(f, g)))) { t.Deps.Add(prev.Id); break; }
                follow.Add(t);
            }
            lock (sync) tasks.AddRange(follow);
            foreach (var t in follow)
            {
                // 팀 작업: 지적한 검토자가 담당에게 직접 전달한다 (단독은 위 검토 결과가 곧 전달)
                if (!soloRun && t.ReviewedBy != null) Log(t.ReviewedBy, "say", Agents.NameOf(t.Owner) + " 씨, 검토하다 고칠 게 나왔어요. " + t.Id + "로 정리해 뒀어요.", t.Detail, t.Id, t.Owner, "issue");
                Log(leader, "assign", "검토에서 나온 문제를 " + Agents.NameOf(t.Owner) + "에게 다시 맡겼어요: " + t.Id + " " + t.Title, t.Detail, t.Id, leader != t.Owner ? t.Owner : null, leader != t.Owner ? "assign" : null);
            }
            return true;
        }

        // 이번 작업이 만들거나 고친 파일 + 업무에 배정된 파일 = 검토·재작업 범위
        List<string> ProducedFiles()
        {
            lock (sync)
            {
                var list = writtenFiles.Concat(changeEvidence.Keys.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var t in tasks) foreach (var f in t.Files) if (!string.IsNullOrWhiteSpace(f)) list.Add(f);
                return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        bool InScope(string file, List<string> produced)
        {
            if (string.IsNullOrWhiteSpace(file)) return true; // 파일을 특정하지 않은 지적(누락 등)은 범위 안으로 본다
            if (produced == null || produced.Count == 0) return true;
            var x = PathKey(workdir, file);
            foreach (var f in produced)
            {
                var y = PathKey(workdir, f);
                if (SameFile(f, file)) return true;
                if (x == null || y == null) continue;
                if (x.Equals(y, StringComparison.OrdinalIgnoreCase) || x.StartsWith(y + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        string ReviewPrompt(List<TaskItem> all, int focus)
        {
            var p = new StringBuilder();
            p.AppendLine("너는 AI 개발팀의 검토 담당이야. 팀원들이 나눠서 한 작업을 검토해. 파일은 고치지 마.");
            if (focus >= 0) p.AppendLine("이번에 네가 볼 관점: " + ReviewFocus[focus][0] + " — " + ReviewFocus[focus][1] + ". 다른 관점은 다른 검토자가 보니 이 관점에 집중해.");
            p.AppendLine();
            p.Append(HistoryPrompt());
            p.AppendLine("[사용자 요청]"); p.AppendLine(prompt); p.AppendLine();
            if (contract.Length > 0) { p.AppendLine("[팀 공통 약속]"); p.AppendLine(contract); p.AppendLine(); }
            p.AppendLine("[작업 폴더] " + workdir); p.AppendLine();
            p.Append(GuideBlock());
            var produced = ProducedFiles();
            p.AppendLine("[검토 범위 — 이번 작업의 결과물] " + (produced.Count > 0 ? string.Join(", ", produced.Take(40).ToArray()) : "(업무 결과 참고)"));
            p.AppendLine("파일 변경 감지는 작성자를 식별하지 못하므로 요청·실행 기록과 대조해 이번 결과물인지 먼저 확인해.");
            if (trackingIncomplete) p.AppendLine("파일 추적이 일부 제한됐으니 인계 메모와 명시된 출력 위치에서 누락된 결과물이 없는지 확인해.");
            p.AppendLine("이 결과물이 사용자 요청을 얼마나 잘 충족하는지(정확성·완성도·내용의 질)를 봐. 이번 작업이 만들지 않은 기존 코드·DB·시스템의 문제는 고칠 대상이 아니니 issues에 넣지 말고 summary에 '참고'로 한 줄만 적어.");
            p.AppendLine();
            p.AppendLine("[업무 결과]");
            foreach (var x in all)
            {
                p.AppendLine("■ " + x.Id + " (" + Agents.NameOf(x.Owner) + ") " + x.Title + " — " + StatusKo(x.Status) + (x.Error != null ? " / 오류: " + Short(x.Error, 300) : "")
                             + (x.Files.Count > 0 ? " — 파일: " + string.Join(", ", x.Files.ToArray()) : ""));
                if (x.Handoff != null) p.AppendLine(x.Handoff);
            }
            p.AppendLine();
            List<object> prevIssues; int rnd;
            lock (sync) { prevIssues = reviewIssues.Where(x => Json.Str(x, "severity") != "MINOR").ToList(); rnd = round; }
            if (rnd > 1 && prevIssues.Count > 0)
            {
                // 재검토: 토큰을 아끼려고 지난번 지적과 재작업 결과만 확인 (원본 전체를 처음부터 다시 대조하지 않음)
                p.AppendLine("[재검토 범위] 이번은 " + rnd + "차 검토야. 지난 검토의 아래 지적이 재작업으로 제대로 고쳐졌는지만 확인해. 원본 자료를 처음부터 다시 전부 대조하지 마.");
                foreach (var x in prevIssues) p.AppendLine("- [" + Json.Str(x, "severity") + "] " + Json.Str(x, "file") + " " + Json.Str(x, "problem"));
                p.AppendLine("고친 부분 때문에 새로 생긴 문제가 눈에 띄면 그것도 적어.");
                p.AppendLine("재작업 담당이 인계 메모에 '반론'을 적었으면 반론마다 판정해: 근거가 맞으면 '인정'(그 지적은 철회하고 issues에 다시 올리지 마), 틀리면 '유지'(왜 틀렸는지 직접 확인한 근거). 지적한 사람이 누구였는지는 신경 쓰지 말고 근거만 봐. 판정은 rulings에 적어.");
            }
            else
                p.AppendLine("[할 일] 작업 폴더의 실제 파일을 읽고 확인해. 원본 자료 대조는 근거가 필요한 부분만 골라서 해(전부 다시 읽지 마). 확인한 근거와 확인하지 못한 것을 구분해.");
            p.AppendLine("문제마다 심각도를 매겨: CRITICAL(동작하지 않음·데이터 손상·요청 핵심 누락), MAJOR(눈에 띄는 버그·요구사항 일부 누락), MINOR(개선하면 좋은 점).");
            p.AppendLine("- 현실적으로 생길 만한 문제만 CRITICAL·MAJOR로. 극단적인 가정(예: 1만 년 뒤 날짜, 비정상적으로 큰 입력)은 MINOR.");
            p.AppendLine("- 문제마다 evidence(근거: 파일:줄, 실행 결과, 원문 인용)를 꼭 적어. 근거 없는 추측은 올리지 마. 같은 문제는 한 번만.");
            p.AppendLine("- rule은 '일하는 방식'을 어겼을 때만 true로, task에 그 업무 번호를 적어: 맡지 않은 파일을 고침, 읽기 전용 단계에서 파일을 고침, 하지 말라고 한 일을 함, 팀 규칙·안내서를 어김. 코드 품질·버그·누락·스타일은 아무리 심각해도 rule=false (severity로만 표시).");
            p.AppendLine("- 요청 범위 안에서 지금 바로 반영하면 결과가 확실히 좋아지는 개선(MINOR라도)은 apply를 true로. 사용자 결정이 필요하거나 범위를 넓히는 것은 false.");
            p.AppendLine("[객관적으로 판단] 작성자의 인계 메모·설명이나 다른 팀원의 주장을 사실로 받아들이지 마. 직접 열어 보거나 실행해서 확인한 근거로만 판단해. 동조하지도 말고, 반대를 위한 반대도 하지 마.");
            p.AppendLine();
            if (soloRun)
                p.AppendLine("[교차 검토] 너는 다른 AI가 혼자 한 작업을 독립적으로 검토하는 사람이야. 작성자의 보고를 믿지 말고 결과물을 직접 열고 실행해서 확인해. summary는 검토 결과를 2~4문장으로(최종 보고는 작성자가 따로 썼어).");
            if (focus <= 0 && !soloRun)
            {
                // 고칠 문제가 없으면 이 summary가 그대로 사용자에게 가는 최종 보고가 된다 (따로 보고서를 쓰는 호출을 하지 않음)
                p.AppendLine("[summary = 최종 보고] 고칠 문제가 없으면 네 summary가 그대로 사용자에게 가는 최종 답이야. 인계 메모를 옮겨 적지 말고 결과물을 직접 읽고 써.");
                p.AppendLine("- 질문·아이디어·조사·분석 요청이면: 결론·근거·주요 항목을 summary 본문에 직접 써. '파일에 정리했어요'로 끝내지 마.");
                p.AppendLine("- 만들기·수정 요청이면: 무엇이 어떻게 동작하는지, 어떻게 쓰는지, 직접 확인한 것과 확인 못 한 것을 구체적으로.");
                p.AppendLine("- 업무 목록을 나열하지 말고, 마크다운 표는 쓰지 마. '■ 결과 / ■ 확인한 것과 확인 못 한 것 / ■ 실행·사용 방법 / ■ 남은 문제와 사용자가 정할 것' 순서로.");
            }
            p.AppendLine("[답변 형식] 마지막에 아래 JSON 하나만 출력해. summary는 사용자에게 보여줄 한국어 결과 보고(만든 것, 실행 방법, 확인한 것, 확인 못 한 것).");
            p.AppendLine("```json");
            p.AppendLine("{\"verified\":true,\"checks\":[\"직접 확인한 결과\"],\"summary\":\"...\",\"issues\":[{\"severity\":\"MAJOR\",\"task\":\"T2\",\"file\":\"경로\",\"problem\":\"무엇이 문제인지\",\"evidence\":\"근거\",\"fix\":\"어떻게 고칠지\",\"rule\":false,\"apply\":false}],\"rulings\":[{\"task\":\"T5\",\"point\":\"반론 요지\",\"verdict\":\"인정 또는 유지\",\"reason\":\"판정 근거\"}],\"brief\":{\"made\":\"무엇을 어디에 만들었는지 한 문장\",\"fixed\":\"고친 것 한 문장(없으면 빈칸)\",\"remaining\":\"남은 문제 한 문장(없으면 빈칸)\",\"next\":\"사용자가 직접 정할 것 한 문장(없으면 빈칸)\"}}");
            p.AppendLine("```");
            return p.ToString();
        }

        // 재검토(세션 이어 쓰기)용 짧은 지시: 지난 지적과 재작업 결과만
        string ReReviewText(List<TaskItem> all, int focus)
        {
            var p = new StringBuilder();
            int rnd; List<object> prev;
            lock (sync) { rnd = round; prev = reviewIssues.Where(x => Json.Str(x, "severity") != "MINOR" && Json.Num(x, "round") == rnd - 1).ToList(); }
            p.AppendLine("[" + rnd + "차 재검토 — 아까 네가 한 검토를 이어서] 네가(또는 다른 검토자·자동 점검이) 지적한 문제를 담당이 고쳤어. 지적이 제대로 고쳐졌는지만 실제 파일을 열어 확인해. 처음부터 전부 다시 대조하지 마. 파일은 고치지 마.");
            p.AppendLine("[지난 지적]");
            foreach (var x in prev) p.AppendLine("- [" + Json.Str(x, "severity") + "] " + Json.Str(x, "file") + " " + Json.Str(x, "problem") + " (" + Json.Str(x, "focus") + ")");
            p.AppendLine("[재작업 결과(인계 메모)]");
            foreach (var x in all.Where(t => t.Round == rnd - 1 && t.Title.StartsWith("검토 지적", StringComparison.Ordinal)))
                p.AppendLine("■ " + x.Id + " (" + Agents.NameOf(x.Owner) + ") — " + StatusKo(x.Status) + "\n" + (x.Handoff ?? "(메모 없음)"));
            p.AppendLine("고친 부분 때문에 새로 생긴 문제가 보이면 그것도 적어. 재작업 담당이 '반론'을 남겼으면 누가 말했는지가 아니라 근거만 보고 인정/유지를 rulings에 판정해.");
            if (focus <= 0 && !soloRun) p.AppendLine("summary는 지금까지의 전체 결과를 담은 사용자용 최종 보고로 다시 써(이번 재작업 결과 포함). '■ 결과 / ■ 확인한 것과 확인 못 한 것 / ■ 실행·사용 방법 / ■ 남은 문제와 사용자가 정할 것' 순서, 표 금지.");
            p.AppendLine("[답변 형식] 아까와 같은 JSON 하나: {\"summary\":\"...\",\"issues\":[...],\"rulings\":[...],\"brief\":{\"made\":\"\",\"fixed\":\"\",\"remaining\":\"\",\"next\":\"\"}}");
            return p.ToString();
        }

        // 최종 보고서 (claude-taskforce의 Summarizer 단계 참고)
        void Summarize()
        {
            lock (sync) phase = "summary";
            // ⓪ 단독 실행: 처음부터 끝까지 맡은 실행자의 마지막 답이 곧 최종 보고 (+ 검토 후 고친 것, 교차 검토 의견)
            if (soloRun)
            {
                List<TaskItem> ts; string rvWho, rvSum; lock (sync) { ts = tasks.ToList(); rvWho = reportWho; rvSum = reviewReport; }
                var t1 = ts.FirstOrDefault(x => x.Id == "T1");
                if (t1 != null && !string.IsNullOrWhiteSpace(StripCompletion(t1.Handoff)))
                {
                    var sb = new StringBuilder(StripCompletion(t1.Handoff));
                    var fixes = ts.Where(x => (x.Title.StartsWith("검토 지적", StringComparison.Ordinal) || x.Title == "추가 지시 반영") && !string.IsNullOrWhiteSpace(x.Handoff)).ToList();
                    if (fixes.Count > 0)
                    {
                        sb.Append("\n\n■ 이후에 고친 것 (검토 지적·추가 지시)\n");
                        foreach (var x in fixes) sb.Append(StripCompletion(x.Handoff)).Append("\n");
                    }
                    if (rvWho != null && !string.IsNullOrWhiteSpace(rvSum))
                        sb.Append("\n\n■ 교차 검토 (" + Agents.NameOf(rvWho) + ")\n" + Trim(rvSum, 1500));
                    var rep = sb.ToString().Trim();
                    lock (sync)
                    {
                        finalReport = rep; finalSummary = rep;
                        if (finalBrief == null)
                        {
                            var firstLine = rep.Split('\n').Select(l => l.Trim().TrimStart('■', ' ')).FirstOrDefault(l => l.Length > 0 && l != "결과") ?? "";
                            finalBrief = new Dictionary<string, object> { { "made", Short(firstLine, 160) }, { "fixed", fixes.Count > 0 ? "검토에서 나온 문제 " + fixes.Count + "건을 고쳤어요." : "" }, { "remaining", "" }, { "next", "" } };
                        }
                    }
                    Log(t1.Owner, "done", "맡은 사람이 직접 쓴 보고를 그대로 올려요. (보고서 호출 생략)", finalReport, "보고");
                    return;
                }
            }
            // ① 첫 검토에서 바로 통과: 요청 관점 검토자가 결과물을 직접 읽고 쓴 보고가 곧 최종 보고 (추가 호출 없음)
            string pass, rw, rt, rr; lock (sync) { pass = passReport; rw = reportWho; rt = reportTag; rr = reviewReport; }
            if (pass != null)
            {
                lock (sync) { finalReport = pass; finalSummary = pass; }
                Log(leader, "done", "검토하면서 최종 보고까지 정리했어요. (보고서 호출 생략)", finalReport, "보고");
                return;
            }
            // ② 재작업을 거쳐 통과: 마지막 재검토가 같은 검토자 세션을 이어서 쓴 전체 보고가 있으면 그대로 쓴다
            int rnd, rr0; lock (sync) { rnd = round; rr0 = reportRound; }
            if (rnd > 1 && rr0 == rnd && rw != null && rr != null && rr.Length >= 80 && rr.Contains("■"))
            {
                lock (sync) { finalReport = rr; finalSummary = rr; }
                Log(leader, "done", "재검토하면서 최종 보고까지 정리했어요. (보고서 호출 생략)", finalReport, "보고");
                return;
            }
            Log(leader, "review", "팀장이 결과를 모아 최종 보고서를 쓰고 있어요.", null, "보고");
            List<TaskItem> all; List<object> iss;
            lock (sync) { all = tasks.ToList(); iss = reviewIssues.ToList(); }
            var p = new StringBuilder();
            p.AppendLine("너는 AI 개발팀의 팀장이야. 사용자에게 줄 최종 보고서를 한국어로 써. 파일은 고치지 마.");
            p.AppendLine();
            p.AppendLine("[사용자 요청]"); p.AppendLine(request); p.AppendLine();
            p.AppendLine("[업무와 인계 메모]");
            foreach (var x in all) { p.AppendLine("■ " + x.Id + " (" + Agents.NameOf(x.Owner) + ") " + x.Title + " — " + StatusKo(x.Status) + (x.Files.Count > 0 ? " — 파일: " + string.Join(", ", x.Files.ToArray()) : "")); if (x.Handoff != null) p.AppendLine(Trim(x.Handoff, 5000)); }
            p.AppendLine();
            p.AppendLine("[검토 결과]"); p.AppendLine(finalSummary);
            foreach (var x in iss) p.AppendLine("- [" + Json.Str(x, "severity") + "] " + Json.Str(x, "file") + " " + Json.Str(x, "problem") + " (" + Json.Str(x, "round") + "차 검토)");
            p.AppendLine();
            List<string> vio; lock (sync) vio = violations.SelectMany(kv => kv.Value.Select(v => Agents.NameOf(kv.Key) + ": " + v)).ToList();
            if (vio.Count > 0) { p.AppendLine("[규칙 위반]"); foreach (var v in vio) p.AppendLine("- " + v); p.AppendLine(); }
            p.AppendLine("[작업 폴더] " + workdir); p.AppendLine();
            // 품질 핵심: 사용자가 받는 답은 '요약의 요약'이 아니라, 팀장이 실제 결과물을 직접 읽고 하나로 엮은 본문이어야 한다
            p.AppendLine("[보고 원칙] 인계 메모는 참고용이야. 결과물 파일을 직접 열어 읽고, 사용자가 실제로 원한 답을 하나로 엮어서 써.");
            p.AppendLine("- 질문·아이디어·조사·분석 요청이면: 결과물의 핵심 내용(결론, 근거, 주요 항목)을 보고 안에 직접 써. '파일에 정리했어요'로 끝내지 마.");
            p.AppendLine("- 만들기·수정 요청이면: 무엇이 어떻게 동작하는지, 어떻게 쓰는지, 직접 확인한 결과를 구체적으로 써.");
            p.AppendLine("- 팀원 결과끼리 어긋나거나 빠진 부분이 보이면 숨기지 말고 '남은 문제'에 적어. 업무 목록을 나열하는 데 지면을 쓰지 마.");
            p.AppendLine();
            p.AppendLine("두 부분으로 써.");
            p.AppendLine("1) 먼저 아래 JSON 하나 (요약 — 각 한 문장, 사용자가 한눈에 보게 짧게):");
            p.AppendLine("```json");
            p.AppendLine("{\"made\":\"예: 회사 매뉴얼을 매뉴얼 폴더에 작성해 저장해 놨어요.\",\"fixed\":\"고친 것 한 문장\",\"remaining\":\"남은 문제 한 문장 (없으면 '없어요')\",\"next\":\"사용자가 직접 정해야 할 것 한 문장 (없으면 '없어요')\"}");
            p.AppendLine("```");
            p.AppendLine("2) 그다음 상세 보고 (마크다운 표 금지):");
            p.AppendLine("■ 결과 (사용자가 원한 답의 본문 — 필요한 만큼 충분히)\n■ 확인한 것과 확인 못 한 것\n■ 실행·사용 방법 (해당될 때)\n■ 남은 문제와 사용자가 정할 것" + (vio.Count > 0 ? "\n■ 규칙 위반" : ""));
            // ③ 팀장이 검토했던 세션이 있으면 이어서 쓴다 (결과물을 처음부터 다시 읽지 않음). 없으면 새로 쓴다
            var full = p.ToString();
            var rsid = rw != null && rw == leader ? SessionOf(rw, rt) : null;
            string rtext = null;
            if (rsid != null)
            {
                var sb = new StringBuilder("[최종 보고 — 아까 네가 검토한 결과물을 바탕으로 이어서 써. 파일은 고치지 마]\n[검토 이후 재작업 결과]\n");
                foreach (var x in all.Where(t => t.Title.StartsWith("검토 지적", StringComparison.Ordinal)))
                    sb.AppendLine("■ " + x.Id + " (" + Agents.NameOf(x.Owner) + ") — " + StatusKo(x.Status) + "\n" + Trim(x.Handoff, 2500));
                var at = full.IndexOf("[보고 원칙]", StringComparison.Ordinal);
                rtext = sb.ToString() + "\n" + (at >= 0 ? full.Substring(at) : full);
            }
            var r = RunAgent(leader, full, true, "보고", rsid != null ? "medium" : "high", null, rsid, rtext);
            if (r.Item2 != null && IsQuota(r.Item2, leader) && !stopRequested)
            {
                MarkQuota(leader, r.Item2);
                if (SwitchLeader("의 사용량이 바닥나서")) r = RunAgent(leader, p.ToString(), true, "보고", "high");
            }
            if (!string.IsNullOrWhiteSpace(r.Item1))
            {
                var rep = r.Item1.Trim();
                var bj = Json.Extract(rep);
                var at = rep.IndexOf('■');
                if (at > 0) rep = rep.Substring(at); // 앞의 진행 멘트·요약 JSON은 빼고 상세 보고만
                lock (sync) { finalReport = rep; finalSummary = rep; if (bj != null && Json.Str(bj, "made") != null) finalBrief = Brief(bj); }
            }
            Log(leader, "done", "최종 보고서를 정리했어요.", finalReport, "보고");
        }

        static string StatusKo(string s)
        {
            switch (s) { case "todo": return "대기"; case "doing": return "진행 중"; case "done": return "완료"; case "failed": return "실패"; case "blocked": return "막힘"; case "stopped": return "중단"; }
            return s;
        }

        static string Trim(string s, int n) { if (s == null) return null; s = s.Trim(); return s.Length > n ? s.Substring(0, n) + "…" : s; }

        // CLI 한 번 실행. 반환: (마지막 답변, 오류 또는 null, 사용량)
        // CLI가 너무 오래돼서 고른 모델(예: Opus 5.5)을 못 쓰면, 공식 업데이트를 한 번 받고 다시 시도
        readonly HashSet<string> cliUpdated = new HashSet<string>();
        Tuple<string, string, string> RunAgentWithUpdate(string id, string text, bool readOnly, string taskId, string effortOverride = null, List<string> denialsOut = null, string resume = null)
        {
            var r = TimedAgentOnce(id, text, readOnly, taskId, effortOverride, denialsOut, resume, resume == null ? "새 호출" : "이전 세션 이어 쓰기");
            var err = (r.Item2 ?? "") + " " + (r.Item1 ?? "");
            bool tooOld = System.Text.RegularExpressions.Regex.IsMatch(err, @"does not support this model|or newer is required|claude update|please upgrade|update the cli", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (r.Item2 != null && tooOld && !stopRequested)
            {
                bool first; lock (sync) first = cliUpdated.Add(id);
                var info = Info(id);
                if (first && info != null && info.Path != null)
                {
                    Log(id, "memory", "제 프로그램(CLI)이 오래돼서 이 모델을 못 써요. 공식 업데이트를 받고 다시 할게요.", Short(r.Item2, 300), taskId);
                    var cmd = id == "claude" ? "update" : id == "codex" ? null : "update";
                    Tuple<int, string> up = null;
                    if (cmd != null) up = Agents.RunQuick(info.Path, cmd, 300000);
                    else up = Agents.RunQuick("cmd.exe", "/c npm install -g @openai/codex@latest", 300000);
                    Log(id, "memory", "업데이트를 마쳤어요. 이어서 할게요.", up != null ? Short(up.Item2, 400) : null, taskId);
                    r = TimedAgentOnce(id, text, readOnly, taskId, effortOverride, denialsOut, resume, "CLI 업데이트 이후 재실행");
                }
            }
            return r;
        }

        // ───── 세션 이어 쓰기: 같은 AI가 같은 업무를 다시 할 때 이미 읽은 맥락을 그대로 이어 받는다 ─────
        readonly Dictionary<string, string> agentSessions = new Dictionary<string, string>(); // "팀원|업무" → 세션 id
        static bool KeepsSession(string taskId)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(taskId ?? "", @"^T\d+$") || (taskId ?? "").StartsWith("검토", StringComparison.Ordinal);
        }
        internal string SessionOf(string agent, string taskId)
        {
            string s; lock (sync) agentSessions.TryGetValue(agent + "|" + taskId, out s); return s;
        }
        // 코덱스 이어 쓰기는 --add-dir 를 받지 않아, 제한 모드에서 추가 폴더가 필요하면 새로 시작한다
        bool CanResume(string agent)
        {
            lock (sync) return !(agent == "codex" && !auto && extraDirs.Count > 0);
        }
        static bool ResumeMissing(string err)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(err ?? "", @"no conversation found|conversation .*not found|session .*not found|could not find (the )?(session|conversation|thread)|thread .*not found|세션을 찾", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        Tuple<string, string, string> RunAgentOnce(string id, string text, bool readOnly, string taskId, string effortOverride = null, List<string> denialsOut = null, int timeoutMs = 0, string resume = null)
        {
            // 계획·검토·보고·복구 협의처럼 JSON이나 보고서를 내는 단계에는 잡담 지시를 붙이지 않는다 (출력 토큰·형식 오류 감소)
            // 설정에서 '팀원 수다'를 켰을 때만 붙인다 (기본은 꺼서 출력 토큰 절약)
            if (Chatter && System.Text.RegularExpressions.Regex.IsMatch(taskId ?? "", @"^T\d+$"))
            text += "\n\n[진행 중 말하기] 사무실에서 옆자리 동료에게 말하듯, 짧고 자연스러운 한국어로 중간중간 말해 줘. 보고서체·기계적인 문장은 피하고 사람처럼. "
                + Persona(id) + " "
                + "예) '자료부터 쭉 훑어볼게요.', '아, 표가 하나 더 있었네요. 이것도 넣을게요.', '여기까진 됐고, 이제 필터 버튼 붙일 차례예요.' "
                + "걱정되거나 확인이 필요한 점이 생기면 '우려:'로 시작하는 한 문장으로 따로 말해 줘. "
                + "명령 출력이나 코드는 말에 그대로 붙이지 마.";
            text = WarningBlock(id) + text; // 규칙을 어긴 적이 있으면 맨 앞에 강한 경고
            var info = Info(id);
            string[] ms;
            lock (sync) if (!modelSettings.TryGetValue(id, out ms)) ms = new string[2];
            if (id == "gemini" && geminiModelOverride != null) ms = new[] { geminiModelOverride, ms[1] };
            // 모델을 따로 고르지 않았으면 그 AI의 기본 모델 (클로드 = Opus 5.5)
            if (string.IsNullOrEmpty(ms[0]) && id == "claude" && info != null && info.DefaultModel != null) ms = new[] { info.DefaultModel, ms[1] };
            bool useOverride = autoEffort || (soloRun && taskId == "검토");
            var eff = useOverride && effortOverride != null ? Agents.FitEffort(info, effortOverride) : ms[1];
            // agy에서 Gemini가 아닌 모델(Claude·GPT)로 돌 때는 --effort 옵션을 받지 않는다
            if (id == "gemini" && ms[0] != null && !ms[0].StartsWith("gemini", StringComparison.OrdinalIgnoreCase)) eff = null;
            List<string> mcpNames; bool full;
            lock (sync) { mcpNames = agents.SelectMany(a => a.McpNames).Distinct().ToList(); full = auto; }
            if (resume != null && !CanResume(id)) resume = null;
            // 업무·검토 호출은 세션을 남겨 재시도·재작업·최종 보고에서 이어 쓴다. 클로드는 id를 미리 정해 둔다
            string newSession = resume == null && KeepsSession(taskId) && id == "claude" ? Guid.NewGuid().ToString() : null;
            if (newSession != null) Sessions.MarkTeam(newSession);
            string sid = resume ?? newSession;
            var built = Agents.BuildArgs(id, text, workdir, readOnly, full, ms[0], eff, imageAttachments, extraDirs, mcpNames, resume, newSession);
            var parser = OutputParser.For(id);
            parser.Emit = (kind, msg, detail) =>
            {
                if (kind == "think") return;
                if (kind == "say" && Json.Extract(msg) != null && msg.TrimStart().StartsWith("{") || kind == "say" && msg.Contains("```json"))
                {
                    // 계획·검토 JSON은 시스템 상세로 (앞의 자연어 문장은 살린다)
                    var at = msg.IndexOf("```json");
                    var head = at > 0 ? msg.Substring(0, at).Trim() : "";
                    if (head.Length > 0) Log(id, "say", head, null, taskId);
                    Log(id, "technical", "정리한 결과(JSON)", msg, taskId);
                    return;
                }
                if (kind == "error") kind = "technical";
                if (kind == "say")
                {
                    // '우려:'로 시작하는 줄은 따로 표시
                    var lines = msg.Split('\n');
                    var normal = lines.Where(l => !IsConcern(l)).ToArray();
                    foreach (var l in lines.Where(IsConcern)) Log(id, "concern", l.Trim().TrimStart('-', '*', ' ', '⚠').Trim(), null, taskId);
                    var rest = string.Join("\n", normal).Trim();
                    if (rest.Length > 0) Log(id, "say", rest, null, taskId);
                    return;
                }
                Log(id, kind, msg, detail, taskId);
            };
            parser.RateLimit = Usage.ClaudeRate;
            parser.Wrote = path => CheckWrite(id, taskId, readOnly, path);
            var droneKeys = new List<string>();
            parser.Sub = (subId, start, what) =>
            {
                var key = id + "|" + (taskId ?? "") + "|" + subId;
                if (start)
                {
                    lock (sync) { if (drones.ContainsKey(key)) return; drones[key] = what ?? "보조 작업"; droneKeys.Add(key); }
                    Log(id, "drone", Pick(new[] { "보조 드론을 띄웠어요: ", "드론아, 이거 좀 맡아 줘: ", "손이 모자라서 드론 하나 띄울게요: " }) + Short(what, 80), what, taskId);
                }
                else { lock (sync) drones.Remove(key); }
            };
            var err = new StringBuilder();
            Process p;
            StreamWriter raw = null;
            System.Threading.Timer deadline = null;
            int timedOut = 0;
            try
            {
                var rawPath = Path.Combine(workdir, ".aiteam", runId, "raw-" + taskId + "-" + id + ".jsonl");
                raw = new StreamWriter(rawPath, true, new UTF8Encoding(false));
            }
            catch { }
            string pkey = id + "#" + (taskId ?? "") + "#";
            try
            {
                var psi = Agents.MakePsi(info.Path, built.Item1, workdir);
                p = new Process { StartInfo = psi };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (err) { if (err.Length < 20000) err.AppendLine(e.Data); } };
                p.Start();
                if (timeoutMs > 0) deadline = new System.Threading.Timer(_ =>
                {
                    try { if (!p.HasExited) { Interlocked.Exchange(ref timedOut, 1); Agents.Kill(p); } } catch { }
                }, null, timeoutMs, Timeout.Infinite);
                p.BeginErrorReadLine();
                if (sid != null && KeepsSession(taskId)) RememberSession(id, taskId, sid);
                pkey += p.Id; lock (sync) procs[pkey] = p;
                if (built.Item2)
                {
                    var w = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false));
                    w.Write(text); w.Flush(); w.Close();
                }
                else p.StandardInput.Close();

                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    if (raw != null) { raw.WriteLine(Mask(line)); raw.Flush(); }
                    // 코덱스(thread_id)·제미나이(conversation_id)는 출력에서 세션 id를 얻는다
                    if (sid == null && (line.Contains("\"thread_id\"") || line.Contains("\"conversation_id\"") || line.Contains("\"session_id\"")))
                    {
                        var sev = Json.Parse(line);
                        sid = Json.Str(sev, "thread_id") ?? Json.Str(sev, "conversation_id") ?? Json.Str(sev, "session_id");
                        if (sid != null && KeepsSession(taskId)) RememberSession(id, taskId, sid);
                    }
                    try { parser.Line(line); } catch (Exception ex) { Log(id, "info", "출력 해석 오류: " + ex.Message, line, taskId); }
                }
                p.WaitForExit();
                lock (sync) procs.Remove(pkey);
                Usage.AddTokens(id, parser.InTok, parser.OutTok);
                if (parser.Denials.Count > 0)
                {
                    if (denialsOut != null) denialsOut.AddRange(parser.Denials);
                    Log(id, "concern", "도구 실행 거절 " + parser.Denials.Count + "건의 원인을 구분해 확인할게요.", string.Join("\n", parser.Denials.ToArray()), taskId);
                }
                var error = parser.Error;
                if (Interlocked.CompareExchange(ref timedOut, 0, 0) != 0) error = "복구 협의 응답 시간 초과. 검토를 통과한 것으로 처리하지 않습니다.";
                if (error == null && p.ExitCode != 0 && !stopRequested)
                {
                    string e2; lock (err) e2 = err.ToString().Trim();
                    error = "종료 코드 " + p.ExitCode + (e2.Length > 0 ? ": " + Tail(e2, 600) : "");
                }
                if (error != null && error.IndexOf("authentication", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // 이 AI의 로그인이 실제로 끊겼으면 로그인 창을 바로 연다 (명령을 따로 입력할 필요 없음, 로그인되면 창은 저절로 닫힘)
                    if (RefreshAgents && Agents.Order.Contains(id) && !Agents.CheckLogin(id))
                        error += Installer.Login(id) == null ? "\n→ 로그인 창을 열었어요. 브라우저에서 로그인만 하면 돼요." : "\n→ 설정의 '로그인하기' 버튼으로 로그인해 주세요.";
                }
                return Tuple.Create(parser.FinalText, error, parser.Usage);
            }
            catch (Exception ex)
            {
                lock (sync) procs.Remove(pkey);
                return Tuple.Create("", "실행 실패: " + ex.Message, (string)null);
            }
            finally { if (deadline != null) deadline.Dispose(); if (raw != null) raw.Dispose(); lock (sync) foreach (var k in droneKeys) drones.Remove(k); } // 끝나면 드론 회수
        }

        static bool SameFile(string a, string b)
        {
            Func<string, string> n = s => (s ?? "").Replace('\\', '/').TrimStart('.', '/').ToLowerInvariant();
            var x = n(a); var y = n(b);
            return x == y || x.EndsWith("/" + y) || y.EndsWith("/" + x);
        }

        // 제미나이 대체 모델: agy가 지금 제공하는 목록에서 고른다 (모델이 바뀌어도 자동으로 새 것으로)
        //   우선순위: Claude Sonnet 최신 → Claude Opus 최신 → 그 밖의 Gemini 아닌 모델. 반환 [id, 화면 이름]
        string[] GeminiAlt()
        {
            AgentInfo g; lock (sync) g = agents.FirstOrDefault(a => a.Id == "gemini");
            if (g == null) return new string[] { null, null };
            var list = g.Models.Select(m => new[] { Json.Str(m, "id"), Json.Str(m, "name") }).Where(m => m[0] != null && !m[0].StartsWith("gemini")).ToList();
            Func<string, string[]> best = prefix => list.Where(m => m[0].StartsWith(prefix)).OrderByDescending(m => m[0], StringComparer.Ordinal).FirstOrDefault();
            var pick = best("claude-sonnet") ?? best("claude-opus") ?? list.FirstOrDefault();
            return pick ?? new string[] { null, null };
        }

        // 지금 실제로 쓰는 모델과 그 모델이 쓰는 한도 묶음 (화면 표시용)
        public Dictionary<string, object> ActiveModel(string id)
        {
            var d = new Dictionary<string, object>(); d["model"] = null; d["name"] = null; d["note"] = null; d["group"] = null;
            string[] ms; lock (sync) modelSettings.TryGetValue(id, out ms);
            AgentInfo info; lock (sync) info = agents.FirstOrDefault(a => a.Id == id);
            var chosen = ms != null ? ms[0] : null;
            if (id == "gemini")
            {
                if (Usage.GeminiNeedsThirdParty() && (chosen == null || chosen.StartsWith("gemini")))
                {
                    var alt = GeminiAlt();
                    d["model"] = alt[0]; d["name"] = alt[1]; d["group"] = "thirdparty";
                    d["note"] = "Gemini 한도를 다 써서 " + (alt[1] ?? alt[0] ?? "다른 모델") + "로 대신 일해요";
                    return d;
                }
                d["group"] = chosen != null && !chosen.StartsWith("gemini") ? "thirdparty" : "gemini";
            }
            d["model"] = chosen ?? (info != null ? info.DefaultModel : null);
            var nm = info == null || d["model"] == null ? null : info.Models.Where(m => Json.Str(m, "id") == (string)d["model"]).Select(m => Json.Str(m, "name")).FirstOrDefault();
            d["name"] = nm ?? d["model"];
            return d;
        }

        // ───── 규칙 위반: 해당 AI에게 강하게 지적하고, 이후 지시에 경고를 붙인다 ─────
        readonly Dictionary<string, List<string>> violations = new Dictionary<string, List<string>>();
        Dictionary<string, object> finalBrief;

        static Dictionary<string, object> Brief(object b)
        {
            var d = new Dictionary<string, object>();
            foreach (var k in new[] { "made", "fixed", "remaining", "next" }) d[k] = Json.Str(b, k) ?? "";
            return d;
        }

        void Violate(string agent, string rule, string taskId)
        {
            if (agent == null) return;
            lock (sync)
            {
                if (!violations.ContainsKey(agent)) violations[agent] = new List<string>();
                if (violations[agent].Contains(rule)) return;
                violations[agent].Add(rule);
            }
            Log("system", "violation", "⚠ " + Agents.NameOf(agent) + " 씨, 규칙 위반이에요: " + rule + " — 다음부터 반드시 지켜 주세요. 반복되면 업무에서 빠지게 돼요.", null, taskId);
        }

        string WarningBlock(string agent)
        {
            List<string> v; lock (sync) violations.TryGetValue(agent, out v);
            if (v == null || v.Count == 0) return "";
            return "[⚠ 강한 경고 — 너(" + Agents.NameOf(agent) + ")는 이번 작업에서 아래 규칙을 어겼다. 이번 업무에서는 절대 반복하지 마. 반복하면 업무에서 제외된다]\n- "
                   + string.Join("\n- ", v.ToArray()) + "\n\n";
        }

        // 파일을 고친 위치 점검: 읽기 전용 단계에서 고쳤거나, 담당이 아닌 파일을 고치면 위반
        void CheckWrite(string agent, string taskId, bool readOnly, string path)
        {
            try
            {
                var full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(workdir, path));
                var wd = workdir.TrimEnd('\\') + "\\";
                if (!full.StartsWith(wd, StringComparison.OrdinalIgnoreCase) || full.IndexOf("\\.aiteam\\", StringComparison.OrdinalIgnoreCase) >= 0) return;
                var name = full.Substring(wd.Length);
                if (!readOnly) lock (sync) { writtenFiles.Add(full); ObserveWorkFile(full, "도구 기록"); }
                if (readOnly) { Violate(agent, "파일을 고치면 안 되는 단계(계획·검토·보고)에서 '" + name + "'을 고쳤어요", taskId); return; }
                TaskItem t; lock (sync) t = tasks.FirstOrDefault(x => x.Id == taskId);
                if (t != null && t.ReadOnly) { Violate(agent, "파일을 고치지 않기로 한 조사·확인 업무에서 '" + name + "'을 고쳤어요 (동시에 일하는 팀원과 겹칠 수 있음)", taskId); return; }
                if (t == null || t.Files.Count == 0) return;
                var mine = t.Files.Select(f => System.Text.RegularExpressions.Regex.Replace(f ?? "", @":\d+$", "")).ToList();
                bool ok = mine.Any(f =>
                {
                    var ff = Path.IsPathRooted(f) ? f : Path.Combine(workdir, f);
                    try { ff = Path.GetFullPath(ff); } catch { }
                    return SameFile(ff, full) || full.StartsWith(ff.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || SameFile(f, name);
                });
                if (!ok) Violate(agent, "담당이 아닌 파일 '" + name + "'을 고쳤어요 (담당: " + string.Join(", ", mine.Select(Path.GetFileName).ToArray()) + ")", taskId);
            }
            catch { }
        }

        // 팀원별 말투 (성격)
        static string Persona(string id)
        {
            switch (id)
            {
                case "claude": return "너의 말투: 차분하고 생각이 깊은 팀장. 이유를 한마디 곁들여 설명하고, 팀원을 챙긴다. 예) '이건 순서가 중요해서, 조사부터 끝내고 나눌게요.'";
                case "codex": return "너의 말투: 시원시원하고 손이 빠른 개발자. 짧고 경쾌하게, 가끔 가벼운 농담. 예) '오케이, 바로 갑니다.', '한 방에 붙었네요. 다음!'";
                case "gemini": return "너의 말투: 호기심 많고 꼼꼼한 조사 담당. 찾은 걸 신나게 공유한다. 예) '오, 이거 흥미로운데요? 원문에 표가 5개나 있어요.'";
            }
            return "";
        }

        static bool IsConcern(string line)
        {
            var t = line.Trim().TrimStart('-', '*', ' ', '⚠', '>').Trim();
            return t.StartsWith("우려:") || t.StartsWith("우려 :") || t.StartsWith("**우려");
        }

        static string Tail(string s, int n) { return s.Length > n ? "…" + s.Substring(s.Length - n) : s; }

        void SaveSnapshot()
        {
            lock (sync)
            {
                Dictionary<string, object> st;
                    if (workdir == null || runId == null) return; st = State(long.MaxValue);
                    // 관리자 권한으로 다시 열었을 때 이어서 하기 위한 정보
                    st["promptFull"] = prompt; st["historyBlock"] = historyBlock; st["images"] = imageAttachments; st["reworkRounds"] = reworkRounds;
                    st["toolsPrepared"] = toolsPrepared; st["openResults"] = OpenResults; st["chatter"] = Chatter; st["crossCheck"] = CrossCheckRecovery; st["preset"] = Preset;
                    st["writtenFiles"] = writtenFiles.ToList(); st["soloReviewEffort"] = soloReviewEffort;
                    SaveWorkEvidence(st);
                    st["modelSettings"] = modelSettings.ToDictionary(kv => kv.Key, kv => (object)new Dictionary<string, object> { { "model", kv.Value[0] }, { "effort", kv.Value[1] } });
                st.Remove("events");
                var path = Path.Combine(workdir, ".aiteam", runId, "board.json");
                var pending = path + ".pending";
                File.WriteAllText(pending, Json.Stringify(st), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(pending, path, null); else File.Move(pending, path);
            }
        }
    }
}
