using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Maru
{
    internal static partial class WebTools
    {
        internal const long FileLimit = 4294967296L;
        internal static void CheckDownloadSpace(long bytes, long offset, long available, string format)
        {
            long limit = String.Equals(format, "FAT32", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(format, "FAT", StringComparison.OrdinalIgnoreCase) ? FileLimit - 1 : FileLimit;
            if (bytes > limit) {
                if (bytes > FileLimit) throw TooLarge(FileLimit);
                throw new IOException("저장소의 단일 파일 크기 제한을 초과했습니다.");
            }
            if (bytes - offset > available) throw new IOException("다운로드를 저장할 디스크 공간이 부족합니다.");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDiskFreeSpaceEx(string directory, out long available, IntPtr total, IntPtr free);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeInformation(string root, IntPtr name, int size, IntPtr serial, IntPtr maximum,
            IntPtr flags, System.Text.StringBuilder format, int capacity);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileData
        {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint Volume, HighSize, LowSize, Links, HighIndex, LowIndex;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileData data);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, int size);

        private static IOException DiskFailure()
        {
            return new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        // Open the file itself, never a reparse target. Keep DELETE access so even
        // cleanup and publication address the very same, exclusively held file.
        private static FileStream OpenPart(string path, bool create)
        {
            var handle = CreateFile(path, 0xC0010000, 0, IntPtr.Zero, create ? 1u : 3u, 0x00200000, IntPtr.Zero);
            if (handle.IsInvalid) throw DiskFailure();
            try { return new FileStream(handle, FileAccess.ReadWrite, 65536, false); }
            catch { handle.Dispose(); throw; }
        }

        private static string Identity(FileStream file)
        {
            FileData data;
            if (!GetFileInformationByHandle(file.SafeFileHandle, out data)) throw DiskFailure();
            if ((data.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || data.Links != 1)
                throw new IOException("연결된 파일은 다운로드에 사용할 수 없습니다.");
            return data.Volume.ToString("X8") + data.HighIndex.ToString("X8") + data.LowIndex.ToString("X8") +
                data.Created.dwHighDateTime.ToString("X8") + data.Created.dwLowDateTime.ToString("X8");
        }

        private static void RemovePart(FileStream file)
        {
            if (!SetFileInformationByHandle(file.SafeFileHandle, 4, BitConverter.GetBytes(1), 4)) throw DiskFailure();
        }

        private static void Publish(FileStream file, string target)
        {
            // FILE_RENAME_INFO, ReplaceIfExists = FALSE, RootDirectory = NULL.
            byte[] name = System.Text.Encoding.Unicode.GetBytes(target);
            int offset = 2 * IntPtr.Size;
            byte[] info = new byte[offset + 4 + name.Length + 2];
            BitConverter.GetBytes(name.Length).CopyTo(info, offset);
            name.CopyTo(info, offset + 4);
            if (!SetFileInformationByHandle(file.SafeFileHandle, 3, info, info.Length)) throw DiskFailure();
        }
    }
}
