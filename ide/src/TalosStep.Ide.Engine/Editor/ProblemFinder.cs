using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using TalosStep.Core;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>Finds what the editor underlines in a feature.</summary>
public sealed class ProblemFinder(IStepMatcher matcher, ICaseCatalog catalog)
{
    /// <summary>Rows that a message names. The rest is only counted.</summary>
    private const int MaxRows = 5;

    private static readonly Regex _missingColumn = new(@"^Missing example column (.+)\.$", RegexOptions.CultureInvariant);

    /// <summary>The problems of one feature, in file order.</summary>
    public ImmutableArray<EditorProblem> Find(ProjectSnapshot project, FeatureDocument document, CancellationToken cancellationToken)
    {
        EditorDocument editor = new(document);
        return
        [
            .. document.Diagnostics.Select(item => Translate(editor, item))
                .Concat(FindRepeatedIds(project, editor))
                .Concat(FindRepeatedClass(project, editor))
                .Concat(FindRepeatedMethods(editor))
                .Concat(FindUnsafeIds(editor))
                .Concat(FindStepProblems(project, editor, cancellationToken))
                .OrderBy(item => item.Range.Start.Line)
                .ThenBy(item => item.Range.Start.Character)
                .ThenBy(item => item.Code, StringComparer.Ordinal),
        ];
    }

    internal static RelatedPlace PlaceOf(SourcePosition position, int length, string message)
    {
        TextPosition start = new(position.Line - 1, position.Column - 1);
        return new RelatedPlace(position.Path, new TextRange(start, start with { Character = start.Character + length }), message);
    }

    private static EditorProblem Error(
        string code, TextRange range, string message, params ReadOnlySpan<RelatedPlace> related) =>
        new(code, DiagnosticSeverity.Error, range, message, [.. related]);

    private static EditorProblem Translate(EditorDocument editor, DiagnosticInfo item)
    {
        int line = item.Position.Line - 1;
        return item.Code switch
        {
            DiagnosticCode.Language => Error(ProblemCodes.Language, editor.Language(line), item.Message),
            DiagnosticCode.BlankCaseId => Error(ProblemCodes.CaseId, editor.CaseId(line), "The case ID is blank."),
            DiagnosticCode.DuplicateCaseId => Error(
                ProblemCodes.CaseId,
                editor.CaseId(line),
                $"Another case of this file has the same ID, on line {item.Related!.Line}.",
                new RelatedPlace(item.Position.Path, editor.CaseId(item.Related.Line - 1), "The first case with this ID.")),
            DiagnosticCode.Example => Error(
                ProblemCodes.MissingColumn,
                editor.Placeholder(line, _missingColumn.Match(item.Message).Groups[1].Value),
                item.Message),
            _ => Error(ProblemCodes.Syntax, editor.Content(line), item.Message),
        };
    }

    /// <summary>Both files show the problem, because the other one may not be open.</summary>
    private IEnumerable<EditorProblem> FindRepeatedIds(ProjectSnapshot project, EditorDocument editor)
    {
        string path = editor.Feature.Path;
        IEnumerable<(SourcePosition Here, SourcePosition Other)> pairs = catalog.FindDuplicates(project.Documents)
            .SelectMany(item => new[] { (Here: item.Position, Other: item.Related!), (Here: item.Related!, Other: item.Position) });
        return pairs
            .Where(pair => ProjectPaths.Comparer.Equals(pair.Here.Path, path))
            .GroupBy(pair => pair.Here.Line, pair => pair.Other)
            .Select(group =>
            {
                RelatedPlace[] others =
                [
                    .. group.Select(other => new RelatedPlace(
                        other.Path,
                        new EditorDocument(project.Find(other.Path)!).CaseId(other.Line - 1),
                        "Another case with this ID.")),
                ];
                return Error(
                    ProblemCodes.CaseId,
                    editor.CaseId(group.Key - 1),
                    $"A case of another file has the same ID: {Path.GetFileName(others[0].Path)}, line {group.First().Line}.",
                    others);
            });
    }

