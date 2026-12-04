using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

#if SYSTEM_WEB
namespace System.Web.Util
#else
namespace FrameworkOnCore
#endif
{
    // FrameworkOnCore: CultureInfo.DisplayName as .NET Framework's, and the culture names .NET Framework takes. This file is
    // compiled into both FrameworkOnCore.Compat (FrameworkOnCore.FrameworkCultures, public: the application's code, which
    // the converter rewrites to it) and FrameworkOnCore's System.Web (System.Web.Util.FrameworkCultures, internal: Page.Culture
    // and UICulture, <globalization>, Accept-Language; WebFormsForCore.Web links it from here, SYSTEM_WEB defined), so that
    // the two name and refuse cultures the same way. It is here, not in the runtime, because Compat is built from
    // experiments/wf4c/shims alone (a container builds a converted application with the shims and without the rest of the
    // repository). The class's accessibility, and what each has of its own (the culture profile's names and language packs:
    // LanguagePacks, NativeName, EnglishName; System.Web's ThrowIfRefused, Compat's Create), are in a partial file of each
    // (FrameworkCultures.Compat.cs here, WebFormsForCore.Web/Util/FrameworkCultures.SystemWeb.cs); the members here are
    // public, internal in System.Web by its class.
    static partial class FrameworkCultures
    {
        static readonly ConcurrentDictionary<string, bool> packs = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, Dictionary<string, string>> names;

        // The application's bin, where this assembly is (AppContext.BaseDirectory is the site's folder under FrameworkOnCore).
        static string Bin
        {
            get
            {
                var location = typeof(FrameworkCultures).Assembly.Location;
                return string.IsNullOrEmpty(location) ? AppContext.BaseDirectory : Path.GetDirectoryName(location);
            }
        }

        // bin\frameworkoncore.culturenames.txt (the converter's, from mscorlib and its language packs): a line a name, the
        // pack's culture (empty: English), the culture, its name.
        static Dictionary<string, Dictionary<string, string>> Names
        {
            get
            {
                if (names != null) return names;
                var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                var file = Path.Combine(Bin, "frameworkoncore.culturenames.txt");
                if (File.Exists(file))
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length != 3) continue;
                        if (!table.TryGetValue(parts[0], out var language)) table[parts[0]] = language = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        language[parts[1]] = parts[2];
                    }
                return names = table;
            }
        }

        /// <summary>CultureInfo.DisplayName as .NET Framework's.</summary>
        // As .NET Framework's CultureData.SLOCALIZEDDISPLAYNAME: mscorlib's name in the UI culture's language (its language
        // pack's, else English); a culture mscorlib does not name: a neutral one's language, a specific one's native name.
        public static string DisplayName(CultureInfo culture) =>
            // Once a culture's (by its name, and whether it takes the user's settings), as .NET Framework's CultureData kept
            // it: the UI culture of the request that asked first.
            displayNames.GetOrAdd((culture.UseUserOverride ? "*" : "") + culture.Name, _ => Localized(culture));

        static readonly ConcurrentDictionary<string, string> displayNames = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        static string Localized(CultureInfo culture)
        {
            // Without the names (FrameworkOnCore's translations, or none): the language pack's language as .NET names it, else English
            // (the original server's Windows' name from the culture profile: ICU's are "Chinese (Taiwan)" for "Chinese (Traditional, Taiwan)");
            // a culture Windows makes up (LCID 4096: xx-YY) as .NET Framework, by its native name.
            // The original server's (its culture profile): mscorlib's names in English, but the UI culture's own in its
            // language where the server has its language pack (IIS 10, LocaleProbe: with the UI culture ja-JP, ja-JP is
            // "日本語 (日本)" and fr-FR "French (France)"; with de-DE, no pack, "German (Germany)"). FrameworkOnCore's own
            // translations in bin are no such pack: they made every name the UI language's.
            if (Names.Count == 0)
            {
                if (culture.LCID == 4096 && !culture.IsNeutralCulture) return NativeName(culture);
                var ui = CultureInfo.CurrentUICulture;
                var languagePacks = LanguagePacks;
                if (languagePacks == null) return HasLanguagePack(ui) ? culture.DisplayName : EnglishName(culture);
                var pack = Array.Exists(languagePacks, p => ui.Name.Equals(p, StringComparison.OrdinalIgnoreCase) || ui.TwoLetterISOLanguageName.Equals(p, StringComparison.OrdinalIgnoreCase));
                // (the UI culture's language: UICulture "auto" of "ja" is the neutral ja, its ja-JP "日本語 (日本)")
                return pack && culture.TwoLetterISOLanguageName.Equals(ui.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase) ? NativeName(culture) : EnglishName(culture);
            }
            for (var ui = CultureInfo.CurrentUICulture; ui != null && ui.Name.Length > 0; ui = ui.Parent)
            {
                if (Names.TryGetValue(ui.Name, out var localized) && localized.TryGetValue(culture.Name, out var name)) return name;
                if (ui.Parent == null || ui.Parent.Name == ui.Name) break;
            }
            if (Names.TryGetValue("", out var english) && english.TryGetValue(culture.Name, out var englishName)) return englishName;
            return culture.IsNeutralCulture ? culture.DisplayName : NativeName(culture);
        }

        /// <summary>Whether .NET Framework's language pack of the culture's language is there (System.Web's satellite).</summary>
        public static bool HasLanguagePack(CultureInfo culture)
        {
            for (var c = culture; c != null && c.Name.Length > 0; c = c.Parent)
            {
                var name = c.Name;
                if (packs.GetOrAdd(name, n => File.Exists(Path.Combine(Bin, n, "System.Web.resources.dll")))) return true;
                if (c.Parent == null || c.Parent.Name == name) break;
            }
            return false;
        }

        // (Windows only: elsewhere the switch, which the converted project sets, does nothing.)
        static readonly bool Nls = OperatingSystem.IsWindows() && AppContext.TryGetSwitch("System.Globalization.UseNls", out var nls) && nls;

        /// <summary>
        /// Whether .NET Framework 4.8 on Windows 10 and later makes a culture of the name (Windows' locale names: a known one, or
        /// "Unknown Locale" for a well-formed one). Windows' grammar, as measured on Windows 11 with Windows PowerShell 5.1's
        /// new CultureInfo(name) (it is not RFC 5646's: en-ZZZ and en-1234 are refused, en-US-a and ja-JP-mac taken):
        /// a language of 2 or 3 letters (Auto, abcd, root, e1 and a are refused), or x- or i- and more; then a script of 4
        /// letters, then a region of 2 letters or 3 digits (en-Z, en-1, en-12, en-Latn-12, en-Latn-Latn refused), or in place
        /// of either a singleton (1 letter or digit) and more (en-x refused, en-x-a taken); after the region any subtags of 1 to
        /// 8 letters or digits. Every subtag non-empty (en-, en--US refused), only ASCII letters and digits; one '_' and a sort
        /// name after it (de-DE_phoneb; en_US_POSIX refused); shorter than 85 (LOCALE_NAME_MAX_LENGTH).
        /// </summary>
        public static bool WindowsLocaleName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length >= 85) return false;
            int sort = name.IndexOf('_');
            if (sort >= 0)
            {
                if (sort == name.Length - 1 || name.IndexOf('_', sort + 1) >= 0 || !Alphanumeric(name.Substring(sort + 1))) return false;
                name = name.Substring(0, sort);
            }
            var tags = name.Split('-');
            foreach (var tag in tags)
                if (tag.Length == 0 || tag.Length > 8 || !Alphanumeric(tag)) return false;
            string first = tags[0];
            if (first.Equals("x", StringComparison.OrdinalIgnoreCase) || first.Equals("i", StringComparison.OrdinalIgnoreCase)) return tags.Length > 1;
            if (first.Length < 2 || first.Length > 3 || !Letters(first)) return false;
            int i = 1;
            // The script, then the region; a singleton (an extension, private use) in place of either takes the rest.
            if (i < tags.Length && tags[i].Length == 4 && Letters(tags[i])) i++;
            if (i < tags.Length)
            {
                string tag = tags[i];
                if (tag.Length == 1) return i + 1 < tags.Length;
                if (!(tag.Length == 2 && Letters(tag) || tag.Length == 3 && Digits(tag))) return false;
            }
            return true;
        }

        static bool Alphanumeric(string text) { foreach (char c in text) if (!(c < 128 && char.IsLetterOrDigit(c))) return false; return true; }
        static bool Letters(string text) { foreach (char c in text) if (!(c < 128 && char.IsLetter(c))) return false; return true; }
        static bool Digits(string text) { foreach (char c in text) if (!(c >= '0' && c <= '9')) return false; return true; }
    }
}
