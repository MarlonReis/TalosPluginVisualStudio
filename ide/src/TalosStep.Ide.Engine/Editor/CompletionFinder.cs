using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>Finds what can be written at the cursor. The best suggestions come first.</summary>
public static class CompletionFinder
{
    /// <summary>The user sees a few lines at a time, and the next character asks again.</summary>
    public const int MaxItems = 500;

    private static readonly Regex _placeholder = new(@"<([\w.-]*)$", RegexOptions.CultureInvariant);
    private static readonly Regex _placeholderEnd = new(@"^[\w.-]*>", RegexOptions.CultureInvariant);
    private static readonly Regex _tag = new(@"(?<!\S)@(\S*)$", RegexOptions.CultureInvariant);
    private static readonly Regex _step = new(@"^\s*(?:Given|When|Then|And|But|\*)\s+(.*)$", RegexOptions.CultureInvariant);

    /// <param name="project">The project of the feature.</param>
    /// <param name="document">The feature.</param>
    /// <param name="position">The place of the cursor.</param>
    /// <param name="useSnippets">True when the editor can insert text with fields.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static ImmutableArray<Completion> Find(
        ProjectSnapshot project, FeatureDocument document, TextPosition position, bool useSnippets, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Cursor cursor = new(new EditorDocument(document), position);
        CursorScope scope = CursorScope.Read(cursor.Editor.Lines, cursor.Line);
        string start = cursor.Before.TrimStart();
        IEnumerable<Completion> found;
        if (scope.Outline is { } outline && _placeholder.Match(cursor.Before) is { Success: true } placeholder)
        {
            found = FindColumns(cursor, outline, placeholder);
        }
        else if (cursor.Editor.Lines.IsInDocString(cursor.Line))
        {
            found = [];
        }
        else if (start.StartsWith('@'))
        {
            found = FindTags(project, cursor);
        }
        else if (start.StartsWith('|'))
        {
            found = FindTableHeaders(project, cursor, scope);
        }
        else if (_step.Match(cursor.Before) is { Success: true } step)
        {
            found = scope.AllowsSteps ? FindSteps(project, cursor, step.Groups[1].Index, useSnippets) : [];
        }
        else
        {
            found = FindKeywords(cursor, scope);
        }

