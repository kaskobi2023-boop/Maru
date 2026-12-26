using System;
using System.Collections.Generic;
using System.Linq;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class HistoryLookupChecks
    {
        private static Obj Args(int turn, int item, int offset = 0)
        {
            return new Obj { { "turn", turn }, { "item", item }, { "offset", offset } };
        }

        private static Obj Get(ChatRecord chat, int turn, int item, int offset = 0)
        {
            return Json.Parse(HistoryLookup.Read(chat, Args(turn, item, offset)));
        }

        private static bool Denied(ChatRecord chat, Obj args)
        {
            try { HistoryLookup.Read(chat, args); }
            catch (ArgumentException) { return true; }
            return false;
        }

        private static Obj Call(string id, string tool)
        {
            return new Obj { { "type", "function_call" }, { "name", tool }, { "call_id", id },
                { "arguments", "{\"text\":\"DO_NOT_REPLAY\"}" } };
        }

        internal static void Run(string root)
        {
            var chat = ChatRecord.New("DO_NOT_REPLAY", root, "DO_NOT_REPLAY");
            var items = new List<object>();
            chat.Turns.Add(items);
            string longText = new string('가', 4095) + "\U0001F642" + new string('나', 19903);
            items.Add(new Obj { { "role", "user" }, { "content", "첫 요청" } });
            items.Add(new Obj { { "type", "reasoning" }, { "encrypted_content", "DO_NOT_REPLAY" }, { "content", "DO_NOT_REPLAY" } });
            items.Add(Call("file", "local.read"));
            items.Add(RepairJournal.Result("file", longText));
            items.Add(new Obj { { "role", "user" }, { "content", "보고만 해 줘" } });
            items.Add(Json.Parse(@"{""role"":""assistant"",""type"":""message"",""content"":[
                {""type"":""output_text"",""text"":""정상""},{""type"":""output_image"",""text"":""DO_NOT_REPLAY""},
                {""type"":""output_text"",""text"":""입니다""}]}"));
            items.Add(new Obj { { "role", "system" }, { "content", "DO_NOT_REPLAY" } });
            items.Add(Call("desk", "desktop_type"));
            items.Add(RepairJournal.Result("desk", "DO_NOT_REPLAY"));
            items.Add(Call("history", "history_read"));
            items.Add(RepairJournal.Result("history", "DO_NOT_REPLAY"));
            items.Add(RepairJournal.Result("no-match", "DO_NOT_REPLAY"));
            items.Add(Call("log", "read_log"));
            items.Add(RepairJournal.Result("log", "password=DO_NOT_REPLAY"));
            items.Add(new Obj { { "role", "user" }, { "content", "Authorization: Bearer DO_NOT_REPLAY" } });
            items.Add(new Obj { { "role", "user" }, { "content", "data:image/png;base64,DO_NOT_REPLAY" } });
            string original = Json.Encode(chat);
            var index = Get(chat, 1, 0);
            Checks.Assert(!Json.Encode(index).Contains("DO_NOT_REPLAY") &&
                index.Items("items").Select(i => (int)i.Number("item")).SequenceEqual(new[] { 1, 4, 5, 6 }),
                "history index returns stable original item IDs for visible messages and eligible tool results only");
            Checks.Assert(Get(chat, 1, 1).Text("text") == "첫 요청" && Get(chat, 1, 5).Text("kind") == "steering" &&
                Get(chat, 1, 5).Text("text") == "보고만 해 줘" && Get(chat, 1, 6).Text("text") == "정상입니다",
                "history lookup recovers visible user, steering and assistant content without media");
            string rebuilt = "";
            int offset = 0;
            for (int p = 0; p < 10 && offset != -1; p++) {
                var piece = Get(chat, 1, 4, offset);
                string text = piece.Text("text");
                if (piece.Text("tool") != "read" || text.Length > 4096 || text.Length == 0 ||
                    Char.IsHighSurrogate(text.Last()) || Char.IsLowSurrogate(text[0])) throw new Exception("Invalid lookup page");
                rebuilt += text;
                offset = (int)piece.Number("next");
            }
            Checks.Assert(rebuilt == longText && offset == -1 && Json.Encode(chat) == original,
                "history lookup pages a full 24k tool result without altering the original or splitting surrogate pairs");
            Checks.Assert(new[] { 2, 3, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }.All(id => Denied(chat, Args(1, id))) &&
                Denied(chat, Args(1, 14, 9)), "reasoning, hidden calls, recursive results, credentials and stale desktop data cannot be paged back");
            var extra = Args(1, 1);
            extra["thread"] = "unrelated";
            var broken = Args(1, 1);
            broken["offset"] = "0";
            Checks.Assert(new[] { extra, broken, Args(0, 1), Args(-1, 0), Args(2, 0), Args(1, 17), Args(1, 1, -1),
                Args(1, 4, 4096), Args(1, 1, Int32.MaxValue) }.All(arg => Denied(chat, arg)),
                "lookup rejects foreign selectors, out-of-range IDs and malformed cursors");
            for (int n = 0; n < 27; n++) items.Add(new Obj { { "role", "user" }, { "content", "추가 " + n } });
            for (int n = 0; n < 25; n++) chat.Turns.Add(new List<object> {
                new Obj { { "role", "user" }, { "content", "질문 " + n } }
            });
            chat.Turns.Last()[0] = new Obj { { "role", "user" }, { "content", @"{""refresh_token"":""DO_NOT_REPLAY""}" } };
            var restored = Json.Decode<ChatRecord>(Json.Encode(chat));
            Checks.Assert(!Json.Encode(Get(restored, 0, 0)).Contains("DO_NOT_REPLAY") && Denied(restored, Args(26, 1, 18)),
                "turn previews and direct offsets withhold credential-shaped content after restoration");
            var seen = new List<int>();
            offset = 0;
            while (offset >= 0 && seen.Count < 32) {
                var page = Get(restored, 0, 0, offset);
                seen.AddRange(page.Items("turns").Select(r => (int)r.Number("turn")));
                offset = (int)page.Number("next");
            }
            Checks.Assert(offset == -1 && seen.SequenceEqual(Enumerable.Range(1, 26).Reverse()),
                "lookup paginates restored turns newest first independently of the UI page");
            seen.Clear();
            offset = 0;
            while (offset >= 0 && seen.Count < 35) {
                var page = Get(restored, 1, 0, offset);
                seen.AddRange(page.Items("items").Select(r => (int)r.Number("item")));
                offset = (int)page.Number("next");
            }
            Checks.Assert(offset == -1 && seen.SequenceEqual(new[] { 1, 4, 5, 6 }.Concat(Enumerable.Range(17, 27))),
                "lookup cursor crosses hidden items without renumbering results");
        }
    }
}
