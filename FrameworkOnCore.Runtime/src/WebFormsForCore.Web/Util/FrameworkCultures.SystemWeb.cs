using System;
using System.Globalization;

namespace System.Web.Util
{
    // FrameworkOnCore: FrameworkCultures' members of System.Web's alone (the rest: FrameworkOnCore.Compat's
    // FrameworkCultures.cs in experiments/wf4c/shims, which this project links). The names: bin\frameworkoncore.culturenames.txt, which the converter writes (component
    // language-packs); without it EnglishName, or .NET's where a language pack's satellite is; the original server's names
    // and language packs from its culture profile (CultureOverlay).
    internal static partial class FrameworkCultures
    {
        // The original server's .NET Framework language packs (its culture profile); null: no profile.
        static string[] LanguagePacks => CultureOverlay.LanguagePacks;

        // CultureInfo.NativeName and EnglishName as the original server's Windows had them (its culture profile).
        static string NativeName(CultureInfo culture) => CultureOverlay.Name(culture, "NativeName") ?? culture.NativeName;
        static string EnglishName(CultureInfo culture) => CultureOverlay.Name(culture, "EnglishName") ?? culture.EnglishName;

        // FrameworkOnCore: a culture name .NET Framework refuses throws CultureNotFoundException, as .NET Framework (the
        // cultures System.Web makes: <globalization>, a page's Culture and UICulture, "auto" from Accept-Language). .NET
        // with ICU (Linux; Windows without NLS) makes a culture of nearly any name - Accept-Language "abcd, ja" was the
        // culture "abcd" with English data where .NET Framework went on to ja. With NLS (UseNls) the call as written.
        // FrameworkOnCore.Compat's FrameworkCultures.Create is the same, for the application's code.
        internal static void ThrowIfRefused(string name)
        {
            if (Nls || string.IsNullOrEmpty(name) || WindowsLocaleName(name)) return;
            // .NET Framework's names that Windows' grammar of a locale name does not take (of its 914: these two).
            if (name.Equals("zh-CHS", StringComparison.OrdinalIgnoreCase) || name.Equals("zh-CHT", StringComparison.OrdinalIgnoreCase)) return;
            throw new CultureNotFoundException("name", name, "Culture is not supported.");
        }
    }
}
