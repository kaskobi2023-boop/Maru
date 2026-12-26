using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ContextUiChecks
    {
        private sealed class Replies : HttpMessageHandler
        {
            internal int Requests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                string body, type;
                if (request.RequestUri.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)) {
                    body = Json.Encode(new { models = new[] { new { slug = "fixture", context_window = 128000, visibility = "list" } } });
                    type = "application/json";
                } else {
                    Requests++;
                    var item = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "완료" } } };
                    body = "data: " + Json.Encode(new { type = "response.completed",
                        response = new { status = "completed", output = new[] { item } } }) + "\n\n";
                    type = "text/event-stream";
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) });
            }
        }

        private static IEnumerable<Control> Children(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (var next in Children(child)) yield return next;
            }
        }
        private static void Wait(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(10); }
            if (!condition()) throw new TimeoutException("Context UI fixture did not complete");
        }

        internal static void Run(string root)
        {
            Checks.Assert(Model.From(Json.Parse(@"{""slug"":""fixture"",""context_window"":128000,""max_input_tokens"":94000}")).ContextTokens == 94000 &&
                Model.From(Json.Parse(@"{""slug"":""fixture"",""context_window_tokens"":""32000""}")).ContextTokens == 32000,
                "only explicit context or input sizes bound a model and the smaller known limit wins");
            Checks.Assert(Model.From(Json.Parse(@"{""slug"":""model-128k"",""max_output_tokens"":4000,""context_window"":-1,""context_length"":4294967296}")).ContextTokens == 0 &&
                Model.From(new Obj { { "slug", "tiny" }, { "max_input_tokens", 4.5 }, { "context_window", "2M" } }).ContextTokens == 0,
                "unknown context length stays unknown for malformed values and output-only hints");
            var rejection = Json.Parse(@"{""error"":{""code"":""context_length_exceeded"",""message"":""example""}}");
            var explicitMessage = Json.Parse(@"{""error"":{""message"":""This model's maximum context length is 128000 tokens. You requested 132000.""}}");
            Checks.Assert(ServiceError.From(400, rejection, "", false).ContextExceeded &&
                ServiceError.From(422, explicitMessage, "", false).ContextExceeded &&
                !ServiceError.From(413, new Obj(), "", false).ContextExceeded &&
                !ServiceError.From(400, new Obj { { "code", "invalid_image" } }, "", false).ContextExceeded,
                "explicit model input rejection is distinct from transport size and image errors");
            var streamed = ServiceError.From(0, rejection, "", false);
            Checks.Assert(!streamed.ContextExceeded && streamed.Message.Contains("대화 한도") &&
                !ServiceError.From(429, rejection, "", false).ContextExceeded && !ServiceError.From(400, rejection, "", true).ContextExceeded &&
                !ServiceError.From(503, rejection, "", false).ContextExceeded,
                "no smaller-input retry for streamed, quota, authentication or outage failures");

            var replies = new Replies();
            using (var profile = new Profile(Path.Combine(root, "input-fixture")))
            using (var service = new Service(replies)) {
                var account = new Account { ClientId = "offline-context", Access = "fixture", Scopes = "chatgpt.tokens.use.direct",
                    Folder = Directory.CreateDirectory(Path.Combine(root, "context-work")).FullName,
                    Expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 };
                profile.Data.Accounts.Add(account);
                profile.Data.Active = account.ClientId;
                using (var f = new Window(profile, service)) {
                    f.ShowInTaskbar = false;
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-4000,-4000);
                    f.Show();
                    var buttons = Children(f).OfType<Button>().ToList();
                    var submit = buttons.Single(b => b.AccessibleName == "보내기");
                    var indicator = buttons.Single(b => b.AccessibleName == "대화 입력 분량");
                    var plan = Children(f).OfType<Label>().Single(l => l.Text == "ChatGPT 플랜 사용 중");
                    var usage = buttons.Single(b => b.Text == "사용량 관리");
                    var draft = Children(f).OfType<PromptBox>().Single();
                    draft.Text = "점검해 줘";
                    Wait(() => submit.Visible && submit.Enabled);
                    Checks.Assert(!indicator.Visible && plan.Visible, "no fabricated usage before first request");
                    submit.PerformClick();
                    Wait(() => replies.Requests == 1 && submit.Visible);
                    const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                    var agent = (Agent)typeof(Window).GetField("agent", flags).GetValue(f);
                    Checks.Assert(agent.ModelContextTokens == 128000 && indicator.Visible && !plan.Visible &&
                        indicator.Text.Contains("입력") && indicator.Text.Contains("자") && !indicator.Text.Contains("%"),
                        "selected context bound reaches the agent and footer displays input characters");
                    f.Size = f.MinimumSize;
                    Application.DoEvents();
                    agent.ContextChanged(123456, 150000, 7, 12);
                    Checks.Assert(indicator.Text.Contains("축약") && indicator.AccessibleDescription.Contains("대화 7건") &&
                        indicator.AccessibleDescription.Contains("도구 결과 12건") && indicator.AccessibleDescription.Contains("이전 기록") &&
                        indicator.AccessibleDescription.Contains("토큰") && !indicator.Bounds.IntersectsWith(usage.Bounds) &&
                        indicator.Parent.ClientRectangle.Contains(indicator.Bounds),
                        "minimum-size context detail distinguishes tool and conversation reductions without hiding usage");
                    typeof(Window).GetMethod("SelectModel", flags).Invoke(f,
                        new object[] { Model.From(new Obj { { "slug", "second" } }) });
                    Checks.Assert(!indicator.Visible && plan.Visible, "model switch clears the previous request size");
                    draft.Text = "이어서";
                    submit.PerformClick();
                    Wait(() => replies.Requests == 2 && submit.Visible);
                    Checks.Assert(agent.ModelContextTokens == 0 && indicator.Visible,
                        "model switch sends the new bound even when the agent is reused");
                    f.SetProject(Directory.CreateDirectory(Path.Combine(root, "context-other")).FullName, false);
                    Checks.Assert(!indicator.Visible && plan.Visible && String.IsNullOrEmpty(indicator.AccessibleDescription),
                        "new thread clears all old context details");
                    f.Close();
                }
            }
        }
    }
}
