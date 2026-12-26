using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Maru
{
    internal sealed class ConversationView : Panel
    {
        private sealed class Entry
        {
            internal string Kind, Body, Result, Input;
            internal bool Expanded;
            internal bool Failed {
                get {
                    string s = Result ?? "";
                    return s.StartsWith("도구 오류") || s.StartsWith("프로그램 시작 실패") || s.StartsWith("사용자가") || s.StartsWith("일치하는 부분이") ||
                        (s.StartsWith("종료 코드 ") && !s.StartsWith("종료 코드 0"));
                }
            }
        }

        private sealed class Turn
        {
            internal string Question;
            internal bool Steering;
            internal readonly List<Entry> Items = new List<Entry>();
            internal bool Done, Interrupted;
            internal bool? Expanded;
            internal int StepStart = -1; // Follow the newest steps until the user pages back.
            internal int Top;
        }

        private sealed class Band
        {
            internal int Top, Bottom;
            internal readonly List<Action<Graphics>> Paints = new List<Action<Graphics>>();
            internal readonly List<string> Keys = new List<string>();
        }

        private sealed class Sheet : Panel
        {
            internal int Origin;
            internal readonly List<Band> Bands = new List<Band>();
            internal Sheet()
            {
                BackColor = Color.White;
                // A double buffer for an entire tall page can exhaust a 32-bit address space.
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            }
            protected override void OnPaintBackground(PaintEventArgs e) { }
            protected override void OnPaint(PaintEventArgs e)
            {
                var clip = e.ClipRectangle;
                if (Parent != null) clip.Intersect(new Rectangle(-Left, -Top, Parent.Width, Parent.Height));
                if (clip.Width <= 0 || clip.Height <= 0) return;
                using (var buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, clip)) {
                    var graphics = buffer.Graphics;
                    graphics.Clear(BackColor);
                    graphics.TranslateTransform(0, -Origin);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    foreach (var band in Bands) {
                        if (band.Top >= clip.Bottom + Origin) break;
                        if (band.Bottom > clip.Top + Origin)
                            foreach (var draw in band.Paints) draw(graphics);
                    }
                    buffer.Render(e.Graphics);
                }
            }
        }

        private sealed class Row : Button
        {
            internal string Icon, Caption, Detail, State;
            internal bool Expanded, Header, Warning;
            internal Action Press;
            private bool hover;
            public Row()
            {
                DoubleBuffered = true;
                FlatStyle = FlatStyle.Flat;
                Cursor = Cursors.Hand;
                BackColor = Color.White;
                UseMnemonic = false;
                Click += delegate { if (Press != null) Press(); };
            }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                float scale = g.DpiX / 96f;
                Func<int,int> p = v => (int)Math.Round(v * scale);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.White);
                if (Header || hover) Design.Fill(g, ClientRectangle, p(11), hover ? Color.FromArgb(236,241,248) : Design.Light);
                int mid = Height / 2;
                if (Icon == "saved") {
                    using (var border = new Pen(Design.Line))
                    using (var frame = Design.Round(new RectangleF(0,0,Width-1,Height-1),p(13))) g.DrawPath(border,frame);
                    Design.Fill(g,new Rectangle(p(12),mid-p(17),p(34),p(34)),p(9),Bubble);
                    Design.Glyph(g,"file",new Rectangle(p(19),mid-p(10),p(20),p(20)),Design.Blue);
                    Draw(g,Caption,Design.Type(15,true),new Rectangle(p(58),0,Width-p(211),Height),Design.Ink);
                    Draw(g,"폴더에서 보기",Design.Type(14),new Rectangle(Width-p(127),0,p(95),Height),Design.Gray);
                    using (var pen = new Pen(Design.Gray,1.5f*scale)) {
                        int cx = Width-p(23);
                        g.DrawLines(pen,new[] {new Point(cx-p(3),mid-p(5)),new Point(cx+p(2),mid),new Point(cx-p(3),mid+p(5))});
                    }
                    if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle);
                    return;
                }
                Color ink = Warning ? Color.FromArgb(177,71,34) : Design.Gray;
                Design.Glyph(g, Icon, new Rectangle(p(12), mid-p(9), p(18), p(18)), Header ? Design.Blue : ink);
                if (Icon == "copy" || Icon == "check") {
                    if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
                    return;
                }
                int x = p(40), right = Width-p(38);
                if (!String.IsNullOrEmpty(State)) {
                    int w = TextRenderer.MeasureText(State, Design.Type(13)).Width + p(10);
                    Draw(g, State, Design.Type(13), new Rectangle(right-w,0,w,Height),
                        Warning ? ink : State == "완료" ? Color.FromArgb(22,126,96) : Design.Hint);
                    right -= w+p(6);
                }
                Font titleFont = Design.Type(Header ? 15 : 14, true);
                int titleWidth = Math.Min(right-x, TextRenderer.MeasureText(Caption, titleFont).Width+p(6));
                Draw(g, Caption, titleFont, new Rectangle(x,0,titleWidth,Height), Design.Ink);
                x += titleWidth;
                if (right > x) Draw(g, Detail, Design.Type(14), new Rectangle(x,0,right-x,Height), Design.Gray);
                using (var pen = new Pen(ink, 1.5f*scale)) {
                    int cx = Width-p(20), d = p(4), sign = Expanded ? -1 : 1;
                    g.DrawLines(pen, new[] { new Point(cx-d,mid-sign*p(2)), new Point(cx,mid+sign*p(2)), new Point(cx+d,mid-sign*p(2)) });
                }
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
            }
        }

        private static readonly Color Bubble = Color.FromArgb(237,244,255);
        private static readonly Color Paper = Color.FromArgb(247,249,252);
        private readonly Sheet sheet = new Sheet();
        private readonly VScrollBar bar = new VScrollBar();
        private readonly ToolTip tips = new ToolTip();
        private readonly List<Turn> turns = new List<Turn>();
        private readonly Dictionary<string,Control> cells = new Dictionary<string,Control>();
        private readonly HashSet<string> used = new HashSet<string>();
        private const int PageSize = 20;
        private const int StepPageSize = 24;
        private int first, end;
        private Band band;
        private Turn liveTurn;
        private readonly float scale;
        private bool rendering, ready, batching;
        private int y, width;
        private string prefix;
        internal Action<string> Reveal;
        // Detached live chats still collect transcript entries. Layout resumes when selected.
        internal bool Background { get; set; }
        private int P(int n) { return (int)Math.Round(n * scale); }
        private static void Draw(Graphics g, string text, Font font, Rectangle rect, Color color)
        {
            TextRenderer.DrawText(g, text ?? "", font, rect, color, TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsTranslateTransform);
        }

        internal ConversationView()
        {
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            BackColor = Color.White;
            AccessibleName = "대화와 작업 과정";
            Controls.Add(sheet);
            Controls.Add(bar);
            bar.ValueChanged += delegate { if (ready && !rendering) PositionSheet(); };
            bar.SmallChange = P(36);
            ready = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ready = false; tips.Dispose(); }
            base.Dispose(disposing);
        }

        private int BottomValue { get { return Math.Max(0, bar.Maximum - bar.LargeChange + 1); } }

        // Win32 child window positions can clamp at +/-32767. Keep a sliding
        // canvas for unusually long answers, moving its origin only at an edge.
        private const int CanvasLimit = 28000;
        private int VisibleTop(int top)
        {
            return Math.Max(-32767, Math.Min(CanvasLimit, top - sheet.Origin));
        }
        private void PositionSheet()
        {
            int total = Math.Max(Height,bar.Maximum+1);
            int origin = sheet.Origin;
            if (total <= CanvasLimit) origin = 0;
            else if (bar.Value < origin || bar.Value + Height > origin + CanvasLimit)
                origin = Math.Max(0, bar.Value - (CanvasLimit-Height)/2);
            if (origin != sheet.Origin) {
                sheet.Origin = origin;
                sheet.SuspendLayout();
                try {
                    foreach (var c in cells.Values) c.Top = VisibleTop((int)c.Tag);
                } finally { sheet.ResumeLayout(false); }
                sheet.Invalidate();
            }
            sheet.SetBounds(P(5),origin-bar.Value,width,Math.Min(CanvasLimit,total-origin));
        }

        private void SelectLatest()
        {
            end = turns.Count;
            first = Math.Max(0, end - PageSize);
        }

        internal void ScrollToEnd()
        {
            if (end < turns.Count) { SelectLatest(); Render(true); }
            bar.Value = BottomValue;
        }

        // Retain the adjacent page as an anchor. Even after traversing an entire
        // transcript no more than two pages of native RichEdit controls survive.
        private void Earlier()
        {
            if (first == 0) return;
            int anchor = first;
            end = Math.Min(end, first + PageSize);
            first = Math.Max(0, first - PageSize);
            Render(false, false, anchor);
        }

        private void Later()
        {
            if (end == turns.Count) return;
            int anchor = end - 1;
            first = Math.Max(first, end - PageSize);
            end = Math.Min(turns.Count, end + PageSize);
            Render(false, false, anchor);
        }

        private void ScrollBy(int pixels)
        {
            if (bar.Value + pixels < 0) Earlier();
            else if (bar.Value + pixels > BottomValue) Later();
            bar.Value = Math.Min(BottomValue, Math.Max(0, bar.Value + pixels));
        }
        private void Wheel(int delta) { ScrollBy(-(int)Math.Round(delta / 120.0 * P(74))); }
        protected override void OnMouseWheel(MouseEventArgs e) { Wheel(e.Delta); }
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.PageDown || key == Keys.PageUp) {
                ScrollBy((key == Keys.PageDown ? 1 : -1)*Math.Max(1,Height-P(40)));
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Render(false); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Render(false); }

        internal bool Empty { get { return turns.Count == 0; } }
        private string[] pendingSteering = new string[0];
        internal void SetPendingSteering(string[] messages)
        {
            if (pendingSteering.Length == 0 && messages.Length == 0) return;
            pendingSteering = messages;
            if (messages.Length > 0 && end < turns.Count) SelectLatest();
            Render(messages.Length > 0, true);
        }
        internal string Transcript {
            get {
                var s = new StringBuilder();
                foreach (var t in turns) {
                    if (t.Steering) s.AppendLine("추가 지시");
                    s.AppendLine(t.Question);
                    foreach (var item in t.Items) {
                        if (item.Kind == "summary") s.AppendLine("추론 요약");
                        s.AppendLine(item.Body);
                        if (item.Result != null) s.AppendLine(item.Result);
                    }
                }
                foreach (var msg in pendingSteering) { s.AppendLine("추가 지시 대기 중"); s.AppendLine(msg); }
                return s.ToString();
            }
        }

        internal void Clear()
        {
            turns.Clear();
            first = end = 0;
            liveTurn = null;
            pendingSteering = new string[0];
            Render(true);
        }
        internal void BeginReplay() { batching = true; }
        internal void Finish()
        {
            bool replay = batching;
            if (!replay && end == turns.Count && turns.Count > 0 && bar.Value < BottomValue-P(5) && !turns.Last().Expanded.HasValue)
                turns.Last().Expanded = true;
            batching = false;
            if (replay) SelectLatest();
            if (turns.Count > 0) turns.Last().Done = true;
            Render(replay, !replay);
        }

        internal void Add(string kind, string value)
        {
            bool user = kind == "user" || kind == "steering";
            if (user || turns.Count == 0) {
                if (turns.Count != 0) turns.Last().Done = true;
                turns.Add(new Turn { Question = user ? value.TrimEnd() : "", Steering = kind == "steering" });
                if (!batching) SelectLatest();
            }
            var t = turns.Last();
            if (kind == "delta" || kind == "summary_delta") {
                string target = kind == "delta" ? "assistant" : "summary";
                if (t.Items.Count == 0 || t.Items.Last().Kind != target) t.Items.Add(new Entry { Kind = target, Body = "" });
                t.Items.Last().Body += value;
            } else if (kind == "steering_interrupted") {
                t.Interrupted = true;
                t.Items.Add(new Entry { Kind = "status", Body = value });
            } else if (kind == "tool_detail") {
                var call = t.Items.LastOrDefault(i => i.Kind == "tool");
                if (call != null) call.Input = value;
                return;
            } else if (kind == "result") {
                var call = t.Items.LastOrDefault(i => i.Kind == "tool" && i.Result == null);
                if (call != null) call.Result = value;
                else t.Items.Add(new Entry { Kind = "status", Body = value });
            } else if (!user) t.Items.Add(new Entry { Kind = kind, Body = value });
            Render(user, !user);
        }

        private T Cell<T>(string key) where T : Control, new()
        {
            key = prefix + key;
            used.Add(key);
            band.Keys.Add(key);
            Control c;
            if (!cells.TryGetValue(key, out c)) {
                c = new T();
                cells.Add(key, c);
                sheet.Controls.Add(c);
                c.Enter += delegate {
                    if (rendering || !c.Focused) return;
                    int top = (int)c.Tag;
                    if (top < bar.Value || top > bar.Value + Height - P(16))
                        bar.Value = Math.Min(BottomValue, Math.Max(0,top-P(12)));
                };
            }
            return (T)c;
        }

        private int Body(string key, string text, string style, int x, int top, int w, Color background)
        {
            var box = Cell<MessageText>(key);
            box.AccessibleName = style == "user" ? "내 질문" : style == "detail" ? "작업 상세" : style == "summary" ? "추론 요약" : "마루 답변";
            box.BackColor = background;
            box.Wheel = Wheel;
            box.Tag = top;
            return box.Fit(x, VisibleTop(top), w, text, style, P(style == "summary" || style == "detail" ? 22 : 25),
                style == "detail" ? Math.Max(P(124), Height/2) : P(12000));
        }

        private Row ButtonAt(string key, string title, string detail, string icon, Rectangle bounds, bool expanded, Action press)
        {
            var row = Cell<Row>(key);
            row.Tag = bounds.Y;
            bounds.Y = VisibleTop(bounds.Y);
            row.Bounds = bounds;
            row.Icon = icon;
            row.Caption = title;
            row.Detail = detail;
            row.AccessibleName = (title + " " + detail).Trim();
            row.AccessibleDescription = expanded ? "펼쳐짐" : "접힘";
            row.Header = false;
            row.Warning = false;
            row.State = "";
            row.Expanded = expanded;
            row.Press = press;
            row.Invalidate();
            return row;
        }

        private void CopyAt(string key, string label, string value, int x, int top)
        {
            Row row = null;
            row = ButtonAt(key, label, "", "copy", new Rectangle(x,top,P(34),P(30)),false,delegate {
                try {
                    if (value.Length == 0) return;
                    Clipboard.SetText(value);
                    row.Icon = "check";
                    row.Invalidate();
                    tips.Show("복사했어요", row, 0, row.Height, 1000);
                } catch (Exception) { tips.Show("복사하지 못했습니다", row, 0, row.Height, 1400); }
            });
            row.AccessibleDescription = label;
            tips.SetToolTip(row,label);
        }

        private void BeginBand()
        {
            band = new Band { Top = y };
            sheet.Bands.Add(band);
        }

        private void PageButton(string key, string title, int available, bool up, Action click)
        {
            prefix = "pages/";
            int jumpWidth = !up && width >= P(410) ? P(158) : 0;
            var button = ButtonAt(key, title, Math.Min(PageSize, available) + "개 더 보기", "more",
                new Rectangle(0,y,width-jumpWidth,P(40)),up,click);
            button.Header = true;
            button.AccessibleDescription = title + " 불러오기";
            if (jumpWidth > 0) {
                var jump = ButtonAt("latest","최신 대화","","bolt",
                    new Rectangle(width-jumpWidth+P(8),y,jumpWidth-P(8),P(40)),false,ScrollToEnd);
                jump.Header = true;
                jump.AccessibleDescription = "가장 최근 답변으로 이동";
            }
            y += P(50);
        }

        private void Render(bool forceEnd, bool tailOnly = false, int anchor = -1)
        {
            if (!ready || rendering || batching || Background || ClientSize.Width < P(160) || ClientSize.Height < 1) return;
            if (tailOnly && end < turns.Count) return;
            rendering = true;
            int old = bar.Value;
            int oldAnchor = anchor < 0 ? 0 : turns[anchor].Top;
            bool follow = forceEnd || old >= BottomValue-P(5);
            sheet.SuspendLayout();
            try {
                used.Clear();
                int newWidth = ClientSize.Width-SystemInformation.VerticalScrollBarWidth-P(10);
                bool latest = end == turns.Count;
                int stableEnd = latest && end > 0 ? end-1 : end;
                // During streaming the last band owns the changing reply and any
                // queued steering. Earlier controls, layout and selection stay intact.
                Band replaced = null;
                if (tailOnly && width == newWidth && liveTurn != null && liveTurn == turns.Last()) {
                    replaced = band;
                    y = replaced.Top;
                    sheet.Bands.RemoveAt(sheet.Bands.Count-1);
                } else {
                    sheet.Bands.Clear();
                    width = newWidth;
                    y = P(10);
                    if (first > 0) {
                        BeginBand();
                        PageButton("earlier","이전 대화",first,true,Earlier);
                        band.Bottom = y;
                    }
                    for (int i=first; i<stableEnd; i++) {
                        BeginBand();
                        prefix = i + "/";
                        turns[i].Top = y;
                        DrawTurn(turns[i]);
                        band.Bottom = y;
                    }
                }
                BeginBand();
                liveTurn = latest && end > 0 ? turns[end-1] : null;
                if (liveTurn != null) {
                    liveTurn.Top = y;
                    prefix = (end-1) + "/";
                    DrawTurn(liveTurn);
                }
                if (!latest) PageButton("later","다음 대화",turns.Count-end,false,Later);
                else for (int i=0; i<pendingSteering.Length; i++) {
                    prefix = "pending/" + i + "/";
                    DrawQuestion(pendingSteering[i], "추가 지시 · 대기 중");
                }
                band.Bottom = y;
                IEnumerable<string> candidates = replaced == null ? (IEnumerable<string>)cells.Keys.ToArray() : replaced.Keys;
                foreach (string key in candidates) {
                    if (used.Contains(key)) continue;
                    tips.SetToolTip(cells[key], null);
                    cells[key].Dispose();
                    cells.Remove(key);
                }
                int total = y+P(14);
                bar.Bounds = new Rectangle(ClientSize.Width-SystemInformation.VerticalScrollBarWidth,0,SystemInformation.VerticalScrollBarWidth,Height);
                bar.Maximum = Math.Max(0,total-1);
                bar.LargeChange = Math.Max(1,Height);
                bar.Visible = total > Height;
                int next = anchor >= 0 ? old + turns[anchor].Top - oldAnchor : follow ? BottomValue : old;
                bar.Value = Math.Max(0,Math.Min(next,BottomValue));
                PositionSheet();
                if (replaced == null) sheet.Invalidate();
                else {
                    int top = Math.Max(0,band.Top-sheet.Origin);
                    if (top < sheet.Height) sheet.Invalidate(new Rectangle(0,top,width,sheet.Height-top));
                }
            } finally { sheet.ResumeLayout(false); rendering = false; }
        }

        private void DrawQuestion(string question, string label)
        {
                int max = width*82/100;
                int measured = TextRenderer.MeasureText(question.Length > 1000 ? question.Substring(0,1000) : question,
                    Design.Type(17),new Size(max,P(2000)),TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Width;
                int w = Math.Min(max,Math.Max(P(62),measured+P(40)));
                if (label != null) {
                    int topLabel=y;
                    band.Paints.Add(g => TextRenderer.DrawText(g, label, Design.Type(13,true),
                        new Rectangle(0,topLabel,width-P(8),P(22)), Design.Gray,
                        TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.PreserveGraphicsTranslateTransform));
                    y+=P(23);
                }
                int x = width-w, top = y;
                int h = Body("question",question,"user",x+P(17),top+P(11),w-P(34),Bubble)+P(19);
                if (label != null) cells[prefix+"question"].AccessibleName = label;
                band.Paints.Add(g => Design.Fill(g,new Rectangle(x,top,w,h),P(19),Bubble));
                y += h+P(24);
        }

        private void DrawTurn(Turn turn)
        {
            if (turn.Question.Length > 0) DrawQuestion(turn.Question, turn.Steering ? "추가 지시" : null);
            if (turn.Items.Count == 0) return;
            int head = y;
            band.Paints.Add(g => {
                Design.Fill(g,new Rectangle(0,head,P(27),P(27)),P(9),Design.Blue);
                Design.Glyph(g,"mark",new Rectangle(P(3),head+P(3),P(21),P(21)),Color.White);
                Draw(g,"Maru",Design.Type(17,true),new Rectangle(P(37),head,P(105),P(27)),Design.Ink);
            });
            y += P(38);
            var answer = turn.Items.LastOrDefault(e => e.Kind == "assistant" || e.Kind == "tool" || e.Kind == "summary");
            if (answer != null && answer.Kind != "assistant") answer = null;
            var steps = turn.Items.Where(e => e != answer && (e.Kind == "tool" || e.Kind == "summary" || e.Kind == "assistant")).ToList();
            if (steps.Count > 0) DrawSteps(turn,steps,answer != null);
            if (answer != null && answer.Body.Length > 0) {
                if (turn.Interrupted)
                    y += Body("interrupted", "중단된 응답 · 추가 지시를 받기 전까지의 내용", "status", 0,y,width,Color.White)+P(3);
                y += Body("answer",answer.Body.TrimEnd(),"answer",0,y,width-P(4),Color.White)+P(5);
            }
            if (turn.Done) {
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var edit in steps.Where(e => e.Kind == "tool" && (e.Result ?? "").StartsWith("저장 완료. ") &&
                    (e.Body.StartsWith("파일 만들기   ") || e.Body.StartsWith("파일 수정   ")))) {
                    string path = edit.Body.Substring(edit.Body.IndexOf("   ",StringComparison.Ordinal)+3).Split('\n')[0].TrimEnd('\r');
                    if (!files.Add(path)) continue;
                    y += P(7);
                    var file = ButtonAt("saved"+files.Count,path,"폴더에서 보기","saved",new Rectangle(0,y,width,P(58)),false,
                        delegate { if (Reveal != null) Reveal(path); });
                    file.AccessibleDescription = "저장한 파일을 탐색기에서 선택합니다.";
                    tips.SetToolTip(file,path);
                    y += P(64);
                }
                if (answer != null && !turn.Interrupted) { CopyAt("copy","답변 복사",answer.Body,0,y); y += P(31); }
            }
            int n = 0;
            foreach (var info in turn.Items.Where(e => e.Kind == "status" || e.Kind == "error")) {
                y += Body("note"+n++,info.Body,info.Kind,0,y,width,Color.White)+P(8);
            }
            y += P(22);
        }

        private void DrawSteps(Turn turn, List<Entry> steps, bool hasAnswer)
        {
            int summaries = steps.Count(e => e.Kind == "summary"), tools = steps.Count(e => e.Kind == "tool");
            bool failed = steps.Any(e => e.Failed);
            bool expanded = turn.Expanded ?? (!turn.Done || !hasAnswer);
            var counts = new List<string>();
            if (summaries > 0) counts.Add("추론 요약 " + summaries + "개");
            if (tools > 0) counts.Add("도구 " + tools + "회");
            if (failed) counts.Add("실패·중지 " + steps.Count(e => e.Failed) + "회");
            int top = y;
            var header = ButtonAt("steps","작업 과정",String.Join("   ·   ",counts),"pulse",new Rectangle(0,y,width,P(44)),expanded,delegate {
                turn.Expanded = !expanded;
                turn.StepStart = -1;
                ExpandAt(top);
            });
            header.Header = true;
            header.Warning = failed;
            y += P(50);
            if (expanded) {
                // A single request can now have hundreds of steps. Keep WinForms controls
                // bounded even while the last turn is live. Entries and their detail state stay intact.
                int latest = Math.Max(0, steps.Count - StepPageSize);
                int start = turn.StepStart < 0 ? latest : Math.Min(turn.StepStart, latest);
                int stop = Math.Min(start + StepPageSize, steps.Count);
                Action<int> show = offset => {
                    turn.Expanded = true;
                    turn.StepStart = offset >= latest ? -1 : Math.Max(0, offset);
                    ExpandAt(top);
                };
                if (start > 0) {
                    ButtonAt("olderSteps", "이전 단계", (start+1) + "–" + stop + " / " + steps.Count, "more",
                        new Rectangle(P(28),y,width-P(28),P(36)),true, () => show(start-StepPageSize));
                    y += P(42);
                }
                int rail = y;
                for (int i=start;i<stop;i++) {
                    string key = "step"+i;
                    Entry e = steps[i];
                    if (e.Kind == "tool") DrawTool(e,key,turn.Done);
                    else {
                        if (e.Kind == "summary" && (i == start || steps[i-1].Kind != "summary")) {
                            int labelY = y+P(4);
                            band.Paints.Add(g => {
                                using (var dot = new SolidBrush(Design.Blue)) g.FillEllipse(dot,P(12),labelY+P(8),P(7),P(7));
                                Draw(g,"추론 요약",Design.Type(13,true),new Rectangle(P(34),labelY,width-P(36),P(22)),Design.Gray);
                            });
                            y += P(29);
                        }
                        y += Body(key+"body",e.Body.TrimEnd(),"summary",P(34),y,width-P(42),Color.White)+P(12);
                    }
                }
                int end = y;
                band.Paints.Insert(0,g => { using (var pen = new Pen(Design.Line,Math.Max(1,P(1)))) g.DrawLine(pen,P(15),rail+P(5),P(15),end-P(14)); });
                if (stop < steps.Count) {
                    int jump = width >= P(320) ? P(142) : 0;
                    ButtonAt("newerSteps", "다음 단계", (steps.Count-stop) + "개 남음", "more",
                        new Rectangle(P(28),y,width-P(28)-jump,P(36)),false, () => show(stop));
                    if (jump > 0) ButtonAt("latestSteps", "최신 단계", "", "bolt",
                        new Rectangle(width-jump+P(6),y,jump-P(6),P(36)),false, () => show(latest));
                    y += P(42);
                }
            }
            y += P(10);
        }

        private void ExpandAt(int top)
        {
            int before = bar.Value;
            Render(false);
            bar.Value = Math.Min(BottomValue,Math.Max(0,Math.Min(before,top)));
        }

        private void DrawTool(Entry e, string key, bool done)
        {
            int cut = e.Body.IndexOf("   ",StringComparison.Ordinal);
            string title = cut < 0 ? "도구" : e.Body.Substring(0,cut);
            string raw = cut < 0 ? e.Body : e.Body.Substring(cut+3);
            string[] parts = raw.Split('\n');
            bool shell = title == "PowerShell" || title == "CMD";
            string detail = shell ? (parts.Length > 1 ? parts.Last() : "명령 보기") : parts[0];
            string icon = shell ? "terminal" : title.Contains("폴더") ? "folder" : title.Contains("검색") ? "search" : "file";
            int left = P(28), top = y;
            var row = ButtonAt(key+"tool",title,detail,icon,new Rectangle(left,y,width-left,P(38)),e.Expanded,delegate {
                e.Expanded = !e.Expanded;
                ExpandAt(top);
            });
            row.State = e.Result == null ? (done ? "결과 없음" : "진행 중") : e.Failed ? "확인 필요" : "완료";
            row.Warning = e.Failed;
            row.AccessibleDescription = row.State + (e.Expanded ? " · 상세 접기" : " · 상세 보기");
            y += P(40);
            if (!e.Expanded) return;
            string value = raw.TrimEnd() + (e.Result == null ? "" : "\n\n실행 결과\n" + e.Result) +
                (String.IsNullOrEmpty(e.Input) ? "" : "\n\n" + e.Input);
            int boxY = y, x = left+P(6), w = width-x;
            CopyAt(key+"copy","작업 내용 복사",value,width-P(38),y+P(4));
            y += Body(key+"detail",value,"detail",x+P(14),y+P(12),w-P(60),Paper)+P(24);
            int h = y-boxY;
            band.Paints.Add(g => Design.Fill(g,new Rectangle(x,boxY,w,h),P(12),Paper));
            y += P(8);
        }
    }
}
