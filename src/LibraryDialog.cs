using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Maru
{
    internal sealed partial class Window
    {
        private void ShowLibrary()
        {
            if (selected == null) return;
            try {
                var account = selected.ClientId;
                using (var editor = new LibraryDialog(MaruLibrary.Open(profile.DirectoryPath, account), running == null)) {
                    if (editor.ShowDialog(this) == DialogResult.OK && selected != null && selected.ClientId == account &&
                        !String.IsNullOrEmpty(editor.Selection)) InsertReferences("$" + editor.Selection + " ");
                }
            } catch (Exception error) { Notice(Ui.Error(error)); }
        }
    }

    internal sealed partial class LibraryDialog : Form
    {
        internal string Selection { get; private set; }
        private readonly MaruLibrary data;
        private readonly CheckedListBox skills = new CheckedListBox { CheckOnClick = false, IntegralHeight = false, Dock = DockStyle.Fill };
        private readonly TextBox preview = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, BackColor = Color.White, TabStop = false };
        private readonly CheckBox learn = new CheckBox { AutoSize = true, Text = "Microsoft Learn MCP 사용   ·   검색어와 전송 대상을 확인한 뒤 공식 문서 조회" };
        private readonly CheckBox useCases = new CheckBox { AutoSize = true, Text = "이 계정에서 모델의 수리 사례 검색 허용" };
        private readonly TextBox filter = new TextBox { Dock = DockStyle.Fill, AccessibleName = "사례 검색" };
        private readonly ListBox cases = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly bool canSelect;
        private static Button ActionButton(string label, Action click, bool primary = false)
        {
            var b = Ui.Button(label, primary);
            b.Height = 34;
            b.Width = Math.Max(82, label.Length * 14 + 24);
            b.Margin = new Padding(3);
            b.Click += delegate { click(); };
            return b;
        }
        private static FlowLayoutPanel Row(params Control[] items)
        {
            var p = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            p.Controls.AddRange(items);
            return p;
        }
        private static TableLayoutPanel Stack(params float[] heights)
        {
            var g = Ui.Grid(1, heights.Length);
            foreach (var h in heights) g.RowStyles.Add(h == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, h));
            return g;
        }
        internal LibraryDialog(MaruLibrary library, bool allowSelect = true)
        {
            data = library;
            canSelect = allowSelect;
            Text = "스킬 · 공식 문서 · 수리 사례";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Font = Design.Type(15);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.White;
            ClientSize = new Size(826, 580);
            MinimumSize = new Size(712, 470);
            Padding = new Padding(14);
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var skillPage = new TabPage("스킬 및 공식 문서") { Padding = new Padding(10), BackColor = Color.White };
            var casePage = new TabPage("나의 수리 사례") { Padding = new Padding(10), BackColor = Color.White };
            var topicsPage = new TabPage("내장 참고 자료") { Padding = new Padding(10), BackColor = Color.White };
            tabs.TabPages.AddRange(new[] { skillPage, topicsPage, casePage });
            tabs.SelectedIndexChanged += delegate {
                if (tabs.SelectedTab == topicsPage) ShowTopics(topicsPage, null);
            };
            var layout = Stack(0, 46);
            layout.Controls.Add(tabs);
            var cancel = ActionButton("취소", Close);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            layout.Controls.Add(Row(Ui.Label("저장한 설정은 이 계정의 다음 요청부터 적용합니다."), cancel, ActionButton("저장", () => SaveLibrary(null), true)));
            Controls.Add(layout);
            var grid = Stack(34, 0, 48, 32, 44);
            grid.Controls.Add(Ui.Label("체크한 스킬의 이름과 설명을 모델에 제공합니다. 본문은 요청할 때만 읽습니다."));
            var panes = Ui.Grid(2, 1);
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            panes.Controls.Add(skills);
            panes.Controls.Add(preview);
            grid.Controls.Add(panes);
            var choose = ActionButton("요청에 넣기", () => {
                if (skills.SelectedIndex < 0) return;
                skills.SetItemChecked(skills.SelectedIndex, true);
                SaveLibrary(((SkillEntry)skills.SelectedItem).Name);
            }, true);
            choose.Enabled = canSelect;
            var remove = ActionButton("외부 스킬 삭제", () => {
                SyncSkills();
                if (data.Imported.Remove(skills.SelectedItem as SkillEntry)) ReloadSkills(null);
            });
            var browse = ActionButton("참고 자료 보기", () => {
                var entry = skills.SelectedItem as SkillEntry;
                if (entry == null || !entry.Embedded) return;
                ShowTopics(topicsPage, entry.Name);
                tabs.SelectedTab = topicsPage;
            });
            grid.Controls.Add(Row(choose, browse, ActionButton("GitHub에서 가져오기", Import), remove));
            learn.Checked = data.Learn;
            grid.Controls.Add(learn);
            grid.Controls.Add(Ui.Label("Learn에는 공개 검색어나 문서 주소만 보냅니다. 읽은 자료와 도구 결과는 대화 모델에 전달됩니다."));
            skillPage.Controls.Add(grid);
            skills.SelectedIndexChanged += delegate {
                var entry = skills.SelectedItem as SkillEntry;
                browse.Enabled = entry != null && entry.Embedded;
                remove.Enabled = entry != null && data.Imported.Contains(entry);
                if (entry == null) { preview.Clear(); return; }
                string main = entry.MainText();
                if (entry.Embedded) main = System.Text.RegularExpressions.Regex.Replace(main,
                    @"(?m)^- references/[a-z0-9-]+\.md\s+(?:—\s+)?", "• ");
                preview.Text = (entry.Description + "\n" + entry.Source + " · " + entry.Version +
                    "\n\n" + main + (String.IsNullOrEmpty(entry.License) ? "" : "\n\n" + entry.License)).Replace("\r\n", "\n").Replace("\n", "\r\n");
            };
            ReloadSkills("office-repair");

            var records = Stack(34, 54, 32, 0, 46);
            useCases.Checked = data.UseCases;
            records.Controls.Add(useCases);
            records.Controls.Add(Ui.Label("사례는 이 PC에 암호화해 저장합니다. 검색을 허용하면 관련 사례가 모델에 전달됩니다.\n환자 정보·계정·내부 주소는 빼고 직접 확인한 해결 사례만 기록하세요."));
            var query = Ui.Grid(2, 1);
            query.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            query.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            query.Controls.Add(Ui.Label("검색"));
            query.Controls.Add(filter);
            records.Controls.Add(query);
            records.Controls.Add(cases);
            records.Controls.Add(Row(ActionButton("사례 추가", () => Edit(null), true),
                ActionButton("확인·수정", () => { if (cases.SelectedIndex >= 0) Edit((RepairCase)cases.SelectedItem); }),
                ActionButton("삭제", () => { if (data.Cases.Remove(cases.SelectedItem as RepairCase)) ReloadCases(); })));
            casePage.Controls.Add(records);
            filter.TextChanged += delegate { ReloadCases(); };
            cases.DoubleClick += delegate { if (cases.SelectedIndex >= 0) Edit((RepairCase)cases.SelectedItem); };
            ReloadCases();
        }
        private void ReloadSkills(string name)
        {
            skills.Items.Clear();
            foreach (var e in data.Skills) {
                int index = skills.Items.Add(e, !data.Disabled.Contains(e.Name));
                if (name == e.Name) skills.SelectedIndex = index;
            }
            if (skills.SelectedIndex < 0 && skills.Items.Count != 0) skills.SelectedIndex = 0;
        }
        private void SyncSkills()
        {
            data.Disabled = skills.Items.Cast<SkillEntry>().Where((s, i) => !skills.GetItemChecked(i)).Select(s => s.Name).ToList();
        }
        private void Import()
        {
            try {
                var entry = SkillImport.Show(this, data.Skills);
                if (entry == null) return;
                SyncSkills();
                data.Import(entry);
                ReloadSkills(entry.Name);
            } catch (Exception e) { MessageBox.Show(this, Ui.Error(e), "가져오기 실패"); }
        }
        private void SaveLibrary(string selection)
        {
            SyncSkills();
            data.Learn = learn.Checked;
            data.UseCases = useCases.Checked;
            try { data.Save(); }
            catch (Exception e) { MessageBox.Show(this, Ui.Error(e), "저장 실패"); return; }
            Selection = selection;
            DialogResult = DialogResult.OK;
        }
        private void ReloadCases()
        {
            cases.Items.Clear();
            foreach (var item in data.Cases.Where(c => c.Matches(filter.Text))) cases.Items.Add(item);
            if (cases.Items.Count > 0) cases.SelectedIndex = 0;
        }
        private void Edit(RepairCase original)
        {
            if (original == null && data.Cases.Count >= 200) { MessageBox.Show(this, "사례는 최대 200개까지 보관합니다."); return; }
            using (var dialog = new Form { Text = "검증한 수리 사례", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(612, 488), AutoScaleMode = AutoScaleMode.Dpi, BackColor = Color.White,
                Font = Font, Padding = new Padding(16), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false }) {
                var grid = Ui.Grid(2, 9);
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var item = original ?? new RepairCase();
                var labels = new[] { "제품", "버전", "증상", "원인과 근거", "해결한 조치", "검증 결과", "효과 없던 조치\n(선택)" };
                var values = new[] { item.Product, item.Version, item.Symptom, item.Evidence, item.Action, item.Verified, item.Ineffective };
                var boxes = new TextBox[labels.Length];
                for (int i = 0; i < labels.Length; i++) {
                    grid.RowStyles.Add(new RowStyle(SizeType.Absolute, i < 2 ? 34 : 60));
                    grid.Controls.Add(Ui.Label(labels[i]), 0, i);
                    boxes[i] = new TextBox { Text = values[i], MaxLength = i < 2 ? 80 : 400, Multiline = i >= 2, Dock = DockStyle.Fill, AccessibleName = labels[i] };
                    grid.Controls.Add(boxes[i], 1, i);
                }
                var ok = new CheckBox { Text = "민감 정보를 제외했고 문제 해결을 직접 확인했습니다.", AutoSize = true };
                grid.Controls.Add(ok, 1, 7);
                var save = ActionButton("목록에 반영", () => {
                    if (!ok.Checked || boxes.Take(6).Any(b => String.IsNullOrWhiteSpace(b.Text))) {
                        MessageBox.Show(dialog, "필수 항목을 입력하고 해결 여부를 확인하세요."); return;
                    }
                    dialog.DialogResult = DialogResult.OK;
                }, true);
                grid.Controls.Add(Row(save, ActionButton("취소", dialog.Close)), 1, 8);
                dialog.Controls.Add(grid);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                item.Product = boxes[0].Text.Trim(); item.Version = boxes[1].Text.Trim();
                item.Symptom = boxes[2].Text.Trim(); item.Evidence = boxes[3].Text.Trim();
                item.Action = boxes[4].Text.Trim(); item.Verified = boxes[5].Text.Trim();
                item.Ineffective = boxes[6].Text.Trim();
                if (original == null) data.Cases.Insert(0, item);
                filter.Clear();
                ReloadCases();
            }
        }
    }
}
