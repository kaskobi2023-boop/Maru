using System;
using System.Collections.Generic;
using System.Drawing;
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
    internal static class DesktopWireChecks
    {
        private sealed class Provider : HttpMessageHandler
        {
            internal readonly Queue<Func<Obj,object>> Rounds = new Queue<Func<Obj,object>>();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken cancel)
            {
                byte[] raw = await r.Content.ReadAsByteArrayAsync();
                if (r.Content.Headers.ContentLength != raw.Length) throw new Exception("Unexpected wire content length.");
                var item = Rounds.Dequeue()(Json.Parse(Encoding.UTF8.GetString(raw)));
                var complete = new { type = "response.completed", response = new { status = "completed", output = item as object[] ?? new[] { item } } };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " + Json.Encode(complete) + "\n\n", Encoding.UTF8, "text/event-stream") };
            }
        }
        private static object Call(string id, string name, object args)
        { return new { type = "function_call", name, @namespace = "local", call_id = id, arguments = Json.Encode(args) }; }
        private static object Capture(string id) { return Call(id, "desktop_capture", new { reason = "선택한 창 확인" }); }
        private static object Done()
        { return new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "화면 확인 완료" } } }; }
        private static string[] Tools(Obj b)
        { return b.Items("tools").First().Items("tools").Select(v => v.Text("name")).ToArray(); }
        private static Obj Frame(Obj b, ChatImage image, string call)
        {
            var result = b.Items("input").Single(i => i.Text("type") == "function_call_output" && i.Text("call_id") == call);
            var parts = result.Items("output").ToArray();
            var info = Json.Parse(parts[0].Text("text"));
            Checks.Assert(parts.Length == 2 && parts[1].Text("type") == "input_image" && parts[1].Text("detail") == "high" &&
                parts[1].Text("image_url") == "data:" + image.MimeType + ";base64," + Convert.ToBase64String(image.Bytes) &&
                info.Number("width") == image.Width && info.Number("height") == image.Height,
                "model sees the selected window pixels as the correlated capture result for " + call);
            return info;
        }
        internal static async Task Run(string root)
        {
            const string secret = "typed-wire-only-0189", why = "private-input-reason", title = "local-window-name-974";
            const string token1 = "frame-test-1", token2 = "frame-test-2";
            const string privateDebug = "synthetic-debug-not-for-storage", opaque = "opaque-continuation-fixture";
            var labels = new List<string>();
            var record = ChatRecord.New("desktop-test", root, "창에서 확인");
            var history = new History(Path.Combine(root, "desktop-wire-profile"), "desktop-test");
            ChatRecord interrupted = null;
            RepairBatch inFlight = null;
            var work = new Workspace(root, null, r => false, v => { });
            int captures = 0, picks = 0, inputCount = 0, approvals = 0;
            ChatImage screenshot, attachment;
            using (var b = new Bitmap(12, 16)) {
                using (var g = Graphics.FromImage(b)) g.Clear(Color.RoyalBlue);
                screenshot = ChatImage.FromClipboardImage(b);
                using (var g = Graphics.FromImage(b)) g.Clear(Color.Tomato);
                attachment = ChatImage.FromClipboardImage(b);
            }
            var target = new DesktopSession.Target {
                Title = title, Capture = () => new DesktopSession.Snapshot {
                    Image = screenshot, Token = "frame-test-" + (++captures) },
                Click = (f,x,y) => { if (f != token2 || x != 3 || y != 11) throw new Exception("click mismatch"); inputCount++; },
                Type = (f,v) => {
                    if (f != token1 || v != secret) throw new Exception("edit mismatch");
                    inputCount++;
                    // Exact persisted state while an input is in flight, before the resulting tool output.
                    interrupted = history.Read(record.Id);
                    string w = Directory.EnumerateFiles(Path.Combine(root,"desktop-wire-profile"), "*.work", SearchOption.AllDirectories).Single();
                    inFlight = Profile.ReadProtected<RepairBatch>(w);
                },
                Key = (f,k) => { throw new Exception("stale key reached actuator"); }
            };
            var desktop = DesktopSession.WithTarget(r => {picks++; return target;}, (t,d,r) => { approvals++; return t == title; });
            var provider = new Provider();
            provider.Rounds.Enqueue(b => {
                Checks.Assert(Tools(b).Contains("desktop_capture") && Tools(b).Contains("desktop_key"), "desktop tools advertised with an available window picker");
                return Capture("snap1");
            });
            provider.Rounds.Enqueue(b => {
                var info = Frame(b, screenshot, "snap1");
                Checks.Assert(b.Items("input").First().Items("content").Last().Text("image_url").EndsWith(Convert.ToBase64String(attachment.Bytes)),
                    "original user attachment and tool screenshot coexist without exchanging their pixels");
                return new object[] {
                    new { type = "reasoning", summary = new[] { new { type = "summary_text", text = "공개 상태" } },
                        encrypted_content = opaque, content = new[] { new { type = "reasoning_text", text = privateDebug } } },
                    new { type = "function_call", id = "fcfixture", call_id = "type1", @namespace = "local", name = "desktop_type",
                        arguments = Json.Encode(new { frame_id = info.Text("frame_id"), text = secret, reason = why }), diagnostic = privateDebug }
                };
            });
            provider.Rounds.Enqueue(b => {
                Checks.Assert(!Json.Encode(b).Contains(secret) && !Json.Encode(b).Contains(why) &&
                    !Json.Encode(b).Contains(Convert.ToBase64String(screenshot.Bytes)), "completed input scrubs its text and spent screen from the next request");
                return Call("stale", "desktop_key", new { frame_id = token1, key = "ENTER", reason = "입력 확인" });
            });
            provider.Rounds.Enqueue(b => {
                Checks.Assert(b.Items("input").Last().Text("output").Contains("최신"), "stale capture cannot be used for another input");
                return Capture("snap2");
            });
            provider.Rounds.Enqueue(b => {
                var info = Frame(b, screenshot, "snap2");
                return Call("click1", "desktop_click", new { frame_id = info.Text("frame_id"), x = 3, y = 11, reason = "화면 버튼 확인" });
            });
            provider.Rounds.Enqueue(b => Done());
            Func<CancellationToken,Task<string>> access = ct => Task.FromResult("test");
            using (var service = new Service(provider)) {
                var agent = new Agent(service, work, (k,v) => labels.Add(v), record, () => history.Save(record), null, history);
                await agent.Ask("창에서 확인", "v", access, CancellationToken.None, images: new[] { attachment }, desktop: desktop);
                Checks.Assert(captures == 2 && picks == 1 && approvals == 2 && inputCount == 2 && desktop.LatestImage == null,
                    "one selected window, one decision per input, capture released at turn end");
                var saved = history.Read(record.Id);
                Agent.Replay(saved, (k,v) => labels.Add(v));
                string audit = Json.Encode(saved) + String.Join("",labels);
                Checks.Assert(!new[] { title, secret, why, token1, token2, "base64,", privateDebug }.Any(audit.Contains) && audit.Contains(opaque),
                    "persisted turns, repair journal and activity replay omit window name, frames, typed text and transient arguments");
                string mid = Json.Encode(interrupted) + Json.Encode(inFlight);
                Checks.Assert(inFlight.Calls.Single().Step.State == "started" &&
                    !new[] { title, secret, why, token1, privateDebug, "base64," }.Any(mid.Contains),
                    "pre-commit transcript and write-ahead journal exclude raw desktop arguments and private response fields even mid-input");
                RepairJournal.Recover(interrupted, inFlight, work);
                var afterCrash = new Agent(service, work, (k,v) => { }, interrupted);
                var fresh = DesktopSession.WithTarget(r => target, (t,d,r) => true);
                provider.Rounds.Enqueue(b => Capture("after-crash-snap"));
                provider.Rounds.Enqueue(b => Call("after-crash-fresh-id", "desktop_key", new {
                    frame_id = Frame(b, screenshot, "after-crash-snap").Text("frame_id"), key = "ENTER", reason = "확인" }));
                provider.Rounds.Enqueue(b => {
                    Checks.Assert(b.Items("input").Last().Text("output").Contains("재실행 승인") && inputCount == 2,
                        "after restart an uncertain input is never silently repeated even with a new frame and call id in full access");
                    return Done();
                });
                await afterCrash.Ask("이어서 상태 확인", "v", access, CancellationToken.None, fullAccess: true, desktop: fresh);
                int refusals = 0;
                var denied = DesktopSession.WithTarget(r => { refusals++; return null; }, null);
                provider.Rounds.Enqueue(b => {
                    Checks.Assert(Tools(b).Contains("desktop_capture") && !Tools(b).Any(DesktopSession.IsInput),
                        "read-only desktop session exposes capture with no input tool");
                    return Capture("refuse");
                });
                provider.Rounds.Enqueue(b => Capture("again"));
                provider.Rounds.Enqueue(b => Call("forbidden", "desktop_type", new { frame_id = token1, text = secret, reason = why }));
                provider.Rounds.Enqueue(b => {
                    Checks.Assert(b.Items("input").Last().Text("output").Contains("읽기 전용") && refusals == 1, "denied window selection is not repeated and unsolicited read-only typing is rejected");
                    return Done();
                });
                await agent.Ask("확인만", "v", access, CancellationToken.None, readOnly: true, desktop: denied);
                provider.Rounds.Enqueue(b => {
                    Checks.Assert(!Tools(b).Any(DesktopSession.IsTool) && !Json.Encode(b).Contains("data:image/"),
                        "new turn without desktop support never inherits a window, pixels or desktop tools");
                    return Done();
                });
                await agent.Ask("이어서", "t", access, CancellationToken.None);
            }
        }
    }
}
