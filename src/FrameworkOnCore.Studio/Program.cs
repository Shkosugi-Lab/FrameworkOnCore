using System.Text.Json;
using FrameworkOnCore.Analysis;
using FrameworkOnCore.Studio;

// FrameworkOnCore Studio: the analysis of a .NET Framework application (what it uses of .NET Framework, how it is on
// .NET 10), and the user's choices per component, in a web UI.
//
//   dotnet FrameworkOnCore.Studio.dll [--data <dir>] [--runtime <dir>] [--port 5300]
//
// --data     where the analyses are kept (default: %LOCALAPPDATA%/FrameworkOnCore/studio)
// --runtime  FrameworkOnCore's feed and the shims (default: experiments/wf4c above the current folder or Studio), as the converter's
// --port     the port on localhost (default 5300). Studio listens on localhost only: it reads the repositories it is given.

string? data = null, runtime = null;
var port = 5300;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--data": data = args[++i]; break;
        case "--runtime": runtime = args[++i]; break;
        case "--port": port = int.Parse(args[++i]); break;
    }
}
data = Path.GetFullPath(data ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameworkOnCore", "studio"));
runtime = Path.GetFullPath(runtime ?? FrameworkOnCore.Converter.RuntimeSetup.Find() ?? throw new InvalidOperationException("--runtime: experiments/wf4c not found"));

// The port taken: by a Studio (started before, in another window: its page is the one to open), or by another program
// (another port to give); said as that, not as the host's failure to start.
if (PortTaken(port))
{
    Console.Error.WriteLine(await AnswersAsStudio(port)
        ? Lang.Console($"Studio はすでに起動しています(ポート {port})。http://127.0.0.1:{port}/ を開いてください。\n" +
            "新しい版で起動し直すには、その Studio を止めてから(起動したウィンドウで Ctrl+C)、もう一度起動してください。",
            $"Studio is running already (port {port}): open http://127.0.0.1:{port}/.\n" +
            "To start a newer one, stop that Studio first (Ctrl+C in its window), then start it again.")
        : PortInUse(port));
    return 1;
}

// The code pages .NET Framework had: an application's web.config may be in one (encoding="shift_jis").
FrameworkOnCore.Analysis.SourceEncoding.Register();
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
});
var store = new AnalysisStore(data, runtime);
var conversions = new Conversions(store, runtime);
var containers = new Containers(store, conversions);
containers.RemoveLeftovers();
var publisher = new Publisher(store, conversions, new ProcessCommandRunner());
var originals = new Originals(store);
Originals.RemoveLeftovers();
var natives = new Natives(store, conversions);
store.Deleting = id => { publisher.Forget(id); containers.Forget(id); originals.Forget(id); natives.Forget(id); conversions.Forget(id); };
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(conversions);
builder.Services.AddSingleton(containers);
builder.Services.AddSingleton(publisher);
builder.Services.AddSingleton(originals);
builder.Services.AddSingleton(natives);
var app = builder.Build();
// This machine's browser only (LocalOnly: a page of another site, through DNS rebinding or a form, is refused).
app.Use((context, next) =>
{
    if (FrameworkOnCore.Studio.LocalOnly.Allowed(context.Request, port)) return next(context);
    context.Response.StatusCode = StatusCodes.Status403Forbidden;
    return Task.CompletedTask;
});
// The sites Studio runs on this machine end with it (IIS's sites it added are removed), its containers too.
app.Lifetime.ApplicationStopping.Register(() => { originals.StopAll(); natives.StopAll(); containers.StopAll(); publisher.StopAll(); });
// An analysis' URLs (/api/analyses/{id}/...) are an analysis' only: an id that is none is 404 before any endpoint combines
// it with a path (one that ran first read and wrote by it: "..\.." of /result read the data folder's parent's file; an
// id not there had a conversion's state).
app.Use((context, next) =>
{
    const string prefix = "/api/analyses/";
    var path = context.Request.Path.Value ?? "";
    if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && path.Length > prefix.Length)
    {
        var id = path[prefix.Length..].Split('/')[0];
        if (store.Get(id) == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
    }
    return next(context);
});
app.UseDefaultFiles();
// The page asked again each time (no-cache: answered 304 while it is the same): a browser does not keep the page of a
// Studio before an update (without it, a browser reuses it for a while as it judges, its Last-Modified that of the zip).
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache" });

