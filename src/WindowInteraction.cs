using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    internal sealed partial class Window
    {
        private sealed class Question
        {
            internal string Text, Draft;
            internal string[] Options;
            internal bool Retry;
            internal readonly TaskCompletionSource<string> Answer =
                new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Process stream readers never access WinForms. The existing UI timer consumes only
        // the selected chat's tail, at most once per tick even for a very noisy command.
        private sealed class OutputTail
        {
            private const int Cap = 8192;
            private readonly StringBuilder buffer = new StringBuilder();
            private bool dirty;
            internal void Append(string chunk)
            {
                if (String.IsNullOrEmpty(chunk)) return;
                lock (buffer) {
                    if (chunk.Length >= Cap) buffer.Clear();
                    int count = Math.Min(chunk.Length, Cap);
                    if (buffer.Length + count > Cap) buffer.Remove(0, buffer.Length + count - Cap);
                    buffer.Append(chunk, chunk.Length - count, count);
                    if (buffer.Length > 0 && Char.IsLowSurrogate(buffer[0])) buffer.Remove(0, 1);
                    dirty = true;
                }
            }
            internal string Read(bool force)
            {
                lock (buffer) {
                    if (!force && !dirty) return null;
                    dirty = false;
                    return buffer.ToString().Replace("\0", "").Replace("\r\n", "\n").Replace('\r','\n').Replace("\n", "\r\n");
                }
            }
        }

        private Panel questionPanel;
        private Label answerHint;
        private TextBox questionText, consoleText;
        private ComboBox answerBox;
        private SoftButton answerSubmit, answerSkip, consoleToggle;
        private Question displayed;
        private ChatJob displayingOutput;

        private async Task<string> RequestAnswer(ChatJob job, string text, string[] choices, bool retry, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (job.Question != null) throw new InvalidOperationException("이 대화에 답변 대기 중인 질문이 있습니다.");
            if (job.Steering.PendingCount > 0) return null;
            var pending = new Question { Text = text, Options = choices, Retry = retry };
            job.Question = pending;
            SetState(job, "답변 대기");
            if (job == CurrentRun) { RefreshInteraction(); PaintActivity(); }
            try {
                using (cancel.Register(() => pending.Answer.TrySetCanceled()))
                    return await pending.Answer.Task;
            } finally {
                job.Question = null;
                SetState(job, "진행 중");
                if (job == CurrentRun && !closing) { RefreshInteraction(); PaintActivity(); }
            }
        }

        private void CreateQuestionPanel()
        {
            questionPanel = new Panel { BackColor = Color.FromArgb(240, 246, 255), Visible = false };
            questionText = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None, ForeColor = Design.Ink, Font = Design.Type(15, true),
                BackColor = questionPanel.BackColor, AccessibleName = "질문" };
            answerHint = new Label { Font = Design.Type(12), ForeColor = Color.FromArgb(71, 89, 120), AutoEllipsis = true };
            answerBox = new ComboBox { Font = Design.Type(15), MaxLength = 2048, DropDownStyle = ComboBoxStyle.DropDown,
                AccessibleName = "답변 선택 또는 직접 입력", IntegralHeight = true, MaxDropDownItems = 4 };
            answerSubmit = new SoftButton("답변", "", "blue");
            answerSkip = new SoftButton("건너뛰기");
            answerBox.TextChanged += delegate {
                if (displayed == null || displayed.Retry) return;
                displayed.Draft = answerBox.Text;
                answerSubmit.Enabled = !String.IsNullOrWhiteSpace(displayed.Draft);
            };
            answerBox.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && !answerBox.DroppedDown) {
                    e.SuppressKeyPress = true;
                    answerSubmit.PerformClick();
                }
            };
            answerSubmit.Click += delegate {
                if (displayed == null || CurrentRun == null || CurrentRun.Question != displayed) return;
                if (displayed.Retry) displayed.Answer.TrySetResult("retry");
                else if (!String.IsNullOrWhiteSpace(answerBox.Text)) displayed.Answer.TrySetResult(answerBox.Text.Trim());
            };
            answerSkip.Click += delegate {
                if (displayed != null && CurrentRun != null && CurrentRun.Question == displayed) displayed.Answer.TrySetResult(null);
            };
            questionPanel.Controls.AddRange(new Control[] { questionText, answerHint, answerBox, answerSubmit, answerSkip });
            workspaceSurface.Controls.Add(questionPanel);
        }

        private void RefreshInteraction()
        {
            var job = CurrentRun;
            var next = job == null ? null : job.Question;
            if (displayed != next) {
                if (questionPanel == null) CreateQuestionPanel();
                displayed = null;
                answerBox.Items.Clear();
                answerBox.Text = "";
                questionText.Clear();
                if (next != null) {
                    questionText.Text = next.Text;
                    answerBox.Visible = !next.Retry;
                    answerBox.Items.AddRange(next.Options);
                    answerBox.Text = next.Draft ?? "";
                    answerBox.SelectedIndex = -1;
                    answerBox.Text = next.Draft ?? "";
                    answerHint.Text = next.Retry ? "저장한 설정은 유지됩니다." :
                        (next.Options.Length > 0 ? "선택 또는 직접 입력" : "직접 입력") + "  ·  비밀번호와 환자 정보는 입력하지 마세요.";
                    answerSubmit.Text = next.Retry ? "기본값으로 재시도" : "답변";
                    answerSubmit.Enabled = next.Retry || !String.IsNullOrWhiteSpace(next.Draft);
                    answerSkip.Text = next.Retry ? "취소" : "건너뛰기";
                }
                displayed = next;
                questionPanel.Visible = next != null;
                PerformLayout();
            }
            RefreshOutput();
        }

        private Panel transfer;
        private Label transferStatus;
        private Button transferPause, transferExtend, transferCancel;
        private DownloadControl transferring;

        private void RefreshTransfer()
        {
            var control = displayed != null || CurrentRun == null ? null : CurrentRun.Downloads;
            string status = control == null ? "" : control.Status;
            if (String.IsNullOrEmpty(status)) control = null;
            if (control == null && transferring == null) return;
            if (transfer == null) {
                transfer = new Panel { BackColor = Color.FromArgb(242, 247, 251) };
                transferStatus = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
                transferPause = Ui.Button("일시정지", false);
                transferExtend = Ui.Button("+60분", false);
                transferCancel = Ui.Button("받기 취소", false);
                transferPause.Click += delegate {
                    var d = transferring;
                    if (d == null) return;
                    if (d.Paused) d.Resume(); else d.Pause();
                    RefreshTransfer();
                };
                transferCancel.Click += delegate { if (transferring != null) transferring.Cancel(); };
                transferExtend.Click += delegate { if (transferring != null) transferring.Extend(); };
                transfer.Controls.AddRange(new Control[] { transferStatus, transferPause, transferExtend, transferCancel });
                workspaceSurface.Controls.Add(transfer);
            }
            if (control != null) {
                transferStatus.Text = status;
                transferPause.Text = control.Paused ? "계속 받기" : "일시정지";
            }
            if (transferring == control) return;
            transferring = control;
            transfer.Visible = control != null;
            PerformLayout();
        }

        private void RefreshOutput()
        {
            RefreshTransfer();
            var job = displayed != null || transferring != null ? null : CurrentRun;
            bool changed = displayingOutput != job;
            displayingOutput = job;
            string text = job == null ? (changed ? "" : null) : job.Tail.Read(changed);
            if (text == null) return;
            if (text.Length != 0 && consoleText == null) {
                consoleText = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    Font = Design.Type(13), BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(29, 37, 50),
                    ForeColor = Color.FromArgb(224, 240, 250), AccessibleName = "최근 명령 출력", Visible = false };
                consoleToggle = new SoftButton("접기") { Visible = false };
                consoleToggle.Click += delegate {
                    if (CurrentRun == null) return;
                    CurrentRun.Folded = !CurrentRun.Folded;
                    RefreshConsoleLayout();
                };
                workspaceSurface.Controls.AddRange(new Control[] { consoleText, consoleToggle });
            }
            if (consoleText == null) return;
            bool existed = consoleText.TextLength != 0;
            consoleText.Text = text;
            if (changed || existed != (text.Length != 0)) RefreshConsoleLayout();
            if (consoleText.Visible) { consoleText.SelectionStart = text.Length; consoleText.ScrollToCaret(); }
        }

        private void RefreshConsoleLayout()
        {
            consoleToggle.Visible = displayingOutput != null && consoleText.TextLength != 0;
            bool folded = displayingOutput != null && displayingOutput.Folded;
            consoleText.Visible = consoleToggle.Visible && !folded;
            consoleToggle.Text = folded ? "출력 보기" : "접기";
            PerformLayout();
        }

        private int LayoutInteraction(int left, int width, int bottom)
        {
            int x = left + Px(16), w = width - Px(32);
            if (transferring != null && displayed == null) {
                int h = Px(w < Px(590) ? 70 : 40);
                transfer.SetBounds(x, bottom - h, w, h);
                int y = h - Px(36);
                transferStatus.SetBounds(Px(8), 0, Math.Max(1, w - Px(y > Px(4) ? 16 : 269)), Px(36));
                transferPause.SetBounds(w - Px(260), y, Px(86), Px(32));
                transferExtend.SetBounds(w - Px(170), y, Px(72), Px(32));
                transferCancel.SetBounds(w - Px(94), y, Px(90), Px(32));
                return h + Px(6);
            }
            if (displayed != null && questionPanel != null) {
                int h = Px(124);
                questionPanel.SetBounds(x, bottom - h, w, h);
                questionText.SetBounds(Px(12), Px(8), w - Px(24), Px(48));
                answerHint.SetBounds(Px(11), Px(59), w - Px(20), Px(21));
                answerSubmit.SetBounds(w - Px(displayed.Retry ? 167 : 80), Px(81), Px(displayed.Retry ? 157 : 70), Px(34));
                answerSkip.SetBounds(answerSubmit.Left - Px(94), Px(81), Px(88), Px(34));
                answerBox.SetBounds(Px(12), Px(85), Math.Max(Px(70), answerSkip.Left - Px(20)), Px(28));
                return h + Px(6);
            }
            if (consoleToggle == null || !consoleToggle.Visible) return 0;
            int height = consoleText.Visible ? Px(bottom < Px(330) ? 64 : 104) : Px(32);
            consoleToggle.SetBounds(x + w - Px(86), bottom - height, Px(86), Px(32));
            consoleText.SetBounds(x, bottom - height, w - Px(92), height);
            return height + Px(4);
        }
    }
}
