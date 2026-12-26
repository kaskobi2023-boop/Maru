using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // One parent Ask owns these jobs. Start and the continuations below stay on
    // its synchronization context so the window can account for all active chats.
    internal sealed class DelegateSession
    {
        private const int ReplyLimit = 6000;
        private const int RoundLimit = 32;
        private readonly Service service;
        private readonly string folder, model, effort, speed;
        private readonly int modelContextTokens;
        private readonly Func<CancellationToken, Task<string>> access;
        private readonly Func<bool> acquire;
        private readonly Action release;
        private readonly Action<string> notice;
        private readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>();
        private bool closed;

        private sealed class Job
        {
            internal readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            internal readonly CancellationTokenSource Stop;
            internal Task<string> Work;

            internal Job(CancellationToken cancel) { Stop = CancellationTokenSource.CreateLinkedTokenSource(cancel); }

            internal string Result(string status, string reply = "")
            {
                bool truncated = reply.Length > ReplyLimit;
                if (truncated) reply = reply.Substring(0, Char.IsHighSurrogate(reply[ReplyLimit - 1]) ? ReplyLimit - 1 : ReplyLimit);
                return Json.Encode(new { agent_id = Id, status, reply, truncated });
            }
        }

        internal DelegateSession(Service service, string folder, string model, Func<CancellationToken, Task<string>> access,
            string effort, string speed, int modelContextTokens, Func<bool> acquire, Action release, Action<string> notice)
        {
            this.service = service;
            this.folder = folder;
            this.model = model;
            this.access = access;
            this.effort = effort;
            this.speed = speed;
            this.modelContextTokens = modelContextTokens;
            this.acquire = acquire;
            this.release = release;
            this.notice = notice;
        }

        internal static bool IsTool(string name)
        {
            return name == "delegate_start" || name == "delegate_wait" || name == "delegate_stop";
        }

        internal async Task<string> Run(string name, Obj args, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (closed) throw new ObjectDisposedException("DelegateSession");
            if (name == "delegate_start") {
                string task = args.Require("task");
                if (String.IsNullOrWhiteSpace(task) || task.Length > 4000 || task.IndexOf('\0') >= 0)
                    throw new ArgumentException("조사할 내용을 1~4000자로 입력하세요.");
                if (jobs.Count >= 4 || jobs.Values.Count(j => !j.Work.IsCompleted) >= 2)
                    throw new InvalidOperationException("보조 에이전트는 동시에 2개, 요청당 총 4개까지 실행할 수 있습니다.");
                if (acquire == null || release == null || !acquire())
                    throw new InvalidOperationException("진행 중인 대화와 보조 에이전트를 합쳐 동시에 3개까지 실행할 수 있습니다.");
                var child = new Job(cancel);
                jobs.Add(child.Id, child);
                child.Work = Investigate(child, task);
                return child.Result("running");
            }
            Job job;
            if (!IsTool(name) || !jobs.TryGetValue(args.Require("agent_id"), out job))
                throw new InvalidDataException("이번 요청에서 시작한 보조 에이전트를 찾을 수 없습니다.");
            if (name == "delegate_stop") {
                job.Stop.Cancel();
            } else {
                long wait = args.Number("wait_ms", -1);
                if (wait < 0 || wait > 30000) throw new ArgumentOutOfRangeException("wait_ms (0~30000)");
                if (wait > 0 && !job.Work.IsCompleted) await Task.WhenAny(job.Work, Task.Delay((int)wait, cancel));
                cancel.ThrowIfCancellationRequested();
                if (!job.Work.IsCompleted) return job.Result("running");
            }
            return await job.Work;
        }

        private async Task<string> Investigate(Job job, string task)
        {
            string state = "실패";
            try {
                await Task.Yield();
                var cancel = job.Stop.Token;
                cancel.ThrowIfCancellationRequested();
                Notify(job, "읽기 전용 조사 시작");
                var workspace = new Workspace(folder, null, review => false, delegate { });
                var history = ChatRecord.New("", folder, task);
                var child = new Agent(service, workspace, delegate { }, history) {
                    ModelContextTokens = modelContextTokens, MaxRounds = RoundLimit, AllowDelegation = false
                };
                await child.Ask("읽기 전용 조사입니다. 최종 답변을 포함해 " + RoundLimit + "회 이내에 확인한 근거와 한계를 간결하게 보고하세요.\n" + task,
                    model, access, cancel, effort, readOnly: true, speed: speed, summaries: false);
                cancel.ThrowIfCancellationRequested();
                // Only return the final public message. Tool results, progress,
                // opaque reasoning and the helper's conversation stay private.
                var message = history.Turns.Last().OfType<Obj>().LastOrDefault(o => o.Text("role") == "assistant");
                string reply = String.Join("\n", message.Items("content")
                    .Where(p => p.Text("type") == "output_text" || p.Text("type") == "refusal")
                    .Select(p => p.Text("text") + p.Text("refusal"))).Trim();
                if (reply.Length == 0) return job.Result("failed", "최종 조사 결과가 비어 있습니다.");
                state = "완료";
                return job.Result("completed", reply);
            } catch (Exception error) {
                if (job.Stop.IsCancellationRequested) {
                    state = "중지";
                    return job.Result("stopped");
                }
                return job.Result("failed", error.Message);
            } finally {
                release();
                Notify(job, state);
            }
        }

        private void Notify(Job job, string state)
        {
            if (notice == null) return;
            try { notice("보조 에이전트 " + job.Id + " · " + state); }
            catch (ObjectDisposedException) { } // The parent window closed during cancellation.
        }

        internal async Task Close()
        {
            if (closed) return;
            closed = true;
            foreach (var job in jobs.Values) job.Stop.Cancel();
            try { await Task.WhenAll(jobs.Values.Select(j => j.Work)); }
            finally {
                foreach (var job in jobs.Values) job.Stop.Dispose();
                jobs.Clear();
            }
        }
    }
}
