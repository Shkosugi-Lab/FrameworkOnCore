namespace FrameworkOnCore.Converter;

/// <summary>
/// The old-style (.NET Framework) projects as MSBuild itself evaluates them for the configuration and platform built
/// (MSBuildEvaluation: their properties' final values, their items with their conditions applied, those of Choose and of
/// imported files): each project's once, given to the code that reads it (no project "of the moment": that was shared,
/// and a project converted in the middle of another's left its own in its place: DNN's source generator lost its
/// Analyzer metadata).
/// The projects were read by hand where MSBuild could not read one (MSBuildCondition: approximately; no conversion ever
/// needed it, the corpora's and the real applications'). Now such a project is refused, with MSBuild's reason: the
/// original build, MSBuild's too, does not build it either.
/// </summary>
public sealed class Conditions(string configuration, string platform, Report report)
{
    public string Configuration { get; } = configuration;
    public string Platform { get; } = platform;

    readonly Dictionary<string, FrameworkOnCore.Analysis.EvaluatedProject> read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The project as MSBuild evaluates it; an exception (the conversion stops) when MSBuild cannot read it.</summary>
    public FrameworkOnCore.Analysis.EvaluatedProject Of(string projectPath, string solutionDirectory, string subject)
    {
        if (read.TryGetValue(projectPath, out var known)) return known;
        var evaluated = FrameworkOnCore.Analysis.MSBuildEvaluation.Evaluate(projectPath, Configuration, Platform, solutionDirectory, out var why);
        if (evaluated == null)
        {
            report.Add(Report.Kind.Error, subject, $"MSBuild does not read the project: {why}");
            throw new InvalidDataException($"{projectPath}: MSBuild does not read the project ({why}). The converter reads a project as MSBuild does; the original's build does not build it either");
        }
        return read[projectPath] = evaluated;
    }
}
