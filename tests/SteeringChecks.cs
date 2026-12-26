using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    internal static class SteeringChecks
    {
        private sealed class Endpoint : HttpMessageHandler
        {
            internal readonly Queue<Func<Obj,HttpResponseMessage>> Steps = new Queue<Func<Obj,HttpResponseMessage>>();
            internal int Count;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var body = Json.Parse(await request.Content.ReadAsStringAsync());
                Count++;
                if (Steps.Count == 0) throw new InvalidOperationException("Unexpected steering test request " + Count);
                return Steps.Dequeue()(body);
            }
        }
        private static readonly Func<CancellationToken,Task<string>> Access = ct => Task.FromResult("local-fixture");
        private static object Say(string text)
        { return new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text } } }; }
        private static object Call(string id, string name, object args)
        { return new { type = "function_call", name, @namespace = "local", call_id = id, arguments = Json.Encode(args) }; }
        private static object Create(string id, string path)
        { return Call(id, "create", new { path, content = "fixture", reason = "검사용 임시 파일" }); }
        private static string Event(object data) { return "data: " + Json.Encode(data) + "\n\n"; }
        private static string End(params object[] items)
        { return Event(new { type = "response.completed", response = new { status = "completed", output = items } }); }
        private static HttpResponseMessage Reply(params object[] items)
        { return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(End(items), Encoding.UTF8, "text/event-stream") }; }
        private static Workspace Area(string path)
        { return new Workspace(path, Path.Combine(path,"backups"), r => true, v => {}); }
        private static string[] Users(Obj request)
        { return request.Items("input").Where(i=>i.Text("role")=="user").Select(i=>i.Text("content")).ToArray(); }
        private static void Queue(TurnSteering inbox, string text)
        {
            string error;
            if (!inbox.TryQueue(text,out error)) throw new Exception("Steer was unexpectedly rejected: "+error);
        }
        private static async Task Signal(Task signal, Task ask)
        {
            if (await Task.WhenAny(signal,ask,Task.Delay(10000)) != signal) {
                if (ask.IsCompleted) await ask;
                throw new TimeoutException("Agent did not reach the steering fixture checkpoint");
            }
            await signal;
        }
        private static async Task Streaming(string root)
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,"steering-stream")).FullName;
            const string initial="처음 요청", redirect="파일은 만들지 말고 설명해 줘", draft="old-stream-fragment";
            var inbox=new TurnSteering();
            var seen=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseOld=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var record=ChatRecord.New("stream",dir,initial);
            var provider=new Endpoint();
            provider.Steps.Enqueue(b=>new HttpResponseMessage(HttpStatusCode.OK) { Content=new StreamContent(new PausedStream(
                Event(new {type="response.output_text.delta", output_index=0, delta=draft}),
                End(Create("stale-http-call","old.txt")), releaseOld.Task)) });
            provider.Steps.Enqueue(b=>{
                Checks.Assert(Users(b).SequenceEqual(new[]{initial,redirect}) && !Json.Encode(b).Contains("stale-http-call") &&
                    !Json.Encode(b).Contains(draft), "an interrupted partial response is replaced with a separate user instruction");
                return Reply(Say("파일을 만들지 않았습니다."));
            });
            var applied=new List<string>();
            using(var service=new Service(provider))
            using(var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(18))) {
                var agent=new Agent(service,Area(dir),(kind,value)=>{
                    if (kind=="delta" && value.Contains(draft)) seen.TrySetResult(true);
                    if (kind=="steering") applied.Add(value);
                },record);
                var ask=agent.Ask(initial,"fake",Access,cancel.Token,fullAccess:true,steering:inbox);
                try {
                    await Signal(seen.Task,ask);
                    Queue(inbox,redirect);
                    if (await Task.WhenAny(ask,Task.Delay(8000))!=ask)
                        throw new TimeoutException("Steering waited for the stale response stream to finish");
                    await ask;
                    Checks.Assert(provider.Count==2 && !releaseOld.Task.IsCompleted && !File.Exists(Path.Combine(dir,"old.txt")) &&
                        applied.SequenceEqual(new[]{redirect}), "steering preempts an unfinished stream without waiting for old output or executing it");
                } finally { releaseOld.TrySetResult(true); cancel.Cancel(); }
            }
            string late;
            Checks.Assert(!inbox.IsOpen && !inbox.TryQueue("too late",out late) && inbox.PendingCount==0 &&
                !Json.Encode(record).Contains(draft), "completed steering mailbox closes cleanly and partial response is not persisted");
        }

        private static async Task DuringCommand(string root)
        {
            const string original="두 동작을 수행해 줘", first="두 번째 작업은 취소해", second="새 메모만 작성해";
            string dir=Directory.CreateDirectory(Path.Combine(root,"steering-command")).FullName;
            string started=Path.Combine(dir,"started.flag"), release=Path.Combine(dir,"release.flag"), receipt=Path.Combine(dir,"receipt.txt");
            string cmd="$ErrorActionPreference='Stop'; Set-Content -LiteralPath 'started.flag' -Value 'started'; " +
                "$limit=[DateTime]::UtcNow.AddSeconds(16); while (!(Test-Path -LiteralPath 'release.flag')) { " +
                "if ([DateTime]::UtcNow -gt $limit) {throw 'Timed out waiting for test release'}; Start-Sleep -Milliseconds 30 }; " +
                "Add-Content -LiteralPath 'receipt.txt' -Value 'ran'; Write-Output 'finished-already-started'";
            var provider=new Endpoint();
            provider.Steps.Enqueue(b=>Reply(Call("running","powershell",new { command=cmd,reason="검사용 명령 실행" }),
                Create("obsolete","must-not-exist.txt")));
            provider.Steps.Enqueue(b=>{
                var input=b.Items("input").ToList();
                var result=input.Where(i=>i.Text("type")=="function_call_output").ToList();
                Checks.Assert(result.Count==2 && result[0].Text("call_id")=="running" &&
                    result[0].Text("output").Contains("finished-already-started") && result[1].Text("call_id")=="obsolete" &&
                    result[1].Text("output").Contains("추가 지시"),
                    "real command output and skipped stale action each have one correlated tool result");
                Checks.Assert(input.IndexOf(result[1])<input.FindIndex(i=>i.Text("content")==first) &&
                    Users(b).SequenceEqual(new[]{original,first,second}), "both queued messages reach the model in order after all pending tool outputs");
                return Reply(Create("new-plan","new-plan.txt"));
            });
            provider.Steps.Enqueue(b=>Reply(Say("변경된 작업 완료")));
            provider.Steps.Enqueue(b=>{
                Checks.Assert(Users(b).SequenceEqual(new[]{original,first,second,"다음 요청"}) &&
                    b.Items("input").Count(i=>i.Text("type")=="function_call_output" && i.Text("call_id")=="obsolete")==1,
                    "reopened conversation preserves steering chronology and does not duplicate skipped results");
                return Reply(Say("다음 답변"));
            });
            var inbox=new TurnSteering();
            var storage=new History(Path.Combine(root,"steering-profile"),"steering");
            var record=ChatRecord.New("steering",dir,original);
            var applied=new List<string>();
            using(var service=new Service(provider))
            using(var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(28))) {
                var agent=new Agent(service,Area(dir),(k,v)=>{if(k=="steering")applied.Add(v);},record,()=>storage.Save(record),null,storage);
                var ask=agent.Ask(original,"fixture",Access,cancel.Token,fullAccess:true,steering:inbox);
                try {
                    var elapsed=Stopwatch.StartNew();
                    while(!File.Exists(started) && !ask.IsCompleted && elapsed.ElapsedMilliseconds<14000) await Task.Delay(20);
                    if(!File.Exists(started)){if(ask.IsCompleted)await ask; throw new TimeoutException("PowerShell fixture never started");}
                    Queue(inbox,first); Queue(inbox,second);
                    Checks.Assert(inbox.PendingCount==2 && !File.Exists(receipt), "steering can queue during a real operation without killing it");
                } finally {File.WriteAllText(release,"go");}
                await ask;
                Checks.Assert(File.ReadAllLines(receipt).SequenceEqual(new[]{"ran"}) && !File.Exists(Path.Combine(dir,"must-not-exist.txt")) &&
                    File.Exists(Path.Combine(dir,"new-plan.txt")) && applied.SequenceEqual(new[]{first,second}),
                    "in-flight command finishes exactly once, stale write is skipped even in full access, and redirected write succeeds");
                var saved=storage.Read(record.Id);
                var replayed=new List<string>();
                Agent.Replay(saved,(k,v)=>{if(k=="user" || k=="steering")replayed.Add(v);});
                Checks.Assert(replayed.SequenceEqual(new[]{original,first,second}) &&
                    !Directory.EnumerateFiles(Path.Combine(root,"steering-profile"),"*.work",SearchOption.AllDirectories).Any(),
                    "accepted steering survives encrypted save and replay without a stranded repair batch");
                var reopened=new Agent(service,Area(dir),(k,v)=>{},saved,()=>storage.Save(saved),null,storage);
                await reopened.Ask("다음 요청","fixture",Access,cancel.Token);
            }
        }

        private static async Task AtHeaders(string root)
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,"steering-headers")).FullName;
            var inbox=new TurnSteering();
            var endpoint=new Endpoint();
            var raw=new MemoryStream(Encoding.UTF8.GetBytes(End(Create("never","no.txt"))));
            endpoint.Steps.Enqueue(b=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(raw)});
            endpoint.Steps.Enqueue(b=>{
                Checks.Assert(Users(b).SequenceEqual(new[]{"before","after headers"}), "steering during response headers survives a closed HTTP body");
                return Reply(Say("updated"));
            });
            using(var service=new Service(endpoint))
            using(var limit=new CancellationTokenSource(TimeSpan.FromSeconds(12))) {
                bool steered=false;
                service.ResponseStatus+=(route,status)=>{
                    if(steered)return;
                    steered=true;
                    Queue(inbox,"after headers");
                    raw.Dispose();
                };
                await new Agent(service,Area(dir),(k,v)=>{}).Ask("before","fake",Access,limit.Token,steering:inbox);
                Checks.Assert(steered && endpoint.Count==2 && !File.Exists(Path.Combine(dir,"no.txt")),
                    "a response stream closed before first read after steering cannot dispatch old calls");
            }
        }

        private static async Task DuringApproval(string root)
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,"steering-approval")).FullName;
            const string updated="승인 직전에 마음이 바뀌었어. 이 파일은 만들지 마.";
            var inbox=new TurnSteering();
            int reviews=0;
            var workspace=new Workspace(dir,Path.Combine(dir,"backups"), r=>{
                reviews++;
                Queue(inbox,updated);
                // The stale approval must not authorize a write after the new direction was accepted.
                return true;
            },v=>{});
            var endpoint=new Endpoint();
            endpoint.Steps.Enqueue(b=>Reply(Create("race-write","not-created.txt")));
            endpoint.Steps.Enqueue(b=>{
                var result=b.Items("input").Single(i=>i.Text("type")=="function_call_output");
                Checks.Assert(result.Text("call_id")=="race-write" && result.Text("output").Contains("추가 지시") &&
                    b.Items("input").Last().Text("content")==updated && !File.Exists(Path.Combine(dir,"not-created.txt")),
                    "steer accepted inside a positive file approval suppresses the side effect and supplies its paired skipped output before the new instruction");
                return Reply(Say("파일을 만들지 않았습니다."));
            });
            using(var service=new Service(endpoint)) {
                await new Agent(service,workspace,(k,v)=>{}).Ask("이 파일을 만들어 줘","fixture",Access,CancellationToken.None,steering:inbox);
            }
            Checks.Assert(reviews==1 && endpoint.Count==2 && !File.Exists(Path.Combine(dir,"not-created.txt")),
                "the superseded positive approval is neither committed nor repeated");
        }

        private static async Task Terminal(string root)
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,"steering-terminal")).FullName;
            var failed=new TurnSteering(); var broken=new Endpoint();
            broken.Steps.Enqueue(b=>new HttpResponseMessage(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":{\"message\":\"fixture error\"}}")});
            bool sawError=false; string why;
            using(var svc=new Service(broken)) {
                try { await new Agent(svc,Area(dir),(k,v)=>{}).Ask("error","fake",Access,CancellationToken.None,steering:failed); }
                catch(ServiceError) {sawError=true;}
            }
            Checks.Assert(sawError && !failed.TryQueue("after error",out why), "a failed ask rejects late steering");

            var stopped=new TurnSteering();
            var stopProvider=new Endpoint();
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hold=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            stopProvider.Steps.Enqueue(b=>new HttpResponseMessage(HttpStatusCode.OK){ Content=new StreamContent(new PausedStream(
                Event(new {type="response.output_text.delta",output_index=0,delta="waiting"}),End(Say("discard")),hold.Task)) });
            using(var service=new Service(stopProvider))
            using(var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15))) {
                var agent=new Agent(service,Area(dir),(k,v)=>{if(k=="delta")entered.TrySetResult(true);});
                var task=agent.Ask("stop","fake",Access,cancel.Token,steering:stopped);
                try {
                    await Signal(entered.Task,task); cancel.Cancel();
                    bool cancelled=false;
                    try {await task;} catch(OperationCanceledException){cancelled=true;}
                    Checks.Assert(cancelled && stopProvider.Count==1 && !stopped.TryQueue("after stop",out why),
                        "user stop still cancels a stream and closes its mailbox without silently restarting");
                } finally {hold.TrySetResult(true);}
            }

            var edge=new TurnSteering();
            var record=ChatRecord.New("edge",dir,"current");
            var boundary=new Endpoint(); bool attempted=false, accepted=false;
            boundary.Steps.Enqueue(b=>Reply(Say("old-final")));
            boundary.Steps.Enqueue(b=>{
                Checks.Assert(Users(b).SequenceEqual(new[]{"current","edge-steer"}), "steer arriving at final commit is present exactly once on continuation");
                return Reply(Say("updated-final"));
            });
            using(var service=new Service(boundary)) {
                var agent=new Agent(service,Area(dir),(k,v)=>{},record,()=>{
                    if(!attempted && record.Turns.SelectMany(t=>t).OfType<Obj>().Any(i=>i.Text("role")=="assistant")) {
                        attempted=true;
                        string error;
                        accepted=edge.TryQueue("edge-steer",out error);
                    }
                });
                await agent.Ask("current","fake",Access,CancellationToken.None,steering:edge);
            }
            Checks.Assert(attempted && boundary.Count==(accepted?2:1) && !edge.IsOpen && edge.PendingCount==0 &&
                !edge.TryQueue("late",out why), "completion either processes a just-accepted steer or explicitly rejects it after closure");
        }
        internal static async Task Run(string root)
        {
            await Streaming(root);
            await AtHeaders(root);
            await DuringApproval(root);
            await DuringCommand(root);
            await Terminal(root);
        }
    }
}
