using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Maru
{
    internal static partial class AdvancedInspection
    {
        // Read the image as data. Map only file-backed RVAs and never allocate according to a PE size field.
        private sealed class PeImage
        {
            private struct Section
            {
                internal uint Address, Size, Offset;
            }

            private readonly BinaryReader input;
            private readonly Section[] sections;
            private readonly long directories;
            private readonly uint directoryCount, headers;
            private readonly ulong imageBase;
            internal readonly string Machine, Target;
            internal readonly bool Managed, Is64;

            private static InvalidDataException Invalid()
            {
                return new InvalidDataException("PE 헤더 또는 가져오기 테이블의 형식이나 범위가 잘못되었습니다.");
            }

            private void Seek(long offset, int length)
            {
                if (offset < 0 || offset > input.BaseStream.Length - length) throw Invalid();
                input.BaseStream.Position = offset;
            }

            private long Rva(long address, int length)
            {
                if (address <= 0 || address > UInt32.MaxValue) throw Invalid();
                if (address + length <= headers) return address;
                foreach (var section in sections) {
                    long delta = address - section.Address;
                    if (delta >= 0 && delta + length <= section.Size) return section.Offset + delta;
                }
                throw Invalid();
            }

            private uint Directory(int index, out uint length)
            {
                length = 0;
                if (index >= directoryCount) return 0;
                Seek(directories + index * 8, 8);
                uint address = input.ReadUInt32();
                length = input.ReadUInt32();
                return address;
            }

            internal PeImage(BinaryReader reader)
            {
                input = reader;
                Seek(0, 64);
                if (input.ReadUInt16() != 0x5a4d) throw Invalid();
                Seek(60, 4);
                long pe = input.ReadUInt32();
                if (pe < 64) throw Invalid();
                Seek(pe, 24);
                if (input.ReadUInt32() != 0x4550) throw Invalid();
                ushort machine = input.ReadUInt16();
                Machine = machine == 0x14c ? "x86" : machine == 0x8664 ? "x64" : machine == 0xaa64 ? "arm64" :
                    machine == 0x1c4 ? "arm" : "0x" + machine.ToString("X4");
                int count = input.ReadUInt16();
                if (count < 1 || count > 96) throw Invalid();
                Seek(pe + 20, 4);
                int length = input.ReadUInt16();
                bool dll = (input.ReadUInt16() & 0x2000) != 0;
                long optional = pe + 24;
                Seek(optional, length + count * 40);
                ushort magic = input.ReadUInt16();
                Is64 = magic == 0x20b;
                int prefix = Is64 ? 112 : 96;
                if ((!Is64 && magic != 0x10b) || length < prefix) throw Invalid();
                Seek(optional + (Is64 ? 24 : 28), Is64 ? 8 : 4);
                imageBase = Is64 ? input.ReadUInt64() : input.ReadUInt32();
                Seek(optional + 60, 4);
                headers = input.ReadUInt32();
                directories = optional + prefix;
                Seek(directories - 4, 4);
                directoryCount = input.ReadUInt32();
                if (directoryCount > (length - prefix) / 8) throw Invalid();
                sections = new Section[count];
                for (int i = 0; i < count; i++) {
                    Seek(optional + length + 40 * i + 12, 12);
                    sections[i] = new Section { Address = input.ReadUInt32(), Size = input.ReadUInt32(), Offset = input.ReadUInt32() };
                }
                Target = Machine;
                uint size;
                uint clr = Directory(14, out size);
                Managed = clr != 0;
                if (Managed) {
                    if (size < 20) throw Invalid();
                    Seek(Rva(clr, 20) + 16, 4);
                    uint flags = input.ReadUInt32();
                    if (Machine == "x86" && (flags & 1) != 0) {
                        if ((flags & 0x20000) != 0 && !dll) Target = "x86 (preferred)";
                        else if ((flags & 2) == 0) Target = "AnyCPU";
                    }
                }
            }

            private string Name(long rva)
            {
                var name = new StringBuilder();
                for (int i = 0; i <= 240; i++) {
                    long position = Rva(rva + i, 1);
                    if (position != input.BaseStream.Position) Seek(position, 1);
                    byte ch = input.ReadByte();
                    if (ch == 0 && i > 0) return name.ToString();
                    if (ch < 32 || ch > 126) return "";
                    name.Append((char)ch);
                }
                return "";
            }

            internal IEnumerable<string> Names(bool delay, CancellationToken cancel)
            {
                uint size;
                uint start = Directory(delay ? 13 : 1, out size);
                if (start == 0) yield break;
                int step = delay ? 32 : 20;
                if (size < step) throw Invalid();
                for (long index = 0; index + step <= size; index += step) {
                    cancel.ThrowIfCancellationRequested();
                    Seek(Rva(start + index, step), step);
                    uint flags = input.ReadUInt32();
                    if (!delay) { input.ReadUInt32(); input.ReadUInt32(); }
                    uint name = input.ReadUInt32();
                    if (name == 0) yield break;
                    if (delay && (flags & 1) == 0) {
                        if (name <= imageBase) throw Invalid();
                        name -= (uint)imageBase;
                    }
                    yield return Name(name);
                }
            }
        }

        private static BinaryReader OpenImage(string path)
        {
            return new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        }

        private static object Candidate(string directory, string name, string target, bool contract)
        {
            try {
                string path = Path.Combine(directory, name);
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    return new { status = "skipped" };
                using (var reader = OpenImage(path)) {
                    var candidate = new PeImage(reader);
                    string status = target == "AnyCPU" || candidate.Target == "AnyCPU" ? "host_dependent" :
                        candidate.Machine == target ? "found" : "machine_mismatch";
                    return new { status, machine = candidate.Machine, managed = candidate.Managed };
                }
            } catch (FileNotFoundException) { return new { status = contract ? "api_set_unresolved" : "not_found" }; }
            catch (DirectoryNotFoundException) { return new { status = contract ? "api_set_unresolved" : "not_found" }; }
            catch (InvalidDataException) { return new { status = "invalid_pe" }; }
            catch (IOException) { return new { status = "unreadable" }; }
            catch (UnauthorizedAccessException) { return new { status = "unreadable" }; }
        }

        private static object Dependency(PeImage image, string folder, string name, bool delay)
        {
            // Ignore device names, paths, streams and unsupported suffixes supplied by the image.
            if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_+@-][A-Za-z0-9_+@. -]*\.(dll|ocx|drv|exe|sys)\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return new { name = Clip(name), delay, status = "unsupported_name" };
            bool contract = name.StartsWith("api-ms-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("ext-ms-", StringComparison.OrdinalIgnoreCase);
            string target = image.Target == "AnyCPU" ? "AnyCPU" : image.Machine;
            var adjacent = Candidate(folder, name, target, contract);
            bool x64 = image.Is64 || (image.Target == "AnyCPU" && Environment.Is64BitOperatingSystem);
            // Sysnative allows an x86 Maru to address the real 64-bit System32 without mutating WOW64 state.
            string system = x64 && !Environment.Is64BitProcess ? "Sysnative" :
                !x64 && Environment.Is64BitOperatingSystem ? "SysWOW64" : "System32";
            object windows = x64 && !Environment.Is64BitOperatingSystem ? new { status = "unsupported_os" } :
                Candidate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), system), name, target, contract);
            return new { name, delay, apiSet = contract, adjacent, systemDirectory = system, system = windows };
        }

        private static object Imports(string path, int offset, CancellationToken cancel)
        {
            const int maximum = 1024;
            var entries = new List<object>();
            using (var reader = OpenImage(path)) {
                var image = new PeImage(reader);
                int index = 0, next = -1;
                bool limited = false;
                foreach (bool delay in new[] { false, true }) {
                    foreach (string name in image.Names(delay, cancel)) {
                        if (index >= maximum) { limited = true; break; }
                        if (index++ < offset) continue;
                        if (entries.Count == PageSize) { next = offset + PageSize; break; }
                        entries.Add(Dependency(image, Path.GetDirectoryName(path), name, delay));
                    }
                    if (limited || next >= 0) break;
                }
                return new { machine = image.Machine, target = image.Target, managed = image.Managed,
                    os64 = Environment.Is64BitOperatingSystem, entries, next, limited,
                    note = "직접 가져오기와 지연 가져오기만 확인했습니다. 같은 폴더와 시스템 폴더의 후보만 표시합니다. " +
                        "API 세트·SxS·PATH·동적 로드·관리 어셈블리 참조 등으로 실제 로딩 결과는 다를 수 있습니다." };
            }
        }
    }
}
