using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal sealed class ImageBatchRecord
    {
        public string Folder { get; set; }
        public string[] Paths { get; set; }
        public List<ImageLabel> Rows { get; set; }
    }

    internal sealed class ImageLabel
    {
        public string Path { get; set; }
        public string Serial { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string Status { get; set; }
        public string Note { get; set; }
    }

    internal sealed class ProjectImages
    {
        internal sealed class Preview
        {
            internal string CallId, Text;
            internal ChatImage Image;
            internal bool IsBatch;
        }

        private const int BatchLimit = 2000, PageSize = 20;
        // Decode at most one large project photo at a time, even with three active chats.
        private static readonly SemaphoreSlim Decoder = new SemaphoreSlim(1, 1);
        private static readonly Regex WorkbookWord = new Regex(@"엑셀|\bexcel(?![a-z0-9_])|\.xlsx(?![a-z0-9_])", RegexOptions.IgnoreCase);
        private static readonly Regex WorkbookAction = new Regex(
            @"저장|생성|만들|정리|내보내|내보내기|출력|작성|변환|\b(?:export|save|write|create|generate)\b",
            RegexOptions.IgnoreCase);
        private static readonly Regex NoWorkbook = new Regex(
            @"요청\s*(?:시|할\s*때|하면)|경우에만|지\s*(?:마|말|않)|필요[가도는]?\s*없|빼\s*줘|금지|없[이어]|말고|나중에|" +
            @"취소|보류|중지|그만|됐어|안\s*(?:만들|저장|생성|내보내|해|하|할|써|줘)|" +
            @"방법|만드는\s*법|어떻게|가능(?:한지|할까|해|한가)|수\s*있(?:어|나|니|는지|을까)|" +
            @"\b(?:not|without|never|unless|only if|how to|don['’]?t|cancel|skip|stop)\b",
            RegexOptions.IgnoreCase);
        private static readonly Regex CancelExport = new Regex(
            @"^(?:아니\s*)?(?:파일[은을]?\s*)?(?:저장[은을]?\s*|내보내기[는를]?\s*)?(?:취소|보류|그만|하지\s*마|만들지\s*마)|" +
            @"^(?:cancel|skip|stop)\s+(?:the\s+)?(?:export|save)\b|^(?:don['’]?t|do not)\s+(?:save|export)\b",
            RegexOptions.IgnoreCase);

        private readonly Workspace workspace;
        private readonly ChatRecord history;
        private string shown;
        internal Preview Current { get; private set; }
        private ImageBatchRecord Batch { get { return history.ImageBatch; } }

        internal ProjectImages(Workspace workspace, ChatRecord history)
        {
            this.workspace = workspace;
            this.history = history;
        }

        internal static bool CanPreview(string name)
        {
            return name == "view_image" || name == "image_batch_start" || name == "image_batch_next";
        }

        internal static bool IsReader(string name) { return CanPreview(name) || name == "image_batch_results"; }
        internal void ReleaseImage() { Current = null; }

        // Only the typed prompt and accepted steering notes can change this turn's export permission.
        internal static bool WorkbookRequested(string message, bool requested = false)
        {
            foreach (string clause in Regex.Split(message ?? "", @"[\r\n!?;,。！？]+|\.(?!xlsx(?![a-z0-9_]))", RegexOptions.IgnoreCase)) {
                if (CancelExport.IsMatch(clause.Trim())) return false;
                if (!WorkbookWord.IsMatch(clause)) continue;
                if (NoWorkbook.IsMatch(clause)) return false;
                if (WorkbookAction.IsMatch(clause)) requested = true;
            }
            return requested;
        }

        internal string ModelProgress {
            get {
                if (Batch == null) return "";
                return " A photo batch in this chat has " + Batch.Rows.Count + " of " + Batch.Paths.Length +
                    " saved rows. When the latest user request asks to continue that batch, use image_batch_next with empty fields to reopen the pending photo, " +
                    "or submit the result for the photo currently shown. Use image_batch_results for saved rows.";
            }
        }

        internal async Task<string> Run(string name, Obj args, string id, CancellationToken cancel)
        {
            if (name == "image_batch_results") return Results(args);
            if (Current != null)
                throw new InvalidOperationException("모델 응답 한 번에 사진 한 장씩 열 수 있습니다. 다음 응답에서 계속하세요.");
            if (name == "view_image") {
                string path = args.Require("path");
                return await View(path, id, null, cancel);
            }
            if (name == "image_batch_start") {
                string relative = args.Require("path");
                string folder = workspace.Resolve(relative);
                string canonical = folder.Substring(workspace.Root.TrimEnd('\\').Length).TrimStart('\\');
                if (Batch == null || !String.Equals(Batch.Folder, canonical, StringComparison.OrdinalIgnoreCase)) {
                    if (Batch != null && Batch.Rows.Count < Batch.Paths.Length)
                        throw new InvalidOperationException("이 대화에서 다른 폴더를 판독 중입니다. 다른 폴더는 새 대화에서 시작하세요.");
                    string[] paths = await Task.Run(() => ListPaths(folder, canonical, cancel), cancel);
                    cancel.ThrowIfCancellationRequested();
                    history.ImageBatch = new ImageBatchRecord { Folder = canonical, Paths = paths, Rows = new List<ImageLabel>() };
                }
            } else {
                RequireBatch();
                string path = args.Text("path");
                if (path != "") Record(args, path);
            }
            shown = null;
            while (Batch.Rows.Count < Batch.Paths.Length) {
                cancel.ThrowIfCancellationRequested();
                string path = Batch.Paths[Batch.Rows.Count];
                try {
                    string receipt = await View(path, id, Batch, cancel);
                    shown = path;
                    return receipt;
                } catch (Exception e) {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException)) throw;
                    Batch.Rows.Add(new ImageLabel { Path = path, Status = "file_error",
                        Note = "사진을 열 수 없습니다. 파일 형식, 크기 및 접근 권한을 확인하세요." });
                }
            }
            var duplicates = DuplicateSerials(Batch.Rows);
            return Json.Encode(new { state = "complete", total = Batch.Paths.Length, saved = Batch.Rows.Count,
                read = Batch.Rows.Count(row => row.Status == "read"), review = Batch.Rows.Count(row => row.Status == "unclear"),
                missing_serial = Batch.Rows.Count(row => row.Status == "no_serial"), errors = Batch.Rows.Count(row => row.Status == "file_error"),
                duplicates = Batch.Rows.Count(row => IsDuplicate(row, duplicates)) });
        }

        private string[] ListPaths(string folder, string canonical, CancellationToken cancel)
        {
            var paths = new List<string>();
            foreach (string file in Directory.EnumerateFiles(folder)) {
                cancel.ThrowIfCancellationRequested();
                if (!ChatImage.IsSupportedFile(file)) continue;
                if (paths.Count == BatchLimit) throw new IOException("사진 폴더를 한 번에 " + BatchLimit + "장 이하로 나눠 주세요.");
                paths.Add(Path.Combine(canonical, Path.GetFileName(file)));
            }
            if (paths.Count == 0) throw new IOException("선택한 폴더에 JPG, JPEG 또는 PNG 파일이 없습니다.");
            return paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private async Task<string> View(string path, string id, ImageBatchRecord batch, CancellationToken cancel)
        {
            await Decoder.WaitAsync(cancel);
            ChatImage image;
            try {
                image = await Task.Run(() => ChatImage.FromFile(workspace.SavedFile(path), true), cancel);
            } finally { Decoder.Release(); }
            cancel.ThrowIfCancellationRequested();
            string receipt = Json.Encode(new { state = "image", path, width = image.Width, height = image.Height,
                saved = batch == null ? 0 : batch.Rows.Count, total = batch == null ? 0 : batch.Paths.Length });
            Current = new Preview { CallId = id, Text = receipt, Image = image, IsBatch = batch != null };
            return receipt;
        }

        private void RequireBatch()
        {
            if (Batch == null) throw new InvalidOperationException("이 대화에 저장된 사진 판독 작업이 없습니다.");
        }

        private void Record(Obj args, string path)
        {
            if (!String.Equals(shown, path, StringComparison.Ordinal) ||
                Batch.Rows.Count >= Batch.Paths.Length || Batch.Paths[Batch.Rows.Count] != path)
                throw new InvalidDataException("현재 대기 중인 사진 경로를 그대로 제출하세요. 이미지가 없으면 빈 path로 다시 여세요.");
            string state = args.Require("status");
            if (state != "read" && state != "unclear" && state != "no_serial")
                throw new InvalidDataException("판독 상태는 read, unclear 또는 no_serial입니다.");
            string serial = LabelText(args, "serial", 160);
            if (state == "read" && serial.Length == 0 || state != "read" && serial.Length != 0)
                throw new InvalidDataException("확인한 시리얼 번호만 입력하세요. 판독 불가 또는 번호 없음은 serial을 비워 주세요.");
            Batch.Rows.Add(new ImageLabel { Path = path, Status = state, Serial = serial,
                Manufacturer = LabelText(args, "manufacturer", 160), Model = LabelText(args, "model", 160),
                Note = LabelText(args, "note", 320) });
        }

        private static string LabelText(Obj args, string key, int limit)
        {
            string value = args.Text(key).Trim();
            if (value.Length > limit) throw new InvalidDataException(key + " 항목이 너무 깁니다.");
            try { System.Xml.XmlConvert.VerifyXmlChars(value); }
            catch (System.Xml.XmlException) { throw new InvalidDataException(key + " 항목에 저장할 수 없는 문자가 있습니다."); }
            return value;
        }

        internal static HashSet<string> DuplicateSerials(IEnumerable<ImageLabel> rows)
        {
            return new HashSet<string>(rows.Where(r => !String.IsNullOrEmpty(r.Serial)).GroupBy(r => r.Serial, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsDuplicate(ImageLabel row, HashSet<string> serials) { return serials.Contains(row.Serial ?? ""); }

        private string Results(Obj args)
        {
            RequireBatch();
            long offset = args.Number("offset", -1);
            if (offset < 0 || offset > Batch.Rows.Count) throw new InvalidDataException("offset은 0 또는 결과의 next를 입력하세요.");
            // Bound pages by characters as well as row count so a small context can page long labels.
            var rows = new List<object>();
            var duplicates = DuplicateSerials(Batch.Rows);
            int length = 0;
            for (int i = (int)offset; i < Batch.Rows.Count && rows.Count < PageSize; i++) {
                var row = Batch.Rows[i];
                var result = new { path = row.Path, serial = row.Serial, manufacturer = row.Manufacturer,
                    model = row.Model, status = row.Status, note = row.Note, duplicate = IsDuplicate(row, duplicates) };
                length += Json.Encode(result).Length;
                if (length > 3200 && rows.Count != 0) break;
                rows.Add(result);
            }
            int next = (int)offset + rows.Count;
            return Json.Encode(new { rows, saved = Batch.Rows.Count, total = Batch.Paths.Length, next = next < Batch.Rows.Count ? next : -1 });
        }

        internal async Task<string> Export(Obj args, CancellationToken cancel, Action<FileChangeEvidence> prepared, Action beforeEffect)
        {
            RequireBatch();
            if (Batch.Rows.Count == 0) throw new InvalidOperationException("엑셀로 저장할 판독 결과가 없습니다.");
            return await workspace.SaveImageWorkbook(args, Batch, cancel, prepared, beforeEffect);
        }
    }
}
