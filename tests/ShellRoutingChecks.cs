using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ShellRoutingChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;

        private static object Command(string id, string name, string command)
        {
            return new { type = "function_call", name, call_id = id, arguments = Json.Encode(new { command, reason = "검사" }) };
        }

        private sealed class Model : HttpMessageHandler
        {
            private readonly Queue<object[]> replies;
            private readonly List<Obj> requests = new List<Obj>();
            internal ChatRecord Record;
            internal Model(params object[][] rounds) { replies = new Queue<object[]>(rounds); }

            internal bool Has(int index, string name)
            {
                return requests[index].Items("tools").Single().Items("tools").Any(t => t.Text("name") == name);
            }

            internal string Output(string id)
            {
                return requests.Last().Items("input").Single(t => t.Text("type") == "function_call_output"
                    && t.Text("call_id") == id).Text("output");
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
            {
                requests.Add(Json.Parse(await req.Content.ReadAsStringAsync()));
                object[] output = replies.Count > 0 ? replies.Dequeue() : new object[] {
                    new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "확인" } } }
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(new {
                    type = "response.completed", response = new { status = "completed", output }
                }) + "\n\n") };
            }

            internal async Task Ask(Workspace ws, ShellHealth health = null, Func<string, CancellationToken, Task<bool>> probe = null)
            {
                Record = ChatRecord.New("test", ws.Root, "확인");
                using (var service = new Service(this)) {
                    var agent = new Agent(service, ws, (k, v) => {}, Record);
                    agent.ShellHealth = health;
                    if (probe != null) agent.CheckPowerShell = probe;
                    await agent.Ask("점검", "fixture", ct => Task.FromResult("fixture"), None);
                }
            }
        }

        internal static async Task Run(string root)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "셸 전환")).FullName;
            string marker = Path.Combine(dir, "effect.txt");
            File.WriteAllText(Path.Combine(dir, "status.txt"), "builtin_read_ok");
            var reviews = new List<string>();
            bool accept = true;
            var ws = new Workspace(dir, null, review => { reviews.Add(review.Title); return accept; }, s => {});
            const string write = "echo repeated>>effect.txt";
            object first = Command("p", "powershell", write);
            object stale = Command("old", "powershell", "Write-Output stale");
            object verify = Command("verify", "cmd", "echo separate_cmd");
            object replay = Command("again", "cmd", write);
            object read = new { type = "function_call", name = "read", call_id = "read",
                arguments = Json.Encode(new { path = "status.txt", offset = 0 }) };
            int starts = 0;
            ws.PowerShellRunner = delegate { starts++; throw new ShellStartException(193, "bad executable"); };
            var broken = new Model(new[] { first, stale }, new[] { verify });
            await broken.Ask(ws);
            Checks.Assert(starts == 1 && broken.Has(0, "powershell") && !broken.Has(1, "powershell") && broken.Has(1, "cmd")
                && broken.Record.Repairs.Single(s => s.Id == "p").State == "start_failed"
                && broken.Output("p").Contains("193") && broken.Output("old").Contains("실행하지 않았습니다"),
                "failed start removes PowerShell immediately including stale calls in the same batch");
            Checks.Assert(reviews.SequenceEqual(new[] { "PowerShell 실행", "CMD 실행" }) && !File.Exists(marker)
                && broken.Output("verify").Contains("separate_cmd"), "a separately reviewed CMD request succeeds without replaying PS");

            reviews.Clear();
            ws.PowerShellRunner = delegate { throw new ShellStartException(1260, "policy"); };
            var policy = new Model(new[] { first }, new[] { replay, read });
            await policy.Ask(ws);
            Checks.Assert(reviews.Count == 1 && !policy.Has(1, "cmd") && !policy.Has(1, "powershell")
                && policy.Output("p").Contains("정책") && !File.Exists(marker) && policy.Output("read").Contains("builtin_read_ok"),
                "a blocked requested command cannot switch shells, while native file inspection continues");
            reviews.Clear();
            accept = false;
            var denied = new Model(new[] { first }, new[] { replay });
            await denied.Ask(ws);
            Checks.Assert(reviews.Count == 1 && denied.Output("again").Contains("거절") && !File.Exists(marker),
                "user denial of the same command holds across shells in the request");
            accept = true;

            int probes = 0;
            bool healthy = false;
            Func<string, CancellationToken, Task<bool>> probe = delegate { probes++; return Task.FromResult(healthy); };
            ws.PowerShellRunner = delegate { return Task.FromResult("종료 코드 7\nordinary failure"); };
            var ordinary = new Model(new[] { first });
            await ordinary.Ask(ws, probe: probe);
            Checks.Assert(probes == 0 && ordinary.Has(1, "powershell") && ordinary.Record.Repairs.Single().State == "exit_nonzero"
                && !File.Exists(marker), "ordinary nonzero exit does not probe, switch shells or repeat the command");
            ws.PowerShellRunner = delegate { return Task.FromResult("종료 코드 1\nfailure\n" + Shell.NoStartupMarker); };
            var runtime = new Model(new[] { first }, new[] { replay, verify });
            await runtime.Ask(ws, probe: probe);
            Checks.Assert(probes == 1 && !runtime.Has(1, "powershell") && runtime.Output("p").Contains("자체 검사")
                && runtime.Output("again").Contains("재실행 승인") && runtime.Output("verify").Contains("separate_cmd"),
                "missing PS signal and failed self-check allow new CMD work and guard against uncertain replay");
            healthy = true;
            var parser = new Model(new[] { first });
            await parser.Ask(ws, probe: probe);
            Checks.Assert(probes == 2 && parser.Has(1, "powershell") && !File.Exists(marker),
                "a failed script without a startup signal leaves a working PowerShell enabled after self-check");

            ShellHealth.Runner missing = delegate { throw new ShellStartException(2, "fixture"); };
            ShellHealth.Runner cmd = delegate { return Task.FromResult("종료 코드 0\nMARU_CMD_READY\n" + dir + "\n한글 명령 확인"); };
            var unavailable = await ShellHealth.Check(dir, None, missing, cmd, 3000, 3000);
            var oneShell = new Model(new[] { verify });
            await oneShell.Ask(ws, unavailable);
            Checks.Assert(!oneShell.Has(0, "powershell") && oneShell.Has(0, "cmd") && oneShell.Output("verify").Contains("separate_cmd"),
                "a previous failed PS check prevents an unnecessary startup attempt");
            unavailable = await ShellHealth.Check(dir, None, missing, missing, 3000, 3000);
            var nativeOnly = new Model(new[] { first, replay, read });
            await nativeOnly.Ask(ws, unavailable);
            Checks.Assert(!nativeOnly.Has(0, "powershell") && !nativeOnly.Has(0, "cmd") && nativeOnly.Has(0, "pc_inspect")
                && nativeOnly.Output("read").Contains("builtin_read_ok") && !File.Exists(marker), "both shells unavailable keeps built-ins operational");

            ws.PowerShellRunner = delegate { File.AppendAllText(marker, "once"); throw new ShellStartupTimeoutException(); };
            var timeout = new Model(new[] { first }, new[] { replay });
            await timeout.Ask(ws);
            Checks.Assert(!timeout.Has(1, "powershell") && timeout.Has(1, "cmd")
                && timeout.Record.Repairs.Single(s => s.Id == "p").State == "unknown"
                && timeout.Output("again").Contains("재실행 승인") && File.ReadAllText(marker) == "once",
                "uncertain PowerShell startup timeout retains the cross-shell replay guard after a possible effect");
        }
    }
}
