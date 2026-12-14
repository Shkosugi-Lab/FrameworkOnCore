using System.Text.Json;

namespace FrameworkOnCore.Analysis;

/// <summary>
/// The components (catalog/components.json): which APIs the user chooses for together, and what is known of them on .NET
/// that .NET's attributes do not say (Encoding.Default works differently; BinaryFormatter throws).
/// </summary>
public sealed class Catalog
{
    /// <param name="Note">What it is and what the conversion does with it, in plain words (Studio's page: for whoever
    /// decides the migration, not only developers).</param>
    /// <param name="Detail">The same for developers: the APIs, the converter's replacements, .NET's behavior (the analysis'
    /// report).</param>
    /// <param name="Todo">What the application's developers have to do themselves where the conversion does not make it
    /// work (on Linux), in plain words (Studio's page).</param>
    public sealed record Component(string Id, string Title, ApiStatus? Status, bool Force, string? Note,
        IReadOnlyList<string> Assemblies, IReadOnlyList<string> Namespaces, IReadOnlyList<string> Types, IReadOnlyList<string> Members,
        bool DelegateAsync, string? Detail = null, string? Todo = null)
    {
        /// <summary>The diagnostics of FrameworkOnCore.BehaviorAnalyzers (FOC1101 ...) whose findings are its (ApiKey.Pattern).</summary>
        public IReadOnlyList<string> Diagnostics { get; init; } = [];
    }

