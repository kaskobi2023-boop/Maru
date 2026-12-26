using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class ResumeLoginChecks
    {
        private static bool SignedOut(Profile profile)
        {
            return !File.Exists(Path.Combine(profile.DirectoryPath, "account.dat")) &&
                profile.Data.Accounts.Count == 0 && profile.Data.Active == null && profile.Data.Pending == null &&
                profile.Data.SelectedAccount() == null;
        }

        private static async Task RejectResume<T>(Profile profile, Login login, Provider mock,
            CancellationToken cancel, string description) where T : Exception
        {
            var candidate = new Account { ClientId = profile.Histories.Single().ClientId };
            int before = mock.Codes.Count;
            bool rejected = false;
            try {
                await login.SignIn(candidate, url => mock.Browser = mock.Callback(url, "returning"), cancel);
            } catch (T) { rejected = true; }
            await mock.Browser;
            Checks.Assert(rejected && mock.Codes.Count == before + 1 && SignedOut(profile) &&
                candidate.Access == null && candidate.Refresh == null && candidate.IdToken == null &&
                candidate.PendingRefresh == null && candidate.Subject == null && candidate.Email == null &&
                profile.Histories.Single().ClientId == "oaiapp_localtest", description);
        }

        internal static async Task Run(string root)
        {
            string folder = Path.Combine(root, "resume-login");
            var mock = new Provider();
            using (var service = new Service(mock))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30))) {
                string host, subject, chatId, expected;
                using (var profile = new Profile(folder)) {
                    var login = new Login(service, profile);
                    Account account = await login.SignIn(null, url => mock.Browser = mock.Callback(url), limit.Token);
                    await mock.Browser;
                    host = profile.Data.Host;
                    subject = account.Subject;
                    var chat = ChatRecord.New(account.ClientId, root, "로그아웃 전에 저장한 대화");
                    chat.Model = "test-model";
                    chat.Turns.Add(new List<object> {
                        new { role = "user", content = "지난번에 정한 이름은?" },
                        new { role = "assistant", content = "마루입니다." }
                    });
                    var history = new History(folder, account.ClientId);
                    history.Save(chat);
                    chatId = chat.Id;
                    expected = Json.Encode(history.Read(chatId));
                    Checks.Assert(await login.SignOut(account, CancellationToken.None) && SignedOut(profile) &&
                        Json.Encode(account) == Json.Encode(new Account()), "logout removes the signed-in identity and credentials");
                }
                using (var profile = new Profile(folder)) {
                    string links = Json.Encode(profile.Histories);
                    Checks.Assert(SignedOut(profile) && profile.Data.Host == host &&
                        profile.Histories.Single().ClientId == "oaiapp_localtest" && !links.Contains(subject) &&
                        !links.Contains("example@example.invalid") && !links.Contains("mock-refresh") && !links.Contains("mock-first"),
                        "restart retains the history link without an active account, raw identity or tokens");
                    var login = new Login(service, profile);
                    mock.RejectCodes = 1;
                    await RejectResume<ServiceError>(profile, login, mock, limit.Token,
                        "failed exchange for saved history creates no pending registration or credentials");
                    mock.IdentitySubject = "different-signed-subject";
                    await RejectResume<InvalidDataException>(profile, login, mock, limit.Token,
                        "same email with a different signed subject cannot claim history or create a session");
                }
                using (var profile = new Profile(folder)) {
                    Checks.Assert(SignedOut(profile), "failed history login leaves no session after another restart");
                    mock.IdentitySubject = subject;
                    var login = new Login(service, profile);
                    var link = new Account { ClientId = profile.Histories.Single().ClientId };
                    Account account = await login.SignIn(link, url => mock.Browser = mock.Callback(url, "returning"), limit.Token);
                    await mock.Browser;
                    Checks.Assert(account.Enabled && account.Subject == subject && profile.Data.Active == account.ClientId &&
                        profile.Data.Accounts.Single() == account && profile.Data.Pending == null &&
                        (await login.Models(account, limit.Token)).Single().Id == "test-model" &&
                        Json.Encode(new History(folder, account.ClientId).Read(chatId)) == expected,
                        "verified returning identity restores model access and the exact original conversation");
                }
                using (var profile = new Profile(folder)) {
                    var account = profile.Data.SelectedAccount();
                    Checks.Assert(account != null && account.Enabled && account.Subject == subject &&
                        Json.Encode(new History(folder, account.ClientId).Read(chatId)) == expected,
                        "restarting after a verified return respects the new session and keeps the same chat");
                    await CheckGroup(profile, new Login(service, profile), mock);
                }
            }
        }

        private static async Task CheckGroup(Profile profile, Login login, Provider mock)
        {
            Account primary = profile.Data.Accounts.Single();
            var second = new Account { ClientId = "second", Subject = "second-sub", Email = primary.Email.ToUpperInvariant() };
            var other = new Account { ClientId = "other", Subject = "other-sub", Email = "other@example.invalid",
                Access = "keep-access", Refresh = "keep-refresh", Scopes = "chatgpt.tokens.use.direct" };
            var pending = new Account { ClientId = "unfinished" };
            profile.Data.Accounts.AddRange(new[] { second, other, pending });
            profile.Data.Pending = pending.ClientId;
            profile.Save();
            string retained = Json.Encode(new[] { other, pending });
            Account[] targets = profile.Data.LogoutTargets(primary);
            Checks.Assert(targets.Length == 2 && targets.Contains(primary) && targets.Contains(second) &&
                profile.Data.LogoutTargets(pending).Single() == pending,
                "logout groups verified registrations by email and isolates the unfinished registration");
            int revocations = 0;
            mock.OnRevoke = () => revocations++;
            bool revoked = await login.SignOutGroup(targets, CancellationToken.None);
            Settings disk = Profile.ReadProtected<Settings>(Path.Combine(profile.DirectoryPath, "account.dat"));
            Checks.Assert(!revoked && revocations == 1 && targets.All(a => Json.Encode(a) == Json.Encode(new Account())) &&
                disk.Active == null && disk.Pending == "unfinished" && Json.Encode(disk.Accounts) == retained &&
                profile.Data.Active == null && profile.Data.Pending == "unfinished" && Json.Encode(profile.Data.Accounts) == retained,
                "missing refresh token prevents full revocation while the other account and pending registration survive");
        }
    }
}
