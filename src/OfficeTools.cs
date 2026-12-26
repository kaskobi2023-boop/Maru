using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // No Office automation, shell association invocation, document text or link targets.
    internal static partial class OfficeTools
    {
        private const int MaxBytes = 128 * 1024 * 1024;
        private static readonly string[] Extensions = { ".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx", ".pptm" };

        internal static bool IsDocument(string path)
        {
            return Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        internal static bool IsTool(string name)
        {
            return name == "office_inspect" || name == "office_copy" || name == "office_compare";
        }

        private sealed class Budget
        {
            private readonly Stopwatch elapsed = Stopwatch.StartNew();
            private readonly CancellationToken cancel;
            internal Budget(CancellationToken cancel) { this.cancel = cancel; }
            internal void Check()
            {
                cancel.ThrowIfCancellationRequested();
                if (elapsed.Elapsed.TotalSeconds > 60) throw new TimeoutException("문서 검사 제한 시간 60초를 초과했습니다. 검증 미완료.");
            }
        }

        private sealed class Inspection
        {
            internal string Extension, Hash, Container = "unknown", Format, Main, Structure = "unverified", Encryption = "unknown";
            internal bool SharedOrLocked, SharedPath, Macro, Signed, MissingRoot, Strict;
            internal int External;
            internal long Bytes;
            internal readonly Dictionary<string, long> Counts = new Dictionary<string, long>();
            internal readonly List<string> Issues = new List<string>();
            internal void Issue(string message)
            {
                if (Issues.Count < 8 && !Issues.Contains(message)) Issues.Add(message);
            }
            internal bool Mismatch { get { return Format != null && Format != Extension; } }
            internal bool CanRebuild { get { return MissingRoot && !Signed && !Macro && Issues.Count == 0 && Structure == "missingRoot"; } }
            internal bool CanRename { get { return Mismatch && Structure == "checked" && !Macro; } }
            internal object Report()
            {
                return new {
                    extension = Extension, detectedExtension = Format, extensionMatches = Format == null ? (bool?)null : !Mismatch,
                    bytes = Bytes, sha256 = Hash, container = Container, structure = Structure, encryption = Encryption,
                    sharedPath = SharedPath, exclusiveReadBlocked = SharedOrLocked, issues = Issues,
                    externalLinksObserved = External, macroPartObserved = Macro, signaturePartObserved = Signed,
                    observedCounts = Counts, availableRepair = CanRebuild ? "restoreRootRelationship" : CanRename ? "correctExtension" : null,
                    officeReopenVerified = false,
                    next = Container == "OLE" ? "암호·권한 확인 후 복사본에서 해당 Office의 열기 및 복구를 검토하세요. 바이너리 내용은 미검증입니다." :
                        "기본 구조 검사만 수행합니다. 실제 Office 재열기와 원래 증상은 별도 확인하세요."
                };
            }
        }

        private static bool Network(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network;
        }

        private static string Destination(Workspace work, string relative)
        {
            string path = work.Resolve(relative);
            if (!IsDocument(relative) || File.Exists(path) || Directory.Exists(path) || Network(path) || !Directory.Exists(Path.GetDirectoryName(path)))
                throw new IOException("작업 폴더 안의 기존 로컬 폴더에 새 Office 문서 이름을 지정하세요.");
            return path;
        }

        private static string Association(string ext)
        {
            try {
                string progId = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" +
                    ext + @"\UserChoice", "ProgId", null) as string ?? Registry.GetValue(@"HKEY_CLASSES_ROOT\" + ext, "", null) as string;
                return progId != null && progId.Length < 100 && progId.All(c => Char.IsLetterOrDigit(c) || c == '.' || c == '-') ? progId : null;
            } catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            catch (IOException) { return null; }
        }

        internal static async Task<string> Run(string name, Obj args, Workspace work, CancellationToken cancel, Action beforeEffect)
        {
            cancel.ThrowIfCancellationRequested();
            if (!IsTool(name)) throw new InvalidDataException("지원하지 않는 Office 작업입니다.");
            string source = args.Require("path");
            if (!IsDocument(source)) throw new InvalidDataException("지원하는 Office 문서를 지정하세요.");
            string destination = name == "office_copy" ? args.Require("destination") : null;
            bool repair = false;
            if (destination != null) {
                if (args.ContainsKey("repair") && !(args.Value("repair") is bool)) throw new InvalidDataException("repair는 true 또는 false입니다.");
                repair = args.Value("repair") is bool && (bool)args.Value("repair");
                string input = work.DocumentPath(source), output = Destination(work, destination);
                if (beforeEffect != null) beforeEffect();
                if (!work.ReviewTool(new Review {
                    Title = repair ? "Office 복구본 생성" : "Office 작업 사본 생성", Path = output, Reason = args.Text("reason"), IsCommand = true,
                    After = "원본 보존  " + input + "\r\n" + (repair ? "누락된 시작 관계 복원 또는 확장자 교정" : "동일한 파일 복사") +
                        "\r\n새 파일로 저장 후 구조 재검사 · 매크로와 외부 링크 실행 안 함"
                })) return "사용자가 거절했습니다. 같은 작업을 다시 시도하거나 다른 방법으로 실행하지 마세요.";
            }
            return await Task.Run(() => {
                var budget = new Budget(cancel);
                string input = work.DocumentPath(source);
                if (!IsDocument(input)) throw new InvalidDataException("Office 문서만 검사합니다.");
                if (destination != null) return Copy(work, source, destination, repair, budget, beforeEffect);
                Inspection original = Inspect(input, budget);
                if (name == "office_inspect") return Json.Encode(new {
                    original = original.Report(), associationProgId = Association(original.Extension), installationTool = "patch_inventory"
                });
                string second = work.Resolve(args.Require("recovered"));
                if (!IsDocument(second) || String.Equals(second, input, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("작업 폴더 안의 별도 복구본을 지정하세요.");
                Inspection other = Inspect(second, budget);
                return Json.Encode(new {
                    original = original.Report(), recovered = other.Report(), comparison = Compare(original, other),
                    reopened = other.Structure == "checked", officeReopenVerified = false
                });
            }, cancel);
        }

        private static object Compare(Inspection original, Inspection copy)
        {
            var losses = new Dictionary<string, long>();
            bool comparable = original.Main != null && original.Main == copy.Main && original.Counts.Count > 0 &&
                (original.Structure == "checked" || original.Structure == "missingRoot") && copy.Structure == "checked";
            foreach (var pair in original.Counts) {
                long after;
                if (original.Main == copy.Main && copy.Counts.TryGetValue(pair.Key, out after) && pair.Value > after)
                    losses[pair.Key] = pair.Value - after;
            }
            return new {
                comparable, observedLosses = losses, identicalBytes = original.Hash != null && original.Hash == copy.Hash,
                warning = losses.Count != 0 ? "관찰 수치 감소, 내용 손실 가능성이 있습니다. 부분 집계 여부를 확인하세요." :
                    comparable ? "집계 수치만 비교했습니다. 개별 내용 보존 여부는 미확인입니다." : "비교 기준 부족 또는 부분 검사로 내용 보존 여부 미확인",
                originalPathRetested = false
            };
        }

        private static Inspection Inspect(string path, Budget budget)
        {
            var result = new Inspection { Extension = Path.GetExtension(path).ToLowerInvariant(), SharedPath = Network(path) };
            try {
                try { using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException error) {
                    if (!Sharing(error)) throw;
                    result.SharedOrLocked = true;
                }
                using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    result.Bytes = file.Length;
                    if (file.Length > MaxBytes) {
                        result.Issue("128 MiB 초과로 내용과 해시 미검사");
                        return result;
                    }
                    result.Hash = Digest(file, budget);
                    file.Position = 0;
                    byte[] head = new BinaryReader(file).ReadBytes(8);
                    if (head.SequenceEqual(new byte[] { 208, 207, 17, 224, 161, 177, 26, 225 })) {
                        result.Container = "OLE";
                        InspectCompound(file, result, budget);
                    } else if (head.Length >= 4 && head[0] == 'P' && head[1] == 'K') {
                        result.Container = "ZIP";
                        InspectPackage(file, result, budget);
                    } else result.Issue("Office 형식을 확인하지 못했습니다. 암호화·정책 적용 가능성 미확인");
                }
            } catch (UnauthorizedAccessException) { result.Issue("읽기 권한 또는 정책 확인 필요"); }
            catch (IOException error) {
                if (!Sharing(error)) throw;
                result.SharedOrLocked = true;
                result.Issue("파일 점유로 읽기 제한, 강제 해제 안 함");
            } catch (InvalidDataException) { result.Issue("구조 또는 검사 한도 확인 필요, 손상 여부 미확정"); }
            return result;
        }

        private static bool Sharing(IOException error)
        {
            int code = error.HResult & 65535;
            return code == 32 || code == 33;
        }

        private static string Digest(Stream file, Budget budget)
        {
            file.Position = 0;
            using (var sha = SHA256.Create()) {
                byte[] buffer = new byte[65536];
                int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) != 0) {
                    budget.Check();
                    sha.TransformBlock(buffer, 0, n, buffer, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        private static string Copy(Workspace work, string source, string destination, bool repair, Budget budget, Action beforeEffect)
        {
            string path = work.DocumentPath(source);
            Inspection original = Inspect(path, budget);
            if (original.Hash == null || original.Container == "unknown")
                throw new IOException("원본 형식·잠금·권한 또는 크기 제한을 확인하세요. 사본을 만들지 않았습니다.");
            if (repair && !original.CanRebuild && !original.CanRename) throw new InvalidDataException("자동 구조 복구 대상이 아닙니다. 필요하면 동일한 작업 사본에서 Office 열기 및 복구를 검토하세요.");
            if (!String.Equals(Path.GetExtension(destination), repair ? original.Format : original.Extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("사본의 확장자가 예상 형식과 다릅니다.");
            string part = Path.Combine(Path.GetDirectoryName(destination), ".office-" + Guid.NewGuid().ToString("N") + Path.GetExtension(destination));
            bool owned = false;
            try {
                if (beforeEffect != null) beforeEffect();
                budget.Check();
                Destination(work, destination);
                using (var input = File.Open(work.DocumentPath(source), FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    if (input.Length != original.Bytes || Digest(input, budget) != original.Hash) throw new IOException("복사 직전 원본이 바뀌었습니다.");
                    using (var output = File.Open(Destination(work, part), FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                        owned = true;
                        input.Position = 0;
                        if (repair && original.CanRebuild) RestoreRoot(input, output, original, budget);
                        else Transfer(input, output, original.Bytes, budget);
                    }
                    PreserveZone(path, work.Resolve(part));
                    Inspection copy = Inspect(work.Resolve(part), budget);
                    bool rebuilt = repair && original.CanRebuild;
                    if (copy.Hash == null || (rebuilt ? copy.Structure != "checked" || copy.Main != original.Main : copy.Hash != original.Hash))
                        throw new IOException("저장 후 다시 읽은 사본의 검증에 실패했습니다.");
                    string after = Digest(input, budget);
                    if (after != original.Hash) throw new IOException("원본 해시가 변경되어 작업을 중단했습니다.");
                    if (beforeEffect != null) beforeEffect();
                    budget.Check();
                    File.Move(work.Resolve(part), Destination(work, destination));
                    owned = false;
                    return Json.Encode(new {
                        path = destination, sha256 = copy.Hash, beforeHash = original.Hash, afterHash = after, originalUnchanged = true,
                        action = repair ? (rebuilt ? "restoreRootRelationship" : "correctExtension") : "copy",
                        recovered = copy.Report(), comparison = Compare(original, copy), reopened = copy.Structure == "checked",
                        officeReopenVerified = false, sourceSharedPath = original.SharedPath
                    });
                }
            } finally {
                if (owned) File.Delete(work.Resolve(part));
            }
        }

        private static void Transfer(Stream input, Stream output, long expected, Budget budget)
        {
            byte[] buffer = new byte[65536];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) != 0) {
                budget.Check();
                expected -= n;
                if (expected < 0) throw new InvalidDataException();
                output.Write(buffer, 0, n);
            }
            if (expected != 0) throw new InvalidDataException();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint attributes, IntPtr template);

        // Keep Protected View provenance even when rebuilding ZIP entries. Never return the stream's URL.
        private static void PreserveZone(string input, string output)
        {
            const string zone = ":Zone.Identifier";
            using (var source = CreateFile(input + zone, 0x80000000, 1, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                if (source.IsInvalid) {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 2) return;
                    throw new IOException("원본 보안 영역을 확인하지 못했습니다.");
                }
                using (var file = new FileStream(source, FileAccess.Read))
                using (var target = CreateFile(output + zone, 0x40000000, 0, IntPtr.Zero, 1, 0, IntPtr.Zero)) {
                    if (target.IsInvalid || file.Length > 65536) throw new IOException("보안 영역을 유지할 수 없습니다.");
                    using (var sink = new FileStream(target, FileAccess.Write)) file.CopyTo(sink);
                }
            }
        }
    }
}
