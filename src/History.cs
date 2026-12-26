using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Maru
{
    internal sealed class ChatRecord
    {
        public string Id { get; set; }
        public string Account { get; set; }
        public string Folder { get; set; }
        public string Title { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }
        public string Speed { get; set; }
        public Dictionary<string, List<string>> SpeedNotes { get; set; }
        public bool Pending { get; set; }
        public List<List<object>> Turns { get; set; }
        public List<RepairStep> Repairs { get; set; }
        public RepairBatch PendingBatch { get; set; }
        public List<string> UnconfirmedActions { get; set; }
        public List<string> LaunchTargets { get; set; }
        public ImageBatchRecord ImageBatch { get; set; }
        public string CommitId { get; set; }
        internal int StoredCount;

        internal ChatRecord Snapshot(bool latestOnly)
        {
            var copy = (ChatRecord)MemberwiseClone();
            if (latestOnly) copy.Turns = new List<List<object>> { Turns.Last() };
            else copy.CommitId = Guid.NewGuid().ToString("N");
            return copy;
        }

        internal static ChatRecord New(string account, string folder, string prompt)
        {
            string title = prompt.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            if (title.Length > 48) title = title.Substring(0, Char.IsHighSurrogate(title[47]) ? 47 : 48) + "…";
            return new ChatRecord { Id = Guid.NewGuid().ToString("N"), Account = account, Folder = folder,
                Title = title, Turns = new List<List<object>>() };
        }
    }

    internal sealed class ChatSummary
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Folder { get; set; }
        public long Revision { get; set; }

        internal static ChatSummary From(ChatRecord record, long revision)
        {
            return new ChatSummary { Id = record.Id, Folder = record.Folder, Title = record.Title, Revision = revision };
        }
    }

    internal sealed class History
    {
        private sealed class ProgressRecord
        {
            public int Index { get; set; }
            public ChatRecord Current { get; set; }
        }
        private readonly string root, account;

        internal History(string profile, string account)
        {
            this.account = account;
            using (var sha = SHA256.Create())
                root = Path.Combine(profile, "Chats", Login.Base64Url(sha.ComputeHash(Encoding.UTF8.GetBytes(account))));
        }

        private string FileName(string id)
        {
            return Path.Combine(root, Guid.ParseExact(id, "N").ToString("N") + ".dat");
        }

        internal void Save(ChatRecord record)
        {
            if (record.Account != account) throw new InvalidOperationException("대화와 계정이 일치하지 않습니다.");
            Directory.CreateDirectory(root);
            var copy = record.Snapshot(false);
            Profile.WriteProtected(FileName(record.Id), copy);
            record.CommitId = copy.CommitId;
            record.StoredCount = record.Turns.Count;
            // A stale tail after an interrupted cleanup is ignored by generation on read.
            try { File.Delete(ProgressFile(record.Id)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private string ProgressFile(string id) { return Path.ChangeExtension(FileName(id), ".tail"); }

        // The caller awaits every write before mutating the conversation or dispatching a repair.
        // Keep the previous, immutable turns in .dat and only replace the in-flight turn.
        internal void Checkpoint(ChatRecord record)
        {
            if (record.Account != account) throw new InvalidOperationException("대화와 계정이 일치하지 않습니다.");
            int index = record.Turns.Count - 1;
            if (!record.Pending || String.IsNullOrEmpty(record.CommitId) || index < 0 ||
                (index != record.StoredCount && index != record.StoredCount - 1) || !File.Exists(FileName(record.Id))) {
                Save(record);
                return;
            }
            Profile.WriteProtected(ProgressFile(record.Id), new ProgressRecord { Index = index, Current = record.Snapshot(true) });
        }

        private string JournalFile(string id) { return Path.ChangeExtension(FileName(id), ".work"); }

        internal void WriteBatch(RepairBatch batch)
        {
            Directory.CreateDirectory(root);
            Profile.WriteProtected(JournalFile(batch.Chat), batch);
        }

        internal void ClearBatch(string id) { File.Delete(JournalFile(id)); }

        internal bool Recover(ChatRecord record, Workspace workspace)
        {
            if (record.Account != account) throw new InvalidDataException("작업 기록의 계정이 일치하지 않습니다.");
            if (!RepairJournal.HasGap(record)) return false;
            string path = JournalFile(record.Id);
            var batch = File.Exists(path) ? Profile.ReadProtected<RepairBatch>(path) : null;
            if (!String.Equals(Path.GetFullPath(record.Folder), workspace.Root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("작업 기록과 현재 작업 폴더가 다릅니다.");
            RepairJournal.Recover(record, batch, workspace);
            Save(record);
            ClearBatch(record.Id);
            return true;
        }

        internal ChatRecord Read(string id)
        {
            var record = Profile.ReadProtected<ChatRecord>(FileName(id));
            if (record.Account != account || record.Id != id || record.Turns == null)
                throw new InvalidDataException("선택한 계정의 대화 기록을 확인할 수 없습니다.");
            record.StoredCount = record.Turns.Count;
            string path = ProgressFile(id);
            if (record.CommitId != null && File.Exists(path)) {
                var delta = Profile.ReadProtected<ProgressRecord>(path);
                if (delta == null || delta.Current == null || delta.Current.Id != id || delta.Current.Account != account)
                    throw new InvalidDataException("진행 중인 대화의 계정을 확인할 수 없습니다.");
                ChatRecord current = delta.Current;
                if (current.CommitId == record.CommitId) {
                    if (current.Folder != record.Folder || !current.Pending || current.Turns == null ||
                        current.Turns.Count != 1 || current.Turns[0] == null || delta.Index < 0 ||
                        (delta.Index != record.StoredCount && delta.Index != record.StoredCount - 1))
                        throw new InvalidDataException("진행 중인 대화의 순서를 확인할 수 없습니다.");
                    if (delta.Index == record.StoredCount) record.Turns.Add(current.Turns[0]);
                    else record.Turns[delta.Index] = current.Turns[0];
                    current.Turns = record.Turns;
                    // Consolidate this recovered tail before a second turn can replace it.
                    current.StoredCount = -1;
                    return current;
                }
            }
            return record;
        }

        internal IEnumerable<string> Ids()
        {
            if (!Directory.Exists(root)) return Enumerable.Empty<string>();
            return Directory.EnumerateFiles(root, "*.dat").OrderByDescending(File.GetLastWriteTimeUtc).Select(Path.GetFileNameWithoutExtension);
        }

        internal List<ChatSummary> Summaries(CancellationToken cancel)
        {
            var summaries = new List<ChatSummary>();
            foreach (string id in Ids()) {
                cancel.ThrowIfCancellationRequested();
                try { summaries.Add(ReadSummary(id)); }
                catch (Exception) { summaries.Add(null); }
            }
            return summaries;
        }

        private ChatSummary ReadSummary(string id)
        {
            string file = FileName(id);
            string preview = Path.ChangeExtension(file, ".nav");
            long revision = File.GetLastWriteTimeUtc(file).Ticks;
            if (File.Exists(preview)) {
                try {
                    ChatSummary summary = Profile.ReadProtected<ChatSummary>(preview);
                    if (summary.Id == id && summary.Revision == revision) return summary;
                } catch (Exception) { }
            }
            ChatSummary rebuilt = ChatSummary.From(Read(id), revision);
            CacheSummary(preview, rebuilt);
            return rebuilt;
        }

        internal ChatSummary Summarize(ChatRecord record)
        {
            string file = FileName(record.Id);
            ChatSummary summary = ChatSummary.From(record, File.GetLastWriteTimeUtc(file).Ticks);
            CacheSummary(Path.ChangeExtension(file, ".nav"), summary);
            return summary;
        }

        private static void CacheSummary(string file, ChatSummary summary)
        {
            try { Profile.WriteProtected(file, summary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (CryptographicException) { }
        }

        internal void Delete(string id)
        {
            string file = FileName(id);
            File.Delete(file);
            File.Delete(ProgressFile(id));
            if (File.Exists(JournalFile(id))) ClearBatch(id);
            try { File.Delete(Path.ChangeExtension(file, ".nav")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
