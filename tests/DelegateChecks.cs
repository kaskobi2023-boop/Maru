using System;
using System.Collections.Concurrent;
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
    internal static class DelegateChecks
    {
        private sealed class Endpoint : HttpMessageHandler
        {
            internal Func<Obj, CancellationToken, Task<HttpResponseMessage>> Respond;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                if (request.Headers.Authorization.Parameter != "fake") throw new Exception("Unexpected credential");
                return await Respond(Json.Parse(await request.Content.ReadAsStringAsync()), cancel);
            }
        }

        private static readonly Func<CancellationToken, Task<string>> Access = ct => Task.FromResult("fake");
        private static object Say(string text)
        { return new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }; }
        private static object Call(string id, string name, object args)
        { return new { type = "function_call", @namespace = "local", name, call_id = id, arguments = Json.Encode(args) }; }
        private static HttpResponseMessage Reply(params object[] output)
        {
            string data = Json.Encode(new { type = "response.completed", response = new { status = "completed", output } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + data + "\n\n", Encoding.UTF8, "text/event-stream") };
        }
        private static TaskCompletionSource<bool> Signal()
        { return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
        private static async Task Ready(Task signal)
        {
            if (await Task.WhenAny(signal, Task.Delay(7000)) != signal) throw new TimeoutException("Helper did not reach fixture");
            await signal;
        }
        private static async Task<string> Start(DelegateSession session, string task, CancellationToken ct)
        {
            var reply = Json.Parse(await session.Run("delegate_start", new Obj { { "task", task } }, ct));
            if (reply.Text("status") != "running") throw new Exception("Expected running receipt");
            return reply.Require("agent_id");
        }
        private static async Task<Obj> Wait(DelegateSession session, string id, int ms = 7000)
        {
            return Json.Parse(await session.Run("delegate_wait", new Obj { { "agent_id", id }, { "wait_ms", ms } }, CancellationToken.None));
        }
        private static async Task Reject<T>(Task operation, string check) where T : Exception
        {
            try { await operation; }
            catch (T) { Checks.Assert(true, check); return; }
            throw new Exception("Expected rejection: " + check);
        }

        internal static async Task Run(string root)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "delegates")).FullName;
            File.WriteAllText(Path.Combine(dir, "probe.txt"), "local-evidence");
            const string evidence = "0123456789abcdefghijklmnopqrstuvwxyz";
            File.WriteAllText(Path.Combine(dir, "rounds.txt"), evidence);
            var endpoint = new Endpoint();
            var both = Signal();
            var resume = Signal();
            var seen = new ConcurrentQueue<Obj>();
            int started = 0, slots = 0, released = 0, rounds = 0;
            var blocked = Signal();
            endpoint.Respond = async (body, cancel) => {
                var input = body.Items("input").ToList();
                string request = input.First().Text("content");
                if (request.EndsWith("loop") || request.EndsWith("finish-at-limit")) {
                    int n = Interlocked.Increment(ref rounds);
                    if (n > 32 || !request.Contains("32회")) throw new Exception("Unexpected helper budget");
                    if (n > 1 && Json.Parse(input.Last().Require("output")).Text("text") != evidence.Substring(n - 2))
                        throw new Exception("Missing helper evidence");
                    if (n == 32 && request.EndsWith("finish-at-limit")) return Reply(Say("done"));
                    return Reply(Call("read-" + n, "read", new { path = "rounds.txt", offset = n - 1 }));
                }
                if (request.EndsWith("block")) {
                    blocked.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, cancel);
                }
                seen.Enqueue(body);
                bool first = request.EndsWith("alpha");
                if (input.Count == 1) {
                    if (Interlocked.Increment(ref started) == 2) both.TrySetResult(true);
                    await Task.WhenAny(resume.Task, Task.Delay(10000, cancel));
                    cancel.ThrowIfCancellationRequested();
                    if (first) return Reply(Say("private progress"), Call("read", "read", new { path = "probe.txt", offset = 0 }));
                    return Reply(Call("write", "create", new { path = "unexpected.txt", content = "data", reason = "test" }),
                        Call("nested", "delegate_start", new { task = "do not start" }),
                        Call("screen", "desktop_capture", new { reason = "test" }),
                        Call("web", "web_search", new { query = "fixture", reason = "test" }),
                        Call("ask", "ask_user", new { question = "test", options = "" }));
                }
                return Reply(Say(first ? "alpha result" : new string('가', 5999) + "\uD83D\uDD0E뒤"));
            };
            var notices = new ConcurrentQueue<string>();
            bool available = false;
            Func<bool> acquire = () => { if (!available) return false; Interlocked.Increment(ref slots); return true; };
            Action release = () => { Interlocked.Decrement(ref slots); Interlocked.Increment(ref released); };
            using (var service = new Service(endpoint))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25))) {
                var ct = limit.Token;
                Func<DelegateSession> create = () => new DelegateSession(service, dir, "fixture", Access,
                    "high", "priority", 128000, acquire, release, notices.Enqueue);
                var session = create();
                try {
                    await Reject<ArgumentException>(Start(session, "  ", ct), "helper rejects empty task");
                    await Reject<ArgumentException>(Start(session, new string('t', 4001), ct), "helper rejects excessive task");
                    await Reject<InvalidOperationException>(Start(session, "alpha", ct), "shared chat capacity checked before starting helper");
                    available = true;
                    string first = await Start(session, "alpha", ct), second = await Start(session, "beta", ct);
                    await Ready(both.Task);
                    Checks.Assert(slots == 2 && first != second && (await Wait(session, first, 0)).Text("status") == "running",
                        "two independent helpers enter transport concurrently and poll without waiting");
                    await Reject<InvalidOperationException>(Start(session, "third", ct), "helper concurrency limit");
                    await Reject<ArgumentOutOfRangeException>(Wait(session, first, 30001), "helper wait is bounded");
                    await Reject<InvalidDataException>(Wait(session, "unknown"), "unknown helper ID rejected");
                    resume.TrySetResult(true);
                    Obj answer = await Wait(session, first), other = await Wait(session, second);
                    Checks.Assert(answer.Text("status") == "completed" && answer.Text("reply") == "alpha result" &&
                        other.Text("status") == "completed" && other.Text("reply").Length == 5999 && (bool)other["truncated"] &&
                        slots == 0 && released == 2, "only final helper replies returned with surrogate-safe limit and released slots");
                    Checks.Assert(seen.Count == 4 && seen.All(b => b.Text("model") == "fixture" && b.Text("service_tier") == "priority" &&
                        (b.Value("reasoning") as Obj).Text("effort") == "high" && b.Items("tools").Single().Text("name") == "local" &&
                        b.Items("tools").Single().Items("tools").All(t => RepairJournal.ReadOnlyTool(t.Text("name")) &&
                            !DelegateSession.IsTool(t.Text("name")) && !DesktopSession.IsTool(t.Text("name")) &&
                            !t.Text("name").StartsWith("web_") && t.Text("name") != "ask_user") &&
                        b.Items("input").Count(i => i.Text("role") == "user") == 1 && !Json.Encode(b).Contains("input_image")),
                        "helpers inherit model, effort and speed with isolated text-only history and no interactive or recursive tools");
                    var results = seen.SelectMany(b => b.Items("input")).Where(i => i.Text("type") == "function_call_output").ToArray();
                    Checks.Assert(results.Length == 6 && results.Single(i => i.Text("call_id") == "read").Text("output").Contains("local-evidence") &&
                        results.Where(i => i.Text("call_id") != "read").All(i => i.Text("output").StartsWith("도구 오류")) &&
                        !File.Exists(Path.Combine(dir, "unexpected.txt")) && !notices.Any(n => n.Contains("private progress")),
                        "read succeeds in same folder while forged writes, delegation, screen, web and question calls fail");
                    string loop = await Start(session, "loop", ct);
                    var capped = await Wait(session, loop);
                    Checks.Assert(capped.Text("status") == "failed" && capped.Text("reply").Contains("32") && rounds == 32 && slots == 0,
                        "helper stops before a 33rd response and releases the slot");
                    string stop = await Start(session, "block", ct);
                    await Ready(blocked.Task);
                    var stopped = Json.Parse(await session.Run("delegate_stop", new Obj { { "agent_id", stop } }, ct));
                    Checks.Assert(stopped.Text("status") == "stopped" && released == 4 && slots == 0,
                        "stopping one helper cancels its in-flight request and releases exactly once");
                    await Reject<InvalidOperationException>(Start(session, "fifth", ct), "four helpers total per parent request");
                } finally { resume.TrySetResult(true); }
                await session.Close();
                await Reject<ObjectDisposedException>(Start(session, "closed", ct), "closed request cannot accept new helpers");
                foreach (bool stopParent in new[] { true, false }) {
                    blocked = Signal();
                    session = create();
                    using (var parent = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
                        string id = await Start(session, "block", parent.Token);
                        await Ready(blocked.Task);
                        if (stopParent) {
                            parent.Cancel();
                            Checks.Assert((await Wait(session, id)).Text("status") == "stopped", "parent cancellation reaches running helper");
                        }
                        await session.Close();
                    }
                }
                Checks.Assert(slots == 0 && released == 6, "close drains uncollected helper and balances shared slots");
                rounds = 0;
                session = create();
                string finishing = await Start(session, "finish-at-limit", ct);
                var final = await Wait(session, finishing);
                await session.Close();
                Checks.Assert(final.Text("status") == "completed" && final.Text("reply") == "done" &&
                    rounds == 32 && slots == 0 && released == 7, "helper can complete on its 32nd response after 31 distinct reads");
            }
            await Parent(dir);
            await ParentFailure(dir);
        }

        private static async Task ParentFailure(string dir)
        {
            var endpoint = new Endpoint();
            var entered = Signal();
            int released = 0, cancelled = 0;
            endpoint.Respond = async (body, cancel) => {
                var input = body.Items("input").ToList();
                if (input.First().Text("content").EndsWith("orphan")) {
                    entered.TrySetResult(true);
                    try { await Task.Delay(Timeout.Infinite, cancel); }
                    finally { Interlocked.Increment(ref cancelled); }
                }
                if (input.Count == 1) return Reply(Call("start", "delegate_start", new { task = "orphan" }));
                await Ready(entered.Task);
                throw new IOException("simulated parent transport failure");
            };
            using (var service = new Service(endpoint))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                var parent = new Agent(service, new Workspace(dir, null, review => false, delegate { }), delegate { }) {
                    AllowDelegation = true, AcquireHelper = () => true, ReleaseHelper = () => released++
                };
                await Reject<IOException>(parent.Ask("fail", "fixture", Access, limit.Token, readOnly: true),
                    "parent transport failure propagates after helper cleanup");
                Checks.Assert(cancelled == 1 && released == 1 && !limit.IsCancellationRequested,
                    "failed parent drains an in-flight helper without waiting for the request timeout");
            }
        }

        private static async Task Parent(string dir)
        {
            var endpoint = new Endpoint();
            var history = ChatRecord.New("fixture", dir, "parent");
            var area = new Workspace(dir, null, review => false, delegate { });
            int acquired = 0, released = 0, round = 0;
            string helperId = null;
            var childRequests = new ConcurrentQueue<Obj>();
            endpoint.Respond = (body, token) => {
                var input = body.Items("input").ToList();
                if (input.First().Text("content").EndsWith("child-only")) {
                    childRequests.Enqueue(body);
                    return Task.FromResult(input.Count == 1
                        ? Reply(Call("helper-read", "read", new { path = "probe.txt", offset = 0 }))
                        : Reply(Say("helper answer")));
                }
                int offered = body.Items("tools").SelectMany(t => t.Items("tools")).Count(t => DelegateSession.IsTool(t.Text("name")));
                string last = input.Last().Text("output");
                switch (++round) {
                    case 1:
                        Checks.Assert(offered == 0, "delegation defaults off even when capacity callbacks exist");
                        return Task.FromResult(Reply(Call("off", "delegate_start", new { task = "child-only" })));
                    case 2:
                        Checks.Assert(last.StartsWith("도구 오류") && acquired == 0, "forged disabled delegation rejected without starting a job");
                        return Task.FromResult(Reply(Say("parent-history")));
                    case 3:
                        Checks.Assert(offered == 3 && Json.Encode(input).Contains("input_image"), "opt-in parent offers all three helper tools");
                        return Task.FromResult(Reply(Call("start", "delegate_start", new { task = "child-only" })));
                    case 4:
                        helperId = Json.Parse(last).Require("agent_id");
                        return Task.FromResult(Reply(Call("wait", "delegate_wait", new { agent_id = helperId, wait_ms = 7000 })));
                    case 5:
                        Checks.Assert(Json.Parse(last).Text("reply") == "helper answer" && !Json.Encode(input).Contains("local-evidence"),
                            "parent receives final helper answer without private tool transcript");
                        return Task.FromResult(Reply(Say("done")));
                    case 6:
                        return Task.FromResult(Reply(Call("stale", "delegate_wait", new { agent_id = helperId, wait_ms = 0 })));
                    case 7:
                        Checks.Assert(last.StartsWith("도구 오류"), "same parent cannot reuse a helper ID across asks");
                        return Task.FromResult(Reply(Say("closed")));
                    default: throw new InvalidOperationException("Unexpected parent request");
                }
            };
            using (var service = new Service(endpoint))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            using (var image = new System.Drawing.Bitmap(8, 8)) {
                var parent = new Agent(service, area, delegate { }, history) {
                    AcquireHelper = () => { acquired++; return true; }, ReleaseHelper = () => released++
                };
                await parent.Ask("parent-only", "fixture", Access, limit.Token, fullAccess: true);
                parent.AllowDelegation = true;
                await parent.Ask("parent-task", "fixture", Access, limit.Token, readOnly: true,
                    images: new[] { ChatImage.FromClipboardImage(image) });
                await parent.Ask("parent-next", "fixture", Access, limit.Token, readOnly: true);
            }
            Checks.Assert(round == 7 && acquired == 1 && released == 1 && childRequests.Count == 2 &&
                childRequests.All(b => !Json.Encode(b).Contains("parent-") && !Json.Encode(b).Contains("input_image")) &&
                !Json.Encode(history).Contains("helper-read"), "isolated child does not inherit parent history or image and leaves one balanced lease");
        }
    }
}
