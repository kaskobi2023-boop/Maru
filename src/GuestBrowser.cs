using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Win32;

namespace Maru
{
    internal static class GuestBrowser
    {
        private const string Endpoint = Service.Issuer + "/api/accounts/authorize?";
        private const string CopyHint = "\r\n게스트 모드를 사용할 수 있으면 마루에서 ‘로그인 주소 복사’를 눌러 이 PC의 Chrome 게스트 창에 붙여넣으세요.";

        internal static void Open(string url)
        {
            string arguments = Arguments(url);
            bool allowed;
            try { allowed = GuestAllowed(Environment.Is64BitOperatingSystem, ReadGuestPolicy); }
            catch (Exception) { throw new InvalidOperationException("Chrome 게스트 모드 정책을 확인할 수 없습니다." + CopyHint); }
            if (!allowed) throw new InvalidOperationException("이 PC의 Chrome 정책에서 게스트 모드를 허용하지 않습니다. 관리자에게 문의하세요." + CopyHint);

            try {
                bool elevated = Shell.IsAdministrator;
                foreach (string root in InstallRoots(elevated)) {
                    if (String.IsNullOrEmpty(root) || !Regex.IsMatch(root, @"\A[A-Za-z]:\\") ||
                        new DriveInfo(Path.GetPathRoot(root)).DriveType != DriveType.Fixed) continue;
                    string folder = Path.Combine(root, "Google", "Chrome", "Application");
                    string path = Path.Combine(folder, "chrome.exe");
                    if (!File.Exists(path)) continue;
                    Workspace.CheckRoot(folder);
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                    if (elevated && !ProtectedInstall(path)) continue;
                    // Hold the verified executable against writes or replacement through launch.
                    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        string publisher;
                        if (WebTools.VerifySignature(path, out publisher) != 0 ||
                            (publisher != "Google LLC" && publisher != "Google Inc")) continue;
                        var version = FileVersionInfo.GetVersionInfo(path);
                        if (version.ProductName != "Google Chrome" ||
                            !String.Equals(version.OriginalFilename, "chrome.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        using (var browser = Process.Start(new ProcessStartInfo {
                            FileName = path, WorkingDirectory = folder, UseShellExecute = false, Arguments = arguments
                        })) {
                            if (browser != null) return;
                        }
                    }
                }
            } catch (Exception) { /* Never show process or argument details containing the login URL. */ }
            throw new InvalidOperationException("Chrome 설치와 실행 권한을 확인해 주세요. 게스트 창을 열 수 없습니다." + CopyHint);
        }

        // Matches Login.Authorize's escaped, single-use code flow. No general URL launcher.
        internal static string Arguments(string url)
        {
            var invalid = new InvalidOperationException("마루 로그인 주소를 확인할 수 없습니다. 로그인을 다시 시작하세요.");
            if (url == null || url.Length > 4096 || !url.StartsWith(Endpoint, StringComparison.Ordinal)) throw invalid;
            string query = url.Substring(Endpoint.Length);
            if (!Regex.IsMatch(query, @"\A(?:[A-Za-z0-9_.~=&-]|%[0-9a-fA-F]{2})+\z")) throw invalid;
            var fields = HttpUtility.ParseQueryString(query);
            string[] keys = { "client_id", "ext_agent_host_id", "response_type", "redirect_uri", "resource", "scope",
                "state", "nonce", "code_challenge_method", "code_challenge", "agent_name_hint", "prompt" };
            Guid host;
            string hostId = fields["ext_agent_host_id"] ?? "";
            if (fields.AllKeys.Any(k => !keys.Contains(k) || fields.GetValues(k).Length != 1) ||
                !Regex.IsMatch(fields["client_id"] ?? "", @"\A[A-Za-z0-9_-]{1,256}\z") ||
                !hostId.StartsWith("urn:uuid:", StringComparison.Ordinal) || !Guid.TryParseExact(hostId.Substring(9), "D", out host) ||
                fields["response_type"] != "code" || fields["resource"] != Service.Resource ||
                fields["code_challenge_method"] != "S256" || !Regex.IsMatch(fields["scope"] ?? "", @"\A[A-Za-z0-9._ -]+\z") ||
                (fields["agent_name_hint"] != null && fields["agent_name_hint"] != "Maru Local") ||
                (fields["prompt"] != null && fields["prompt"] != "consent")) throw invalid;
            foreach (string key in new[] { "state", "nonce", "code_challenge" })
                if (!Regex.IsMatch(fields[key] ?? "", @"\A[A-Za-z0-9_-]{43}\z")) throw invalid;
            Uri callback;
            if (!Uri.TryCreate(fields["redirect_uri"], UriKind.Absolute, out callback) || callback.Port <= 0 ||
                fields["redirect_uri"] != "http://127.0.0.1:" + callback.Port + "/auth/callback") throw invalid;
            return "--guest --new-window \"" + url + "\"";
        }

        private static object ReadGuestPolicy(RegistryHive hive, RegistryView view)
        {
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var key = root.OpenSubKey(@"SOFTWARE\Policies\Google\Chrome"))
                return key == null ? null : key.GetValue("BrowserGuestModeEnabled", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        internal static bool GuestAllowed(bool is64, Func<RegistryHive, RegistryView, object> read)
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in Views(is64)) {
                    object enabled = read(hive, view);
                    if (enabled != null && !Object.Equals(enabled, 1)) return false;
                }
            return true;
        }

        private static IEnumerable<RegistryView> Views(bool is64)
        {
            if (is64) yield return RegistryView.Registry64;
            yield return RegistryView.Registry32;
        }

        // Never resolve an elevated executable through PATH, App Paths, HKCU or an
        // environment variable. The 32-bit known folder alone misses native x64 Chrome.
        private static IEnumerable<string> InstallRoots(bool elevated)
        {
            foreach (var view in Views(Environment.Is64BitOperatingSystem)) {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion"))
                    if (key != null) yield return key.GetValue("ProgramFilesDir", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            }
            if (!elevated) yield return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        private static bool ProtectedInstall(string executable)
        {
            if (!ProtectedAccess(File.GetAccessControl(executable))) return false;
            for (var dir = new FileInfo(executable).Directory; dir != null && dir.Parent != null; dir = dir.Parent)
                if (!ProtectedAccess(dir.GetAccessControl())) return false;
            return true;
        }

        private static bool TrustedWriter(SecurityIdentifier id)
        {
            return id != null && (id.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                id.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                id.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"); // TrustedInstaller
        }

        internal static bool ProtectedAccess(FileSystemSecurity security)
        {
            const FileSystemRights change = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
            if (!TrustedWriter(descriptor.Owner) || descriptor.DiscretionaryAcl == null) return false;
            foreach (GenericAce rule in descriptor.DiscretionaryAcl) {
                if ((rule.AceFlags & AceFlags.InheritOnly) != 0) continue;
                var entry = rule as QualifiedAce;
                if (entry == null) return false;
                const int genericWriteOrAll = 0x50000000;
                if (entry.AceQualifier == AceQualifier.AccessAllowed && (entry.AccessMask & ((int)change | genericWriteOrAll)) != 0 &&
                    !TrustedWriter(entry.SecurityIdentifier)) return false;
            }
            return true;
        }
    }
}
