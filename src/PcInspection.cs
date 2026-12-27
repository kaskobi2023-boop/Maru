using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    // Local queries only. No shell, inventory cache, WMI listener or resident service.
    internal static class PcInspection
    {
        internal static bool IsTool(string name) { return name == "pc_inspect" || name == "file_info" || name == "read_log"; }

        internal static string LogPage(string path, long before)
        {
            const int window = 16384;
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new BinaryReader(stream)) {
                long size = stream.Length;
                if (before < 0 || before > size) throw new InvalidDataException("로그가 바뀌었거나 구간이 잘못되었습니다. before=0부터 다시 확인하세요.");
                byte[] head = reader.ReadBytes(4);
                Encoding codec = null;
                int bom = 0, unit = 1;
                foreach (var candidate in new Encoding[] { new UTF32Encoding(false,true,true), new UTF32Encoding(true,true,true),
                    new UTF8Encoding(true,true), new UnicodeEncoding(false,true,true), new UnicodeEncoding(true,true,true) }) {
                    var mark = candidate.GetPreamble();
                    if (!head.Take(mark.Length).SequenceEqual(mark)) continue;
                    codec = candidate;
                    bom = mark.Length;
                    unit = candidate is UTF32Encoding ? 4 : candidate is UnicodeEncoding ? 2 : 1;
                    break;
                }
                long end = before == 0 ? size : before;
                if (end < bom || (end - bom) % unit != 0) throw new InvalidDataException("로그 문자 경계를 확인하지 못했습니다.");
                long start = Math.Max(bom, end - window);
                stream.Position = start;
                byte[] bytes = reader.ReadBytes((int)(end - start));
                if (bytes.Length != end - start) throw new IOException("읽는 중 로그가 바뀌었습니다. 최신 구간부터 다시 확인하세요.");
                int skip = 0;
                if (start > bom) {
                    // Start on a complete line when possible. The preceding page ends at the same byte.
                    var lf = (codec ?? Encoding.UTF8).GetBytes("\n");
                    for (int i = 0; i < window / 2; i += unit) {
                        int n = 0;
                        while (n < lf.Length && bytes[i+n] == lf[n]) n++;
                        if (n == lf.Length) { skip = i + unit; break; }
                    }
                }
                string text = null;
                foreach (var encoding in codec != null ? new[] { codec } : new Encoding[] { new UTF8Encoding(false, true),
                    Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) }) {
                    // A very long line may start mid-character. Include those bytes in the previous page.
                    int trim = start == bom || skip != 0 ? 0 : unit == 2 ? 2 : unit == 4 ? 0 : 3;
                    for (int delta = 0; delta <= trim; delta += unit) {
                        if (delta > 0 && encoding is UTF8Encoding && (bytes[delta-1] & 0xc0) != 0x80) break;
                        try { text = encoding.GetString(bytes, skip + delta, bytes.Length - skip - delta); }
                        catch (DecoderFallbackException) { continue; }
                        skip += delta;
                        codec = encoding;
                        break;
                    }
                    if (text != null) break;
                }
                if (text == null || text.Contains("\0")) throw new InvalidDataException("텍스트 로그로 읽을 수 없습니다.");
                start += skip;
                return Json.Encode(new { encoding = codec.WebName, size, start, end, next = start == bom ? -1 : start, text });
            }
        }

        internal static string FileInfoFor(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("파일을 찾을 수 없습니다.");
            var result = new Obj { { "name", info.Name }, { "size", info.Length },
                { "modifiedUtc", info.LastWriteTimeUtc.ToString("o") }, { "attributes", info.Attributes.ToString() } };
            if (new[] { ".exe", ".dll", ".sys", ".ocx" }.Contains(info.Extension, StringComparer.OrdinalIgnoreCase)) {
                var version = FileVersionInfo.GetVersionInfo(path);
                result["fileVersion"] = Clip(version.FileVersion);
                result["product"] = Clip(version.ProductName);
                result["company"] = Clip(version.CompanyName);
            }
            return Json.Encode(result);
        }

        private static string Clip(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            return text.Length <= 240 ? text : text.Substring(0, Char.IsHighSurrogate(text[239]) ? 239 : 240) + "…";
        }

        internal static string Read(Obj args, CancellationToken cancel, Func<ServiceController[]> getServices = null)
        {
            string section = args.Require("section").ToLowerInvariant();
            cancel.ThrowIfCancellationRequested();
            try {
                return ReadPage(section, args, cancel, getServices);
            } catch (Exception e) {
                // The service manager can wrap ERROR_ACCESS_DENIED. Registry reads may fail during enumeration.
                var error = (e is InvalidOperationException ? e.InnerException : e) as Win32Exception;
                if (!(e is UnauthorizedAccessException || e is System.Security.SecurityException ||
                    (error != null && error.NativeErrorCode == 5))) throw;
                cancel.ThrowIfCancellationRequested();
                return Json.Encode(new { section, available = false, error = "access_denied",
                    message = "현재 권한으로 이 항목을 조회할 수 없습니다. 해당 항목이 없는 것으로 판단하지 마세요.",
                    entries = new string[0], next = -1, skipped = 0 });
            }
        }

        private static string ReadPage(string section, Obj args, CancellationToken cancel, Func<ServiceController[]> getServices)
        {
            string query = args.Text("query").Trim();
            if (args.ContainsKey("query") && !(args.Value("query") is string))
                throw new ArgumentException("query는 텍스트로 입력하세요.");
            long offset = args.Number("offset", args.ContainsKey("offset") ? -1 : 0);
            if (offset < 0 || offset > 100000 || query.Length > 480 || query.IndexOf('\0') >= 0)
                throw new ArgumentException("조회할 이름이나 offset을 확인하세요.");
            int skipped = 0;
            IEnumerable<string> rows;
            switch (section) {
                case "processes": rows = Processes(cancel); break;
                case "services": rows = Services(getServices == null ? ServiceController.GetServices() : getServices(), cancel); break;
                case "apps": rows = Apps(cancel, () => skipped++); break;
                case "network": rows = Network(cancel); break;
                case "registry32": case "registry64":
                    if (section == "registry64" && !Environment.Is64BitOperatingSystem)
                        throw new InvalidOperationException("32비트 Windows에는 64비트 레지스트리가 없습니다.");
                    rows = RegistryEntries(query, section == "registry64" ? RegistryView.Registry64 : RegistryView.Registry32, cancel);
                    query = "";
                    break;
                default: throw new ArgumentException("processes, services, apps, network, registry32, registry64 중 하나를 선택하세요.");
            }
            const int page = 60;
            var entries = rows.Where(s => query.Length == 0 || s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(Clip).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).Skip((int)offset).Take(page + 1).ToList();
            cancel.ThrowIfCancellationRequested();
            return Json.Encode(new { section, entries = entries.Take(page).ToArray(), next = entries.Count > page ? offset + page : -1, skipped });
        }

        private static IEnumerable<string> Processes(CancellationToken cancel)
        {
            var processes = Process.GetProcesses();
            try {
                foreach (var p in processes) {
                    cancel.ThrowIfCancellationRequested();
                    string row;
                    try { row = p.ProcessName + "  PID " + p.Id; }
                    catch (InvalidOperationException) { continue; }
                    catch (Win32Exception) { continue; }
                    yield return row;
                }
            } finally { foreach (var p in processes) p.Dispose(); }
        }

        private static IEnumerable<string> Services(ServiceController[] services, CancellationToken cancel)
        {
            try {
                foreach (var svc in services) {
                    cancel.ThrowIfCancellationRequested();
                    string row;
                    try { row = svc.ServiceName + "  " + svc.Status + "  " + svc.DisplayName; }
                    catch (InvalidOperationException) { continue; }
                    catch (Win32Exception) { continue; }
                    yield return row;
                }
            } finally { foreach (var svc in services) svc.Dispose(); }
        }

        private static string Value(RegistryKey key, string name)
        {
            return Clip(Convert.ToString(key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)));
        }

        private static IEnumerable<string> Apps(CancellationToken cancel, Action skipped)
        {
            const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 }) {
                if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var folder = root.OpenSubKey(uninstall, false)) {
                    if (folder == null) continue;
                    foreach (var id in folder.GetSubKeyNames()) {
                        cancel.ThrowIfCancellationRequested();
                        string row;
                        try {
                            using (var key = folder.OpenSubKey(id, false)) {
                                if (key == null) continue;
                                string name = Value(key, "DisplayName");
                                if (name.Length == 0) continue;
                                row = name + "  " + Value(key, "DisplayVersion") + "  " + hive + "  " + view;
                            }
                        } catch (UnauthorizedAccessException) { skipped(); continue; }
                        catch (System.Security.SecurityException) { skipped(); continue; }
                        catch (IOException) { skipped(); continue; }
                        yield return row;
                    }
                }
            }
        }

        // Never dump arbitrary registry value contents. Show names and a small set of diagnostic fields.
        private static IEnumerable<string> RegistryEntries(string path, RegistryView view, CancellationToken cancel)
        {
            int split = path.IndexOf('\\');
            string hive = split < 0 ? "" : path.Substring(0, split).ToUpperInvariant();
            string sub = path.Substring(split + 1).TrimEnd('\\');
            string prefix = sub + "\\";
            if ((hive != "HKCU" && hive != "HKLM") || sub.Contains("..") || sub.Contains("/") ||
                !(prefix.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase) ||
                (hive == "HKLM" && prefix.StartsWith(@"SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase))))
                throw new ArgumentException(@"HKCU\Software, HKLM\Software 또는 HKLM\SYSTEM\CurrentControlSet\Services 아래 로컬 키를 지정하세요.");
            using (var root = RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view))
            using (var key = root.OpenSubKey(sub, false)) {
                if (key == null) throw new IOException("레지스트리 키를 찾을 수 없습니다.");
                foreach (string child in key.GetSubKeyNames()) {
                    cancel.ThrowIfCancellationRequested();
                    yield return "[키] " + child;
                }
                var fields = new[] { "Version", "DisplayVersion", "DisplayName", "Release", "Start", "Type", "InstallLocation", "InstallPath", "InstallDir" };
                foreach (string name in key.GetValueNames()) {
                    cancel.ThrowIfCancellationRequested();
                    var kind = key.GetValueKind(name);
                    bool safe = fields.Contains(name, StringComparer.OrdinalIgnoreCase) &&
                        (kind == RegistryValueKind.String || kind == RegistryValueKind.DWord || kind == RegistryValueKind.ExpandString);
                    yield return "[" + kind + "] " + (name.Length > 0 ? name : "(기본값)") + (safe ? " = " + Value(key, name) : "");
                }
            }
        }

        private static IEnumerable<string> Network(CancellationToken cancel)
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces()) {
                cancel.ThrowIfCancellationRequested();
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                string row = adapter.Name + "  " + adapter.OperationalStatus;
                if (adapter.OperationalStatus == OperationalStatus.Up) {
                    try {
                        var ip = adapter.GetIPProperties();
                        row += "  IPv4 " + String.Join(", ", ip.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                            .Take(4).Select(a => a.Address.ToString())) + "  게이트웨이 " + ip.GatewayAddresses.Count + "개  DNS " + ip.DnsAddresses.Count + "개";
                    } catch (NetworkInformationException) { row += "  주소 확인 불가"; }
                }
                yield return row;
            }
        }
    }
}
