using System.Collections.Immutable;
using TalosStep.Gherkin;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>
/// The words of <c>Dialect.English</c>. The framework does not publish its list, so a test compares both and fails when they differ.
/// </summary>
internal static class Keywords
{
    public const string Directive = "# language: en";

    public static ImmutableArray<(string Text, TokenKind Kind)> Headers { get; } =
    [
        ("Feature", TokenKind.Feature), ("Business Need", TokenKind.Feature), ("Ability", TokenKind.Feature),
        ("Rule", TokenKind.Rule),
        ("Background", TokenKind.Background),
        ("Scenario", TokenKind.Scenario), ("Example", TokenKind.Scenario),
        ("Scenario Outline", TokenKind.Outline), ("Scenario Template", TokenKind.Outline),
        ("Examples", TokenKind.Examples), ("Scenarios", TokenKind.Examples),
    ];

    public static ImmutableArray<string> Steps { get; } = ["Given", "When", "Then", "And", "But", "*"];
}
