using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Asks MSBuild for a trusted project. For any other one, or when MSBuild fails, it lists the project folder.</summary>
public sealed class ProjectLoader : IProjectLoader
{
    private static readonly Regex _frameworkName = new(@"\A[A-Za-z0-9.\-]+\z", RegexOptions.CultureInvariant);

    private static readonly string[] _featureItems = ["None", "Content", "EmbeddedResource", "AdditionalFiles"];

    private readonly IMsBuildEvaluator evaluator;

    /// <summary>Uses the <c>dotnet</c> program that runs this process.</summary>
    public ProjectLoader()
        : this(new DotnetEvaluator(DotnetProgram.Current, TimeSpan.FromMinutes(1)))
    {
    }

    internal ProjectLoader(IMsBuildEvaluator evaluator) => this.evaluator = evaluator;

    public async Task<ProjectSources> LoadAsync(string projectFile, bool isTrusted, CancellationToken cancellationToken)
    {
        ProjectSources? evaluated = isTrusted
            ? await EvaluateAsync(projectFile, cancellationToken).ConfigureAwait(false)
            : null;
        return evaluated ?? FolderProjectReader.Read(projectFile, cancellationToken);
    }

    private static IEnumerable<JsonElement> Items(JsonElement project, string kind) =>
        project.GetProperty("Items").TryGetProperty(kind, out JsonElement items) ? items.EnumerateArray() : [];

    private static string Property(JsonElement project, string name) =>
        project.GetProperty("Properties").GetProperty(name).GetString()!;

    private static string Metadata(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) ? value.GetString()! : string.Empty;

    private static bool IsTrue(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(string value) => value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>The list comes from the project, so a name that could add another MSBuild property is not used.</summary>
    private static string[] Frameworks(JsonElement project) =>
    [
        .. Property(project, "TargetFrameworks")
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(name => _frameworkName.IsMatch(name))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    private static bool UsesTalosStep(JsonElement project) =>
        new[] { "PackageReference", "ProjectReference", "Reference" }
            .SelectMany(kind => Items(project, kind))
            .Any(item => Metadata(item, "Filename").StartsWith("TalosStep", StringComparison.OrdinalIgnoreCase));

    private static string GlobalUsing(JsonElement item)
    {
        string name = Metadata(item, "Identity");
        string alias = Metadata(item, "Alias");
        return IsTrue(Metadata(item, "Static")) ? "static " + name
            : alias.Length > 0 ? $"{alias} = {name}"
            : name;
    }

    private async Task<ProjectSources?> EvaluateAsync(string projectFile, CancellationToken cancellationToken)
    {
        if (await evaluator.EvaluateAsync(projectFile, null, cancellationToken).ConfigureAwait(false) is not { } project)
        {
            return null;
        }

        string[] frameworks = Frameworks(project);
        if (frameworks.Length == 0)
        {
            (ProjectTarget target, IEnumerable<string> features) =
                await ReadTargetAsync(projectFile, project, cancellationToken).ConfigureAwait(false);
            return new ProjectSources(projectFile, false, [target], [.. features]);
        }

        List<ProjectTarget> targets = [];
        HashSet<string> allFeatures = new(ProjectPaths.Comparer);
        foreach (string framework in frameworks)
        {
            if (await evaluator.EvaluateAsync(projectFile, framework, cancellationToken).ConfigureAwait(false) is not { } specific)
            {
                return null;
            }

            (ProjectTarget target, IEnumerable<string> features) =
                await ReadTargetAsync(projectFile, specific, cancellationToken).ConfigureAwait(false);
            targets.Add(target);
            allFeatures.UnionWith(features);
        }

        return new ProjectSources(projectFile, false, [.. targets], [.. allFeatures]);
    }

    private async Task<(ProjectTarget Target, IEnumerable<string> Features)> ReadTargetAsync(
        string projectFile, JsonElement project, CancellationToken cancellationToken)
    {
        string framework = Property(project, "TargetFramework");
        HashSet<string> sources = new(ProjectPaths.Comparer);
        HashSet<string> usings = [];
        Dictionary<string, JsonElement> visited = new(ProjectPaths.Comparer) { [projectFile] = project };
        Queue<string> pending = new([projectFile]);
        while (pending.TryDequeue(out string? current))
        {
            JsonElement evaluated = visited[current];
            sources.UnionWith(Items(evaluated, "Compile")
                .Select(item => Metadata(item, "FullPath"))
                .Where(path => ProjectPaths.HasExtension(path, ".cs") && !ProjectPaths.IsOutput(current, path)));
            usings.UnionWith(Items(evaluated, "Using").Select(GlobalUsing));
            foreach (string reference in ReferencedProjects(evaluated).Where(path => !visited.ContainsKey(path)).ToArray())
            {
                // A reference that cannot be evaluated only leaves its definitions unknown.
                if (await EvaluateReferenceAsync(reference, framework, cancellationToken).ConfigureAwait(false) is { } other)
                {
                    visited.Add(reference, other);
                    pending.Enqueue(reference);
                }
            }
        }

        ProjectTarget target = new(
            framework,
            [.. sources],
            PackageAssemblies.Read(Property(project, "ProjectAssetsFile"), framework),
            [
                .. Property(project, "DefineConstants").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                .. FrameworkSymbols.For(framework),
            ],
            [.. usings]);
        return (target, _featureItems
            .SelectMany(kind => Items(project, kind))
            .Select(item => Metadata(item, "FullPath"))
            .Where(path => ProjectPaths.HasExtension(path, ".feature") && !ProjectPaths.IsOutput(projectFile, path))
            .Distinct(ProjectPaths.Comparer));
    }

    /// <summary>TalosStep.Gherkin itself is left out, because it is always available as an assembly.</summary>
    private static IEnumerable<string> ReferencedProjects(JsonElement project) => Items(project, "ProjectReference")
        .Where(item => !IsFalse(Metadata(item, "ReferenceOutputAssembly")) && Metadata(item, "Filename") != "TalosStep.Gherkin")
        .Select(item => Metadata(item, "FullPath"))
        .Distinct(ProjectPaths.Comparer);

    /// <summary>Returns null for a project that does not use TalosStep, because it cannot hold definitions.</summary>
    private async Task<JsonElement?> EvaluateReferenceAsync(string projectFile, string framework, CancellationToken cancellationToken)
    {
        JsonElement? project = await evaluator.EvaluateAsync(projectFile, null, cancellationToken).ConfigureAwait(false);
        if (project is not { } evaluated)
        {
            return null;
        }

        string[] frameworks = Frameworks(evaluated);
        if (frameworks.Length > 0)
        {
            string chosen = frameworks.FirstOrDefault(name => name.Equals(framework, StringComparison.OrdinalIgnoreCase), frameworks[0]);
            project = await evaluator.EvaluateAsync(projectFile, chosen, cancellationToken).ConfigureAwait(false);
        }

        return project is { } result && UsesTalosStep(result) ? result : null;
    }
}
