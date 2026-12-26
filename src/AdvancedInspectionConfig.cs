using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static partial class AdvancedInspection
    {
        // Keep only names and hashes in memory. The result includes changed names but never the hashes.
        private sealed class Snapshot
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal readonly DateTime Utc = DateTime.UtcNow;
            internal readonly Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal string Section, Target, Content;
            internal bool Exists;
        }

        private static readonly List<Snapshot> Snapshots = new List<Snapshot>();

        private static Snapshot GetBaseline(string id, string section, string target)
        {
            lock (Snapshots) {
                Snapshots.RemoveAll(item => item.Utc < DateTime.UtcNow.AddMinutes(-30));
                Snapshot itemFound = Snapshots.Find(item => item.Id == id && item.Section == section &&
                    String.Equals(item.Target, target, StringComparison.OrdinalIgnoreCase));
                if (itemFound == null)
                    throw new ArgumentException("같은 대상의 비교 기준이 없거나 만료되었습니다. baseline을 비워 새로 기록하세요.");
                return itemFound;
            }
        }

        private static object Compare(string section, string query, string path, Obj args, int offset, CancellationToken cancel)
        {
            if (section != "file" && section != "registry32" && section != "registry64")
                throw new ArgumentException("file, registry32, registry64 중 하나를 선택하세요.");
            string baseline = args.Text("baseline");
            if (!(args.Value("baseline") is string) || (baseline.Length == 0 && offset != 0) ||
                baseline.Length > 32 || String.IsNullOrWhiteSpace(query))
                throw new ArgumentException("비교 대상과 baseline, offset을 확인하세요.");
            bool file = section == "file";
            var current = new Snapshot { Section = section, Target = file ? path : query.TrimEnd('\\') };
            var before = baseline.Length == 0 ? null : GetBaseline(baseline, section, current.Target);
            using (var sha = SHA256.Create()) {
                if (file) FileSnapshot(current, sha, cancel);
                else RegistrySnapshot(current, sha, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            if (before == null) {
                lock (Snapshots) {
                    Snapshots.RemoveAll(item => item.Utc < DateTime.UtcNow.AddMinutes(-30));
                    if (Snapshots.Count >= 16) Snapshots.RemoveAt(0);
                    Snapshots.Add(current);
                }
                return new { section, baseline = current.Id, exists = current.Exists, count = current.Fields.Count,
                    capturedUtc = current.Utc.ToString("o"), expiresUtc = current.Utc.AddMinutes(30).ToString("o"), next = -1 };
            }
            var entries = new List<object>();
            int changes = 0;
            var names = before.Fields.Keys.Union(current.Fields.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
            foreach (string name in names) {
                cancel.ThrowIfCancellationRequested();
                string old, value;
                before.Fields.TryGetValue(name, out old);
                current.Fields.TryGetValue(name, out value);
                if (old == value) continue;
                changes++;
                if (changes <= offset || entries.Count == PageSize) continue;
                string change = old == null ? "added" : value == null ? "removed" : "changed";
                if (file) entries.Add(new { line = Int32.Parse(name, CultureInfo.InvariantCulture), change });
                else entries.Add(new { kind = name[0] == 'V' ? "value" : "key", name = Clip(name.Substring(1)), change });
            }
            return new { section, baseline, beforeUtc = before.Utc.ToString("o"), afterUtc = current.Utc.ToString("o"),
                existed = before.Exists, exists = current.Exists, changed = before.Exists != current.Exists ||
                    before.Content != current.Content || changes != 0, differences = changes, entries,
                next = changes > offset + PageSize ? offset + PageSize : -1,
                note = file ? "같은 행 번호끼리 비교했습니다. 인코딩이나 줄바꿈만 변하면 행 차이 없이 파일 변경이 표시될 수 있습니다." :
                    "지정한 키의 값과 바로 아래 하위 키 이름만 비교했습니다." };
        }

        private static void FileSnapshot(Snapshot snapshot, HashAlgorithm sha, CancellationToken cancel)
        {
            CheckLocalFile(snapshot.Target, true);
            TextFile file;
            try { file = TextFile.Load(snapshot.Target); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            snapshot.Exists = true;
            snapshot.Content = Convert.ToBase64String(sha.ComputeHash(file.Original));
            using (var lines = new StringReader(file.Content)) {
                string line;
                int number = 0;
                while ((line = lines.ReadLine()) != null) {
                    cancel.ThrowIfCancellationRequested();
                    if (++number > 4096) throw new InvalidDataException("파일 비교는 4096행까지 지원합니다.");
                    snapshot.Fields.Add(number.ToString("D4", CultureInfo.InvariantCulture),
                        Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(line))));
                }
            }
        }

        // Query raw bytes so multi-strings, binary data, types and unexpanded variables compare correctly.
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved,
            out int type, [Out] byte[] data, ref int size);

        private static void RegistrySnapshot(Snapshot snapshot, HashAlgorithm sha, CancellationToken cancel)
        {
            string path = snapshot.Target;
            int split = path.IndexOf('\\');
            string hive = split < 0 ? "" : path.Substring(0, split).ToUpperInvariant();
            string sub = path.Substring(split + 1);
            string prefix = sub + "\\";
            if ((hive != "HKCU" && hive != "HKLM") || sub.Contains("..") || sub.Contains("/") || sub.Contains(@"\\") ||
                !(prefix.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase) ||
                (hive == "HKLM" && prefix.StartsWith(@"SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase))))
                throw new ArgumentException(@"HKCU\Software, HKLM\Software 또는 HKLM\SYSTEM\CurrentControlSet\Services 아래 로컬 키를 지정하세요.");
            var view = snapshot.Section == "registry64" ? RegistryView.Registry64 : RegistryView.Registry32;
            if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem)
                throw new InvalidOperationException("32비트 Windows에는 64비트 레지스트리가 없습니다.");
            using (var root = RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view))
            using (var key = root.OpenSubKey(sub, false)) {
                if (key == null) return;
                snapshot.Exists = true;
                if (key.SubKeyCount + key.ValueCount > 1024)
                    throw new InvalidDataException("레지스트리 비교는 하위 키와 값을 합해 1024개까지 지원합니다.");
                foreach (string child in key.GetSubKeyNames()) {
                    cancel.ThrowIfCancellationRequested();
                    snapshot.Fields.Add("K" + child, "");
                }
                var buffer = new byte[65536];
                foreach (string name in key.GetValueNames()) {
                    cancel.ThrowIfCancellationRequested();
                    if (name.Length > 240 || snapshot.Fields.Count >= 1024)
                        throw new InvalidDataException("레지스트리 항목 수 또는 이름 길이가 비교 한도를 넘었습니다.");
                    int type, size = buffer.Length;
                    int error = RegQueryValueEx(key.Handle, name, IntPtr.Zero, out type, buffer, ref size);
                    if (error == 234) throw new InvalidDataException("64 KiB를 넘는 레지스트리 값이 있어 비교할 수 없습니다.");
                    if (error != 0) throw new Win32Exception(error);
                    snapshot.Fields.Add("V" + name, type.ToString(CultureInfo.InvariantCulture) + "." +
                        Convert.ToBase64String(sha.ComputeHash(buffer, 0, size)));
                }
            }
        }
    }
}
