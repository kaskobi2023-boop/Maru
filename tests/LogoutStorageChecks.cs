using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Maru
{
    internal static class LogoutStorageChecks
    {
        internal static void Run(string directory)
        {
            string home = Path.Combine(directory, "logout-storage");
            string suffix = "." + Guid.NewGuid().ToString("N");
            using (var profile = new Profile(home)) {
                profile.Data.Accounts.Add(new Account { ClientId = "fixture", Refresh = "mock" });
                profile.Save();
                string account = Path.Combine(home, "account.dat");
                var store = new History(home, "fixture");
                var chat = ChatRecord.New("fixture", directory, "retain");
                store.Save(chat);
                store.Summarize(chat);
                chat.Pending = true;
                chat.Turns.Add(new List<object> { "tail" });
                store.Checkpoint(chat);
                store.WriteBatch(new RepairBatch { Chat = chat.Id });
                string file = Directory.GetFiles(home, chat.Id + ".dat", SearchOption.AllDirectories).Single();
                File.Copy(file, file + suffix);
                MaruLibrary.Open(home, "fixture").Save();
                string library = Directory.GetFiles(home, "library-*.dat").Single();
                File.Copy(library, library + suffix);

                string downloads = Directory.CreateDirectory(Path.Combine(home, "Downloads")).FullName;
                string workspace = Directory.CreateDirectory(Path.Combine(home, "Workspace")).FullName;
                string backups = Directory.CreateDirectory(Path.Combine(home, "Backups")).FullName;
                string[] retained = {
                    account, file, file + suffix, Path.ChangeExtension(file, ".nav"), Path.ChangeExtension(file, ".tail"),
                    Path.ChangeExtension(file, ".work"), library, library + suffix,
                    Write(downloads, ".maru-0123456789ABCDEF-" + chat.Id.ToUpperInvariant() + ".resume"),
                    Write(workspace, ".maru-" + chat.Id + ".part"), Write(workspace, "account.dat" + suffix),
                    Write(backups, "original.bak"), Write(home, "account.dat.old"), Write(home, "account.dat" + suffix + ".bak"),
                    Write(home, "account.dat." + new string('x', 32)), Write(home, "host.dat" + suffix)
                };
                var before = retained.ToDictionary(path => path, File.ReadAllBytes);
                string stale = account + suffix, locked = account + "." + Guid.NewGuid().ToString("N");
                File.Copy(account, stale);
                File.Copy(account, locked);
                using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                    Checks.Assert(!LogoutStorage.PurgeAccountTemps(home) && File.Exists(locked) && !File.Exists(stale),
                        "a locked credential temp reports incomplete cleanup without blocking other stale credential temps");
                }
                Checks.Assert(LogoutStorage.PurgeAccountTemps(home) && !File.Exists(locked) && LogoutStorage.PurgeAccountTemps(home),
                    "credential temp cleanup is safe to retry after the lock is released");
                Checks.Assert(before.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) && store.Read(chat.Id).Pending,
                    "logout temp cleanup preserves account.dat, chats, sidecars, libraries, downloads, backups and user files byte-for-byte");

                string link = Path.Combine(directory, "logout-link");
                if (CreateSymbolicLink(link, workspace, 3) || CreateSymbolicLink(link, workspace, 1)) {
                    try {
                        Checks.Assert(!LogoutStorage.PurgeAccountTemps(link) && File.Exists(Path.Combine(workspace, "account.dat" + suffix)),
                            "logout never follows a redirected profile directory");
                    } finally { Directory.Delete(link); }
                } else Console.WriteLine("SKIP logout symlink fixture: Windows link creation unavailable");
                string unexpected = Directory.CreateDirectory(stale).FullName;
                string nested = Write(unexpected, "account.dat" + suffix);
                Checks.Assert(!LogoutStorage.PurgeAccountTemps(home) && File.Exists(nested),
                    "a directory resembling a credential temp is reported without traversal");
            }
        }

        private static string Write(string folder, string name)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, "fixture");
            return path;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateSymbolicLink(string link, string target, int flags);
    }
}
