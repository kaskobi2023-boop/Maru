using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class SkillTopicChecks
    {
        private static Obj Find(MaruLibrary lib, string term)
        {
            return Json.Parse(lib.Find(new Obj { { "query", term } }));
        }
        private static void Hit(MaruLibrary lib, string term, string expected)
        {
            var hits = Find(lib, term).Items("matches").ToArray();
            Checks.Assert(hits.Length <= 5 && hits.Any(t => t.Text("name") == expected), "offline lookup " + term + " -> " + expected);
        }
        private static string Read(MaruLibrary lib, string name, string reference)
        {
            return lib.Read(new Obj { { "name", name }, { "reference", reference } }, new object[0]);
        }

        internal static void Run(MaruLibrary library)
        {
            var lib = new MaruLibrary();
            string intro = Read(lib, "office-repair", "");
            Checks.Assert(lib.Active.All(e => e.Embedded && e.Body == null && e.References == null) &&
                intro.Contains("references/office-updates.md") && !intro.Contains("KB2687455") &&
                !SkillTopic.IndexLoaded, "catalog and overview load neither reference index nor bodies");
            var topics = SkillTopic.All.ToArray();
            Checks.Assert(topics.Length >= 50 && topics.Length <= 100 && topics.All(t => lib.Active.Any(e => e.Name == t.Name)) &&
                topics.GroupBy(t => t.Name + "/" + t.Reference).All(g => g.Count() == 1), "all topic keys point to unique built-in articles");
            int total = 0, longest = 0;
            foreach (var s in lib.Active) {
                var rows = topics.Where(t => t.Name == s.Name).ToArray();
                string main = s.MainText();
                bool ok = rows.Length >= 5 && main.Length <= 1300;
                foreach (var t in rows) {
                    string json = Read(lib, s.Name, t.Reference);
                    string value = Json.Parse(json).Text("untrusted_reference");
                    total += value.Length;
                    longest = Math.Max(longest, value.Length);
                    ok &= value.StartsWith("# " + t.Title + "\n", StringComparison.Ordinal) && value.Length >= 350 &&
                        value.Length < 6000 && !value.Contains("검색어 ·") && t.Keywords.Length > 1 && main.Contains(t.Reference) &&
                        Json.Parse(json).Text("reference") == t.Reference && Json.Parse(json).Text("version") == s.Version;
                }
                Checks.Assert(ok, "valid links, title, metadata and isolated retrieval for " + s.Name + " (" + rows.Length + ")");
            }
            Console.WriteLine("Reference count=" + topics.Length + ", characters=" + total + ", longest=" + longest +
                ", catalog=" + lib.Catalog().Length + ", overview=" + intro.Length);
            Hit(lib, "KB2687455", "office-repair");
            Hit(lib, "3010", "installer-repair");
            Hit(lib, "0XC000007B", "dll-runtime");
            Hit(lib, "0x80040154", "com-activex");
            Hit(lib, "VirtualStore", "legacy-software");
            Hit(lib, "SampleViewer.exe", "pacs-emr");
            Hit(lib, "EMR SampleReport.ocx", "pacs-emr");
            Hit(lib, "MSCOMM32.OCX", "pacs-emr");
            Hit(lib, "IM002", "odbc-repair");
            Hit(lib, "SMB", "network-diagnostics");
            Hit(lib, "이벤트", "windows-repair");
            Hit(lib, "복원", "repair-verification");
            Checks.Assert(!Find(lib, "Office KB00000000000").Items("matches").Any() &&
                !Find(library, "IM002").Items("matches").Any(t => t.Text("name") == "odbc-repair"),
                "no fabricated or disabled article on empty or ambiguous lookup");
            foreach (string path in new[] { @"C:\unlisted.txt", "references/../../SKILL.md", "references/launch.md", "references/office-updates.md\0" }) {
                try { Read(lib, "office-repair", path); throw new Exception("unexpected article " + path); }
                catch (InvalidDataException) { }
            }
            lib.Disabled.Add("pacs-emr");
            try { Read(lib, "pacs-emr", "references/viewer.md"); throw new Exception("disabled skill readable"); }
            catch (InvalidOperationException) { }
            Checks.Assert(!Find(lib, "SampleViewer.exe").Items("matches").Any(), "disabled clinical skill excluded from local model index");
            lib.Disabled.Remove("pacs-emr");
            string hint = library.Find(new Obj { { "query", "sample-app synthetic-attempt" } });
            Checks.Assert(hint.Contains("case_search_available") && !hint.Contains("synthetic-result") &&
                !hint.Contains("synthetic-attempt"), "matching case hint discloses neither attempts nor evidence");
            library.UseCases = false;
            Checks.Assert(!library.Find(new Obj { { "query", "sample-app" } }).Contains("case_search"), "case lookup opt-out applies to hints");
            library.UseCases = true;
            string example = Read(lib, "pacs-emr", "references/emr-view.md");
            var jobs = Enumerable.Range(0, 3).Select(n => Task.Run(() => Read(lib, "pacs-emr", "references/emr-view.md"))).ToArray();
            Task.WaitAll(jobs);
            Checks.Assert(jobs.All(j => j.Result == example) && example.Contains("SampleReport.ocx") && !example.Contains("SampleLayout.ini"),
                "three parallel reads isolate a single article and share immutable index");
        }

        internal static void Render(string root, Action<Control,string> capture, Action pump)
        {
            string home = Directory.CreateDirectory(Path.Combine(root, "topics-ui")).FullName;
            var data = MaruLibrary.Open(home, "offline");
            data.Disabled.Add("pacs-emr");
            using (var f = new LibraryDialog(data)) {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-4000, -4000);
                f.ShowInTaskbar = false;
                f.Show();
                var tabs = f.Controls.Cast<Control>().SelectMany(c => c.Controls.OfType<TabControl>()).Single();
                tabs.SelectedIndex = 1;
                pump();
                var search = (TextBox)f.Controls.Find("topicQuery", true).Single();
                var results = (ListBox)f.Controls.Find("topicList", true).Single();
                var preview = (TextBox)f.Controls.Find("articlePreview", true).Single();
                var choose = (Button)f.Controls.Find("useArticle", true).Single();
                search.Text = "NoSuchArticle001";
                Checks.Assert(results.Items.Count == 0 && !choose.Enabled, "unmatched topic clears selection");
                search.Text = "PACS";
                pump();
                Checks.Assert(results.Items.Count >= 5 && preview.TextLength > 0, "local article browser can preview disabled skill without changing it");
                capture(f, "topics");
                search.Text = "SampleReport.ocx";
                pump();
                Checks.Assert(results.Items.Count == 1 && preview.Text.Contains("SampleReport.ocx") && choose.Text.Contains("켜고"),
                    "article preview follows error search and discloses re-enabling");
                choose.PerformClick();
                Checks.Assert(f.Selection == "pacs-emr (references/emr-view.md 참고)" &&
                    !MaruLibrary.Open(home, "offline").Disabled.Contains("pacs-emr"), "user inserts one article path and enables chosen skill");
            }
        }
    }
}
