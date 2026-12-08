using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AITeam
{
    partial class Team
    {
        readonly Dictionary<string, object> helpRequests = new Dictionary<string, object>();
        readonly Dictionary<string, string> helpAnswers = new Dictionary<string, string>();
        string helpReturnPhase;
        bool reviewPassed;
        // 실패 시 교차 검토: 켜면 실패 담당이 대안을 쓰고 다른 AI 둘이 검토·결과 확인까지 한다 (호출 6~9회 추가).
        // 기본은 꺼서 같은 담당이 오류 내용을 받아 1회 재시도하고, 그래도 안 되면 사용자에게 묻는다.
        public bool CrossCheckRecovery = false;
        // 단계 사이에 설치·로그인 상태를 다시 읽는다 (검증 프로그램은 가짜 실행기를 쓰므로 끈다)
        internal bool RefreshAgents = true;

        // ───── 진행 중 추가 지시: 일하는 도중에 사용자가 더 말하면 반영한다 ─────
        //  실행 중인 업무가 있으면 그 AI를 멈추고 같은 세션을 이어서 새 지시를 반영한다.
        //  실행 중인 업무가 없으면(검토 중 등) 모아 뒀다가 다음 업무 시작 때나 검토가 끝난 뒤 반영한다.
        readonly List<string> pendingNotes = new List<string>();
        readonly HashSet<string> interrupted = new HashSet<string>();

        public string AddNote(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return "추가로 할 말을 적어 주세요.";
            List<KeyValuePair<string, Process>> running;
            lock (sync)
            {
                if (!Busy) return "지금 진행 중인 일이 없어요. 그냥 보내면 이어서 말하기로 시작해요.";
                if (phase == "summary") return "최종 보고를 정리하는 중이에요. 끝난 뒤 이어서 말해 주세요.";
                if (phase == "needs_input" || phase == "review_waiting") return "지금은 팀이 질문에 대한 답을 기다리고 있어요. 질문 칸에 답해 주세요.";
                pendingNotes.Add(Mask(text));
                running = procs.Where(kv => System.Text.RegularExpressions.Regex.IsMatch(kv.Key.Split('#').ElementAtOrDefault(1) ?? "", @"^T\d+$")).ToList();
                foreach (var kv in running) interrupted.Add(kv.Key.Split('#')[1]);
            }
            Log("user", "note", text);
            if (running.Count > 0)
            {
                Log("system", "memory", "추가로 하신 말을 바로 전할게요. 하던 AI가 잠깐 멈췄다가 같은 작업을 이어서 반영해요.");
                foreach (var kv in running) Agents.Kill(kv.Value);
            }
            else Log("system", "memory", "추가로 하신 말을 받아 뒀어요. 지금 단계가 끝나면 바로 반영할게요.");
            SaveSnapshot();
            return null;
        }

        // 멈춘 업무가 이어서 반영할 추가 지시 (그 업무가 멈춤 대상이었을 때만)
        string TakeInterruptNote(string taskId)
        {
            lock (sync)
            {
                if (!interrupted.Remove(taskId ?? "") || pendingNotes.Count == 0) return null;
                return TakeQueuedNotes(taskId);
            }
        }
        string TakeQueuedNotes(string taskId = null)
        {
            lock (sync)
            {
                if (pendingNotes.Count == 0) return null;
                var s = string.Join("\n", pendingNotes.Select(n => "- " + n).ToArray());
                if (taskId != null)
                {
                    string older; inFlightNotes.TryGetValue(taskId, out older);
                    inFlightNotes[taskId] = older == null ? s : older + "\n" + s;
                }
                pendingNotes.Clear(); return s;
            }
        }
        static string NoteBlock(string notes)
        {
            return "[사용자가 진행 중에 추가로 말했어 — 꼭 반영해]\n" + notes + "\n지금까지 한 작업은 유지하고, 현재 파일 상태를 먼저 확인한 뒤 이 말을 반영해서 마무리해.";
        }
        bool toolsPrepared;
        long lastCheckpoint;

        public string AnswerHelp(string id, string answer)
        {
            lock (sync)
            {
                if (id == null || !helpRequests.ContainsKey(id)) return "답변을 기다리는 질문이 없습니다.";
                if (string.IsNullOrWhiteSpace(answer)) return "확인한 내용이나 진행할 방법을 적어 주세요.";
                if (helpAnswers.ContainsKey(id)) return "이미 답변을 받았습니다.";
                helpAnswers[id] = answer.Trim();
                return null;
            }
        }

        // autoResolve: 사용자가 답하지 않아도 저절로 풀리는 조건 (예: 로그인 창에서 로그인 완료). 3초마다 확인해 참이면 자동으로 이어간다.
        string AskForHelp(string taskId, string question, string detail, bool review = false, Func<bool> autoResolve = null, string autoAnswer = null)
        {
            var key = Guid.NewGuid().ToString("N");
            lock (sync)
            {
                if (stopRequested) return null;
                if (helpRequests.Count == 0) helpReturnPhase = phase;
                phase = review ? "review_waiting" : "needs_input";
                helpRequests[key] = new Dictionary<string, object> { { "id", key }, { "taskId", taskId }, { "question", Mask(question) }, { "detail", Mask(detail) }, { "category", review ? "review" : "work" } };
            }
            Log("system", "approval", question, detail, taskId);
            try { CaptureCheckpoints("사용자 답변 대기"); }
            catch (Exception ex) { lock (sync) { var q = (Dictionary<string, object>)helpRequests[key]; q["detail"] = Mask(detail + "\n진행 기록 저장 문제: " + ex.Message); } }
            string answer = null;
            int tick = 0;
            while (!stopRequested)
            {
                lock (sync) if (helpAnswers.TryGetValue(key, out answer)) break;
                Thread.Sleep(250);
                if (autoResolve != null && ++tick % 12 == 0)
                {
                    bool done = false; try { done = autoResolve(); } catch { }
                    if (done) { answer = autoAnswer ?? "자동으로 확인됨"; Log("system", "info", answer, null, taskId); break; }
                }
            }
            lock (sync)
            {
                helpRequests.Remove(key); helpAnswers.Remove(key);
                if (helpRequests.Count == 0 && (phase == "needs_input" || phase == "review_waiting")) phase = helpReturnPhase ?? "working";
                if (answer != null && !review)
                {
                    var task = tasks.FirstOrDefault(t => t.Id == taskId);
                    if (task != null) task.Detail += "\n[사용자가 확인한 내용] " + answer;
                    else prompt += "\n[사용자가 확인한 내용: " + taskId + "] " + answer;
                }
            }
            try { SaveSnapshot(); } catch (Exception ex) { Log("system", "concern", "진행 기록 저장 위치를 확인해야 합니다.", ex.Message); }
            return answer;
        }

        void CaptureCheckpoints(string reason)
        {
            lock (sync)
            {
                foreach (var t in tasks.Where(t => t.Status != "done"))
                {
                    var recent = events.Where(e => e.Task == t.Id && (e.Kind == "say" || e.Kind == "cmd-ok" || e.Kind == "error" || e.Kind == "handoff")).Reverse().Take(8).Reverse();
                    t.Checkpoint = reason + "\n최근 진행 기록(완료 판정이 아님):\n" + string.Join("\n", recent.Select(e => Short(e.Text, 500)));
                    if (t.Remaining.Count == 0) t.Remaining.Add("완료 조건을 실제 결과와 대조: " + t.Title);
                    t.Resume = true;
                }
                lastCheckpoint = Now();
            }
            SaveSnapshot();
        }

        static string PathKey(string dir, string value)
        {
            try
            {
                var p = System.Text.RegularExpressions.Regex.Replace(value ?? "", @":\d+$", "");
                if (string.IsNullOrWhiteSpace(p) || p.IndexOfAny(new[] { '*', '?' }) >= 0) return null;
                return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(dir, p)).TrimEnd('\\', '/');
            }
            catch { return null; }
        }

        internal static bool FilesConflict(string dir, TaskItem a, TaskItem b)
        {
            // 파일을 고치지 않는 조사·확인 업무는 누구와도 겹치지 않으니 동시에 진행한다
            if (a.ReadOnly || b.ReadOnly) return false;
            // 고치는 업무인데 담당 범위가 정해지지 않았으면 순서대로
            if (a.Files.Count == 0 || b.Files.Count == 0) return true;
            foreach (var f in a.Files) foreach (var g in b.Files)
            {
                var x = PathKey(dir, f); var y = PathKey(dir, g);
                if (x == null || y == null || x.Equals(y, StringComparison.OrdinalIgnoreCase)
                    || x.StartsWith(y + "\\", StringComparison.OrdinalIgnoreCase) || y.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        internal static string GraphError(List<TaskItem> list)
        {
            var left = new HashSet<string>(list.Where(t => t.Status != "done").Select(t => t.Id));
            if (list.Select(t => t.Id).Distinct().Count() != list.Count) return "업무 번호가 중복됐습니다.";
            foreach (var t in list)
                if (t.Deps.Any(d => d == t.Id || !list.Any(x => x.Id == d))) return t.Id + "의 선행 업무 번호가 잘못됐습니다.";
            while (left.Count > 0)
            {
                var ready = list.Where(t => left.Contains(t.Id) && t.Deps.All(d => !left.Contains(d))).Select(t => t.Id).ToList();
                if (ready.Count == 0) return "선행 업무가 서로를 기다립니다: " + string.Join(", ", left);
                foreach (var id in ready) left.Remove(id);
            }
            return null;
        }

        void RepairGraph()
        {
            while (!stopRequested)
            {
                List<TaskItem> list; lock (sync) list = tasks.ToList();
                var error = GraphError(list); if (error == null) return;
                var p = GuideBlock() + "\n의존 관계 오류를 원래 업무 목표에 맞게 고쳐. 업무를 삭제하거나 완료로 바꾸지 마.\n"
                    + error + "\n" + Json.Stringify(list.Select(t => t.ToJson()).ToList())
                    + "\nJSON으로만 답해: {\"dependencies\":[{\"id\":\"T1\",\"deps\":[],\"reason\":\"순서가 맞는 근거\"}]}";
                var r = RunAgent(leader, p, true, "계획 복구", "high");
                var changes = Json.Arr(Json.Extract(r.Item1), "dependencies");
                var candidate = list.Select(t => new TaskItem { Id = t.Id, Status = t.Status, Deps = t.Deps.ToList() }).ToList();
                bool valid = changes.Count == list.Count && changes.Select(x => Json.Str(x, "id")).Distinct().Count() == list.Count;
                foreach (var change in changes)
                {
                    var task = candidate.FirstOrDefault(t => t.Id == Json.Str(change, "id"));
                    if (task == null || string.IsNullOrWhiteSpace(Json.Str(change, "reason"))) { valid = false; break; }
                    task.Deps = Json.Arr(change, "deps").Select(Convert.ToString).ToList();
                }
                if (valid && GraphError(candidate) == null)
                {
                    lock (sync) foreach (var t in tasks) t.Deps = candidate.First(x => x.Id == t.Id).Deps;
                    Log(leader, "plan", "업무를 빠뜨리지 않고 선행 작업 순서를 바로잡았어요.", r.Item1);
                    SaveSnapshot(); return;
                }
                if (AskForHelp("계획 복구", "작업 순서를 자동으로 정리하지 못했어요. 먼저 끝내야 하는 업무나 올바른 순서를 알려 주세요.", error + "\n" + r.Item1) == null) return;
            }
        }

        internal static string CompletionError(string text, string taskId)
        {
            var j = Json.Extract(text);
            // 형식(JSON)을 빠뜨린 것만으로는 실패로 보지 않는다. AI가 스스로 '못 끝냈다·준비 안 됐다'고 밝힌 경우만 이어서 처리한다.
            if (taskId == "도구 준비")
                return Json.Str(j, "ready") == "False" ? "작업에 필요한 도구의 연결 확인이 끝나지 않았습니다. " + Json.Str(j, "question") : null;
            if (taskId.StartsWith("검토", StringComparison.Ordinal))
            {
                // 검토 결과는 판정에 그대로 쓰이므로 summary·issues는 꼭 있어야 한다 (checks는 있으면 참고)
                if (j == null || Json.Get(j, "issues") == null || Json.Str(j, "summary") == null)
                    return "검토 결과(summary, issues)를 JSON으로 받지 못했습니다.";
                if (Json.Str(j, "verified") == null) return "검토 확인 여부(verified)를 받지 못했습니다.";
                if (Json.Arr(j, "issues").Any(x => string.IsNullOrWhiteSpace(Json.Str(x, "problem")) || string.IsNullOrWhiteSpace(Json.Str(x, "evidence"))))
                    return "검토 지적에 문제 내용 또는 실제 근거가 빠졌습니다. 직접 확인한 근거를 보완해 주세요.";
                return null;
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(taskId, @"^T\d+$")) return null;
            var c = Json.Get(j, "completion");
            if (c == null) return null; // 완료 근거를 안 남겼어도 결과는 검토·자동 점검에서 직접 확인한다
            if (Json.Str(c, "done") == "False" || Json.Arr(c, "remaining").Any(x => !string.IsNullOrWhiteSpace(Convert.ToString(x))))
                return "업무를 다 끝내지 못했다고 보고했습니다. " + (Json.Str(c, "question") ?? "") + " 남은 것: " + string.Join(" / ", Json.Arr(c, "remaining").Select(Convert.ToString));
            return null;
        }

        // resume·resumeText: 이 AI의 이전 세션을 이어서, 전체 지시서 대신 새로 알려 줄 것(resumeText)만 보낸다.
        //  이어 쓸 세션을 찾지 못하면 전체 지시서(text)로 새로 시작한다.
        Tuple<string, string, string> RunAgent(string id, string text, bool readOnly, string taskId, string effortOverride = null, List<string> denialsOut = null,
                                               string resume = null, string resumeText = null, bool singleAttempt = false)
        {
            bool taskCall = System.Text.RegularExpressions.Regex.IsMatch(taskId, @"^T\d+$");
            var instruction = taskCall
                ? "\n마지막에 JSON 코드블록 하나로 완료 근거를 붙여: {\"completion\":{\"done\":true,\"completed\":[\"끝낸 단계\"],\"remaining\":[],\"evidence\":[\"실제 확인 방법과 결과\"],\"question\":\"\"}}. 못 끝냈으면 done:false, remaining에 빠짐없이 적고 먼저 다른 방법을 시도해. 사용자 정보가 꼭 필요하면 question에 구체적인 질문을 적어. 거짓 완료나 범위 누락 금지."
                : taskId.StartsWith("검토", StringComparison.Ordinal) ? "\n검토 JSON에 verified(실제 확인 완료 여부), checks(확인 방법과 실제 결과 배열)를 반드시 추가해. 확인하지 못한 필수 항목은 checks에 사유를 적고 verified:false로 응답해. 확인한 결함만 issues에 넣어." : "";
            string who = id, detail = "";
            var tried = new HashSet<string>(); int attempts = 0;
            bool recovered = false;
            lock (sync)
            {
                var saved = tasks.FirstOrDefault(t => t.Id == taskId);
                if (saved != null && !string.IsNullOrWhiteSpace(saved.RecoveryPlan))
                { recovered = true; detail = "\n[저장된 복구 대안과 교차 검토]\n" + saved.RecoveryPlan + "\n현재 파일 상태를 다시 확인한 뒤 이어서 진행해."; }
            }
            string pendingResume = resume != null && resumeText != null && !recovered ? resume : null;
            string pendingText = resumeText;
            if (taskCall)
            {
                string previousNote; lock (sync) inFlightNotes.TryGetValue(taskId, out previousNote);
                if (previousNote != null) { detail += "\n" + NoteBlock(previousNote); pendingText += "\n" + NoteBlock(previousNote); }
            }
            while (!stopRequested)
            {
                while (!stopRequested) { bool wait; lock (sync) wait = paused || (helpRequests.Count > 0 && !helpRequests.Values.Any(x => Json.Str(x, "taskId") == taskId)); if (!wait) break; Thread.Sleep(250); }
                if (stopRequested) break;
                if (Now() - lastCheckpoint > 5000) CaptureCheckpoints("실행 전 진행 지점 저장");
                var denied = new List<string>();
                Tuple<string, string, string> r;
                var rs = pendingResume != null && CanResume(who) ? pendingResume : null;
                pendingResume = null;
                // 모아 둔 추가 지시가 있으면 이 업무에 반영
                if (taskCall) { var queued = TakeQueuedNotes(taskId); if (queued != null) { SaveSnapshot(); if (rs != null) pendingText += "\n\n" + NoteBlock(queued); else detail += "\n\n" + NoteBlock(queued); } }
                try
                {
                    if (rs != null)
                    {
                        Log(who, "memory", "아까 하던 세션을 이어서 할게요. 이미 읽은 내용은 다시 읽지 않아요.", null, taskId);
                        r = RunAgentWithUpdate(who, pendingText + instruction, readOnly, taskId, effortOverride, denied, rs);
                        // 이어 쓸 세션이 없으면(첫 실행이 시작도 못 하고 끝난 경우 등) 전체 지시서로 새로 시작
                        if (r.Item2 != null && ResumeMissing(r.Item2 + " " + r.Item1) && !stopRequested)
                        {
                            denied.Clear();
                            r = RunAgentWithUpdate(who, text + instruction + detail, readOnly, taskId, effortOverride, denied);
                        }
                    }
                    else r = RunAgentWithUpdate(who, text + instruction + detail, readOnly, taskId, effortOverride, denied);
                }
                catch (Exception ex) { r = Tuple.Create<string, string, string>(null, ex.Message, null); }
                if (stopRequested) return r;
                lock (sync) if (paused) return Tuple.Create(r.Item1, "관리자 권한 인계 중", r.Item3);
                // 사용자가 진행 중에 말해서 멈춘 경우: 오류로 보지 않고 같은 세션을 이어서 그 말을 반영한다
                var note = taskCall ? TakeInterruptNote(taskId) : null;
                if (note != null)
                {
                    pendingResume = SessionOf(who, taskId);
                    SaveSnapshot();
                    if (pendingResume != null) pendingText = NoteBlock(note);
                    else detail += "\n\n" + NoteBlock(note) + "\n[멈추기 전까지 한 내용]\n" + Trim(r.Item1, 4000);
                    Log(who, "memory", "추가로 하신 말을 반영해서 이어서 할게요.", note, taskId);
                    continue;
                }
                var completion = Json.Get(Json.Extract(r.Item1), "completion");
                lock (sync)
                {
                    var t = tasks.FirstOrDefault(x => x.Id == taskId);
                    if (t != null)
                    {
                        t.Handoff = Trim(r.Item1, 4000);
                        if (completion != null) { t.Completed = Json.Arr(completion, "completed").Select(Convert.ToString).ToList(); t.Remaining = Json.Arr(completion, "remaining").Select(Convert.ToString).ToList(); }
                    }
                }
                // 제한 모드의 명시적인 도구 승인 요청만 기존 승인 화면으로 전달한다.
                bool fullNow; lock (sync) fullNow = auto;
                if (denialsOut != null && !fullNow && denied.Any(d => FailureKind(d) == "tool_policy"))
                { denialsOut.AddRange(denied); return Tuple.Create(r.Item1, r.Item2 ?? "도구 권한 확인이 필요합니다.", r.Item3); }
                var error = r.Item2 ?? CompletionError(r.Item1, taskId);
                if (singleAttempt) return Tuple.Create(r.Item1, error, r.Item3);
                if (error == null && taskCall && completion == null && !string.IsNullOrWhiteSpace(r.Item1))
                    Log(who, "concern", "우려: 완료 근거(JSON)를 남기지 않았어요. 다시 돌리지 않고 검토·자동 점검에서 결과를 직접 확인할게요.", null, taskId);
                // 실행 중 거절이 있었어도 대안으로 끝냈으면 그대로 통과 (결과는 검토에서 확인). '실패 시 교차 검토'를 켰을 때만 다른 AI가 따로 확인한다.
                if (error == null && denied.Count > 0 && !CrossCheckRecovery) { if (taskCall) lock (sync) inFlightNotes.Remove(taskId); return r; }
                if (error == null && denied.Count > 0)
                {
                    string denialReview;
                    if (PeerVerdicts(who, taskId, "원래 업무:\n" + text + "\n중간 거절 기록:\n" + string.Join("\n", denied) + "\n최종 결과:\n" + r.Item1, true, out denialReview)) { if (taskCall) lock (sync) inFlightNotes.Remove(taskId); return r; }
                    error = string.Join("\n", denied) + "\n거절된 단계 해결 여부 검토:\n" + denialReview;
                }
                if (error == null && !string.IsNullOrWhiteSpace(r.Item1))
                {
                    if (!recovered || !CrossCheckRecovery) { if (taskCall) lock (sync) inFlightNotes.Remove(taskId); return r; }
                    string verification;
                    if (PeerVerdicts(who, taskId, "원래 업무:\n" + text + "\n검토된 대안:\n" + detail + "\n복구 결과:\n" + r.Item1, true, out verification)) { if (taskCall) lock (sync) inFlightNotes.Remove(taskId); return r; }
                    error = "복구 결과의 독립 확인이 통과하지 못했습니다.\n" + verification;
                }
                error = error ?? "응답이 비어 있습니다.";
                CaptureCheckpoints("복구 전 원인: " + error);
                Log(who, "concern", "문제가 남아 있어 원인부터 확인하고 다른 방법으로 이어갈게요.", error, taskId);
                attempts++; tried.Add(who);
                bool quotaError = IsQuota(error, who);
                if (quotaError) MarkQuota(who, error);
                detail = "\n[이전 시도에서 해결할 문제]\n" + error + "\n[이미 진행한 내용]\n" + Trim(r.Item1, 5000)
                    + "\n같은 명령만 반복하지 마. 원인과 대체 도구, 연결, 설정을 조사하고 수정한 뒤 실제로 재확인해. 이미 적용된 변경은 먼저 읽고 중복 적용하지 마.";
                string next; lock (sync) next = soloRun && taskId.StartsWith("검토", StringComparison.Ordinal) ? IndependentReviewer(tried.ToArray()) : Fallback(tried.ToArray());
                // 실패 횟수만으로 담당을 바꾸지 않는다. 사용량 소진일 때만 실행 가능한 담당에게 인계한다.
                if (next != null && quotaError)
                {
                    CaptureCheckpoints("담당 교대: " + who + " → " + next);
                    Log(next, "handoff", "진행 기록과 남은 문제를 받아 이어서 해결할게요.", detail, taskId);
                    lock (sync) { var t = tasks.FirstOrDefault(x => x.Id == taskId); if (t != null) { t.PrevOwner = who; t.Owner = next; } }
                    who = next;
                    continue;
                }
                var question = Json.Str(completion, "question") ?? Json.Str(Json.Extract(r.Item1), "question");
                // 외부 정보가 필요한 경우 불필요한 토론이나 담당 순회를 하지 않는다.
                bool needsUser = FailureKind(error) == "authentication" || !string.IsNullOrWhiteSpace(question) || quotaError || attempts > (CrossCheckRecovery ? 2 : 1);
                if (!needsUser && !CrossCheckRecovery)
                {
                    // 기본: 다른 AI 협의 없이, 같은 담당이 오류 내용과 진단 지침을 받아 한 번 더 시도한다. 그래도 안 되면 사용자에게 묻는다.
                    if (denialsOut != null && NeedsAdmin(error) && !IsAdmin()) return Tuple.Create(r.Item1, error, r.Item3); // 관리자 전환 화면으로
                    detail += "\n[진단 지침]\n" + FailureAdvice(FailureKind(error));
                    Log(who, "plan", "오류 내용을 보고 원인을 확인한 뒤 한 번 더 해 볼게요.", error, taskId);
                    // 같은 AI의 세션을 이어서, 남은 문제만 알려 준다 (전체 지시서·규칙을 다시 보내지 않음)
                    pendingResume = SessionOf(who, taskId);
                    pendingText = "[이어서 — 방금 시도에서 아래 문제가 남았어. 이미 한 작업은 다시 하지 말고 현재 파일 상태를 확인한 뒤 이 문제만 해결해]\n"
                        + error + "\n[진단 지침]\n" + FailureAdvice(FailureKind(error)) + "\n같은 명령만 반복하지 마.";
                    continue;
                }
                if (!needsUser && FailureKind(error) == "connection" && attempts == 1 && string.IsNullOrWhiteSpace(r.Item1))
                    continue; // 출력 없이 끊긴 연결은 현재 상태 확인을 지시한 뒤 한 차례만 재시도
                if (!needsUser)
                {
                    string approvedPlan;
                    if (ReviewRecoveryPlan(who, text, taskId, error, r.Item1, out approvedPlan))
                    {
                        detail += "\n[다른 AI의 검토를 통과한 대안 — 이 방법으로 실행하고 checks를 확인]\n" + approvedPlan;
                        recovered = true;
                        // 실제 권한 상승 요구도 독립 검토 뒤에만 관리자 전환으로 전달한다.
                        if (denialsOut != null && NeedsAdmin(error) && !IsAdmin()) return Tuple.Create(r.Item1, error, r.Item3);
                        continue;
                    }
                    detail += "\n[대안 교차 검토 결과]\n" + approvedPlan;
                }
                if (stopRequested) break;
                // 이 AI 자체의 로그인이 끊겼으면: 로그인 창을 바로 열고, 로그인되는 즉시 같은 업무를 이어간다 (사용자는 브라우저 로그인만)
                Func<bool> loginBack = null; string loginNote = null;
                if (FailureKind(error) == "authentication" && RefreshAgents && Agents.Order.Contains(who) && !Agents.CheckLogin(who))
                {
                    var me = who;
                    var openErr = Installer.Login(me);
                    question = Agents.NameOf(me) + "의 로그인이 끊겼어요. " + (openErr == null ? "로그인 창을 열었으니 브라우저에서 로그인만 해 주세요. 로그인되면 알아서 이어갑니다." : "로그인 창을 열지 못했어요: " + openErr);
                    loginBack = () => Agents.CheckLogin(me);
                    loginNote = Agents.NameOf(me) + " 로그인이 확인돼서 이어서 할게요.";
                    Log(me, "concern", question, null, taskId);
                }
                if (string.IsNullOrWhiteSpace(question)) question = FailureKind(error) == "authentication"
                    ? "로그인·인증 상태 확인이 필요합니다. 아래 오류에 해당하는 서비스에서 로그인한 뒤 알려 주세요. 같은 업무에서 이어갑니다."
                    : "업무를 보존했습니다. 아래 진단·검토에서 남은 정보나 팀원 연결 상태를 확인해 주세요. 답변 후 같은 담당이 이어갑니다.";
                var answer = AskForHelp(taskId, question, detail + "\n" + FailureAdvice(FailureKind(error)), false, loginBack, loginNote);
                if (answer == null) break;
                detail += "\n[사용자 답변]\n" + answer;
                if (!CrossCheckRecovery)
                {
                    pendingResume = SessionOf(who, taskId);
                    pendingText = "[이어서 — 사용자가 아래처럼 답했어. 이 답을 반영해서 하던 업무를 마저 끝내]\n" + answer;
                }
                lock (sync) { quotaOut.Remove(who); leaves.Remove(who); }
                attempts = 0; tried.Clear();
            }
            return Tuple.Create<string, string, string>(null, "사용자가 작업을 중단했습니다.", null);
        }

        void CompleteWork()
        {
            while (!stopRequested)
            {
                lock (sync) { phase = "working"; foreach (var t in tasks.Where(t => t.Status != "done")) { t.Status = "todo"; t.Resume = true; } }
                RepairGraph();
                if (stopRequested) break;
                MeasureStage("실행", Work);
                if (stopRequested) break;
                if (RefreshAgents) GetAgents(true);
                lock (sync) phase = "review";
                bool needsRework = false;
                MeasureStage("검토 전체", () => needsRework = Review());
                if (!needsRework)
                {
                    // 검토 중에 받은 추가 지시가 있으면 끝내지 않고 반영 업무를 만든다 (단독 실행이면 실행자가 세션을 이어서)
                    var notes = TakeQueuedNotes();
                    if (notes != null && !stopRequested)
                    {
                        lock (sync)
                        {
                            var t1 = tasks.FirstOrDefault(x => x.Id == "T1");
                            var owner = soloRun && t1 != null ? t1.Owner : PickOwner(leader);
                            var nt = new TaskItem { Id = "T" + (tasks.Count + 1), Owner = owner, Round = round, Title = "추가 지시 반영",
                                Detail = NoteBlock(notes), Effort = autoEffort ? "medium" : null, ResumeFrom = soloRun && t1 != null && t1.Owner == owner ? "T1" : null };
                            tasks.Add(nt);
                        }
                        SaveSnapshot();
                        Log(leader, "assign", "추가로 하신 말을 반영할게요.", notes);
                        continue;
                    }
                    reviewPassed = true; break;
                }
            }
        }

        static int usageRefreshPending;
        internal static bool TryQueueUsageRefresh(Action refresh)
        {
            if (Interlocked.CompareExchange(ref usageRefreshPending, 1, 0) != 0) return false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { refresh(); } catch { }
                finally { Interlocked.Exchange(ref usageRefreshPending, 0); }
            });
            return true;
        }

        void QueueUsageRefresh()
        {
            if (RefreshAgents) TryQueueUsageRefresh(Usage.Refresh);
        }

        void PrepareTools()
        {
            if (toolsPrepared) return;
            QueueUsageRefresh();
            while (!stopRequested)
            {
                try { McpSetup.EnsurePython(); break; }
                catch (Exception ex)
                {
                    RunAgent(leader, "Python 자동 설치가 막혔어. 공식 배포처와 현재 PC 환경을 조사해 다른 설치 방법으로 해결하고 실행까지 확인해.\n" + ex.Message + "\n" + GuideBlock(), false, "Python 준비", "medium");
                    if (McpSetup.FindPython() == null && AskForHelp("Python 준비", "Python 자동 설치와 대체 방법으로 준비하지 못했어요. 설치 정책·네트워크 설정을 확인해 주세요.", ex.Message) == null) return;
                }
            }
            if (stopRequested) return;
            if (runMode == "reply") { toolsPrepared = true; return; }
            // 외부 프로그램(MCP)이 필요해 보이는 요청에서만 도구 준비 호출을 한다. 그 밖에는 매번 30초~1분을 쓰지 않는다.
            // 프리셋에 MCP 모듈이 있으면 도구 준비를 한다 ('확인 방법'만 적힌 항목은 제외)
            bool presetNeedsTools = presetModules.Any(m => m.IndexOf("mcp", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("hwp", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("powerpoint", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!NeedsToolPrep(prompt) && !presetNeedsTools)
            {
                Log(leader, "plan", "이번 일은 파일·명령 도구로 충분해서 별도 도구 준비 없이 바로 시작할게요.");
                    if (RefreshAgents) GetAgents(true);
            }
            else
            {
            Log(leader, "plan", "맡기신 작업에 맞는 프로그램과 MCP를 확인하고 필요한 연결만 준비할게요.");
            var r = RunAgent(leader, GuideBlock() + "\n[사용자 작업]\n" + prompt
                + (presetModules.Count > 0 ? "\n[사용자가 고른 작업 종류 '" + presetName + "'의 모듈 — 이것부터 연결 여부를 확인]\n" + string.Join("\n", presetModules.ToArray()) : "")
                + "\n이 단계에서는 결과물 자체를 만들지 마. 필요한 프로그램과 도구를 식별하고 MCP의 필요성, 연결 여부를 실제로 확인해."
                + " 필요하면 공식 문서와 신뢰할 수 있는 배포처를 조사하고 적합한 MCP를 짧게 추천한 뒤 설치, 등록, 간단한 읽기 호출로 연결을 확인해."
                + " 관계없는 MCP나 Office 프로그램은 설치하지 마. MCP보다 기존 공식 도구가 적합하면 근거와 함께 사용해도 돼."
                + " 로그인이나 사용자 설정이 꼭 필요하면 구체적인 질문을 작성해. 마지막 JSON: {\"ready\":true,\"recommendation\":\"사용할 도구와 이유\",\"evidence\":[\"실제 연결 확인 결과 또는 추가 연결이 불필요한 근거\"],\"question\":\"\"}", false, "도구 준비", "medium");
            if (stopRequested) return;
            Log(leader, "plan", Json.Str(Json.Extract(r.Item1), "recommendation") ?? "작업에 맞는 도구 준비를 마쳤어요.", r.Item1);
            if (RefreshAgents) GetAgents(true);
            }

            toolsPrepared = !stopRequested;
            SaveSnapshot();
        }

        static readonly string[] ToolHints = { "hwp", "한글", "한/글", "ppt", "파워포인트", "powerpoint", "엑셀", "excel", "xlsx", "word", "docx", "워드",
            "unity", "유니티", "blender", "블렌더", "photoshop", "포토샵", "illustrator", "figma", "피그마", "mcp", "브라우저", "browser", "크롬", "chrome" };
        static bool NeedsToolPrep(string text)
        {
            var t = (text ?? "").ToLowerInvariant();
            return ToolHints.Any(h => t.Contains(h));
        }

        void FinishRun()
        {
            lock (sync)
            {
                if (!stopRequested && (tasks.Count == 0 || tasks.Any(t => t.Status != "done") || !reviewPassed))
                    throw new InvalidOperationException("완료 조건을 충족하지 않은 업무가 남아 있습니다.");
            }
            // 팀 작업은 팀장이 실제 결과물을 읽고 하나로 엮은 최종 답을 쓴다 (전에는 검토자 요약이 그대로 최종 답이 됐음)
            if (!stopRequested && !handledDirect)
            {
                try { Summarize(); }
                catch (Exception ex) { Log("system", "concern", "최종 보고를 쓰지 못해 검토 결과로 대신 보여 드려요.", ex.Message); }
            }
            lock (sync)
            {
                phase = stopRequested ? "stopped" : "done"; endTs = Now();
            }
            CaptureCheckpoints(stopRequested ? "중단 시점 저장" : "완료 확인");
            Log("system", stopRequested ? "memory" : "done", stopRequested ? "하던 단계와 남은 업무를 저장했어요. 이어서 할 수 있어요." : "요청한 업무와 검토를 모두 마쳤어요.");
            if (!stopRequested && runMode != "reply") ShowResults();
        }

        void RecoverUnexpected(Exception error)
        {
            while (!stopRequested)
            {
                try
                {
                    if (AskForHelp("진행 복구", "진행 상태를 보존했어요. 아래 문제를 해결할 설정이나 자료를 확인해 주세요. 답변 후 남은 업무부터 이어갑니다.", error.Message) == null) break;
                    PrepareTools();
                    if (tasks.Count == 0 && !stopRequested) Plan(true, "중단 원인: " + error.Message);
                    CompleteWork(); FinishRun(); return;
                }
                catch (Exception ex) { error = ex; Thread.Sleep(500); }
            }
            lock (sync) { phase = "stopped"; endTs = Now(); }
        }
    }
}
