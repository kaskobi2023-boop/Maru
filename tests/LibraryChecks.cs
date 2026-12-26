using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class LibraryChecks
    {
        private sealed class Mock : HttpMessageHandler
        {
            internal int Round;
            private string selected;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                var body = Json.Parse(await request.Content.ReadAsStringAsync());
                var tools = body.Items("tools").Single().Items("tools").ToArray();
                var names = tools.Select(t => t.Text("name")).ToArray();
                Obj[] items = body.Items("input").ToArray();
                object reply;
                if (++Round == 1) {
                    Checks.Assert(names.Contains("skill_find") && names.Contains("skill_read") && names.Contains("case_search") && !names.Contains("learn_search") &&
                        !names.Contains("office_copy") && !names.Contains("patch_install"), "skills add no write or web capability in read-only mode");
                    string schema = tools.Single(t => t.Text("name") == "skill_read").Text("description");
                    Checks.Assert(schema.Contains("office-repair") && !schema.Contains("KB2687455") && !schema.Contains("odbc-repair"),
                        "catalog exposes enabled names and short descriptions only");
                    Console.WriteLine("Maru skill catalog " + schema.Length + " chars");
                }
                if (Round == 1) reply = Call("skill_find", new { query = "KB2687455" });
                else if (Round == 2 || Round == 3) {
                    if (Round == 2) {
                        var lookup = Json.Parse(items.Last().Text("output"));
                        selected = lookup.Items("matches").First(m => m.Text("name") == "office-repair").Require("reference");
                        Checks.Assert(!items.Last().Text("output").Contains("untrusted_reference") &&
                            selected == "references/office-updates.md", "model finds a targeted reference without loading its body");
                    }
                    reply = Call("skill_read", new { name = "office-repair", reference = selected });
                } else if (Round == 4) {
                    Checks.Assert(items.Count(i => i.Text("output").Contains("KB2687455")) == 1 &&
                        items.Last().Text("output").Contains("already_in_context"), "duplicate skill body omitted across model steps");
                    reply = Call("learn_search", new { query = "office", reason = "blocked" });
                } else if (Round == 5) {
                    Checks.Assert(items.Last().Text("output").Contains("읽기 전용"), "unoffered MCP call denied before transport");
                    reply = Call("case_search", new { query = "sample-app" });
                } else {
                    Checks.Assert(Round == 6 && items.Last().Text("output").Contains("synthetic-result"), "explicitly saved repair evidence available to model");
                    reply = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "확인" } } };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: " +
                    Json.Encode(new { type = "response.completed", response = new { status = "completed", output = new[] { reply } } }) +
                    "\n\n", Encoding.UTF8, "text/event-stream") };
            }
            private object Call(string name, object args)
            {
                return new { type = "function_call", @namespace = "local", name, call_id = "skill-" + Round, arguments = Json.Encode(args) };
            }
        }

        internal static async Task Run(string root)
        {
            string home = Directory.CreateDirectory(Path.Combine(root, "test-library")).FullName;
            var lib = MaruLibrary.Open(home, "demo-a");
            string version = typeof(Checks).Assembly.GetName().Version.ToString(3);
            Checks.Assert(!lib.UseCases && !lib.Learn && !lib.Imported.Any() && lib.Active.Count() == 10 &&
                lib.Active.Select(e => e.Name).Distinct().Count() == 10 && lib.Active.All(e => e.Version == version), "ten built-in skills, all connections off");
            try { lib.Import(lib.Active.First()); throw new Exception("overwrote built-in skill"); }
            catch (InvalidDataException) { }
            var ext = SkillEntry.Parse("---\nname: sample-manual\ndescription: test manual\n---\nTest data, no execution.");
            ext.Source = "test"; ext.Version = "fixed";
            ext.References.Add("references/test.txt", "This is synthetic reference text.");
            lib.Import(ext);
            lib.Cases.Add(new RepairCase { Product = "sample-app", Version = "1", Symptom = "sample", Evidence = "test", Action = "test",
                Verified = "synthetic-result", Ineffective = "synthetic-attempt" });
            lib.Learn = true; lib.UseCases = true;
            lib.Disabled.Add("odbc-repair");
            lib.Save();
            lib = MaruLibrary.Open(home, "demo-a");
            Checks.Assert(lib.Learn && lib.UseCases && lib.Cases.Count == 1 && lib.Imported.Count == 1 &&
                !Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(home, "*.dat").Single())).Contains("synthetic-result"),
                "optional local library saved encrypted");
            var different = MaruLibrary.Open(home, "demo-b");
            Checks.Assert(!different.Learn && !different.UseCases && different.Cases.Count == 0 && !different.Imported.Any(), "separate account scope");
            var args = new Obj { { "name", "sample-manual" }, { "reference", "" } };
            string main = lib.Read(args, new object[0]);
            args["reference"] = "references/test.txt";
            Checks.Assert(main.Contains("Test data") && !main.Contains("synthetic reference") &&
                lib.Read(args, new object[0]).Contains("synthetic reference"), "references only when explicitly selected");
            args["reference"] = "../secret";
            try { lib.Read(args, new object[0]); throw new Exception("read outside reference set"); }
            catch (InvalidDataException) { }
            args["name"] = "odbc-repair"; args["reference"] = "";
            try { lib.Read(args, new object[0]); throw new Exception("read disabled skill"); }
            catch (InvalidOperationException) { }
            SkillTopicChecks.Run(lib);
            var mock = new Mock();
            using (var service = new Service(mock)) {
                var work = new Workspace(home, null, r => { throw new Exception("no external call"); }, delegate { });
                var worker = new Agent(service, work, delegate { }) { Library = lib };
                await worker.Ask("$office-repair test", "mock", ct => Task.FromResult("fixture"), CancellationToken.None, readOnly: true);
                Checks.Assert(mock.Round == 6 && worker.SkillCharacters > main.Length && worker.LearnCharacters > 0,
                    "retained skill and MCP tool outputs measured separately");
                Console.WriteLine("Maru skill results " + worker.SkillCharacters + " chars");
            }
            lib.Cases.Clear(); lib.Save();
            Checks.Assert(!MaruLibrary.Open(home, "demo-a").Cases.Any(), "removal persists");
        }
    }
}
