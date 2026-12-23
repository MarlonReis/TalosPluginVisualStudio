using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>What the usage list shows: definitions, then features, then cases, then steps.</summary>
/// <param name="Text">The text of the line.</param>
/// <param name="Target">Where a click goes, or null for a title.</param>
/// <param name="Children">The lines below it.</param>
internal sealed record UsageNode(string Text, SourcePosition? Target, IReadOnlyList<UsageNode> Children)
{
    public static IReadOnlyList<UsageNode> Create(IEnumerable<DefinitionUsages> definitions) => [.. definitions.Select(definition => new UsageNode(
        $"{UsageText.NameOf(definition)} ({UsageText.Of(definition)})",
        definition.Definition.Position,
        [
            .. definition.Cases.GroupBy(item => (item.FeaturePath, item.FeatureName)).Select(feature => new UsageNode(
                $"{feature.Key.FeatureName} ({Path.GetFileName(feature.Key.FeaturePath)})",
                null,
                [.. feature.Select(item => Create(item))])),
        ]))];

    private static UsageNode Create(CaseUsage item) => new(
        $"{item.CaseId}: {item.Title} ({UsageText.Of(item.Result)})",
        new SourcePosition(item.FeaturePath, item.Line, 1),
        [
            .. item.Steps.Select(step => new UsageNode(
                step.IsAmbiguous ? $"{step.Position.Line}: {step.Text} ({Resources.Strings.Ambiguous})" : $"{step.Position.Line}: {step.Text}",
                step.Position,
                [])),
        ]);
}
