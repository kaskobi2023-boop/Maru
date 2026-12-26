using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Maru
{
    // The registration ID already identifies the folder of saved chats. The index
    // never contains the user's name, email, subject, tokens or list of projects.
    internal sealed class HistoryLink
    {
        public string ClientId { get; set; }
        public string OwnerProof { get; set; }

        private static string Proof(string host, string client, string subject)
        {
            using (var hash = SHA256.Create())
                return Login.Base64Url(hash.ComputeHash(Encoding.UTF8.GetBytes(host + "\0" + client + "\0" + subject)));
        }

        internal static HistoryLink From(Account account, string host)
        {
            return new HistoryLink { ClientId = account.ClientId, OwnerProof = Proof(host, account.ClientId, account.Subject) };
        }

        internal bool Matches(string host, string subject)
        {
            return !String.IsNullOrWhiteSpace(subject) && OwnerProof == Proof(host, ClientId, subject);
        }
    }

    internal sealed class HistoryIndex
    {
        public string Host { get; set; }
        public List<HistoryLink> Links { get; set; }
    }

    internal sealed partial class Profile
    {
        private string HistoryPath { get { return Path.Combine(DirectoryPath, "history-links.dat"); } }
        internal readonly List<HistoryLink> Histories;

        // Temporary credentials never enter Settings, even briefly during a refresh.
        internal Account Guest { get; private set; }
        private List<string> previousProjects;

        internal void BeginGuest(Account account)
        {
            if (HistoryFor(account.ClientId) == null) {
                var link = HistoryLink.From(account, Data.Host);
                Histories.Insert(0, link);
                try { SaveHistoryIndex(); }
                catch { Histories.Remove(link); account.Forget(); throw; }
            }
            previousProjects = Data.ProjectFolders;
            Data.ProjectFolders = null;
            Guest = account;
        }

        internal void EndGuest()
        {
            Guest.Forget();
            Guest = null;
            Data.ProjectFolders = previousProjects;
            previousProjects = null;
            if (Data.Accounts.Count == 0) {
                Data.ProjectFolders = null;
                Data.Welcomed = false;
                File.Delete(path);
            }
        }

        internal HistoryLink HistoryFor(string client)
        {
            return Histories.FirstOrDefault(h => h.ClientId == client);
        }

        private void SaveHistoryIndex()
        {
            WriteProtected(HistoryPath, new HistoryIndex { Host = Data.Host, Links = Histories });
        }

        // The account remains detached throughout the browser and code exchange.
        // The caller checks the signature, audience, nonce and owner before reaching here.
        internal void UnlockHistory(HistoryLink history, Account account)
        {
            string previous = Data.Active;
            Data.Accounts.Add(account);
            Data.Active = account.ClientId;
            try {
                Save();
                Histories.Remove(history);
                SaveHistoryIndex();
            } catch {
                if (!Histories.Contains(history)) Histories.Insert(0, history);
                Data.Accounts.Remove(account);
                Data.Active = previous;
                account.Forget();
                if (Data.Accounts.Count == 0) File.Delete(path);
                else Save();
                throw;
            }
        }
    }
}
