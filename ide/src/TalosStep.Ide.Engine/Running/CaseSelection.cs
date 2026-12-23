using System;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;

namespace TalosStep.Ide.Engine.Running;

/// <summary>Finds the cases that a place in a feature means.</summary>
public static class CaseSelection
{
    /// <summary>Returns the IDs of a project, of one feature or of what is at one line. An example line means only that example.</summary>
    public static ImmutableArray<string> Find(ProjectSnapshot project, string? featurePath, int? line)
    {
        ScenarioCase[] cases =
        [
            .. project.Documents.Where(document => featurePath is null || ProjectPaths.Comparer.Equals(document.Path, featurePath))
                .SelectMany(document => document.Cases),
        ];
        if (line is { } place)
        {
            ScenarioCase[] examples = [.. cases.Where(item => item.Example?.Line == place)];
            int scenario = cases.Select(item => item.Origin.Line).Where(origin => origin <= place).DefaultIfEmpty().Max();
            cases = examples.Length > 0 ? examples : [.. cases.Where(item => item.Origin.Line == scenario)];
        }

        return [.. cases.Select(item => item.Id)];
    }
}
