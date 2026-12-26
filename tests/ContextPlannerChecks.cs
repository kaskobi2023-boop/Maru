using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ContextPlannerChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;
        private static Obj User(string value)
        {
            return new Obj { { "role", "user" }, { "content", value } };
        }
        private static Obj Call(string name, string id, object args)
        {
            return new Obj { { "type", "function_call" }, { "namespace", "local" }, { "name", name },
                { "call_id", id }, { "arguments", Json.Encode(args) } };
        }
        private static Obj Answer(string value)
        {
            return Json.Parse(Json.Encode(new { type = "message", role = "assistant",
                content = new[] { new { type = "output_text", text = value } } }));
        }
        private static readonly string Large = new string('가', 24000);

        private sealed class LookupServer : HttpMessageHandler
        {
            internal int Requests;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Obj body = Json.Parse(await request.Content.ReadAsStringAsync());
                object item;
                if (++Requests == 1) {
                    Obj lookup = body.Items("tools").Single().Items("tools").Single(t => t.Text("name") == "history_read");
                    var fields = (Obj)((Obj)lookup["parameters"])["properties"];
                    Checks.Assert(fields.Count == 3 && fields.Values.Cast<Obj>().All(v => v.Text("type") == "integer") &&
                        body.Text("instructions").Contains(PlannedInput.Notice) &&
                        body.Items("input").Any(t => t.Text("output").Contains("history_read(turn=1, item=3, offset=0)")) &&
                        !Json.Encode(body["input"]).Contains("원본 증거-747"), "compacted read-only request gives a scoped pointer and tool schema");
                    item = Call("history_read", "lookup", new { turn = 1, item = 3, offset = 11992 });
                } else {
                    var output = body.Items("input").Last();
                    var data = Json.Parse(output.Text("output"));
                    Checks.Assert(output.Text("call_id") == "lookup" && data.Text("text").Contains("원본 증거-747") &&
                        data.Number("next") > 11992 && data.Number("turn") == 1 && data.Number("item") == 3,
                        "model recovers an omitted middle section through a real history_read round trip");
                    item = Answer("이전 증거를 확인했습니다.");
                }
                var response = new { status = "completed", output = new[] { item } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    "data: " + Json.Encode(new { type = "response.completed", response }) + "\n\n") };
            }
        }

        internal static async Task Run(string root)
        {
            var planner = new ContextPlanner();
            var record = ChatRecord.New("test", root, "test");
            var turn = new List<object> { User("A 프로그램만 확인"), Call("read", "file", new { path = "test.txt", offset = 0 }),
                RepairJournal.Result("file", Large.Insert(12000, "원본 증거-747")), User("바꾸지 마"), Answer("수정한 파일 없음") };
            record.Turns.Add(turn);
            string digest = Json.Encode(turn);
            int small = ContextPlanner.Budget(8192, 0);
            Checks.Assert(small < 24000 && small > ContextPlanner.Budget(8192, 1) && ContextPlanner.Budget(0, 0) == 300000 &&
                ContextPlanner.Budget(Int32.MaxValue, 0) == 300000, "metadata only lowers the local limit, with room for attached images");
            var area = new Workspace(root, null, r => { throw new Exception("no changes allowed"); }, s => {});
            var server = new LookupServer();
            using (var api = new Service(server)) {
                var agent = new Agent(api, area, (k,v) => {}, record) { ModelContextTokens = 8192 };
                await agent.Ask("그때 발견한 값은?", "mock", ct => Task.FromResult("fake"), None, readOnly:true);
            }
            Checks.Assert(server.Requests == 2 && Json.Encode(turn) == digest && RepairJournal.Read(record) == "[]",
                "lookup does not overwrite source records or add repair actions");
            var escaped = ChatRecord.New("test", root, "escapes");
            string text = new string('"', 699) + "🙂" + Large + "🙂" + new string('\\', 699);
            escaped.Turns.Add(new List<object> { User("읽기 전용"), Call("read", "q", new { path = "sample", offset = 0 }),
                RepairJournal.Result("q", text) });
            var request = planner.Build(escaped, 6000, null, None);
            string excerpt = request.Items.OfType<Obj>().Last().Text("output");
            Checks.Assert(Json.Encode(request.Items).Length == request.Characters && request.Characters <= 6000 &&
                request.ReducedResults == 1 && !excerpt.Any(Char.IsSurrogate) && text.Length > excerpt.Length,
                "exact JSON cost includes escape sequences and clipping never bisects surrogate pairs");
            var changing = ChatRecord.New("test", root, "작업");
            changing.Repairs = new List<RepairStep> { new RepairStep { Id = "write", Tool = "create", State = "unknown" } };
            var current = User("이어서 점검");
            changing.Turns.Add(new List<object> { User("시작"), Call("create", "write", new { path = "target", content = Large }),
                RepairJournal.Result("write", "미확인"), User("재실행 금지"), Answer("확인이 필요합니다.") });
            changing.Turns.Add(new List<object> { current, Call("desktop_capture", "frame", new {}), RepairJournal.Result("frame", "frame note"),
                Call("read", "last", new {}), RepairJournal.Result("last", "fresh") });
            var folded = planner.Build(changing, 4000, "frame", None);
            var items = folded.Items.Cast<Obj>().ToList();
            Checks.Assert(items.Select(o => o.Text("call_id")).Where(id => id != "").SequenceEqual(new[]{"frame","frame","last","last"}) &&
                items.Where(o => o.Text("role")=="user").Select(o=>o.Text("content")).SequenceEqual(new[]{"시작","재실행 금지","이어서 점검"}) &&
                items.Any(o => o.Text("content").Contains("unknown")) && Json.Encode(folded.Items).Length == folded.Characters,
                "only whole old batches are folded and outstanding repair state remains visible");
            ChatImage image;
            using (var bitmap = new Bitmap(12,12)) image = ChatImage.FromClipboardImage(bitmap);
            var target = new DesktopSession.Target {
                Capture = () => new DesktopSession.Snapshot { Image = image, Token = "active-test-token" }
            };
            var desktop = DesktopSession.WithTarget(s => target, null);
            desktop.Begin();
            try {
                await desktop.Run("desktop_capture", new Obj { { "reason", "시험 창" } }, "frame", true, None);
                using (var wire = new ImageRequestContent(new Obj { { "input", folded.Items } }, current,
                    current.Text("content"), new[] { image }, desktop)) {
                    string payload = await wire.ReadAsStringAsync();
                    Checks.Assert(payload.Contains("active-test-token") && payload.Split(new[]{"base64,"}, StringSplitOptions.None).Length == 3 &&
                        !Json.Encode(changing).Contains("active-test-token"), "current attachment and transient capture still bind after folding");
                }
            } finally { desktop.End(); }
            var tooMuch = ChatRecord.New("test",root,"large");
            tooMuch.Turns.Add(new List<object> { User(Large) });
            int attempts = 0;
            bool stopped = false;
            using (var api = new Service(new LookupServer())) {
                var agent = new Agent(api,area,(k,v)=>{},tooMuch) { ModelContextTokens = 8192 };
                try { await agent.Ask("계속해","mock",ct=>{ attempts++; return Task.FromResult("fake"); },None,fullAccess:true); }
                catch (InvalidDataException e) { stopped = e.Message.Contains("사용자 지시"); }
            }
            Checks.Assert(stopped && attempts == 0 && Json.Encode(tooMuch.Turns).Contains(Large),
                "over-budget instructions stop before authentication, model submission or action without discarding user text");
        }
    }
}
