using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>Definitions to add to one file.</summary>
/// <param name="Style">How they name their steps.</param>
/// <param name="Count">The number of definitions.</param>
/// <param name="Change">The new code.</param>
public sealed record StepGeneration(DefinitionStyle Style, int Count, FileChange Change);

/// <summary>Creates definitions for steps that have none.</summary>
public sealed class StepGenerator(IStepMatcher matcher)
{
    /// <summary>
    /// Returns the code for the missing steps, or null when there is nothing to generate or no safe place for it.
    /// </summary>
    /// <param name="project">The project of the feature.</param>
    /// <param name="document">The feature.</param>
    /// <param name="line">The line of one step, from 1, or null for the whole feature.</param>
    /// <param name="style">A pattern is only possible for sentences with values.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public StepGeneration? Create(
        ProjectSnapshot project, FeatureDocument document, int? line, DefinitionStyle style, CancellationToken cancellationToken)
    {
        MissingStep[] steps = FindMissing(project, document, line, cancellationToken);
        Registry? registry = RegistryOf(project, document.Path);
        (MissingStep Step, SentencePattern? Pattern)[]? definitions = style == DefinitionStyle.Sentence
            ? [.. steps.Select(step => (step, (SentencePattern?)null))]
            : FindPatterns(project, registry, steps);
        if (definitions is null or [])
        {
            return null;
        }

        if (registry is null)
        {
            return new StepGeneration(style, definitions.Length, CreateFile(project, document, definitions));
        }

        return InsertionPoint.Find(project.Sources, registry.Info) is { } place
            ? new StepGeneration(style, definitions.Length, place.Insert(Write(new DefinitionWriter(place.NameOf, place.Unit), definitions)))
            : null;
    }

    private static IEnumerable<string> Write(DefinitionWriter writer, IEnumerable<(MissingStep Step, SentencePattern? Pattern)> definitions) =>
        definitions.SelectMany(item => writer.Write(item.Step, item.Pattern));

    private static string FileNameOf(string featurePath) => SuiteNames.TypeName(Path.GetFileNameWithoutExtension(featurePath)) + "Steps";

    /// <summary>
    /// The registry of the suite class. Without a certain one, the file that this class created for the feature, or the only registry of
    /// the project.
    /// </summary>
    internal static Registry? RegistryOf(ProjectSnapshot project, string featurePath)
    {
        string suite = SuiteNames.For(featurePath);
        Registry[] all = [.. project.Bindings.Targets.SelectMany(target => target.Registries).DistinctBy(registry => registry.Info.Position)];
        return project.Bindings.Targets.Select(target => target.Suites.GetValueOrDefault(suite)).FirstOrDefault(registry => registry is not null)
            ?? all.FirstOrDefault(registry => Path.GetFileNameWithoutExtension(registry.Info.Position.Path) == FileNameOf(featurePath))
            ?? (all.Length == 1 ? all[0] : null);
    }

    private MissingStep[] FindMissing(ProjectSnapshot project, FeatureDocument document, int? line, CancellationToken cancellationToken)
    {
        HashSet<(int Line, string Text)> missing =
        [
            .. matcher.Match(document, project.Bindings, project.IsPartial, cancellationToken).Steps
                .Where(step => step.Status == StepStatus.Undefined && (line is null || step.Position.Line == line))
                .Select(step => (step.Position.Line, step.Text)),
        ];
        return
        [
            .. document.Cases.SelectMany(item => item.Steps)
                .Where(step => missing.Contains((step.Origin.Line, step.Text)))
                .GroupBy(step => step.Text)
                .Select(group => new MissingStep(
                    group.Key, group.Any(step => !step.Table.IsEmpty), group.Any(step => step.Document is not null))),
        ];
    }

    /// <summary>
    /// Returns null when a sentence has no value, or when a pattern would make a step ambiguous. One pattern can serve several rows of an
    /// outline.
    /// </summary>
    private static (MissingStep Step, SentencePattern? Pattern)[]? FindPatterns(ProjectSnapshot project, Registry? registry, MissingStep[] steps)
    {
        (MissingStep Step, SentencePattern? Pattern)[] result =
            [.. steps.Select(step => (Step: step, Pattern: SentencePattern.TryCreate(step.Text))).DistinctBy(item => item.Pattern?.Pattern)];
        if (result.Any(item => item.Pattern is null))
        {
            return null;
        }

        StepPattern[] patterns = [.. result.Select(item => StepPattern.TryCreate(item.Pattern!.Pattern)!)];
        IEnumerable<string> defined = registry is null ? [] : project.Documents
            .Where(document => project.Bindings.Targets.Any(target => target.RegistriesOf(SuiteNames.For(document.Path)).Contains(registry)))
            .SelectMany(document => document.Cases)
            .SelectMany(item => item.Steps)
            .Select(step => step.Text)
            .Distinct()
            .Where(text => registry.Match(text).Status == StepStatus.Matched);
        return steps.All(step => patterns.Count(pattern => pattern.Match(step.Text) == PatternResult.Match) == 1)
            && !defined.Any(text => patterns.Any(pattern => pattern.Match(text) != PatternResult.NoMatch))
                ? result
                : null;
    }

    private static FileChange CreateFile(
        ProjectSnapshot project, FeatureDocument document, (MissingStep Step, SentencePattern? Pattern)[] definitions)
    {
        const string Unit = "    ";
        string folder = Path.GetDirectoryName(project.ProjectFile)!;
        string subject = SuiteNames.TypeName(Path.GetFileNameWithoutExtension(document.Path));
        string suffix = Enumerable.Range(1, int.MaxValue)
            .Select(number => number == 1 ? string.Empty : number.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .First(end => !File.Exists(Path.Combine(folder, $"{subject}Steps{end}.cs"))
                && !project.Sources.Declares($"{subject}Steps{end}")
                && !project.Sources.Declares($"{subject}Context{end}"));
        string context = $"{subject}Context{suffix}";
        SortedSet<string> namespaces = new(StringComparer.Ordinal) { "TalosStep.Gherkin" };
        DefinitionWriter writer = new(
            (space, name) =>
            {
                namespaces.Add(space);
                return name;
            },
            Unit);
        string[] calls = [.. Write(writer, definitions)];
        string[] lines =
        [
            .. namespaces.Select(space => $"using {space};"),
            string.Empty,
            $"namespace {NamespaceOf(project)};",
            string.Empty,
            "/// <summary>What the steps of one case share.</summary>",
            $"public sealed class {context}",
            "{",
            "}",
            string.Empty,
            $"/// <summary>The step definitions of {Path.GetFileName(document.Path).Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)}.</summary>",
            $"public static class {subject}Steps{suffix}",
            "{",
            $"{Unit}public static Bindings<{context}> Create() => new Bindings<{context}>()",
            .. calls.Select((call, index) => Unit + Unit + call + (index == calls.Length - 1 ? ";" : string.Empty)),
            "}",
            string.Empty,
        ];
        return new FileChange(
            Path.Combine(folder, $"{subject}Steps{suffix}.cs"),
            null,
            [new TextChange(default, string.Join(CodeStyle.NewLineOf(document.Text), lines))]);
    }

    /// <summary>The namespace that most files of the project use, or one made from the name of the project.</summary>
    private static string NamespaceOf(ProjectSnapshot project) => project.Sources.Trees
        .SelectMany(tree => tree.GetRoot().DescendantNodes(node => node is CompilationUnitSyntax).OfType<BaseNamespaceDeclarationSyntax>())
        .GroupBy(item => item.Name.ToString())
        .OrderByDescending(group => group.Count())
        .ThenBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => group.Key)
        .FirstOrDefault()
        ?? string.Join('.', Path.GetFileNameWithoutExtension(project.ProjectFile).Split('.').Select(part => SuiteNames.TypeName(part)));
}
