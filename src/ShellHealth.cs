using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    // A snapshot from an explicit environment check. Never run probes on startup or per turn.
    internal sealed class ShellHealth
    {
        private const string PowerShellProbe =
            "$PSVersionTable.PSVersion.ToString()\r\nWrite-Output $pwd.Path\r\nWrite-Output '한글 출력 확인'\r\n" +
            "$b = [Text.Encoding]::GetEncoding(949).GetBytes(\"한글 명령 확인\r\n\")\r\n" +
            "$s = [Console]::OpenStandardOutput()\r\n$s.Write($b, 0, $b.Length)\r\n$s.Flush()";
        private const string CmdProbe = "echo MARU_CMD_READY&cd&echo 한글 명령 확인";

        internal delegate Task<string> Runner(string folder, string command, CancellationToken cancel,
            bool fullAccess, Action beforeEffect);

        private sealed class Result
        {
            internal readonly string Summary;
            internal readonly bool Ok, Korean, Restricted;

            internal Result(string summary, bool ok = false, bool korean = false, bool restricted = false)
            {
                Summary = summary;
                Ok = ok;
                Korean = korean;
                Restricted = restricted;
            }
        }

        private readonly Result ps, cmd;
        private readonly Stopwatch age = Stopwatch.StartNew();
        private ShellHealth(Result powershell, Result commandPrompt) { ps = powershell; cmd = commandPrompt; }

        internal bool PowerShellOk { get { return ps.Ok; } }
        internal bool CommandPromptOk { get { return cmd.Ok; } }
        internal bool IsFresh { get { return age.Elapsed < TimeSpan.FromMinutes(10); } }

        internal string Report {
            get {
                string lines = "Windows PowerShell · " + ps.Summary + "\r\nCMD · " + cmd.Summary;
                if (ps.Restricted || cmd.Restricted)
                    return lines + "\r\n차단된 작업을 다른 셸로 우회하지 마세요. 마루 내장 도구로 PC 상태를 확인할 수 있습니다.";
                if (!ps.Ok && !cmd.Ok)
                    return lines + "\r\n두 셸을 확인하지 못했습니다. 마루 내장 도구로 파일 작업과 PC 진단을 계속할 수 있습니다.";
                if (!ps.Ok) return lines + "\r\n내장 도구와 CMD로 작업을 계속할 수 있습니다.";
                if (!cmd.Ok) return lines + "\r\n내장 도구와 PowerShell로 작업을 계속할 수 있습니다.";
                return lines;
            }
        }

        // No stderr, local paths or model-supplied strings in the hint. A repair can invalidate this snapshot.
        internal string Hint {
            get {
                if (!IsFresh || (ps.Korean && cmd.Korean)) return "";
                return "\nRecent local self-check: PowerShell " + State(ps) + ", CMD " + State(cmd) +
                    ". Prefer built-in tools. Do not bypass OS restrictions through another shell.";
            }
        }

        private static string State(Result result)
        {
            if (result.Restricted) return "blocked by permissions or policy";
            return !result.Ok ? "unverified" : result.Korean ? "passed" : "passed with unreliable Korean output";
        }

        internal static Task<ShellHealth> Check(string folder, CancellationToken cancel)
        {
            return Check(folder, cancel, Shell.Run, CmdShell.Run, 8000, 4000);
        }

        internal static async Task<bool> CheckPowerShell(string folder, CancellationToken cancel)
        {
            Result result = await Probe(folder, cancel, Shell.Run, true, 8000).ConfigureAwait(false);
            return result.Ok;
        }

        internal static async Task<ShellHealth> Check(string folder, CancellationToken cancel,
            Runner powershell, Runner commandPrompt, int psTimeoutMs, int cmdTimeoutMs)
        {
            // Independent deadlines, sequential execution to limit peak memory on 32-bit PCs.
            Result ps = await Probe(folder, cancel, powershell, true, psTimeoutMs).ConfigureAwait(false);
            Result cmd = await Probe(folder, cancel, commandPrompt, false, cmdTimeoutMs).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return new ShellHealth(ps, cmd);
        }

        private static async Task<Result> Probe(string folder, CancellationToken cancel, Runner run, bool ps, int timeoutMs)
        {
            cancel.ThrowIfCancellationRequested();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                // Process.Start itself can stall before the runner begins observing cancellation.
                CancellationToken token = deadline.Token;
                Task<Result> check = Task.Run(() => Execute(folder, token, run, ps), token);
                bool done = await Task.WhenAny(check, Task.Delay(timeoutMs, token)).ConfigureAwait(false) == check;
                deadline.Cancel();
                if (!done && !check.IsCompleted)
                    await Task.WhenAny(check, Task.Delay(500)).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                return done ? await check.ConfigureAwait(false) : new Result("검사 시간 초과");
            }
        }

        private static async Task<Result> Execute(string folder, CancellationToken token, Runner run, bool ps)
        {
            try {
                string output = await run(folder, ps ? PowerShellProbe : CmdProbe, token, false, null).ConfigureAwait(false);
                string[] lines = (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 3 || lines[0] != "종료 코드 0") return new Result("명령 실행 확인 실패");
                Version version = null;
                if (ps ? !Version.TryParse(lines[1].Trim(), out version) : lines[1].Trim() != "MARU_CMD_READY")
                    return new Result("응답 확인 실패");
                if (!String.Equals(lines[2].Trim().TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return new Result("작업 폴더 확인 실패");
                bool korean = output.Contains("한글 명령 확인") && (!ps || output.Contains("한글 출력 확인"));
                return new Result((ps ? version + " · " : "") + "실행 및 작업 폴더 확인 · " +
                    (korean ? "한글 출력 정상" : "한글 출력 확인 필요"), true, korean);
            } catch (Exception e) {
                if (e is TimeoutException) return new Result("검사 시간 초과");
                if (e is ShellStartException) return StartFailure(((ShellStartException)e).NativeErrorCode);
                if (e is Win32Exception) return StartFailure(((Win32Exception)e).NativeErrorCode);
                return new Result("실행 확인 실패");
            }
        }

        private static Result StartFailure(int code)
        {
            if (code == 2 || code == 3) return new Result("실행 파일을 찾지 못했습니다.");
            if (code == 5 || code == 740 || code == 1260 || code == 577)
                return new Result("실행 권한 또는 정책 확인 필요 (Windows 오류 " + code + ")", restricted: true);
            return new Result("시작 실패 · Windows 오류 " + code);
        }
    }
}
