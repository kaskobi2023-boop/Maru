using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Maru
{
    internal static class LogoutStorage
    {
        private static readonly Regex AccountTemp = new Regex(@"\Aaccount\.dat\.[0-9a-fA-F]{32}\z");

        // Under the profile lease, only interrupted Profile.WriteProtected writes for
        // account.dat are stale. Never descend into a project or a history directory.
        internal static bool PurgeAccountTemps(string profileDir)
        {
            var pins = new Stack<SafeFileHandle>();
            try {
                if (String.IsNullOrWhiteSpace(profileDir) || !Path.IsPathRooted(profileDir)) return false;
                var home = new DirectoryInfo(profileDir);
                if (home.Parent == null) return false;
                var parents = new Stack<string>();
                for (var part = home; part.Parent != null; part = part.Parent) parents.Push(part.FullName);
                foreach (string path in parents) {
                    var pin = Open(path, true);
                    if (pin == null) return false;
                    pins.Push(pin);
                }

                const int fileDispositionInfo = 4;
                bool ok = true;
                foreach (string path in Directory.GetFileSystemEntries(home.FullName, "account.dat.*")) {
                    if (!AccountTemp.IsMatch(Path.GetFileName(path))) continue;
                    try {
                        using (var file = Open(path, false)) {
                            if (file != null && !SetFileInformationByHandle(file, fileDispositionInfo, BitConverter.GetBytes(1), 4))
                                ok = false;
                        }
                    } catch (IOException) { ok = false; }
                }
                foreach (string path in Directory.GetFileSystemEntries(home.FullName, "account.dat.*"))
                    if (AccountTemp.IsMatch(Path.GetFileName(path))) return false;
                return ok;
            } catch (Exception) { return false; }
            finally { while (pins.Count != 0) pins.Pop().Dispose(); }
        }

        // Pin each parent against rename or retargeting before opening its children.
        // OPEN_REPARSE_POINT checks the link itself. Delete only the inspected handle.
        private static SafeFileHandle Open(string path, bool directory)
        {
            const uint attributes = 0x80, deleteAccess = 0x10000, openExisting = 3;
            const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            var handle = CreateFile(path, directory ? attributes : attributes | deleteAccess, directory ? FileShare.Read : FileShare.None,
                IntPtr.Zero, openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (error == 2 || error == 3) return null;
                throw new IOException();
            }
            FileInfoData info;
            if (!GetFileInformationByHandle(handle, out info) || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                ((info.Attributes & FileAttributes.Directory) != 0) != directory || (!directory && info.Links != 1)) {
                handle.Dispose();
                throw new IOException();
            }
            return handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfoData
        {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint Volume, HighSize, LowSize, Links, HighIndex, LowIndex;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoData info);
        [DllImport("kernel32.dll")]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, int size);
    }
}
