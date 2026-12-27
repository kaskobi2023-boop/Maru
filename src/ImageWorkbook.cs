using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
            cancel.ThrowIfCancellationRequested();
            var duplicates = ProjectImages.DuplicateSerials(rows);
            var review = rows.Where(row => row.Status != "read" || duplicates.Contains(row.Serial ?? "")).ToList();
            using (var output = new MemoryStream()) {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) {
                    int sheetCount = review.Count == 0 ? 1 : 2;
                    string overrides = "", sheets = "", links = "";
                    for (int i = 1; i <= sheetCount; i++) {
                        string id = i.ToString(CultureInfo.InvariantCulture);
                        string target = "worksheets/sheet" + id + ".xml";
                        string name = i == 1 ? "사진 판독 결과" : "재확인";
                        overrides += "<Override PartName='/xl/" + target + "' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/>";
                        sheets += "<sheet name='" + name + "' sheetId='" + id + "' r:id='rId" + id + "'/>";
                        links += Relationship(id, "worksheet", target);
                        WriteSheet(zip, "xl/" + target, i == 1 ? rows : review, duplicates, cancel);
                    }
                    Part(zip, "[Content_Types].xml", "<Types xmlns='" + ContentTypes +
                        "'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/>" +
                        "<Default Extension='xml' ContentType='application/xml'/>" +
                        "<Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/>" +
                        overrides + "</Types>");
                    Relationships(zip, "_rels/.rels", Relationship("1", "officeDocument", "xl/workbook.xml"));
                    Relationships(zip, "xl/_rels/workbook.xml.rels", links);
                    Part(zip, "xl/workbook.xml", "<workbook xmlns='" + Spreadsheet + "' xmlns:r='" + OfficeRelationships +
                        "'><bookViews><workbookView/></bookViews><sheets>" + sheets + "</sheets></workbook>");
                }
                return output.ToArray();
            }
        }

        private static void WriteSheet(ZipArchive zip, string path, IList<ImageLabel> rows,
            HashSet<string> duplicates, CancellationToken cancel)
        {
            using (var stream = zip.CreateEntry(path).Open())
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) })) {
                writer.WriteStartElement("worksheet", Spreadsheet);
                writer.WriteStartElement("sheetViews");
                writer.WriteStartElement("sheetView");
                writer.WriteAttributeString("workbookViewId", "0");
                writer.WriteStartElement("pane");
                writer.WriteAttributeString("ySplit", "1");
                writer.WriteAttributeString("topLeftCell", "A2");
                writer.WriteAttributeString("activePane", "bottomLeft");
                writer.WriteAttributeString("state", "frozen");
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteStartElement("cols");
                int[] widths = { 44, 28, 20, 28, 18, 16, 52 };
                for (int i = 0; i < widths.Length; i++) {
                    string column = (i + 1).ToString(CultureInfo.InvariantCulture);
                    writer.WriteStartElement("col");
                    writer.WriteAttributeString("min", column);
                    writer.WriteAttributeString("max", column);
                    writer.WriteAttributeString("width", widths[i].ToString(CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("customWidth", "1");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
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

        private static void Part(ZipArchive zip, string name, string xml)
        {
            using (var stream = zip.CreateEntry(name).Open())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(xml);
        }

        private static string Relationship(string id, string type, string target)
        {
            return "<Relationship Id='rId" + id + "' Type='" + OfficeRelationships + "/" + type + "' Target='" + target + "'/>";
        }

        private static void Relationships(ZipArchive zip, string name, string links)
        {
            Part(zip, name, "<Relationships xmlns='" + PackageRelationships + "'>" + links + "</Relationships>");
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
