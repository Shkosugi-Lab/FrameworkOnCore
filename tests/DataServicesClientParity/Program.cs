using System;
using System.Collections.Generic;
using System.Data.Services.Client;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using FrameworkOnCore.Parity;

namespace FrameworkOnCore.DataServicesClientParity
{
    /// <summary>
    /// Runs every case against the parity service through the recording wire and writes what the client observed and what
    /// it exchanged: under net48 with .NET Framework's clients, the goldens (record.ps1: DataServicesClientParity.exe with
    /// Microsoft.Data.Services.Client 5.8.5, V4\ with .NET Framework 4.8's System.Data.Services.Client 4.0); under net10.0
    /// with the port, the same files to compare by hand (the tests replay the goldens' responses to the port:
    /// tests/FrameworkOnCore.Tests/DataServices/DataServicesClientParityTests.cs).
    ///
    ///   DataServicesClientParity --flavor v4|v5 [--service localhost:5151] [--port 5150] [--out folder]
    ///   DataServicesClientParity --flavor v4|v5 --replay golden [--out folder]     (net10.0: the recorded responses, no service)
    ///
    /// Writes cases.FLAVOR.json (case -> lines), wire.FLAVOR.json (case -> request, response, request, response...) and
    /// api.FLAVOR.txt (the client assembly's API as documentation ids).
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            string flavor = null, service = "localhost:5151", output = ".", replay = null;
            var port = 5150;
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--flavor") flavor = args[++i];
                else if (args[i] == "--service") service = args[++i];
                else if (args[i] == "--port") port = int.Parse(args[++i]);
                else if (args[i] == "--out") output = args[++i];
                else if (args[i] == "--replay") replay = args[++i];
            }
            if (flavor != "v4" && flavor != "v5") { Console.Error.WriteLine("--flavor v4|v5"); return 2; }
            Directory.CreateDirectory(output);
            var assembly = typeof(DataServiceContext).Assembly;
            Console.WriteLine("client: " + assembly.FullName + " (" + assembly.Location + ")");
            File.WriteAllLines(Path.Combine(output, "api." + flavor + ".txt"), DocId.Api(assembly), new UTF8Encoding(false));

            var cases = new List<KeyValuePair<string, IReadOnlyList<string>>>();
            var wire = new List<KeyValuePair<string, IReadOnlyList<string>>>();
            if (replay != null)
            {
                // The recording's responses, without the service (as the tests run the port).
                var recorded = Recorded(Path.Combine(replay, "wire." + flavor + ".json"));
                foreach (var parityCase in Harness.Runner.Cases())
                {
                    if (!recorded.TryGetValue(parityCase.Name, out var exchanges)) continue;
                    var (lines, requests) = Harness.Replay(parityCase, exchanges);
                    cases.Add(new KeyValuePair<string, IReadOnlyList<string>>(parityCase.Name, lines));
                    wire.Add(new KeyValuePair<string, IReadOnlyList<string>>(parityCase.Name, Harness.Interleave(requests, exchanges.Where((_, i) => i % 2 == 1).ToList())));
                    Console.WriteLine($"{parityCase.Name}: {lines.Count} lines, {requests.Count} requests (replayed)");
                }
                Goldens.Write(Path.Combine(output, "cases." + flavor + ".json"), cases);
                Goldens.Write(Path.Combine(output, "wire." + flavor + ".json"), wire);
                return 0;
            }
            using (var server = Wire.Forwarding(port, service))
            {
                Harness.Wire = server;
                foreach (var parityCase in Harness.Runner.Cases())
                {
                    if (!Harness.InFlavor(parityCase.Name, flavor)) continue;
                    Reset(service);
                    server.Clear();
                    var lines = Harness.Runner.Run(parityCase);
                    cases.Add(new KeyValuePair<string, IReadOnlyList<string>>(parityCase.Name, lines));
                    wire.Add(new KeyValuePair<string, IReadOnlyList<string>>(parityCase.Name, Harness.Interleave(server.Requests, server.Responses)));
                    Console.WriteLine($"{parityCase.Name}: {lines.Count} lines, {server.Requests.Count} requests" + (lines.Any(l => l.StartsWith("!!", StringComparison.Ordinal)) ? " (escaped)" : ""));
                }
            }
            Goldens.Write(Path.Combine(output, "cases." + flavor + ".json"), cases);
            Goldens.Write(Path.Combine(output, "wire." + flavor + ".json"), wire);
            Console.WriteLine($"{cases.Count} cases -> " + Path.GetFullPath(output));
            return 0;
        }

        /// <summary>A wire.FLAVOR.json (case -> request, response...).</summary>
        public static Dictionary<string, List<string>> Recorded(string path)
        {
#if NET
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(path));
#else
            throw new NotSupportedException("replaying is the port's (net10.0)");
#endif
        }

        /// <summary>The service's data as at the start (straight to the service, not through the wire).</summary>
        static void Reset(string service)
        {
            var request = (HttpWebRequest)WebRequest.Create("http://" + service + Wire.ServicePath + "Reset");
            request.Method = "POST";
            request.ContentLength = 0;
            using (request.GetResponse()) { }
        }
    }
}
