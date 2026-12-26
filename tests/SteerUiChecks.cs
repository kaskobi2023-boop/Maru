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

namespace Maru
{
    internal static class SteerUiChecks
    {
        private sealed class Replies : DelegatingHandler
        {
            internal int Round;
            internal volatile bool FirstInstruction, SecondInstruction;
            internal readonly TaskCompletionSource<bool> EndFirst =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> ReleaseSecond =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Replies() : base(new Provider { Interactive = true }) { }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            {
                if (!req.RequestUri.AbsolutePath.EndsWith("/responses",StringComparison.Ordinal))
                    return await base.SendAsync(req,ct).ConfigureAwait(false);
                string[] users = Json.Parse(await req.Content.ReadAsStringAsync().ConfigureAwait(false)).Items("input")
                    .Where(i=>i.Text("role")=="user").Select(i=>i.Text("content")).ToArray();
                int n = Interlocked.Increment(ref Round);
                object item;
                if (n == 1) {
                    try { await Task.Delay(Timeout.Infinite,ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    await EndFirst.Task.ConfigureAwait(false); ct.ThrowIfCancellationRequested();
                    throw new Exception("A steered stream must be canceled");
                } else if (n == 2) {
                    FirstInstruction = users.SequenceEqual(new[]{"원래 요청", "이어서 점검"});
                    await ReleaseSecond.Task.ConfigureAwait(false);
                    item = new { type="function_call", name="create", @namespace="local", call_id="decline-then-steer",
                        arguments=Json.Encode(new {path="금지.txt", content="not written", reason="승인 시험"}) };
                } else {
                    SecondInstruction = users.SequenceEqual(new[]{"원래 요청", "이어서 점검", "파일은 그대로 둬"});
                    item = new { type="message", role="assistant", content=new[]{new{type="output_text",text="변경하지 않았습니다."}} };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                    Json.Encode(new{type="response.completed",response=new{status="completed",output=new[]{item}}})+"\n\n",
                    Encoding.UTF8,"text/event-stream") };
            }
        }
        private static IEnumerable<Control> Inside(Control c)
        {
            foreach (Control child in c.Controls) { yield return child; foreach (var more in Inside(child)) yield return more; }
        }
        private static void Await(Func<bool> condition)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(12); }
            if (!condition()) throw new TimeoutException("Steering UI state did not arrive");
        }
        private static KeyEventArgs Key(TextBox input, Keys keys)
        {
            var e = new KeyEventArgs(keys);
            typeof(Control).GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(input,new object[]{e}); return e;
        }
        internal static void Run(string root)
        {
            var fake = new Replies();
            string work = Directory.CreateDirectory(Path.Combine(root,"steering-work")).FullName;
            using (var profile = new Profile(Path.Combine(root,"steering-ui-profile")))
            using (var service = new Service(fake)) {
                var account = new Account { ClientId="oaiapp_steer_ui", Access="mock-rotated", Folder=work,
                    Scopes="chatgpt.tokens.use.direct", Expires=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600 };
                profile.Data.Active = account.ClientId; profile.Data.Accounts.Add(account);
                using (var f = new Window(profile,service))
                using (var popup = new System.Windows.Forms.Timer { Interval=50 }) {
                    f.ShowInTaskbar=false; f.StartPosition=FormStartPosition.Manual; f.Location=new Point(-4000,-4000); f.Show();
                    var buttons=Inside(f).OfType<Button>().ToList();
                    var submit=buttons.Single(b=>b.AccessibleName=="보내기");
                    var steer=buttons.Single(b=>b.AccessibleName=="추가 지시 보내기");
                    var stop=buttons.Single(b=>b.AccessibleName=="중지");
                    var prompt=Inside(f).OfType<PromptBox>().Single();
                    var view=Inside(f).OfType<ConversationView>().Single();
                    prompt.Text="원래 요청"; Await(()=>submit.Enabled && submit.Visible);
                    Checks.Assert(!steer.Visible && !stop.Visible,"idle composer only submits a new request");
                    submit.PerformClick(); Await(()=>fake.Round==1 && stop.Visible && steer.Visible);
                    f.Size=f.MinimumSize; Application.DoEvents(); prompt.Text="이어서 점검";
                    Checks.Assert(steer.Enabled && stop.Enabled && !stop.Bounds.IntersectsWith(steer.Bounds) &&
                        steer.Parent.ClientRectangle.Contains(steer.Bounds) && !submit.Visible,"small busy composer has independent steer and stop controls");
                    Checks.Assert(!Key(prompt,Keys.Enter|Keys.Shift).SuppressKeyPress && fake.Round==1,"Shift+Enter keeps a steering draft unsent");
                    Checks.Assert(Key(prompt,Keys.Enter).SuppressKeyPress,"Enter sends a steering message during a response");
                    Checks.Assert(view.Transcript.Contains("추가 지시 대기 중") && prompt.TextLength==0 && stop.Visible,
                        "accepted steering is visible while the previous request yields");
                    f.Refresh(); Application.DoEvents();
                    using (var bmp=new Bitmap(f.Width,f.Height)) {
                        f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                        bmp.Save(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"steering-active.png"),
                            System.Drawing.Imaging.ImageFormat.Png);
                    }
                    fake.EndFirst.SetResult(true);
                    Await(()=>fake.Round==2 && fake.FirstInstruction && prompt.TextLength==0);
                    Checks.Assert(view.Transcript.Contains("추가 지시") && view.Transcript.Contains("이어서 점검"),"applied steering has its own user message");
                    bool opened=false, edited=false;
                    popup.Tick+=delegate {
                        var editor=Application.OpenForms.OfType<SteeringEditor>().FirstOrDefault();
                        if (editor != null && !edited) {
                            edited=true;
                            Inside(editor).OfType<PromptBox>().Single().Text="파일은 그대로 둬";
                            Inside(editor).OfType<Button>().Single(b=>b.Text=="건너뛰고 보내기").PerformClick();
                            return;
                        }
                        var approval=Application.OpenForms.OfType<ApprovalDialog>().FirstOrDefault();
                        if (approval != null && !opened) {
                            opened=true;
                            approval.BeginInvoke(new Action(()=>Inside(approval).OfType<Button>().Single(b=>b.AccessibleName=="동작 대신 추가 지시").PerformClick()));
                        }
                    };
                    popup.Start(); fake.ReleaseSecond.SetResult(true);
                    try { Await(()=>fake.Round>=3 && submit.Visible && !stop.Visible); }
                    catch (TimeoutException) { throw new TimeoutException("UI did not finish. Calls="+fake.Round+" approval="+opened+" editor="+edited+" transcript="+view.Transcript); }
                    popup.Stop();
                    Checks.Assert(opened && edited && fake.SecondInstruction && !File.Exists(Path.Combine(work,"금지.txt")),
                        "steering from a real approval dialog declines the unexecuted change and reaches the same request");
                    Checks.Assert(!steer.Visible && view.Transcript.Contains("변경하지 않았습니다.") &&
                        view.Transcript.IndexOf("파일은 그대로 둬",StringComparison.Ordinal)>view.Transcript.IndexOf("이어서 점검",StringComparison.Ordinal),
                        "completed transcript orders steering messages and restores normal send");
                    view.Clear(); view.Add("user","처음 요청"); view.Add("delta","아직 끝나지 않은 문장");
                    view.Add("steering_interrupted","추가 지시로 중단했습니다."); view.Add("steering","다시 확인해 줘");
                    Checks.Assert(Inside(view).OfType<MessageText>().Any(t=>t.Text.StartsWith("중단된 응답")) &&
                        !Inside(view).Any(c=>c.AccessibleName=="답변 복사"),"partial answer is marked interrupted without a final-answer copy action");
                    f.Close();
                }
            }
        }
    }
}
