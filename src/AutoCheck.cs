using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AITeam
{
    // 판단이 필요 없는 사실 확인은 AI를 부르지 않고 프로그램이 직접 한다 (토큰 0, 몇 초)
    //  - 계획한 결과물이 실제로 있는지, 빈 파일, 깨진 글자, JSON 형식, HTML의 로컬 경로, TODO 표시
    partial class Team
    {
        static readonly string[] TextExt = { ".md", ".txt", ".html", ".htm", ".css", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".json", ".xml", ".csv",
            ".cs", ".py", ".ps1", ".bat", ".cmd", ".java", ".kt", ".go", ".rs", ".cpp", ".c", ".h", ".hpp", ".php", ".rb", ".sql", ".yml", ".yaml", ".toml", ".ini", ".vue", ".svelte", ".shader", ".hlsl" };
        const long MaxCheckBytes = 2 * 1024 * 1024;
        const int MaxAutoIssues = 30;

        internal static List<Dictionary<string, object>> AutoCheck(string workdir, IEnumerable<string> written, IEnumerable<TaskItem> taskList, long started = 0, IDictionary<string, string> encodingBefore = null)
        {
            var issues = new List<Dictionary<string, object>>();
            var tasksNow = taskList.ToList();
            Func<string, string> rel = full =>
            {
                var wd = workdir.TrimEnd('\\') + "\\";
                return full.StartsWith(wd, StringComparison.OrdinalIgnoreCase) ? full.Substring(wd.Length) : full;
            };
            Func<string, string> ownerTask = full =>
                tasksNow.Where(t => t.Files.Any(f => { var k = PathKey(workdir, f); return k != null && (k.Equals(full, StringComparison.OrdinalIgnoreCase) || full.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)); }))
                        .Select(t => t.Id).FirstOrDefault();
            Action<string, string, string, string, string, string> add = (sev, task, file, problem, evidence, fix) =>
            {
                if (issues.Count >= MaxAutoIssues) return;
                issues.Add(new Dictionary<string, object> {
                    { "severity", sev }, { "task", task }, { "file", file }, { "problem", problem }, { "evidence", evidence }, { "fix", fix },
                    { "rule", false }, { "apply", false }, { "reviewer", "system" }, { "focus", "자동 점검" } });
            };

            // 1) 계획한 결과물이 실제로 있는지 (파일을 만들거나 고치는 업무 중 완료된 것)
            var files = new List<string>();
            foreach (var t in tasksNow.Where(t => !t.ReadOnly && t.Status == "done"))
                foreach (var f in t.Files)
                {
                    var k = PathKey(workdir, f);
                    if (k == null) continue;
                    if (File.Exists(k)) { files.Add(k); continue; }
                    if (Directory.Exists(k)) continue;
                    add("MAJOR", t.Id, rel(k), "계획한 결과물이 없어요", "파일 없음: " + k,
                        "이 업무가 맡은 파일을 실제로 만들거나, 다른 경로에 만들었다면 그 경로를 인계 메모에 밝혀 주세요");
                }
            foreach (var w in written ?? new string[0]) { var k = PathKey(workdir, w); if (k != null && File.Exists(k)) files.Add(k); }

            // 2) 만든·고친 텍스트 파일 내용 점검
            foreach (var full in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (issues.Count >= MaxAutoIssues) break;
                if (full.IndexOf("\\.aiteam\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var ext = Path.GetExtension(full).ToLowerInvariant();
                if (!TextExt.Contains(ext)) continue;
                FileInfo fi;
                try { fi = new FileInfo(full); } catch { continue; }
                var name = rel(full); var task = ownerTask(full);
                if (fi.Length == 0) { add("MAJOR", task, name, "빈 파일이에요", "크기 0바이트", "내용을 채우거나, 필요 없는 파일이면 만든 이유를 인계 메모에 적어 주세요"); continue; }
                if (fi.Length > MaxCheckBytes) continue;
                string text;
                try { text = Encoding.UTF8.GetString(File.ReadAllBytes(full)); } catch { continue; }
                var lines = text.Split('\n');

                int bad = Array.FindIndex(lines, l => l.IndexOf('�') >= 0);
                if (bad >= 0)
                {
                    string before;
                    bool existing = encodingBefore == null ? started > 0 && fi.CreationTimeUtc < Epoch.AddMilliseconds(started)
                        : encodingBefore.TryGetValue(full, out before) && SameEncodingEvidence(full, before);
                    add(existing ? "MINOR" : "MAJOR", task, name, "글자가 깨져 있어요 (UTF-8로 읽을 수 없는 부분)", name + ":" + (bad + 1) + " " + Clip(lines[bad]),
                        existing ? "기존 파일의 인코딩을 참고로 확인해 주세요" : "UTF-8로 다시 저장하고 깨진 문장을 원래 내용으로 복구해 주세요");
                }

                if (ext == ".json" && Path.GetFileName(full).IndexOf("config", StringComparison.OrdinalIgnoreCase) < 0
                    && text.Trim().Length > 0 && Json.Parse(text.TrimStart('﻿')) == null)
                    add("MAJOR", task, name, "JSON 형식이 올바르지 않아요", "JSON 해석 실패: " + name, "쉼표·따옴표·괄호를 확인해 올바른 JSON으로 고쳐 주세요");

                if (ext == ".html" || ext == ".htm")
                {
                    int found = 0;
                    foreach (Match m in Regex.Matches(text, @"(?:src|href)\s*=\s*[""']([^""'#?]+)", RegexOptions.IgnoreCase))
                    {
                        var link = m.Groups[1].Value.Trim();
                        if (link.Length == 0 || Regex.IsMatch(link, @"^(?:[a-z][a-z0-9+.-]*:|//|/|\{|\$|<)", RegexOptions.IgnoreCase) || link.Contains("${")) continue;
                        string target;
                        try { target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(full), Uri.UnescapeDataString(link).Replace('/', '\\'))); } catch { continue; }
                        if (File.Exists(target) || Directory.Exists(target)) continue;
                        var lineNo = text.Substring(0, m.Index).Count(ch => ch == '\n') + 1;
                        add("MAJOR", task, name, "연결한 파일이 없어요: " + link, name + ":" + lineNo + " → 없음: " + target, "경로를 실제 파일에 맞게 고치거나 빠진 파일을 만들어 주세요");
                        if (++found >= 5) break;
                    }
                }

                var todo = Array.FindIndex(lines, l => Regex.IsMatch(l, @"\b(TODO|FIXME)\b"));
                if (todo >= 0)
                {
                    var count = lines.Count(l => Regex.IsMatch(l, @"\b(TODO|FIXME)\b"));
                    add("MINOR", task, name, "TODO·FIXME 표시가 " + count + "곳 남아 있어요 (원래 있던 것일 수도 있음)", name + ":" + (todo + 1) + " " + Clip(lines[todo]),
                        "이번 작업이 남긴 것이면 마무리하고, 원래 있던 것이면 그대로 두세요");
                }
            }
            return issues;
        }

        // 이번 작업이 시작된 뒤 작업 폴더에서 바뀐 파일 (무거운 폴더는 건너뛰고, 너무 큰 폴더는 일부만 본다)
        static readonly string[] SkipDirs = { ".git", ".aiteam", "node_modules", ".venv", "venv", "__pycache__", "obj", "bin", "Library", "Temp", "Logs", ".vs", ".idea", "dist", "build" };
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        internal static List<string> ChangedSince(string dir, long sinceMs, int budgetMs = 1000)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || sinceMs <= 0) return found;
            var since = Epoch.AddMilliseconds(sinceMs - 2000);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var stack = new Stack<Tuple<string, int>>();
            stack.Push(Tuple.Create(dir, 0));
            int seen = 0;
            while (stack.Count > 0 && clock.ElapsedMilliseconds < budgetMs)
            {
                var entry = stack.Pop();
                try
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(entry.Item1))
                    {
                        if (++seen > 20000 || found.Count >= 200 || clock.ElapsedMilliseconds >= budgetMs) return found;
                        var attr = File.GetAttributes(path);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attr & FileAttributes.Directory) == 0)
                        {
                            if (File.GetLastWriteTimeUtc(path) >= since) found.Add(path);
                        }
                        else if (entry.Item2 < 3 && !SkipDirs.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                            stack.Push(Tuple.Create(path, entry.Item2 + 1));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return found;
        }

        // 답변 끝에 붙인 완료 근거 JSON 블록은 사용자에게 보여 줄 보고에서 뺀다
        internal static string StripCompletion(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            s = Regex.Replace(s, @"```(?:json)?\s*\{\s*""completion""[\s\S]*?```", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\{\s*""completion""\s*:\s*\{[\s\S]*\}\s*\}\s*$", "");
            return s.Trim();
        }

        static string Clip(string s) { s = (s ?? "").Trim(); return s.Length > 80 ? s.Substring(0, 80) + "…" : s; }
    }
}
