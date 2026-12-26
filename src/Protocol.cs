using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static class Json
    {
        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 96 };
        }

        internal static string Encode(object value) { return Serializer().Serialize(value); }
        internal static T Decode<T>(string value) { return Serializer().Deserialize<T>(value); }
        internal static Obj Parse(string value)
        {
            Obj obj;
            try { obj = Decode<Obj>(value); }
            catch (Exception) { throw new InvalidDataException("JSON 응답을 읽지 못했습니다."); }
            if (obj == null) throw new InvalidDataException("빈 JSON 응답입니다.");
            return obj;
        }

        internal static object Value(this Obj obj, string field)
        {
            object value;
            return obj != null && obj.TryGetValue(field, out value) ? value : null;
        }

        internal static string Text(this Obj obj, string field)
        {
            return obj.Value(field) as string ?? "";
        }

        internal static string Require(this Obj obj, string field)
        {
            string value = obj.Text(field);
            if (String.IsNullOrEmpty(value)) throw new InvalidDataException("필수 값이 없습니다. " + field);
            return value;
        }

        internal static long Number(this Obj obj, string field, long fallback = 0)
        {
            long n;
            return Int64.TryParse(Convert.ToString(obj.Value(field), CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        internal static IEnumerable<Obj> Items(this Obj obj, string field)
        {
            IEnumerable values = obj.Value(field) as IEnumerable;
            return values == null ? Enumerable.Empty<Obj>() : values.OfType<Obj>();
        }
    }

    internal sealed class ServiceError : Exception
    {
        internal readonly int Status;
        internal readonly string Code;
        internal bool SummaryUnsupported { get; private set; }
        internal bool RejectedEffort { get; private set; }
        internal bool RejectedSpeed { get; private set; }
        internal bool ContextExceeded { get; private set; }
        internal bool IsLimit { get { return Status == 429 || Code == "subscription_sharing_usage_limit_exceeded"; } }
        internal bool InvalidRefresh {
            get {
                return Code == "invalid_grant" || Code == "invalid_refresh_token" || Code == "token_expired" ||
                    Code == "refresh_token_expired" || Code == "refresh_token_invalidated" || Code == "refresh_token_reused";
            }
        }

        internal ServiceError(int status, string code, string message)
            : base(message) { Status = status; Code = code; }

        private static bool InputTooLong(string code, string detail)
        {
            if (code == "context_length_exceeded" || code == "context_window_exceeded" ||
                code == "input_too_long" || code == "input_length_exceeded") return true;
            if (code != "" && code != "invalid_request_error" && code != "bad_request") return false;
            return detail.Contains("input exceeds the context window") ||
                detail.Contains("input exceeds the model's context window") ||
                detail.Contains("too many input tokens") ||
                (detail.Contains("maximum context length") &&
                    (detail.Contains("exceed") || detail.Contains("requested") || detail.Contains("resulted in")));
        }

        internal static ServiceError From(int status, Obj body, string requestId, bool authentication, string grant = null)
        {
            Obj error = body.Value("error") as Obj ?? body;
            string code = error.Text("code");
            if (code == "") code = body.Text("error");
            if (!Regex.IsMatch(code, @"^[a-zA-Z0-9_.-]{1,96}$")) code = "";
            string detailText = error.Text("message");
            if (detailText == "") detailText = body.Text("detail");
            if (detailText.Length > 768) detailText = detailText.Substring(0, 768);
            detailText = detailText.ToLowerInvariant();
            // A streamed failure (status zero) can give the same explanation but must never
            // cause a replay. A generic 413, an oversized image or a rate limit is not enough.
            bool rejectedInput = status == 400 || status == 413 || status == 422;
            bool context = !authentication && (rejectedInput || status == 0) && InputTooLong(code, detailText);
            string message;
            if (code == "subscription_sharing_usage_limit_exceeded" || status == 429)
                message = "사용 한도에 도달했습니다. ChatGPT 사용량 관리에서 앱 한도와 플랜을 확인하세요.";
            else if (context)
                message = "이번 입력이 모델의 대화 한도를 넘었습니다. 앞선 작업 결과를 확인하고, 요청 범위나 첨부를 줄여 이어가세요.";
            else if (code == "subscription_sharing_user_not_eligible")
                message = "선택한 계정 또는 워크스페이스가 외부 앱의 ChatGPT 플랜 사용 대상에 포함되지 않습니다.";
            else if (code == "subscription_sharing_user_unavailable" || code == "subscription_sharing_usage_unavailable" || status == 503)
                message = "현재 ChatGPT 계정 또는 사용량을 확인할 수 없습니다. 잠시 후 다시 시도하세요.";
            else if (code == "invalid_grant" && grant == "authorization_code") {
                string reason = (error.Text("message") + " " + error.Text("error_description") + " " + body.Text("error_description")).ToLowerInvariant();
                string hint = reason.Contains("pkce") || reason.Contains("code_verifier") ? "인증 코드 검증값을 확인하지 못했습니다." :
                    reason.Contains("redirect_uri") || reason.Contains("redirect uri") ? "로그인 반환 주소를 확인하지 못했습니다." :
                    reason.Contains("already used") || reason.Contains("already redeemed") ? "이미 사용한 코드입니다." :
                    reason.Contains("expired") ? "서버에서 코드 만료를 알렸습니다." : "";
                message = "브라우저 응답을 받았지만 OpenAI가 일회용 로그인 코드를 거절했습니다." +
                    (hint == "" ? "" : " " + hint) +
                    "\r\n\r\n같은 계정이면 해당 등록으로 다시 로그인하세요. 계정이나 워크스페이스를 바꾸려면 ‘새 계정 또는 워크스페이스 연결’을 선택하세요.";
            }
            else if (code == "3p_login_workspace_scope_denied")
                message = WorkspaceDenied;
            else if (code == "invalid_grant" && grant == "refresh_token")
                message = "저장한 로그인을 갱신하지 못했습니다. 같은 계정으로 다시 로그인하세요.";
            else if (code == "invalid_grant" || code == "invalid_refresh_token" || code == "token_expired" ||
                code.StartsWith("refresh_token_", StringComparison.Ordinal) || status == 401)
                message = "인증이 만료되었거나 승인되지 않았습니다. 선택한 계정으로 다시 로그인하세요.";
            else if (authentication)
                message = "로그인 처리에 실패했습니다. 브라우저에서 계정과 플랜 사용 동의를 확인하세요.";
            else if (status == 403)
                message = "접근이 거부되었습니다. 계정, 지역 및 워크스페이스의 앱 권한을 확인하세요.";
            else if (code == "unsupported_image_input" || (detailText.Contains("image") &&
                (detailText.Contains("model does not support") || detailText.Contains("model does not accept") ||
                 detailText.Contains("only supported by certain models") || detailText.Contains("text-only"))))
                message = "선택한 모델에서 이미지 입력을 사용할 수 없습니다. 이미지를 지원하는 모델을 선택하세요.";
            else if (code == "invalid_image" || code == "invalid_image_url" || code == "invalid_base64_image" ||
                detailText.Contains("data:image/"))
                message = "서버가 이미지 데이터를 읽지 못했습니다. 이미지를 다시 첨부해 주세요.";
            else {
                string detail = error.Text("message");
                if (detail == "") detail = body.Text("detail");
                if (detail.Length > 420) detail = detail.Substring(0, 420);
                if (detail.IndexOf("data:image/", StringComparison.OrdinalIgnoreCase) >= 0 || Regex.IsMatch(detail, "[A-Za-z0-9+/=]{96,}"))
                    detail = "";
                message = detail.Length == 0 ? "서비스 요청을 완료할 수 없습니다." : detail;
            }
            var info = new List<string>();
            if (status != 0) info.Add("HTTP " + status);
            if (code != "") info.Add(code);
            if (Regex.IsMatch(requestId ?? "", @"\A[a-zA-Z0-9_.-]{1,96}\z")) info.Add(requestId);
            if (info.Count != 0) message += " (" + String.Join(", ", info) + ")";
            // Only an explicit rejection of the optional summary setting before streaming is
            // eligible for a request without it. Never replay a partially started response.
            bool summary = error.Text("param") == "reasoning.summary" || detailText.Contains("reasoning.summary") ||
                detailText.Contains("reasoning summaries") || detailText.Contains("reasoning summary");
            bool setting = !summary && !authentication && !context && (status == 400 || status == 422) &&
                (code == "" || code == "bad_request" || code == "invalid_request_error" || code == "unsupported_parameter" ||
                 code == "unsupported_value" || code == "invalid_value" || code == "invalid_parameter" ||
                 code == "unsupported_reasoning_effort" || code == "unsupported_service_tier") &&
                (code.StartsWith("unsupported_", StringComparison.Ordinal) || detailText.Contains("not support") ||
                 detailText.Contains("unsupported") || detailText.Contains("not a supported") || detailText.Contains("not available") ||
                 detailText.Contains("not allowed") || detailText.Contains("invalid value") || detailText.Contains("supported values"));
            string param = error.Text("param");
            return new ServiceError(status, code, message) {
                RejectedEffort = setting && (param == "reasoning.effort" || param == "" && (code == "unsupported_reasoning_effort" ||
                    detailText.Contains("reasoning.effort") || detailText.Contains("reasoning effort") || Regex.IsMatch(detailText, @"\bultra\b"))),
                RejectedSpeed = setting && (param == "service_tier" || param == "" && (code == "unsupported_service_tier" ||
                    detailText.Contains("service_tier") || detailText.Contains("service tier") || detailText.Contains("ultrafast"))),
                ContextExceeded = rejectedInput && context,
                SummaryUnsupported = !context && !authentication && (status == 400 || status == 403) && summary &&
                    (error.Text("param") == "reasoning.summary" || detailText.Contains("not support") || detailText.Contains("unsupported") ||
                    detailText.Contains("not allowed") || detailText.Contains("must be verified") || detailText.Contains("not available"))
            };
        }

        internal const string WorkspaceDenied = "OpenAI가 이 워크스페이스에서 앱 연결을 허용하지 않았습니다. " +
            "계정이나 워크스페이스를 바꾸려면 ‘새 계정 또는 워크스페이스 연결’을 선택하세요. " +
            "새 연결에서도 거절되면 해당 워크스페이스의 앱 사용 권한을 확인하세요.";
    }

    internal sealed class Model
    {
        internal string Id, Label, Description, DefaultEffort;
        internal int ContextTokens;
        internal List<string> Efforts;
        internal List<string> Speeds;
        internal bool Summaries;
        internal bool SupportsImageInput;
        private static int AdvertisedContext(Obj entry)
        {
            // Unknown stays zero. Output limits, display names and percentages do not
            // establish a context length. Prefer the lower bound when both are supplied.
            int bound = 0;
            foreach (string key in new[] { "context_window", "context_window_tokens", "context_length",
                "max_context_length", "max_context_window", "max_input_tokens" }) {
                object raw = entry.Value(key);
                if (!(raw is int || raw is long || raw is string)) continue;
                int n;
                if (Int32.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out n)
                    && n > 0 && (bound == 0 || n < bound)) bound = n;
            }
            return bound;
        }
        internal static string SpeedName(string tier)
        {
            if (tier == "priority" || tier == "fast") return "Fast";
            if (tier == "ultrafast") return "Ultrafast";
            return "기본";
        }
        internal static Model From(Obj entry)
        {
            string id = entry.Require("slug");
            var advertised = entry.Items("service_tiers").Select(t => t.Text("id")).ToList();
            if (entry.Value("service_tiers") == null) {
                var extra = entry.Value("additional_speed_tiers") as IEnumerable;
                if (extra != null) advertised.AddRange(extra.OfType<string>());
            }
            var speeds = new List<string>();
            if (advertised.Contains("priority") || advertised.Contains("fast")) speeds.Add("priority");
            if (advertised.Contains("ultrafast")) speeds.Add("ultrafast");
            var modalities = entry.Value("input_modalities") as IList;
            return new Model {
                ContextTokens = AdvertisedContext(entry),
                SupportsImageInput = modalities == null || modalities.OfType<string>().Any(
                    m => String.Equals(m, "image", StringComparison.OrdinalIgnoreCase)),
                Speeds = speeds, Summaries = !Object.Equals(entry.Value("supports_reasoning_summary_parameter"), false)
                    && !Object.Equals(entry.Value("supports_reasoning_summaries"), false),
                Id = id, Label = entry.Text("display_name") == "" ? id : entry.Text("display_name"),
                Description = entry.Text("description"), DefaultEffort = entry.Text("default_reasoning_level"),
                Efforts = entry.Items("supported_reasoning_levels").Select(level => level.Text("effort"))
                    .Where(value => value.Length > 0).Distinct().ToList()
            };
        }
        public override string ToString() { return Label; }
    }

    internal sealed class Service : IDisposable
    {
        internal const int MaxParallelChats = 3;
        internal const string Issuer = "https://auth.openai.com";
        internal const string Resource = "https://api.openai.com/v1";
        internal const string Usage = "https://chatgpt.com/settings/usage";
        private readonly HttpClient client;
        internal event Action<string, int> ResponseStatus;

        internal static HttpClientHandler CreateTransport()
        {
            // Each live response holds a connection until its event stream closes.
            // The desktop Framework default can otherwise queue the third conversation.
            return new HttpClientHandler {
                MaxConnectionsPerServer = MaxParallelChats,
                AllowAutoRedirect = false, UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
        }

        internal Service(HttpMessageHandler handler = null)
        {
            client = new HttpClient(handler ?? CreateTransport());
            client.Timeout = TimeSpan.FromMinutes(2);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MaruLocal/1.4.3");
        }

        internal async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken cancel, string grant = null)
        {
            HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            var report = ResponseStatus;
            if (report != null) report(grant == "authorization_code" ? "exchange" : grant == "refresh_token" ? "refresh" :
                request.RequestUri.AbsolutePath == "/v1/models" ? "models" : request.RequestUri.AbsolutePath == "/.well-known/jwks.json" ? "keys" : "other",
                (int)response.StatusCode);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            using (cancel.Register(response.Dispose)) {
                Obj error = null;
                string body;
                // Failed image requests can echo a whole data URL. Bound error reads even on x86.
                using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8)) {
                    var chars = new char[8192];
                    int n = await reader.ReadBlockAsync(chars, 0, chars.Length);
                    body = new string(chars, 0, n);
                }
                try { error = Json.Parse(body); } catch (InvalidDataException) { }
                IEnumerable<string> ids;
                string id = response.Headers.TryGetValues("x-request-id", out ids) ? ids.FirstOrDefault() : "";
                throw ServiceError.From((int)response.StatusCode, error, id, request.RequestUri.Host == "auth.openai.com", grant);
            }
        }

        internal async Task<Obj> Get(string url, string access, CancellationToken cancel)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url)) {
                if (!String.IsNullOrEmpty(access)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using (var response = await Send(request, cancel))
                using (cancel.Register(response.Dispose))
                    return Json.Parse(await response.Content.ReadAsStringAsync());
            }
        }

        internal async Task<Obj> Form(string path, Dictionary<string, string> values, CancellationToken cancel)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, Issuer + path)) {
                request.Content = new FormUrlEncodedContent(values);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                string grant;
                values.TryGetValue("grant_type", out grant);
                using (var response = await Send(request, cancel, grant))
                using (cancel.Register(response.Dispose)) {
                    string result = await response.Content.ReadAsStringAsync();
                    return String.IsNullOrWhiteSpace(result) ? new Obj() : Json.Parse(result);
                }
            }
        }

        internal async Task<List<Model>> Models(string access, CancellationToken cancel)
        {
            Obj result = await Get(Resource + "/models", access, cancel);
            var models = result.Items("models").Where(m => m.Text("visibility") == "list" && m.Text("slug") != "")
                .Select(Model.From).ToList();
            if (models.Count == 0) throw new InvalidDataException("이 계정에서 선택할 수 있는 모델이 없습니다. 플랜 사용 동의와 워크스페이스를 확인하세요.");
            return models;
        }

        internal async Task<string> CheckNetwork(CancellationToken cancel)
        {
            Obj discovery = await Get(Issuer + "/.well-known/openid-configuration", null, cancel);
            if (discovery.Text("issuer") != Issuer || discovery.Text("jwks_uri") != Issuer + "/.well-known/jwks.json"
                || discovery.Text("token_endpoint") != Issuer + "/api/accounts/oauth/token"
                || discovery.Text("revocation_endpoint") != Issuer + "/api/accounts/oauth/revoke")
                throw new InvalidDataException("OpenAI 인증 주소가 변경되었습니다.");
            Obj keys = await Get(discovery.Require("jwks_uri"), null, cancel);
            if (!keys.Items("keys").Any(k => k.Text("kty") == "RSA")) throw new InvalidDataException("로그인 서명 검증 키가 없습니다.");
            using (var request = new HttpRequestMessage(HttpMethod.Get, Resource + "/models"))
            using (var response = await client.SendAsync(request, cancel)) {
                if (response.StatusCode != HttpStatusCode.Unauthorized && !response.IsSuccessStatusCode)
                    throw new InvalidDataException("모델 서버 연결 결과 HTTP " + (int)response.StatusCode);
            }
            return "OpenAI 인증 서버, 서명 검증 키, 모델 서버에 연결했습니다. 계정 권한은 로그인 후 확인합니다.";
        }

        public void Dispose() { client.Dispose(); }
    }
}
