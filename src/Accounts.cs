using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal sealed class Account
    {
        public string ClientId { get; set; }
        public string Subject { get; set; }
        public string Email { get; set; }
        public string Access { get; set; }
        public string Refresh { get; set; }
        public string IdToken { get; set; }
        public string Scopes { get; set; }
        public long Expires { get; set; }
        public Obj PendingRefresh { get; set; }
        public long ReceivedAt { get; set; }
        public string Model { get; set; }
        public Dictionary<string, string> Efforts { get; set; }
        public string Folder { get; set; }
        internal bool Enabled {
            get { return !String.IsNullOrEmpty(Access) && (Scopes ?? "").Split(' ').Contains("chatgpt.tokens.use.direct"); }
        }

        public override string ToString()
        {
            if (String.IsNullOrEmpty(ClientId)) return "로그아웃됨";
            if (String.IsNullOrEmpty(Subject) && String.IsNullOrEmpty(Access))
                return "로그인 미완료  (" + ClientId.Substring(Math.Max(0, ClientId.Length - 7)) + ")";
            string label = String.IsNullOrEmpty(Email) ? "등록 계정" : Email;
            string state = Enabled ? "" : String.IsNullOrEmpty(Access) ? " · 로그인 필요" : " · 동의 필요";
            return label + "  (" + ClientId.Substring(Math.Max(0, ClientId.Length - 7)) + ")" + state;
        }

        internal void Clear()
        {
            Access = Refresh = IdToken = Scopes = null;
            PendingRefresh = null;
            ReceivedAt = 0;
            Expires = 0;
        }

        // Explicit logout also scrubs references held by the window or an old account menu.
        internal void Forget()
        {
            Clear();
            ClientId = Subject = Email = Model = Folder = null;
            Efforts = null;
        }
    }

    internal sealed class Settings
    {
        public string Host { get; set; }
        public List<Account> Accounts { get; set; }
        public string Active { get; set; }
        public string Pending { get; set; }
        public bool Welcomed { get; set; }
        public List<string> ProjectFolders { get; set; }

        // Only group identities from verified ID tokens. An incomplete registration has no
        // reliable owner. Never group it with a different entry on an empty email or subject.
        internal Account[] LogoutTargets(Account selected)
        {
            if (selected == null || !Accounts.Contains(selected)) return new Account[0];
            return Accounts.Where(a => a == selected || (
                !String.IsNullOrWhiteSpace(a.Subject) && !String.IsNullOrWhiteSpace(selected.Subject) &&
                (String.IsNullOrWhiteSpace(selected.Email)
                    ? String.IsNullOrWhiteSpace(a.Email) && a.Subject == selected.Subject
                    : String.Equals(a.Email, selected.Email, StringComparison.OrdinalIgnoreCase)))).ToArray();
        }

        internal Account SelectedAccount()
        {
            Account active = Accounts.FirstOrDefault(a => a.ClientId == Active);
            if (active != null && (active.Enabled || !String.IsNullOrEmpty(active.Subject))) return active;
            Account pending = Accounts.FirstOrDefault(a => a.ClientId == Pending);
            if (pending != null) return pending;
            if (active != null) return active;
            // Older builds saved the registration before exchange, but left Active unset on failure.
            if (Accounts.Count != 1) return null;
            Account only = Accounts[0];
            return String.IsNullOrEmpty(only.Subject) && String.IsNullOrEmpty(only.Access) ? only : null;
        }
    }

    // A single writer owns the profile while the app runs, including during rotating refreshes.
    internal sealed partial class Profile : IDisposable
    {
        private readonly FileStream lease;
        private readonly string path;
        internal readonly string DirectoryPath;
        internal readonly Settings Data;

        internal Profile(string folder)
        {
            DirectoryPath = folder;
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(true, false);
            rights.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(folder, rights);
            path = Path.Combine(folder, "account.dat");
            try { lease = File.Open(Path.Combine(folder, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new IOException("Maru가 이미 실행 중이거나 계정 폴더를 열 수 없습니다."); }
            try {
                var index = File.Exists(HistoryPath) ? ReadProtected<HistoryIndex>(HistoryPath) : null;
                Histories = index == null ? new List<HistoryLink>() : index.Links;
                if (File.Exists(path)) {
                    Data = ReadProtected<Settings>(path);
                    // If the last process stopped after archiving but before removing credentials,
                    // the signed-out state takes precedence over any stale saved login.
                    var stale = Data.Accounts.Where(a => HistoryFor(a.ClientId) != null).ToArray();
                    if (stale.Length != 0) ForgetAccounts(stale);
                } else {
                    Data = new Settings { Host = index == null ? "urn:uuid:" + Guid.NewGuid() : index.Host,
                        Accounts = new List<Account>() };
                    if (index == null) Save();
                }
            } catch { lease.Dispose(); throw; }
        }

        internal void Save()
        {
            if (Guest == null) WriteProtected(path, Data);
        }

        internal void ForgetAccounts(Account[] accounts)
        {
            foreach (Account account in accounts) {
                if (!String.IsNullOrWhiteSpace(account.Subject) && HistoryFor(account.ClientId) == null)
                    Histories.Insert(0, HistoryLink.From(account, Data.Host));
                if (Data.Active == account.ClientId) Data.Active = null;
                if (Data.Pending == account.ClientId) Data.Pending = null;
                Data.Accounts.Remove(account);
                account.Forget();
            }
            Data.ProjectFolders = null;
            try { SaveHistoryIndex(); }
            finally {
                // Never let a failed history write prevent clearing credentials.
                if (Data.Accounts.Count != 0) Save();
                else {
                    Data.Active = Data.Pending = null;
                    Data.Welcomed = false;
                    for (int i = 0; ; i++) {
                        try { File.Delete(path); break; }
                        catch (IOException) { if (i == 2) throw; Thread.Sleep(50 * (i + 1)); }
                    }
                }
            }
        }

        internal static T ReadProtected<T>(string path)
        {
            byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return Json.Decode<T>(Encoding.UTF8.GetString(bytes));
        }

        internal static void WriteProtected(string path, object data)
        {
            byte[] bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.Encode(data)), null, DataProtectionScope.CurrentUser);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (int attempt = 0; ; attempt++) {
                    try {
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        break;
                    } catch (IOException e) {
                        int code = e.HResult & 0xffff;
                        // ReplaceFile can report ERROR_UNABLE_TO_REMOVE_REPLACED with both original
                        // names intact. Allow the same short retry used for sharing violations.
                        bool transient = code == 32 || code == 33 ||
                            (code == 1175 && File.Exists(temp) && File.Exists(path));
                        if (attempt >= 2 || !transient) throw;
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public void Dispose() { lease.Dispose(); }
    }

    internal sealed class Login
    {
        private const string TokenPath = "/api/accounts/oauth/token";
        private const string RevokePath = "/api/accounts/oauth/revoke";
        private const string Dynamic = "dynamic_agent_client";
        private readonly Profile profile;
        private readonly Service service;
        private readonly SemaphoreSlim session = new SemaphoreSlim(1, 1);
        private Obj signingKeys;
        private long keysUntil;

        private async Task<T> Exclusive<T>(Func<Task<T>> work, CancellationToken cancel)
        {
            await session.WaitAsync(cancel);
            try { return await work(); }
            finally { session.Release(); }
        }

        internal Login(Service service, Profile profile) { this.service = service; this.profile = profile; }
        private static long Now { get { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); } }
        internal static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        internal static byte[] Decode64(string s)
        {
            try { return Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - s.Length % 4) % 4)); }
            catch (FormatException) { throw new InvalidDataException("로그인 서명 데이터를 읽을 수 없습니다. 다시 로그인하세요."); }
        }
        private static string RandomValue()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private sealed class Grant
        {
            internal Account Account;
            internal string Nonce;
            internal Dictionary<string, string> Form;
        }

        internal Task<Account> SignIn(Account existing, Action<string> browse, CancellationToken cancel, Action received = null, bool guest = false)
        {
            return Exclusive(() => SignInCore(existing, browse, cancel, received, guest), cancel);
        }

        private async Task<Account> SignInCore(Account existing, Action<string> browse, CancellationToken cancel, Action received, bool guest)
        {
            cancel.ThrowIfCancellationRequested();
            if (profile.Guest != null)
                throw new InvalidOperationException("공용 PC 로그인을 먼저 종료하세요.");
            Grant grant = await Authorize(existing, browse, cancel, guest);
            if (received != null) received();
            cancel.ThrowIfCancellationRequested();
            // One browser authorization per click. On rejection the user can retry the same
            // registration with fresh PKCE or explicitly register a different account/workspace.
            Obj tokens = await service.Form(TokenPath, grant.Form, cancel);
            Account account = grant.Account;
            Obj identity = await Verify(tokens.Require("id_token"), account.ClientId, grant.Nonce, cancel);
            var history = profile.HistoryFor(account.ClientId);
            if (history != null && !history.Matches(profile.Data.Host, identity.Require("sub")))
                throw new InvalidDataException("이 대화를 저장한 계정과 다릅니다. 원래 계정과 워크스페이스로 로그인하세요.");
            SaveTokens(account, tokens, identity, true, guest || history != null);
            if (guest) profile.BeginGuest(account);
            else if (history != null) profile.UnlockHistory(history, account);
            return account;
        }

        private async Task<Grant> Authorize(Account existing, Action<string> browse, CancellationToken cancel, bool guest)
        {
            string state = RandomValue(), nonce = RandomValue(), verifier = RandomValue(), challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            string code, redirect, clientId;
            using (var callback = new Loopback()) {
                redirect = callback.Address;
                var parameters = new Dictionary<string, string> {
                    { "client_id", existing == null ? Dynamic : existing.ClientId },
                    { "ext_agent_host_id", profile.Data.Host }, { "response_type", "code" },
                    { "redirect_uri", redirect }, { "resource", Service.Resource },
                    { "scope", "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct" },
                    { "state", state }, { "nonce", nonce }, { "code_challenge_method", "S256" }, { "code_challenge", challenge }
                };
                if (existing == null) parameters.Add("agent_name_hint", "Maru Local");
                else if (!String.IsNullOrEmpty(existing.Access) && !existing.Enabled) parameters.Add("prompt", "consent");
                string query = String.Join("&", parameters.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));
                browse(Service.Issuer + "/api/accounts/authorize?" + query);
                var result = await callback.Wait(state, cancel);
                code = result["code"];
                clientId = result["client_id"] ?? (existing == null ? null : existing.ClientId);
            }
            if (String.IsNullOrWhiteSpace(clientId) || clientId == Dynamic || clientId.Length > 256 ||
                clientId.Any(c => !(Char.IsLetterOrDigit(c) || c == '_' || c == '-')) ||
                (existing != null && existing.ClientId != clientId))
                throw new InvalidDataException("로그인 응답의 앱 등록 ID가 올바르지 않습니다.");

            var account = profile.Data.Accounts.SingleOrDefault(a => a.ClientId == clientId) ?? new Account { ClientId = clientId };
            // A browser callback is not proof of identity. Do not attach a locked history
            // to the pending-account menu, even if the returned client ID is already known.
            if (guest && profile.Data.Accounts.Contains(account))
                throw new InvalidOperationException("이 연결은 PC에 이미 저장되어 있습니다. 기존 연결에서 로그아웃한 뒤 공용 PC 로그인을 사용하세요.");
            if (!guest && profile.HistoryFor(clientId) == null) {
                if (!profile.Data.Accounts.Contains(account)) profile.Data.Accounts.Add(account);
                if (String.IsNullOrEmpty(account.Subject)) profile.Data.Pending = clientId;
                profile.Save();
            }
            return new Grant { Account = account, Nonce = nonce, Form = new Dictionary<string, string> {
                { "grant_type", "authorization_code" }, { "client_id", clientId }, { "code", code },
                { "code_verifier", verifier }, { "redirect_uri", redirect }, { "resource", Service.Resource }
            } };
        }

        internal async Task<Obj> Verify(string token, string clientId, string nonce, CancellationToken cancel)
        {
            var bad = new InvalidDataException("로그인 서명 또는 계정 정보 검증에 실패했습니다. PC 날짜와 시간을 확인하세요.");
            string[] parts = token.Split('.');
            if (parts.Length != 3) throw bad;
            Obj header = Json.Parse(Encoding.UTF8.GetString(Decode64(parts[0])));
            if (header.Text("alg") != "RS256" || header.Text("kid") == "") throw bad;
            if (Now >= keysUntil || !signingKeys.Items("keys").Any(k => k.Text("kid") == header.Text("kid"))) {
                signingKeys = await service.Get(Service.Issuer + "/.well-known/jwks.json", null, cancel);
                keysUntil = Now + 300;
            }
            Obj key = signingKeys.Items("keys").FirstOrDefault(k => k.Text("kid") == header.Text("kid") && k.Text("kty") == "RSA"
                && (k.Text("alg") == "" || k.Text("alg") == "RS256") && (k.Text("use") == "" || k.Text("use") == "sig"));
            if (key == null) throw bad;
            var csp = new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey };
            using (var rsa = new RSACryptoServiceProvider(csp)) {
                rsa.ImportParameters(new RSAParameters { Modulus = Decode64(key.Require("n")), Exponent = Decode64(key.Require("e")) });
                if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
                    CryptoConfig.MapNameToOID("SHA256"), Decode64(parts[2]))) throw bad;
            }
            Obj id = Json.Parse(Encoding.UTF8.GetString(Decode64(parts[1])));
            var audiences = id.Value("aud") as System.Collections.IEnumerable;
            string[] names = id.Value("aud") is string ? new[] { id.Text("aud") } :
                audiences == null ? new string[0] : audiences.OfType<string>().ToArray();
            if (id.Text("iss") != Service.Issuer || !names.Contains(clientId) ||
                ((names.Length > 1 || id.Text("azp") != "") && id.Text("azp") != clientId) ||
                id.Number("exp") <= Now || id.Number("nbf") > Now + 60 || id.Number("iat") > Now + 60 ||
                (nonce != null && id.Text("nonce") != nonce) || id.Text("sub") == "") throw bad;
            return id;
        }

        private void SaveTokens(Account account, Obj response, Obj identity, bool initial, bool detached = false)
        {
            if (identity != null && !String.IsNullOrEmpty(account.Subject) && account.Subject != identity.Text("sub"))
                throw new InvalidDataException("선택한 계정과 로그인한 계정이 다릅니다.");
            string access = response.Require("access_token");
            long lifetime = response.Number("expires_in");
            if (lifetime <= 0 || !String.Equals(response.Require("token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("인증 응답의 종류 또는 유효 시간이 잘못되었습니다.");
            string refresh = response.Text("refresh_token");
            if (identity != null) {
                account.Subject = identity.Require("sub");
                if (initial || identity.Text("email") != "") account.Email = identity.Text("email");
                account.IdToken = response.Text("id_token");
            }
            account.Access = access;
            if (initial || refresh != "") account.Refresh = refresh;
            if (initial || response.Value("scope") is string) account.Scopes = response.Text("scope");
            account.Expires = (initial || account.ReceivedAt == 0 ? Now : account.ReceivedAt) + lifetime;
            account.PendingRefresh = null;
            account.ReceivedAt = 0;
            if (initial) {
                if (detached) return;
                profile.Data.Active = account.ClientId;
                if (profile.Data.Pending == account.ClientId) profile.Data.Pending = null;
            }
            profile.Save();
        }

        private async Task FinishRefresh(Account account)
        {
            // A rotating refresh token may already be consumed. Keep the replacement encrypted
            // across outages, but never send it to inference until its identity is verified.
            Obj tokens = account.PendingRefresh;
            if (tokens == null) return;
            using (var verification = new CancellationTokenSource(TimeSpan.FromSeconds(35))) {
                try {
                    Obj identity = await Verify(tokens.Require("id_token"), account.ClientId, null, verification.Token);
                    SaveTokens(account, tokens, identity, false);
                } catch (InvalidDataException) {
                    account.Clear();
                    profile.Save();
                    throw;
                }
            }
        }

        internal Task<string> Access(Account account, CancellationToken cancel)
        {
            return Exclusive(() => AccessCore(account, null, cancel), cancel);
        }

        private async Task<string> AccessCore(Account account, string rejected, CancellationToken cancel)
        {
            if (account != null && account.PendingRefresh != null) await FinishRefresh(account);
            if (account == null || !account.Enabled) throw new InvalidOperationException("ChatGPT 로그인과 플랜 사용 동의가 필요합니다.");
            if (account.Access != rejected && account.Expires > Now + 90) return account.Access;
            if (String.IsNullOrEmpty(account.Refresh)) throw new InvalidOperationException("다시 로그인하세요.");
            cancel.ThrowIfCancellationRequested();
            // Once rotation begins, finish saving the replacement even if a chat is stopped.
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35))) {
                Obj tokens;
                try {
                    tokens = await service.Form(TokenPath, new Dictionary<string, string> {
                        { "grant_type", "refresh_token" }, { "client_id", account.ClientId },
                        { "refresh_token", account.Refresh }, { "resource", Service.Resource }
                    }, deadline.Token);
                } catch (ServiceError e) {
                    if (e.InvalidRefresh) { account.Clear(); profile.Save(); }
                    throw;
                }
                if (tokens.Text("id_token") == "") SaveTokens(account, tokens, null, false);
                else {
                    account.ReceivedAt = Now;
                    account.PendingRefresh = tokens;
                    profile.Save();
                    await FinishRefresh(account);
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (!account.Enabled) throw new InvalidOperationException("ChatGPT 플랜 사용 권한을 다시 확인하세요.");
            return account.Access;
        }

        internal async Task<List<Model>> Models(Account account, CancellationToken cancel)
        {
            string token = await Access(account, cancel);
            try { return await service.Models(token, cancel); }
            catch (ServiceError e) {
                if (e.Status != 401 || String.IsNullOrEmpty(account.Refresh)) throw;
            }
            // Only retry the idempotent model list. A failed inference must never replay local actions.
            string renewed = await Exclusive(() => AccessCore(account, token, cancel), cancel);
            return await service.Models(renewed, cancel);
        }

        internal Task<bool> SignOut(Account account, CancellationToken cancel)
        {
            return SignOutGroup(new[] { account }, cancel);
        }

        internal Task<bool> SignOutGroup(Account[] accounts, CancellationToken cancel)
        {
            // Finish any in-flight rotation. Cancellation only applies to remote revocation.
            return Exclusive(() => SignOutCore(accounts, cancel), CancellationToken.None);
        }

        private async Task<bool> SignOutCore(Account[] accounts, CancellationToken cancel)
        {
            bool guest = profile.Guest != null;
            if (accounts.Length == 0 || accounts.Any(a => a == null || String.IsNullOrEmpty(a.ClientId) ||
                (guest ? a != profile.Guest : !profile.Data.Accounts.Contains(a))))
                throw new InvalidOperationException("로그아웃할 계정을 찾을 수 없습니다.");
            var tokens = accounts.Select(a => {
                string refresh = a.PendingRefresh.Text("refresh_token");
                return new { a.ClientId, Refresh = String.IsNullOrEmpty(refresh) ? a.Refresh : refresh };
            }).ToArray();
            // Save once before any network I/O, including when the same account was registered twice.
            bool saved = true, purged;
            try {
                if (guest) profile.EndGuest();
                else profile.ForgetAccounts(accounts);
            }
            catch (Exception) { saved = false; }
            purged = await Task.Run(() => LogoutStorage.PurgeAccountTemps(profile.DirectoryPath));
            bool revoked = true;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                foreach (var token in tokens)
                    revoked &= await RevokeRefresh(token.ClientId, token.Refresh, deadline.Token);
            }
            if (!saved || !purged) {
                var issues = new List<string>();
                if (!saved) issues.Add("로그인 정보 삭제 또는 대화 연결 정보 저장을 완료하지 못했습니다. 파일 잠금을 확인하고 마루를 다시 열어 확인하세요.");
                if (!purged) issues.Add("이 PC에 로그인 정보의 임시 저장본이 남아 있을 수 있습니다.");
                if (!revoked) issues.Add("서버의 로그인 해제 여부도 ChatGPT 설정에서 확인하세요.");
                throw new IOException(String.Join("\r\n", issues));
            }
            return revoked;
        }

        private async Task<bool> RevokeRefresh(string clientId, string refresh, CancellationToken cancel)
        {
            if (String.IsNullOrEmpty(refresh) || cancel.IsCancellationRequested) return false;
            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    if (attempt != 0) await Task.Delay(800, cancel);
                    Obj result = await service.Form(RevokePath, new Dictionary<string, string> {
                        { "client_id", clientId }, { "token", refresh }, { "token_type_hint", "refresh_token" }
                    }, cancel);
                    return result.Value("error") == null;
                } catch (ServiceError e) { if (e.Status < 500) break; }
                catch (System.Net.Http.HttpRequestException) { }
                catch (Exception) { break; }
            }
            return false;
        }
    }
}
