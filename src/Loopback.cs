using System;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace Maru
{
    // A TCP listener on loopback needs no administrator URL reservation on Windows 7.
    internal sealed class Loopback : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        internal readonly string Address;
        internal Loopback()
        {
            listener.ExclusiveAddressUse = true;
            listener.Start(4);
            Address = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/auth/callback";
        }

        internal async Task<NameValueCollection> Wait(string state, CancellationToken cancel)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                timeout.CancelAfter(TimeSpan.FromMinutes(8));
                using (timeout.Token.Register(listener.Stop)) {
                    try {
                        while (true) {
                            timeout.Token.ThrowIfCancellationRequested();
                            using (TcpClient peer = await listener.AcceptTcpClientAsync())
                            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
                            using (limit.Token.Register(peer.Close)) {
                                limit.CancelAfter(TimeSpan.FromSeconds(4));
                                NameValueCollection query = null;
                                try {
                                    NetworkStream stream = peer.GetStream();
                                    query = await Read(stream, state, limit.Token);
                                    await Reply(stream, query != null, query != null && (query["error"] != null || query["error_code"] != null));
                                } catch (IOException) { }
                                catch (SocketException) { }
                                catch (ObjectDisposedException) { }
                                catch (OperationCanceledException) { }
                                if (query == null) continue;
                                if (query["error"] == "3p_login_workspace_scope_denied" || query["error_code"] == "3p_login_workspace_scope_denied")
                                    throw new InvalidOperationException(ServiceError.WorkspaceDenied);
                                if (query["error"] != null || query["error_code"] != null || String.IsNullOrWhiteSpace(query["code"]))
                                    throw new InvalidOperationException("브라우저에서 로그인을 완료하지 않았습니다.");
                                return query;
                            }
                        }
                    } catch (Exception) {
                        cancel.ThrowIfCancellationRequested();
                        if (timeout.IsCancellationRequested) throw new TimeoutException("로그인 시간이 지났습니다. 다시 로그인하세요.");
                        throw;
                    }
                }
            }
        }

        private async Task<NameValueCollection> Read(NetworkStream stream, string state, CancellationToken cancel)
        {
            byte[] buffer = new byte[65536];
            int length = 0;
            while (length < buffer.Length) {
                int read = await stream.ReadAsync(buffer, length, buffer.Length - length, cancel);
                if (read == 0) return null;
                length += read;
                string raw = Encoding.ASCII.GetString(buffer, 0, length);
                int end = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) continue;
                string[] lines = raw.Substring(0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] first = lines[0].Split(' ');
                if (first.Length != 3 || first[0] != "GET" || !first[1].StartsWith("/auth/callback?", StringComparison.Ordinal)) return null;
                int hosts = 0;
                foreach (string line in lines) {
                    if (!line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (line.Substring(5).Trim() != new Uri(Address).Authority) return null;
                    hosts++;
                }
                if (hosts != 1) return null;
                var query = HttpUtility.ParseQueryString(first[1].Substring(first[1].IndexOf('?') + 1));
                foreach (string key in new[] { "state", "code", "client_id", "error", "error_code" }) {
                    string[] values = query.GetValues(key);
                    if (values != null && values.Length != 1) return null;
                }
                if (query["state"] != state) return null;
                return query;
            }
            return null;
        }

        private static async Task Reply(NetworkStream stream, bool valid, bool denied)
        {
            byte[] body = Encoding.UTF8.GetBytes(denied ? "로그인이 승인되지 않았습니다. 이 탭을 닫고 Maru로 돌아가세요." :
                valid ? "Maru가 브라우저 응답을 받았습니다. 로그인 완료 여부는 Maru 창에서 확인하세요. 이 탭은 닫아도 됩니다." : "잘못된 로그인 요청입니다.");
            byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + (valid ? "200 OK" : "400 Bad Request") +
                "\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer" +
                "\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
            await stream.WriteAsync(header, 0, header.Length);
            await stream.WriteAsync(body, 0, body.Length);
        }

        public void Dispose() { listener.Stop(); }
    }
}
