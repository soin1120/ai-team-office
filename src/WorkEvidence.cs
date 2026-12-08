using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AITeam
{
    partial class Team
    {
        readonly Dictionary<string, string> changeEvidence = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> initialEncoding = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> initialFileStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, object> reviewAnswers = new Dictionary<string, object>();
        readonly HashSet<string> executionAgents = new HashSet<string>();
        readonly Dictionary<string, string> inFlightNotes = new Dictionary<string, string>();
        readonly List<Dictionary<string, object>> timings = new List<Dictionary<string, object>>();
        FileSystemWatcher workWatcher;
        bool baselineComplete, trackingIncomplete, trackingStarted;
        const int EvidenceLimit = 10000;

        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        // 빈 문자열은 유효한 UTF-8, 해시는 기존 비 UTF-8 바이트의 동일 여부를 확인한다.
        internal static string EncodingEvidence(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxCheckBytes || !TextExt.Contains(info.Extension.ToLowerInvariant())) return null;
            var bytes = File.ReadAllBytes(path);
            try { StrictUtf8.GetCharCount(bytes); return ""; }
            catch (DecoderFallbackException)
            {
                using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes));
            }
        }

        static bool SameEncodingEvidence(string path, string before)
        {
            try { return !string.IsNullOrEmpty(before) && before == EncodingEvidence(path); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        void ObserveWorkFile(string path, string source)
        {
            var root = workdir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
            if (path.Substring(root.Length).Split(Path.DirectorySeparatorChar).Any(p => SkipDirs.Contains(p, StringComparer.OrdinalIgnoreCase))) return;
            lock (sync)
            {
                string old;
                if (changeEvidence.TryGetValue(path, out old) && old == "도구 기록") return;
                if (changeEvidence.Count >= EvidenceLimit && !changeEvidence.ContainsKey(path)) { trackingIncomplete = true; return; }
                if (source == "파일 변경 감지" && (!baselineComplete || Directory.Exists(path))) trackingIncomplete = true;
                changeEvidence[path] = source;
            }
        }

        void StartWorkTracking(bool resuming)
        {
            if (!Directory.Exists(workdir)) return;
            try
            {
                var watcher = new FileSystemWatcher(workdir) { IncludeSubdirectories = true, InternalBufferSize = 32768,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler changed = (s, e) => { lock (sync) if (workWatcher == s) ObserveWorkFile(e.FullPath, "파일 변경 감지"); };
                watcher.Changed += changed; watcher.Created += changed; watcher.Deleted += changed;
                watcher.Renamed += (s, e) =>
                {
                    lock (sync) if (workWatcher == s)
                    { ObserveWorkFile(e.OldFullPath, "파일 변경 감지"); ObserveWorkFile(e.FullPath, "파일 변경 감지"); }
                };
                watcher.Error += (s, e) => { lock (sync) if (workWatcher == s) trackingIncomplete = true; };
                lock (sync) { workWatcher = watcher; watcher.EnableRaisingEvents = true; trackingStarted = true; if (resuming) trackingIncomplete = true; }
            }
            catch (IOException) { lock (sync) trackingIncomplete = true; }
            catch (UnauthorizedAccessException) { lock (sync) trackingIncomplete = true; }
            catch (ArgumentException) { lock (sync) trackingIncomplete = true; }
            if (resuming) return;
            var clock = Stopwatch.StartNew();
            var folders = new Stack<string>(); folders.Push(workdir);
            int seen = 0;
            while (folders.Count > 0)
            {
                try
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(folders.Pop()))
                    {
                        if (++seen > EvidenceLimit || clock.ElapsedMilliseconds >= 1000)
                        { lock (sync) { trackingIncomplete = true; baselineComplete = true; } return; }
                        var attr = File.GetAttributes(path);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attr & FileAttributes.Directory) != 0)
                        {
                            if (!SkipDirs.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) folders.Push(path);
                            continue;
                        }
                        var stamp = FileStamp(path);
                        var evidence = EncodingEvidence(path);
                        lock (sync) if (!changeEvidence.ContainsKey(path))
                        {
                            if (stamp != null) initialFileStamps[path] = stamp;
                            if (!string.IsNullOrEmpty(evidence)) initialEncoding[path] = evidence;
                        }
                    }
                }
                catch (IOException) { lock (sync) trackingIncomplete = true; }
                catch (UnauthorizedAccessException) { lock (sync) trackingIncomplete = true; }
            }
            lock (sync) baselineComplete = true;
        }

        void StopWorkTracking()
        {
            FileSystemWatcher watcher;
            lock (sync) { watcher = workWatcher; workWatcher = null; }
            if (watcher != null) watcher.Dispose();
        }

        static string FileStamp(string path)
        {
            try { var info = new FileInfo(path); return info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        void CollectWorkEvidence(List<TaskItem> currentTasks)
        {
            lock (sync)
            {
                if (soloRun && (!trackingStarted || trackingIncomplete))
                    trackingIncomplete = true;
            }
            if (soloRun && trackingIncomplete)
                foreach (var path in ChangedSince(workdir, startTs))
                    ObserveWorkFile(path, "제한 탐색");
            lock (sync)
            {
                foreach (var path in changeEvidence.Where(x => x.Value != "도구 기록" && x.Value != "업무에 지정된 파일").Select(x => x.Key).ToArray())
                {
                    string before;
                    if (initialFileStamps.TryGetValue(path, out before) && FileStamp(path) == before) changeEvidence.Remove(path);
                }
                foreach (var task in currentTasks.Where(x => !x.ReadOnly))
                    foreach (var file in task.Files)
                    {
                        var full = PathKey(workdir, file);
                        if (full != null && File.Exists(full) && !changeEvidence.ContainsKey(full))
                            ObserveWorkFile(full, "업무에 지정된 파일");
                    }
            }
        }

        void RecordTiming(string stage, string reason, Stopwatch clock, bool call)
        {
            lock (sync)
            {
                if (timings.Count >= 500) return;
                timings.Add(new Dictionary<string, object> { { "stage", stage }, { "reason", reason },
                    { "ms", clock.ElapsedMilliseconds }, { "call", call } });
            }
        }

        void MeasureStage(string stage, Action action)
        {
            var clock = Stopwatch.StartNew();
            try { action(); } finally { RecordTiming(stage, "", clock, false); }
        }

        void SaveWorkEvidence(Dictionary<string, object> board)
        {
            board["agentSessions"] = new Dictionary<string, string>(agentSessions);
            board["executionAgents"] = executionAgents.ToList();
            board["pendingNotes"] = pendingNotes.ToList();
            board["inFlightNotes"] = new Dictionary<string, string>(inFlightNotes);
            board["reviewAnswers"] = new Dictionary<string, object>(reviewAnswers);
            board["changeEvidence"] = new Dictionary<string, string>(changeEvidence);
            board["initialEncoding"] = new Dictionary<string, string>(initialEncoding);
            board["initialFileStamps"] = new Dictionary<string, string>(initialFileStamps);
        }

        void RestoreWorkEvidence(object board)
        {
            agentSessions.Clear(); pendingNotes.Clear(); inFlightNotes.Clear(); interrupted.Clear(); executionAgents.Clear();
            foreach (var id in Json.Arr(board, "executionAgents").Select(Convert.ToString)) executionAgents.Add(id);
            changeEvidence.Clear(); initialEncoding.Clear(); initialFileStamps.Clear(); reviewAnswers.Clear(); timings.Clear();
            foreach (var pair in Json.Get(board, "agentSessions") as IDictionary<string, object> ?? new Dictionary<string, object>())
            {
                Guid sid;
                if (Guid.TryParse(Convert.ToString(pair.Value), out sid)) agentSessions[pair.Key] = sid.ToString();
            }
            pendingNotes.AddRange(Json.Arr(board, "pendingNotes").Select(Convert.ToString));
            RestoreStrings(board, "inFlightNotes", inFlightNotes);
            RestoreStrings(board, "changeEvidence", changeEvidence);
            RestoreStrings(board, "initialEncoding", initialEncoding);
            RestoreStrings(board, "initialFileStamps", initialFileStamps);
            foreach (var pair in Json.Get(board, "reviewAnswers") as IDictionary<string, object> ?? new Dictionary<string, object>())
                reviewAnswers[pair.Key] = pair.Value;
            timings.AddRange(Json.Arr(board, "timings").OfType<Dictionary<string, object>>().Take(500));
            baselineComplete = true;
            trackingIncomplete = true;
        }

        string IndependentReviewer(params string[] excluded)
        {
            lock (sync)
            {
                var writers = tasks.Where(t => !t.ReadOnly).SelectMany(t => new[] { t.Owner, t.PrevOwner }).Concat(executionAgents);
                var skip = new HashSet<string>(writers.Concat(excluded));
                return new[] { "codex", "claude", "gemini" }.FirstOrDefault(id =>
                    !skip.Contains(id) && members.Contains(id) && !quotaOut.Contains(id)
                    && agents.Any(a => a.Id == id && a.Ready) && !Away(leaves.ContainsKey(id) ? leaves[id] : null));
            }
        }

        static bool ReviewConfirmed(Tuple<string, string, string> result)
        {
            return result.Item2 == null && Json.Str(Json.Extract(result.Item1), "verified") == "True";
        }

        object[] ReviewWithEvidence(string who, int focus, string fullPrompt, string tag, string effort, string session, string followup, object saved)
        {
            var key = focus.ToString();
            var savedWho = Json.Str(saved, "who");
            if (savedWho != null && (!soloRun || IndependentReviewerFor(savedWho))) who = savedWho;
            var raw = Json.Str(saved, "raw");
            var error = Json.Str(saved, "error");
            if (Json.Str(saved, "verified") == "True" && who == savedWho)
                return new object[] { who, focus, Json.Extract(raw), raw, null };
            Tuple<string, string, string> result;
            if (Json.Str(saved, "waiting") == "True" || who == null)
                result = Tuple.Create(raw, error ?? "독립 검토자가 필요합니다. 다른 참여 AI의 로그인과 사용량을 확인해 주세요.", (string)null);
            else
            {
                result = RunAgent(who, fullPrompt, true, tag, effort, null, session, followup, singleAttempt: true);
                if (result.Item2 != null && !stopRequested)
                {
                    if (IsQuota(result.Item2, who)) MarkQuota(who, result.Item2);
                    var replacement = soloRun ? IndependentReviewer(who) : Fallback(who);
                    if (replacement != null)
                    {
                        who = replacement;
                        Log(who, "review", "검토를 이어받았어요.", result.Item2, tag);
                        result = RunAgent(who, fullPrompt, true, tag, effort, singleAttempt: true);
                    }
                }
                if (result.Item2 == null && Json.Str(Json.Extract(result.Item1), "verified") == "False" && !stopRequested)
                {
                    const string retry = "지난 검토에서 확인하지 못한 항목만 대체 방법으로 직접 확인해. 산출물은 수정하지 마. 기존 지적을 포함한 최종 검토 JSON을 반환해.";
                    Log(who, "review", "확인하지 못한 항목을 같은 검토자가 한 번 더 확인해요.", null, tag);
                    result = RunAgent(who, fullPrompt + "\\n" + retry, true, tag, effort, null, SessionOf(who, tag), retry, singleAttempt: true);
                }
            }

            while (!stopRequested && !ReviewConfirmed(result))
            {
                raw = result.Item1;
                var checks = Json.Get(Json.Extract(raw), "checks");
                error = result.Item2 ?? (checks != null ? Json.Stringify(checks) : "확인 근거를 받지 못했습니다.");
                lock (sync) reviewAnswers[key] = new Dictionary<string, object>
                    { { "who", who }, { "waiting", true }, { "raw", Mask(raw) }, { "error", Mask(error) } };
                var answer = AskForHelp(tag, "작업 완료 · 검토 대기. 아래 확인 항목에 필요한 자료나 확인 방법을 알려 주세요.", error, review: true);
                if (answer == null) break;
                if (RefreshAgents) GetAgents(true);
                if (soloRun && !IndependentReviewerFor(who))
                {
                    who = IndependentReviewer();
                    if (who == null) { result = Tuple.Create(raw, "독립 검토자가 필요합니다. 다른 참여 AI의 로그인과 사용량을 확인해 주세요.", (string)null); continue; }
                }
                var follow = "확인하지 못한 항목만 실제로 확인해. 사용자 답변: " + answer + "\\n남은 확인: " + error;
                result = RunAgent(who, fullPrompt + "\\n" + follow, true, tag, effort, null, SessionOf(who, tag), follow, singleAttempt: true);
            }
            if (!stopRequested && ReviewConfirmed(result))
            {
                lock (sync) reviewAnswers[key] = new Dictionary<string, object>
                    { { "who", who }, { "verified", true }, { "raw", Mask(result.Item1) } };
                SaveSnapshot();
            }
            return new object[] { who, focus, Json.Extract(result.Item1), result.Item1, result.Item2 };
        }

        bool IndependentReviewerFor(string who)
        {
            return IndependentReviewer(Agents.Order.Where(x => x != who).ToArray()) == who && who != null;
        }

        void RememberSession(string id, string taskId, string sid)
        {
            Guid valid;
            if (!Guid.TryParse(sid, out valid)) return;
            lock (sync) agentSessions[id + "|" + taskId] = valid.ToString();
            try { SaveSnapshot(); }
            catch (IOException ex) { Log("system", "concern", "세션 상태를 저장하지 못했습니다.", ex.Message, taskId); }
            catch (UnauthorizedAccessException ex) { Log("system", "concern", "세션 상태를 저장하지 못했습니다.", ex.Message, taskId); }
        }

        Tuple<string, string, string> TimedAgentOnce(string id, string text, bool readOnly, string taskId, string effort, List<string> denied, string resume, string reason)
        {
            var stage = taskId.StartsWith("검토", StringComparison.Ordinal) ? "검토 호출" : taskId == "도구 준비" ? "도구 준비 호출" : "AI 호출";
            if (text.StartsWith("지난 검토에서 확인하지 못한 항목만", StringComparison.Ordinal)) { stage = "재검토 호출"; reason = "확인하지 못한 항목"; }
            else if (text.StartsWith("확인하지 못한 항목만 실제로 확인해", StringComparison.Ordinal)) { stage = "재검토 호출"; reason = "사용자 답변 반영"; }
            else if (text.StartsWith("[이어서", StringComparison.Ordinal)) reason = "실행 오류 복구";
            var clock = Stopwatch.StartNew();
            if (System.Text.RegularExpressions.Regex.IsMatch(taskId, @"^T\d+$") && !readOnly) lock (sync) executionAgents.Add(id);
            try { return RunAgentOnce(id, text, readOnly, taskId, effort, denied, 0, resume); }
            finally { RecordTiming(stage, Agents.NameOf(id) + " · " + taskId + " · " + reason, clock, true); }
        }

        static void RestoreStrings(object board, string key, Dictionary<string, string> target)
        {
            var values = Json.Get(board, key) as IDictionary<string, object>;
            if (values == null) return;
            foreach (var pair in values) target[pair.Key] = Convert.ToString(pair.Value);
        }
    }
}
