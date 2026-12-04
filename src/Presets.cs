using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AITeam
{
    // 작업 종류 프리셋: 사용자가 정한 작업 종류(게임 제작·문서 산출물 등)마다 지침과 쓸 모듈(MCP·도구)을 저장한다.
    //  고른 프리셋은 팀원 모두의 지시 앞에 붙고, 모듈은 도구 준비 단계에서 먼저 연결한다.
    static class Presets
    {
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AITeam", "presets.json");
        static readonly object sync = new object();

        static List<object> Defaults()
        {
            Func<string, string, string, string, string[], object> P = (id, icon, name, guide, modules) =>
                new Dictionary<string, object> { { "id", id }, { "icon", icon }, { "name", name }, { "guide", guide }, { "modules", modules.Cast<object>().ToList() } };
            return new List<object>
            {
                P("game", "🎮", "게임 제작",
                  "- 먼저 핵심 재미 한 줄과 조작·규칙을 정하고, 가장 작은 플레이 가능한 형태부터 만든다.\n- 만든 뒤에는 실제로 실행해 직접 플레이(입력·충돌·점수·게임오버)를 확인한다. 코드를 읽는 것만으로 완료라고 하지 않는다.\n- 엔진(Unity·Godot 등)을 쓰면 그 엔진의 MCP나 공식 CLI로 열고 실행해 확인한다.\n- 특정 기존 게임의 이름·캐릭터·그림·음악을 그대로 베끼지 않는다.",
                  new[] { "브라우저 실행·스크린샷 확인", "unity-mcp (Unity 사용 시)" }),
                P("doc", "📄", "문서·산출물",
                  "- 누가 읽고 무엇을 결정하려는 문서인지 먼저 정한다. 형식(한/글·PPT·Word·PDF·마크다운)은 요청을 따르고, 정하지 않았으면 가장 쓰기 쉬운 형식을 제안한다.\n- 사실·숫자는 근거(원문·파일)를 확인하고, 모르는 것은 지어내지 않는다.\n- 다 쓴 뒤 실제로 열어서 서식·깨진 글자·쪽 넘김을 확인한다.",
                  new[] { "hwp", "powerpoint" }),
                P("web", "🌐", "웹페이지·앱",
                  "- 화면은 실제 브라우저(헤드리스 크롬)로 열어 스크린샷과 클릭으로 확인한다.\n- 모바일 폭(375px)과 데스크톱 폭에서 모두 깨지지 않는지 본다.\n- 외부 라이브러리는 꼭 필요할 때만 쓰고, 파일 하나로 열리는 형태를 우선한다.",
                  new[] { "브라우저 실행·스크린샷 확인" }),
                P("3d", "🧊", "3D·Blender",
                  "- 모델링은 Blender MCP(blender-mcp)나 Blender 파이썬(bpy) 스크립트로 한다.\n- 만든 뒤 렌더 이미지로 모양·크기·재질을 확인하고, 폴리곤 수·UV·원점·배율을 점검한다.\n- 용도(게임 에셋·VRChat·3D 프린팅)에 맞는 폴리곤 수와 내보내기 형식(.fbx·.glb·.stl)을 맞춘다.",
                  new[] { "blender-mcp" }),
            };
        }

        public static List<object> All()
        {
            lock (sync)
            {
                try
                {
                    if (File.Exists(FilePath))
                    {
                        var list = Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) as System.Collections.IList;
                        if (list != null) return list.Cast<object>().ToList();
                    }
                }
                catch { }
                return Defaults();
            }
        }

        public static string Save(object raw)
        {
            var arr = raw as System.Collections.IList;
            if (arr == null) return "프리셋 목록 형식이 올바르지 않아요.";
            var clean = new List<object>();
            foreach (var o in arr.Cast<object>().Take(40))
            {
                var name = (Json.Str(o, "name") ?? "").Trim();
                if (name.Length == 0) continue;
                var id = Json.Str(o, "id");
                if (string.IsNullOrWhiteSpace(id)) id = Guid.NewGuid().ToString("N").Substring(0, 8);
                clean.Add(new Dictionary<string, object> {
                    { "id", id }, { "icon", Clip(Json.Str(o, "icon") ?? "📌", 4) }, { "name", Clip(name, 40) },
                    { "guide", Clip(Json.Str(o, "guide") ?? "", 6000) },
                    { "modules", Json.Arr(o, "modules").Select(Convert.ToString).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => (object)Clip(x.Trim(), 120)).Take(20).ToList() } });
            }
            lock (sync)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, Json.Stringify(clean), new UTF8Encoding(false)); }
                catch (Exception ex) { return "프리셋을 저장하지 못했어요: " + ex.Message; }
            }
            return null;
        }

        public static object Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return All().FirstOrDefault(o => Json.Str(o, "id") == id);
        }

        static string Clip(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }

        // AI 추천: 사용자가 정한 작업 종류에 가장 맞는 지침·모듈을 제안 (가볍게: 빠른 모델·낮은 강도, 파일 수정 없음)
        internal static AgentInfo SuggestAgent(IEnumerable<AgentInfo> available)
        {
            return available.FirstOrDefault(a => a.Id == "claude" && a.Ready) ?? available.FirstOrDefault(a => a.Id == "codex" && a.Ready);
        }

        public static object Suggest(IEnumerable<AgentInfo> available, string name, string desc, string mcpNames)
        {
            var agent = SuggestAgent(available);
            if (agent == null) return new Dictionary<string, object> { { "error", "추천을 받으려면 클로드나 코덱스의 로그인을 확인해 주세요." } };
            var p = new StringBuilder();
            p.AppendLine("AI 팀 사무실의 '작업 종류 프리셋'을 만들려고 해. 사용자가 정한 작업 종류에 가장 알맞은 일하는 방식과 모듈을 제안해. 파일은 만들거나 고치지 마.");
            p.AppendLine("[작업 종류] " + name);
            if (!string.IsNullOrWhiteSpace(desc)) p.AppendLine("[사용자 설명] " + desc);
            p.AppendLine("[지금 연결된 MCP] " + (string.IsNullOrWhiteSpace(mcpNames) ? "(없음)" : mcpNames));
            p.AppendLine("guide: 이 종류의 일을 잘 끝내기 위한 지침 3~6줄 (각 줄 '- '로 시작). 결과를 어떻게 실제로 확인하는지(실행·플레이·렌더·열어 보기)를 꼭 넣어.");
            p.AppendLine("modules: 이 일에 가장 맞는 MCP·도구·확인 방법 2~6개. 널리 쓰이는 공식·오픈소스만, 확실하지 않은 이름은 지어내지 마. 각 항목은 '이름 — 쓰는 이유' 한 줄.");
            p.AppendLine("다른 말 없이 JSON 하나만: {\"icon\":\"이모지 하나\",\"guide\":\"- ...\\n- ...\",\"modules\":[\"이름 — 이유\"]}");
            var args = "-p --output-format json --no-session-persistence --disable-slash-commands --model sonnet --effort low --permission-mode dontAsk --allowedTools WebSearch,WebFetch";
            bool codex = agent.Id == "codex";
            var cwd = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (codex) args = Agents.BuildArgs("codex", p.ToString(), cwd, true, false, null, "low", null, null, null).Item1;
            var psi = Agents.MakePsi(agent.Path, args, cwd);
            try
            {
                using (var proc = System.Diagnostics.Process.Start(psi))
                {
                    var w = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)); w.Write(p.ToString()); w.Flush(); w.Close();
                    var outTask = proc.StandardOutput.ReadToEndAsync(); proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(180000)) { Agents.Kill(proc); return new Dictionary<string, object> { { "error", "추천이 너무 오래 걸려서 멈췄어요. 다시 눌러 주세요." } }; }
                    string answer;
                    if (codex)
                    {
                        var parser = OutputParser.For("codex");
                        parser.Emit = (kind, message, detail) => { };
                        foreach (var line in outTask.Result.Split('\n')) parser.Line(line);
                        answer = parser.FinalText;
                    }
                    else answer = Json.Str(Json.Extract(outTask.Result), "result");
                    var j = Json.Extract(answer);
                    if (j == null) return new Dictionary<string, object> { { "error", "추천 결과를 읽지 못했어요. 다시 눌러 주세요." } };
                    return new Dictionary<string, object> { { "icon", Json.Str(j, "icon") ?? "📌" }, { "guide", Json.Str(j, "guide") ?? "" }, { "modules", Json.Arr(j, "modules").Select(Convert.ToString).Cast<object>().ToList() } };
                }
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "error", "추천을 받지 못했어요: " + ex.Message } }; }
        }
    }
}
