using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FrameworkOnCore.DataServicesClientParity
{
    /// <summary>
    /// The HTTP the client exchanges with the service, byte for byte as the client wrote it: a small HTTP/1.1 server on a
    /// socket (not HttpListener: what it sees is what was sent, on .NET Framework and .NET, on Windows and Linux). Two ways:
    /// recording, it passes every request on to the real service (WCF Data Services on .NET Framework, Service/) and keeps
    /// the request and the response; replaying, it answers each request with the recorded response of the same place in the
    /// case, and keeps the request (the tests compare it with the recorded one).
    ///
    /// A request and a response are kept as text: the start line, the headers as sent (order and case), an empty line, the
    /// body. The service's address is written <see cref="Root"/>'s ("http://localhost:5150/parity.svc/") whatever port the
    /// server has: a replay on another port is the same text. A response is given to the client with its body's length
    /// (the service's chunked transfer undone): the client reads the same bytes.
    /// </summary>
    public sealed class Wire : IDisposable
    {
        /// <summary>The address the recordings are written with.</summary>
        public const string RecordedAuthority = "localhost:5150";

        public const string ServicePath = "/parity.svc/";

        readonly TcpListener listener;
        readonly Func<string, string> answer;
        readonly Thread thread;
        readonly List<string> requests = new List<string>();
        readonly List<string> responses = new List<string>();
        volatile bool stopped;

        Wire(int port, Func<string, string> answer)
        {
            this.answer = answer;
            listener = TcpListener.Create(port);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            thread = new Thread(Accept) { IsBackground = true, Name = "wire" };
            thread.Start();
        }

        public int Port { get; }

        string Authority => "localhost:" + Port;

        /// <summary>The service root the clients are given (this server's).</summary>
        public Uri Root => new Uri("http://" + Authority + ServicePath);

        /// <summary>The requests so far, as recorded (the service's address <see cref="RecordedAuthority"/>).</summary>
        public IReadOnlyList<string> Requests { get { lock (requests) return requests.ToList(); } }

        public IReadOnlyList<string> Responses { get { lock (requests) return responses.ToList(); } }

        public void Clear() { lock (requests) { requests.Clear(); responses.Clear(); } }

        /// <summary>Passes the requests on to the service at <paramref name="upstream"/> (its authority, "localhost:5151").</summary>
        public static Wire Forwarding(int port, string upstream)
        {
            Wire wire = null;
            wire = new Wire(port, request => Forward(request, upstream, wire.Authority));
            return wire;
        }

        /// <summary>Answers with the recorded responses, in order (a request past them: 599, which no client expects).</summary>
        public static Wire Replaying(IReadOnlyList<string> recordedResponses)
        {
            var next = 0;
            Wire wire = null;
            wire = new Wire(0, request =>
            {
                var i = Interlocked.Increment(ref next) - 1;
                var response = i < recordedResponses.Count ? recordedResponses[i] : "HTTP/1.1 599 Not Recorded\r\nContent-Type: text/plain\r\n\r\nno recorded response " + (i + 1);
                return response.Replace(RecordedAuthority, wire.Authority);
            });
            return wire;
        }

        void Accept()
        {
            while (!stopped)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception) { return; }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "wire connection" }.Start();
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    while (true)
                    {
                        var head = ReadHead(stream);
                        if (head == null) return;
                        var headers = Headers(head);
                        if (headers.TryGetValue("Expect", out var expect) && expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                            stream.Write(go, 0, go.Length);
                        }
                        var body = ReadBody(stream, headers, isResponse: false, status: 0);
                        var request = head + Encoding.UTF8.GetString(body);
                        var recorded = request.Replace(Authority, RecordedAuthority);
                        string response;
                        try { response = answer(request); }
                        catch (Exception e) { response = "HTTP/1.1 598 Wire Failed\r\nContent-Type: text/plain\r\n\r\n" + e; }
                        lock (requests)
                        {
                            requests.Add(recorded);
                            responses.Add(response.Replace(Authority, RecordedAuthority));
                        }
                        var bytes = WithLength(response);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                        if (headers.TryGetValue("Connection", out var connection) && connection.Equals("close", StringComparison.OrdinalIgnoreCase)) return;
                    }
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        /// <summary>A response's text as bytes on the wire: its body's length in Content-Length.</summary>
        static byte[] WithLength(string response)
        {
            var split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var head = response.Substring(0, split);
            var body = Encoding.UTF8.GetBytes(response.Substring(split + 4));
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None)
                .Where(l => !Regex.IsMatch(l, "^(Content-Length|Transfer-Encoding|Connection):", RegexOptions.IgnoreCase)).ToList();
            var status = int.Parse(lines[0].Split(' ')[1]);
            if (status != 204 && status != 304) lines.Add("Content-Length: " + body.Length);
            var bytes = Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n");
            return bytes.Concat(body).ToArray();
        }

        /// <summary>The request passed on to the service (its own address in Host, the connection closed after it), the
        /// response's addresses made this server's.</summary>
        static string Forward(string request, string upstream, string authority)
        {
            var split = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var lines = request.Substring(0, split).Split(new[] { "\r\n" }, StringSplitOptions.None)
                .Where(l => !Regex.IsMatch(l, "^(Connection|Expect|Keep-Alive):", RegexOptions.IgnoreCase))
                .Select(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase) ? "Host: " + upstream : l).ToList();
            lines.Add("Connection: close");
            var body = request.Substring(split + 4).Replace(authority, upstream);
            var head = string.Join("\r\n", lines).Replace(authority, upstream) + "\r\n\r\n";
            var parts = upstream.Split(':');
            using (var client = new TcpClient(parts[0], int.Parse(parts[1])))
            using (var stream = client.GetStream())
            {
                var bytes = Encoding.ASCII.GetBytes(head).Concat(Encoding.UTF8.GetBytes(body)).ToArray();
                stream.Write(bytes, 0, bytes.Length);
                var responseHead = ReadHead(stream);
                while (responseHead.StartsWith("HTTP/1.1 100", StringComparison.Ordinal)) responseHead = ReadHead(stream);
                var status = int.Parse(responseHead.Split(' ')[1]);
                var responseBody = ReadBody(stream, Headers(responseHead), isResponse: true, status: status);
                return (responseHead + Encoding.UTF8.GetString(responseBody)).Replace(upstream, authority);
            }
        }

        /// <summary>The start line and headers, up to and with the empty line; null at the end of the connection.</summary>
        static string ReadHead(Stream stream)
        {
            var bytes = new List<byte>();
            while (true)
            {
                var b = stream.ReadByte();
                if (b < 0) return bytes.Count == 0 ? null : throw new IOException("the connection ended in a head");
                bytes.Add((byte)b);
                var n = bytes.Count;
                if (n >= 4 && bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n')
                    return Encoding.ASCII.GetString(bytes.ToArray());
            }
        }

        static Dictionary<string, string> Headers(string head)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in head.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                var colon = line.IndexOf(':');
                if (colon > 0) headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }
            return headers;
        }

        static byte[] ReadBody(Stream stream, Dictionary<string, string> headers, bool isResponse, int status)
        {
            if (headers.TryGetValue("Transfer-Encoding", out var encoding) && encoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var body = new MemoryStream();
                while (true)
                {
                    var sizeLine = ReadLine(stream);
                    var size = Convert.ToInt32(sizeLine.Split(';')[0].Trim(), 16);
                    if (size == 0) { while (ReadLine(stream).Length > 0) { } return body.ToArray(); }
                    var chunk = ReadExactly(stream, size);
                    body.Write(chunk, 0, chunk.Length);
                    ReadLine(stream);
                }
            }
            if (headers.TryGetValue("Content-Length", out var length)) return ReadExactly(stream, int.Parse(length));
            if (!isResponse || status == 204 || status == 304) return new byte[0];
            var rest = new MemoryStream();
            stream.CopyTo(rest);
            return rest.ToArray();
        }

        static string ReadLine(Stream stream)
        {
            var bytes = new List<byte>();
            while (true)
            {
                var b = stream.ReadByte();
                if (b < 0) throw new IOException("the connection ended in a line");
                if (b == '\n') return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
                bytes.Add((byte)b);
            }
        }

        static byte[] ReadExactly(Stream stream, int count)
        {
            var buffer = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n <= 0) throw new IOException("the connection ended in a body");
                read += n;
            }
            return buffer;
        }

        public void Dispose()
        {
            stopped = true;
            listener.Stop();
        }
    }
}
