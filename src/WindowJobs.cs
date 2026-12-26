using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Maru
{
    internal sealed partial class Window
    {
        // All transitions, callbacks and controls are owned by the window's UI thread.
        // Keep a view only for the selected thread and the (at most three) active jobs.
        private sealed class ChatJob
        {
            internal ChatRecord Record;
            internal ConversationView View;
            internal Agent Worker;
            internal DownloadControl Downloads;
            internal Model Model;
            internal Mode Permission;
            internal readonly CancellationTokenSource Stop = new CancellationTokenSource();
            internal readonly TurnSteering Steering = new TurnSteering();
            internal readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
            internal readonly StringBuilder Fragments = new StringBuilder();
            internal string Phase = "요청 준비 중", FragmentKind;
            internal long LastUpdate, Received;
            internal bool Network, Waiting, Saving;
            internal int[] Context;
            internal TaskCompletionSource<bool> Resume;
            internal Question Question;
            internal bool Folded;
            internal readonly OutputTail Tail = new OutputTail();
        }

        private sealed class ChatDraft
        {
            internal string Text, ModelId, Effort, Speed;
            internal Mode? Permission;
            internal ChatImage[] Images;
            internal string[] Programs;
        }

        private readonly Dictionary<string, ChatJob> jobs = new Dictionary<string, ChatJob>();
        private readonly Dictionary<string, ChatDraft> drafts = new Dictionary<string, ChatDraft>();
        private readonly Dictionary<string, Mode> threadModes = new Dictionary<string, Mode>();
        private readonly Dictionary<string, string> threadErrors = new Dictionary<string, string>();
        private readonly Dictionary<string, string> runStates = new Dictionary<string, string>();
        private ChatJob desktopOwner;
        private int helperCount;
        private bool enableHelpers;
        private int ActiveSlots { get { return jobs.Count + helperCount; } }

        private bool AcquireHelper()
        {
            if (closing || ActiveSlots >= Service.MaxParallelChats) return false;
            helperCount++;
            JobStatus();
            UpdateControls();
            return true;
        }

        private void ReleaseHelper()
        {
            helperCount--;
            if (closing || !ready || IsDisposed) return;
            JobStatus();
            UpdateControls();
        }

        private ChatJob CurrentRun {
            get {
                ChatJob job;
                return conversation != null && jobs.TryGetValue(conversation.Id, out job) ? job : null;
            }
        }

        private bool CanNavigate { get { return !closing && globalOperation == null && !preparingImages && !approving; } }
        private string NewDraftKey { get { return "new:" + (folder ?? ""); } }

        private void SaveDraft()
        {
            string key = conversation == null ? NewDraftKey : conversation.Id;
            if (conversation != null) threadModes[key] = mode;
            if (prompt.TextLength == 0 && pendingImages.Count == 0 && programDraft.Count == 0) {
                drafts.Remove(key);
                return;
            }
            drafts[key] = new ChatDraft { Text = prompt.Text, Images = pendingImages.ToArray(), Programs = programDraft.ToArray(),
                ModelId = chosen == null ? null : chosen.Id, Effort = reasoning, Speed = tier, Permission = mode };
        }

        private void RestoreDraft(string key)
        {
            Mode previous;
            if (threadModes.TryGetValue(key, out previous)) mode = previous;
            ChatDraft draft;
            if (drafts.TryGetValue(key, out draft)) {
                drafts.Remove(key);
                if (CurrentRun == null) {
                    if (draft.Permission.HasValue) mode = draft.Permission.Value;
                    if (draft.ModelId != null) {
                        chosen = choices.FirstOrDefault(m => m.Id == draft.ModelId);
                        reasoning = chosen != null && chosen.Efforts.Contains(draft.Effort) ? draft.Effort : null;
                        tier = chosen != null && chosen.Speeds.Contains(draft.Speed) ? draft.Speed : null;
                    }
                }
                if (draft.Images != null) pendingImages.AddRange(draft.Images);
                if (draft.Programs != null) programDraft.UnionWith(draft.Programs);
                prompt.Text = draft.Text;
                prompt.SelectionStart = prompt.TextLength;
                RefreshImages();
            }
            UpdateControls();
        }

        private void SwitchView(ChatJob next, bool keepDraft)
        {
            var previous = CurrentRun;
            if (!keepDraft) SaveDraft();
            if (previous != null) FlushFragments(previous);
            ClearContextInfo();
            // Switching a live thread must never run recovery or mark its partial turn complete.
            if (previous != null || next != null) {
                var old = chat;
                old.Background = true;
                old.Visible = false;
                workspaceSurface.Controls.Remove(old);
                chat = next == null ? new ConversationView { Reveal = old.Reveal } : next.View;
                if (next == null) BindDrop(chat);
                if (previous == null) old.Dispose();
                chat.Visible = false;
                chat.Background = false;
                workspaceSurface.Controls.Add(chat);
            } else chat.Clear();
            conversation = next == null ? null : next.Record;
            agent = next == null ? null : next.Worker;
            tier = next == null ? null : next.Record.Speed;
            mode = next == null ? launchMode : next.Permission;
            if (next != null) {
                folder = next.Record.Folder;
                chosen = next.Model;
                reasoning = next.Record.Effort;
            }
            if (!keepDraft) {
                imageDraft++;
                prompt.Clear();
                programDraft.Clear();
                pendingImages.Clear();
                RefreshImages();
            }
            activity.Visible = elapsed.Visible = next != null;
            if (globalOperation == null) status.Text = "";
            JobStatus();
            UpdateControls();
        }

        private void ShowJob(ChatJob job)
        {
            SwitchView(job, false);
            RestoreDraft(job.Record.Id);
            mode = job.Permission;
            FlushFragments(job);
            chat.SetPendingSteering(job.Steering.PendingText());
            if (job.Context != null) ReportContext(job.Context[0], job.Context[1], job.Context[2], job.Context[3]);
            CloseSidebarDrawer();
            PaintActivity();
            UpdateControls();
            WakeWaitingJobs();
        }

        private void JobStatus()
        {
            if (!ready || closing || globalOperation != null) return;
            var job = CurrentRun;
            string message = job != null && job.Stop.IsCancellationRequested ? "중지 중" :
                desktopOwner != null && desktopOwner == job && desktopTitle != null ?
                    (desktopHotkey ? "창 공유 중 · Ctrl+Shift+F10으로 중지" : "창 공유 중 · 마루에서 중지") :
                helperCount > 0 ? "대화 " + jobs.Count + " · 보조 " + helperCount + "  (" + ActiveSlots + "/3)" :
                job == null && ActiveSlots >= Service.MaxParallelChats ? "작업 3/3 · 완료 후 전송 가능" :
                jobs.Count > 0 ? "진행 중인 작업 " + jobs.Count + " / " + Service.MaxParallelChats : "";
            if (desktopOwner == null && jobs.Values.Any(j => j != job && (j.Waiting || j.Question != null)))
                message = "대기 중인 대화를 열어 주세요  ·  " + ActiveSlots + " / " + Service.MaxParallelChats;
            status.Text = message;
            hints.SetToolTip(status, message);
        }

        private void SetState(ChatJob job, string state)
        {
            if (job == null || !ready) return;
            runStates[job.Record.Id] = job.Stop.IsCancellationRequested ? "중지 중" : state;
            sidebar.SetRunStates(runStates);
            JobStatus();
        }

        private void WakeWaitingJobs()
        {
            foreach (var job in jobs.Values)
                if (job.Resume != null) job.Resume.TrySetResult(true);
        }

        private void StopJob(ChatJob job)
        {
            if (job.Saving || job.Stop.IsCancellationRequested) return;
            SetState(job, "중지 중");
            job.Stop.Cancel();
            if (job == desktopOwner && desktopDialog != null && !desktopDialog.IsDisposed)
                desktopDialog.DialogResult = DialogResult.Cancel;
            JobStatus();
            UpdateControls();
        }

        // No polling or worker thread per pending confirmation. Only the requesting
        // conversation may present the dialog. A desktop lease lasts for one request.
        private async Task PrepareTool(ChatJob job, string name, bool retry, CancellationToken cancel)
        {
            bool desktop = DesktopSession.IsTool(name);
            bool review = retry || LearnTools.IsTool(name) || (!RepairJournal.ReadOnlyTool(name) && name != "terminal_poll" && name != "terminal_stop" &&
                (job.Permission == Mode.Review || job.Permission == Mode.Files && name != "create" && name != "replace" && name != "patch_files"));
            if (!desktop && !review) return;
            try {
                while (job != CurrentRun || desktop && desktopOwner != null && desktopOwner != job) {
                    cancel.ThrowIfCancellationRequested();
                    if (job.Steering.PendingCount > 0) return;
                    job.Waiting = true;
                    var signal = job.Resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    SetState(job, desktop ? "화면 대기" : "승인 대기");
                    if (job == CurrentRun) PaintActivity();
                    using (cancel.Register(() => signal.TrySetCanceled())) await signal.Task;
                }
            } finally {
                if (job.Waiting) {
                    job.Resume = null;
                    job.Waiting = false;
                    SetState(job, "진행 중");
                    if (job == CurrentRun) PaintActivity();
                }
            }
        }

        private Agent CreateAgent(ChatRecord record, History store)
        {
            string id = record.Id;
            var work = new Workspace(record.Folder, Path.Combine(profile.DirectoryPath, "Backups"),
                review => Approve(jobs[id], review), message => JobLog(jobs[id], "status", message));
            work.BeforeLaunchReview = cancel => PrepareTool(jobs[id], "verify_launch", false, cancel);
            var worker = new Agent(service, work, (kind, text) => JobLog(jobs[id], kind, text), record, null,
                (phase, count, network) => {
                    var job = jobs[id];
                    bool changed = phase != job.Phase;
                    job.Phase = phase;
                    job.Received = count;
                    job.Network = network;
                    job.LastUpdate = job.Watch.ElapsedMilliseconds;
                    if (job == CurrentRun && changed) PaintActivity();
                }, store, detail => record == conversation && !InputSuperseded &&
                    MessageBox.Show(this, detail, "중단된 작업 다시 실행", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes && !InputSuperseded);
            worker.BeforeTool = (name, retry, cancel) => PrepareTool(jobs[id], name, retry, cancel);
            worker.PromptUser = (question, options, retry, cancel) => RequestAnswer(jobs[id], question, options, retry, cancel);
            worker.AcquireHelper = AcquireHelper;
            worker.ReleaseHelper = ReleaseHelper;
            worker.ContextChanged = (characters, budget, turns, results) => {
                ChatJob job;
                if (jobs.TryGetValue(id, out job)) job.Context = new[] { characters, budget, turns, results };
                if (conversation == record) ReportContext(characters, budget, turns, results);
            };
            return worker;
        }

        private async Task StartJob(string input, string caption, string draftText, ChatImage[] images, string[] documents = null)
        {
            var record = conversation;
            string id = record.Id;
            var accountAtStart = selected;
            var store = History;
            if (agent == null) agent = CreateAgent(record, store);
            var job = new ChatJob { Record = record, View = chat, Worker = agent, Model = chosen, Permission = mode };
            jobs.Add(id, job);
            threadErrors.Remove(id);
            Exception failure = null;
            ChatSummary saved = null;
            try {
                job.Worker.ModelContextTokens = job.Model.ContextTokens;
                job.Worker.SupportsProjectImages = job.Model.SupportsImageInput;
                job.Downloads = new DownloadControl(profile.DirectoryPath, accountAtStart.ClientId + "\0" + record.Id);
                job.Worker.Downloads = job.Downloads;
                job.Worker.Documents = documents;
                job.Worker.Library = MaruLibrary.ForJob(profile.DirectoryPath, accountAtStart.ClientId);
                job.Worker.ShellHealth = shellHealth;
                job.Worker.AllowDelegation = enableHelpers;
                job.Worker.TerminalOutput = job.Tail.Append;
                ClearContextInfo();
                prompt.Clear();
                pendingImages.Clear();
                RefreshImages();
                Log("user", caption);
                record.Pending = true;
                TrackThread(record, ChatSummary.From(record, 0));
                SetState(job, "진행 중");
                activity.Visible = elapsed.Visible = true;
                clock.Start();
                PaintActivity();
                UpdateControls();
                chat.ScrollToEnd();
                prompt.Focus();
                var desktop = job.Model.SupportsImageInput ? new DesktopSession(
                    reason => job == CurrentRun ? PickDesktopWindow(reason) : null,
                    (target, detail, reason) => job == CurrentRun && job == desktopOwner && ApproveDesktopInput(target, detail, reason)) : null;
                try {
                    await job.Worker.Ask(input, job.Model.Id, ct => login.Access(accountAtStart, ct),
                        job.Stop.Token, record.Effort, job.Permission == Mode.ReadOnly, job.Permission == Mode.Full,
                        record.Speed, job.Model.Summaries, images, desktop, job.Steering);
                    record.Pending = false;
                } catch (Exception e) { failure = e; }
                if (job == desktopOwner) EndDesktopAccess();
                job.Saving = true;
                job.Phase = "대화 저장 중";
                job.Network = false;
                if (job == CurrentRun) { PaintActivity(); UpdateControls(); }
                // The slot remains reserved while the last encrypted checkpoint commits.
                saved = await Task.Run(() => { store.Save(record); return store.Summarize(record); });
            } catch (Exception e) {
                failure = e;
            } finally {
                if (job == desktopOwner) EndDesktopAccess();
                if (ready && !IsDisposed) CompleteJob(job, saved, failure, draftText, images);
                else jobs.Remove(id);
                job.Worker.TerminalOutput = null;
                job.Worker.Library = null;
                job.Worker.Downloads = null;
                job.Stop.Dispose();
            }
        }

        private void CompleteJob(ChatJob job, ChatSummary saved, Exception failure, string draftText, ChatImage[] images)
        {
            var record = job.Record;
            string id = record.Id;
            bool active = job == CurrentRun;
            bool stopped = job.Stop.IsCancellationRequested;
            string issue = failure == null ? null :
                saved == null ? "대화를 저장하지 못했습니다. " + Ui.Error(failure) :
                stopped ? "작업을 중지했습니다. 이미 실행한 작업은 결과를 확인하세요." :
                failure is OperationCanceledException ? "서버 응답을 기다리다 시간이 지났습니다. 이미 실행한 작업을 확인한 뒤 이어서 요청하세요." :
                Ui.Error(failure);
            string[] remaining = job.Steering.PendingText();
            FlushFragments(job);
            job.View.SetPendingSteering(new string[0]);
            if (issue != null) {
                threadErrors[id] = issue;
                job.View.Add("error", issue);
            }
            if (remaining.Length > 0 || (failure != null && images.Length > 0 && !stopped)) {
                ChatDraft draft;
                if (active) SaveDraft();
                if (!drafts.TryGetValue(id, out draft)) draft = new ChatDraft { Text = "" };
                if (remaining.Length > 0) {
                    draft.Text = String.Join("\r\n\r\n", remaining) + (String.IsNullOrEmpty(draft.Text) ? "" : "\r\n\r\n" + draft.Text);
                    job.View.Add("status", "적용되지 않은 추가 지시 " + remaining.Length + "건을 입력창에 돌려놓았습니다.");
                } else if (String.IsNullOrEmpty(draft.Text)) {
                    draft.Images = images;
                    draft.Text = draftText;
                }
                drafts[id] = draft;
            }
            job.View.Finish();
            jobs.Remove(id);
            threadModes[id] = job.Permission;
            runStates[id] = saved == null ? "확인 필요" : stopped ? "중지됨" : failure == null ? "완료" : "확인 필요";
            if (saved != null) TrackThread(record, saved);
            sidebar.SetRunStates(runStates);
            if (active) {
                activity.Visible = elapsed.Visible = false;
                RestoreDraft(id);
                if (job.Permission != mode) mode = job.Permission;
            } else job.View.Dispose();
            if (jobs.Count == 0) clock.Stop();
            if (selected != null && !selected.Enabled && jobs.Count == 0) {
                choices.Clear();
                chosen = null;
                reasoning = null;
                mode = Mode.Review;
            }
            JobStatus();
            UpdateControls();
            if (closing) {
                if (jobs.Count == 0 && globalOperation == null) BeginInvoke(new Action(Close));
                return;
            }
            if (active) {
                if (jobs.Count == 0 && failure != null) status.Text = stopped ? "중지됨" : "확인 필요";
                prompt.Focus();
                var error = failure as ServiceError;
                if (error != null && error.IsLimit && MessageBox.Show(this, "ChatGPT 사용량 관리 화면을 열까요?", "사용 한도",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) OpenUsage();
            }
        }

        private static void FlushFragments(ChatJob job)
        {
            if (job.Fragments.Length == 0) return;
            job.View.Add(job.FragmentKind, job.Fragments.ToString());
            job.Fragments.Clear();
        }

        private void JobLog(ChatJob job, string kind, string value)
        {
            if (!ready || job.View.IsDisposed) return;
            if (kind == "delta" || kind == "summary_delta") {
                if (job.FragmentKind != kind) FlushFragments(job);
                job.FragmentKind = kind;
                job.Fragments.Append(value);
                if (job.Fragments.Length >= 4096) FlushFragments(job);
                return;
            }
            FlushFragments(job);
            if (kind == "steering") job.View.SetPendingSteering(job.Steering.PendingText());
            job.View.Add(kind, kind == "result" ? DisplayResult(value) : value);
        }
    }
}
