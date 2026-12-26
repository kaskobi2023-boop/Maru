using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace Maru
{
    internal static partial class LearnTools
    {
        // One short-lived MCP session per approved lookup. No shared session IDs or cookies.
        private sealed class Session
        {
            private const int MaxBytes = 512 * 1024;
            private const string SessionHeader = "Mcp-Session-Id";
            private readonly HttpClient client;
            private readonly CancellationToken token;
            private readonly Action before;
            private string sessionId;
            internal string Version;

            internal Session(HttpClient client, CancellationToken token, Action before)
            {
                this.client = client;
                this.token = token;
                this.before = before;
            }

            internal async Task<Obj> Post(int id, string method, object parameters)
            {
                var rpc = new Obj { { "jsonrpc", "2.0" }, { "method", method }, { "params", parameters } };
                if (id != 0) rpc.Add("id", id);
                using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)) {
                    request.Headers.Accept.ParseAdd("application/json, text/event-stream");
                    request.Headers.UserAgent.ParseAdd("Maru/1.4.3");
                    if (Version != null) request.Headers.Add("MCP-Protocol-Version", Version);
                    if (sessionId != null) request.Headers.Add(SessionHeader, sessionId);
                    request.Content = new StringContent(Json.Encode(rpc), Encoding.UTF8, "application/json");
                    token.ThrowIfCancellationRequested();
                    if (before != null) before();
                    token.ThrowIfCancellationRequested();
                    using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)) {
                        if (id == 0 && response.StatusCode == HttpStatusCode.Accepted) return null;
                        if (id == 0 || response.StatusCode != HttpStatusCode.OK)
                            throw new IOException("Microsoft Learn 요청 실패 (HTTP " + (int)response.StatusCode + ").");
                        IEnumerable<string> ids;
                        if (id == 1 && response.Headers.TryGetValues(SessionHeader, out ids)) {
                            sessionId = ids.FirstOrDefault();
                            if (ids.Count() != 1 || String.IsNullOrEmpty(sessionId) || sessionId.Length > 1024 ||
                                sessionId.Any(c => c < 33 || c > 126))
                                throw new InvalidDataException("Microsoft Learn 세션을 확인하지 못했습니다.");
                        }
                        if (response.Content == null || response.Content.Headers.ContentType == null ||
                            response.Content.Headers.ContentLength > MaxBytes)
                            throw new InvalidDataException("Microsoft Learn 응답의 크기나 형식을 확인하세요. 최대 512 KiB입니다.");
                        string type = response.Content.Headers.ContentType.MediaType.ToLowerInvariant();
                        if (type != "application/json" && type != "text/event-stream")
                            throw new InvalidDataException("지원하지 않는 Microsoft Learn 응답 형식입니다.");
                        using (token.Register(response.Dispose))
                        using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            return await Read(stream, id, type == "text/event-stream").ConfigureAwait(false);
                    }
                }
            }

            private static Obj Result(string payload, int id, bool events)
            {
                if (events) {
                    var data = new StringBuilder();
                    using (var lines = new StringReader(payload)) {
                        string line;
                        while ((line = lines.ReadLine()) != null)
                            if (line.StartsWith("data:", StringComparison.Ordinal))
                                data.AppendLine(line.Substring(5));
                    }
                    payload = data.ToString();
                    if (String.IsNullOrWhiteSpace(payload)) return null;
                }
                Obj reply = Json.Parse(payload);
                if (events && !reply.ContainsKey("id") && reply.Text("method").StartsWith("notifications/", StringComparison.Ordinal))
                    return null;
                if (reply.Text("jsonrpc") != "2.0" || !Object.Equals(reply.Value("id"), id) || reply.ContainsKey("method") ||
                    reply.ContainsKey("error") || !(reply.Value("result") is Obj))
                    throw new InvalidDataException("Microsoft Learn 응답을 요청과 대조하지 못했거나 서버가 오류를 반환했습니다.");
                return (Obj)reply["result"];
            }

            private async Task<Obj> Read(Stream stream, int id, bool events)
            {
                var utf8 = new UTF8Encoding(false, true);
                var chunk = new byte[8192];
                int total = 0, lineFeeds = 0;
                // Stop at the requested SSE response even if the stream stays open.
                // Count all bytes, including comments, progress events and unknown-length bodies.
                using (var frame = new MemoryStream()) {
                    for (;;) {
                        token.ThrowIfCancellationRequested();
                        int count = await stream.ReadAsync(chunk, 0, chunk.Length, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        total += count;
                        if (total > MaxBytes) throw new InvalidDataException("Microsoft Learn 응답이 512 KiB를 넘었습니다.");
                        if (count == 0) break;
                        int start = 0;
                        if (events) {
                            for (int i = 0; i < count; i++) {
                                if (chunk[i] == '\r') continue;
                                if (chunk[i] != '\n') { lineFeeds = 0; continue; }
                                if (++lineFeeds < 2) continue;
                                frame.Write(chunk, start, i + 1 - start);
                                Obj result = Result(utf8.GetString(frame.GetBuffer(), 0, (int)frame.Length).TrimStart('\uFEFF'), id, true);
                                if (result != null) return result;
                                frame.SetLength(0);
                                start = i + 1;
                                lineFeeds = 0;
                            }
                        }
                        frame.Write(chunk, start, count - start);
                    }
                    Obj last = Result(utf8.GetString(frame.GetBuffer(), 0, (int)frame.Length).TrimStart('\uFEFF'), id, events);
                    if (last == null) throw new EndOfStreamException("Microsoft Learn 응답이 중간에 끊겼습니다.");
                    return last;
                }
            }
        }
    }
}