        return [.. found.Take(MaxItems)];
    }

    private static IEnumerable<Completion> FindKeywords(Cursor cursor, CursorScope scope)
    {
        IEnumerable<(string Text, string Suffix)> words = Keywords.Headers.Where(item => scope.Allows(item.Kind)).Select(item => (item.Text, ": "));
        if (scope.AllowsSteps)
        {
            words = Keywords.Steps.Select(text => (text, " ")).Concat(words);
        }

        if (cursor.Line == 0)
        {
            words = words.Prepend((Keywords.Directive, string.Empty));
        }

        int start = cursor.Before.Length - cursor.Before.TrimStart().Length;
        string typed = cursor.Before[start..];
        return words
            .Where(word => word.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Select(word => cursor.Create(
                CompletionKind.Keyword,
                word.Text,
                start,
                cursor.Column,
                cursor.After.StartsWith(word.Suffix.TrimEnd(), StringComparison.Ordinal) && cursor.After.Length > 0 ? word.Text : word.Text + word.Suffix));
    }

    private static IEnumerable<Completion> FindSteps(ProjectSnapshot project, Cursor cursor, int start, bool useSnippets)
    {
        string typed = cursor.Before[start..].TrimEnd();
        string suite = SuiteNames.For(cursor.Editor.Feature.Path);
        HashSet<(SourcePosition, string)> seen = [];

        // The registries of the suite of this feature come first. The others can still be useful to copy a step.
        return project.Bindings.Targets
            .SelectMany(target => target.Registries, (target, registry) => (registry, IsOwn: target.Suites.GetValueOrDefault(suite) == registry))
            .SelectMany(item => item.registry.Definitions, (item, definition) => (item.registry, item.IsOwn, definition))
            .Where(item => item.definition.Info is { Status: DefinitionStatus.Resolved, Text: { } text }
                && text.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.IsOwn)
            .ThenByDescending(item => item.definition.Info.Text!.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .ThenBy(item => item.definition.Info.Text, StringComparer.OrdinalIgnoreCase)
            .Where(item => seen.Add((item.definition.Info.Position, item.definition.Info.Text!)))
            .Select(item =>
            {
                string text = item.definition.Info.Text!;
                StepSnippet? snippet = useSnippets && item.definition.Pattern is { } pattern ? StepSnippet.TryCreate(text, pattern) : null;
                string inserted = snippet?.Snippet ?? (item.definition.Pattern is null ? text : StepSnippet.LiteralStart(text));
                return cursor.Create(CompletionKind.Step, snippet?.Label ?? text, start, cursor.Text.Length, inserted) with
                {
                    IsSnippet = snippet is not null,
                    Definition = new DefinitionDetails(item.definition.Info, item.registry.Info.ContextType),
                };
            });
    }

    /// <summary>A tag that is the ID of a case is not suggested, because it must be unique.</summary>
    private static IEnumerable<Completion> FindTags(ProjectSnapshot project, Cursor cursor)
    {
        if (_tag.Match(cursor.Before) is not { Success: true } typed)
        {
            return [];
        }

        string[] present = cursor.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return project.Documents
            .Select(document => document.Tree)
            .OfType<FeatureSyntax>()
            .SelectMany(TagsOf)
            .Distinct(StringComparer.Ordinal)
            .Where(tag => !EditorDocument.IsCaseTag(tag)
                && !present.Contains("@" + tag, StringComparer.Ordinal)
                && tag.Contains(typed.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(tag => cursor.Create(CompletionKind.Tag, "@" + tag, typed.Index, cursor.Column, "@" + tag));
    }

    private static IEnumerable<string> TagsOf(FeatureSyntax feature) => feature.Tags
        .Concat(feature.Rules.SelectMany(rule => rule.Tags))
        .Concat(ScenariosOf(feature).SelectMany(scenario => scenario.Tags.Concat(scenario.Examples.SelectMany(group => group.Tags))));

    private static IEnumerable<ScenarioSyntax> ScenariosOf(FeatureSyntax feature) =>
        feature.Scenarios.Concat(feature.Rules.SelectMany(rule => rule.Scenarios));

    private static IEnumerable<StepSyntax> StepsOf(FeatureSyntax feature) => ScenariosOf(feature).SelectMany(scenario => scenario.Steps)
        .Concat(feature.Rules.Select(rule => rule.Background).Prepend(feature.Background)
            .OfType<BackgroundSyntax>().SelectMany(background => background.Steps));

    /// <summary>Two steps are the same when they have the same text or the same definition.</summary>
    private static IEnumerable<Completion> FindTableHeaders(ProjectSnapshot project, Cursor cursor, CursorScope scope)
    {
        if (scope.StepAbove is not { } line)
        {
            return [];
        }

        string text = _step.Match(cursor.Editor.Lines[line].TrimEnd()).Groups[1].Value;
        HashSet<SourcePosition> definitions = DefinitionsOf(project, cursor.Editor.Feature, text);
        int start = cursor.Text.IndexOf('|', StringComparison.Ordinal);
        return project.Documents
            .Where(document => document.Tree is not null)
            .SelectMany(document => StepsOf(document.Tree!)
                .Where(step => !step.Table.IsEmpty
                    && (document != cursor.Editor.Feature || step.At.Line != line + 1)
                    && (step.Text == text || definitions.Overlaps(DefinitionsOf(project, document, step.Text))))
                .Select(step => HeaderOf(document, step)))
            .GroupBy(header => header, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => cursor.Create(CompletionKind.TableHeader, group.Key, start, cursor.Text.Length, group.Key));
    }

    private static HashSet<SourcePosition> DefinitionsOf(ProjectSnapshot project, FeatureDocument document, string text) =>
    [
        .. project.Bindings.Targets
            .SelectMany(target => target.RegistriesOf(SuiteNames.For(document.Path)))
            .SelectMany(registry => registry.Match(text).Definitions)
            .Select(definition => definition.Position),
    ];

    /// <summary>The header row as written, with one space around each cell.</summary>
    private static string HeaderOf(FeatureDocument document, StepSyntax step)
    {
        string line = new FeatureLines(document.Text)[step.Table[0].At.Line - 1];
        return "| " + string.Join(" | ", TableCells.Split(line).Select(cell => line[cell])) + " |";
    }

    private static IEnumerable<Completion> FindColumns(Cursor cursor, int outline, Match typed)
    {
        FeatureLines lines = cursor.Editor.Lines;
        List<string> columns = [];
        bool isHeader = false;
        for (int line = outline + 1; line < lines.EndOfScenario(outline); line++)
        {
            if (lines.Kind(line) == TokenKind.Examples)
            {
                isHeader = true;
            }
            else if (isHeader && lines.Kind(line) == TokenKind.Row)
            {
                columns.AddRange(TableCells.Values(lines[line]));
                isHeader = false;
            }
        }

        // A placeholder that already has its end is replaced as a whole.
        int end = cursor.Column + _placeholderEnd.Match(cursor.After).Length;
        return columns
            .Where(column => column.Length > 0 && column.Contains(typed.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Select(column => cursor.Create(CompletionKind.Column, column, typed.Groups[1].Index, end, column + ">"));
    }

    private sealed class Cursor
    {
        public Cursor(EditorDocument editor, TextPosition position)
        {
            Editor = editor;
            (Line, Column) = editor.Text.Locate(position);
            Text = editor.Lines[Line];
        }

        public EditorDocument Editor { get; }

        public int Line { get; }

        public int Column { get; }

        /// <summary>The whole line.</summary>
        public string Text { get; }

        public string Before => Text[..Column];

        public string After => Text[Column..];

        public Completion Create(CompletionKind kind, string label, int start, int end, string newText) =>
            new(kind, label, Editor.Text.RangeOf(Line, start, end), newText) { Typed = Text[start..Column] };
    }
}
