using System;

namespace AITeam
{
    static partial class McpSetup
    {
        static readonly object pythonSync = new object();
        static string pythonPath;
        static string pythonState = "checking", pythonMessage = "Python 환경을 확인하고 있어요.";

        public static void PreparePython()
        {
            try { EnsurePython(); }
            catch (Exception ex) { lock (sync) { pythonState = "needs_input"; pythonMessage = ex.Message + " 업무를 맡기면 AI가 대체 설치 방법을 조사하고 필요한 설정을 여쭤봅니다."; } }
        }

        public static string EnsurePython()
        {
            lock (pythonSync)
            {
                var py = FindPython();
                if (py != null) { lock (sync) { pythonState = "ready"; pythonMessage = "Python 준비 완료 · 문서 처리, 반복 작업 자동화와 Python 기반 MCP를 사용할 수 있어요."; } return py; }
                lock (sync) { pythonState = "installing"; pythonMessage = "문서·자료 처리, 반복 작업 자동화와 MCP 연결에 사용할 Python을 자동 설치하고 있어요."; }
                var winget = Agents.FindExe("winget");
                if (winget == null) throw new InvalidOperationException("Windows 앱 설치 관리자(winget)를 찾지 못했어요.");
                var r = Agents.RunQuick(winget, "install --id Python.Python.3.13 --exact --source winget --scope user --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 15 * 60000);
                py = FindPython();
                if (py == null)
                {
                    r = Agents.RunQuick(winget, "install --id Python.Python.3.13 --exact --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", 15 * 60000);
                    py = FindPython();
                }
                if (py == null) throw new InvalidOperationException("Python 설치 후 실행 확인이 되지 않았어요: " + Tail(r.Item2, 600));
                lock (sync) { pythonState = "ready"; pythonMessage = "Python 설치와 실행 확인을 마쳤어요."; }
                return py;
            }
        }
    }
}
