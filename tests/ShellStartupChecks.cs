using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class ShellStartupChecks
    {
        // Use a normal system command as a controllable child. No changes to PowerShell,
        // PATH or policy are needed to simulate a silent start and early failures.
        private static Task<string> Fixture(string folder, string command, int startupMs = 5000)
        {
            return Shell.RunProcess("PowerShell", CmdShell.PathName, "/D /S /V:OFF /C \"" + command + "\"",
                folder, CancellationToken.None, false, null, startupMs);
        }

        internal static async Task Run(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "PowerShell 시작 확인")).FullName;
            bool missing = false;
            try {
                await Shell.RunProcess("PowerShell", Path.Combine(work, "absent.exe"), "", work,
                    CancellationToken.None, false, null);
            } catch (ShellStartException e) { missing = e.NativeErrorCode == 2; }
            Checks.Assert(missing, "real OS missing executable is classified as a failure before command execution");
            string command = "[Console]::Error.WriteLine('" + Shell.StartupMarker + "')\r\n" +
                "[Console]::Error.WriteLine('한글 오류')\r\nexit 7\r\n#";
            string result = await Shell.Run(work, command.PadRight(10000, 'x'), CancellationToken.None);
            Checks.Assert(result.StartsWith("종료 코드 7\n") && !result.Contains(Shell.NoStartupMarker)
                && result.Contains("표준 오류\n" + Shell.StartupMarker + "\r\n한글 오류")
                && result.IndexOf(Shell.StartupMarker, StringComparison.Ordinal) ==
                   result.LastIndexOf(Shell.StartupMarker, StringComparison.Ordinal),
                "PowerShell removes only the initial readiness line and accepts a full-length command");

            string split = "(<nul set /p =" + Shell.StartupMarker.Substring(0, 5) +
                "&echo " + Shell.StartupMarker.Substring(5) + ") 1>&2&exit /b 9";
            result = await Fixture(work, split);
            Checks.Assert(result == "종료 코드 9\n", "PowerShell readiness detection tolerates separate writes");

            result = await Fixture(work, "(echo first&echo " + Shell.StartupMarker + ") 1>&2&exit /b 8");
            Checks.Assert(result.Contains("표준 오류\nfirst\r\n" + Shell.StartupMarker)
                && result.EndsWith("\n" + Shell.NoStartupMarker, StringComparison.Ordinal),
                "an early failure preserves diagnostics and a non-leading marker");
            result = await Fixture(work, "exit /b 0");
            Checks.Assert(result == "종료 코드 0\n", "silent success does not mark the interpreter as failed");

            bool timedOut = false;
            try { await Fixture(work, "for /L %i in (1,1,10000000) do @rem wait", 150); }
            catch (ShellStartupTimeoutException) { timedOut = true; }
            Checks.Assert(timedOut, "silent startup has its own deadline and an uncertain outcome");
        }
    }
}