    public int Version { get; }
    public IReadOnlyList<Component> Components { get; }
    /// <summary>.NET's obsoletions (SYSLIB) whose members throw: diagnostic id -> what.</summary>
    public IReadOnlyDictionary<string, string> ThrowingObsoletions { get; }
    /// <summary>The analysis' own notes of an API (key -> text): "callReplaced", a DLL's call the converter replaces.</summary>
    public IReadOnlyDictionary<string, string> Notes { get; private init; } = new Dictionary<string, string>();
    /// <summary>The application's choices that are no API's (file names' case on Linux).</summary>
    public IReadOnlyList<Setting> Settings { get; }
    /// <summary>
    /// What each diagnostic of FrameworkOnCore.BehaviorAnalyzers finds, in plain words (a finding's name, as an API's:
    /// "例外のメッセージを決まった文と比べる"): diagnostic id -> name.
    /// </summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; private init; } = new Dictionary<string, string>();
    /// <summary>
    /// What becomes of a third-party library after the conversion, as tried (experiments/wf4c/THIRD-PARTY.md): its
    /// assembly's name (a name ending in '*': the names it starts) -> the text.
    /// </summary>
    public IReadOnlyDictionary<string, string> Libraries { get; private init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly IReadOnlyDictionary<string, IReadOnlyList<ComponentOption>> options;
    readonly ComponentOption none;

    Catalog(int version, IReadOnlyList<Component> components, IReadOnlyDictionary<string, string> throwing,
        IReadOnlyDictionary<string, IReadOnlyList<ComponentOption>> options, ComponentOption none, IReadOnlyList<Setting> settings) =>
        (Version, Components, ThrowingObsoletions, this.options, this.none, Settings) = (version, components, throwing, options, none, settings);

    /// <summary>What the user can choose for a component: its options, or "none" alone (what the conversion does without one).</summary>
    public IReadOnlyList<ComponentOption> OptionsOf(string component) => options.TryGetValue(component, out var list) ? list : [none with { Default = true }];

    /// <summary>The option a component has when the user chose none.</summary>
    public ComponentOption DefaultOf(string component) => OptionsOf(component).FirstOrDefault(o => o.Default) ?? OptionsOf(component)[0];

    /// <summary>Whether a component is the catalog's (not an assembly's own, "fw:System.Xml").</summary>
    public bool Knows(string component) => Components.Any(c => c.Id == component) || options.ContainsKey(component);

    public static Catalog Load(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        static IReadOnlyList<string> List(JsonElement match, string name) =>
            match.TryGetProperty(name, out var list) ? list.EnumerateArray().Select(e => e.GetString()!).ToList() : [];
        var components = root.GetProperty("components").EnumerateArray().Select(c =>
        {
            var match = c.GetProperty("match");
            return new Component(
                c.GetProperty("id").GetString()!, c.GetProperty("title").GetString()!,
                c.TryGetProperty("status", out var status) ? Enum.Parse<ApiStatus>(status.GetString()!) : null,
                c.TryGetProperty("force", out var force) && force.GetBoolean(),
                c.TryGetProperty("note", out var note) ? note.GetString() : null,
                List(match, "assemblies"), List(match, "namespaces"), List(match, "types"), List(match, "members"),
                match.TryGetProperty("delegateAsync", out var delegates) && delegates.GetBoolean(),
                c.TryGetProperty("detail", out var detail) ? detail.GetString() : null,
                c.TryGetProperty("todo", out var todo) ? todo.GetString() : null)
            {
                Diagnostics = List(match, "diagnostics"),
            };
        }).ToList();
        var throwing = root.GetProperty("throwingObsoletions").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var notes = root.TryGetProperty("notes", out var n) ? n.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!) : new Dictionary<string, string>();
        static ComponentOption Option(JsonElement o) => new(o.GetProperty("id").GetString()!, o.GetProperty("title").GetString()!,
            o.TryGetProperty("description", out var d) ? d.GetString() : null,
            o.TryGetProperty("default", out var isDefault) && isDefault.GetBoolean(), o.TryGetProperty("planned", out var planned) && planned.GetBoolean(),
            o.TryGetProperty("detail", out var detail) ? detail.GetString() : null,
            o.TryGetProperty("windowsOnly", out var windowsOnly) && windowsOnly.GetBoolean());
        var options = root.TryGetProperty("options", out var o) ? o.EnumerateObject().ToDictionary(p => p.Name, p => (IReadOnlyList<ComponentOption>)p.Value.EnumerateArray().Select(Option).ToList()) : [];
        var settings = root.TryGetProperty("settings", out var s)
            ? s.EnumerateArray().Select(e => new Setting(e.GetProperty("id").GetString()!, e.GetProperty("title").GetString()!, e.GetProperty("options").EnumerateArray().Select(Option).ToList())
            {
                Languages = e.TryGetProperty("languages", out var languages)
                    ? languages.EnumerateArray().Select(l => new SettingLanguage(l.GetProperty("id").GetString()!, l.GetProperty("title").GetString()!,
                        l.TryGetProperty("translated", out var translated) && translated.GetBoolean())).ToList()
                    : [],
            }).ToList()
            : [];
        return new Catalog(root.GetProperty("version").GetInt32(), components, throwing, options, Option(root.GetProperty("noneOption")), settings)
        {
            Diagnostics = Names(root),
            Notes = notes,
            Libraries = root.TryGetProperty("libraries", out var l)
                ? l.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>The catalog's text of a third-party library (its assembly's name, else the longest name with '*' it starts with); null: none.</summary>
    public string? LibraryNote(string assembly)
    {
        if (Libraries.TryGetValue(assembly, out var note)) return note;
        return Libraries.Where(p => p.Key.EndsWith('*') && assembly.StartsWith(p.Key[..^1], StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Key.Length).Select(p => p.Value).FirstOrDefault();
    }

    // "diagnostics": { "FOC1101": "...", ... }.
    static Dictionary<string, string> Names(JsonElement root) =>
        root.TryGetProperty("diagnostics", out var names) ? names.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal) : new(StringComparer.Ordinal);

    /// <summary>The catalog this assembly has.</summary>
    public static Catalog Default()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("components.json")!;
        return Load(stream);
    }