// The language of Studio's messages: the page's (Accept-Language: Japanese, else English).
app.Use((context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")) Lang.From(context.Request.Headers.AcceptLanguage);
    return next(context);
});

var api = app.MapGroup("/api");

// The catalog: every component's options, the settings; in the page's language.
api.MapGet("/catalog", (AnalysisStore store) =>
{
    var catalog = Lang.English ? store.EnglishCatalog : store.Catalog;
    return new
    {
        catalog.Version,
        Components = catalog.Components.Select(c => new { c.Id, c.Title, c.Note, c.Todo, Options = catalog.OptionsOf(c.Id) }),
        // The language packs' default: English and this machine's language packs (the converter's without a culture profile).
        Settings = catalog.Settings.Select(s => s.Languages.Count == 0 ? s
            : s with { DefaultLanguages = ["en", .. FrameworkOnCore.Converter.LanguagePacks.OfThisMachine()] }),
    };
});

api.MapGet("/analyses", (AnalysisStore store) => store.List());

// Choosing a project or a folder in the page: a folder's folders and projects (no path: the drives), and the repository
// folder the analysis takes for a project when none is given.
api.MapGet("/browse", (string? path, AnalysisStore store) => FileBrowser.List(path, store.List().Select(e => e.Root)));
api.MapGet("/browse/root", (string project) =>
    File.Exists(project) ? Results.Ok(new { root = FrameworkOnCore.Converter.Paths.FindRoot(Path.GetFullPath(project)) }) : Results.NotFound());

api.MapPost("/analyses", (AnalysisRequest request, AnalysisStore store) =>
{
    try { return Results.Ok(store.Start(request)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
});

// What the project's files say without an analysis (the first step).
api.MapGet("/analyses/{id}/project", (string id, AnalysisStore store) =>
    store.Get(id) is { } entry && ProjectInfo.Of(entry.Project, entry.Root) is { } info ? Results.Ok(info) : Results.NotFound());

api.MapGet("/analyses/{id}", (string id, AnalysisStore store) =>
    store.Get(id) is { } entry ? Results.Ok(new { entry, log = store.Log(id).TakeLast(200) }) : Results.NotFound());

// Deleting: one waiting or running is cancelled. DELETE /analyses?state=failed: every one in that state.
api.MapDelete("/analyses/{id}", (string id, AnalysisStore store) => store.Delete(id) ? Results.NoContent() : Results.NotFound());
api.MapDelete("/analyses", (string state, AnalysisStore store) =>
    state is "failed" or "done" ? Results.Ok(new { deleted = store.DeleteAll(state) }) : Results.BadRequest(new { error = "state: failed or done" }));

// The result as the analysis wrote it (large: sent as the file is). To a page in English, the notes the analysis gave the
// APIs in the catalog's words (a throwing obsoletion's, a DLL's replaced call: Japanese, as the catalog is) in its English.
api.MapGet("/analyses/{id}/result", (string id, AnalysisStore store) =>
{
    if (!File.Exists(store.ResultFile(id))) return Results.NotFound();
    if (!Lang.English) return Results.File(store.ResultFile(id), "application/json");
    var result = store.Result(id)!;
    var japanese = store.Catalog.ThrowingObsoletions.Concat(store.Catalog.Notes).ToList();
    var english = store.EnglishCatalog.ThrowingObsoletions.Concat(store.EnglishCatalog.Notes).ToDictionary(p => p.Key, p => p.Value);
    string? English(string? note) =>
        note == null ? null : japanese.Aggregate(note, (text, p) => english.TryGetValue(p.Key, out var en) ? text.Replace(p.Value, en) : text);
    return Results.Json(result with { Apis = result.Apis.Select(a => a.Note == null ? a : a with { Note = English(a.Note) }).ToList() }, FrameworkOnCore.Analysis.AnalysisResult.Json);
});

api.MapGet("/analyses/{id}/choices", (string id, AnalysisStore store) => store.LoadChoices(id) is { } choices ? Results.Ok(choices) : Results.NotFound());

// The choices, checked against the catalog: saved, or the errors.
api.MapPut("/analyses/{id}/choices", async (string id, HttpRequest request, AnalysisStore store) =>
{
    if (store.Get(id) is not { State: "done" }) return Results.NotFound();
    // (a body that is no JSON, or of another shape than the choices': the caller's mistake, told so)
    Choices? choices;
    try { choices = await JsonSerializer.DeserializeAsync<Choices>(request.Body, Choices.Json); }
    catch (JsonException e) { return Results.BadRequest(new { errors = new[] { "not the choices' JSON: " + e.Message } }); }
    if (choices == null) return Results.BadRequest(new { errors = new[] { "no choices" } });
    var errors = choices.Validate(store.Catalog);
    if (errors.Count > 0) return Results.BadRequest(new { errors });
    choices.Save(store.ChoicesFile(id));
    return Results.Ok(new { path = store.ChoicesFile(id) });
});

// A source's lines as the compiler read it (a byte order mark's encoding, UTF-8, else the machine's code page: a Shift_JIS
// source was shown garbled, read as UTF-8).
static string[] SourceLines(string path) => FrameworkOnCore.Analysis.SourceEncoding.ReadText(path).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

// The lines around a line, within the file (a line beyond it: its last lines; the excerpt was out of range, a 500).
static (int Start, int End) Excerpt(int line, int count)
{
    var at = Math.Clamp(line, 1, Math.Max(1, count));
    return (Math.Max(1, at - 12), Math.Min(count, at + 12));
}

// Lines of a source file of the repository around a line (the places of an API), never a file outside it.
api.MapGet("/analyses/{id}/source", (string id, string file, int line, AnalysisStore store) =>
{
    if (store.Get(id) is not { } entry) return Results.NotFound();
    var root = Path.GetFullPath(entry.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    // (a name no path has, a NUL in it: no file)
    string full;
    try { full = Path.GetFullPath(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar))); }
    catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return Results.NotFound(); }
    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return Results.NotFound();
    var lines = SourceLines(full);
    var (start, end) = Excerpt(line, lines.Length);
    return Results.Ok(new { file, line, start, lines = lines[(start - 1)..end] });
});

