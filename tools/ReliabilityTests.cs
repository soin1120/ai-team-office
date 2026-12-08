using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AITeam
{
    static class ReliabilityTests
    {
        internal static readonly string TestRoot = Path.Combine(Path.GetTempPath(), "aiteam-reliability-" + Guid.NewGuid().ToString("N"));

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
            if (args.Length > 0) return FakeAgent(args);
            int status = 0;
            try
            {
                Directory.CreateDirectory(TestRoot);
                Sessions.TeamSessionsPath = Path.Combine(TestRoot, "team-sessions.txt");
                Team.RunReliabilityTests();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); status = 1; }
            finally
            {
                try { Team.CleanupReliabilityData(TestRoot); }
                catch (Exception ex) { Console.Error.WriteLine(ex); status = 1; }
            }
            return status;
        }

        static int FakeAgent(string[] args)
        {
            bool codex = args[0] == "exec", gemini = args.Contains("--print-timeout");
            var input = gemini ? args[Array.IndexOf(args, "-p") + 1] : Console.In.ReadToEnd();
            var id = codex ? "codex" : gemini ? "gemini" : "claude";
            var scenario = Environment.GetEnvironmentVariable("AITEAM_TEST_SCENARIO");
            if (scenario == "stop") { Thread.Sleep(30000); return 0; }
            if (input.Contains("작업 종류 프리셋"))
            {
                var recommendation = Json.Stringify(new { icon = "★", guide = "FIXTURE_GUIDE", modules = new[] { "fixture" } });
                Console.WriteLine(Json.Stringify(new { type = "item.completed", item = new { type = "agent_message", text = recommendation } }));
                return 0;
            }
            var countPath = Path.Combine(Environment.CurrentDirectory, id + "-calls.txt");
            int n = File.Exists(countPath) ? int.Parse(File.ReadAllText(countPath)) : 0;
            File.WriteAllText(countPath, (++n).ToString());
            bool proposal = input.Contains("[복구 대안 작성]"), peer = input.Contains("[복구 대안 검토]"), verify = input.Contains("[복구 결과 확인]");
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory, id + "-" + n + ".json"), Json.Stringify(new { id = id, proposal = proposal, peer = peer, verify = verify, input = input, args = string.Join(" ", args) }));
            if (scenario == "resumemissing" && args.Contains("--resume"))
            {
                Console.WriteLine(Json.Stringify(new { type = "result", subtype = "error", is_error = true, result = "No conversation found with session ID", num_turns = 0 }));
                return 1;
            }
            if (scenario == "gemini-missing" && gemini && args.Contains("--conversation"))
            {
                Console.WriteLine(Json.Stringify(new { @event = "result", result = new { status = "ERROR", error = "Conversation fixture not found" } }));
                return 1;
            }

            bool quota = scenario == "review-quota" && codex;
            bool error = quota || (scenario == "retry" || scenario == "revise" || scenario == "reject") && id == "claude" && n == 1 || scenario == "help" && !input.Contains("TEST_ANSWER");
            object result;
            if (error) result = quota ? "You've hit your usage limit." : "test connection interrupted";
            else if (proposal) result = new { cause = "fixture 오류", plan = input.Contains("REVISE_REQUIRED") ? "REVISED_PLAN" : "INITIAL_PLAN", evidence = new[] { "fixture 오류 원문 확인" }, checks = new[] { "fixture 결과 대조" } };
            else if (peer || verify)
            {
                bool reject = scenario == "rejectplan" || scenario == "revise" && id == "gemini" && peer && !input.Contains("REVISED_PLAN");
                Thread.Sleep(200);
                result = new { approved = !reject, reason = reject ? "REVISE_REQUIRED" : "fixture 근거 확인", evidence = new[] { "fixture 검사" }, concerns = reject ? new[] { "REVISE_REQUIRED" } : new string[0], alternative = reject ? "REVISE_REQUIRED" : "" };
            }
            else if (input.Contains("검토 담당") || input.Contains("지난 검토에서 확인하지 못한 항목만") || input.Contains("사용자 답변: REVIEW_ANSWER")) result = new { summary = "검토 확인", verified = (scenario != "review-incomplete" || input.Contains("사용자 답변: REVIEW_ANSWER")) && (scenario != "review-retry" || n > 1), checks = new[] { "fixture 파일을 읽어 결과 확인" }, issues = new object[0] };
            else result = new { completion = new { done = true, completed = new[] { "fixture 처리" }, remaining = new string[0], evidence = new[] { "fixture 내용 확인" }, question = "" } };
            var resultText = result is string ? (string)result : Json.Stringify(result);
            if (!(result is string) && resultText.Contains("\"completion\"")) resultText = "■ 결과\nFIXTURE_REPORT\n```json\n" + resultText + "\n```";
            if (codex && error) Console.WriteLine(Json.Stringify(new { type = "error", message = resultText }));
            else if (codex) Console.WriteLine(Json.Stringify(new { type = "item.completed", item = new { type = "agent_message", text = resultText } }));
            else if (gemini) Console.WriteLine(Json.Stringify(new { @event = "result", result = new { status = error ? "ERROR" : "SUCCESS", response = resultText } }));
            else Console.WriteLine(Json.Stringify(new { type = "result", subtype = error ? "error" : "success", is_error = error, result = resultText, num_turns = 1,
                permission_denials = scenario == "resolveddenial" ? new object[] { new { tool_name = "mcp__fixture__read", tool_use_id = "fixture-denial" } } : new object[0] }));
            return error ? 1 : 0;
        }
    }

    partial class Team
    {
        static int checks;
        static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); checks++; Console.WriteLine("PASS: " + name); }
        static Team Fixture(string name)
        {
            var root = Path.Combine(ReliabilityTests.TestRoot, name);
            var t = new Team(); t.RefreshAgents = false; t.leaves.Clear(); t.workdir = root; t.runId = "20261127-120000-001"; t.sessionId = t.runId;
            t.leader = "claude"; t.members.Add("claude"); t.phase = "working"; t.request = t.prompt = "fixture"; t.OpenResults = false;
            t.agents.Add(new AgentInfo { Id = "claude", Name = "테스트", Path = System.Reflection.Assembly.GetExecutingAssembly().Location, LoggedIn = true });
            Directory.CreateDirectory(Path.Combine(root, ".aiteam", t.runId));
            t.tasks.Add(new TaskItem { Id = "T1", Owner = "claude", Title = "fixture", Detail = "fixture", Status = "doing" });
            return t;
        }

        static void AddPeers(Team t)
        {
            foreach (var id in new[] { "codex", "gemini" })
            {
                t.members.Add(id);
                t.agents.Add(new AgentInfo { Id = id, Name = id, Path = System.Reflection.Assembly.GetExecutingAssembly().Location, LoggedIn = true });
            }
        }

        // 근거 있는 움직임: 착수 회의는 실제 발언으로만, 말은 상대가 기록되고, 도구 호출만 행동이 된다
        static void CheckMeetingAndTalk()
        {
            var t = Fixture("meeting"); AddPeers(t);
            t.tasks.Clear();
            t.tasks.Add(new TaskItem { Id = "T1", Owner = "codex", Title = "fixture-a", Detail = "fixture-a" });
            t.tasks.Add(new TaskItem { Id = "T2", Owner = "gemini", Title = "fixture-b", Detail = "fixture-b" });
            t.Kickoff(true);
            var ev = t.events.ToList();
            Check(ev.Any(e => e.Kind == "meeting" && e.Act == "gather") && ev.Any(e => e.Kind == "meeting" && e.Act == "dismiss"), "착수 회의: 모였다가 해산");
            Check(ev.Count(e => e.Task == "회의" && e.Kind == "say" && (e.Agent == "codex" || e.Agent == "gemini") && e.To == "claude") == 2, "착수 회의: 팀원 둘이 팀장에게 실제로 의견을 말함");
            Check(ev.Any(e => e.Kind == "assign" && e.To == "codex") && ev.Any(e => e.Kind == "assign" && e.To == "gemini"), "분담 설명은 담당에게 한 말로 기록");
            Check(!t.meetingActive && t.State(0)["meeting"] == null, "회의가 끝나면 회의 상태 해제");
            var solo = Fixture("meeting-solo"); solo.tasks[0].Status = "todo"; solo.Kickoff(true);
            Check(!solo.events.Any(e => e.Kind == "meeting"), "담당이 한 명이면 회의실에 모이지 않음");
            var sig = (string)t.State(0, null)["boardSig"];
            Check(!t.State(0, sig).ContainsKey("tasks") && t.State(0, "stale").ContainsKey("tasks"), "업무판이 그대로면 폴링 응답에서 뺌");
            t.Log("claude", "tool", "파일 읽기: a.txt"); Check(t.events.Last().Act == "read" && t.events.Last().To == null, "도구 호출 → 실제 행동(read)");
            t.Log("claude", "review", "검토할게요"); Check(t.events.Last().Act == null, "말만으로는 행동을 지어내지 않음");
            t.Log("codex", "say", "x", null, "T1", "codex"); Check(t.events.Last().To == null, "자기 자신에게 한 말은 상대 없음");
        }

        internal static void CleanupReliabilityData(string root)
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Check(!Directory.Exists(root), "테스트 임시 폴더 정리");
        }

        static void CheckWorkEvidence()
        {
            var t = Fixture("work-evidence");
            var deep = Path.Combine(t.workdir, "a", "b", "c", "d", "e"); Directory.CreateDirectory(deep);
            var legacy = Path.Combine(t.workdir, "legacy.txt"); File.WriteAllBytes(legacy, new byte[] { 0xb0, 0xa1 });
            var damaged = Path.Combine(t.workdir, "damaged.txt"); File.WriteAllText(damaged, "기존 UTF-8");
            t.StartWorkTracking(false);
            try
            {
                var generated = Path.Combine(deep, "generated.txt"); File.WriteAllText(generated, "새 파일");
                File.WriteAllBytes(damaged, new byte[] { 0xb0, 0xa1 });
                for (int i = 0; i < 120; i++)
                {
                    lock (t.sync) if (t.changeEvidence.ContainsKey(generated)) break;
                    Thread.Sleep(25);
                }
                Check(t.ProducedFiles().Contains(generated) && t.changeEvidence[generated] == "파일 변경 감지", "깊은 폴더의 스크립트 출력 감지와 출처 기록");
                var findings = AutoCheck(t.workdir, new[] { legacy, damaged }, t.tasks, Now(), t.initialEncoding);
                Check(findings.Any(i => Json.Str(i, "file") == "legacy.txt" && Json.Str(i, "severity") == "MINOR")
                    && findings.Any(i => Json.Str(i, "file") == "damaged.txt" && Json.Str(i, "severity") == "MAJOR"), "작업 전후 인코딩을 비교해 새 손상을 구분");
                var sid = Guid.NewGuid().ToString();
                t.agentSessions["claude|T1"] = sid;
                t.pendingNotes.Add("새 지시");
                t.inFlightNotes["T1"] = "전달 중인 지시";
                var path = Path.Combine(t.workdir, ".aiteam", t.runId, "board.json");
                t.SaveSnapshot();
                var restored = Fixture("restored-work-evidence");
                restored.RestoreWorkEvidence(Json.Parse(File.ReadAllText(path)));
                Check(restored.SessionOf("claude", "T1") == sid && restored.pendingNotes.SequenceEqual(new[] { "새 지시" })
                    && restored.inFlightNotes["T1"] == "전달 중인 지시", "프로그램 재시작에 필요한 세션과 추가 지시를 파일에서 복원");
            }
            finally { t.StopWorkTracking(); }
        }

        static void CheckDecemberChanges()
        {
            var t = Fixture("review-retry");
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "review-retry");
            Check(!t.Review() && t.tasks.Count == 1, "검토 미완료는 실행자 재작업 대신 재검토");
            var second = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-2.json")));
            Check(Json.Str(second, "args").Contains("--resume") && !Json.Str(second, "input").Contains("검토 담당"), "같은 검토 세션에 미확인 항목 지시만 전달");
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "review-incomplete");
            t = Fixture("review-incomplete");
            var waiting = t;
            bool rework = true; Exception reviewError = null;
            var reviewWorker = new Thread(() => { try { rework = waiting.Review(); } catch (Exception ex) { reviewError = ex; } }) { IsBackground = true };
            reviewWorker.Start();
            string reviewQuestion = null;
            for (int i = 0; i < 200 && reviewQuestion == null; i++)
            {
                lock (waiting.sync) reviewQuestion = waiting.helpRequests.Keys.FirstOrDefault();
                if (reviewQuestion == null) Thread.Sleep(25);
            }
            Check(reviewQuestion != null && t.phase == "review_waiting" && t.Busy && t.tasks.Count == 1
                && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "2", "미완료가 계속되면 검토 대기로 표시");
            Check(t.AnswerHelp(reviewQuestion, "REVIEW_ANSWER") == null && reviewWorker.Join(8000) && reviewError == null && !rework
                && t.tasks.Count == 1 && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "3", "답변 후 검토만 이어서 처리");
            Check(t.timings.Any(x => Json.Str(x, "stage") == "재검토 호출" && Json.Str(x, "reason").Contains("사용자 답변")), "재검토 소요 시간과 재개 이유 기록");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "solo-effort");
            t = Fixture("solo-effort"); AddPeers(t);
            t.soloRun = true; t.soloReviewEffort = "low"; t.autoEffort = false;
            t.agents.First(x => x.Id == "codex").Efforts.Add("low");
            var artifact = Path.Combine(t.workdir, "artifact.txt"); File.WriteAllText(artifact, "result"); t.writtenFiles.Add(artifact);
            Check(!t.Review() && File.ReadAllText(Path.Combine(t.workdir, "codex-1.json")).Contains("model_reasoning_effort=low")
                && NormalizeReviewEffort(null) == "medium" && NormalizeReviewEffort("high") == "high", "단독 검토 강도는 실행 인자에 적용되고 기본 보통");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "review-quota");
            t = Fixture("review-quota"); AddPeers(t); t.soloRun = true;
            artifact = Path.Combine(t.workdir, "artifact.txt"); File.WriteAllText(artifact, "result"); t.writtenFiles.Add(artifact);
            Check(!t.Review() && File.Exists(Path.Combine(t.workdir, "gemini-1.json")) && !File.Exists(Path.Combine(t.workdir, "claude-1.json")), "검토자 교대 때 실행자 제외");

            CheckWorkEvidence();

            Check(Priority.All(id => !IsQuota("업무 한도 / exhausted / HTTP 429 / quota", id))
                && IsQuota("You've hit your limit · resets 8pm", "claude")
                && IsQuota("You've hit your usage limit.", "codex")
                && IsQuota("RESOURCE_EXHAUSTED: model quota; reset tomorrow", "gemini")
                && !IsQuota("You've hit your usage limit.", "gemini"), "CLI별 한도 오류만 소진으로 판정");

            using (var entered = new ManualResetEvent(false))
            using (var release = new ManualResetEvent(false))
            using (var finished = new ManualResetEvent(false))
            {
                try
                {
                    Check(TryQueueUsageRefresh(() => { entered.Set(); release.WaitOne(3000); finished.Set(); })
                        && entered.WaitOne(2000) && !finished.WaitOne(0) && !TryQueueUsageRefresh(() => { }), "사용량 조회는 비동기이며 중복 실행하지 않음");
                }
                finally { release.Set(); finished.WaitOne(4000); }
            }

            var exeDir = Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath);
            Check(t.Start("test", Path.Combine(exeDir, "."), new List<string>(), "claude", true, null, null, "solo", null, false, false, null, false, false) == ProgramFolderWarning
                && !IsProgramFolder(t.workdir), "실행 파일 폴더는 새 업무 시작 전에 차단");

            var shallow = Path.Combine(t.workdir, "a", "b", "c");
            var deep = Path.Combine(shallow, "d"); Directory.CreateDirectory(deep);
            var near = Path.Combine(shallow, "near.txt"); File.WriteAllText(near, "near");
            var far = Path.Combine(deep, "far.txt"); File.WriteAllText(far, "far");
            var changed = ChangedSince(t.workdir, Now() - 10000);
            Check(changed.Contains(near) && !changed.Contains(far) && ChangedSince(t.workdir, Now(), 0).Count == 0, "파일 탐색은 깊이와 시간 예산 제한");
            var old = Path.Combine(t.workdir, "old.txt"); var fresh = Path.Combine(t.workdir, "fresh.txt");
            File.WriteAllBytes(old, new byte[] { 0xb0, 0xa1 }); File.WriteAllBytes(fresh, new byte[] { 0xb0, 0xa1 });
            File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-1));
            var findings = AutoCheck(t.workdir, new[] { old, fresh }, new TaskItem[0], Now() - 10000);
            Check(findings.Any(x => Json.Str(x,"file") == "old.txt" && Json.Str(x,"severity") == "MINOR")
                && findings.Any(x => Json.Str(x,"file") == "fresh.txt" && Json.Str(x,"severity") == "MAJOR"), "기존 파일 깨진 글자는 참고로만 표시");

            var projects = Path.Combine(ReliabilityTests.TestRoot, "projects"); var project = Path.Combine(projects, "fixture");
            Directory.CreateDirectory(project); File.WriteAllText(Path.Combine(project, "live.jsonl"), "{}");
            Sessions.MarkTeam("live"); Sessions.MarkTeam("stale");
            Check(Sessions.TeamSessionsPath == Path.Combine(ReliabilityTests.TestRoot, "team-sessions.txt") && File.ReadAllLines(Sessions.TeamSessionsPath).Contains("stale"), "테스트 세션 ID는 임시 인덱스에만 기록");
            Sessions.PruneTeamSessions(projects);
            Check(File.ReadAllLines(Sessions.TeamSessionsPath).SequenceEqual(new[] { "live" }), "세션 파일 없는 ID는 인덱스에서 제거");
            var note = Sessions.TeamEventMessage(Json.Parse("{\"agent\":\"user\",\"kind\":\"note\",\"text\":\"추가 지시\"}"), "run");
            Check(Json.Str(note, "role") == "user" && Json.Str(note, "text") == "추가 지시", "과거 세션에서 진행 중 추가 지시는 내 말");

            t = Fixture("gemini-missing"); AddPeers(t);
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "gemini-missing");
            var sid = Guid.NewGuid().ToString();
            var result = t.RunAgent("gemini", "FULL_GEMINI", false, "T1", null, null, sid, "SHORT_GEMINI");
            Check(result.Item2 == null && File.ReadAllText(Path.Combine(t.workdir, "gemini-1.json")).Contains("--conversation")
                && File.ReadAllText(Path.Combine(t.workdir, "gemini-2.json")).Contains("FULL_GEMINI"), "제미나이 세션이 없으면 전체 지시로 재시작");

            t = Fixture("codex-extra"); AddPeers(t); t.auto = false; t.extraDirs.Add(t.workdir);
            result = t.RunAgent("codex", "FULL_CODEX", false, "T1", null, null, sid, "SHORT_CODEX");
            var call = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "codex-1.json")));
            Check(result.Item2 == null && !t.CanResume("codex") && !Json.Str(call, "args").Contains("exec resume")
                && Json.Str(call, "args").Contains("--add-dir") && Json.Str(call, "input").Contains("FULL_CODEX"), "코덱스 제한 모드 추가 폴더가 있으면 새 실행");

            t.agents.First(x => x.Id == "claude").LoggedIn = false;
            Check(Json.Str(Presets.Suggest(t.agents, "fixture", "", ""), "guide") == "FIXTURE_GUIDE", "클로드 미준비 시 코덱스 실행기로 프리셋 추천");

            var root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
            var node = Agents.RunQuick("node.exe", Agents.Quote(Path.Combine(root, "tools", "test-office.cjs")), 15000);
            Check(node.Item1 == 0, "화면·픽셀·빌드·문서 검사: " + node.Item2.Trim());
        }

        public static void RunReliabilityTests()
        {
            CheckMeetingAndTalk();
            CheckDecemberChanges();
            var a = new TaskItem { Id = "T1", Files = new List<string> { "src/a.cs" } };
            var b = new TaskItem { Id = "T2", Files = new List<string> { "src/../src/A.cs:12" } };
            Check(FilesConflict(@"D:\fixture", a, b), "동일 파일·대소문자·상대 경로 충돌");
            b.Files[0] = "src"; Check(FilesConflict(@"D:\fixture", a, b), "폴더와 하위 파일 충돌");
            b.Files[0] = "other.cs"; Check(!FilesConflict(@"D:\fixture", a, b), "독립 파일 동시 작업 허용");
            b.Files.Clear(); Check(FilesConflict(@"D:\fixture", a, b), "담당 범위 미정은 순차 처리");
            b.ReadOnly = true; Check(!FilesConflict(@"D:\fixture", a, b), "조사·확인 업무는 고치는 업무와 동시에 진행");
            var c = new TaskItem { Id = "T3", ReadOnly = true }; Check(!FilesConflict(@"D:\fixture", b, c), "조사·확인 업무끼리 동시에 진행");
            b.ReadOnly = false;
            var ad = Path.Combine(Path.GetTempPath(), "aiteam-autocheck-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ad);
            try
            {
                File.WriteAllText(Path.Combine(ad, "empty.txt"), "");
                File.WriteAllText(Path.Combine(ad, "data.json"), "{\"a\":1,}");
                File.WriteAllText(Path.Combine(ad, "ok.json"), "{\"a\":1}");
                File.WriteAllText(Path.Combine(ad, "style.css"), "body{}");
                File.WriteAllText(Path.Combine(ad, "index.html"), "<link href=\"style.css\"><script src=\"app.js\"></script><a href=\"https://x.y\">x</a><a href=\"#top\">t</a>");
                File.WriteAllBytes(Path.Combine(ad, "broken.md"), new byte[] { 0x41, 0xB0, 0xA1, 0x0A });
                File.WriteAllText(Path.Combine(ad, "todo.cs"), "// TODO: 마무리\n");
                var at = new List<TaskItem> {
                    new TaskItem { Id = "T1", Status = "done", Files = new List<string> { "index.html", "missing.txt" } },
                    new TaskItem { Id = "T2", Status = "done", ReadOnly = true } };
                var found = AutoCheck(ad, new[] { "empty.txt", "data.json", "ok.json", "broken.md", "todo.cs" }.Select(x => Path.Combine(ad, x)), at);
                Func<string, string, bool> has = (file, word) => found.Any(x => ((string)x["file"] ?? "") == file && ((string)x["problem"]).Contains(word));
                Check(has("missing.txt", "계획한 결과물"), "자동 점검: 계획한 파일 없음");
                Check(has("empty.txt", "빈 파일"), "자동 점검: 빈 파일");
                Check(has("data.json", "JSON") && !has("ok.json", "JSON"), "자동 점검: JSON 형식");
                Check(has("index.html", "app.js") && !has("index.html", "style.css") && !has("index.html", "x.y"), "자동 점검: 웹페이지 로컬 경로만");
                Check(has("broken.md", "깨져"), "자동 점검: 깨진 글자");
                Check(found.Any(x => (string)x["file"] == "todo.cs" && (string)x["severity"] == "MINOR"), "자동 점검: TODO는 참고(MINOR)");
            }
            finally { try { Directory.Delete(ad, true); } catch { } }
            a.Deps.Add("T2"); b.Deps.Add("T1"); Check(GraphError(new List<TaskItem> { a, b }) != null, "순환 의존 발견");
            Check(a.Deps.Count == 1 && b.Deps.Count == 1, "오류 발견 후 의존 관계 보존");
            b.Deps.Clear(); Check(GraphError(new List<TaskItem> { a, b }) == null, "정상 선행 작업 순서");
            b.Deps.Add("missing"); Check(GraphError(new List<TaskItem> { a, b }) != null, "존재하지 않는 선행 업무 거부");
            Check(CompletionError("완료했습니다", "T1") == null, "완료 근거 JSON만 빠진 응답은 실패로 보지 않음(검토에서 확인)");
            Check(CompletionError("{\"completion\":{\"done\":false,\"remaining\":[],\"completed\":[]}}", "T1") != null, "못 끝냈다고 밝힌 업무는 이어서 처리");
            Check(CompletionError("{\"completion\":{\"done\":true,\"remaining\":[],\"completed\":[\"x\"],\"evidence\":[]}}", "T1") == null, "근거 칸이 비어도 완료 보고는 통과");
            Check(CompletionError("{\"completion\":{\"done\":true,\"remaining\":[\"미확인\"],\"completed\":[\"일부\"],\"evidence\":[\"결과\"]}}", "T1") != null, "남은 업무 있는 완료 거부");
            Check(CompletionError("{\"summary\":\"정상\",\"issues\":[]}", "검토") != null, "실제 확인 근거 없는 검토 거부");
            Check(CompletionError("{\"summary\":\"정상\",\"verified\":false,\"checks\":[\"접근 막힘\"],\"issues\":[]}", "검토") == null, "검토 미완료 JSON은 재검토 분기까지 전달");
            Check(CompletionError("{\"ready\":false,\"question\":\"로그인 필요\"}", "도구 준비") != null, "도구 준비가 안 됐다고 밝히면 확인");
            Check(CompletionError("{\"ready\":true}", "도구 준비") == null && CompletionError("준비했어요", "도구 준비") == null, "도구 준비 형식 누락만으로 막지 않음");
            Check(CompletionError("검토했어요. 문제 없어요", "검토") != null, "검토는 판정 JSON이 꼭 필요");
            var t = Fixture("guard");
            bool rejected = false; try { t.FinishRun(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && t.phase != "done", "미완료 업무의 최종 완료 차단");
            t.tasks[0].Status = "done"; rejected = false; try { t.FinishRun(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "검토 미완료의 최종 완료 차단");
            t.reviewPassed = true; t.FinishRun(); Check(t.phase == "done", "업무·검토 완료 후 최종 완료");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "retry");
            t = Fixture("retry-default"); AddPeers(t); var r = t.RunAgent("claude", "fixture", false, "T1");
            Check(r.Item2 == null && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "2", "기본: 오류 후 같은 담당이 1회 재시도해 완료");
            Check(new[] { "codex", "gemini" }.All(id => !File.Exists(Path.Combine(t.workdir, id + "-calls.txt"))), "기본: 복구에 다른 AI를 부르지 않음");
            Check(File.ReadAllText(Path.Combine(t.workdir, "claude-2.json")).Contains("진단 지침"), "기본: 재시도에 오류 내용과 진단 지침 전달");
            var first = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-1.json"))); var second = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-2.json")));
            var sidArg = System.Text.RegularExpressions.Regex.Match(Json.Str(first, "args"), @"--session-id (\S+)").Groups[1].Value;
            Check(sidArg.Length > 0 && Json.Str(second, "args").Contains("--resume " + sidArg), "재시도는 같은 세션을 이어서 실행");
            Check(Json.Str(second, "input").Contains("[이어서") && !Json.Str(second, "input").Contains("[팀 규칙"), "이어 쓸 때는 남은 문제만 보내고 전체 지시서는 다시 보내지 않음");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "resumemissing");
            t = Fixture("resumemissing"); r = t.RunAgent("claude", "FULL_BRIEF", false, "T1", null, null, Guid.NewGuid().ToString(), "SHORT_ONLY");
            Check(r.Item2 == null && Json.Str(Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-1.json"))), "input").Contains("SHORT_ONLY")
                  && Json.Str(Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-2.json"))), "input").Contains("FULL_BRIEF"), "이어 쓸 세션이 없으면 전체 지시서로 새로 시작");

            var rid = Guid.NewGuid().ToString();
            Check(Agents.BuildArgs("claude", "x", @"D:\w", false, true, null, null, null, null, null).Item1.Contains("--no-session-persistence"), "이어 쓰지 않을 호출은 세션을 남기지 않음");
            var ca = Agents.BuildArgs("claude", "x", @"D:\w", false, true, null, null, null, null, null, rid).Item1;
            Check(ca.Contains("--resume " + rid) && !ca.Contains("--no-session-persistence"), "클로드 이어 쓰기 인자");
            Check(Agents.BuildArgs("claude", "x", @"D:\w", false, true, null, null, null, null, null, null, rid).Item1.Contains("--session-id " + rid), "클로드 새 세션 id 지정");
            var xa = Agents.BuildArgs("codex", "x", @"D:\w", false, false, null, "high", null, null, null, rid).Item1;
            Check(xa.StartsWith("exec resume ") && xa.Contains(rid + " -") && !xa.Contains(" -C ") && xa.Contains("sandbox_mode=workspace-write"), "코덱스 이어 쓰기 인자");
            Check(Agents.BuildArgs("gemini", "x", @"D:\w", false, true, null, null, null, null, null, rid).Item1.Contains("--conversation " + rid), "제미나이 이어 쓰기 인자");
            Check(!Agents.BuildArgs("claude", "x", @"D:\w", false, true, null, null, null, null, null, "bad id; rm").Item1.Contains("bad"), "잘못된 세션 id는 쓰지 않음");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "retry");
            t = Fixture("report"); t.tasks[0].Status = "done"; t.passReport = "■ 결과\n" + new string('가', 120);
            t.Summarize();
            Check(t.finalReport == t.passReport && !File.Exists(Path.Combine(t.workdir, "claude-calls.txt")), "첫 검토를 통과하면 검토 보고를 최종 보고로 (추가 호출 없음)");

            t = Fixture("retry"); AddPeers(t); t.CrossCheckRecovery = true; r = t.RunAgent("claude", "fixture", false, "T1");
            Check(r.Item2 == null && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "3", "실제 CLI 오류 후 대안 작성·검토·기존 담당 재실행");
            Check(t.tasks[0].Owner == "claude" && t.tasks[0].PrevOwner == null, "일반 실패는 담당 교대하지 않음");
            Check(new[] { "codex", "gemini" }.All(id => File.ReadAllText(Path.Combine(t.workdir, id + "-calls.txt")) == "2"), "다른 두 AI가 대안과 복구 결과를 각각 확인");
            Check(File.ReadAllText(Path.Combine(t.workdir, "claude-3.json")).Contains("독립 검토"), "교차 검토 근거를 실행 담당에 전달");
            Check(t.tasks[0].Completed.Count == 1 && t.tasks[0].Remaining.Count == 0, "완료 단계 구조화 저장");
            t.CaptureCheckpoints("test");
            var boardPath = Path.Combine(t.workdir, ".aiteam", t.runId, "board.json");
            var board = Json.Parse(File.ReadAllText(boardPath));
            Check(Json.Arr(Json.Arr(board, "tasks")[0], "completed").Count == 1, "체크포인트 파일에 완료 단계 보존");
            Check(!File.Exists(boardPath + ".pending") && Directory.GetFiles(t.workdir, "*.bak", SearchOption.AllDirectories).Length == 0, "원자적 저장·백업 사본 없음");

            var restored = TaskItem.Restore(Json.Arr(board, "tasks")[0]);
            Check(restored.Resume && restored.Status == "todo" && restored.Completed.Count == 1 && restored.Checkpoint != null, "미완료 재개 시 완료 단계·진행 지점 복원");
            Check(!string.IsNullOrWhiteSpace(restored.RecoveryPlan), "검토를 통과한 대안도 저장·복원");
            t.tasks[0].Status = "done";
            Check(TaskItem.Restore(t.tasks[0].ToJson()).Status == "done", "완료 업무는 재개 때 중복 실행하지 않음");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "revise");
            t = Fixture("revise"); AddPeers(t); t.CrossCheckRecovery = true; r = t.RunAgent("claude", "fixture", false, "T1");
            Check(r.Item2 == null && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "4", "한 AI의 반대에도 대안을 수정하고 재검토한 뒤 실행");
            Check(File.ReadAllText(Path.Combine(t.workdir, "claude-4.json")).Contains("REVISED_PLAN"), "수정된 대안만 실행 담당에게 전달");
            Check(!ValidPeerVerdict(Json.Parse("{\"approved\":true,\"reason\":\"ok\",\"evidence\":[],\"concerns\":[]}")), "근거 없는 검토 동의 거부");
            Check(!ValidPeerVerdict(Json.Parse("{\"approved\":true,\"reason\":\"ok\",\"evidence\":[\"x\"],\"concerns\":[\"미해결\"]}")), "미해결 지적이 있는 동의 거부");
            Check(FailureKind("ERROR_SHARING_VIOLATION access denied") == "file_lock" && !NeedsAdmin("Access is denied"), "파일 잠금·접근 거부를 관리자 필요로 오인하지 않음");
            Check(FailureKind("HTTP 401 Unauthorized") == "authentication" && !NeedsAdmin("CLI 도구 승인 거부"), "인증·도구 승인을 Windows 권한과 구분");
            Check(NeedsAdmin("WinError 740 ERROR_ELEVATION_REQUIRED"), "명시적인 Windows 권한 상승 오류만 분기");
            Check(!Agents.BuildArgs("claude", "x", t.workdir, true, true, null, null, null, null, null).Item1.Contains("disallowedTools"), "위임 모드 검토 단계에 별도 도구 차단 없음");
            Check(Agents.BuildArgs("claude", "x", t.workdir, true, false, null, null, null, null, new[] { "reports__v2" }).Item1.Contains("mcp__reports__v2__*"), "MCP 서버 전체 도구의 공식 규칙 문법 적용");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "rejectplan");
            t = Fixture("reject"); AddPeers(t);
            string rejectedPlan;
            Check(!t.ReviewRecoveryPlan("claude", "fixture", "T1", "fixture error", "", out rejectedPlan), "검토 반대가 지속되면 미검토 대안 실행 차단");
            Check(File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "2", "대안 보완은 두 차례로 제한하여 무한 토론 방지");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "resolveddenial");
            t = Fixture("resolveddenial-default"); AddPeers(t); r = t.RunAgent("claude", "fixture", false, "T1", null, new List<string>());
            Check(r.Item2 == null && !File.Exists(Path.Combine(t.workdir, "codex-calls.txt")), "기본: 중간 거절 후 끝낸 결과는 추가 확인 호출 없이 통과");
            t = Fixture("resolveddenial"); AddPeers(t); t.CrossCheckRecovery = true; r = t.RunAgent("claude", "fixture", false, "T1", null, new List<string>());
            Check(r.Item2 == null && File.ReadAllText(Path.Combine(t.workdir, "claude-calls.txt")) == "1", "중간 도구 거절 후 해결된 결과는 재실행 없이 독립 확인");
            Check(t.elevation == null && !t.paused, "도구 승인 거절로 Windows 관리자 전환하지 않음");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "work");
            t = Fixture("work"); t.tasks[0].Status = "todo"; t.tasks[0].Files.Add("same.txt");
            t.tasks.Add(new TaskItem { Id = "T2", Owner = "claude", Title = "후속", Files = new List<string> { "same.txt" } });
            File.WriteAllText(Path.Combine(t.workdir, "same.txt"), "결과"); // 자동 점검이 '계획한 파일 없음'으로 잡지 않게 실제 결과물을 둔다
            t.Work();
            Check(t.tasks.All(x => x.Status == "done"), "실제 스케줄러가 같은 파일의 두 업무를 완료");
            Check(t.tasks[1].StartTs >= t.tasks[0].EndTs, "같은 파일의 실제 실행 시간이 겹치지 않음");
            Check(!t.Review(), "실제 검토 응답 형식과 확인 근거 통과");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "solo");
            t = Fixture("solo"); AddPeers(t); t.soloRun = true; t.leaderThinks = false; t.startTs = Now() - 1000;
            t.Solo(); t.FinishRun();
            Func<string, int> calls = id => { var cp = Path.Combine(t.workdir, id + "-calls.txt"); return File.Exists(cp) ? int.Parse(File.ReadAllText(cp)) : 0; };
            Check(t.agents.All(ag => ag.Path == System.Reflection.Assembly.GetExecutingAssembly().Location), "검증 중 실제 AI CLI를 부르지 않음");
            Check(t.phase == "done" && calls("claude") == 1, "기본 방식: 계획·보고 호출 없이 실행자 1회로 완료");
            Check(calls("codex") == 1 && calls("gemini") == 0, "기본 방식: 다른 모델 한 명만 교차 검토");
            Check(t.finalReport.Contains("FIXTURE_REPORT") && t.finalReport.Contains("교차 검토") && !t.finalReport.Contains("\"completion\""), "기본 방식: 실행자의 답이 최종 보고 (완료 JSON 제외)");
            Check(t.SoloReviewer("claude") == "codex" && t.SoloReviewer("codex") == "claude", "교차 검토자는 실행자와 다른 모델");
            var lone = Fixture("lone"); Check(lone.SoloReviewer("claude") == null, "다른 AI가 없으면 AI 검토 없이 자동 점검만");
            Check(StripCompletion("답\n```json\n{\"completion\":{\"done\":true}}\n```") == "답", "보고에서 완료 JSON 블록 제거");

            // 코덱스 사용량: 날짜 폴더 수에 상관없이, 파일 안 기록 시각이 가장 늦은 값
            var cdir = Path.Combine(Path.GetTempPath(), "aiteam-codex-" + Guid.NewGuid().ToString("N"));
            try
            {
                Func<string, string, int, string> rec = (folder, ts, used) =>
                {
                    var d = Path.Combine(cdir, folder); Directory.CreateDirectory(d);
                    var f = Path.Combine(d, "rollout-" + Guid.NewGuid().ToString("N") + ".jsonl");
                    File.WriteAllText(f, "{\"timestamp\":\"" + ts + "\",\"type\":\"event_msg\",\"payload\":{\"rate_limits\":{\"primary\":{\"used_percent\":" + used + ",\"window_minutes\":300,\"resets_at\":4102444800}}}}\n");
                    return f;
                };
                var older = rec(@"2026\12\04", "2026-12-04T01:00:00Z", 90);
                var newer = rec(@"2025\01\01", "2026-12-04T05:00:00Z", 34); // 오래된 날짜 폴더에 있지만 기록은 더 늦음
                for (int k = 0; k < 4; k++) rec(@"2024\0" + (k + 1) + @"\01", "2024-0" + (k + 1) + "-01T00:00:00Z", 10);
                var same = DateTime.UtcNow; foreach (var f in Directory.GetFiles(cdir, "*.jsonl", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, same);
                var best = Usage.LatestCodexRate(cdir);
                Check(Json.Str(best, "timestamp") == "2026-12-04T05:00:00Z", "코덱스 사용량: 날짜 폴더 제한 없이 기록 시각이 가장 늦은 값");
            }
            finally { try { Directory.Delete(cdir, true); } catch { } }

            // 진행 중 추가 지시: 하던 AI를 멈추고 같은 세션을 이어서 그 말을 반영
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "stop");
            t = Fixture("note"); var nt = t; Tuple<string, string, string> noted = null;
            var nth = new Thread(() => { noted = nt.RunAgent("claude", "fixture", false, "T1"); }); nth.Start();
            for (int i = 0; i < 100; i++) { bool running; lock (t.sync) running = t.procs.Count > 0; if (running) break; Thread.Sleep(50); }
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "work");
            Check(t.AddNote("버튼 색을 파랗게 해 줘") == null, "진행 중 추가 지시 받기");
            Check(nth.Join(20000) && noted != null && noted.Item2 == null, "추가 지시로 멈춘 업무가 오류 없이 이어서 완료");
            // (가짜 실행기의 'stop'은 기록 전에 멈추므로, 이어서 한 호출이 첫 기록)
            var n2 = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, "claude-1.json")));
            Check(Json.Str(n2, "input").Contains("버튼 색을 파랗게") && Json.Str(n2, "args").Contains("--resume"), "추가 지시는 같은 세션을 이어서 전달");
            Check(t.events.Any(e => e.Agent == "user" && e.Kind == "note"), "추가 지시가 대화에 내 말로 남음");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "help");
            t = Fixture("help"); Tuple<string, string, string> outcome = null; Exception workerError = null;
            var th = new Thread(() => { try { outcome = t.RunAgent("claude", "fixture", false, "T1"); } catch (Exception ex) { workerError = ex; } }); th.Start();
            string key = null;
            for (int i = 0; i < 200; i++) { lock (t.sync) key = t.helpRequests.Keys.FirstOrDefault(); if (key != null) break; Thread.Sleep(50); }
            Check(key != null && t.Busy && t.phase == "needs_input", "반복 실패를 완료 대신 사용자 질문으로 전환");
            Check(t.AnswerHelp(key, "") != null, "빈 답변으로 재개하지 않음");
            Check(t.AnswerHelp(key, "TEST_ANSWER") == null, "사용자 답변 수신");
            Check(th.Join(15000) && workerError == null && outcome != null && outcome.Item2 == null, "답변을 전달해 같은 업무 재개·성공");
            Check(t.helpRequests.Count == 0 && t.tasks[0].Detail.Contains("TEST_ANSWER"), "답변과 작업 연결 보존");

            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", "stop");
            t = Fixture("timeout"); var timed = t.RunAgentOnce("claude", "fixture", true, "timeout", null, null, 200);
            Check(timed.Item2 != null && timed.Item2.Contains("시간 초과"), "복구 협의 시간 제한은 통과 대신 오류 반환");
            t = Fixture("stop"); th = new Thread(() => t.RunAgent("claude", "fixture", false, "T1")); th.Start();
            for (int i = 0; i < 100; i++) { bool running; lock (t.sync) running = t.procs.Count > 0; if (running) break; Thread.Sleep(50); }
            t.Stop(); Check(th.Join(10000), "중단 시 실행 중인 CLI 종료");
            board = Json.Parse(File.ReadAllText(Path.Combine(t.workdir, ".aiteam", t.runId, "board.json")));
            Check(!string.IsNullOrEmpty(Json.Str(Json.Arr(board, "tasks")[0], "checkpoint")), "프로세스 종료 전 진행 지점 저장");
            Environment.SetEnvironmentVariable("AITEAM_TEST_SCENARIO", null);
            Console.WriteLine("TOTAL: " + checks + " checks passed");
        }
    }
}