    /// <summary>
    /// The catalog with its texts in English (titles, notes, descriptions; components.json has them in Japanese), from
    /// components.en.json: the same ids, options and matches. A text it has not got stays as it is.
    /// </summary>
    public Catalog InEnglish()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("components.en.json")!;
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var en = document.RootElement;
        static string? Text(JsonElement e, params string[] path)
        {
            foreach (var name in path)
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return null;
            return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        }
        ComponentOption Option(ComponentOption o, JsonElement texts) =>
            o with { Title = Text(texts, o.Id, "title") ?? o.Title, Description = Text(texts, o.Id, "description") ?? o.Description, Detail = Text(texts, o.Id, "detail") ?? o.Detail };
        var noneTexts = en.TryGetProperty("noneOption", out var n) ? n : default;
        var englishNone = none with { Title = Text(noneTexts, "title") ?? none.Title, Description = Text(noneTexts, "description") ?? none.Description, Detail = Text(noneTexts, "detail") ?? none.Detail };
        var optionTexts = en.TryGetProperty("options", out var ot) ? ot : default;
        var englishOptions = options.ToDictionary(p => p.Key, p => (IReadOnlyList<ComponentOption>)p.Value
            .Select(o => o.Id == "none" && Text(optionTexts, p.Key, o.Id, "title") == null ? o with { Title = englishNone.Title, Description = englishNone.Description, Detail = englishNone.Detail } : o)
            .Select(o => optionTexts.ValueKind == JsonValueKind.Object && optionTexts.TryGetProperty(p.Key, out var texts) ? Option(o, texts) : o).ToList());
        var settingTexts = en.TryGetProperty("settings", out var st) ? st : default;
        var englishSettings = Settings.Select(s => s with
        {
            Title = Text(settingTexts, s.Id, "title") ?? s.Title,
            Options = s.Options.Select(o => settingTexts.ValueKind == JsonValueKind.Object && settingTexts.TryGetProperty(s.Id, out var se) && se.TryGetProperty("options", out var so) ? Option(o, so) : o).ToList(),
            Languages = s.Languages.Select(l => l with { Title = Text(settingTexts, s.Id, "languages", l.Id) ?? l.Title }).ToList(),
        }).ToList();
        var componentTexts = en.TryGetProperty("components", out var ct) ? ct : default;
        var englishComponents = Components.Select(c => c with { Title = Text(componentTexts, c.Id, "title") ?? c.Title, Note = Text(componentTexts, c.Id, "note") ?? c.Note, Detail = Text(componentTexts, c.Id, "detail") ?? c.Detail, Todo = Text(componentTexts, c.Id, "todo") ?? c.Todo }).ToList();
        var englishNames = Names(en);
        // (each text English where components.en.json has it: the throwing obsoletions' and the notes' were Japanese on an English page)
        Dictionary<string, string> English(IReadOnlyDictionary<string, string> texts, string section) =>
            texts.ToDictionary(p => p.Key, p => Text(en, section, p.Key) ?? p.Value, StringComparer.Ordinal);
        return new Catalog(Version, englishComponents, English(ThrowingObsoletions, "throwingObsoletions"), englishOptions, englishNone, englishSettings)
        {
            Notes = English(Notes, "notes"),
            Libraries = Libraries.ToDictionary(p => p.Key, p => Text(en, "libraries", p.Key) ?? p.Value, StringComparer.OrdinalIgnoreCase),
            Diagnostics = Diagnostics.ToDictionary(p => p.Key, p => englishNames.TryGetValue(p.Key, out var name) ? name : p.Value, StringComparer.Ordinal),
        };
    }

    /// <summary>The component of an API: the first that matches, or its assembly's ("fw:System.Xml").</summary>
    public (string Id, string Title, Component? Component) ComponentOf(ApiKey api)
    {
        foreach (var c in Components)
        {
            if (Matches(c, api)) return (c.Id, c.Title, c);
        }
        return ("fw:" + api.Assembly, api.Assembly, null);
    }

    static bool Matches(Component c, ApiKey api)
    {
        if (api.Pattern != null) return c.Diagnostics.Contains(api.Pattern, StringComparer.Ordinal);
        if (c.DelegateAsync && (api.Id == ApiKey.DelegateBeginInvoke.Id || api.Id == ApiKey.DelegateEndInvoke.Id)) return true;
        if (c.Assemblies.Contains(api.Assembly, StringComparer.OrdinalIgnoreCase)) return true;
        if (c.Namespaces.Any(n => api.Namespace == n || api.Namespace.StartsWith(n + ".", StringComparison.Ordinal))) return true;
        if (c.Types.Contains(api.Type, StringComparer.Ordinal)) return true;
        if (api.Member != null && c.Members.Any(m => m == api.Type + "." + api.Member || m == api.Id)) return true;
        return false;
    }
}

