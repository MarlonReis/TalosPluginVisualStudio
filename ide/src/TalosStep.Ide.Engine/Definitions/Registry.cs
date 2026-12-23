using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>One definition and, for a valid pattern, the expression that decides.</summary>
internal sealed record StepDefinition(DefinitionInfo Info, StepPattern? Pattern);

/// <summary>One <c>Bindings&lt;T&gt;</c> object, ready to compare sentences.</summary>
public sealed class Registry
{
    private readonly ILookup<string, DefinitionInfo> sentences;
    private readonly ImmutableArray<StepDefinition> patterns;
    private readonly bool hasUnknownText;

    internal Registry(SourcePosition position, string contextType, bool isComplete, ImmutableArray<StepDefinition> definitions)
    {
        Definitions = definitions;
        Info = new RegistryInfo
        {
            Position = position,
            ContextType = contextType,
            IsComplete = isComplete,
            Definitions = [.. definitions.Select(item => item.Info)],
        };

        // An escaped sentence between \A and \z accepts exactly the texts that are equal to it.
        sentences = definitions
            .Where(item => item.Info is { Form: not DefinitionForm.Pattern, Status: DefinitionStatus.Resolved })
            .ToLookup(item => item.Info.Text!, item => item.Info, StringComparer.Ordinal);
        patterns = [.. definitions.Where(item => item.Pattern is not null)];
        hasUnknownText = !isComplete || definitions.Any(item => item.Info.Status != DefinitionStatus.Resolved);
    }

    public RegistryInfo Info { get; }

    /// <summary>The definitions with the compiled form of each pattern.</summary>
    internal ImmutableArray<StepDefinition> Definitions { get; }

    /// <summary>Applies the rule of the framework: a step needs exactly one definition.</summary>
    internal RegistryMatch Match(string text)
    {
        List<DefinitionInfo> found = [.. sentences[text]];
        List<DefinitionInfo> slow = [];
        bool isUnknown = hasUnknownText;
        foreach (StepDefinition definition in patterns)
        {
            switch (definition.Pattern!.Match(text))
            {
                case PatternResult.Match:
                    found.Add(definition.Info);
                    break;
                case PatternResult.TimedOut:
                    slow.Add(definition.Info);
                    break;
                case PatternResult.Unknown:
                    isUnknown = true;
                    break;
            }
        }

        // The framework tries every pattern, so one timeout fails the step even when another definition matches.
        return slow.Count > 0 ? new RegistryMatch(StepStatus.TimedOut, true, slow)
            : found.Count == 0 ? new RegistryMatch(StepStatus.Undefined, !isUnknown, found)
            : found.Count == 1 ? new RegistryMatch(StepStatus.Matched, true, found)
            : new RegistryMatch(StepStatus.Ambiguous, found.Count(item => !item.IsConditional) > 1, found);
    }
}

/// <param name="Status">What the framework would do.</param>
/// <param name="IsCertain">False when code that was not understood can change the status.</param>
/// <param name="Definitions">The definitions that caused the status.</param>
internal sealed record RegistryMatch(StepStatus Status, bool IsCertain, IReadOnlyList<DefinitionInfo> Definitions);
