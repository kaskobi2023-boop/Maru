using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Per request, keep only the previous failed batch's digests. A successful read,
    // a running command, an uncertain outcome, or a changed result breaks the streak.
    internal sealed class RepeatedFailures
    {
        internal const int Limit = 4;
        private string[] previous;
        private int count;

        internal void Reset()
        {
            previous = null;
            count = 0;
        }

        private static bool Failed(PendingTool call)
        {
            switch (call.Step.State) {
                case "error": case "start_failed": case "exit_nonzero": case "failed":
                case "blocked": case "not_applied": case "denied": return true;
                default: return false;
            }
        }

        private static string Inputs(Obj call)
        {
            string raw = call.Text("arguments");
            try {
                var args = Json.Parse(raw);
                // IDs and natural-language explanations can vary between otherwise identical attempts.
                args.Remove("reason");
                return Json.Encode(args.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
            } catch (InvalidDataException) { return raw; }
        }

        internal bool Repeated(List<Obj> calls, RepairBatch batch)
        {
            if (batch.Calls.Count == 0 || !batch.Calls.All(Failed)) {
                Reset();
                return false;
            }
            var current = new string[calls.Count];
            using (var hash = SHA256.Create()) {
                for (int i = 0; i < calls.Count; i++) {
                    var entry = batch.Calls[i];
                    string signature = entry.Step.Tool + "\0" + entry.Step.State + "\0" + Inputs(calls[i]) + "\0" + entry.Output;
                    current[i] = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(signature)));
                }
            }
            count = previous != null && previous.SequenceEqual(current) ? count + 1 : 1;
            previous = current;
            return count >= Limit;
        }
    }
}
