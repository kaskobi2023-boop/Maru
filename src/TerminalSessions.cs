using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Background commands belong to one Ask. A job also cleans up descendants when
    // the shell exits or Maru closes. Windows 7 can reject nested jobs, in which
    // case the ordinary shell cancellation path still stops the process tree.
    internal sealed class TerminalJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr MinWorkingSet, MaxWorkingSet;
            internal uint ActiveProcesses;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
            internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            internal UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32")]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Limits limits, int size);
        [DllImport("kernel32")]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

        private SafeFileHandle handle;
        internal readonly TaskCompletionSource<int> Started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int? ExitCode;

        internal void Attach(Process process)
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (handle.IsInvalid || !SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf(limits)) ||
                !AssignProcessToJobObject(handle, process.Handle)) Dispose();
            Started.TrySetResult(process.Id);
        }

        public void Dispose()
        {
            if (handle != null) handle.Dispose();
        }
    }

    internal sealed class TerminalSessions
    {
        private readonly string folder;
        private readonly bool fullAccess;
        private readonly Func<Review, bool> approve;
        private readonly Action<string> stream;
        private readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        private bool closed;

        internal TerminalSessions(string folder, bool fullAccess, Func<Review, bool> approve, Action<string> stream)
        {
            this.folder = folder;
            this.fullAccess = fullAccess;
            this.approve = approve;
            this.stream = stream;
        }

        private sealed class Session
        {
            private const int Capacity = 65536;
            private const int Page = 8000;
            private readonly StringBuilder output = new StringBuilder();
            private long first;
            private string state = "running", error = "";
            private TaskCompletionSource<bool> waiting;
            internal readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            internal readonly TerminalJob Job = new TerminalJob();
            internal readonly CancellationTokenSource Stop;
            internal Task Work;

            internal Session(CancellationToken cancel) { Stop = CancellationTokenSource.CreateLinkedTokenSource(cancel); }

            private void Signal()
            {
                if (waiting != null) waiting.TrySetResult(true);
                waiting = null;
            }

            private void Append(string text)
            {
                lock (output) {
                    output.Append(text);
                    if (output.Length > Capacity) {
                        // Evict a page at a time to avoid copying the buffer for every short write.
                        int remove = output.Length - Capacity + Page;
                        if (Char.IsLowSurrogate(output[remove])) remove++;
                        output.Remove(0, remove);
                        first += remove;
                    }
                    Signal();
                }
            }

            internal async Task Execute(TerminalSessions owner, string shell, string command, Action beforeEffect)
            {
                Action<string> display = owner.stream;
                Action<string> send = text => {
                    Append(text);
                    if (display == null) return;
                    try { display("[" + Id + "] " + text); }
                    catch (Exception) { display = null; } // Polling remains available if the window closes.
                };
                string status = "exited", message = "";
                try {
                    using (WindowsChangeGuard.Enter(command)) {
                        if (shell == "cmd")
                            await CmdShell.RunStreaming(owner.folder, command, Stop.Token, owner.fullAccess, beforeEffect, send, Job).ConfigureAwait(false);
                        else
                            await Shell.RunStreaming(owner.folder, command, Stop.Token, owner.fullAccess, beforeEffect, send, Job).ConfigureAwait(false);
                    }
                } catch (Exception e) {
                    // Pre-launch failures must reach the caller (including steering and policy errors).
                    Job.Started.TrySetException(e);
                    status = e is OperationCanceledException ? "stopped" : "failed";
                    message = status == "failed" ? e.Message : "";
                } finally {
                    Job.Dispose();
                    lock (output) {
                        error = message;
                        state = status;
                        Signal();
                    }
                }
            }

            internal string Receipt()
            {
                lock (output) return Json.Encode(new {
                    session_id = Id, pid = Job.Started.Task.Result, state,
                    exit_code = state == "exited" ? Job.ExitCode : null, output = "", next = 0, error
                });
            }

            internal async Task<string> Poll(long offset, long wait, CancellationToken cancel)
            {
                Task change = null;
                lock (output) {
                    if (offset < 0 || offset > first + output.Length || wait < 0 || wait > 5000)
                        throw new ArgumentOutOfRangeException("offset 또는 wait_ms(0~5000)");
                    if (wait > 0 && offset == first + output.Length && state == "running") {
                        if (waiting == null) waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        change = waiting.Task;
                    }
                }
                if (change != null) await Task.WhenAny(change, Task.Delay((int)wait, cancel)).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                lock (output) {
                    int start = (int)Math.Max(0, offset - first);
                    if (start < output.Length && Char.IsLowSurrogate(output[start])) start--;
                    int end = Math.Min(output.Length, start + Page);
                    if (end > start && Char.IsHighSurrogate(output[end - 1])) end--;
                    return Json.Encode(new {
                        session_id = Id, state, exit_code = state == "exited" ? Job.ExitCode : null,
                        output = output.ToString(start, end - start), next = first + end,
                        truncated = offset < first, more = end < output.Length, error
                    });
                }
            }
        }

        internal async Task<string> Run(string name, Obj args, CancellationToken cancel, Action beforeEffect = null)
        {
            cancel.ThrowIfCancellationRequested();
            Session session;
            if (name == "terminal_start") {
                string shell = args.Require("shell"), command = args.Require("command");
                if (shell == "cmd") CmdShell.Validate(folder, command);
                else if (shell != "powershell" || command.IndexOf('\0') >= 0 || command.Length > 10000 || String.IsNullOrWhiteSpace(command))
                    throw new ArgumentException("셸 이름, 명령 길이 또는 문자를 확인하세요.");
                lock (sessions) CheckLimit();
                if (beforeEffect != null) beforeEffect();
                bool accepted = approve(new Review {
                    Title = shell == "cmd" ? "CMD 백그라운드 실행" : "PowerShell 백그라운드 실행",
                    Path = folder, After = command, Reason = args.Text("reason"), IsCommand = true
                });
                cancel.ThrowIfCancellationRequested();
                if (beforeEffect != null) beforeEffect();
                if (!accepted) return "사용자가 거절했습니다. 같은 작업을 다시 시도하거나 다른 방법으로 실행하지 마세요.";
                lock (sessions) {
                    CheckLimit();
                    session = new Session(cancel);
                    sessions.Add(session.Id, session);
                    session.Work = Task.Run(() => session.Execute(this, shell, command, beforeEffect));
                }
                await session.Job.Started.Task.ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                return session.Receipt();
            }
            lock (sessions) {
                if (closed || !sessions.TryGetValue(args.Require("session_id"), out session))
                    throw new InvalidDataException("이번 요청에서 시작한 터미널을 찾을 수 없습니다.");
            }
            if (name == "terminal_poll")
                return await session.Poll(args.Number("offset", -1), args.ContainsKey("wait_ms") ? args.Number("wait_ms", -1) : 0, cancel).ConfigureAwait(false);
            if (name != "terminal_stop") throw new ArgumentException("알 수 없는 터미널 작업입니다.");
            if (beforeEffect != null) beforeEffect();
            cancel.ThrowIfCancellationRequested();
            session.Stop.Cancel();
            await session.Work.ConfigureAwait(false);
            return session.Receipt();
        }

        private void CheckLimit()
        {
            if (closed) throw new ObjectDisposedException("TerminalSessions");
            if (sessions.Count >= 8 || sessions.Values.Count(s => !s.Work.IsCompleted) >= 2)
                throw new InvalidOperationException("백그라운드 명령은 동시에 2개, 요청당 총 8개까지 실행할 수 있습니다.");
        }

        internal async Task Close(Action<string> finalReceipt = null)
        {
            Session[] all;
            lock (sessions) {
                if (closed) return;
                closed = true;
                all = sessions.Values.ToArray();
                sessions.Clear();
            }
            foreach (var session in all) session.Stop.Cancel();
            await Task.WhenAll(all.Select(s => s.Work)).ConfigureAwait(false);
            foreach (var session in all) {
                session.Stop.Dispose();
                if (finalReceipt != null && session.Job.Started.Task.Status == TaskStatus.RanToCompletion)
                    finalReceipt(session.Receipt());
            }
        }
    }
}
