using System;
using System.Drawing;
using System.Windows.Forms;

namespace Maru
{
    internal sealed class SteeringEditor : Form
    {
        internal static void AddChoice(Form dialog, FlowLayoutPanel row, Func<IWin32Window,bool> edit, DialogResult decline)
        {
            var button = Ui.Button("추가 지시…");
            button.AccessibleName = "동작 대신 추가 지시";
            button.Click += delegate { if (edit(dialog)) dialog.DialogResult = decline; };
            row.Controls.Add(button);
        }

        internal SteeringEditor(Func<string,string> queue)
        {
            Text = "Maru · 추가 지시";
            ShowInTaskbar = MaximizeBox = MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96,96);
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(440,246);
            MinimumSize = new Size(310,200);
            BackColor = Color.White;
            Font = Design.Type(15);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var note = new Label { Dock = DockStyle.Fill, AutoSize = true, UseMnemonic = false,
                Text = "보내면 확인 중인 동작을 건너뛰고 새 지시를 전달합니다.", ForeColor = Design.Gray };
            var input = new PromptBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, MaxLength = 60000,
                ScrollBars=ScrollBars.Vertical, AccessibleName = "추가 지시 내용" };
            var send = Ui.Button("건너뛰고 보내기", true);
            var cancel = Ui.Button("돌아가기");
            cancel.DialogResult = DialogResult.Cancel;
            send.Enabled = false;
            send.Click += delegate {
                string error = queue(input.Text);
                if (error == null) DialogResult = DialogResult.OK;
                else note.Text = error;
            };
            input.TextChanged += delegate { send.Enabled = !String.IsNullOrWhiteSpace(input.Text); };
            input.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && !e.Shift && !e.Alt && !input.Composing && send.Enabled) {
                    e.SuppressKeyPress = true; send.PerformClick();
                }
            };
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection=FlowDirection.RightToLeft };
            panel.Controls.Add(send); panel.Controls.Add(cancel);
            grid.Controls.Add(note,0,0); grid.Controls.Add(input,0,1); grid.Controls.Add(panel,0,2);
            Controls.Add(grid);
            CancelButton = cancel;
            ActiveControl = input;
        }
    }
}
