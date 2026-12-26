using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class HistoryProgressChecks
    {
        private static List<object> User(string text)
        {
            return new List<object> { new Obj { { "role", "user" }, { "content", text } } };
        }

        internal static void Run(string root)
        {
            var call = new Obj { { "name", "verify_launch" }, { "arguments", Json.Encode(new { path = "app.exe" }) } };
            var originalId = RepairJournal.Plan(call).Step.Fingerprint;
            call["arguments"] = Json.Encode(new { path = "app.exe", observe_seconds = 45 });
            Checks.Assert(RepairJournal.Plan(call).Step.Fingerprint == originalId && originalId != null,
                "new observation durations do not bypass an uncertain legacy launch");
            string dir = Path.Combine(root, "progress-archive");
            var store = new History(dir, "test");
            var chat = ChatRecord.New("test", root, "first");
            for (int i = 0; i < 75; i++) chat.Turns.Add(User(new string('글', 1000) + i));
            store.Save(chat);
            var file = Directory.GetFiles(dir, chat.Id + ".dat", SearchOption.AllDirectories).Single();
            var tail = Path.ChangeExtension(file, ".tail");
            var original = File.ReadAllBytes(file);
            chat.Turns.Add(User("tail-secret"));
            chat.LaunchTargets = new List<string> { @"C:\fixture.exe" };
            chat.Pending = true;
            store.Checkpoint(chat);
            chat.Turns.Last().Add(User("steer-secret")[0]);
            store.Checkpoint(chat);
            var bytes = File.ReadAllBytes(tail);
            Checks.Assert(File.ReadAllBytes(file).SequenceEqual(original) && bytes.Length < original.Length / 10 &&
                !Encoding.UTF8.GetString(bytes).Contains("tail-secret"), "only encrypted in-flight turn written over a long transcript");
            var reopened = new History(dir, "test").Read(chat.Id);
            Checks.Assert(reopened.Pending && reopened.Turns.Count == 76 && reopened.Turns.Last().Count == 2 &&
                reopened.LaunchTargets.Single() == chat.LaunchTargets.Single(), "reopen after pending write merges draft, steering and launch targets");
            reopened.Turns.Add(User("resumed"));
            store.Checkpoint(reopened);
            reopened.Turns.Last().Add(User("more")[0]);
            store.Checkpoint(reopened);
            var again = store.Read(chat.Id);
            Checks.Assert(again.Turns.Count == 77 && again.Turns[75].Count == 2 && again.Turns[76].Count == 2,
                "recovered tail is preserved on subsequent checkpoint");
            again.Turns.Add(User("after second restart"));
            store.Checkpoint(again);
            Checks.Assert(store.Read(chat.Id).Turns[76].Count == 2, "first-turn replacement survives a later append");
            again.Pending = false;
            store.Save(again);
            Checks.Assert(!File.Exists(tail) && !store.Read(chat.Id).Pending, "completed transcript merges and retires sidecar");
            File.WriteAllBytes(tail, bytes);
            Checks.Assert(store.Read(chat.Id).Turns.Count == 78 && !store.Read(chat.Id).Pending,
                "stale sidecar cannot supersede a committed transcript");
            store.Delete(chat.Id);
            Checks.Assert(!File.Exists(file) && !File.Exists(tail), "thread delete removes progress file");

            // Simulate an untouched 1.0.9 record, which did not have a generation or a launch-target field.
            Profile.WriteProtected(file, new { Id = chat.Id, Folder = root, Account = "test", Title = "old",
                Turns = new[] { User("old-user") } });
            chat = store.Read(chat.Id);
            chat.Pending = true;
            chat.Turns.Add(User("new-user"));
            store.Checkpoint(chat);
            Checks.Assert(store.Read(chat.Id).Turns.Count == 2 && store.Read(chat.Id).CommitId != null,
                "legacy transcript upgrades on first write");
        }
    }
}
