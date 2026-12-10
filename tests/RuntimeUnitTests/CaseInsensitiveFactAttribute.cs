namespace FrameworkOnCore.Runtime.Tests;

/// <summary>
/// A test of what holds where file names are found without regard to case: Windows, and Linux under casefs (libfoccase.so
/// preloaded, as the converted application's container runs it: tests/RuntimeUnitTests/casefs.sh, which the Linux runs
/// use). Skipped on Linux without it, where a name written in another case is another file.
/// </summary>
public sealed class CaseInsensitiveFactAttribute : FactAttribute
{
    public CaseInsensitiveFactAttribute()
    {
        if (!OperatingSystem.IsWindows() && !UnderCaseFs)
            Skip = "file names without regard to case: Windows, or Linux under casefs (LD_PRELOAD libfoccase.so)";
    }

    /// <summary>libfoccase.so preloaded into this process, with folders to apply to (its FOC_CASE_ROOTS).</summary>
    public static bool UnderCaseFs =>
        (Environment.GetEnvironmentVariable("LD_PRELOAD") ?? "").Contains("libfoccase.so", StringComparison.Ordinal)
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FOC_CASE_ROOTS"));
}
