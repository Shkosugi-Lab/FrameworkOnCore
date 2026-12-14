using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace FrameworkOnCore
{
    /// <summary>
    /// A time zone's names as .NET Framework gave them (the converter rewrites TimeZoneInfo.DisplayName, StandardName and
    /// DaylightName to these). On Windows .NET Framework read them from the time zone's MUI resource (tzres.dll) found for
    /// the process's preferred UI languages (GetFileMUIPath, MUI_PREFERRED_UI_LANGUAGES: IIS's application pool identity's,
    /// Windows' default UI language), whatever the thread's UI culture (the page's uiCulture); .NET reads them in
    /// CurrentUICulture's language when the TimeZoneInfo is made, and keeps them, so a zone made first on a request of
    /// another UI culture keeps that language's names among the others'. The language here is Windows' default UI
    /// language (BlogEngine's settings on IIS 10 of a Japanese Windows: the zones in Japanese, its pages en-US). On Linux the
    /// zones are IANA's, with ICU's names: .NET's, as they are.
    /// </summary>
    public static class FrameworkTimeZones
    {
        public static string DisplayName(TimeZoneInfo zone) => Name(zone, "MUI_Display", "Display") ?? zone.DisplayName;

        public static string StandardName(TimeZoneInfo zone) => Name(zone, "MUI_Std", "Std") ?? zone.StandardName;

        public static string DaylightName(TimeZoneInfo zone) => Name(zone, "MUI_Dlt", "Dlt") ?? zone.DaylightName;

        const string ZonesKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Time Zones";

        static readonly ConcurrentDictionary<(string, string), string> names = new ConcurrentDictionary<(string, string), string>();

        // The registry's zone's name (null: not one of Windows' zones, or not Windows): its MUI resource in the language,
        // else the registry's own value, as .NET Framework's TimeZoneInfo took them (TryGetLocalizedNameByMuiNativeResource,
        // then the value).
        static string Name(TimeZoneInfo zone, string muiValue, string plainValue)
        {
            if (zone == null) throw new NullReferenceException();
            if (!OperatingSystem.IsWindows()) return null;
            return names.GetOrAdd((zone.Id, muiValue), key =>
            {
                try
                {
                    using (RegistryKey zoneKey = Registry.LocalMachine.OpenSubKey(ZonesKey + "\\" + key.Item1))
                    {
                        if (zoneKey == null) return null;
                        string loaded = LoadMui(zoneKey.GetValue(muiValue) as string);
                        return !string.IsNullOrEmpty(loaded) ? loaded : zoneKey.GetValue(plainValue) as string;
                    }
                }
                catch (Exception e) when (e is System.Security.SecurityException || e is UnauthorizedAccessException || e is IOException)
                {
                    return null;
                }
            });
        }

        // The language of the names: Windows' default UI language (an application pool identity's), as IIS ran it.
        static readonly Lazy<string> language = new Lazy<string>(() =>
        {
            try { return CultureInfo.GetCultureInfo(GetSystemDefaultUILanguage()).Name; }
            catch (CultureNotFoundException) { return null; }
        });

        // "@tzres.dll,-3440": the string of that id in the language's MUI file of the DLL (System32\<language>\tzres.dll.mui).
        static string LoadMui(string resource)
        {
            if (string.IsNullOrEmpty(resource) || !resource.StartsWith("@", StringComparison.Ordinal) || language.Value == null) return null;
            int comma = resource.LastIndexOf(',');
            if (comma < 0 || !int.TryParse(resource.Substring(comma + 1).TrimStart('-'), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return null;
            string dll = Path.GetFileName(resource.Substring(1, comma - 1));
            string mui = Path.Combine(Environment.SystemDirectory, language.Value, dll + ".mui");
            if (!File.Exists(mui)) return null;
            IntPtr module = LoadLibraryEx(mui, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
            if (module == IntPtr.Zero) return null;
            try
            {
                var buffer = new StringBuilder(512);
                int length = LoadString(module, id, buffer, buffer.Capacity);
                return length > 0 ? buffer.ToString(0, length) : null;
            }
            finally
            {
                FreeLibrary(module);
            }
        }

        const uint LOAD_LIBRARY_AS_DATAFILE = 0x2, LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LoadLibraryExW")]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll")]
        static extern bool FreeLibrary(IntPtr module);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadStringW")]
        static extern int LoadString(IntPtr module, int id, StringBuilder buffer, int size);

        [DllImport("kernel32.dll")]
        static extern ushort GetSystemDefaultUILanguage();
    }
}
