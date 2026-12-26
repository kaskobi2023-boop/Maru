using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace Maru
{
    internal static partial class OfficeTools
    {
        // Read a bounded CFB directory only. Encrypted OOXML also uses this container.
        private static void InspectCompound(Stream file, Inspection result, Budget budget)
        {
            var input = new BinaryReader(file);
            file.Position = 0;
            byte[] header = input.ReadBytes(512);
            if (header.Length != 512 || BitConverter.ToUInt16(header, 28) != 0xfffe) throw new InvalidDataException();
            int shift = BitConverter.ToUInt16(header, 30);
            if (shift != 9 && shift != 12) throw new InvalidDataException();
            int size = 1 << shift, sector = BitConverter.ToInt32(header, 48);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<int>();
            while (sector >= 0 && seen.Count < 128 && seen.Add(sector)) {
                budget.Check();
                file.Position = ((long)sector + 1) * size;
                byte[] directory = input.ReadBytes(size);
                if (directory.Length != size) throw new InvalidDataException();
                for (int i = 0; i < size; i += 128) {
                    int length = BitConverter.ToUInt16(directory, i + 64);
                    if (directory[i + 66] == 2 && length >= 4 && length <= 64 && length % 2 == 0)
                        names.Add(Encoding.Unicode.GetString(directory, i, length - 2));
                }
                int index = sector / (size / 4);
                if (index >= 109 || index >= BitConverter.ToUInt32(header, 44)) break;
                int fat = BitConverter.ToInt32(header, 76 + 4 * index);
                if (fat < 0) break;
                file.Position = ((long)fat + 1) * size + (sector % (size / 4)) * 4;
                if (file.Position > file.Length - 4) break;
                sector = input.ReadInt32();
            }
            if (names.Contains("EncryptedPackage") || names.Contains("EncryptionInfo")) {
                result.Encryption = names.Contains("EncryptedPackage") && names.Contains("EncryptionInfo") ? "encryptedPackage" : "possible";
                return;
            }
            result.Format = names.Contains("Workbook") || names.Contains("Book") ? ".xls" :
                names.Contains("WordDocument") ? ".doc" : names.Contains("PowerPoint Document") ? ".ppt" : null;
            if (result.Format != null) result.Structure = "legacyStreamObserved";
            else result.Issue("구형 Office 스트림 또는 암호화 여부 미확인");
        }

        private const string RootRels = "_rels/.rels", Types = "[Content_Types].xml";
        private const string Excel = "xl/workbook.xml", Word = "word/document.xml", PowerPoint = "ppt/presentation.xml";
        private const string Relations = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string DocumentRelations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string StrictRelations = "http://purl.oclc.org/ooxml/officeDocument/relationships";
        private const int MaxEntries = 4096, MaxXml = 32 * 1024 * 1024;

        // ZipArchive.Entries eagerly creates every entry. Limit the directory and check its
        // physical record count before handing the stream to the Framework implementation.
        private static uint[] DirectoryCrc(Stream file, Inspection result, Budget budget)
        {
            var input = new BinaryReader(file);
            int tailLength = (int)Math.Min(65557, file.Length);
            file.Position = file.Length - tailLength;
            byte[] tail = input.ReadBytes(tailLength);
            int pos = tail.Length - 22;
            while (pos >= 0 && BitConverter.ToUInt32(tail, pos) != 0x06054b50) pos--;
            if (pos < 0 || pos + 22 + BitConverter.ToUInt16(tail, pos + 20) != tail.Length || BitConverter.ToUInt32(tail, pos + 4) != 0)
                throw new InvalidDataException();
            int count = BitConverter.ToUInt16(tail, pos + 10);
            long length = BitConverter.ToUInt32(tail, pos + 12), start = BitConverter.ToUInt32(tail, pos + 16);
            if (count > MaxEntries || length > 2 * 1024 * 1024 || start + length != file.Length - tailLength + pos ||
                count != BitConverter.ToUInt16(tail, pos + 8)) throw new InvalidDataException();
            var crc = new uint[count];
            file.Position = start;
            long expanded = 0;
            for (int i = 0; i < count; i++) {
                budget.Check();
                if (file.Position + 46 > start + length || input.ReadUInt32() != 0x02014b50) throw new InvalidDataException();
                file.Position += 4;
                if ((input.ReadUInt16() & 1) != 0) {
                    result.Encryption = "zipEncryptionFlag";
                    throw new InvalidDataException();
                }
                file.Position += 6;
                crc[i] = input.ReadUInt32();
                if (input.ReadUInt32() > file.Length) throw new InvalidDataException();
                expanded += input.ReadUInt32();
                int name = input.ReadUInt16(), extra = input.ReadUInt16(), comment = input.ReadUInt16();
                if (name == 0 || name > 1024 || expanded > MaxBytes) throw new InvalidDataException();
                file.Position += 12 + name + extra + comment;
            }
            if (file.Position != start + length) throw new InvalidDataException();
            return crc;
        }

        // Framework ZipArchive does not validate the CRC of the inflated bytes. Enforce
        // both the declared length and the checksum, including non-XML parts.
        private sealed class PartStream : Stream
        {
            private static readonly uint[] Table = Enumerable.Range(0, 256).Select(index => {
                uint n = (uint)index;
                for (int j = 0; j < 8; j++) n = (n & 1) != 0 ? 0xedb88320U ^ (n >> 1) : n >> 1;
                return n;
            }).ToArray();
            private readonly Budget budget;
            private readonly Stream input;
            private uint checksum = UInt32.MaxValue;
            private long remaining;
            internal PartStream(Stream input, long length, Budget budget) { this.input = input; remaining = length; this.budget = budget; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                budget.Check();
                int n = input.Read(buffer, offset, count);
                remaining -= n;
                if (remaining < 0) throw new InvalidDataException();
                for (int i = offset; i < offset + n; i++) checksum = Table[(checksum ^ buffer[i]) & 255] ^ (checksum >> 8);
                return n;
            }
            internal bool Verified(uint expected) { return remaining == 0 && ~checksum == expected; }
            public override bool CanRead { get { return true; } }
            public override bool CanWrite { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        private static void InspectPackage(Stream file, Inspection result, Budget budget)
        {
            uint[] crc = DirectoryCrc(file, result, budget);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read, true)) {
                if (zip.Entries.Count != crc.Length) throw new InvalidDataException();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in zip.Entries) {
                    string name = entry.FullName;
                    if (name.StartsWith("/") || name.Contains("\\") || name.Split('/').Any(p => p == "." || p == "..") ||
                        name.Any(Char.IsControl) || name.Contains(":") || !names.Add(name)) throw new InvalidDataException();
                    if (name.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)) result.Macro = true;
                    if (name.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase)) result.Signed = true;
                }
                var main = new[] { Excel, Word, PowerPoint }.Where(p => zip.GetEntry(p) != null).ToArray();
                if (main.Length != 1 || zip.GetEntry(Types) == null) {
                    result.Issue("표준 Office 본문 또는 콘텐츠 형식 항목 미확인");
                    return;
                }
                result.Main = main[0];
                result.MissingRoot = !names.Contains(RootRels);
                var package = new PackageReader(result, zip, budget);
                var buffer = new byte[65536];
                for (int i = 0; i < crc.Length; i++) {
                    budget.Check();
                    var entry = zip.Entries[i];
                    string name = entry.FullName;
                    if (name.Contains("/embeddings/") && !name.EndsWith("/")) package.Count("embedded", 1);
                    if (name.Contains("/media/") && !name.EndsWith("/")) package.Count("media", 1);
                    using (var raw = entry.Open())
                    using (var part = new PartStream(raw, entry.Length, budget)) {
                        if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) {
                            if (entry.Length > MaxXml) throw new InvalidDataException();
                            try { package.Read(name, part); }
                            catch (XmlException) { result.Issue("XML 구문 오류 또는 금지된 DTD"); }
                        }
                        while (part.Read(buffer, 0, buffer.Length) != 0) { }
                        if (!part.Verified(crc[i])) result.Issue("ZIP 항목 길이 또는 CRC 불일치");
                    }
                }
                package.Finish();
            }
        }

        private sealed class PackageReader
        {
            private readonly Inspection result;
            private readonly ZipArchive archive;
            private readonly Budget budget;
            private readonly HashSet<string> linked = new HashSet<string>();
            private readonly HashSet<string> required = new HashSet<string>();
            private int roots, overrides, nodes, relCount;
            private bool body, relsType;
            internal PackageReader(Inspection result, ZipArchive archive, Budget budget)
            {
                this.result = result;
                this.archive = archive;
                this.budget = budget;
                string[] counts = result.Main == Excel ? new[] { "sheets", "formulas", "cells" } :
                    result.Main == Word ? new[] { "textCharacters", "paragraphs", "drawings", "tables" } : new[] { "slides", "slideParts" };
                foreach (string key in counts.Concat(new[] { "embedded", "media" })) result.Counts.Add(key, 0);
            }
            internal void Count(string key, int amount) { result.Counts[key] += amount; }

            internal void Finish()
            {
                if (!result.MissingRoot && roots != 1) result.Issue("시작 관계 오류");
                if (!relsType || overrides != 1 || result.Format == null) result.Issue("콘텐츠 형식 선언 확인 필요");
                if (result.Main == Word && !body) result.Issue("Word 본문 누락");
                if (!linked.IsSupersetOf(required)) result.Issue("시트 또는 슬라이드 관계 누락");
                if (result.Main == Excel && result.Counts["sheets"] == 0) result.Issue("시트 누락");
                if (result.Macro && result.Format != null && result.Format.EndsWith("x")) result.Issue("매크로와 선언 형식 불일치");
                result.Structure = result.Issues.Count > 0 ? "issues" : result.MissingRoot ? "missingRoot" : "checked";
                if (result.Issues.Count == 0) result.Encryption = "xmlReadable";
                if (result.MissingRoot && result.Structure == "issues") result.Issue("시작 관계 파일 누락");
            }

            private void ContentType(XmlReader xml)
            {
                string type = xml.GetAttribute("ContentType");
                if (xml.LocalName == "Default" && xml.GetAttribute("Extension") == "rels" &&
                    type == "application/vnd.openxmlformats-package.relationships+xml") relsType = true;
                if (xml.LocalName != "Override" || xml.GetAttribute("PartName") != "/" + result.Main) return;
                overrides++;
                string app = result.Main == Excel ? "excel" : result.Main == Word ? "word" : "powerpoint";
                string doc = result.Main == Excel ? "spreadsheetml.sheet" : result.Main == Word ? "wordprocessingml.document" : "presentationml.presentation";
                string ext = result.Main == Excel ? ".xls" : result.Main == Word ? ".doc" : ".ppt";
                if (type == "application/vnd.openxmlformats-officedocument." + doc + ".main+xml") result.Format = ext + "x";
                if (type == "application/vnd.ms-" + app + doc.Substring(doc.IndexOf('.')) + ".macroEnabled.main+xml") {
                    result.Format = ext + "m";
                    result.Macro = true;
                }
            }

            private void Link(string name, XmlReader xml, HashSet<string> ids)
            {
                if (++relCount > 32768) throw new InvalidDataException();
                string id = xml.GetAttribute("Id") ?? "", target = xml.GetAttribute("Target") ?? "", type = xml.GetAttribute("Type") ?? "";
                if (id.Length > 128 || target.Length > 2048 || type.Length > 512) throw new InvalidDataException();
                if (id == "" || !ids.Add(id) || target == "" || type == "") result.Issue("관계 ID 또는 대상 오류");
                if (xml.GetAttribute("TargetMode") == "External") { result.External++; return; }
                int sep = name.LastIndexOf("_rels/", StringComparison.Ordinal);
                if (sep < 0) { result.Issue("관계 경로 오류"); return; }
                string dir = name.Substring(0, sep);
                Uri local;
                if (!Uri.TryCreate(new Uri("https://package.invalid/" + dir), target, out local) ||
                    local.Scheme != "https" || local.Host != "package.invalid" || target.Contains(":") || target.StartsWith("//")) {
                    result.Issue("내부 관계 경로 오류");
                    return;
                }
                string part = Uri.UnescapeDataString(local.AbsolutePath.TrimStart('/'));
                if (archive.GetEntry(part) == null) result.Issue("관계 대상 항목 누락");
                if (name == RootRels && (type == DocumentRelations + "/officeDocument" || type == StrictRelations + "/officeDocument")) {
                    roots++;
                    if (part != result.Main) result.Issue("시작 관계와 본문 불일치");
                }
                if (type.StartsWith(DocumentRelations + "/", StringComparison.Ordinal) || type.StartsWith(StrictRelations + "/", StringComparison.Ordinal)) {
                    if (name == "xl/_rels/workbook.xml.rels" &&
                        ((type.EndsWith("/worksheet") && part.StartsWith("xl/worksheets/")) ||
                         (type.EndsWith("/chartsheet") && part.StartsWith("xl/chartsheets/")))) linked.Add(id);
                    if (name == "ppt/_rels/presentation.xml.rels" && type.EndsWith("/slide") && part.StartsWith("ppt/slides/")) linked.Add(id);
                }
            }

            internal void Read(string name, Stream part)
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXml };
                bool rels = name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
                bool sheet = result.Main == Excel && name.StartsWith("xl/worksheets/") && !rels;
                bool slide = result.Main == PowerPoint && name.StartsWith("ppt/slides/") && !rels;
                string family = result.Main == Excel ? "spreadsheetml" : result.Main == Word ? "wordprocessingml" : "presentationml";
                string transitional = "http://schemas.openxmlformats.org/" + family + "/2006/main";
                string strict = "http://purl.oclc.org/ooxml/" + family + "/main";
                string documentNamespace = null;
                var ids = new HashSet<string>();
                int textDepth = -1;
                using (var xml = XmlReader.Create(part, settings)) {
                    while (xml.Read()) {
                        if ((++nodes & 255) == 0) budget.Check();
                        if (nodes > 4000000 || xml.Depth > 128 || xml.AttributeCount > 256) throw new InvalidDataException();
                        if (xml.Depth <= textDepth) textDepth = -1;
                        if (xml.NodeType != XmlNodeType.Element) {
                            if (textDepth >= 0 && (xml.NodeType == XmlNodeType.Text || xml.NodeType == XmlNodeType.CDATA ||
                                xml.NodeType == XmlNodeType.SignificantWhitespace)) Count("textCharacters", xml.Value.Length);
                            continue;
                        }
                        string tag = xml.LocalName;
                        if (xml.Depth == 0) {
                            string expected = name == Types ? "Types" : rels ? "Relationships" : name == result.Main ?
                                (name == Excel ? "workbook" : name == Word ? "document" : "presentation") : sheet ? "worksheet" : slide ? "sld" : null;
                            if (expected != null && tag != expected) result.Issue("XML 최상위 요소 오류");
                            if (rels && xml.NamespaceURI != Relations) result.Issue("관계 네임스페이스 오류");
                            if (name == Types && xml.NamespaceURI != "http://schemas.openxmlformats.org/package/2006/content-types")
                                result.Issue("콘텐츠 형식 네임스페이스 오류");
                            if (name == result.Main || sheet || slide) {
                                documentNamespace = xml.NamespaceURI;
                                if (documentNamespace != transitional && documentNamespace != strict) result.Issue("본문 네임스페이스 오류");
                                if (name == result.Main) result.Strict = documentNamespace == strict;
                            }
                            if (slide && tag == "sld") Count("slideParts", 1);
                        }
                        if (name == Types && xml.Depth == 1 && xml.NamespaceURI == "http://schemas.openxmlformats.org/package/2006/content-types") ContentType(xml);
                        if (rels && tag == "Relationship" && xml.Depth == 1 && xml.NamespaceURI == Relations) Link(name, xml, ids);
                        if (xml.NamespaceURI != documentNamespace) continue;
                        if (sheet && tag == "f") Count("formulas", 1);
                        if (sheet && tag == "c") Count("cells", 1);
                        if ((name == Excel && tag == "sheet") || (name == PowerPoint && tag == "sldId")) {
                            Count(name == Excel ? "sheets" : "slides", 1);
                            string id = xml.GetAttribute("id", DocumentRelations) ?? xml.GetAttribute("id", StrictRelations) ?? "";
                            if (id.Length > 128 || required.Count >= MaxEntries) throw new InvalidDataException();
                            if (id == "" || !required.Add(id)) result.Issue("시트 또는 슬라이드 ID 오류");
                        }
                        if (name == Word) {
                            if (tag == "body") body = true;
                            if (tag == "p") Count("paragraphs", 1);
                            if (tag == "t") textDepth = xml.Depth;
                            if (tag == "drawing" || tag == "object" || tag == "pict") Count("drawings", 1);
                            if (tag == "tbl") Count("tables", 1);
                        }
                    }
                }
            }
        }

        private static void RestoreRoot(Stream input, Stream output, Inspection originalInfo, Budget budget)
        {
            using (var original = new ZipArchive(input, ZipArchiveMode.Read, true))
            using (var copy = new ZipArchive(output, ZipArchiveMode.Create, true)) {
                foreach (var part in original.Entries) {
                    budget.Check();
                    using (var source = part.Open())
                    using (var target = copy.CreateEntry(part.FullName, CompressionLevel.Fastest).Open()) Transfer(source, target, part.Length, budget);
                }
                using (var stream = copy.CreateEntry(RootRels).Open())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write("<Relationships xmlns=\"" + Relations + "\"><Relationship Id=\"rId1\" Type=\"" +
                        (originalInfo.Strict ? StrictRelations : DocumentRelations) + "/officeDocument\" Target=\"" + originalInfo.Main + "\"/></Relationships>");
            }
        }
    }
}
