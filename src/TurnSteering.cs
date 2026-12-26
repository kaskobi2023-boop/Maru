using System;
using System.Collections.Generic;
using System.Threading;

namespace Maru
{
    // One inbox per running Ask. Only a model HTTP request can register for preemption.
    // A new instruction never cancels an active local operation or an account token refresh.
    internal sealed class TurnSteering
    {
        internal const int MaxLength = 4000, MaxPending = 8, MaxTotalLength = 16000, MaxMessages = 24;
        private readonly object gate = new object();
        private readonly Queue<string> pending = new Queue<string>();
        private bool open = true, begun;
        private int total, count;
        private CancellationTokenSource inference;

        internal bool IsOpen { get { lock (gate) return open; } }
        internal int PendingCount { get { lock (gate) return pending.Count; } }
        internal string[] PendingText() { lock (gate) return pending.ToArray(); }

        internal bool TryQueue(string text, out string error)
        {
            CancellationTokenSource interrupt;
            lock (gate) {
                if (!open) error = "이 요청이 끝났습니다. 다음 메시지로 보내세요.";
                else if (String.IsNullOrWhiteSpace(text)) error = "추가 지시를 입력해 주세요.";
                else if (text.Length > MaxLength) error = "추가 지시는 한 번에 4,000자까지 보낼 수 있습니다.";
                else if (pending.Count >= MaxPending) error = "대기 중인 추가 지시가 8개입니다. 반영된 뒤 다시 보내세요.";
                else if (count >= MaxMessages || text.Length > MaxTotalLength - total)
                    error = "이번 요청의 추가 지시 한도에 도달했습니다. 다음 요청에 보내세요.";
                else error = null;
                if (error != null) return false;
                pending.Enqueue(text);
                count++; total += text.Length;
                interrupt = inference;
            }
            // The responder may already have retired and disposed this lease.
            if (interrupt != null) {
                try { interrupt.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            return true;
        }

        internal void Begin()
        {
            lock (gate) {
                if (begun || !open) throw new InvalidOperationException("끝난 요청의 추가 지시 창을 재사용할 수 없습니다.");
                begun = true;
            }
        }
        internal void End() { lock (gate) open = false; }
        internal void Acknowledge(int applied) { lock (gate) while (applied-- > 0) pending.Dequeue(); }
        internal bool FinishIfEmpty()
        {
            lock (gate) {
                if (pending.Count != 0) return false;
                open = false;
                return true;
            }
        }
        internal CancellationTokenSource BeginInference(CancellationToken stop)
        {
            lock (gate) {
                if (pending.Count != 0) return null;
                return inference = CancellationTokenSource.CreateLinkedTokenSource(stop);
            }
        }
        internal void EndInference(CancellationTokenSource lease)
        {
            lock (gate) if (inference == lease) inference = null;
            lease.Dispose();
        }
    }
}
