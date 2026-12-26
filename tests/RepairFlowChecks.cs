using System;
using System.Collections.Generic;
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
    internal static class RepairFlowChecks
    {
        internal static async Task Run(string root)
        {
            string work = Directory.CreateDirectory(Path.Combine(root, "실행 수리 예제")).FullName;
            string link = LaunchChecks.CreateFixture(work);
            var provider = new RepairProvider(Path.GetFileName(link));
            var storage = new History(Path.Combine(root, "repair-profile"), "repair-test");
            ChatRecord record = ChatRecord.New("repair-test", work, "이 프로그램을 고쳐줘");
            record.Pending = true;
            var approvals = new List<Review>();
            var workspace = new Workspace(work, Path.Combine(root, "repair-backups"), review => { approvals.Add(review); return true; }, s => { });
            using (var service = new Service(provider))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(70))) {
                try {
                    var agent = new Agent(service, workspace, (kind, text) => { }, record, () => storage.Save(record), null, storage);
                    await agent.Ask(record.Title, "fixture-model", token => Task.FromResult("test"), limit.Token);
                    Checks.Assert(provider.Finished && File.ReadAllText(Path.Combine(work, "app.settings")).Contains("mode=ready"),
                        "repair agent fixes a broken setting after reproducing the launch failure; same shortcut opens a window");
                    Checks.Assert(approvals.Count(a => a.IsCommand) == 2 && approvals.Count(a => !a.IsCommand) == 1,
                        "diagnosis is read-only, both launches and the config change go through existing approval");
                } finally {
                    if (provider.Pid > 0) LaunchChecks.CloseFixture(work, provider.Pid);
                }
            }
        }

        // A deterministic model stand-in drives the real agent, filesystem, launcher and history.
        private sealed class RepairProvider : HttpMessageHandler
        {
            private readonly string link;
            private int round;
            internal int Pid;
            internal bool Finished;

            internal RepairProvider(string link) { this.link = link; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var body = Json.Parse(await request.Content.ReadAsStringAsync());
                var last = body.Items("input").Last();
                string result = last.Text("output");
                object next;
                switch (++round) {
                    case 1:
                        next = Call("inspect", "diagnose_launch", new { path = link });
                        break;
                    case 2:
                        Checks.Assert(Object.Equals(Json.Parse(result).Value("executableExists"), true), "model receives resolved startup target");
                        next = Call("reproduce", "verify_launch", new { path = link, reason = "원래 바로가기에서 증상 확인" });
                        break;
                    case 3:
                        var failure = Json.Parse(result);
                        Checks.Assert(failure.Text("state") == "exited" && failure.Number("exitCode") == 73, "model receives actual early exit evidence");
                        next = Call("inspect-config", "read", new { path = "app.settings", offset = 0 });
                        break;
                    case 4:
                        Checks.Assert(Json.Parse(result).Text("text").Contains("mode=broken"), "model receives the fixture setting before editing");
                        next = Call("repair", "replace", new { path = "app.settings", old_text = "mode=broken", new_text = "mode=ready", reason = "예제의 잘못된 모드 수정" });
                        break;
                    case 5:
                        next = Call("retest", "verify_launch", new { path = link, reason = "동일한 바로가기로 재실행" });
                        break;
                    case 6:
                        var success = Json.Parse(result);
                        Pid = (int)success.Number("processId");
                        Checks.Assert(success.Text("state") == "window_observed" && Object.Equals(success.Value("windowVisible"), true),
                            "verification observes a real application window after repair");
                        Finished = true;
                        next = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "실행 창을 확인했습니다." } } };
                        break;
                    default: throw new InvalidOperationException("Unexpected repair fixture request");
                }
                var response = new { type = "response.completed", response = new { status = "completed", output = new[] { next } } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(response) + "\n\n", Encoding.UTF8, "text/event-stream") };
            }

            private static object Call(string id, string name, object args)
            {
                return new { type = "function_call", @namespace = "local", call_id = id, name, arguments = Json.Encode(args) };
            }
        }
    }
}
