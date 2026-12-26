using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Maru
{
    internal static partial class WebTools
    {
        // Pin the validated address to the TCP connection. The host name is still
        // used by TLS for SNI and certificate validation, never resolved a second time.
        internal static bool PublicAddress(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) return PublicAddress(ip.MapToIPv4());
            byte[] a = ip.GetAddressBytes();
            if (a.Length == 16)
                return ip.ScopeId == 0 && (a[0] & 224) == 32 &&
                    !(a[0] == 32 && (a[1] == 2 || a[1] == 1 && (a[2] < 2 || a[2] == 13 && a[3] == 184))) &&
                    !(a[0] == 63 && a[1] == 255 && a[2] < 16);
            return !(a[0] == 0 || a[0] == 10 || a[0] == 127 || a[0] >= 224 ||
                a[0] == 100 && a[1] >= 64 && a[1] <= 127 ||
                a[0] == 169 && a[1] == 254 || a[0] == 172 && a[1] >= 16 && a[1] <= 31 ||
                a[0] == 192 && (a[1] == 168 || a[1] == 0 && (a[2] == 0 || a[2] == 2) || a[1] == 88 && a[2] == 99) ||
                a[0] == 198 && (a[1] == 18 || a[1] == 19 || a[1] == 51 && a[2] == 100) ||
                a[0] == 203 && a[1] == 0 && a[2] == 113);
        }

        private static Uri PublicUrl(string value)
        {
            Uri uri;
            if (value.Length > 4096 || value.Any(Char.IsControl) || value.Contains("\\") ||
                !Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || uri.Port != 443 ||
                uri.UserInfo != "" || uri.IsLoopback || uri.HostNameType == UriHostNameType.Basic)
                throw new InvalidDataException("인증 정보가 없는 공개 HTTPS 주소(443)만 사용할 수 있습니다.");
            string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip) ? !PublicAddress(ip) :
                !host.Contains(".") || Regex.IsMatch(host, @"\.(localhost|local|localdomain|home|internal|lan|onion|arpa|corp)$"))
                throw new InvalidDataException("내부 주소에는 연결할 수 없습니다.");
            CheckSecrets(WebUtility.UrlDecode(uri.PathAndQuery));
            return new Uri(uri.GetLeftPart(UriPartial.Query));
        }

        private static void CheckSecrets(string text)
        {
            if (Regex.IsMatch(text, @"(?i)(?:^|[/?&;\s])(?:[\w-]*token|api[_-]?key|key|sig(?:nature)?|password|passwd|secret|authorization|cookie|x-amz-credential|x-amz-signature)\s*[:=]|\bbearer\s+\S+|\bsk-[a-zA-Z0-9_-]{20,}"))
                throw new InvalidDataException("검색어나 주소에 인증 정보를 포함하지 마세요.");
        }

        private static Stream Connect(Uri url, CancellationToken cancel)
        {
            string host = url.IdnHost;
            IPAddress literal;
            IPAddress[] addresses;
            if (IPAddress.TryParse(host, out literal)) addresses = new[] { literal };
            else {
                var lookup = Dns.GetHostAddressesAsync(host.TrimEnd('.') + ".");
                try { lookup.Wait(cancel); }
                catch (AggregateException) { throw new IOException("주소를 확인하지 못했습니다."); }
                addresses = lookup.Result;
            }
            if (addresses.Length == 0 || !addresses.All(PublicAddress))
                throw new InvalidDataException("공개 인터넷 주소만 연결할 수 있습니다.");
            foreach (IPAddress address in addresses.OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).Take(4)) {
                cancel.ThrowIfCancellationRequested();
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try {
                    using (cancel.Register(socket.Close)) {
                        socket.ReceiveTimeout = socket.SendTimeout = 15000;
                        socket.Connect(address, 443);
                        var tls = new SslStream(new NetworkStream(socket, true), false);
                        tls.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
                        return tls;
                    }
                } catch (SocketException) { socket.Close(); }
                catch { socket.Close(); throw; }
            }
            throw new IOException("HTTPS 서버에 연결하지 못했습니다.");
        }

        private static string Line(Stream input)
        {
            var line = new StringBuilder();
            for (;;) {
                int c = input.ReadByte();
                if (c == 13 && input.ReadByte() == 10) return line.ToString();
                if (c < 0) throw new EndOfStreamException("HTTP 응답이 중간에 끊겼습니다.");
                if (c == 10 || c == 13 || line.Length >= 16384) throw new InvalidDataException("잘못된 HTTP 응답입니다.");
                line.Append((char)c);
            }
        }

        // Single GET, Connection: close, no proxy, ambient credentials, cookies or referrer.
        // Only accept identity and HTTP/1.1 chunk framing. Bound actual bytes, even without a length.
        private static Stream OpenConnection(Uri url, CancellationToken token, Func<Uri, CancellationToken, Stream> connect)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                timeout.CancelAfter(30000);
                try { return connect(url, timeout.Token); }
                catch (Exception) {
                    token.ThrowIfCancellationRequested();
                    if (timeout.IsCancellationRequested) throw new IOException("HTTPS 연결 제한 시간(30초)이 지났습니다.");
                    throw;
                }
            }
        }

        private static Uri Fetch(Uri url, Stream output, long limit, CancellationToken cancel, Action before,
            Func<Uri, CancellationToken, Stream> connect, out string media, DownloadPart part = null)
        {
            for (int redirects = 0; redirects <= 5; redirects++) {
                cancel.ThrowIfCancellationRequested();
                if (before != null) before();
                string resume = part == null ? "" : part.Request(url);
                using (Stream wire = OpenConnection(url, cancel, connect))
                using (cancel.Register(wire.Dispose))
                using (var input = new BufferedStream(wire, 32768)) {
                    cancel.ThrowIfCancellationRequested();
                    if (before != null) before();
                    string host = url.HostNameType == UriHostNameType.IPv6 ? url.Host : url.IdnHost;
                    byte[] request = Encoding.ASCII.GetBytes("GET " + url.PathAndQuery + " HTTP/1.1\r\nHost: " + host +
                        "\r\nUser-Agent: Mozilla/5.0 (Windows NT 6.1) Maru/1.4.3\r\nAccept: */*\r\nAccept-Encoding: identity\r\n" +
                        resume + "Connection: close\r\n\r\n");
                    wire.Write(request, 0, request.Length);
                    wire.Flush();
                    string[] status = Line(input).Split(' ');
                    if (status.Length < 2 || (status[0] != "HTTP/1.1" && status[0] != "HTTP/1.0") || !Regex.IsMatch(status[1], @"^[0-9]{3}$"))
                        throw new InvalidDataException("잘못된 HTTP 응답입니다.");
                    string location = null, etag = null, range = null;
                    bool chunked = false;
                    long length = -1;
                    media = "";
                    int size = 0;
                    for (;;) {
                        string header = Line(input);
                        if (header == "") break;
                        int colon = header.IndexOf(':');
                        size += header.Length + 2;
                        if (colon <= 0 || size > 65536) throw new InvalidDataException("HTTP 헤더를 확인할 수 없습니다.");
                        string value = header.Substring(colon + 1).Trim();
                        switch (header.Substring(0, colon).ToLowerInvariant()) {
                            case "location": location = value; break;
                            case "etag":
                                if (etag != null) throw new InvalidDataException("ETag가 중복되었습니다.");
                                etag = value;
                                break;
                            case "content-range":
                                if (range != null) throw new InvalidDataException("응답 범위가 중복되었습니다.");
                                range = value;
                                break;
                            case "content-type": media = value.ToLowerInvariant(); break;
                            case "content-length":
                                if (length >= 0 || !Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out length))
                                    throw new InvalidDataException("응답 크기가 올바르지 않습니다.");
                                break;
                            case "transfer-encoding":
                                if (chunked || !value.Equals("chunked", StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("지원하지 않는 전송 형식입니다.");
                                chunked = true;
                                break;
                            case "content-encoding":
                                if (value != "identity") throw new InvalidDataException("압축된 응답을 지원하지 않습니다.");
                                break;
                        }
                    }
                    if (Regex.IsMatch(status[1], "^30[12378]$") && !String.IsNullOrEmpty(location)) {
                        Uri next;
                        if (!Uri.TryCreate(url, location, out next)) throw new InvalidDataException("잘못된 이동 주소입니다.");
                        url = PublicUrl(next.AbsoluteUri);
                        continue;
                    }
                    if (status[1] != "200" && (part == null || status[1] != "206" && status[1] != "416"))
                        throw new IOException("웹 요청 실패 (HTTP " + status[1] + ")");
                    if (chunked && length >= 0) throw new InvalidDataException("응답 크기가 모호합니다.");
                    if (length > limit) throw TooLarge(limit);
                    if (part != null && !part.Begin(url, status[1], length, etag, range, resume != "")) return url;
                    var buffer = new byte[65536];
                    long budget = limit - (part == null ? 0 : part.Bytes);
                    do {
                        cancel.ThrowIfCancellationRequested();
                        if (chunked) {
                            string line = Line(input).Split(';')[0];
                            if (line.Length > 16 || !Int64.TryParse(line, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out length) || length < 0)
                                throw new InvalidDataException("잘못된 HTTP 청크입니다.");
                            if (length == 0) {
                                if (Line(input) != "") throw new InvalidDataException("잘못된 마지막 HTTP 청크입니다.");
                                break;
                            }
                        }
                        if (length > budget) throw TooLarge(limit);
                        while (length != 0) {
                            cancel.ThrowIfCancellationRequested();
                            int read = input.Read(buffer, 0, length < 0 ? buffer.Length : (int)Math.Min(length, buffer.Length));
                            if (read == 0) {
                                if (length > 0) throw new EndOfStreamException("응답이 중간에 끊겼습니다.");
                                break;
                            }
                            if (read > budget) throw TooLarge(limit);
                            if (part == null) output.Write(buffer, 0, read);
                            else part.Write(buffer, read);
                            budget -= read;
                            if (length > 0) length -= read;
                        }
                        if (chunked && Line(input) != "") throw new InvalidDataException("잘못된 HTTP 청크입니다.");
                    } while (chunked);
                    if (part != null && (chunked || length == 0) && input.ReadByte() != -1)
                        throw new InvalidDataException("서버가 선언한 크기보다 많은 데이터를 보냈습니다.");
                    return url;
                }
            }
            throw new IOException("주소 이동이 5회를 초과했습니다.");
        }

        private static InvalidDataException TooLarge(long limit)
        {
            return new InvalidDataException("웹 응답이 " + (limit / 1048576) + " MiB 제한을 초과했습니다.");
        }
    }
}

