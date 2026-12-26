using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class CmdChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;
        private const string Write = "echo ran>>proof.txt";

        internal static async Task Run(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "CMD 한글 & 공백")).FullName;
            Checks.Assert(Path.IsPathRooted(CmdShell.PathName) && File.Exists(CmdShell.PathName)
                && Path.GetFileName(CmdShell.PathName).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase),
                "CMD resolves to an absolute system executable");

            File.WriteAllBytes(Path.Combine(work, "결과 & 확인.txt"), Encoding.GetEncoding(949).GetBytes("파일 확인 성공\r\n")
                .Concat(Encoding.UTF8.GetBytes("UTF-8 한글\r\n")).ToArray());
            File.WriteAllText(Path.Combine(work, "error.txt"), "경고 메시지\r\n", Encoding.GetEncoding(949));
            // The nested process runs in the OS architecture, where the WOW64 Sysnative alias is absent.
            string native = "\"" + Path.Combine(Environment.SystemDirectory, "cmd.exe") + "\" /d /c ";
            int starts = 0;
            string output = await CmdShell.Run(work, native + "type \"결과 & 확인.txt\" && type error.txt 1>&2",
                None, beforeEffect: () => starts++);
            Checks.Assert(starts == 1 && output.StartsWith("종료 코드 0\n") && output.Contains("파일 확인 성공")
                && output.Contains("UTF-8 한글") && output.Contains("표준 오류\n경고 메시지"),
                "CMD preserves quoted executable and filename, working directory, CP949, UTF-8 and stderr");
            output = await CmdShell.Run(work, native + "exit 37", None);
            Checks.Assert(output.StartsWith("종료 코드 37\n"), "CMD reports the native child exit code");
            File.WriteAllText(Path.Combine(work, "long.txt"), new string('한', 60000), new UTF8Encoding(false));
            output = await CmdShell.Run(work, "type long.txt & type long.txt 1>&2 & exit /b 9", None);
            Checks.Assert(output.StartsWith("종료 코드 9\n") && output.Contains("한한한") && !output.Contains("\uFFFD")
                && output.Length < 45000 && output.Split(new[] { "출력 일부 생략" }, StringSplitOptions.None).Length == 3,
                "CMD drains both oversized streams with separate limits and a nonzero exit code");

            string marker = Path.Combine(work, "proof.txt");
            int rejected = 0;
            foreach (string invalid in new[] { " ", Write + "\r\n" + Write, Write + "\0", new string('x', 8001) }) {
                try { await CmdShell.Run(work, invalid, None, beforeEffect: () => starts++); }
                catch (ArgumentException) { rejected++; }
            }
            Checks.Assert(rejected == 4 && starts == 1 && !File.Exists(marker), "CMD rejects blank, multiline, NUL and oversized input before launch");
            bool unc = false;
            try { CmdShell.Validate(@"\\example.invalid\share", "cd"); }
            catch (IOException) { unc = true; }
            Checks.Assert(unc, "CMD refuses UNC working directories before it could fall back to Windows");
            using (var stop = new CancellationTokenSource()) {
                bool stopped = false;
                try { await CmdShell.Run(work, Write, stop.Token, beforeEffect: stop.Cancel); }
                catch (OperationCanceledException) { stopped = true; }
                Checks.Assert(stopped && !File.Exists(marker), "CMD honors a stop at the last pre-launch checkpoint");
            }
            using (var stop = new CancellationTokenSource(10000)) {
                // Synchronize on real execution and keep the command local to cmd.exe, with no network or child process.
                var running = CmdShell.Run(work, "echo ready>started.txt & for /L %i in (1,1,10000000) do @rem wait", stop.Token);
                while (!File.Exists(Path.Combine(work, "started.txt")) && !running.IsCompleted) await Task.Delay(10);
                stop.Cancel();
                bool stopped = false;
                try { await running; }
                catch (OperationCanceledException) { stopped = true; }
                Checks.Assert(stopped && File.Exists(Path.Combine(work, "started.txt")), "CMD honors cancellation after launch");
            }
            await WireChecks(root, work, marker);
        }

        private static Obj Call(string id, string command, string reason)
        {
            return new Obj { { "type", "function_call" }, { "namespace", "local" }, { "name", "cmd" },
                { "call_id", id }, { "arguments", Json.Encode(new { command, reason }) } };
        }

        private sealed class Model : HttpMessageHandler
        {
            internal Obj Command, Tool;
            internal string Result;
            private int requests;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Obj body = Json.Parse(await request.Content.ReadAsStringAsync());
                object item;
                if (++requests == 1) {
                    Tool = body.Items("tools").Single().Items("tools").SingleOrDefault(t => t.Text("name") == "cmd");
                    item = Command;
                } else {
                    if (requests != 2) throw new InvalidOperationException("Unexpected model request");
                    Result = body.Items("input").Single(i => i.Text("type") == "function_call_output"
                        && i.Text("call_id") == Command.Text("call_id")).Text("output");
                    item = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "확인했습니다." } } };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(new {
                    type = "response.completed", response = new { status = "completed", output = new[] { item } }
                }) + "\n\n") };
            }

            internal async Task Ask(Workspace ws, ChatRecord chat, bool readOnly = false, Func<string, bool> retry = null)
            {
                using (var service = new Service(this)) {
                    await new Agent(service, ws, (kind, value) => {}, chat, confirmInterrupted: retry)
                        .Ask("확인", "fixture", ct => Task.FromResult("fixture"), None, readOnly: readOnly, fullAccess: retry != null);
                }
            }
        }

        private static async Task WireChecks(string root, string work, string marker)
        {
            Review shown = null;
            bool approve = false;
            var ws = new Workspace(work, Path.Combine(root, "cmd-backups"), r => { shown = r; return approve; }, msg => {});
            var denied = new Model { Command = Call("deny", Write, "출력 확인") };
            await denied.Ask(ws, ChatRecord.New("test", work, "검토"));
            Checks.Assert(denied.Tool != null && ((Obj)((Obj)denied.Tool["parameters"])["properties"]).Keys
                .OrderBy(k => k).SequenceEqual(new[] { "command", "reason" }), "CMD tool schema exposes command and reason");
            Checks.Assert(shown != null && shown.IsCommand && shown.Title.Contains("CMD") && shown.Path == work
                && shown.After == Write && shown.Reason == "출력 확인" && denied.Result.StartsWith("사용자가 거절") && !File.Exists(marker),
                "CMD review shows the interpreter, exact command, directory and reason, and respects denial");

            approve = true;
            shown = null;
            var readOnly = new Model { Command = Call("readonly", Write, "조회") };
            await readOnly.Ask(ws, ChatRecord.New("test", work, "조회"), readOnly: true);
            Checks.Assert(readOnly.Tool == null && readOnly.Result.Contains("읽기 전용") && shown == null && !File.Exists(marker),
                "read-only mode hides CMD and rejects a model-injected CMD call before review");

            bool stopped = false;
            try {
                await ws.Run("cmd", Json.Parse(denied.Command.Text("arguments")), None, beforeEffect: () => {
                    if (shown != null) throw new OperationCanceledException();
                });
            } catch (OperationCanceledException) { stopped = true; }
            Checks.Assert(stopped && shown != null && !File.Exists(marker),
                "CMD rechecks pending interruptions between approval and execution");

            var pending = ChatRecord.New("test", work, "중단");
            var original = Call("original", Write, "기존 사유");
            original["name"] = "local.cmd";
            var step = RepairJournal.Plan(original).Step;
            var otherShell = Call("same-text", Write, "기존 사유");
            otherShell["name"] = "powershell";
            Checks.Assert(step.Tool == "cmd" && step.Fingerprint != null && step.Fingerprint == RepairJournal.Plan(otherShell).Step.Fingerprint,
                "switching interpreters does not clear an interrupted command with the same text");
            step.State = "unknown";
            RepairJournal.Remember(pending, step, "중단");
            string confirmation = null;
            var repeat = new Model { Command = Call("different-id", Write, "다른 사유") };
            await repeat.Ask(ws, pending, retry: prompt => { confirmation = prompt; return false; });
            Checks.Assert(confirmation != null && confirmation.Contains(Write) && repeat.Result.Contains("재실행 승인")
                && pending.UnconfirmedActions.Contains(step.Fingerprint) && !File.Exists(marker),
                "uncertain CMD action requires confirmation despite a new ID, changed reason and full access");

            shown = null;
            var approved = new Model { Command = Call("run", Write + "& echo done& exit /b 7", "검증") };
            var chat = ChatRecord.New("test", work, "실행");
            await approved.Ask(ws, chat);
            var actual = chat.Repairs.Single(s => s.Id == "run");
            Checks.Assert(shown != null && actual.Tool == "cmd" && actual.Target == shown.After && actual.Fingerprint != step.Fingerprint
                && actual.State == "exit_nonzero" && RepairJournal.Outcome(actual, "종료 코드 0\n") == "exit_zero"
                && approved.Result.StartsWith("종료 코드 7\ndone") && File.ReadAllLines(marker).SequenceEqual(new[] { "ran" }),
                "approved CMD runs once and propagates output and failure to both the model and repair journal");
        }
    }
}
