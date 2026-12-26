using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Maru
{
    internal sealed class ProjectSidebar : Panel
    {
        private static readonly Color Background = Color.FromArgb(246, 248, 252);
        private static readonly Color ActiveBackground = Color.FromArgb(226, 237, 254);
        // Every row is painted to the viewport width. A native horizontal scroll bar
        // would waste a row on small screens and move hit targets out of alignment.
        private sealed class ProjectTree : TreeView
        {
            protected override CreateParams CreateParams {
                get {
                    CreateParams options = base.CreateParams;
                    options.Style |= 0x8000; // TVS_NOHSCROLL
                    return options;
                }
            }
        }
        private readonly TreeView tree = new ProjectTree {
            AccessibleName = "프로젝트와 대화", BorderStyle = BorderStyle.None, BackColor = Background,
            DrawMode = TreeViewDrawMode.OwnerDrawAll, FullRowSelect = true, HideSelection = false,
            ShowLines = false, ShowPlusMinus = true, ShowNodeToolTips = true, Scrollable = true
        };
        private readonly Label heading = new Label {
            Text = "프로젝트", TextAlign = ContentAlignment.MiddleLeft, Font = Design.Type(14, true),
            ForeColor = Design.Ink, UseMnemonic = false
        };
        private readonly Label hint = new Label {
            TextAlign = ContentAlignment.TopLeft, Font = Design.Type(13), ForeColor = Design.Gray, UseMnemonic = false
        };
        private readonly SoftButton more = new SoftButton("", "more") { AccessibleName = "선택한 항목 관리" };
        private readonly SoftButton newThread;
        private readonly Label tasks = new Label {
            TextAlign = ContentAlignment.MiddleLeft, Font = Design.Type(13, true), ForeColor = Design.Gray, Visible = false
        };
        private readonly RunButton[] shortcuts = new RunButton[Service.MaxParallelChats];
        private readonly ToolTip tips = new ToolTip();
        private readonly Dictionary<string, TreeNode> threadNodes = new Dictionary<string, TreeNode>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> states = new Dictionary<string, string>(StringComparer.Ordinal);
        private int shortcutCount;
        private readonly float scale;
        private string activeFolder, activeId;
        private TreeNode menuNode;
        internal readonly SoftButton Add = new SoftButton("", "plus") { AccessibleName = "프로젝트 폴더 추가" };
        internal readonly SoftButton Inspect = new SoftButton("이 PC 점검", "monitor", "light");
        internal Action<string> OpenProject;
        internal Action<string> OpenThread;
        internal Action<string, string, Point> Manage;

        internal ProjectSidebar(SoftButton newThread, float scale)
        {
            this.scale = scale;
            this.newThread = newThread;
            BackColor = Background;
            newThread.BackColor = Inspect.BackColor = Background;
            Add.BackColor = more.BackColor = Background;
            AccessibleName = "프로젝트 사이드바";
            tree.ItemHeight = Px(31);
            tree.Indent = Px(15);
            tree.Font = Design.Type(14);
            Controls.AddRange(new Control[] { newThread, Inspect, tasks });
            for (int i = 0; i < shortcuts.Length; i++) {
                var button = new RunButton(this);
                button.Click += delegate {
                    var summary = button.Tag as ChatSummary;
                    if (summary != null) OpenThread(summary.Id);
                };
                shortcuts[i] = button;
                Controls.Add(button);
            }
            Controls.AddRange(new Control[] { heading, Add, more, tree, hint });
            tree.DrawNode += PaintNode;
            tree.AfterSelect += delegate { tree.Invalidate(); };
            tree.NodeMouseClick += (sender, e) => {
                if (e.Button == MouseButtons.Right) ShowMenu(e.Node, tree.PointToScreen(e.Location));
                else if (e.Button == MouseButtons.Left && tree.HitTest(e.Location).Location != TreeViewHitTestLocations.PlusMinus)
                    Activate(e.Node);
            };
            tree.KeyDown += (sender, e) => {
                if (e.KeyCode == Keys.Enter) { Activate(tree.SelectedNode); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Shift)) {
                    ShowMenu(tree.SelectedNode, tree.PointToScreen(new Point(Px(16), tree.SelectedNode == null ? 0 : tree.SelectedNode.Bounds.Bottom)));
                    e.SuppressKeyPress = true;
                }
            };
            more.Click += delegate { ShowMenu(tree.SelectedNode ?? menuNode, more.PointToScreen(new Point(0, more.Height))); };
        }

        private int Px(int number) { return (int)Math.Round(number * scale); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        private static string Title(ChatSummary thread)
        {
            return String.IsNullOrWhiteSpace(thread.Title) ? "제목 없는 대화" : thread.Title;
        }

        private void SetNodeState(TreeNode node)
        {
            var thread = (ChatSummary)node.Tag;
            string state;
            string title = Title(thread);
            // The native TreeView exposes Text to screen readers. Draw the state separately
            // so a long title cannot push it outside the visible area.
            node.Text = states.TryGetValue(thread.Id, out state) ? title + " · " + state : title;
            node.ToolTipText = node.Text + Environment.NewLine + thread.Folder;
        }

        internal void SetRunStates(IDictionary<string, string> values)
        {
            // Only touch nodes whose state changed. Keep the native tree, scroll and focus
            // intact while the user navigates a different project.
            if (states.Count == 0 && (values == null || values.Count == 0)) return;
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in states.Keys.ToArray()) {
                if (values != null && values.ContainsKey(id)) continue;
                states.Remove(id);
                changed.Add(id);
            }
            if (values != null) {
                foreach (var pair in values) {
                    string current;
                    if (states.TryGetValue(pair.Key, out current) && current == pair.Value) continue;
                    if (String.IsNullOrEmpty(pair.Value)) states.Remove(pair.Key);
                    else states[pair.Key] = pair.Value;
                    changed.Add(pair.Key);
                }
            }
            if (changed.Count == 0) return;
            foreach (string id in changed) {
                TreeNode node;
                if (threadNodes.TryGetValue(id, out node)) SetNodeState(node);
            }
            RefreshShortcuts();
        }

        private static bool IsLive(string state)
        {
            return state == "진행 중" || state == "승인 대기" || state == "화면 대기" || state == "답변 대기" || state == "중지 중";
        }

        private void RefreshShortcuts()
        {
            // At most three reusable buttons. The user can reach a waiting request even
            // when the project containing it is collapsed or scrolled out of sight.
            if (shortcutCount == 0 && states.Count == 0) return;
            var previous = shortcuts.Select(b => b.Tag).OfType<ChatSummary>().Select(t => t.Id);
            var live = previous.Concat(states.Keys).Distinct().Where(id => states.ContainsKey(id) &&
                IsLive(states[id]) && threadNodes.ContainsKey(id)).Take(shortcuts.Length).ToList();
            bool resized = shortcutCount != live.Count;
            SuspendLayout();
            try {
                shortcutCount = live.Count;
                tasks.Text = "진행 중인 작업   " + shortcutCount + " / " + shortcuts.Length;
                tasks.Visible = shortcutCount > 0;
                for (int i = 0; i < shortcuts.Length; i++) {
                    RunButton button = shortcuts[i];
                    TreeNode node = i < shortcutCount ? threadNodes[live[i]] : null;
                    var thread = node == null ? null : (ChatSummary)node.Tag;
                    button.Tag = thread;
                    button.AccessibleName = thread == null ? "" : states[thread.Id] + " · " + Title(thread);
                    button.AccessibleDescription = thread == null ? "" : thread.Folder + " · 대화 열기";
                    tips.SetToolTip(button, node == null ? "" : node.ToolTipText);
                    button.Visible = thread != null;
                    button.Invalidate();
                }
            } finally { ResumeLayout(false); }
            if (resized) PerformLayout();
        }

        private void Activate(TreeNode node)
        {
            if (node == null) return;
            if (node.Tag is ChatSummary) OpenThread(((ChatSummary)node.Tag).Id);
            else if (node.Tag is string) {
                node.Expand();
                OpenProject((string)node.Tag);
            } else if (node.Nodes.Count != 0) node.Toggle();
        }

        private void ShowMenu(TreeNode node, Point location)
        {
            if (node == null || node.Tag == null) return;
            tree.SelectedNode = node;
            var thread = node.Tag as ChatSummary;
            Manage(node.Tag as string, thread == null ? null : thread.Id, location);
        }

        internal void SetItems(IEnumerable<string> folders, IEnumerable<ChatSummary> threads, int unreadable, bool loading)
        {
            string top = tree.IsHandleCreated && tree.TopNode != null ? tree.TopNode.Name : null;
            string selection = tree.SelectedNode == null ? null : tree.SelectedNode.Name;
            var expanded = new HashSet<string>(tree.Nodes.Cast<TreeNode>().Where(n => n.IsExpanded).Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
            var previous = new HashSet<string>(tree.Nodes.Cast<TreeNode>().Where(n => n.Nodes.Count > 0).Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
            var projectNodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            var other = new TreeNode("기타 대화") { Name = "other" };
            tree.BeginUpdate();
            try {
                threadNodes.Clear();
                tree.Nodes.Clear();
                foreach (string folder in folders) {
                    if (projectNodes.ContainsKey(folder)) continue;
                    var node = new TreeNode(new System.IO.DirectoryInfo(folder).Name) { Name = folder, Tag = folder, ToolTipText = folder };
                    tree.Nodes.Add(node);
                    projectNodes.Add(folder, node);
                }
                foreach (ChatSummary thread in threads) {
                    TreeNode parent;
                    if (thread.Folder == null || !projectNodes.TryGetValue(thread.Folder, out parent)) parent = other;
                    var item = new TreeNode { Name = thread.Id, Tag = thread };
                    SetNodeState(item);
                    parent.Nodes.Add(item);
                    threadNodes[thread.Id] = item;
                }
                if (other.Nodes.Count != 0) tree.Nodes.Add(other);
                foreach (TreeNode node in tree.Nodes)
                    if (expanded.Contains(node.Name) || !previous.Contains(node.Name)) node.Expand();
                hint.Text = loading ? "대화 목록을 불러오는 중" : unreadable > 0 ? "열 수 없는 대화 " + unreadable + "개" :
                    tree.Nodes.Count == 0 ? "PC 점검을 시작하거나 폴더를 추가하세요." : "";
                hint.Visible = hint.Text.Length != 0;
                menuNode = FindNode(activeId ?? activeFolder);
                tree.SelectedNode = FindNode(selection) ?? menuNode;
                TreeNode visible = FindNode(top);
                if (visible != null && (visible.Parent == null || visible.Parent.IsExpanded)) tree.TopNode = visible;
            } finally { tree.EndUpdate(); }
            RefreshShortcuts();
            PerformLayout();
        }

        private TreeNode FindNode(string key)
        {
            if (String.IsNullOrEmpty(key)) return null;
            TreeNode node;
            return threadNodes.TryGetValue(key, out node) ? node : tree.Nodes[key];
        }

        internal void ShowActive(string folder, string id, bool select = false)
        {
            if (!select && activeFolder == folder && activeId == id) return;
            activeFolder = folder;
            activeId = id;
            menuNode = FindNode(id ?? folder);
            tree.SelectedNode = menuNode;
            if (menuNode != null && menuNode.Parent != null && !select) menuNode.EnsureVisible();
            tree.Invalidate();
            foreach (var button in shortcuts) if (button.Visible) button.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Controls.Count == 0) return;
            newThread.SetBounds(Px(12), Px(12), Width - Px(24), Px(37));
            Inspect.SetBounds(Px(12), Px(54), Width - Px(24), Px(37));
            int extra = shortcutCount == 0 ? 0 : 25 + 30 * shortcutCount;
            tasks.SetBounds(Px(15), Px(97), Width - Px(30), Px(23));
            for (int i = 0; i < shortcutCount; i++)
                shortcuts[i].SetBounds(Px(7), Px(121 + 30 * i), Width - Px(15), Px(29));
            heading.SetBounds(Px(15), Px(104 + extra), Width - Px(90), Px(29));
            Add.SetBounds(Width - Px(70), Px(102 + extra), Px(32), Px(32));
            more.SetBounds(Width - Px(36), Px(102 + extra), Px(32), Px(32));
            int hintHeight = hint.Text.Length > 0 ? Px(38) : 0;
            tree.SetBounds(Px(5), Px(138 + extra), Width - Px(11), Math.Max(1, Height - Px(148 + extra) - hintHeight));
            hint.SetBounds(Px(15), tree.Bottom + Px(8), Width - Px(30), hintHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var border = new Pen(Design.Line))
                e.Graphics.DrawLine(border, Width - 1, 0, Width - 1, Height);
        }

        private sealed class RunButton : Button
        {
            private readonly ProjectSidebar owner;
            private bool hover;

            internal RunButton(ProjectSidebar sidebar)
            {
                owner = sidebar;
                Visible = false;
                FlatStyle = FlatStyle.Flat;
                Cursor = Cursors.Hand;
                BackColor = Background;
                DoubleBuffered = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Background);
                var thread = Tag as ChatSummary;
                string state;
                if (thread == null || !owner.states.TryGetValue(thread.Id, out state)) return;
                bool active = owner.activeId == thread.Id;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                if (active || hover || Focused)
                    Design.Fill(e.Graphics, new RectangleF(0, 0, Width, Height), owner.Px(7), active ? ActiveBackground : Design.Line);
                owner.DrawThread(e.Graphics, thread, state, new Rectangle(owner.Px(9), 0, Width - owner.Px(18), Height), active);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -2, -2));
            }
        }

        private void DrawThread(Graphics g, ChatSummary thread, string state, Rectangle bounds, bool active)
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            Color accent = state == "완료" ? Color.FromArgb(19, 114, 76) :
                state == "진행 중" ? Color.FromArgb(25, 91, 186) :
                state == "중지 중" || state == "중지됨" ? Design.Gray :
                state == "확인 필요" ? Color.FromArgb(176, 49, 31) : Color.FromArgb(148, 83, 5);
            using (var brush = new SolidBrush(accent))
                g.FillEllipse(brush, bounds.Left, bounds.Top + (bounds.Height - Px(7)) / 2, Px(7), Px(7));
            Font badge = Design.Type(13, true);
            int stateWidth = TextRenderer.MeasureText(g, state, badge, Size.Empty, flags).Width + Px(2);
            var right = new Rectangle(bounds.Right - stateWidth, bounds.Top, stateWidth, bounds.Height);
            TextRenderer.DrawText(g, state, badge, right, accent, flags | TextFormatFlags.Right);
            int left = bounds.Left + Px(15);
            var text = new Rectangle(left, bounds.Top, Math.Max(0, right.Left - Px(6) - left), bounds.Height);
            TextRenderer.DrawText(g, Title(thread), Design.Type(14), text, active ? Color.FromArgb(21, 75, 160) : Design.Ink,
                flags | TextFormatFlags.EndEllipsis);
        }

        private void PaintNode(object sender, DrawTreeNodeEventArgs e)
        {
            if (e.Bounds.Top < 0) return;
            var thread = e.Node.Tag as ChatSummary;
            var path = e.Node.Tag as string;
            bool active = thread != null ? thread.Id == activeId :
                path != null && activeId == null && String.Equals(path, activeFolder, StringComparison.OrdinalIgnoreCase);
            bool focused = tree.Focused && e.Node == tree.SelectedNode;
            Color ink = active ? Color.FromArgb(21, 75, 160) : Design.Ink;
            Color color = active ? ActiveBackground : focused ? Design.Line : Background;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var paint = new SolidBrush(Background))
                e.Graphics.FillRectangle(paint, new Rectangle(0, e.Bounds.Y, tree.ClientSize.Width, tree.ItemHeight));
            Design.Fill(e.Graphics, new RectangleF(Px(2), e.Bounds.Y + Px(1), tree.ClientSize.Width - Px(5), tree.ItemHeight - Px(2)), Px(7), color);
            int x = Px(24 + e.Node.Level * 12), y = e.Bounds.Y + (tree.ItemHeight - Px(17)) / 2;
            string state;
            if (thread != null && states.TryGetValue(thread.Id, out state)) {
                DrawThread(e.Graphics, thread, state, new Rectangle(x + Px(4), e.Bounds.Y, tree.ClientSize.Width - x - Px(12), tree.ItemHeight), active);
                return;
            }
            if (e.Node.Nodes.Count != 0) {
                var chevron = new RectangleF(Px(4), y, Px(16), Px(16));
                if (e.Node.IsExpanded) Design.Glyph(e.Graphics, "down", chevron, Design.Gray);
                else using (var pen = new Pen(Design.Gray, Math.Max(1, scale))) {
                    int mid = y + Px(8);
                    e.Graphics.DrawLines(pen, new[] { new Point(Px(10), mid - Px(3)), new Point(Px(13), mid), new Point(Px(10), mid + Px(3)) });
                }
            }
            Design.Glyph(e.Graphics, thread != null ? "file" : "folder", new RectangleF(x, y, Px(17), Px(17)), active ? ink : Design.Hint);
            int label = x + Px(24);
            TextRenderer.DrawText(e.Graphics, e.Node.Text, Design.Type(14, thread == null), new Rectangle(label, e.Bounds.Y, Math.Max(0, tree.ClientSize.Width - label - Px(7)), tree.ItemHeight),
                ink, TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}
