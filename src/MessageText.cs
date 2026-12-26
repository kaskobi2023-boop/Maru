using System;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Maru
{
    // Plain text is escaped before adding our own small set of formatting controls.
    // RTF is generated locally. A reply cannot insert RTF objects, links or commands.
    internal sealed class MessageText : RichTextBox
    {
        private static readonly Regex Inline = new Regex(@"(`[^`\n]+`|\*\*.+?\*\*)");
        private string previous, previousStyle;
        private int measured;
        internal Action<int> Wheel;

        public MessageText()
        {
            BorderStyle = BorderStyle.None;
            ReadOnly = true;
            DetectUrls = false;
            HideSelection = false;
            WordWrap = true;
            TabStop = true;
            Multiline = true;
            ScrollBars = RichTextBoxScrollBars.None;
            BackColor = Color.White;
            Font = Design.Type(16);
            ContentsResized += delegate(object sender, ContentsResizedEventArgs e) { measured = e.NewRectangle.Height; };
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Wheel != null && ScrollBars == RichTextBoxScrollBars.None) Wheel(e.Delta);
            else base.OnMouseWheel(e);
        }

        private static void Literal(StringBuilder s, string value)
        {
            foreach (char c in value) {
                if (c == '\\' || c == '{' || c == '}') s.Append('\\').Append(c);
                else if (c == '\t') s.Append(@"\tab ");
                else if (c >= 128) s.Append(@"\u").Append((int)unchecked((short)c)).Append('?');
                else if (c >= 32) s.Append(c);
            }
        }

        private static void Styled(StringBuilder s, string value, bool bold)
        {
            foreach (string part in Inline.Split(value)) {
                if (part.Length >= 2 && part[0] == '`' && part[part.Length - 1] == '`') {
                    s.Append(@"{\cf3\highlight4 ");
                    Literal(s, part.Substring(1, part.Length - 2));
                    s.Append('}');
                } else if (!bold && part.Length > 4 && part.StartsWith("**") && part.EndsWith("**")) {
                    s.Append(@"{\b ");
                    Styled(s, part.Substring(2, part.Length - 4), true);
                    s.Append('}');
                } else Literal(s, part);
            }
        }

        private static string FormatText(string value, string style)
        {
            var s = new StringBuilder(@"{\rtf1\ansi\deff0\uc1{\fonttbl{\f0\fnil ");
            Literal(s, Design.Type(16).Name);
            s.Append(@";}{\f1\fmodern Consolas;}}{\colortbl;\red28\green37\blue52;\red74\green88\blue108;\red27\green90\blue169;\red234\green242\blue254;\red179\green53\blue45;}");
            bool markdown = style == "answer" || style == "summary";
            bool code = false, first = true;
            foreach (string raw in value.Replace("\r\n", "\n").Replace('\r','\n').Split('\n')) {
                string line = raw;
                if (markdown && line.TrimStart().StartsWith("```")) { code = !code; continue; }
                if (!first) s.Append(@"\par ");
                first = false;
                s.Append(@"\pard\sl315\slmult1\f0\b0\highlight0");
                s.Append(style == "error" ? @"\cf5" : style == "answer" || style == "user" ? @"\cf1" : @"\cf2");
                s.Append(style == "answer" || style == "user" ? @"\fs25 " : @"\fs22 ");
                if (code || style == "detail") {
                    s.Append(code ? @"\li180\f1\fs22\highlight4 " : @"\f1\fs21 ");
                    Literal(s, line);
                } else if (markdown) {
                    var heading = Regex.Match(line, @"^#{1,6}\s+");
                    if (heading.Success) {
                        s.Append(@"\b\fs27 ");
                        line = line.Substring(heading.Length);
                    } else if (line.StartsWith("- ") || line.StartsWith("* ")) {
                        s.Append(@"\li280\fi-280 ");
                        line = "•   " + line.Substring(2);
                    }
                    Styled(s, line, false);
                } else Literal(s, line);
            }
            return s.Append('}').ToString();
        }

        internal int Fit(int x, int y, int width, string value, string style, int unit, int limit)
        {
            bool different = previous != value || previousStyle != style;
            bool resized = Width != width;
            if (different || resized) {
                ScrollBars = RichTextBoxScrollBars.None;
                Width = Math.Max(1, width);
                if (different) {
                    previous = value;
                    previousStyle = style;
                    Rtf = FormatText(value, style);
                    Select(0, 0);
                    ClearUndo();
                }
                // Request a fresh wrapped height even if the first layout happened off screen.
                if (!IsHandleCreated) CreateControl();
                var last = GetPositionFromCharIndex(TextLength);
                int wanted = Math.Max(measured + 2, last.Y + unit);
                Height = Math.Max(unit, Math.Min(limit, wanted));
                if (wanted > limit) ScrollBars = RichTextBoxScrollBars.ForcedVertical;
            }
            Location = new Point(x, y);
            return Height;
        }
    }
}
