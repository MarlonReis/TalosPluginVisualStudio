using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>The files that a rename changes, or the reason why it is not safe.</summary>
public sealed record SentenceRename(RenameRefusal Refusal, ImmutableArray<FileChange> Files);

/// <summary>Changes the sentence of a definition together with every step that uses it.</summary>
public sealed class SentenceRenamer(IStepMatcher matcher)
{
    private static readonly Regex _placeholder = new(@"<[\w.-]+>", RegexOptions.CultureInvariant);

    /// <param name="project">The project of the definition.</param>
    /// <param name="definition">The place of the definition.</param>
    /// <param name="newText">The new sentence, or null to only check whether a rename is possible.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public SentenceRename Rename(
        ProjectSnapshot project, SourcePosition definition, string? newText, CancellationToken cancellationToken)
    {
        if (DefinitionDetails.Find(project.Bindings, definition) is not { Info: var info })
        {
            return Refuse(RenameRefusal.NotFound);
        }

        if (info.Form == DefinitionForm.Pattern)
        {
            return Refuse(RenameRefusal.Pattern);
        }

        SeparatedSyntaxList<ArgumentSyntax> arguments = project.Sources.CallAt(definition).ArgumentList.Arguments;
        ArgumentSyntax sentence = arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == "sentence") ?? arguments[0];
        if (sentence.Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
        {
            return Refuse(RenameRefusal.NotLiteral);
        }

        if (info.IsConditional)
        {
            return Refuse(RenameRefusal.UncertainAssociation);
        }

        if (!project.Documents.All(document => document.IsValid))
        {
            return Refuse(RenameRefusal.InvalidFeature);
        }

        List<FileChange> files = [];
        foreach (FeatureDocument document in project.Documents)
        {
            StepMatchResult result = matcher.Match(document, project.Bindings, project.IsPartial, cancellationToken);
            StepMatch[] uses = [.. result.Steps.Where(step => step.Definitions.Contains(definition))];
            EditorDocument editor = new(document);
            TextRange[] places = [.. uses.Select(step => editor.Sentence(step.Position.Line - 1)).Distinct()];
            RenameRefusal refusal = uses.Length == 0 ? RenameRefusal.None
                : uses.Any(step => step.Status != StepStatus.Matched) ? RenameRefusal.Ambiguous
                : !result.IsAssociationCertain ? RenameRefusal.UncertainAssociation
                : places.Any(place => editor.Text.Slice(place) != info.Text) ? RenameRefusal.Placeholder
                : RenameRefusal.None;
            if (refusal != RenameRefusal.None)
            {
                return Refuse(refusal);
            }

            if (newText is not null && places.Length > 0)
            {
                files.Add(new FileChange(document.Path, document.Text, [.. places.OrderBy(place => place.Start.Line).Select(place => new TextChange(place, newText))]));
            }
        }

        return newText is null || newText == info.Text ? new SentenceRename(RenameRefusal.None, [])
            : !IsSentence(newText) ? Refuse(RenameRefusal.InvalidText)
            : IsDefined(project.Bindings, definition, newText) ? Refuse(RenameRefusal.AlreadyDefined)
            : new SentenceRename(RenameRefusal.None, [Replace(literal, newText), .. files]);
    }

    private static SentenceRename Refuse(RenameRefusal reason) => new(reason, []);

    /// <summary>A step loses the spaces around it, and an outline would replace a placeholder.</summary>
    private static bool IsSentence(string text) =>
        text.Length > 0 && text.Trim() == text && !text.Any(char.IsControl) && !text.AsSpan().ContainsAny('\u2028', '\u2029') && !_placeholder.IsMatch(text);

    private static bool IsDefined(BindingSnapshot bindings, SourcePosition definition, string text) => bindings.Targets
        .SelectMany(target => target.Registries)
        .Where(registry => registry.Info.Definitions.Any(item => item.Position == definition))
        .Any(registry => registry.Match(text).Status != StepStatus.Undefined);

    private static FileChange Replace(LiteralExpressionSyntax literal, string text)
    {
        string source = literal.SyntaxTree.ToString();
        EditorText editor = new(source);
        string written = literal.Token.IsVerbatimStringLiteral()
            ? $"@\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : SymbolDisplay.FormatLiteral(text, quote: true);
        return new FileChange(
            literal.SyntaxTree.FilePath,
            source,
            [new TextChange(new TextRange(editor.PositionOf(literal.SpanStart), editor.PositionOf(literal.Span.End)), written)]);
    }
}
