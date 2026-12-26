using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Maru
{
    internal static partial class WebTools
    {
        private static string Digest(string value)
        {
            using (var sha = new SHA256CryptoServiceProvider())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }

        // Only a digest of the exact final URL may authorize sending If-Range,
        // never a different redirect target. Do not persist query strings.
        internal sealed class DownloadPart : IDisposable
        {
            private const int SlotSize = 8192;
            private const long Block = 32L * 1048576;
            private readonly byte[] buffer = new byte[65536];
            private readonly Workspace work;
            private readonly string folder, format, relative, sourceHash, url, sha256, record;
            private readonly byte[] key;
            private readonly DownloadControl control;
            private FileStream data, state;
            private string part, id, tag, resource;
            private long total = -1, version, checkedBytes, nextCheck;
            private byte[] chain = new byte[0];
            private bool ownsState, ownsData, saved;
            internal long ResumedFrom { get; private set; }
            internal long Bytes { get { return data.Position; } }

            internal DownloadPart(Workspace workspace, DownloadControl ui, string destination, Uri source, string expected, CancellationToken token)
            {
                work = workspace;
                control = ui;
                relative = destination;
                sourceHash = Digest(source.AbsoluteUri);
                url = source.Query == "" && source.AbsoluteUri.Length <= 2048 ? source.AbsoluteUri : "";
                sha256 = expected;
                string target = NewPath(work, relative);
                folder = Path.GetDirectoryName(target);
                Directory.CreateDirectory(folder);
                Workspace.CheckRoot(folder);
                var fs = new StringBuilder(64);
                string root = Path.GetPathRoot(target).TrimEnd('\\') + "\\";
                if (!GetVolumeInformation(root, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, fs, fs.Capacity))
                    throw DiskFailure();
                format = fs.ToString();
                string local = folder;
                if (Path.IsPathRooted(ui.Account)) {
                    Workspace.CheckRoot(ui.Account);
                    local = Directory.CreateDirectory(Path.Combine(ui.Account, "Downloads")).FullName;
                    Workspace.CheckRoot(local);
                }
                string stamp = Digest(ui.Scope + "\0" + target.ToUpperInvariant() + "\0" + source.AbsoluteUri + "\0" + expected);
                record = Path.Combine(local, Prefix(ui) + stamp.Substring(0, 32) + ".resume");
                key = Entropy(ui, record);
                try {
                    if (File.Exists(record)) {
                        state = OpenPart(record, false);
                        Recover(token);
                    }
                    else {
                        string name = ".maru-" + Guid.NewGuid().ToString("N") + ".part";
                        part = Path.Combine(Path.GetDirectoryName(relative), name);
                        data = OpenPart(NewPath(work, part), true);
                        ownsData = true;
                        id = Identity(data);
                    }
                } catch { Dispose(); throw; }
            }

            private static long NextBlock(long position)
            {
                return position == 0 ? 1048576 : (position / Block + 1) * Block;
            }

            // Hash each fixed segment with the preceding digest. This bounds
            // recovery metadata and avoids rehashing gigabytes per checkpoint.
            private byte[] Segment(long end, CancellationToken token)
            {
                data.Position = checkedBytes;
                using (var sha = new SHA256CryptoServiceProvider()) {
                    sha.TransformBlock(chain, 0, chain.Length, null, 0);
                    while (data.Position < end) {
                        token.ThrowIfCancellationRequested();
                        int read = data.Read(buffer, 0, (int)Math.Min(buffer.Length, end - data.Position));
                        if (read == 0) throw new EndOfStreamException();
                        sha.TransformBlock(buffer, 0, read, null, 0);
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    return sha.Hash;
                }
            }

            private byte[] CheckPrefix(long end, CancellationToken token)
            {
                while (NextBlock(checkedBytes) <= end) {
                    long next = NextBlock(checkedBytes);
                    chain = Segment(next, token);
                    checkedBytes = next;
                }
                return end == checkedBytes ? chain : Segment(end, token);
            }

            private static string Prefix(DownloadControl ui) { return ".maru-" + Digest(ui.Scope).Substring(0, 16) + "-"; }

            private static byte[] Entropy(DownloadControl ui, string record)
            {
                return Encoding.UTF8.GetBytes(ui.Scope + "\0" + Path.GetFileName(record));
            }

            internal static string Pending(DownloadControl ui)
            {
                var pending = new System.Collections.Generic.List<object>();
                if (Path.IsPathRooted(ui.Account)) {
                    string local = Path.Combine(ui.Account, "Downloads");
                    if (Directory.Exists(local)) {
                        Workspace.CheckRoot(local);
                        var scratch = new byte[SlotSize];
                        foreach (string record in Directory.EnumerateFiles(local, Prefix(ui) + "*.resume").Take(100)) {
                            try {
                                if ((File.GetAttributes(record) & FileAttributes.ReparsePoint) != 0) continue;
                                using (var state = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                                    var entry = Latest(state, scratch, Entropy(ui, record));
                                    if (entry == null || entry.Number("length") <= 0 || entry.Text("manifest") != Identity(state)) continue;
                                    pending.Add(new { url = entry.Text("url"), path = entry.Text("path"), sha256 = entry.Text("sha256"),
                                        sourceHash = entry.Text("sourceHash"), bytes = entry.Number("length"), total = entry.Number("total") });
                                }
                            } catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                return Json.Encode(new { pending });
            }

            private static System.Collections.Generic.Dictionary<string, object> Latest(FileStream state, byte[] buffer, byte[] key)
            {
                if (state.Length > 2 * SlotSize) return null;
                System.Collections.Generic.Dictionary<string, object> info = null;
                for (int slot = 0; slot < 2; slot++) {
                    state.Position = slot * SlotSize;
                    int count = state.Read(buffer, 0, SlotSize);
                    if (count < 4) continue;
                    int n = BitConverter.ToInt32(buffer, 0);
                    if (n < 1 || n > count - 4) continue;
                    try {
                        byte[] clear = ProtectedData.Unprotect(buffer.Skip(4).Take(n).ToArray(), key, DataProtectionScope.CurrentUser);
                        var entry = Json.Parse(Encoding.UTF8.GetString(clear));
                        if (info == null || entry.Number("version") > info.Number("version")) info = entry;
                    } catch (CryptographicException) { }
                }
                return info;
            }

            private void Recover(CancellationToken token)
            {
                control.Phase("저장된 조각 확인");
                var invalid = new InvalidDataException("다운로드 조각이나 재개 정보가 변경됐습니다. 다른 저장 이름을 사용하세요.");
                var info = Latest(state, buffer, key);
                if (info == null || info.Text("manifest") != Identity(state) ||
                    !Regex.IsMatch(info.Text("name"), @"^\.maru-[a-f0-9]{32}\.part\z")) throw invalid;
                version = info.Number("version");
                part = Path.Combine(Path.GetDirectoryName(relative), info.Text("name"));
                data = OpenPart(work.Resolve(part), false);
                id = Identity(data);
                tag = info.Text("tag");
                resource = info.Text("resource");
                total = info.Number("total");
                long length = info.Number("length");
                if (id != info.Text("id") || !Strong(tag) || length < 0 || data.Length < length ||
                    data.Length > FileLimit || total > FileLimit || (total >= 0 && length > total)) throw invalid;
                byte[] actual = CheckPrefix(length, token);
                if (Convert.ToBase64String(actual) != info.Text("digest")) throw invalid;
                // After a crash only the protected prefix is eligible for resume.
                if (data.Length > length) data.SetLength(length);
                data.Position = length;
                ownsData = ownsState = true;
                control.Progress(length);
            }

            // Alternate protected records so an interrupted checkpoint leaves
            // the previous committed prefix available after an abrupt shutdown.
            private void Checkpoint()
            {
                if (state == null) {
                    Workspace.CheckRoot(Path.GetDirectoryName(record));
                    state = OpenPart(record, true);
                    ownsState = true;
                }
                long length = data.Position;
                data.Flush(true);
                byte[] digest = CheckPrefix(length, CancellationToken.None);
                version++;
                string content = Json.Encode(new { version, name = Path.GetFileName(part), id, manifest = Identity(state),
                    tag, resource, total, length, url, path = relative, sha256, sourceHash, digest = Convert.ToBase64String(digest) });
                byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(content), key, DataProtectionScope.CurrentUser);
                if (cipher.Length > SlotSize - 4) throw new IOException("재개 정보가 너무 깁니다.");
                state.Position = ((version - 1) % 2) * SlotSize;
                state.Write(BitConverter.GetBytes(cipher.Length), 0, 4);
                state.Write(cipher, 0, cipher.Length);
                state.Flush(true);
            }

            private static bool Strong(string value)
            {
                return value != null && value.Length <= 512 && Regex.IsMatch(value, @"^""[!#-~]*""\z");
            }

            internal string Request(Uri url)
            {
                control.Phase("서버 연결");
                if (Bytes == 0 || !Strong(tag) || resource != Digest(url.AbsoluteUri)) return "";
                return "Range: bytes=" + Bytes.ToString(CultureInfo.InvariantCulture) + "-\r\nIf-Range: " + tag + "\r\n";
            }

            private void Space(long requested, long current)
            {
                long available;
                if (!GetDiskFreeSpaceEx(folder.TrimEnd('\\') + "\\", out available, IntPtr.Zero, IntPtr.Zero))
                    throw DiskFailure();
                CheckDownloadSpace(requested, current, available, format);
                nextCheck = current + 1048576;
            }

            internal bool Begin(Uri url, string status, long length, string etag, string range, bool requested)
            {
                if (status == "200") {
                    if (range != null) throw new InvalidDataException("전체 응답에 잘못된 범위가 있습니다.");
                    Space(Math.Max(0, length), Bytes);
                    data.SetLength(0);
                    checkedBytes = 0;
                    chain = new byte[0];
                    tag = Strong(etag) ? etag : null;
                    resource = Digest(url.AbsoluteUri);
                    total = length;
                    ResumedFrom = 0;
                    if (tag != null) Checkpoint();
                } else {
                    var invalid = new InvalidDataException("서버 원본 또는 응답 범위가 달라 조각을 합치지 않았습니다.");
                    if (!requested || etag != tag || range == null) throw invalid;
                    ResumedFrom = Bytes;
                    if (status == "416") {
                        if (range != "bytes */" + Bytes.ToString(CultureInfo.InvariantCulture) ||
                            (total >= 0 && total != Bytes)) throw invalid;
                        total = Bytes;
                        return false;
                    }
                    Match match = Regex.Match(range, @"^bytes ([0-9]{1,10})-([0-9]{1,10})/([0-9]{1,10})\z");
                    if (!match.Success) throw invalid;
                    long start = Int64.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    long end = Int64.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                    long size = Int64.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                    if (start != Bytes || size <= start || end != size - 1 ||
                        (total >= 0 && size != total) || (length >= 0 && size - start != length)) throw invalid;
                    Space(size, start);
                    total = size;
                }
                control.Receiving(Bytes, total);
                return true;
            }

            internal void Write(byte[] bytes, int count)
            {
                long end = Bytes + count;
                if (total >= 0 && end > total) throw new InvalidDataException("예상 크기를 초과했습니다.");
                if (end >= nextCheck || total < 0 && end == count)
                    Space(Math.Max(end, total), Bytes);
                if (total < 0 && end == FileLimit) Space(end, Bytes);
                data.Write(bytes, 0, count);
                control.Progress(end);
                if (tag != null && end >= NextBlock(checkedBytes)) Checkpoint();
            }

            internal void Pausing()
            {
                if (tag == null || data.Length == 0) return;
                data.Position = data.Length;
                Checkpoint();
            }

            internal string Hash(CancellationToken token)
            {
                if (Bytes == 0 || (total >= 0 && total != Bytes) || Bytes != data.Length)
                    throw new EndOfStreamException("다운로드 파일 크기가 일치하지 않습니다.");
                control.Phase("전체 SHA-256 확인");
                data.Flush(true);
                data.Position = 0;
                try {
                    using (var sha = new SHA256CryptoServiceProvider()) {
                        int read;
                        while ((read = data.Read(buffer, 0, buffer.Length)) != 0) {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, read, null, 0);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        return BitConverter.ToString(sha.Hash).Replace("-", "");
                    }
                } finally { data.Position = data.Length; }
            }

            internal bool Save(CancellationToken token)
            {
                if (Identity(data) != id) throw new IOException("다운로드 조각이 변경되었습니다.");
                string target = NewPath(work, relative);
                string path = work.Resolve(part);
                control.Commit(token);
                bool zone = MarkInternetZone(path);
                Publish(data, target);
                saved = true;
                return zone;
            }

            internal void Discard() { tag = null; }

            public void Dispose()
            {
                try {
                    if (ownsData && !saved) {
                        if (!control.Discarded && tag != null && data.Length > 0) {
                            data.Position = data.Length;
                            try { Checkpoint(); }
                            finally { ownsState = false; }
                        } else RemovePart(data);
                    }
                } finally {
                    try {
                        if (data != null) data.Dispose();
                    } finally {
                        try { if (ownsState) RemovePart(state); }
                        finally { if (state != null) state.Dispose(); }
                    }
                }
            }
        }
    }
}

