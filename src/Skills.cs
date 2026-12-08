using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AITeam
{
    // 스킬(SKILL.md 폴더) 보관함: 한곳에 모아 두고 팀원마다 켜고 끈다
    //  - 클로드: 실행할 때 켜진 스킬만 담은 플러그인 폴더를 --plugin-dir 로 붙인다 (사용자 설정은 건드리지 않음)
    //  - 코덱스: ~/.agents/skills/<이름> 에 복사 (공식 사용자 스킬 위치)
    //  - 제미나이(agy): ~/.gemini/config/skills/<이름> 에 복사 (공식 전역 스킬 위치)
    //  복사본에는 표시 파일(.aiteam-managed)을 넣어, 끌 때 우리가 넣은 것만 지운다. 사용자가 직접 넣은 스킬은 건드리지 않는다.
    static class Skills
    {
        static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AITeam");
        public static readonly string Dir = Path.Combine(Root, "skills");
        static readonly string StatePath = Path.Combine(Root, "skills.json");
        public static readonly string PluginDir = Path.Combine(Root, "claude-skills-plugin");
        const string Marker = ".aiteam-managed";
        static readonly object sync = new object();
        static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public class Skill { public string Name, Description, Dir; public Dictionary<string, bool> On = new Dictionary<string, bool>(); }

        // 각 CLI가 스스로 읽는 스킬 위치 (이미 가진 스킬 찾기용). 첫 번째가 우리가 복사해 넣는 곳
        static readonly Dictionary<string, string[]> CliDirs = new Dictionary<string, string[]>
        {
            { "claude", new[] { Path.Combine(Home, ".claude", "skills") } },
            { "codex", new[] { Path.Combine(Home, ".agents", "skills"), Path.Combine(Home, ".codex", "skills") } },
            { "gemini", new[] { Path.Combine(Home, ".gemini", "config", "skills"), Path.Combine(Home, ".gemini", "antigravity-cli", "skills"), Path.Combine(Home, ".gemini", "skills"), Path.Combine(Home, ".gemini", "antigravity", "skills") } },
        };

        public static bool SafeName(string n) { return !string.IsNullOrEmpty(n) && n.Length <= 64 && Regex.IsMatch(n, @"\A[a-z0-9][a-z0-9\-_]*\z"); }

        static string Slug(string n)
        {
            n = Regex.Replace((n ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9\-_]+", "-").Trim('-');
            if (n.Length > 64) n = n.Substring(0, 64).Trim('-');
            return n;
        }

        // SKILL.md 머리말(--- name / description ---)
        static string[] Front(string skillMd)
        {
            string name = null, desc = null;
            try
            {
                var lines = File.ReadAllLines(skillMd, Encoding.UTF8);
                if (lines.Length > 0 && lines[0].Trim() == "---")
                {
                    for (int i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
                    {
                        var l = lines[i];
                        if (l.StartsWith("name:")) name = l.Substring(5).Trim().Trim('"', '\'');
                        else if (l.StartsWith("description:"))
                        {
                            desc = l.Substring(12).Trim();
                            if (desc == "|" || desc == ">" || desc == ">-" || desc == "|-")
                            {
                                var sb = new StringBuilder();
                                for (int k = i + 1; k < lines.Length && (lines[k].StartsWith(" ") || lines[k].StartsWith("\t")); k++) sb.Append(lines[k].Trim()).Append(' ');
                                desc = sb.ToString().Trim();
                            }
                            desc = desc.Trim('"', '\'');
                        }
                    }
                }
            }
            catch { }
            return new[] { name, desc };
        }

        static Dictionary<string, object> LoadState()
        {
            try { if (File.Exists(StatePath)) return Json.Parse(File.ReadAllText(StatePath, Encoding.UTF8)) as Dictionary<string, object> ?? new Dictionary<string, object>(); }
            catch { }
            return new Dictionary<string, object>();
        }
        static void SaveState(Dictionary<string, object> st)
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(StatePath, Json.Stringify(st), new UTF8Encoding(false));
        }

        public static List<Skill> Library()
        {
            var list = new List<Skill>();
            lock (sync)
            {
                if (!Directory.Exists(Dir)) return list;
                var st = LoadState();
                foreach (var d in Directory.GetDirectories(Dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var md = Path.Combine(d, "SKILL.md");
                    if (!File.Exists(md)) continue;
                    var f = Front(md);
                    var k = new Skill { Name = Path.GetFileName(d), Description = f[1] ?? "", Dir = d };
                    foreach (var id in Agents.Order) k.On[id] = Json.Str(st, k.Name, id) != "False"; // 기본: 모두 켬
                    list.Add(k);
                }
            }
            return list;
        }

        // 팀원이 쓸 수 있는 켜진 스킬
        public static List<Skill> For(string agent) { return Library().Where(k => k.On.ContainsKey(agent) && k.On[agent]).ToList(); }

        // 클로드 실행 인자: 켜진 스킬이 있으면 --plugin-dir 로 붙인다 (없으면 null → 예전처럼 스킬 끔)
        public static string ClaudePluginDir()
        {
            try
            {
                var on = For("claude");
                if (on.Count == 0) return null;
                lock (sync)
                {
                    var skillsDir = Path.Combine(PluginDir, "skills");
                    var want = new HashSet<string>(on.Select(k => k.Name), StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(skillsDir))
                        foreach (var d in Directory.GetDirectories(skillsDir)) if (!want.Contains(Path.GetFileName(d))) TryDelete(d);
                    foreach (var k in on)
                    {
                        var target = Path.Combine(skillsDir, k.Name);
                        if (!Directory.Exists(target) || Newer(k.Dir, target)) { TryDelete(target); CopyDir(k.Dir, target); }
                    }
                    var manifest = Path.Combine(PluginDir, ".claude-plugin", "plugin.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(manifest));
                    if (!File.Exists(manifest))
                        File.WriteAllText(manifest, "{\"name\":\"aiteam-skills\",\"version\":\"1.0.0\",\"description\":\"AI 팀 사무실 스킬 보관함\"}", new UTF8Encoding(false));
                }
                return PluginDir;
            }
            catch { return null; }
        }

        static bool Newer(string src, string dst)
        {
            try
            {
                var a = Directory.GetFiles(src, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
                var b = Directory.GetFiles(dst, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
                return a > b;
            }
            catch { return true; }
        }

        // 이 PC의 각 CLI가 이미 가진 스킬 (우리가 복사한 것은 빼고)
        public static List<Dictionary<string, object>> Found()
        {
            var lib = new HashSet<string>(Library().Select(k => k.Name), StringComparer.OrdinalIgnoreCase);
            var list = new List<Dictionary<string, object>>();
            foreach (var kv in CliDirs)
                foreach (var root in kv.Value)
                {
                    try
                    {
                        if (!Directory.Exists(root)) continue;
                        foreach (var d in Directory.GetDirectories(root))
                        {
                            var md = Path.Combine(d, "SKILL.md");
                            if (!File.Exists(md) || File.Exists(Path.Combine(d, Marker))) continue;
                            var f = Front(md);
                            var x = new Dictionary<string, object>();
                            x["agent"] = kv.Key; x["name"] = Path.GetFileName(d); x["description"] = f[1] ?? ""; x["dir"] = d;
                            x["inLibrary"] = lib.Contains(Path.GetFileName(d));
                            list.Add(x);
                        }
                    }
                    catch { }
                }
            return list;
        }

        public static Dictionary<string, object> ListJson(string report = null)
        {
            var d = new Dictionary<string, object>();
            d["dir"] = Dir;
            d["library"] = Library().Select(k => (object)new Dictionary<string, object> { { "name", k.Name }, { "description", k.Description }, { "dir", k.Dir }, { "on", k.On.ToDictionary(x => x.Key, x => (object)x.Value) } }).ToList();
            d["found"] = Found().Cast<object>().ToList();
            if (report != null) d["report"] = report;
            return d;
        }

        // 폴더(또는 SKILL.md 파일)를 보관함에 넣는다. 모든 팀원에게 켠 상태로
        public static string Import(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "폴더를 골라 주세요.";
            var src = path.Trim().Trim('"');
            if (File.Exists(src) && Path.GetFileName(src).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) src = Path.GetDirectoryName(src);
            if (!Directory.Exists(src)) return "폴더를 찾지 못했어요: " + src;
            if (!File.Exists(Path.Combine(src, "SKILL.md")))
            {
                // 스킬 여러 개가 든 상위 폴더면 그 안의 스킬을 모두 넣는다
                var subs = Directory.GetDirectories(src).Where(x => File.Exists(Path.Combine(x, "SKILL.md"))).ToList();
                if (subs.Count == 0) return "이 폴더에 SKILL.md가 없어요. 스킬 폴더(SKILL.md가 들어 있는 폴더)를 골라 주세요.";
                var msgs = subs.Select(Import).ToList();
                return subs.Count + "개 스킬을 넣었어요." + (msgs.Any(m => m != null && m.StartsWith("⚠")) ? " " + string.Join(" ", msgs.Where(m => m.StartsWith("⚠")).ToArray()) : "");
            }
            var f = Front(Path.Combine(src, "SKILL.md"));
            var name = Slug(f[0] ?? Path.GetFileName(src));
            if (!SafeName(name)) return "⚠ 스킬 이름을 정하지 못했어요: " + Path.GetFileName(src);
            if (Path.GetFullPath(src).TrimEnd('\\').StartsWith(Dir, StringComparison.OrdinalIgnoreCase)) return null;
            lock (sync)
            {
                var target = Path.Combine(Dir, name);
                TryDelete(target);
                CopyDir(src, target);
                try { File.Delete(Path.Combine(target, Marker)); } catch { }
            }
            Sync();
            return null;
        }

        public static string Create(string name, string description)
        {
            name = Slug(name);
            if (!SafeName(name)) return "이름은 영문 소문자·숫자·하이픈으로 지어 주세요 (예: hwp-report).";
            if (string.IsNullOrWhiteSpace(description)) return "언제 쓰는 스킬인지 설명을 한 문장 적어 주세요.";
            var target = Path.Combine(Dir, name);
            if (Directory.Exists(target)) return "같은 이름의 스킬이 이미 있어요.";
            Directory.CreateDirectory(target);
            var md = "---\nname: " + name + "\ndescription: " + description.Replace("\n", " ").Trim() + "\n---\n\n# " + name + "\n\n## 언제 쓰나\n" + description.Trim()
                   + "\n\n## 순서\n1. \n2. \n\n## 주의할 점\n- \n";
            File.WriteAllText(Path.Combine(target, "SKILL.md"), md, new UTF8Encoding(false));
            Sync();
            return null;
        }

        public static string Toggle(string name, string agent, bool on)
        {
            if (!SafeName(name) || !Agents.Order.Contains(agent)) return "잘못된 요청이에요.";
            lock (sync)
            {
                var st = LoadState();
                var m = st.ContainsKey(name) ? st[name] as Dictionary<string, object> : null;
                if (m == null) { m = new Dictionary<string, object>(); st[name] = m; }
                m[agent] = on;
                SaveState(st);
            }
            return Sync();
        }

        public static string Remove(string name)
        {
            if (!SafeName(name)) return "잘못된 요청이에요.";
            lock (sync)
            {
                TryDelete(Path.Combine(Dir, name));
                var st = LoadState(); st.Remove(name); SaveState(st);
            }
            return Sync();
        }

        // 코덱스·제미나이 위치에 켜진 스킬을 복사하고, 꺼진(또는 빠진) 스킬 중 우리가 넣은 것만 지운다
        public static string Sync()
        {
            var notes = new List<string>();
            var lib = Library();
            foreach (var agent in new[] { "codex", "gemini" })
            {
                var root = CliDirs[agent][0];
                try
                {
                    var want = lib.Where(k => k.On[agent]).ToList();
                    if (Directory.Exists(root))
                        foreach (var d in Directory.GetDirectories(root))
                            if (File.Exists(Path.Combine(d, Marker)) && !want.Any(k => k.Name.Equals(Path.GetFileName(d), StringComparison.OrdinalIgnoreCase))) TryDelete(d);
                    foreach (var k in want)
                    {
                        var target = Path.Combine(root, k.Name);
                        if (Directory.Exists(target) && !File.Exists(Path.Combine(target, Marker))) { notes.Add(Agents.NameOf(agent) + "에 같은 이름의 '" + k.Name + "'이 이미 있어서 그대로 둬요"); continue; }
                        if (!Directory.Exists(target) || Newer(k.Dir, target))
                        {
                            TryDelete(target);
                            CopyDir(k.Dir, target);
                            File.WriteAllText(Path.Combine(target, Marker), "AI 팀 사무실이 복사한 스킬이에요. 원본: " + k.Dir, new UTF8Encoding(false));
                        }
                    }
                }
                catch (Exception ex) { notes.Add(Agents.NameOf(agent) + " 스킬 위치에 쓰지 못했어요: " + ex.Message); }
            }
            ClaudePluginDir();
            return notes.Count > 0 ? string.Join(" · ", notes.ToArray()) : null;
        }

        static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(src))
            {
                var n = Path.GetFileName(d);
                if (n == ".git" || n == "node_modules") continue;
                CopyDir(d, Path.Combine(dst, n));
            }
        }

        static void TryDelete(string d) { try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }

        // 프롬프트에 넣을 짧은 목록 (이름·설명만. 본문은 CLI가 필요할 때 읽는다)
        public static string Block(string who, IEnumerable<string> members)
        {
            var lib = Library();
            if (lib.Count == 0) return "";
            var sb = new StringBuilder();
            if (who != null)
            {
                var mine = lib.Where(k => k.On.ContainsKey(who) && k.On[who]).ToList();
                if (mine.Count == 0) return "";
                sb.AppendLine("[쓸 수 있는 스킬 — 업무에 맞으면 먼저 그 스킬의 SKILL.md 절차를 따를 것]");
                foreach (var k in mine) sb.AppendLine("- " + k.Name + ": " + Cut(k.Description, 160));
            }
            else
            {
                sb.AppendLine("[팀 스킬 — 누가 어떤 스킬을 쓸 수 있는지. 업무를 나눌 때 맞는 스킬을 가진 팀원에게 맡기고 지시서에 스킬 이름을 적어]");
                var ms = (members ?? Agents.Order).ToList();
                foreach (var k in lib)
                {
                    var who2 = ms.Where(m => k.On.ContainsKey(m) && k.On[m]).Select(Agents.NameOf).ToArray();
                    if (who2.Length > 0) sb.AppendLine("- " + k.Name + " (" + string.Join(", ", who2) + "): " + Cut(k.Description, 140));
                }
            }
            sb.AppendLine();
            return sb.ToString();
        }

        static string Cut(string s, int n) { s = (s ?? "").Replace("\n", " ").Trim(); return s.Length > n ? s.Substring(0, n) + "…" : s; }
    }
}
