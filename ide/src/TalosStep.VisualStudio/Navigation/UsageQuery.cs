using System.Collections.Generic;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>Finds definitions and steps in an answer.</summary>
internal static class UsageQuery
{
    /// <summary>The definition with the caret inside its call, or else the definitions that start on the line. Lines and columns start at 1.</summary>
    public static IReadOnlyList<DefinitionUsages> At(UsageListResult usages, int line, int column)
    {
        DefinitionUsages? inside = usages.Definitions
            .Where(item => IsBefore(item.Definition.Position, line, column) && !IsBefore(item.End, line, column))
            .LastOrDefault();
        return inside is not null ? [inside] : [.. usages.Definitions.Where(item => item.Definition.Position.Line == line)];
    }

    /// <summary>The definitions that start inside a range of lines.</summary>
    public static IReadOnlyList<DefinitionUsages> Between(UsageListResult usages, int firstLine, int lastLine) =>
        [.. usages.Definitions.Where(item => item.Definition.Position.Line >= firstLine && item.Definition.Position.Line <= lastLine)];

    /// <summary>The places in feature files. All rows of an outline share their steps.</summary>
    public static IReadOnlyList<SourcePosition> StepsOf(IEnumerable<DefinitionUsages> definitions) =>
        [.. definitions.SelectMany(item => item.Cases).SelectMany(item => item.Steps).Select(step => step.Position).Distinct()];

    /// <summary>
    /// Names each definition of a file. The name stays the same while the user types in other parts of the file, and equal texts get a number.
    /// </summary>
    public static IReadOnlyDictionary<string, DefinitionUsages> Identify(UsageListResult usages) => usages.Definitions
        .GroupBy(item => (item.ContextType, item.Definition.Text))
        .SelectMany(group => group.Select((item, index) => (Name: $"{group.Key.ContextType}|{index}|{group.Key.Text}", Item: item)))
        .ToDictionary(pair => pair.Name, pair => pair.Item);

    private static bool IsBefore(SourcePosition position, int line, int column) =>
        position.Line < line || (position.Line == line && position.Column <= column);
}
