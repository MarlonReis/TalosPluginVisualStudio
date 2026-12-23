namespace TalosStep.Ide.Engine.Editor;

/// <summary>What a suggestion is, so the editor can choose an icon.</summary>
public enum CompletionKind
{
    Keyword,
    Step,
    Tag,
    TableHeader,
    Column,
}

/// <summary>One suggestion.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Label">The text in the list.</param>
/// <param name="Range">The text to replace.</param>
/// <param name="NewText">The text to insert.</param>
public sealed record Completion(CompletionKind Kind, string Label, TextRange Range, string NewText)
{
    /// <summary>True when <see cref="NewText"/> has fields to fill in.</summary>
    public bool IsSnippet { get; init; }

    /// <summary>The definition of a step, or null.</summary>
    public DefinitionDetails? Definition { get; init; }

    /// <summary>The text that the user already typed in <see cref="Range"/>.</summary>
    public required string Typed { get; init; }
}
