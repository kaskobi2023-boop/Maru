using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    internal sealed partial class Window
    {
        private bool endingGuest;

        private async void EndGuestOnClose()
        {
            endingGuest = true;
            Enabled = false;
            try {
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4))) {
                    status.Text = "공용 PC 로그아웃 중";
                    bool revoked = await login.SignOut(profile.Guest, limit.Token);
                    if (!revoked)
                        MessageBox.Show(this, "마루의 임시 로그인은 종료했습니다. 서버에서 갱신 토큰 폐기를 확인하지 못했습니다. 게스트 창도 모두 닫아 주세요.",
                            "공용 PC 로그아웃", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            } catch (Exception ex) {
                MessageBox.Show(this, Ui.Error(ex), "공용 PC 로그아웃 확인 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            } finally {
                endingGuest = false;
                if (!IsDisposed) BeginInvoke(new Action(Close));
            }
        }

        private async Task ConfirmLogout(Account target)
        {
            if (!CanNavigate || jobs.Count != 0 || target == null) return;
            int count = profile.Data.LogoutTargets(target).Length;
            string warning = target + "\r\n\r\n" +
                (count > 1 ? "이 PC에서 같은 계정으로 등록한 연결 " + count + "개를 모두 로그아웃합니다. 다른 워크스페이스도 포함됩니다.\r\n" : "") +
                "이 PC의 마루에서 로그인 정보와 보내지 않은 초안을 지웁니다. 저장된 대화와 작업 파일은 유지합니다.\r\n" +
                "공용 PC라면 브라우저에서도 로그아웃하거나 게스트 창을 모두 닫으세요.\r\n\r\n로그아웃할까요?";
            if (MessageBox.Show(this, warning, "마루 로그아웃", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await Run("로그아웃 중", async cancel => {
                try {
                    bool revoked = await ForgetLogin(target, cancel);
                    Notice("마루에서 로그아웃했습니다. 저장된 대화는 다시 로그인한 뒤 열 수 있습니다.\r\n" +
                        (revoked ? "서버에서 로그인 갱신 토큰 폐기를 확인했습니다." : "서버의 로그인 갱신 토큰 폐기는 확인하지 못했습니다. ChatGPT의 로그인 연결을 확인하세요.") +
                        "\r\n\r\n공용 PC에서는 브라우저에서도 로그아웃하거나 게스트 창을 모두 닫으세요.",
                        "마루 로그아웃");
                } catch (Exception ex) {
                    // Esc only cancels the remote request. Never suppress local cleanup failures.
                    MessageBox.Show(this, Ui.Error(ex), "로그아웃 확인 필요", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
        }

        internal async Task<bool> ForgetLogin(Account target, CancellationToken cancel)
        {
            if (jobs.Count != 0 || preparingImages || target == null ||
                (target != profile.Guest && !profile.Data.Accounts.Contains(target)))
                throw new InvalidOperationException("작업을 마친 다음 로그아웃할 연결을 선택해 주세요.");
            var targets = target == profile.Guest ? new[] { target } : profile.Data.LogoutTargets(target);
            bool current = targets.Contains(selected);
            ClearMenu();
            profile.Data.ProjectFolders = null;
            if (current) {
                selected = null;
                folder = null;
                choices.Clear();
                chosen = null;
                reasoning = null;
                launchMode = Mode.Review;
                enableHelpers = false;
                prompt.Enabled = false;
                ResetChat();
                prompt.ClearUndo();
                hints.SetToolTip(status, "");
                activity.Text = elapsed.Text = "";
                // ResetChat may save a draft before changing views. Clear that draft as well.
                LoadSidebar();
            }
            try {
                // Include scans cancelled during previous account switches. Each scan handles
                // its own errors, and logout must still run after a cancelled or failed read.
                try { await Task.WhenAll(sidebarReaders.ToArray()); }
                catch (Exception) { }
                return await login.SignOutGroup(targets, cancel);
            } finally {
                if (current) prompt.Enabled = true;
                FillSidebar();
                UpdateControls();
            }
        }
    }
}
