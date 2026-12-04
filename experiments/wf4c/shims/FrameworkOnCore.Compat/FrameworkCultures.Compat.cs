using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FrameworkOnCore
{
    /// <summary>
    /// CultureInfo.DisplayName as .NET Framework's: mscorlib's names ("Chinese (Simplified, PRC)"; .NET: Windows'
    /// "Chinese (Simplified, Mainland China)") in the UI culture's language when .NET Framework's language pack for it was
    /// installed ("ドイツ語 (ドイツ)"), else in English ("German (Germany)"). .NET's on Windows is in the language of Windows'
    /// UI whatever the UI culture, on Linux ICU's in the UI culture's. The names: bin\frameworkoncore.culturenames.txt, which
    /// the converter writes from mscorlib and the language packs (component language-packs); FrameworkOnCore's System.Web
    /// has the same (Page.Culture): FrameworkCultures.cs, compiled into both, has what the two share; here what Compat has
    /// of its own.
    /// </summary>
    public static partial class FrameworkCultures
    {
        /// <summary>
        /// new CultureInfo(name) as .NET Framework's: a name it does not know throws CultureNotFoundException. On Linux .NET
        /// (ICU) makes a culture of any well-formed name: new CultureInfo("Auto") is a culture "auto" with English data, where
        /// .NET Framework threw - and the application's fallback in its catch did not happen (BlogEngine.NET's admin pages,
        /// whose culture setting is "Auto", were in English instead of the server's language). Elsewhere than Windows a name is
        /// refused, as .NET Framework on Windows 10 and later refuses it, when Windows' grammar of a locale name does not take it
        /// (<see cref="WindowsLocaleName"/>); a name it takes that Windows has no data for is made (xx-YY, en-Latn-US: "Unknown
        /// Locale" on .NET Framework), as ICU makes it.
        /// With NLS (UseNls, as the converted application runs on Windows) the call as written. The converter rewrites the calls (platformReplacements).
        /// </summary>
        public static CultureInfo Create(string name)
        {
            Known(name);
            return new CultureInfo(name);
        }

        /// <summary>new CultureInfo(name, useUserOverride), as <see cref="Create(string)"/>.</summary>
        public static CultureInfo Create(string name, bool useUserOverride)
        {
            Known(name);
            return new CultureInfo(name, useUserOverride);
        }

        /// <summary>CultureInfo.GetCultureInfo(name), as <see cref="Create(string)"/>.</summary>
        public static CultureInfo GetCultureInfo(string name)
        {
            Known(name);
            return CultureInfo.GetCultureInfo(name);
        }

        /// <summary>CultureInfo.GetCultureInfo(name, altName), as <see cref="Create(string)"/>.</summary>
        public static CultureInfo GetCultureInfo(string name, string altName)
        {
            Known(name);
            return CultureInfo.GetCultureInfo(name, altName);
        }

        /// <summary>CultureInfo.CreateSpecificCulture(name), as <see cref="Create(string)"/>.</summary>
        public static CultureInfo CreateSpecificCulture(string name)
        {
            Known(name);
            return CultureInfo.CreateSpecificCulture(name);
        }

        // Throws CultureNotFoundException for a name .NET Framework refuses; null and the invariant culture's "" are left to the
        // call (ArgumentNullException, the invariant culture).
        static void Known(string name)
        {
            // NLS (Windows' culture data, UseNls: the converted application's on Windows) throws as .NET Framework itself.
            if (Nls || string.IsNullOrEmpty(name) || frameworkNames.Contains(name) || WindowsLocaleName(name)) return;
            // .NET's own exception (its message) when ICU has no such culture; else (an ICU culture Windows refuses: zh-yue) ours.
            CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            throw new CultureNotFoundException(nameof(name), name, "Culture is not supported.");
        }

        /// <summary>
        /// CultureInfo.Parent as .NET Framework's: the Chinese cultures' parents by their old names, zh-CN (zh-SG) -> zh-CHS and
        /// zh-TW (zh-HK, zh-MO) -> zh-CHT, whose parents are zh-Hans and zh-Hant; .NET's skip them (zh-CN -> zh-Hans).
        /// </summary>
        public static CultureInfo Parent(CultureInfo culture)
        {
            switch (culture.Name.ToLowerInvariant())
            {
                case "zh-cn": case "zh-sg": return CultureInfo.GetCultureInfo("zh-CHS");
                case "zh-tw": case "zh-hk": case "zh-mo": return CultureInfo.GetCultureInfo("zh-CHT");
                // (ICU's parents of the old names are not these)
                case "zh-chs": return CultureInfo.GetCultureInfo("zh-Hans");
                case "zh-cht": return CultureInfo.GetCultureInfo("zh-Hant");
                default: return culture.Parent;
            }
        }
        /// <summary>CultureInfo.EnglishName as the original server's Windows had it (ICU's: "Chinese (Taiwan)" for "Chinese (Traditional, Taiwan)").</summary>
        public static string EnglishName(CultureInfo culture) => ProfileName(culture, "EnglishName") ?? culture.EnglishName;

        /// <summary>CultureInfo.NativeName as the original server's Windows had it (ICU's: "中文（台灣）" for "中文(台灣)").</summary>
        public static string NativeName(CultureInfo culture) => ProfileName(culture, "NativeName") ?? culture.NativeName;

        static Dictionary<string, Dictionary<string, string>> profileNames;
        static string[] profilePacks;   // the profile's LanguagePacks (the original server's .NET Framework language packs); null: no profile

        // App_Data\culture-profile.json (capture-culture.ps1, which the converter places): its cultures' names.
        static string ProfileName(CultureInfo culture, string property)
        {
            if (profileNames == null)
            {
                var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Bin.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) })
                {
                    var file = root == null ? null : Path.Combine(root, "App_Data", "culture-profile.json");
                    if (file == null || !File.Exists(file)) continue;
                    try
                    {
                        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                        if (document.RootElement.TryGetProperty("LanguagePacks", out var packs) && packs.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            var list = new List<string>();
                            foreach (var p in packs.EnumerateArray()) if (p.ValueKind == System.Text.Json.JsonValueKind.String) list.Add(p.GetString());
                            profilePacks = list.ToArray();
                        }
                        if (document.RootElement.TryGetProperty("Cultures", out var cultures))
                            foreach (var c in cultures.EnumerateObject())
                            {
                                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                                foreach (var name in new[] { "EnglishName", "NativeName" })
                                    if (c.Value.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String) names[name] = value.GetString();
                                table[c.Name] = names;
                            }
                    }
                    catch (Exception e) when (e is IOException || e is System.Text.Json.JsonException || e is UnauthorizedAccessException) { }
                    break;
                }
                profileNames = table;
            }
            return profileNames.TryGetValue(culture.Name, out var found) && found.TryGetValue(property, out var text) ? text : null;
        }
        // The original server's .NET Framework language packs (its culture profile, read with its names); null: no profile.
        static string[] LanguagePacks
        {
            get
            {
                _ = ProfileName(CultureInfo.InvariantCulture, "EnglishName");
                return profilePacks;
            }
        }
    }
}
