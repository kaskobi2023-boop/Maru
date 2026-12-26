using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class GuestSessionChecks
    {
        internal static async Task Run(string root)
        {
            string folder = Path.Combine(root, "guest-session");
            string path = Path.Combine(folder, "account.dat");
            string thread;
            var mock = new Provider();
            using (var service = new Service(mock))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                using (var profile = new Profile(folder)) {
                    var login = new Login(service, profile);
                    byte[] original = File.ReadAllBytes(path);
                    var account = await login.SignIn(null, url => mock.Browser = mock.Callback(url), limit.Token, null, true);
                    await mock.Browser;
                    Checks.Assert(profile.Guest == account && profile.Data.Accounts.Count == 0 && account.Enabled &&
                        File.ReadAllBytes(path).SequenceEqual(original), "initial guest token and identity are never saved to the account profile");
                    var record = ChatRecord.New(account.ClientId, root, "guest history");
                    thread = record.Id;
                    new History(folder, account.ClientId).Save(record);
                    account.Expires = 0;
                    profile.Save();
                    mock.RefreshIdentity = true;
                    string token = await login.Access(account, limit.Token);
                    string links = Json.Encode(Profile.ReadProtected<HistoryIndex>(Path.Combine(folder, "history-links.dat")));
                    Checks.Assert(token == "mock-rotated" && File.ReadAllBytes(path).SequenceEqual(original) &&
                        !links.Contains("mock-") && !links.Contains("local-test") && !links.Contains("@") && !links.Contains("guest history"),
                        "guest credential rotation writes no account, prompt, signed subject or token to either index");
                    // Simulate losing the window without a graceful logout.
                }
                using (var profile = new Profile(folder)) {
                    Checks.Assert(profile.Data.SelectedAccount() == null && profile.Data.Accounts.Count == 0 && profile.Guest == null,
                        "interrupted guest session cannot sign in on next launch");
                    var link = new Account { ClientId = profile.Histories.Single().ClientId };
                    var login = new Login(service, profile);
                    var account = await login.SignIn(link, url => mock.Browser = mock.Callback(url, "returning"), limit.Token, null, true);
                    await mock.Browser;
                    Checks.Assert(profile.Guest == account && profile.Data.SelectedAccount() == null &&
                        new History(folder, account.ClientId).Read(thread).Title == "guest history", "returning guest resumes the same conversation only after login");
                    Checks.Assert(await login.SignOut(account, limit.Token) && profile.Guest == null && !File.Exists(path) &&
                        account.IdToken == null && account.Subject == null && account.Email == null && account.Access == null &&
                        profile.Histories.Count == 1, "guest logout removes session but keeps anonymous conversation link");
                }
            }
        }
    }
}
