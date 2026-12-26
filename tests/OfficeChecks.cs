using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class OfficeChecks
    {
        private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string Rel = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>";
        private const string X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        private static void Entry(ZipArchive zip, string name, string content)
        {
            using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) writer.Write(content);
        }

        private static void Fixture(string path, string family, bool root, bool loss, bool dtd = false)
        {
            using (var file = File.Open(path, FileMode.CreateNew))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create)) {
                string main = family == "X" ? "xl/workbook.xml" : family == "W" ? "word/document.xml" : "ppt/presentation.xml";
                string kind = family == "X" ? "spreadsheetml.sheet" : family == "W" ? "wordprocessingml.document" : "presentationml.presentation";
                Entry(zip, "[Content_Types].xml", "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'>" +
                    "<Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/>" +
                    "<Default Extension='xml' ContentType='application/xml'/>" +
                    "<Override PartName='/" + main + "' ContentType='application/vnd.openxmlformats-officedocument." + kind + ".main+xml'/>" +
                    (family == "X" ? "<Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/>" : "") + "</Types>");
                if (root) Entry(zip, "_rels/.rels", Rel + "<Relationship Id='rId1' Type='" + R + "/officeDocument' Target='" + main + "'/></Relationships>");
                if (family == "X") {
                    Entry(zip, main, "<workbook xmlns='" + X + "' xmlns:r='" + R + "'><sheets><sheet name='PRIVATE' sheetId='1' r:id='rId1'/></sheets></workbook>");
                    Entry(zip, "xl/_rels/workbook.xml.rels", Rel + "<Relationship Id='rId1' Type='" + R + "/worksheet' Target='worksheets/sheet1.xml'/>" +
                        "<Relationship Id='rId2' TargetMode='External' Target='https://secret.invalid' Type='" + R + "/hyperlink'/></Relationships>");
                    Entry(zip, "xl/worksheets/sheet1.xml", (dtd ? "<!DOCTYPE worksheet SYSTEM 'file:///PRIVATE'>" : "") +
                        "<worksheet xmlns='" + X + "'><sheetData><row r='1'><c r='A1'>" + (loss ? "" : "<f>1+1</f>") +
                        "<v>2</v></c></row></sheetData></worksheet>");
                } else if (family == "W") {
                    Entry(zip, main, "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>" +
                        (loss ? "" : "PRIVATE") + "</w:t></w:r></w:p></w:body></w:document>");
                } else {
                    Entry(zip, main, "<presentation xmlns='" + P + "' xmlns:r='" + R + "'><sldIdLst><sldId id='256' r:id='rId1'/></sldIdLst></presentation>");
                    Entry(zip, "ppt/_rels/presentation.xml.rels", Rel + "<Relationship Id='rId1' Type='" + R + "/slide' Target='slides/slide1.xml'/></Relationships>");
                    Entry(zip, "ppt/slides/slide1.xml", "<sld xmlns='" + P + "'/>");
                    if (!loss) Entry(zip, "ppt/embeddings/obj.bin", "PRIVATE");
                }
            }
        }

        private static void Compound(string path, bool encrypted)
        {
            var data = new byte[1536];
            new byte[] { 208, 207, 17, 224, 161, 177, 26, 225 }.CopyTo(data, 0);
            data[28] = 254; data[29] = 255; data[30] = 9; data[44] = 1; data[76] = 1;
            BitConverter.GetBytes(-2).CopyTo(data, 1024);
            int pos = 640;
            foreach (string name in encrypted ? new[] { "EncryptionInfo", "EncryptedPackage" } : new[] { "Workbook" }) {
                Encoding.Unicode.GetBytes(name).CopyTo(data, pos);
                data[pos + 64] = (byte)(2 * name.Length + 2);
                data[pos + 66] = 2;
                pos += 128;
            }
            File.WriteAllBytes(path, data);
        }

        private static async Task Refused(Func<Task<string>> run)
        {
            try { await run(); }
            catch (IOException) { return; }
            catch (InvalidDataException) { return; }
            throw new Exception("Expected unsafe or unnecessary Office write to be refused");
        }

        internal static async Task Run(string root)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "office")).FullName;
            bool allow = true;
            int reviews = 0;
            var work = new Workspace(folder, Path.Combine(root, "office-backups"), r => { reviews++; return allow; }, s => {});
            Func<string, Task<string>> inspect = path => OfficeTools.Run("office_inspect", new Obj { { "path", path } }, work, CancellationToken.None, null);
            Func<string, string, bool, Task<string>> copy = (path, dest, repair) => OfficeTools.Run("office_copy",
                new Obj { { "path", path }, { "destination", dest }, { "repair", repair } }, work, CancellationToken.None, null);
            Func<string, string, Task<string>> compare = (path, recovered) => OfficeTools.Run("office_compare",
                new Obj { { "path", path }, { "recovered", recovered } }, work, CancellationToken.None, null);

            Fixture(work.Resolve("good.xlsx"), "X", true, false);
            Fixture(work.Resolve("wrong.docx"), "X", true, false);
            Fixture(work.Resolve("damaged.xlsx"), "X", false, false);
            Fixture(work.Resolve("lost.xlsx"), "X", true, true);
            Fixture(work.Resolve("dtd.xlsx"), "X", true, false, true);
            Compound(work.Resolve("encrypted.xlsx"), true);
            Compound(work.Resolve("legacy.xls"), false);
            string good = await inspect("good.xlsx");
            Checks.Assert(good.Contains("\"structure\":\"checked\"") && good.Contains("\"externalLinksObserved\":1") &&
                !good.Contains("PRIVATE") && !good.Contains("secret.invalid") && reviews == 0, "Office checks package without disclosing content or links");
            Checks.Assert((await inspect("wrong.docx")).Contains("\"extensionMatches\":false") &&
                (await inspect("encrypted.xlsx")).Contains("encryptedPackage") && (await inspect("legacy.xls")).Contains("legacyStreamObserved"),
                "Office distinguishes extension mismatch, encrypted container and legacy stream");
            Checks.Assert((await inspect("dtd.xlsx")).Contains("DTD"), "Office prohibits DTD");
            string selected = Path.Combine(root, "selected.xlsx"), sibling = Path.Combine(root, "sibling.xlsx");
            File.Copy(work.Resolve("good.xlsx"), selected);
            File.Copy(selected, sibling);
            await Refused(() => inspect(selected));
            work.SetDocuments(new[] { selected });
            Checks.Assert((await inspect(selected)).Contains("\"structure\":\"checked\""), "Office permits the selected external document");
            await Refused(() => inspect(sibling));
            work.SetDocuments(null);
            await Refused(() => inspect(selected));
            using (var file = File.Open(work.Resolve("many.xlsx"), FileMode.CreateNew))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create)) {
                for (int i = 0; i < 4097; i++) zip.CreateEntry(i.ToString());
            }
            Checks.Assert((await inspect("many.xlsx")).Contains("한도"), "Office bounds ZIP directory before expanding entries");
            File.Copy(work.Resolve("good.xlsx"), work.Resolve("broken.xlsx"));
            using (var file = File.Open(work.Resolve("broken.xlsx"), FileMode.Open, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Update)) zip.GetEntry("xl/worksheets/sheet1.xml").Delete();
            Checks.Assert((await inspect("broken.xlsx")).Contains("관계 대상 항목 누락"), "Office reports missing relationship targets");
            using (File.Open(work.Resolve("good.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Checks.Assert((await inspect("good.xlsx")).Contains("\"exclusiveReadBlocked\":true"), "Office reports lock without forced release");
            await Refused(() => copy("good.xlsx", "../outside.xlsx", false));
            await Refused(() => copy("good.xlsx", "lost.xlsx", false));
            await Refused(() => copy("good.xlsx", "run.exe", false));
            Checks.Assert(reviews == 0, "Office rejects unsafe destination before approval");
            allow = false;
            Checks.Assert((await copy("good.xlsx", "denied.xlsx", false)).Contains("거절") && !File.Exists(work.Resolve("denied.xlsx")), "Office declines copy");
            allow = true;
            await Refused(() => copy("good.xlsx", "unnecessary.xlsx", true));
            await Refused(() => copy("encrypted.xlsx", "repair.xlsx", true));
            await Refused(() => copy("dtd.xlsx", "repair.xlsx", true));
            string corrected = await copy("wrong.docx", "corrected.xlsx", true);
            Checks.Assert(corrected.Contains("correctExtension") && corrected.Contains("\"identicalBytes\":true"), "Office corrects extension only");
            byte[] before = File.ReadAllBytes(work.Resolve("damaged.xlsx"));
            string restored = await copy("damaged.xlsx", "restored.xlsx", true);
            Checks.Assert(restored.Contains("restoreRootRelationship") && restored.Contains("\"reopened\":true") &&
                restored.Contains("\"officeReopenVerified\":false") && restored.Contains("\"originalUnchanged\":true") &&
                before.SequenceEqual(File.ReadAllBytes(work.Resolve("damaged.xlsx"))), "Office restores missing root, reopens ZIP, preserves original");
            string result = await compare("damaged.xlsx", "lost.xlsx");
            Checks.Assert(result.Contains("\"observedLosses\":{\"formulas\":1}") && result.Contains("\"comparable\":true"),
                "Office flags lost formula in separate recovery");
            string legacy = await copy("legacy.xls", "work.xls", false);
            Checks.Assert(legacy.Contains("\"identicalBytes\":true") && legacy.Contains("\"comparable\":false"), "Office copies legacy file without claiming content verification");
            Fixture(work.Resolve("before.docx"), "W", true, false);
            Fixture(work.Resolve("after.docx"), "W", true, true);
            Fixture(work.Resolve("before.pptx"), "P", true, false);
            Fixture(work.Resolve("after.pptx"), "P", true, true);
            string word = await compare("before.docx", "after.docx");
            string slides = await compare("before.pptx", "after.pptx");
            Checks.Assert(word.Contains("\"observedLosses\":{\"textCharacters\":7}") && !word.Contains("PRIVATE") &&
                slides.Contains("\"observedLosses\":{\"embedded\":1}") && slides.Contains("\"slides\":1"), "Office compares Word text counts and PowerPoint embedded data");
            using (var cancel = new CancellationTokenSource()) {
                int calls = 0;
                try {
                    await OfficeTools.Run("office_copy", new Obj { { "path", "good.xlsx" }, { "destination", "cancel.xlsx" } },
                        work, cancel.Token, () => { if (++calls == 3) cancel.Cancel(); });
                    throw new Exception("Office cancellation ignored");
                } catch (OperationCanceledException) { }
            }
            Checks.Assert(!File.Exists(work.Resolve("cancel.xlsx")) && !Directory.EnumerateFiles(folder, ".office-*").Any(), "Office cancellation before publish cleans its own file");
        }
    }
}
