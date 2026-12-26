using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Maru
{
    internal sealed partial class Workspace
    {
        internal DownloadControl Downloads { get; set; }
    }

    // One control belongs to one conversation. Only the worker owns the stream.
    internal sealed class DownloadControl
    {
        private static readonly SemaphoreSlim Slot = new SemaphoreSlim(1, 1);
        private readonly object gate = new object();
        private readonly Stopwatch active = new Stopwatch();
        private CancellationTokenSource operation, attempt;
        private string name, phase;
        private bool paused, interrupted, discarded, committing;
        private long allowance, bytes, total, startBytes, started;
        internal readonly string Scope, Account;

        internal DownloadControl(string account, string conversation)
        {
            Account = account;
            Scope = account + "\0" + conversation;
        }

        internal string Pending() { return WebTools.DownloadPart.Pending(this); }

        internal bool Paused { get { lock (gate) return paused; } }
        internal bool Discarded { get { lock (gate) return discarded; } }
        internal string Status {
            get {
                lock (gate) {
                    if (operation == null) return "";
                    string state = discarded ? "취소 중" : paused ? "일시정지" : phase;
                    string amount = String.Format("{0:N1} MiB", bytes / 1048576d);
                    if (total > 0) amount += String.Format(" / {0:N1} MiB ({1}%)", total / 1048576d, bytes * 100 / total);
                    long elapsed = active.ElapsedMilliseconds - started;
                    if (state == "다운로드" && elapsed > 0)
                        amount += String.Format(" · {0:N1} MiB/s", (bytes - startBytes) * 1000d / elapsed / 1048576d);
                    return name + " · " + state + " · " + amount + " · 제한 " + allowance / 60000 + "분";
                }
            }
        }

        // Socket shutdown may block. Never run it on the WinForms thread.
        private static void Interrupt(CancellationTokenSource source)
        {
            if (source == null) return;
            ThreadPool.QueueUserWorkItem(delegate {
                try { source.Cancel(); }
                catch (ObjectDisposedException) { }
                catch (AggregateException) { }
            });
        }

        internal void Pause()
        {
            lock (gate) {
                if (operation == null || discarded || committing || paused) return;
                paused = true;
                if (attempt != null) {
                    interrupted = true;
                    Interrupt(attempt);
                }
            }
        }

        internal void Resume()
        {
            lock (gate) {
                paused = false;
                Monitor.PulseAll(gate);
            }
        }

        internal void Cancel()
        {
            lock (gate) {
                if (operation == null || committing) return;
                discarded = true;
                Interrupt(operation);
                Monitor.PulseAll(gate);
            }
        }

        internal void Extend()
        {
            lock (gate) {
                if (operation == null || committing || discarded) return;
                allowance = Math.Min(Int32.MaxValue, allowance + 3600000L);
                if (attempt != null) attempt.CancelAfter((int)Math.Max(1, allowance - active.ElapsedMilliseconds));
            }
        }

        internal void Receiving(long offset, long size)
        {
            lock (gate) {
                phase = "다운로드";
                startBytes = bytes = offset;
                total = size;
                started = active.ElapsedMilliseconds;
            }
        }

        internal void Progress(long received) { lock (gate) bytes = received; }
        internal void Phase(string state) { lock (gate) phase = state; }

        internal void Commit(CancellationToken token)
        {
            lock (gate) {
                token.ThrowIfCancellationRequested();
                if (discarded || interrupted) throw new OperationCanceledException();
                committing = true;
                phase = "저장 및 서명 확인";
                attempt.CancelAfter(Timeout.Infinite);
            }
        }

        internal string Run(string filename, CancellationToken stop, Func<CancellationToken, string> transfer)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                lock (gate) {
                    if (operation != null) throw new IOException("이 대화에서 이미 다운로드 중입니다.");
                    operation = linked;
                    active.Reset();
                    allowance = 3600000;
                    paused = discarded = committing = false;
                    name = filename;
                    bytes = 0;
                    total = -1;
                }
                try {
                    while (true) {
                        lock (gate) {
                            phase = "전송 대기";
                            while (paused && !discarded && !linked.IsCancellationRequested) Monitor.Wait(gate, 150);
                            if (discarded) throw new OperationCanceledException();
                        }
                        Slot.Wait(linked.Token);
                        try {
                            using (var current = CancellationTokenSource.CreateLinkedTokenSource(linked.Token)) {
                                lock (gate) {
                                    if (paused || discarded) continue;
                                    interrupted = false;
                                    phase = "연결 준비";
                                    attempt = current;
                                    active.Start();
                                    current.CancelAfter((int)Math.Max(1, allowance - active.ElapsedMilliseconds));
                                }
                                try { return transfer(current.Token); }
                                catch (Exception) {
                                    lock (gate) {
                                        stop.ThrowIfCancellationRequested();
                                        if (discarded) throw new OperationCanceledException();
                                        if (interrupted && !committing) continue;
                                        if (current.IsCancellationRequested)
                                            throw new IOException("다운로드 제한 시간이 지났습니다. 같은 요청으로 다시 시작할 수 있습니다.");
                                        throw;
                                    }
                                } finally {
                                    lock (gate) { active.Stop(); attempt = null; }
                                }
                            }
                        } finally { Slot.Release(); }
                    }
                } catch (OperationCanceledException) {
                    stop.ThrowIfCancellationRequested();
                    if (Discarded) throw new IOException("사용자가 다운로드를 취소했습니다. 자동 재시도하지 마세요.");
                    throw;
                } finally {
                    lock (gate) { operation = null; paused = false; }
                }
            }
        }
    }
}

