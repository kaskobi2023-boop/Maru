using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Maru
{
    internal static partial class WebTools
    {
        private static string NewPath(Workspace work, string relative)
        {
            string path = work.Resolve(relative);
            if (File.Exists(path) || Directory.Exists(path) || String.IsNullOrWhiteSpace(Path.GetFileName(relative)))
                throw new IOException("기존 항목을 덮어쓸 수 없습니다. 작업 폴더 안의 새 파일 이름을 지정하세요.");
            return path;
        }

        private static string Download(Uri url, Workspace work, string relative, string expected, CancellationToken cancel,
            Action before, Func<Uri, CancellationToken, Stream> connect)
        {
            var control = work.Downloads ?? new DownloadControl("", "");
            DownloadPart part = null;
            try {
                return control.Run(Path.GetFileName(relative), cancel, token => {
                    token.ThrowIfCancellationRequested();
                    if (before != null) before();
                    if (part == null) part = new DownloadPart(work, control, relative, url, expected, token);
                    string media;
                    Uri final;
                    try { final = Fetch(url, null, FileLimit, token, before, connect, out media, part); }
                    finally { if (control.Paused) part.Pausing(); }
                    token.ThrowIfCancellationRequested();
                    string hash = part.Hash(token);
                    if (expected != "" && hash != expected)
                        throw new InvalidDataException("SHA-256 불일치로 저장하지 않았습니다. 수신값 " + hash);
                    long bytes = part.Bytes, resumedFrom = part.ResumedFrom;
                    token.ThrowIfCancellationRequested();
                    if (before != null) before();
                    bool internetZone = part.Save(token);
                    var saved = part;
                    part = null;
                    saved.Dispose();
                    int status;
                    string publisher = "";
                    try { status = VerifySignature(work.Resolve(relative), out publisher); }
                    catch (Exception) { status = -1; }
                    string signature = status == 0 ? "trusted" : status == unchecked((int)0x800B0100) ? "unsigned" : "unverified";
                    PatchTools.Downloaded(work, relative, url, final, hash);
                    return Json.Encode(new { url = final.AbsoluteUri, requestedUrl = url.AbsoluteUri, path = relative, bytes,
                        sha256 = hash, hashCompared = expected != "", signature, publisher, resumedFrom,
                        winVerifyTrust = "0x" + status.ToString("X8"), revocationChecked = false, internetZone, executed = false });
                });
            } catch (InvalidDataException) {
                if (part != null) part.Discard();
                throw;
            } catch (IOException error) {
                var socket = error.InnerException as System.Net.Sockets.SocketException;
                if (socket != null && socket.SocketErrorCode == System.Net.Sockets.SocketError.TimedOut)
                    throw new IOException("서버의 응답 수신이 15초 이상 정체되었습니다.", error);
                throw;
            } finally {
                if (part != null) part.Dispose();
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint attributes, IntPtr template);

        // Keep the Windows Internet zone on NTFS. Some removable drives and shares
        // do not support alternate data streams. Report that case to the caller.
        private static bool MarkInternetZone(string path)
        {
            using (var handle = CreateFile(path + ":Zone.Identifier", 0x40000000, 4, IntPtr.Zero, 1, 0, IntPtr.Zero)) {
                if (handle.IsInvalid) return false;
                using (var output = new FileStream(handle, FileAccess.Write)) {
                    byte[] marker = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                    output.Write(marker, 0, marker.Length);
                }
            }
            return true;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TrustFile
        {
            internal int Size;
            internal string Path;
            internal IntPtr Handle, Subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal int Size;
            internal IntPtr Policy, Client;
            internal int UI, Revocation, Choice;
            internal IntPtr File;
            internal int Action;
            internal IntPtr State, Url;
            internal int Flags, Context;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

        // No UI and cache-only certificate retrieval. This is not a revocation check.
        internal static int VerifySignature(string path, out string publisher)
        {
            publisher = "";
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var file = new TrustFile { Size = Marshal.SizeOf(typeof(TrustFile)), Path = path };
            var data = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), UI = 2, Choice = 1, Action = 1, Flags = 0x1010 };
            data.File = Marshal.AllocHGlobal(file.Size);
            try {
                Marshal.StructureToPtr(file, data.File, false);
                try {
                    int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                    if (status == 0 && data.State != IntPtr.Zero) {
                        IntPtr provider = WTHelperProvDataFromStateData(data.State);
                        IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                        IntPtr cert = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
                        if (cert != IntPtr.Zero) {
                            // CRYPT_PROVIDER_CERT begins with cbStruct then the aligned PCCERT_CONTEXT.
                            IntPtr context = Marshal.ReadIntPtr(cert, IntPtr.Size);
                            if (context != IntPtr.Zero)
                                using (var x509 = new System.Security.Cryptography.X509Certificates.X509Certificate2(context))
                                    publisher = x509.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
                        }
                    }
                    return status;
                } finally {
                    if (data.State != IntPtr.Zero) {
                        data.Action = 2;
                        WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                    }
                    Marshal.DestroyStructure(data.File, typeof(TrustFile));
                }
            } finally { Marshal.FreeHGlobal(data.File); }
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint index, bool counter, uint counterIndex);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
    }
}
