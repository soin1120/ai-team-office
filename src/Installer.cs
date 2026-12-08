using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace AITeam
{
    // 클릭 한 번 설치: 설명이 적힌 PowerShell 창을 열어 공식 설치 → 로그인까지 차례로 진행.
    // 로그인이 끝나면 프로그램이 알아서 확인하고 창을 닫는다 (사용자는 브라우저에서 로그인만 하면 된다).
    static class Installer
    {
        static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AITeam");

        static string Q(string s) { return "'" + s.Replace("'", "''") + "'"; }

        static string Header(string title, string why)
        {
            return "Write-Host ''\r\nWrite-Host '==================================================' -ForegroundColor DarkCyan\r\n" +
                   "Write-Host " + Q("  " + title) + " -ForegroundColor Cyan\r\n" +
                   "Write-Host '==================================================' -ForegroundColor DarkCyan\r\n" +
                   string.Join("", why.Split('\n').Select(l => "Write-Host " + Q("  " + l) + " -ForegroundColor Gray\r\n").ToArray()) +
                   "Write-Host ''\r\n";
        }

        static string Step(string text) { return "Write-Host " + Q("▶ " + text) + " -ForegroundColor Yellow\r\n"; }

        // 새로 설치한 프로그램이 바로 보이도록 PATH 다시 읽기
        const string RefreshPath = "$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')\r\n";

        static string Part(string id, bool installed)
        {
            var sb = new StringBuilder();
            switch (id)
            {
                case "claude":
                    sb.Append(Header("클로드 (Claude Code)", "팀장 역할을 맡는 AI예요. 요청을 해석하고 일을 나누고 검토해요.\nClaude Pro 이상 구독 계정이 필요해요. 설치는 Anthropic 공식 설치 스크립트로 해요."));
                    if (!installed)
                    {
                        sb.Append(Step("1/2 설치하는 중이에요 (공식 스크립트: https://claude.ai/install.ps1)"));
                        sb.Append("irm https://claude.ai/install.ps1 | iex\r\n" + RefreshPath);
                    }
                    sb.Append(Step((installed ? "" : "2/2 ") + "로그인할게요. 잠시 뒤 브라우저가 열리면 Claude 계정으로 로그인만 하세요. 끝나면 이 창은 저절로 닫혀요."));
                    // claude auth login: 브라우저 로그인만 하고 스스로 끝난다 (대화 화면을 열지 않음). 옛 버전이면 대화 화면으로 대신 로그인
                    sb.Append("$c = Join-Path $env:USERPROFILE '.local\\bin\\claude.exe'; if (-not (Test-Path $c)) { $c = 'claude' }\r\n& $c auth login\r\nif ($LASTEXITCODE -ne 0) { & $c }\r\n");
                    break;
                case "codex":
                    sb.Append(Header("코덱스 (OpenAI Codex CLI)", "지시서대로 구현·수정·테스트를 정확히 해내는 실행 담당 AI예요.\nChatGPT Plus 이상 구독 계정이 필요해요. Codex는 Node.js 위에서 돌아가서, 없으면 Node.js부터 깔아요."));
                    if (!installed)
                    {
                        sb.Append(Step("1/3 Node.js 확인 (없으면 Microsoft winget으로 공식 LTS 버전 설치)"));
                        sb.Append("if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { winget install -e --id OpenJS.NodeJS.LTS --accept-source-agreements --accept-package-agreements; " + RefreshPath.Trim() + " } else { Write-Host '  Node.js는 이미 있어요.' -ForegroundColor Green }\r\n");
                        sb.Append(Step("2/3 Codex CLI 설치 (npm 공식 패키지 @openai/codex)"));
                        sb.Append("npm install -g @openai/codex\r\n" + RefreshPath);
                    }
                    sb.Append(Step((installed ? "" : "3/3 ") + "로그인할게요. 브라우저가 열리면 ChatGPT 계정으로 로그인만 하세요. 끝나면 이 창은 저절로 닫혀요."));
                    sb.Append("$x = Join-Path $env:APPDATA 'npm\\codex.cmd'; if (-not (Test-Path $x)) { $x = 'codex' }\r\n& $x login\r\n");
                    break;
                case "gemini":
                    sb.Append(Header("제미나이 (Google Antigravity CLI · agy)", "자료 모으기·개수 세기·형식 정리 같은 쉽고 양 많은 일을 맡는 AI예요.\n구글 계정이 필요해요. 설치는 구글 공식 설치 스크립트로 해요.\n※ 구글 공식 FAQ상 개인(무료) 계정을 다른 앱에서 자동 실행하는 건 지원 대상이 아니에요. 사용 여부는 직접 판단하세요."));
                    if (!installed)
                    {
                        sb.Append(Step("1/2 설치하는 중이에요 (공식 스크립트: https://antigravity.google/cli/install.ps1)"));
                        sb.Append("irm https://antigravity.google/cli/install.ps1 | iex\r\n" + RefreshPath);
                    }
                    sb.Append(Step((installed ? "" : "2/2 ") + "로그인할게요. '1. Google OAuth'를 고르고 브라우저에서 로그인하세요. 로그인이 확인되면 이 창은 저절로 닫혀요."));
                    sb.Append("$g = Join-Path $env:LOCALAPPDATA 'agy\\bin\\agy.exe'; if (-not (Test-Path $g)) { $g = 'agy' }\r\n& $g\r\n");
                    break;
            }
            return sb.ToString();
        }

        // ids: 설치·로그인할 AI 목록. installed: 이미 설치된 AI (로그인만)
        public static string Launch(List<string> ids, HashSet<string> installed)
        {
            ids = ids.Where(i => Agents.Order.Contains(i)).ToList();
            if (ids.Count == 0) return "설치할 AI를 골라 주세요.";
            lock (opening) if (ids.All(opening.Contains)) return null; // 같은 창이 이미 열려 있음
            Directory.CreateDirectory(DataDir);
            var sb = new StringBuilder();
            sb.Append("$ErrorActionPreference = 'Continue'\r\n");
            sb.Append("Write-Host 'AI 팀 사무실 — 팀원 설치 도우미' -ForegroundColor White\r\n");
            sb.Append("Write-Host '이 창은 공식 설치 명령을 차례로 실행해요. 중간에 묻는 창이 뜨면 안내대로 진행해 주세요.' -ForegroundColor Gray\r\n");
            foreach (var id in ids) sb.Append(Part(id, installed.Contains(id)));
            // 끝까지 오면 잠깐 보여 주고 스스로 닫는다. 로그인이 확인되지 않았을 때만 창을 남겨 오류를 읽을 수 있게 한다.
            sb.Append("Write-Host ''\r\n$ok = $true\r\n");
            if (ids.Contains("claude")) sb.Append("$c = Join-Path $env:USERPROFILE '.local\\bin\\claude.exe'; if (-not (Test-Path $c)) { $c = 'claude' }; & $c auth status *> $null; if ($LASTEXITCODE -ne 0) { $ok = $false }\r\n");
            if (ids.Contains("codex")) sb.Append("$x = Join-Path $env:APPDATA 'npm\\codex.cmd'; if (-not (Test-Path $x)) { $x = 'codex' }; & $x login status *> $null; if ($LASTEXITCODE -ne 0) { $ok = $false }\r\n");
            sb.Append("if ($ok) { Write-Host '모두 끝났어요! 이 창은 3초 뒤 닫히고, AI 팀 사무실이 알아서 다시 확인해요.' -ForegroundColor Green; Start-Sleep 3 }\r\n");
            sb.Append("else { Write-Host '로그인이 확인되지 않았어요. 위 내용을 확인한 뒤 Enter를 누르면 창이 닫혀요.' -ForegroundColor Red; Read-Host | Out-Null }\r\n");
            var ps1 = Path.Combine(DataDir, "install-" + string.Join("-", ids.ToArray()) + ".ps1");
            File.WriteAllText(ps1, sb.ToString(), new UTF8Encoding(true));
            var p = Process.Start(new ProcessStartInfo("powershell.exe", "-ExecutionPolicy Bypass -File \"" + ps1 + "\"") { UseShellExecute = true });
            Watch(p, ids);
            return null;
        }

        // 같은 AI의 로그인 창을 겹쳐 열지 않는다
        static readonly HashSet<string> opening = new HashSet<string>();

        // 로그인만 다시 하기 (업무 중 로그인이 끊겼을 때 프로그램이 직접 연다). 이미 열려 있으면 다시 열지 않는다.
        public static string Login(string id)
        {
            lock (opening) if (opening.Contains(id)) return null;
            return Launch(new List<string> { id }, new HashSet<string> { id });
        }

        // 창이 열려 있는 동안 3초마다 로그인 상태를 확인한다. 모두 로그인되면 창을 닫고 팀원 목록을 새로 읽는다.
        static void Watch(Process p, List<string> ids)
        {
            if (p == null) return;
            lock (opening) foreach (var i in ids) opening.Add(i);
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    bool wasReady = ids.All(Agents.CheckLogin); // 원래 로그인돼 있던 경우엔 설치·업데이트 도중 창을 닫지 않는다
                    var until = DateTime.Now.AddMinutes(20);
                    while (DateTime.Now < until)
                    {
                        System.Threading.Thread.Sleep(3000);
                        bool exited; try { exited = p.HasExited; } catch { exited = true; }
                        if (exited) break;
                        if (!wasReady && ids.All(Agents.CheckLogin))
                        {
                            System.Threading.Thread.Sleep(1500); // 브라우저 완료 화면·저장이 끝날 틈
                            KillTree(p);
                            break;
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (opening) foreach (var i in ids) opening.Remove(i);
                    try { Team.I.GetAgents(true); } catch { }
                }
            }) { IsBackground = true };
            th.Start();
        }

        static void KillTree(Process p)
        {
            try
            {
                using (var k = Process.Start(new ProcessStartInfo("taskkill.exe", "/T /F /PID " + p.Id) { CreateNoWindow = true, UseShellExecute = false }))
                    if (k != null) k.WaitForExit(5000);
            }
            catch { }
        }
    }
}