// The conversion with the choices, as a command line to run.
api.MapGet("/analyses/{id}/command", (string id, AnalysisStore store) =>
{
    if (store.Get(id) is not { } entry) return Results.NotFound();
    var converter = Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.Converter.dll");
    return Results.Ok(new
    {
        // With the runtime Studio uses: run from any folder (Studio itself may be a build outside the repository, studio.ps1's).
        command = $"dotnet \"{converter}\" \"{entry.Project}\" --root \"{entry.Root}\" --configuration {entry.Configuration} --choices \"{store.ChoicesFile(id)}\" --runtime \"{runtime}\" --out " + Lang.T("<出力先>", "<output>"),
    });
});

// Converting and building in Studio (the saved choices), and the output as a zip.
api.MapGet("/analyses/{id}/conversion", (string id, Conversions conversions, AnalysisStore store) =>
    Results.Ok(new { conversion = conversions.Get(id), stale = conversions.Stale(id), originalSteps = store.OriginalSteps(id), msbuild = store.LastOriginalBuild(id)?.MSBuild, log = conversions.Log(id).TakeLast(300) }));

// The Visual Studio and Build Tools installed with MSBuild: the original build's MSBuild is chosen among them when both
// kinds are installed.
api.MapGet("/msbuild", () => Results.Ok(FrameworkOnCore.Converter.MSBuildInstances.All()));

