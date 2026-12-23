using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>One declaration and the ones inside it.</summary>
/// <param name="Kind">The kind of declaration.</param>
/// <param name="Name">The name, or the keyword when there is no name.</param>
/// <param name="Keyword">The keyword as written.</param>
/// <param name="Range">The whole declaration.</param>
/// <param name="Header">Its first line.</param>
/// <param name="Children">The declarations inside it, in file order.</param>
public sealed record Symbol(
    TokenKind Kind, string Name, string Keyword, TextRange Range, TextRange Header, ImmutableArray<Symbol> Children);

/// <summary>The outline of a feature.</summary>
public static class SymbolFinder
{
    public static ImmutableArray<Symbol> Find(FeatureDocument document) =>
        document.Tree is { } tree ? [new Builder(new EditorDocument(document)).Feature(tree)] : [];

    private sealed class Builder(EditorDocument editor)
    {
        public Symbol Feature(FeatureSyntax feature) => Create(
            TokenKind.Feature,
            feature.Name,
            feature.Keyword,
            feature.At,
            editor.Lines.Count,
            [.. Scope(feature.Background, feature.Scenarios), .. feature.Rules.Select((rule, index) => Rule(rule, EndOf(feature.Rules, index)))]);

        private Symbol Rule(RuleSyntax rule, int end) =>
            Create(TokenKind.Rule, rule.Name, rule.Keyword, rule.At, end, [.. Scope(rule.Background, rule.Scenarios)]);

        /// <summary>A rule ends where the next one starts. The tags of the next one count for this one, which is harmless.</summary>
        private int EndOf(ImmutableArray<RuleSyntax> rules, int index) =>
            index + 1 < rules.Length ? rules[index + 1].At.Line - 1 : editor.Lines.Count;

        private IEnumerable<Symbol> Scope(BackgroundSyntax? background, ImmutableArray<ScenarioSyntax> scenarios)
        {
            if (background is not null)
            {
                yield return Block(TokenKind.Background, background.Name, background.Keyword, background.At, []);
            }

            foreach (ScenarioSyntax scenario in scenarios)
            {
                yield return Block(
                    scenario.IsOutline ? TokenKind.Outline : TokenKind.Scenario,
                    scenario.Name,
                    scenario.Keyword,
                    scenario.At,
                    [
                        .. scenario.Examples.Select(group => Create(
                            TokenKind.Examples, group.Name, group.Keyword, group.At, editor.Lines.EndOfBlock(group.At.Line - 1), [])),
                    ]);
            }
        }

        private Symbol Block(TokenKind kind, string name, string keyword, Location at, ImmutableArray<Symbol> children) =>
            Create(kind, name, keyword, at, editor.Lines.EndOfScenario(at.Line - 1), children);

        /// <param name="end">The line after the declaration, from 0.</param>
        private Symbol Create(TokenKind kind, string name, string keyword, Location at, int end, ImmutableArray<Symbol> children)
        {
            TextRange header = editor.Content(at.Line - 1);
            return new Symbol(
                kind, name.Length > 0 ? name : keyword, keyword, header with { End = editor.Content(end - 1).End }, header, children);
        }
    }
}
