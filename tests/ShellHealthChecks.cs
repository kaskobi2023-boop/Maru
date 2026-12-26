using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class ShellHealthChecks
    {
        private const string Folder = @"C:\가상 검사 폴더";
        private const string PsOutput = "종료 코드 0\n2.0\r\n" + Folder + "\r\n한글 출력 확인\r\n한글 명령 확인\r\n";
        private const string CmdOutput = "종료 코드 0\nMARU_CMD_READY\r\n" + Folder + "\r\n한글 명령 확인\r\n";

        internal static async Task Run()
        {
            var none = CancellationToken.None;
            int called = 0;
            string cmdProbe = null;
            ShellHealth.Runner ps = delegate { return Task.FromResult(PsOutput); };
            ShellHealth.Runner cmd = (dir, command, token, full, effect) => {
                called++;
                cmdProbe = command;
                return Task.FromResult(CmdOutput);
            };
            ShellHealth.Runner missing = delegate { throw new ShellStartException(2, "private failure"); };
            ShellHealth.Runner stalled = async (dir, command, token, full, effect) => {
                await Task.Delay(2000, token);
                return "";
            };
            var health = await ShellHealth.Check(Folder, none, ps, cmd, 2000, 2000);
            Checks.Assert(health.PowerShellOk && health.CommandPromptOk && health.Hint == "" &&
                health.Report.Contains("2.0") && health.Report.Contains("한글 출력 정상"), "healthy PS 2.0 and CMD probes");
            health = await ShellHealth.Check(Folder, none, missing, cmd, 2000, 2000);
            Checks.Assert(!health.PowerShellOk && health.CommandPromptOk && health.Hint.Contains("CMD passed") &&
                health.Report.Contains("실행 파일을 찾지") && !health.Report.Contains("private") &&
                called == 2 && cmdProbe.StartsWith("echo MARU_CMD_READY") && !cmdProbe.Contains("$"),
                "missing PowerShell still runs independent CMD probe");
            health = await ShellHealth.Check(Folder, none, stalled, cmd, 40, 2000);
            Checks.Assert(!health.PowerShellOk && health.CommandPromptOk && health.Report.Contains("시간 초과"),
                "PowerShell timeout leaves CMD its own deadline");
            var stuck = new TaskCompletionSource<string>();
            Task<ShellHealth> check = ShellHealth.Check(Folder, none, delegate { return stuck.Task; }, cmd, 40, 2000);
            bool continued = await Task.WhenAny(check, Task.Delay(3000)) == check;
            stuck.SetResult(PsOutput);
            health = await check;
            Checks.Assert(continued && !health.PowerShellOk && health.CommandPromptOk,
                "unresponsive process startup cannot stall the next probe");
            health = await ShellHealth.Check(Folder, none, ps, stalled, 2000, 40);
            Checks.Assert(health.PowerShellOk && !health.CommandPromptOk && health.Report.Contains("시간 초과"),
                "CMD timeout preserves PowerShell status");
            health = await ShellHealth.Check(Folder, none, delegate { return Task.FromResult("종료 코드 1\nprivate failure"); },
                delegate { throw new Win32Exception(1260); }, 2000, 2000);
            Checks.Assert(!health.PowerShellOk && !health.CommandPromptOk && health.Report.Contains("내장 도구") &&
                health.Report.Contains("정책") && !health.Report.Contains("private") && !health.Hint.Contains("private") &&
                !health.Hint.Contains(Folder), "both failures recommend built-ins without echoing paths or output");
            health = await ShellHealth.Check(Folder, none, delegate { throw new ShellStartException(577, "denied"); },
                cmd, 2000, 2000);
            Checks.Assert(!health.PowerShellOk && health.CommandPromptOk && health.Report.Contains("우회하지") &&
                health.Hint.Contains("blocked") && health.Hint.Contains("CMD passed"),
                "policy restriction reported without masking an independent CMD result");
            health = await ShellHealth.Check(Folder, none,
                delegate { return Task.FromResult(PsOutput.Replace("2.0", "bad")); },
                delegate { return Task.FromResult(CmdOutput.Replace(Folder, @"C:\Windows")); }, 2000, 2000);
            Checks.Assert(!health.PowerShellOk && !health.CommandPromptOk && health.Report.Contains("작업 폴더 확인 실패"),
                "zero exit with invalid version or wrong working directory fails probe");
            health = await ShellHealth.Check(Folder, none, ps,
                delegate { return Task.FromResult(CmdOutput.Replace("한글 명령 확인", "?? ?? ??")); }, 2000, 2000);
            Checks.Assert(health.CommandPromptOk && health.Report.Contains("한글 출력 확인 필요") && health.Hint.Contains("Korean"),
                "unreliable Korean output warning separate from shell availability");
            using (var stop = new CancellationTokenSource()) {
                int before = called;
                bool canceled = false;
                try {
                    await ShellHealth.Check(Folder, stop.Token, delegate { stop.Cancel(); return Task.FromResult(PsOutput); },
                        cmd, 2000, 2000);
                } catch (OperationCanceledException) { canceled = true; }
                Checks.Assert(canceled && before == called, "user cancellation stops both probes");
            }
        }
    }
}
