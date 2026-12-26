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
    internal sealed partial class Workspace
    {
        private const int MaxPatchFiles = 16;
        private readonly Dictionary<string, string> readHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> BusyFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private sealed class Edit
        {
            internal string Path, Relative, Success;
            internal Obj Args;
            internal bool Create, Applied;
            internal FileChangeEvidence Undo, Receipt;
            internal byte[] Before, After;
            internal Review Review;
        }

        private static Obj[] Changes(Obj args)
        {
            Obj[] changes;
            try { changes = Json.Decode<Obj[]>(args.Require("changes")); }
            catch (Exception) { throw new InvalidDataException("changes에 파일 변경 목록을 JSON 배열 문자열로 입력하세요."); }
            if (changes == null || changes.Length < 1 || changes.Length > MaxPatchFiles || changes.Any(c => c == null))
                throw new InvalidDataException("한 번에 1~16개 파일을 지정하세요.");
            return changes;
        }

        internal static string PatchTargets(Obj args)
        {
            try { return String.Join(", ", Changes(args).Select(c => c.Require("path"))); }
            catch (InvalidDataException) { return "묶음 변경"; }
        }

        private static bool Overlap(string a, string b)
        {
            return String.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase) ||
                b.StartsWith(a + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private List<Edit> Targets(string tool, Obj args, FileChangeEvidence undo)
        {
            var edits = new List<Edit>();
            if (tool == "rollback_patch" || tool == "rollback_file") {
                args.Require("change_id");
                bool group = tool == "rollback_patch";
                if (undo == null || group != (undo.Files != null))
                    throw new InvalidDataException("이 대화의 변경 기록과 일치하는 되돌리기 도구가 필요합니다.");
                var files = undo.Files ?? new List<FileChangeEvidence> { undo };
                if (files.Count == 0 || files.Count > MaxPatchFiles) throw new InvalidDataException("잘못된 변경 기록입니다.");
                foreach (var file in files) {
                    if (file == null || file.Files != null || String.IsNullOrEmpty(file.Path) ||
                        (!group && !String.Equals(Resolve(file.Path), Resolve(args.Require("path")), StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("변경 기록과 경로가 일치하지 않습니다.");
                    edits.Add(new Edit { Relative = file.Path, Undo = file });
                }
            } else if (tool == "patch_files") {
                foreach (var c in Changes(args)) {
                    bool create = Object.Equals(c.Value("create"), true);
                    if (c.ContainsKey("create") && !(c.Value("create") is bool) ||
                        c.Keys.Any(k => k != "path" && k != "create" && (create ? k != "content" : k != "old_text" && k != "new_text")))
                        throw new InvalidDataException("파일 생성에는 create=true와 content, 수정에는 old_text와 new_text를 지정하세요.");
                    edits.Add(new Edit { Relative = c.Require("path"), Args = c, Create = create });
                }
            } else edits.Add(new Edit { Relative = args.Require("path"), Args = args, Create = tool == "create" });

            foreach (var edit in edits) {
                string path = Resolve(edit.Relative);
                if (Directory.Exists(path) || edits.Any(e => e.Path != null && Overlap(e.Path, path)))
                    throw new IOException("폴더이거나 중복 또는 겹치는 파일 경로입니다. " + edit.Relative);
                edit.Path = path;
                edit.Relative = path.Substring(Root.TrimEnd('\\').Length).TrimStart('\\');
            }
            return edits;
        }

        private async Task<string> EditFiles(string tool, Obj args, FileChangeEvidence undo, Action<FileChangeEvidence> prepared,
            CancellationToken cancel, Func<Review, bool> authorize, Action beforeEffect, byte[] workbook = null, string detail = null)
        {
            bool group = tool == "patch_files" || tool == "rollback_patch";
            var edits = Targets(tool, args, undo);
            // Reserve the entire set through review and recovery. Never hold the lock across a dialog.
            lock (BusyFiles) {
                foreach (var e in edits)
                    if (BusyFiles.Any(p => Overlap(p, e.Path))) throw new IOException("다른 작업에서 변경 중인 파일입니다. " + e.Relative);
                foreach (var e in edits) BusyFiles.Add(e.Path);
            }
            try {
                string reason = args.Text("reason");
                for (int i = 0; i < edits.Count; i++) {
                    cancel.ThrowIfCancellationRequested();
                    var e = edits[i];
                    string issue = workbook == null ? PrepareEdit(e) : PrepareWorkbook(e, workbook, detail);
                    if (issue != null) {
                        if (!group) return issue;
                        throw new InvalidDataException(e.Relative + " · " + issue);
                    }
                    e.Review.Reason = group ? "묶음 변경 " + (i + 1) + "/" + edits.Count + " · 모두 허용하면 함께 적용합니다.\r\n" + reason : reason;
                }
                foreach (var e in edits) {
                    cancel.ThrowIfCancellationRequested();
                    if (!authorize(e.Review)) return Declined;
                }
                // Keep journal and UI callbacks on the caller's synchronization context.
                if (group) await Task.Run(() => BackupEdits(edits, cancel), cancel);
                else BackupEdits(edits, cancel);
                cancel.ThrowIfCancellationRequested();
                if (prepared != null) prepared(group ? new FileChangeEvidence { Files = edits.Select(e => e.Receipt).ToList() } : edits[0].Receipt);
                if (group) await Task.Run(() => ApplyEdits(edits, cancel, beforeEffect), cancel);
                else ApplyEdits(edits, cancel, beforeEffect);
                foreach (var e in edits) {
                    lock (readHashes) readHashes.Remove(e.Path);
                    if (e.Receipt.Backup != null) report("수정 전 백업  " + e.Receipt.Backup);
                }
                return String.Join("\n", edits.Select(e => e.Success));
            } finally {
                lock (BusyFiles) foreach (var e in edits) BusyFiles.Remove(e.Path);
            }
        }

        private string PrepareEdit(Edit e)
        {
            Resolve(e.Relative);
            if (e.Undo != null && e.Undo.Workbook) return PrepareWorkbookRemoval(e);
            if (e.Create && File.Exists(e.Path)) throw new IOException("이미 있는 파일입니다. " + e.Relative);
            var old = e.Create ? null : TextFile.Load(e.Path);
            e.Before = old == null ? null : old.Original;
            e.Receipt = new FileChangeEvidence { Path = e.Relative, BeforeHash = Hash(e.Before) };
            e.Review = new Review { Path = e.Path };
            if (e.Undo != null) PrepareUndo(e, old);
            else {
                string content;
                if (e.Create) {
                    content = e.Args.Value("content") as string;
                    if (content == null) throw new InvalidDataException("content가 필요합니다.");
                    e.Review.After = content;
                } else {
                    string from = e.Args.Require("old_text");
                    if (!old.Content.Contains(from)) from = old.WithLineEndings(from);
                    if (!(e.Args.Value("new_text") is string)) throw new InvalidDataException("new_text가 필요합니다.");
                    string to = old.WithLineEndings(e.Args.Text("new_text"));
                    int index = old.Content.IndexOf(from, StringComparison.Ordinal);
                    if (index < 0) return "일치하는 부분이 없습니다. 파일을 다시 읽고 공백과 줄바꿈을 확인하세요.";
                    if (old.Content.IndexOf(from, index + 1, StringComparison.Ordinal) >= 0)
                        return "일치하는 부분이 여러 곳입니다. 앞뒤 문맥을 포함해 한 곳만 지정하세요.";
                    if (from == to) return "이미 같은 내용입니다.";
                    string observed;
                    lock (readHashes) {
                        if (readHashes.TryGetValue(e.Path, out observed) && observed != e.Receipt.BeforeHash)
                            throw new IOException("읽은 뒤 파일이 변경됐습니다. 다시 읽어 주세요. " + e.Relative);
                    }
                    content = old.Content.Remove(index, from.Length).Insert(index, to);
                    e.Review.Title = (1 + old.Content.Take(index).Count(c => c == '\n')) + "행부터";
                    e.Review.Before = from;
                    e.Review.After = to;
                }
                if (content.IndexOf('\0') != -1) throw new InvalidDataException("텍스트 파일만 저장할 수 있습니다.");
                Encoding encoding = old == null ? new UTF8Encoding(false, true) : old.Encoding;
                byte[] mark = encoding.GetPreamble();
                if (encoding.GetByteCount(content) + mark.Length > 2 * 1024 * 1024) throw new IOException("저장할 파일이 2 MB를 넘습니다.");
                e.After = mark.Concat(encoding.GetBytes(content)).ToArray();
                e.Success = "저장 완료. " + e.Relative + " (" + encoding.WebName + ", " + e.After.Length + " bytes)";
            }
            e.Receipt.AfterHash = Hash(e.After);
            return null;
        }

        private static string PrepareWorkbook(Edit e, byte[] workbook, string detail)
        {
            if (File.Exists(e.Path)) throw new IOException("이미 있는 파일입니다. " + e.Relative);
            if (workbook.Length > 2 * 1024 * 1024) throw new IOException("엑셀 파일이 2 MiB를 초과합니다.");
            e.After = workbook;
            e.Receipt = new FileChangeEvidence { Path = e.Relative, BeforeHash = "-", AfterHash = Hash(workbook), Workbook = true };
            e.Review = new Review { Path = e.Path, Title = "엑셀 파일 만들기", After = detail };
            e.Success = "엑셀 저장 완료. " + e.Relative + " · " + detail;
            return null;
        }

        private static string PrepareWorkbookRemoval(Edit e)
        {
            using (var file = File.OpenRead(e.Path))
            using (var reader = new BinaryReader(file)) {
                if (e.Undo.BeforeHash != "-" || file.Length > 2 * 1024 * 1024)
                    throw new IOException("엑셀 생성 기록을 확인할 수 없습니다.");
                e.Before = reader.ReadBytes((int)file.Length);
            }
            string hash = Hash(e.Before);
            if (hash != e.Undo.AfterHash)
                throw new IOException("현재 내용이 마루가 저장한 내용과 달라 되돌릴 수 없습니다. " + e.Relative);
            e.Receipt = new FileChangeEvidence { Path = e.Relative, BeforeHash = hash, AfterHash = "-", Workbook = true };
            e.Review = new Review { Path = e.Path, Title = "엑셀 생성 되돌리기", IsCommand = true, After = "생성한 엑셀 파일을 백업한 뒤 제거합니다." };
            e.Success = "되돌리기 완료. " + e.Relative + " (생성 취소)";
            return null;
        }

        private void PrepareUndo(Edit e, TextFile current)
        {
            if (e.Receipt.BeforeHash != e.Undo.AfterHash)
                throw new IOException("현재 내용이 마루가 저장한 내용과 달라 되돌릴 수 없습니다. " + e.Relative);
            bool remove = e.Undo.BeforeHash == "-";
            TextFile original = null;
            if (!remove) {
                string backup = e.Undo.Backup;
                if (String.IsNullOrEmpty(backup) || String.IsNullOrEmpty(backups) ||
                    !String.Equals(Path.GetDirectoryName(Path.GetFullPath(backup)), Path.GetFullPath(backups), StringComparison.OrdinalIgnoreCase) ||
                    !backup.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("이 변경의 원본 백업을 확인할 수 없습니다.");
                CheckRoot(backups);
                CheckLink(backup);
                original = TextFile.Load(backup);
                if (Hash(original.Original) != e.Undo.BeforeHash) throw new IOException("백업의 내용이 원본과 다릅니다. " + e.Relative);
                e.After = original.Original;
            }
            e.Review.Title = "파일 변경 되돌리기";
            e.Review.Before = current.Content;
            e.Review.IsCommand = remove;
            e.Review.After = remove ? "마루가 생성한 파일을 백업한 후 제거합니다.\r\n" + e.Path : original.Content;
            e.Success = "되돌리기 완료. " + e.Relative + (remove ? " (생성 취소)" : " (원본과 일치)");
        }
    }
}
