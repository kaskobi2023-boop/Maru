using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class TerminalChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;

        private static Obj Command(string shell, string command)
        {
            return new Obj { { "shell", shell }, { "command", command }, { "reason", "진행 확인" } };
        }

        private static async Task<Obj> Poll(TerminalSessions terminals, string id, long offset, int wait = 2000)
        {
            return Json.Parse(await terminals.Run("terminal_poll",
                new Obj { { "session_id", id }, { "offset", offset }, { "wait_ms", wait } }, None));
        }

        private static async Task<Obj> Drain(TerminalSessions terminals, string id, long offset, StringBuilder output)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 15000) {
                var page = await Poll(terminals, id, offset);
                output.Append(page.Text("output"));
                offset = page.Number("next");
                if (page.Text("state") != "running" && !(bool)page["more"]) return page;
            }
            throw new TimeoutException("Terminal fixture did not finish.");
        }

        private static async Task Foreground(string work)
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var text = new StringBuilder();
            using (var cancel = new CancellationTokenSource(15000)) {
                var running = Shell.RunStreaming(work,
                    "[Console]::Write('진행 중')\r\nwhile (!(Test-Path '.\\go')) { Start-Sleep -Milliseconds 50 }\r\n" +
                    "[Console]::Error.WriteLine('오류 확인')\r\nexit 9", cancel.Token, false, null,
                    s => { text.Append(s); if (text.ToString().Contains("진행 중")) ready.TrySetResult(true); });
                await Task.WhenAny(ready.Task, running);
                bool early = ready.Task.IsCompleted && !running.IsCompleted;
                File.WriteAllText(Path.Combine(work, "go"), "");
                string result = await running;
                Checks.Assert(early && result.StartsWith("종료 코드 9\n진행 중") && result.Contains("표준 오류\n오류 확인") &&
                    !text.ToString().Contains(Shell.StartupMarker) && text.ToString().Contains("오류 확인"),
                    "PowerShell streams a partial line before exit, hides startup and preserves the command transcript");
            }
            var utf8 = new UTF8Encoding(false);
            string line = new string('a', 4095) + "분리한 한글\r\n";
            File.WriteAllText(Path.Combine(work, "k.txt"), line, utf8);
            File.WriteAllText(Path.Combine(work, "legacy.txt"), line, Encoding.GetEncoding(949));
            text.Clear();
            await CmdShell.RunStreaming(work, "type k.txt & type legacy.txt", None, false, null, s => text.Append(s));
            Checks.Assert(text.ToString() == line + line, "CMD streams UTF-8 and CP949 across pipe boundaries without double emission");
        }

        internal static async Task Run(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "터미널 & 공백")).FullName;
            await Foreground(work);
            Review shown = null;
            bool accept = false;
            int reviews = 0;
            var live = new StringBuilder();
            var terminals = new TerminalSessions(work, false, r => { reviews++; shown = r; return accept; },
                s => { lock (live) live.Append(s); });
            const string write = "echo ran>>proof.txt";
            string proof = Path.Combine(work, "proof.txt");
            try {
                var args = Command("cmd", write);
                var denied = await terminals.Run("terminal_start", args, None);
                Checks.Assert(denied.StartsWith("사용자가 거절") && shown.After == write && shown.Title.Contains("CMD") &&
                    shown.IsCommand && shown.Reason == "진행 확인" && shown.Path == work && !File.Exists(proof),
                    "denied background command shows exact review and never launches");
                accept = true;
                bool invalid = false;
                try { await terminals.Run("terminal_start", Command("cmd", write + "\r\n" + write), None); }
                catch (ArgumentException) { invalid = true; }
                Checks.Assert(invalid && reviews == 1, "background CMD validates before review");
                bool steered = false;
                try {
                    await terminals.Run("terminal_start", args, None, () => {
                        if (reviews == 2 && !File.Exists(proof)) throw new OperationCanceledException();
                    });
                } catch (OperationCanceledException) { steered = true; }
                Checks.Assert(steered && !File.Exists(proof), "background start rechecks steering after approval");
                string command = "[Console]::Write('before')\r\nwhile (!(Test-Path '.\\continue')) { Start-Sleep -Milliseconds 50 }\r\n" +
                    "[Console]::WriteLine('after')\r\nexit 17";
                var start = Json.Parse(await terminals.Run("terminal_start", Command("powershell", command), None));
                string id = start.Require("session_id");
                Obj early = null;
                for (int i = 0; i < 6; i++) {
                    early = await Poll(terminals, id, 0);
                    if (early.Text("output") != "") break;
                }
                long next = early.Number("next");
                var unchanged = await Poll(terminals, id, next, 10);
                Checks.Assert(early.Text("output") == "before" && early.Text("state") == "running" &&
                    unchanged.Text("output") == "" && unchanged.Number("next") == next,
                    "poll reads live output and cursor waits without replay");
                File.WriteAllText(Path.Combine(work, "continue"), "");
                var output = new StringBuilder();
                var end = await Drain(terminals, id, next, output);
                Checks.Assert(end.Text("state") == "exited" && end.Number("exit_code") == 17 && output.ToString().Trim() == "after"
                    && live.ToString().Contains(id), "background poll reports remaining data and actual exit code");
                File.WriteAllText(Path.Combine(work, "long.txt"), new string('x', 110000) + "TAIL", new UTF8Encoding(false));
                start = Json.Parse(await terminals.Run("terminal_start", Command("cmd", write + "& type long.txt"), None));
                id = start.Require("session_id");
                output.Clear();
                await Drain(terminals, id, 0, output);
                var first = await Poll(terminals, id, 0, 0);
                Checks.Assert((bool)first["truncated"] && (bool)first["more"] && first.Text("output").Length == 8000 &&
                    output.ToString().EndsWith("TAIL") && File.ReadAllLines(proof).Length == 1,
                    "bounded background transcript preserves newest output and repeated polls never restart commands");
                var slow = Command("powershell", "Start-Sleep -Seconds 30");
                var a = Json.Parse(await terminals.Run("terminal_start", slow, None));
                var b = Json.Parse(await terminals.Run("terminal_start", slow, None));
                bool limited = false;
                try { await terminals.Run("terminal_start", args, None); }
                catch (InvalidOperationException) { limited = true; }
                using (var one = Process.GetProcessById((int)a.Number("pid")))
                using (var two = Process.GetProcessById((int)b.Number("pid"))) {
                    var stopped = Json.Parse(await terminals.Run("terminal_stop", a, None));
                    Checks.Assert(limited && stopped.Text("state") == "stopped" && one.WaitForExit(3000) && !two.HasExited,
                        "concurrency limit and terminal_stop affect only the selected process");
                    await terminals.Close();
                    Checks.Assert(two.WaitForExit(3000), "ending an Ask reaps remaining background work");
                }
            } finally { terminals.Close().GetAwaiter().GetResult(); }
        }
    }
}
