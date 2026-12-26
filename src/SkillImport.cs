using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    internal static class SkillImport
    {
        internal static SkillEntry Show(IWin32Window owner, IEnumerable<SkillEntry> current)
        {
            using (var dialog = new ImportDialog(current.ToArray()))
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Candidate : null;
        }

        private static string Contents(SkillEntry entry)
        {
            if (entry == null) return "같은 이름으로 저장한 스킬이 없습니다.";
            var result = new StringBuilder(entry.Name).AppendLine().AppendLine(entry.Description).AppendLine()
                .AppendLine(entry.Body);
            foreach (var file in entry.References)
                result.AppendLine().AppendLine("──── " + file.Key + " ────").AppendLine(file.Value);
            return result.ToString();
        }

        internal static string Changes(SkillEntry before, SkillEntry after)
        {
            var result = new StringBuilder(before == null ? "새 스킬 추가   ·   " : "기존 스킬 교체   ·   ");
            result.AppendLine(after.Name).AppendLine(after.Source).AppendLine("고정 커밋   " + after.Version)
                .AppendLine("저장소 라이선스   " + after.License.TrimStart().Split('\n')[0]).AppendLine();
            if (before == null) {
                result.AppendLine("추가할 내용").Append(Contents(after));
            } else {
                result.AppendLine("기존 출처   " + before.Source);
                if (before.License != after.License) result.AppendLine("저장소 라이선스가 변경되었습니다.");
                if (before.Description != after.Description) result.AppendLine("설명 변경   " + after.Description);
                foreach (string file in before.References.Keys.Except(after.References.Keys))
                    result.AppendLine("참고 자료 삭제   " + file);
                foreach (var file in after.References) {
                    string old;
                    if (!before.References.TryGetValue(file.Key, out old)) result.AppendLine("참고 자료 추가   " + file.Key);
                    else if (old != file.Value) result.AppendLine("참고 자료 변경   " + file.Key);
                }
                if (before.Body == after.Body) return result.AppendLine("본문 변경 없음").ToString();
                // Show the entire changed range. Linear even for highly repetitive files.
                string[] left = before.Body.Split('\n'), right = after.Body.Split('\n');
                int start = 0, endLeft = left.Length, endRight = right.Length;
                while (start < endLeft && start < endRight && left[start] == right[start]) start++;
                while (endLeft > start && endRight > start && left[endLeft-1] == right[endRight-1]) { endLeft--; endRight--; }
                result.AppendLine().AppendLine("본문 변경 구간   ·   " + (start + 1) + "행부터");
                for (int i = start; i < endLeft; i++) result.AppendLine("-  " + left[i]);
                for (int i = start; i < endRight; i++) result.AppendLine("+  " + right[i]);
            }
            return result.ToString();
        }

        private sealed class ImportDialog : Form
        {
            private readonly SkillEntry[] current;
            private readonly TextBox url = new TextBox { Text = SkillImportSource.Example, AccessibleName = "공개 SKILL.md 주소",
                Dock = DockStyle.Fill, Margin = new Padding(3, 9, 4, 0) };
            private readonly Button fetch = Ui.Button("미리 보기"), apply = Ui.Button("가져오기", true);
            private readonly Label status = Ui.Label("주소를 확인한 다음 미리 보기를 눌러 주세요.");
            private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
            private readonly CheckedListBox files = new CheckedListBox { Dock = DockStyle.Fill, IntegralHeight = false,
                CheckOnClick = true, HorizontalScrollbar = true, AccessibleName = "선택할 참고 자료" };
            private readonly TextBox changes, contents, old, license, original;
            private readonly TabPage references;
            private SkillImportSource source;
            private CancellationTokenSource fetching;
            internal SkillEntry Candidate;

            internal ImportDialog(SkillEntry[] entries)
            {
                current = entries;
                Text = "GitHub 공개 스킬 가져오기";
                StartPosition = FormStartPosition.CenterParent;
                ShowInTaskbar = MinimizeBox = false;
                Font = Design.Type(15);
                AutoScaleMode = AutoScaleMode.Dpi;
                BackColor = Color.White;
                ClientSize = new Size(792, 544);
                MinimumSize = new Size(670, 430);
                Padding = new Padding(14);
                var grid = Ui.Grid(1, 6);
                foreach (int height in new[] { 48, 46, 42, 0, 34, 48 })
                    grid.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
                grid.Controls.Add(Ui.Label("미리 보기를 누르면 api.github.com과 raw.githubusercontent.com에 공개 경로를 보냅니다.\n저장소와 SKILL.md 주소에 개인정보나 내부 정보가 없는지 확인하세요."));
                var input = Ui.Grid(2, 1);
                input.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                input.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                input.Controls.Add(url);
                fetch.Margin = new Padding(3, 0, 3, 0);
                input.Controls.Add(fetch);
                grid.Controls.Add(input);
                status.MaximumSize = new Size(630, 0);
                grid.Controls.Add(status);
                grid.Controls.Add(tabs);
                changes = Page("변경 내용");
                license = Page("저장소 라이선스");
                contents = Page("가져올 내용");
                old = Page("기존 내용");
                original = Page("SKILL.md 원문");
                references = new TabPage("참고 자료 선택") { Padding = new Padding(6), BackColor = Color.White };
                var list = Ui.Grid(1, 2);
                list.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
                list.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                list.Controls.Add(Ui.Label("본문에 나온 .md와 .txt 파일을 최대 4개 선택하고 미리 보기를 다시 누르세요."));
                list.Controls.Add(files);
                references.Controls.Add(list);
                tabs.TabPages.Add(references);
                grid.Controls.Add(Ui.Label("외부 텍스트만 저장합니다. 출처와 라이선스, 모델에 전달될 내용을 확인하세요."));
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
                var cancel = Ui.Button("취소");
                cancel.DialogResult = DialogResult.Cancel;
                CancelButton = cancel;
                apply.Enabled = false;
                apply.Margin = cancel.Margin = new Padding(6, 0, 0, 0);
                actions.Controls.AddRange(new Control[] { apply, cancel });
                grid.Controls.Add(actions);
                Controls.Add(grid);
                url.TextChanged += delegate {
                    source = null;
                    files.Items.Clear();
                    ResetPreview("새 주소로 미리 보기를 눌러 주세요.");
                };
                files.ItemCheck += delegate { ResetPreview("참고 자료 선택이 바뀌었습니다. 미리 보기를 다시 눌러 주세요."); };
                fetch.Click += async delegate { await Fetch(); };
                apply.Click += delegate { if (Candidate != null && fetching == null) DialogResult = DialogResult.OK; };
                FormClosing += delegate { if (fetching != null) fetching.Cancel(); };
            }

            private TextBox Page(string title)
            {
                var page = new TabPage(title) { Padding = new Padding(8), BackColor = Color.White };
                var box = new TextBox { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill,
                    ScrollBars = ScrollBars.Vertical, BackColor = Color.White, BorderStyle = BorderStyle.None };
                page.Controls.Add(box);
                tabs.TabPages.Add(page);
                return box;
            }

            private void ResetPreview(string message)
            {
                apply.Enabled = false;
                Candidate = null;
                status.Text = message;
                foreach (var box in new[] { changes, license, contents, old, original }) box.Clear();
            }

            private static string Lines(string value) { return value.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

            private async Task Fetch()
            {
                if (fetching != null) return;
                ResetPreview("GitHub에서 읽고 있습니다. 취소하면 기존 스킬을 유지합니다.");
                url.Enabled = files.Enabled = fetch.Enabled = false;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (var client = SkillImportSource.Client()) {
                    fetching = timeout;
                    try {
                        if (source == null) {
                            var loaded = await SkillImportSource.Load(client, url.Text.Trim(), timeout.Token);
                            if (IsDisposed) return;
                            timeout.Token.ThrowIfCancellationRequested();
                            source = loaded;
                            files.Items.AddRange(source.Choices);
                        }
                        var entry = await source.Preview(client, files.CheckedItems.Cast<string>().ToArray(), timeout.Token);
                        if (IsDisposed) return;
                        timeout.Token.ThrowIfCancellationRequested();
                        var previous = current.FirstOrDefault(s => s.Name == entry.Name);
                        if (previous != null && previous.Source == "마루 내장")
                            throw new InvalidOperationException("기본 스킬과 이름이 같아서 가져올 수 없습니다.");
                        changes.Text = Lines(Changes(previous, entry));
                        contents.Text = Lines(Contents(entry));
                        old.Text = Lines(Contents(previous) + (previous == null ? "" : "\n\n" + previous.License));
                        license.Text = Lines(entry.License);
                        original.Text = Lines(source.Original);
                        tabs.SelectedIndex = 0;
                        status.Text = "참고 자료 " + files.Items.Count + "개 중 " + entry.References.Count +
                            "개 선택   ·   " + (files.Items.Count > 0 ? "‘참고 자료 선택’ 탭에서 바꿀 수 있습니다." : "본문만 가져옵니다.");
                        apply.Text = previous == null ? "가져오기" : "기존 스킬 교체";
                        Candidate = entry;
                        apply.Enabled = true;
                    } catch (Exception error) {
                        if (!IsDisposed) ResetPreview(timeout.IsCancellationRequested ? "조회 시간이 30초를 넘었습니다." :
                            error is System.Net.Http.HttpRequestException ? "GitHub에 연결할 수 없습니다. 인터넷과 TLS 설정을 확인하세요." : error.Message);
                    } finally {
                        fetching = null;
                        if (!IsDisposed) url.Enabled = files.Enabled = fetch.Enabled = true;
                    }
                }
            }
        }
    }
}
