using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class BatchChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;

        private static Obj Patch(params object[] entries)
        {
            return new Obj { { "changes", Json.Encode(entries) }, { "reason", "묶음 수정 확인" } };
        }

        private static async Task Reject(Func<Task<string>> action)
        {
            try { await action(); }
            catch (IOException) { return; }
            catch (InvalidDataException) { return; }
            throw new Exception("Expected batch refusal");
        }

        internal static async Task Run(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "patch")).FullName;
            string backups = Path.Combine(root, "patch-backups");
            string a = Path.Combine(folder, "설정.ini"), b = Path.Combine(folder, "b.txt"), c = Path.Combine(folder, "sub", "c.txt");
            var korean = Encoding.GetEncoding(949);
            byte[] before = korean.GetBytes("시작\r\n이전\r\n끝");
            byte[] after = korean.GetBytes("시작\r\n수정\r\n끝");
            File.WriteAllBytes(a, before);
            File.WriteAllText(b, "one\ntwo\n", Encoding.Unicode);
            byte[] second = File.ReadAllBytes(b);
            var first = new { path = "설정.ini", old_text = "시작\n이전", new_text = "시작\n수정" };
            var next = new { path = "b.txt", old_text = "one\ntwo", new_text = "1\r\n2" };
            var create = new { path = "sub/c.txt", create = true, content = "만듦" };
            var patch = Patch(first, next, create);
            var rollback = new Obj { { "change_id", "group" }, { "reason", "복원" } };
            var reviews = new List<Review>();
            int deny = 0;
            var work = new Workspace(folder, backups, r => { reviews.Add(r); return deny != reviews.Count; }, s => {});
            await Reject(() => work.Run("patch_files", Patch(first, new { path = "../outside", create = true, content = "" }), None));
            await Reject(() => work.Run("patch_files", Patch(first, new { path = "설정.ini", create = true, content = "" }), None));
            await Reject(() => work.Run("patch_files", Patch(next, new { path = "./B.txt", old_text = "two", new_text = "2" }), None));
            await Reject(() => work.Run("patch_files", Patch(first, new { path = "b.txt", old_text = "o", new_text = "0" }), None));
            await Reject(() => work.Run("patch_files", Patch(first, new { path = "b.txt", old_text = "missing", new_text = "" }), None));
            await Reject(() => work.Run("patch_files", Patch(Enumerable.Repeat<object>(create, 17).ToArray()), None));
            Checks.Assert(reviews.Count == 0 && !Directory.Exists(backups), "validate the whole patch before approval or backups");

            deny = 3;
            FileChangeEvidence receipt = null;
            string result = await work.Run("patch_files", patch, None, false, e => receipt = e);
            Checks.Assert(result.Contains("거절") && reviews.Count == 3 && receipt == null && !Directory.Exists(backups) &&
                !Directory.Exists(Path.GetDirectoryName(c)) && File.ReadAllBytes(a).SequenceEqual(before), "last refusal cancels every file");
            Checks.Assert(reviews[0].Before == "시작\r\n이전" && reviews[0].After == "시작\r\n수정" && reviews[0].Reason.Contains("1/3")
                && reviews[1].After == "1\n2" && reviews[2].Before == null, "review the exact replacements in target line endings");
            deny = 0;
            await Reject(() => work.Run("patch_files", patch, None, false, e => { throw new IOException("checkpoint"); }));
            Checks.Assert(!File.Exists(c) && File.ReadAllBytes(a).SequenceEqual(before), "failed group checkpoint changes no targets");

            var call = new Obj { { "type", "function_call" }, { "name", "patch_files" }, { "call_id", "group" }, { "arguments", Json.Encode(patch) } };
            var planned = RepairJournal.Plan(call);
            planned.Step.State = "started";
            result = await work.Run("patch_files", patch, None, false, e => {
                Checks.Assert(e.Files.Count == 3 && e.Files.All(f => f.BeforeHash == work.CurrentHash(f.Path)) &&
                    File.ReadAllBytes(e.Files[0].Backup).SequenceEqual(before) && File.ReadAllBytes(e.Files[1].Backup).SequenceEqual(second)
                    && e.Files[2].BeforeHash == "-" && e.Files[2].Backup == null, "all original hashes and backups precede every swap");
                planned.Step.File = e;
                receipt = Json.Decode<FileChangeEvidence>(Json.Encode(e));
            });
            Checks.Assert(receipt.Files.All(f => f.AfterHash == work.CurrentHash(f.Path)) && File.ReadAllBytes(a).SequenceEqual(after)
                && File.ReadAllBytes(b).Take(2).SequenceEqual(Encoding.Unicode.GetPreamble()) && File.ReadAllText(b) == "1\n2\n"
                && File.ReadAllText(c) == "만듦" && result.Contains("설정.ini"), "one receipt covers CP949, UTF16 BOM, LF and new UTF8");
            var record = ChatRecord.New("fixture", folder, "batch");
            record.Turns.Add(new List<object> { call });
            RepairJournal.Recover(record, new RepairBatch { Chat = record.Id, Turn = 0, Calls = new List<PendingTool> { planned } }, work);
            Checks.Assert(planned.Step.State == "matches_expected" && RepairJournal.CanUndo(planned.Step)
                && RepairJournal.Read(record).Contains("설정.ini"), "interrupted group recovers as one reversible change");
            var reverse = RepairJournal.Plan(new Obj { { "name", "rollback_patch" }, { "call_id", "undo" }, { "arguments", Json.Encode(rollback) } });
            File.WriteAllText(c, "later");
            await Reject(() => work.Run("rollback_patch", rollback, None, false, null, receipt));
            Checks.Assert(File.ReadAllBytes(a).SequenceEqual(after) && File.ReadAllText(c) == "later", "later external change blocks the entire rollback");
            File.WriteAllText(c, "만듦");
            File.WriteAllText(receipt.Files[1].Backup, "damaged");
            await Reject(() => work.Run("rollback_patch", rollback, None, false, null, receipt));
            File.WriteAllBytes(receipt.Files[1].Backup, second);
            result = await work.Run("rollback_patch", rollback, None, false, e => reverse.Step.File = e, receipt);
            reverse.Step.State = RepairJournal.Outcome(reverse.Step, result);
            RepairJournal.Remember(record, reverse.Step, result);
            Checks.Assert(planned.Step.State == "rolled_back" && !RepairJournal.CanUndo(planned.Step) && reviews.Last().IsCommand
                && File.ReadAllBytes(a).SequenceEqual(before) && File.ReadAllBytes(b).SequenceEqual(second) && !File.Exists(c)
                && File.ReadAllText(reverse.Step.File.Files[2].Backup) == "만듦", "group rollback restores exact bytes and backs up the removed creation");

            var other = new Workspace(folder, backups, r => true, s => {});
            var single = Json.Parse(Json.Encode(first));
            await other.Run("read", single, None);
            await Reject(() => work.Run("patch_files", patch, None, false, e => receipt = e, null, () => {
                if (File.ReadAllBytes(a).SequenceEqual(after)) File.WriteAllText(b, "external");
            }));
            Checks.Assert(File.ReadAllBytes(a).SequenceEqual(before) && File.ReadAllText(b) == "external" && !File.Exists(c)
                && !Directory.EnumerateFiles(folder, ".maru-*.tmp").Any(), "late conflict restores applied files without overwriting external content");
            var partial = new RepairStep { Tool = "patch_files", Id = "partial", File = receipt };
            string report = RepairJournal.Reconcile(partial, work);
            Checks.Assert(partial.State == "unknown" && !RepairJournal.CanUndo(partial) && report.Contains("b.txt"), "mixed recovery is never reported as a complete patch");
            File.WriteAllBytes(b, second);
            RepairJournal.Reconcile(partial, work);
            Checks.Assert(partial.State == "matches_original", "reconciles fully compensated batch");
            using (var stop = new CancellationTokenSource()) {
                bool stopped = false;
                try {
                    await work.Run("patch_files", patch, stop.Token, false, null, null, () => {
                        if (File.ReadAllBytes(a).SequenceEqual(after)) stop.Cancel();
                    });
                } catch (OperationCanceledException) { stopped = true; }
                Checks.Assert(stopped && File.ReadAllBytes(a).SequenceEqual(before) && !File.Exists(c), "Stop during a group compensates earlier swaps");
            }
            bool conflict = false;
            var owner = new Workspace(folder, backups, r => {
                try { other.Run("replace", single, None).GetAwaiter().GetResult(); }
                catch (IOException) { conflict = true; }
                return false;
            }, s => {});
            await owner.Run("patch_files", patch, None);
            Checks.Assert(conflict && File.ReadAllBytes(a).SequenceEqual(before), "parallel single edit cannot overtake a pending group review");
            File.AppendAllText(a, "!", korean);
            await Reject(() => other.Run("replace", single, None));
            await other.Run("read", single, None);
            await other.Run("replace", single, None);
            Checks.Assert(File.ReadAllText(a, korean) == "시작\r\n수정\r\n끝!", "stale read requires a fresh read, reservation released after refusal");
        }
    }
}
