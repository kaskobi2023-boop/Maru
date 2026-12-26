using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Maru
{
    internal sealed partial class Workspace
    {
        private void CheckSnapshot(Edit e, string expected)
        {
            if (CurrentHash(e.Relative) != expected)
                throw new IOException("파일 내용이 달라졌습니다. 다시 읽어 주세요. " + e.Relative);
        }

        private void BackupEdits(List<Edit> edits, CancellationToken cancel)
        {
            foreach (var e in edits) {
                cancel.ThrowIfCancellationRequested();
                CheckSnapshot(e, e.Receipt.BeforeHash);
            }
            foreach (var e in edits) {
                cancel.ThrowIfCancellationRequested();
                if (e.Before != null) e.Receipt.Backup = SaveBackup(e.Path, e.Before);
            }
        }

        private void ApplyEdits(List<Edit> edits, CancellationToken cancel, Action beforeEffect)
        {
            // The journal is durable before any target changes. A competing writer can
            // still intervene, so check the whole set and then each individual swap.
            foreach (var e in edits) {
                cancel.ThrowIfCancellationRequested();
                CheckSnapshot(e, e.Receipt.BeforeHash);
            }
            try {
                foreach (var e in edits) WriteEdit(e, false, cancel, beforeEffect);
                if (edits.Count > 1) foreach (var e in edits) CheckSnapshot(e, e.Receipt.AfterHash);
            } catch {
                // Compensate in reverse order. A newer external edit must never be
                // overwritten. The journal reconciles any unresolved paths by hash.
                for (int i = edits.Count - 1; i >= 0; i--) {
                    if (!edits[i].Applied) continue;
                    try { WriteEdit(edits[i], true, CancellationToken.None, null); }
                    catch (Exception) { /* Continue restoring independent files. */ }
                }
                throw;
            }
        }

        private void WriteEdit(Edit e, bool restore, CancellationToken cancel, Action beforeEffect)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] data = restore ? e.Before : e.After;
            string expected = restore ? e.Receipt.AfterHash : e.Receipt.BeforeHash;
            string target = restore ? e.Receipt.BeforeHash : e.Receipt.AfterHash;
            string parent = Path.GetDirectoryName(e.Path);
            string temp = null;
            Resolve(e.Relative);
            try {
                if (data != null) {
                    if (expected == "-" && !restore && !Directory.Exists(parent)) {
                        if (beforeEffect != null) beforeEffect();
                        cancel.ThrowIfCancellationRequested();
                        Resolve(e.Relative);
                        Directory.CreateDirectory(parent);
                        Resolve(e.Relative);
                    }
                    string candidate = Path.Combine(parent, ".maru-" + Guid.NewGuid().ToString("N") + ".tmp");
                    using (var stream = File.Open(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                        temp = candidate;
                        stream.Write(data, 0, data.Length);
                        stream.Flush(true);
                    }
                }
                if (beforeEffect != null) beforeEffect();
                cancel.ThrowIfCancellationRequested();
                Resolve(e.Relative);
                using (var original = expected == "-" ? null : File.Open(e.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
                    if (original != null && Hash(original) != expected)
                        throw new IOException("저장 중 파일이 변경됐습니다. 다시 읽어 주세요. " + e.Relative);
                    // ReplaceFile needs write access to the staged file on Windows.
                    if (temp != null) {
                        CheckLink(temp);
                        using (var staged = File.OpenRead(temp))
                            if (Hash(staged) != target) throw new IOException("임시 파일이 변경됐습니다. " + e.Relative);
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (original == null) File.Move(temp, e.Path);
                    else if (data == null) File.Delete(e.Path);
                    else File.Replace(temp, e.Path, null);
                    e.Applied = !restore;
                    temp = null;
                }
                CheckSnapshot(e, target);
            } finally {
                if (temp != null) {
                    Resolve(e.Relative);
                    CheckLink(temp);
                    File.Delete(temp);
                }
            }
        }
    }
}