api.MapPost("/analyses/{id}/conversion", (string id, Conversions conversions, Natives natives) =>
{
    natives.Stop(id);  // the output is replaced: the site running from it stops (its files are not held)
    try { return Results.Ok(conversions.Start(id)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapDelete("/analyses/{id}/conversion", (string id, Conversions conversions) => conversions.Cancel(id) ? Results.NoContent() : Results.NotFound());

// The download for a system: ?for=windows or linux (the default).
api.MapGet("/analyses/{id}/conversion/zip", (string id, string? @for, Conversions conversions) =>
    @for is not null && !Conversions.ZipKinds.Contains(@for) ? Results.BadRequest(new { error = "for: windows or linux" })
    : conversions.Zip(id, @for ?? "linux") is { } zip && File.Exists(zip) ? Results.File(zip, "application/zip", Path.GetFileName(zip)) : Results.NotFound());

api.MapGet("/analyses/{id}/conversion/report", (string id, Conversions conversions) =>
    File.Exists(conversions.Report(id)) ? Results.Text(File.ReadAllText(conversions.Report(id)), "text/markdown; charset=utf-8") : Results.NotFound());

// Running the converted application on Linux, in Docker (one container of Studio at a time).
api.MapGet("/docker", () => Results.Ok(Containers.Status()));
api.MapPost("/docker/start", () => Containers.StartDockerDesktop() ? Results.NoContent() : Results.NotFound());

api.MapGet("/analyses/{id}/container", (string id, Containers containers) =>
    Results.Ok(new { container = containers.Get(id), environment = containers.Environment(id), log = containers.Log(id).TakeLast(300) }));

api.MapPost("/analyses/{id}/container", (string id, ContainerRequest? request, Containers containers) =>
{
    try { return Results.Ok(containers.Start(id, request?.Environment)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapDelete("/analyses/{id}/container", (string id, Containers containers) => containers.Stop(id) ? Results.NoContent() : Results.NotFound());

api.MapGet("/analyses/{id}/container/log", (string id, Containers containers) => Results.Text(containers.ContainerLog(id), "text/plain; charset=utf-8"));

// Publishing the converted application's image to Amazon ECR (the AWS CLI's credentials: Studio keeps none).
api.MapGet("/analyses/{id}/publish", (string id, Publisher publisher) =>
    Results.Ok(new { publish = publisher.Get(id), defaults = publisher.Defaults(id), log = publisher.Log(id).TakeLast(300) }));

api.MapPost("/analyses/{id}/publish", (string id, PublishRequest request, Publisher publisher) =>
{
    try { return Results.Ok(publisher.Start(id, request)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapDelete("/analyses/{id}/publish", (string id, Publisher publisher) => publisher.Cancel(id) ? Results.NoContent() : Results.NotFound());

// The original application on this machine (built as its repository builds it, run by IIS Express or IIS), to see
// what it does before it is converted.
api.MapGet("/analyses/{id}/original", (string id, Originals originals, AnalysisStore store) =>
{
    var (host, reason) = Originals.Hosts();
    return Results.Ok(new { original = originals.Get(id), built = originals.Built(id), lastBuild = store.LastOriginalBuild(id), msbuild = store.MSBuild(id), environment = originals.Environment(id), originalSteps = store.OriginalSteps(id), host, reason, log = originals.Log(id).TakeLast(300) });
});

api.MapPost("/analyses/{id}/original", (string id, OriginalRequest? request, Originals originals) =>
{
    try { return Results.Ok(originals.Start(id, request?.Rebuild ?? false, request?.Environment, request?.OriginalSteps, request?.MSBuild)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

// ①'s build only (no IIS Express or IIS needed), with the MSBuild chosen: the steps after ① need it to succeed.
api.MapPost("/analyses/{id}/original/build", (string id, OriginalRequest? request, Originals originals) =>
{
    try { return Results.Ok(originals.BuildOnly(id, request?.OriginalSteps, request?.MSBuild)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapDelete("/analyses/{id}/original", (string id, Originals originals) => originals.Stop(id) ? Results.NoContent() : Results.NotFound());

// The converted application on this machine, natively (dotnet).
api.MapGet("/analyses/{id}/native", (string id, Natives natives) =>
    Results.Ok(new { native = natives.Get(id), environment = natives.Environment(id), log = natives.Log(id).TakeLast(300) }));

api.MapPost("/analyses/{id}/native", (string id, NativeRequest? request, Natives natives) =>
{
    try { return Results.Ok(natives.Start(id, request?.Environment)); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
});

api.MapDelete("/analyses/{id}/native", (string id, Natives natives) => natives.Stop(id) ? Results.NoContent() : Results.NotFound());

Console.WriteLine($"FrameworkOnCore Studio: http://127.0.0.1:{port}/  (data: {data})");
try { app.Run(); }
catch (IOException e) when (e.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
{
    // Taken between the check and the start.
    Console.Error.WriteLine(PortInUse(port));
    return 1;
}

return 0;

static bool PortTaken(int port)
{
    try
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        listener.Stop();
        return false;
    }
    catch (System.Net.Sockets.SocketException) { return true; }
}

// Studio's API answers there (its catalog).
static async Task<bool> AnswersAsStudio(int port)
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var body = await http.GetStringAsync($"http://127.0.0.1:{port}/api/catalog");
        return body.Contains("\"components\"", StringComparison.Ordinal);
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
}

static string PortInUse(int port) => Lang.Console(
    $"ポート {port} は別のプログラムが使っています。別のポートで起動してください(例: .\\studio.ps1 --port 5310)。",
    $"Port {port} is used by another program. Start Studio on another port (.\\studio.ps1 --port 5310).");