/// <summary>An option of a component (or a setting): what the conversion does with it (Description: in plain words, for
/// Studio's page; Detail: for developers, the analysis' report). Planned: not there yet. WindowsOnly: what it does works on
/// Windows only (on Linux the application still fails there).</summary>
public sealed record ComponentOption(string Id, string Title, string? Description, bool Default, bool Planned, string? Detail = null, bool WindowsOnly = false);

/// <summary>
/// A choice of the application's that is no API's (file names' case on Linux), with its options. One with languages (the
/// language packs') is the languages chosen ("en,ja,de"), its option the default (the original server's).
/// </summary>
public sealed record Setting(string Id, string Title, IReadOnlyList<ComponentOption> Options)
{
    public ComponentOption DefaultOption => Options.FirstOrDefault(o => o.Default) ?? Options[0];
    public IReadOnlyList<SettingLanguage> Languages { get; init; } = [];
    /// <summary>The languages its default option stands for where they are known (Studio: this machine's language packs).</summary>
    public IReadOnlyList<string> DefaultLanguages { get; init; } = [];

    /// <summary>The languages a value names ("ja,de"), or null when it is one of the options.</summary>
    public IReadOnlyList<string>? LanguagesOf(string value) =>
        Languages.Count == 0 || Options.Any(o => o.Id == value) ? null
            : value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

/// <summary>A language a setting lists: its culture name (ja, zh-Hans), its name, whether FrameworkOnCore has a translation in it.</summary>
public sealed record SettingLanguage(string Id, string Title, bool Translated);

/// <summary>
/// An API, by its documentation id, with what the catalog matches it by: its type's full name without generic arity
/// (System.Collections.Generic.List), its member's name (Add, #ctor; null for a type).
/// </summary>
public sealed record ApiKey(string Id, string Assembly, string Namespace, string Type, string? Member)
{
    /// <summary>A delegate's BeginInvoke / EndInvoke: a method of the application's delegate type, the runtime's (not an API of .NET).</summary>
    public static readonly ApiKey DelegateBeginInvoke = new("M:System.Delegate.BeginInvoke", "mscorlib", "System", "System.Delegate", "BeginInvoke");
    public static readonly ApiKey DelegateEndInvoke = new("M:System.Delegate.EndInvoke", "mscorlib", "System", "System.Delegate", "EndInvoke");

    /// <summary>
    /// A diagnostic of FrameworkOnCore.BehaviorAnalyzers (FOC1101): its findings, where the code depends on what .NET does
    /// otherwise, counted as one API ("!:FOC1101", kind Pattern) of the component that lists it (match.diagnostics), under the
    /// assembly and namespace of the API it is about (mscorlib, System).
    /// </summary>
    public static ApiKey ForPattern(string diagnostic, string assembly, string @namespace) =>
        new("!:" + diagnostic, assembly, @namespace, "!" + diagnostic, null) { Pattern = diagnostic };

    /// <summary>The diagnostic this key is the findings of (ForPattern), or null for an API.</summary>
    public string? Pattern { get; init; }

    /// <summary>The key of a documentation id; the namespace when it is not known (from metadata): the type's without its last name.</summary>
    public static ApiKey From(string id, string assembly, string? @namespace = null)
    {
        var body = id.Substring(2);
        var parameters = body.IndexOf('(');
        if (parameters >= 0) body = body.Substring(0, parameters);
        var returnType = body.IndexOf('~');
        if (returnType >= 0) body = body.Substring(0, returnType);
        string type;
        string? member = null;
        if (id[0] == 'T') type = body;
        else
        {
            var dot = body.LastIndexOf('.');
            type = body.Substring(0, dot);
            member = body.Substring(dot + 1);
            var genericMethod = member.IndexOf("``", StringComparison.Ordinal);
            if (genericMethod >= 0) member = member.Substring(0, genericMethod);
        }
        type = WithoutArity(type);
        return new ApiKey(id, assembly, @namespace ?? (type.LastIndexOf('.') is var last and > 0 ? type.Substring(0, last) : ""), type, member);
    }

    // List`1 -> List; Dictionary`2.KeyCollection -> Dictionary.KeyCollection.
    static string WithoutArity(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"`\d+", "");
}
