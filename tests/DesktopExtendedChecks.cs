using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class DesktopExtendedChecks
    {
        static readonly CancellationToken None = CancellationToken.None;
        const string Reason = "purpose-only-520", Caption = "control-name-only-601";
        static Obj Args(string frame = "")
        {
            return new Obj { { "reason", Reason }, { "frame_id", frame }, { "action", "CENTER" },
                { "x", 3 }, { "y", 6 }, { "direction", "DOWN" } };
        }

        static async Task ExpectBadFrame(Task<string> task)
        {
            try { await task; }
            catch (InvalidDataException) { Checks.Assert(true, "input requires valid arguments and a fresh approved capture"); return; }
            throw new Exception("Invalid desktop input was accepted");
        }

        internal static async Task Run()
        {
            int picks = 0, approved = 0, scrolls = 0, moves = 0, captures = 0;
            ChatImage image;
            using (var b = new Bitmap(22, 14)) image = ChatImage.FromClipboardImage(b);
            var first = new DesktopSession.Target {
                Title = "private-window-018",
                Capture = () => new DesktopSession.Snapshot { Image = image, Token = "first-" + (++captures) },
                Controls = ct => Json.Encode(new { controls = new[] { new { role="button", name=Caption } } })
            };
            var second = new DesktopSession.Target {
                Title = "dialog-014",
                Capture = () => new DesktopSession.Snapshot { Image = image, Token = "dialog-" + (++captures) },
                Scroll = (f,x,y,d) => { if (f=="dialog-2" && x==3 && y==6 && d=="DOWN") scrolls++; },
                Window = (f,a) => { if (f=="dialog-3" && a=="CENTER") moves++; }
            };
            var session = DesktopSession.WithTarget(r => ++picks == 1 ? first : picks == 2 ? second : null,
                (title, detail, reason) => { approved++; return title == second.Title && reason == Reason; });
            session.Begin();
            await session.Run("desktop_capture", Args(), "capture", true, None);
            string log = await session.Run("desktop_controls", Args(), "inspect", true, None);
            Checks.Assert(picks == 1 && session.LatestImage == null && !log.Contains(Caption) && !log.Contains(first.Title),
                "control inspection releases pixels without logging the control tree");
            var result = RepairJournal.Result("inspect", log);
            var payload = new Obj { { "model", "test" }, { "input", new object[] { result } } };
            using (var content = new ImageRequestContent(payload, null, "", null, session)) {
                byte[] bytes = await content.ReadAsByteArrayAsync();
                string wire = Encoding.UTF8.GetString(bytes);
                Checks.Assert(bytes.Length == content.Headers.ContentLength && !wire.Contains("data:image/") &&
                    Json.Parse(wire).Items("input").Single().Text("output").Contains(Caption) &&
                    !Json.Encode(payload).Contains(Caption), "control snapshot reaches only the transient text request");
            }
            await ExpectBadFrame(session.Run("desktop_window", Args("first-1"), "spent", false, None));
            await session.Run("desktop_switch", Args(), "switch", false, None);
            Checks.Assert(picks == 2 && captures == 2 && !session.ImageNote.Contains(Caption),
                "switch uses a fresh local grant and replaces the previous window");
            await ExpectBadFrame(session.Run("desktop_window", Args("first-1"), "wrong-window", false, None));
            var invalid = Args("dialog-2");
            invalid["direction"] = "DOWN\nUP";
            await ExpectBadFrame(session.Run("desktop_scroll", invalid, "bad-wheel", false, None));
            await session.Run("desktop_scroll", Args("dialog-2"), "scroll", false, None);
            await ExpectBadFrame(session.Run("desktop_window", Args("dialog-2"), "spent-wheel", false, None));
            await session.Run("desktop_capture", Args(), "new-frame", false, None);
            bool blocked = false;
            try { await session.Run("desktop_window", Args("dialog-3"), "readonly", true, None); }
            catch (InvalidOperationException) { blocked = true; }
            await session.Run("desktop_window", Args("dialog-3"), "move", false, None);
            Checks.Assert(blocked && approved == 2 && scrolls == 1 && moves == 1 && session.LatestImage == null,
                "scroll and window changes are approved actions with one use per frame and respect read-only mode");
            await session.Run("desktop_switch", Args(), "cancel-switch", true, None);
            await session.Run("desktop_switch", Args(), "try-again", true, None);
            await session.Run("desktop_capture", Args(), "denied-capture", true, None);
            Checks.Assert(picks == 3 && captures == 3 && session.ImageNote == null,
                "cancelled reselection ends access without restoring old grants or asking again");
            session.End();
            foreach (string name in new[] { "desktop_controls", "desktop_switch", "desktop_window", "desktop_scroll" }) {
                var step = RepairJournal.Plan(new Obj { { "call_id", "case" }, { "name", name },
                    { "arguments", Json.Encode(Args("private-frame")) } }).Step;
                Checks.Assert(DesktopSession.IsTool(name) && RepairJournal.ReadOnlyTool(name) == DesktopSession.IsReader(name)
                    && DesktopSession.IsInput(name) == (step.Fingerprint != null) && !Json.Encode(step).Contains(Reason),
                    "journal keeps consent and privacy boundaries for " + name);
            }
        }
    }
}
