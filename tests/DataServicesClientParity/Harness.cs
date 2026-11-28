using System;
using System.Collections.Generic;
using System.Data.Services.Client;
using System.Linq;
using FrameworkOnCore.Parity;

namespace FrameworkOnCore.DataServicesClientParity
{
    /// <summary>What the cases share: the wire of the running case (its service root), a context on it, and the ways of
    /// writing what a context tracks.</summary>
    public static class Harness
    {
        public static readonly Runner Runner = new Runner(typeof(Harness).Assembly);

        /// <summary>The wire the case's requests go through (recording or replaying).</summary>
        public static Wire Wire { get; set; }

        public static Uri Root => Wire.Root;

        /// <summary>A context on the service, as an application makes it.</summary>
        public static DataServiceContext Context() => new DataServiceContext(Root);

        /// <summary>The cases of a flavor: the V3 ones (V3Cases: the 5.x client's own API, OData V3's payloads) are the 5.x
        /// client's only.</summary>
        public static bool InFlavor(string caseName, string flavor) => flavor == "v5" || !caseName.StartsWith("V3Cases.", StringComparison.Ordinal);

        /// <summary>A case run against a recording's responses (request, response, request... as wire.FLAVOR.json has
        /// them): what it observed and the requests it sent.</summary>
        public static (IReadOnlyList<string> Lines, IReadOnlyList<string> Requests) Replay(ParityCase parityCase, IReadOnlyList<string> recorded)
        {
            var responses = recorded.Where((_, i) => i % 2 == 1).ToList();
            using (var wire = Wire.Replaying(responses))
            {
                Wire = wire;
                var lines = Runner.Run(parityCase);
                return (lines, wire.Requests);
            }
        }

        /// <summary>A request as the comparisons take it: its start line, its headers sorted (less the transport's, which
        /// HttpWebRequest writes: Connection, Keep-Alive, Expect: 100-continue, Content-Length; .NET Framework's sends Expect on a
        /// request with a body, .NET's Connection: Keep-Alive), its body; a batch's boundaries and Atom's updated
        /// timestamps (the time of the request) made constant.</summary>
        public static string Comparable(string request)
        {
            request = System.Text.RegularExpressions.Regex.Replace(request, "(batch|changeset)(response)?_[0-9a-f-]{36}", "$1$2_{guid}");
            request = System.Text.RegularExpressions.Regex.Replace(request, "<updated>[^<]*</updated>", "<updated />");
            var split = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var head = split < 0 ? request : request.Substring(0, split);
            var body = split < 0 ? "" : request.Substring(split + 4);
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            // Content-Length too: the body has the service's address, whose port is the replaying wire's (the body is compared).
            var headers = lines.Skip(1).Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, "^(Connection|Keep-Alive|Expect|Content-Length):", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .OrderBy(l => l, StringComparer.OrdinalIgnoreCase);
            return lines[0] + "\n" + string.Join("\n", headers) + "\n\n" + body.Replace("\r\n", "\n");
        }

        /// <summary>Request, response, request, response...</summary>
        public static IReadOnlyList<string> Interleave(IReadOnlyList<string> requests, IReadOnlyList<string> responses)
        {
            var all = new List<string>();
            for (var i = 0; i < requests.Count; i++) { all.Add(requests[i]); all.Add(i < responses.Count ? responses[i] : ""); }
            return all;
        }

        /// <summary>The service address in a URI or text, written as the recordings have it.</summary>
        public static string Relative(object value) => value?.ToString().Replace(Root.ToString(), "{root}").Replace(Root.Authority, Wire.RecordedAuthority);

        /// <summary>The entities and links a context tracks: each descriptor's state, identity, links and ETag, and the entity.</summary>
        public static void Tracked(Probe p, string label, DataServiceContext context)
        {
            p.Is(label + " entities", context.Entities.Count);
            foreach (var e in context.Entities.OrderBy(e => e.Entity.ToString(), StringComparer.Ordinal))
            {
                p.Is(label + " entity", e.Entity.ToString());
                p.Is(label + "   state, identity", new object[] { e.State, Relative(e.Identity) });
                p.Is(label + "   edit, self, etag", new object[] { Relative(e.EditLink), Relative(e.SelfLink), e.ETag });
                p.Is(label + "   server type, parent", new object[] { e.ServerTypeName, e.ParentForInsert?.Entity?.ToString(), e.ParentPropertyForInsert });
            }
            p.Is(label + " links", context.Links.Count);
            foreach (var l in context.Links.OrderBy(l => l.Source.ToString() + l.SourceProperty + l.Target, StringComparer.Ordinal))
                p.Is(label + " link", new object[] { l.Source.ToString(), l.SourceProperty, l.Target?.ToString(), l.State });
        }

        /// <summary>A save's responses: the batch status and headers, each operation's status, its descriptor, its error.</summary>
        public static void Saved(Probe p, string label, DataServiceResponse response)
        {
            p.Is(label + " batch status", response.BatchStatusCode);
            p.Is(label + " is batch", response.IsBatchResponse);
            p.Is(label + " batch headers", Headers(response.BatchHeaders));
            foreach (var r in response)
            {
                p.Is(label + " operation status", r.StatusCode);
                p.Is(label + " operation headers", Headers(r.Headers));
                p.Is(label + " operation error", r.Error == null ? null : Probe.Exception(r.Error));
                if (r is ChangeOperationResponse change)
                    p.Is(label + " operation descriptor", change.Descriptor is EntityDescriptor e ? "entity " + e.Entity + " " + e.State : change.Descriptor is LinkDescriptor l ? "link " + l.SourceProperty + " " + l.State : change.Descriptor?.GetType().Name);
            }
        }

        /// <summary>Headers as the client gives them: the ones a service sets for the response (not the transport's: Date,
        /// Server, Content-Length, which the recording wire rewrites).</summary>
        public static string Headers(IDictionary<string, string> headers)
        {
            if (headers == null) return "null";
            var transport = new[] { "Date", "Server", "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive" };
            return string.Join("; ", headers.Where(h => !transport.Contains(h.Key, StringComparer.OrdinalIgnoreCase))
                .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase).Select(h => h.Key + ": " + HeaderValue(h.Key, Relative(h.Value))));
        }

        /// <summary>A header's value, less what is not the client's: a batch's boundary (a new GUID each run), and Content-Type's
        /// parameters written apart ("a; b=c": .NET's HttpWebResponse gives the value as HttpClient parsed and wrote it, .NET
        /// Framework's as the service sent it, "a;b=c").</summary>
        static string HeaderValue(string name, string value)
        {
            value = System.Text.RegularExpressions.Regex.Replace(value, "(batch|changeset)(response)?_[0-9a-f-]{36}", "$1$2_{guid}");
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) value = System.Text.RegularExpressions.Regex.Replace(value, @";\s*", "; ");
            return value;
        }

        /// <summary>A query's exception: its type, status and message, and the service's error under it.</summary>
        public static string Error(Exception e)
        {
            switch (e)
            {
                case DataServiceQueryException q:
                    return "DataServiceQueryException " + q.Response?.StatusCode + ": " + Probe.Exception(q.InnerException ?? q);
                case DataServiceRequestException r:
                    return "DataServiceRequestException: " + string.Join(" | ", r.Response.Select(o => o.StatusCode + " " + (o.Error == null ? "" : Probe.Exception(o.Error))));
                case DataServiceClientException c:
                    return "DataServiceClientException " + c.StatusCode + ": " + Probe.Exception(c);
                default:
                    return Probe.Exception(e);
            }
        }
    }
}
