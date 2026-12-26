using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class RepairFileChecks
    {
        private static readonly CancellationToken None = CancellationToken.None;

        internal static async Task Run(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "repair-files")).FullName;
            string backups = Path.Combine(root, "repair-backups");
            string path = Path.Combine(folder, "설정.ini");
            byte[] original = Encoding.GetEncoding(949).GetBytes("값=오류\r\n");
            File.WriteAllBytes(path, original);
            bool allow = true;
            Review last = null;
            var work = new Workspace(folder, backups, r => { last = r; return allow; }, s => { });
            var edit = new Obj { { "path", "설정.ini" }, { "old_text", "오류" }, { "new_text", "정상" } };
            var rollback = new Obj { { "path", "설정.ini" }, { "reason", "복구 전 원본 복원" }, { "change_id", "edit1" } };
            FileChangeEvidence editReceipt = null;
            await work.Run("replace", edit, None, false, evidence => {
                Checks.Assert(work.CurrentHash(evidence.Path) == evidence.BeforeHash &&
                    File.ReadAllBytes(evidence.Backup).SequenceEqual(original), "durable original backup and before hash precede repair");
                editReceipt = evidence;
            });
            Checks.Assert(editReceipt.Path == "설정.ini" && editReceipt.AfterHash == work.CurrentHash("설정.ini"),
                "file edit records actual encoded result hash");
            byte[] edited = File.ReadAllBytes(path);
            File.WriteAllText(path, "external");
            await Refused(() => work.Run("rollback_file", rollback, None, false, null, editReceipt));
            Checks.Assert(File.ReadAllText(path) == "external", "rollback preserves later external edit");
            File.WriteAllBytes(path, edited);

            File.WriteAllText(editReceipt.Backup, "damaged");
            await Refused(() => work.Run("rollback_file", rollback, None, false, null, editReceipt));
            Checks.Assert(File.ReadAllBytes(path).SequenceEqual(edited), "changed backup cannot be restored");
            File.WriteAllBytes(editReceipt.Backup, original);
            FileChangeEvidence reversal = null;
            await work.Run("rollback_file", rollback, None, false, e => reversal = e, editReceipt);
            Checks.Assert(reversal.BeforeHash == editReceipt.AfterHash && reversal.AfterHash == editReceipt.BeforeHash &&
                File.ReadAllBytes(path).SequenceEqual(original), "rollback restores original CP949 bytes including CRLF");
            rollback["path"] = "다른.ini";
            await Refused(() => work.Run("rollback_file", rollback, None, false, null, editReceipt));
            Checks.Assert(!File.Exists(Path.Combine(folder, "다른.ini")), "rollback receipt is bound to the original relative path");

            var create = new Obj { { "path", "생성.txt" }, { "content", "새 파일" } };
            FileChangeEvidence creation = null;
            await work.Run("create", create, None, false, e => creation = e);
            Checks.Assert(creation.BeforeHash == "-" && creation.Backup == null, "creation receipt records prior absence");
            rollback["path"] = "생성.txt";
            rollback["change_id"] = "create1";
            string created = Path.Combine(folder, "생성.txt");
            allow = false;
            bool prepared = false;
            string refusal = await work.Run("rollback_file", rollback, None, false, e => prepared = true, creation);
            Checks.Assert(refusal.Contains("거절") && last.IsCommand && !prepared && File.Exists(created),
                "undoing creation requires execution approval and respects denial");
            allow = true;
            await work.Run("rollback_file", rollback, None, false, e => reversal = e, creation);
            Checks.Assert(work.CurrentHash("생성.txt") == "-" && File.ReadAllText(reversal.Backup) == "새 파일",
                "undoing a creation saves current bytes and removes only the recorded file");

            bool stopped = false;
            try { await work.Run("replace", edit, None, false, e => { throw new IOException("journal write failed"); }); }
            catch (IOException) { stopped = true; }
            Checks.Assert(stopped && File.ReadAllBytes(path).SequenceEqual(original), "failed repair journal prevents file mutation");
        }

        private static async Task Refused(Func<Task<string>> run)
        {
            try { await run(); }
            catch (InvalidDataException) { return; }
            catch (IOException) { return; }
            throw new Exception("Expected rollback refusal");
        }
    }
}
