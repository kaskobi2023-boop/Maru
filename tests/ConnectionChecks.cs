using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Maru
{
    internal static class ConnectionChecks
    {
        internal static async Task Run()
        {
            var transport = Service.CreateTransport();
            Checks.Assert(transport.MaxConnectionsPerServer == 3, "three HTTP connections per server for concurrent chats");
            transport.UseProxy = false;
            var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            var peers = new List<TcpClient>();
            using (var service = new Service(transport))
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12))) {
                listener.Start(3);
                try {
                    string url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/chat/";
                    var calls = Enumerable.Range(1, 3).Select(i => service.Get(url + i, null, limit.Token)).ToArray();
                    // No response can complete until three separate requests reach the same endpoint.
                    var expected = new HashSet<string> { "/chat/1", "/chat/2", "/chat/3" };
                    using (limit.Token.Register(listener.Stop)) {
                        for (int i = 0; i < calls.Length; ++i) {
                            var peer = await listener.AcceptTcpClientAsync();
                            peers.Add(peer);
                            using (limit.Token.Register(peer.Close))
                            using (var reader = new StreamReader(peer.GetStream(), Encoding.ASCII, false, 1024, true)) {
                                string first = await reader.ReadLineAsync();
                                if (first == null || !expected.Remove(first.Split(' ')[1]))
                                    throw new InvalidDataException("Unexpected loopback request");
                                while (!String.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                            }
                        }
                    }
                    Checks.Assert(expected.Count == 0 && calls.All(c => !c.IsCompleted),
                        "three in-flight requests arrive before the first response is released");
                    byte[] reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                    foreach (var peer in peers) await peer.GetStream().WriteAsync(reply, 0, reply.Length, limit.Token);
                    await Task.WhenAll(calls);
                } finally {
                    listener.Stop();
                    foreach (var peer in peers) peer.Close();
                }
            }
        }
    }
}
