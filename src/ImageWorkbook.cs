using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class ImageWorkbook
    {
        private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

        internal static byte[] Build(IList<ImageLabel> rows, CancellationToken cancel)
        {
            var duplicates = ProjectImages.DuplicateSerials(rows);
            using (var output = new MemoryStream()) {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) {
                    Part(zip, "[Content_Types].xml", "<Types xmlns='" + ContentTypes +
                        "'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/>" +
                        "<Default Extension='xml' ContentType='application/xml'/>" +
                        "<Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/>" +
                        "<Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/></Types>");
                    Relationships(zip, "_rels/.rels", "officeDocument", "xl/workbook.xml");
                    Relationships(zip, "xl/_rels/workbook.xml.rels", "worksheet", "worksheets/sheet1.xml");
                    Part(zip, "xl/workbook.xml", "<workbook xmlns='" + Spreadsheet + "' xmlns:r='" + OfficeRelationships +
                        "'><sheets><sheet name='사진 판독 결과' sheetId='1' r:id='rId1'/></sheets></workbook>");
                    using (var stream = zip.CreateEntry("xl/worksheets/sheet1.xml").Open())
                    using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) })) {
                        writer.WriteStartElement("worksheet", Spreadsheet);
                        writer.WriteStartElement("sheetData");
                        WriteRow(writer, 1, "사진 경로", "시리얼 번호", "제조사", "모델명", "판독 상태", "중복", "비고");
                        for (int i = 0; i < rows.Count; i++) {
                            cancel.ThrowIfCancellationRequested();
                            var row = rows[i];
                            WriteRow(writer, i + 2, row.Path, row.Serial, row.Manufacturer, row.Model,
                                row.Status == "read" ? "판독" : row.Status == "unclear" ? "확인 필요" :
                                row.Status == "no_serial" ? "번호 없음" : "파일 오류",
                                duplicates.Contains(row.Serial ?? "") ? "중복 후보" : "", row.Note);
                        }
                        writer.WriteEndElement();
                        writer.WriteStartElement("autoFilter");
                        writer.WriteAttributeString("ref", "A1:G" + (rows.Count + 1).ToString(CultureInfo.InvariantCulture));
                        writer.WriteEndElement();
                        writer.WriteEndElement();
                    }
                }
                return output.ToArray();
            }
        }

        private static void Part(ZipArchive zip, string name, string xml)
        {
            using (var stream = zip.CreateEntry(name).Open())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(xml);
        }

        private static void Relationships(ZipArchive zip, string name, string type, string target)
        {
            Part(zip, name, "<Relationships xmlns='" + PackageRelationships + "'><Relationship Id='rId1' Type='" +
                OfficeRelationships + "/" + type + "' Target='" + target + "'/></Relationships>");
        }

        private static void WriteRow(XmlWriter writer, int row, params string[] cells)
        {
            string index = row.ToString(CultureInfo.InvariantCulture);
            writer.WriteStartElement("row");
            writer.WriteAttributeString("r", index);
            for (int i = 0; i < cells.Length; i++) {
                writer.WriteStartElement("c");
                writer.WriteAttributeString("r", (char)('A' + i) + index);
                // Inline strings preserve leading zeroes and never evaluate cell contents as formulas.
                writer.WriteAttributeString("t", "inlineStr");
                writer.WriteStartElement("is");
                writer.WriteStartElement("t");
                writer.WriteAttributeString("xml", "space", null, "preserve");
                writer.WriteString(System.Text.RegularExpressions.Regex.Replace(cells[i] ?? "", @"_(?=x[\da-fA-F]{4}_)", "_x005F_"));
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
    }

    internal sealed partial class Workspace
    {
        internal async Task<string> SaveImageWorkbook(Obj args, ImageBatchRecord batch, CancellationToken cancel,
            Action<FileChangeEvidence> prepared, Action beforeEffect)
        {
            string path = args.Require("path");
            if (!String.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new IOException(".xlsx 확장자의 작업 폴더 내 새 파일을 지정하세요.");
            Resolve(path);
            byte[] data = await Task.Run(() => ImageWorkbook.Build(batch.Rows, cancel), cancel);
            string detail = "사진 " + batch.Rows.Count + " / " + batch.Paths.Length + "장 판독 결과";
            return await EditFiles("create", args, null, prepared, cancel, review => {
                if (beforeEffect != null) beforeEffect();
                bool accepted = approve(review);
                if (beforeEffect != null) beforeEffect();
                return accepted;
            }, beforeEffect, data, detail);
        }
    }
}