    /// <summary>The generator of the framework names each class after its file.</summary>
    private static IEnumerable<EditorProblem> FindRepeatedClass(ProjectSnapshot project, EditorDocument editor)
    {
        string name = SuiteNames.For(editor.Feature.Path);
        RelatedPlace[] others =
        [
            .. project.Documents
                .Where(other => !ProjectPaths.Comparer.Equals(other.Path, editor.Feature.Path) && SuiteNames.For(other.Path) == name)
                .Select(other => new EditorDocument(other))
                .Select(other => new RelatedPlace(other.Feature.Path, other.Content(other.Header), "This file gives the same class name.")),
        ];
        return others.Length == 0
            ? []
            : [Error(
                ProblemCodes.GeneratedName,
                editor.Content(editor.Header),
                $"The file {Path.GetFileName(others[0].Path)} also gives the class {name}. Rename one of the files.",
                others)];
    }

    private static IEnumerable<EditorProblem> FindRepeatedMethods(EditorDocument editor)
    {
        Dictionary<string, ScenarioCase> methods = new(StringComparer.Ordinal);
        foreach (ScenarioCase item in editor.Feature.Cases)
        {
            string name = SuiteNames.MethodFor(item.Id);
            if (!methods.TryAdd(name, item))
            {
                ScenarioCase first = methods[name];
                yield return Error(
                    ProblemCodes.GeneratedName,
                    editor.CaseId(LineOf(item)),
                    $"The case IDs \"{first.Id}\" and \"{item.Id}\" give the same method {name}.",
                    new RelatedPlace(editor.Feature.Path, editor.CaseId(LineOf(first)), "The first case with this method name."));
            }
        }
    }

    private static IEnumerable<EditorProblem> FindUnsafeIds(EditorDocument editor) => editor.Feature.Cases
        .Where(item => !IsSafe(item.Id))
        .Select(item => Error(
            ProblemCodes.UnsafeCaseId,
            editor.CaseId(LineOf(item)),
            $"The case ID \"{item.Id}\" cannot name a folder. Use 1 to 100 ASCII letters, digits, \".\", \"_\" or \"-\", start with a "
            + "letter or a digit, do not end with a dot, and avoid device names such as CON."));

    private static bool IsSafe(string id)
    {
        try
        {
            AttemptId.Validate(id);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static int LineOf(ScenarioCase item) => (item.Example ?? item.Origin).Line - 1;

    private IEnumerable<EditorProblem> FindStepProblems(
        ProjectSnapshot project, EditorDocument editor, CancellationToken cancellationToken)
    {
        Dictionary<SourcePosition, DefinitionDetails> definitions = DefinitionDetails.All(project.Bindings);
        return matcher.Match(editor.Feature, project.Bindings, project.IsPartial, cancellationToken).Steps
            .Where(step => step.Status != StepStatus.Matched)
            .GroupBy(step => (step.Position.Line, step.Status, step.Severity))
            .Select(group => new EditorProblem(
                group.Key.Status == StepStatus.Ambiguous ? ProblemCodes.AmbiguousStep : ProblemCodes.UndefinedStep,
                group.Key.Severity,
                editor.Sentence(group.Key.Line - 1),
                Explain(group.First()) + ListRows(group) + (group.Key.Severity == DiagnosticSeverity.Warning
                    ? " This may be a limit of the analysis, because some definitions cannot be read without running the project."
                    : string.Empty),
                [
                    .. group.SelectMany(step => step.Definitions).Distinct()
                        .OrderBy(position => position.Path, StringComparer.Ordinal).ThenBy(position => position.Line).ThenBy(position => position.Column)
                        .Select(position => definitions[position])
                        .Select(definition => PlaceOf(definition.Info.Position, definition.NameLength, "Candidate: " + definition.Info.Text)),
                ]));
    }

    private static string Explain(StepMatch step) => step.Status switch
    {
        StepStatus.Ambiguous => $"More than one step definition accepts \"{step.Text}\".",
        StepStatus.TimedOut => $"A step definition needs more than 250 ms to compare \"{step.Text}\", so the framework refuses it.",
        _ => $"No step definition accepts \"{step.Text}\".",
    };

    private static string ListRows(IEnumerable<StepMatch> steps)
    {
        int[] rows = [.. steps.Select(step => step.ExampleLine).OfType<int>()];
        return rows.Length == 0 ? string.Empty
            : " Examples on line " + string.Join(", ", rows.Take(MaxRows))
                + (rows.Length > MaxRows ? $" and {rows.Length - MaxRows} more." : ".");
    }
}
