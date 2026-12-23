using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Cases;

/// <summary>The cases of one project.</summary>
internal sealed record ProjectCases(string ProjectFile, CaseListResult List);

/// <summary>The results that the user can filter.</summary>
internal enum ResultFilter
{
    All,
    Passed,
    Failed,
    Skipped,
    NotRun,
    Outdated,
}

/// <summary>What the user wants to see.</summary>
/// <param name="Text">A part of the ID, of the title or of a tag. Empty shows everything.</param>
/// <param name="Tag">One category, or empty.</param>
/// <param name="Result">One kind of result.</param>
internal sealed record CaseQuery(string Text, string Tag, ResultFilter Result)
{
    public static CaseQuery Everything { get; } = new(string.Empty, string.Empty, ResultFilter.All);
}

/// <summary>One line of the panel.</summary>
/// <param name="Key">Stays the same while the group or the case exists.</param>
/// <param name="Level">0 for a project.</param>
/// <param name="Text">The name of the group, or the ID and the title of the case.</param>
/// <param name="Tags">The categories of a case.</param>
/// <param name="ProjectFile">The project to run.</param>
/// <param name="CaseIds">The cases below this line, or the one of this line.</param>
/// <param name="Results">The last result of each of them.</param>
internal sealed record CaseNode(
    string Key, int Level, string Text, string Tags, string ProjectFile, IReadOnlyList<string> CaseIds, IReadOnlyList<CaseResult?> Results)
{
    public bool IsGroup { get; init; }

    public bool IsExpanded { get; init; }

    /// <summary>The place to open, or null for a project.</summary>
    public SourcePosition? Place { get; init; }

    /// <summary>A note instead of the results, such as "has errors".</summary>
    public string? Note { get; init; }
}

/// <summary>The lines of the panel and the numbers above them.</summary>
/// <param name="Nodes">The lines that are not inside a closed group.</param>
/// <param name="Shown">Every case that the filter accepts, also inside closed groups.</param>
/// <param name="Total">The number of cases without the filter.</param>
internal sealed record CaseTreeResult(
    IReadOnlyList<CaseNode> Nodes, IReadOnlyList<(string ProjectFile, CaseItem Item)> Shown, int Total);

/// <summary>Groups the cases by project, file, rule and scenario outline, as a flat list, so that the panel only draws what is visible.</summary>
internal static class CaseTree
{
    public static CaseTreeResult Build(IReadOnlyList<ProjectCases> projects, CaseQuery query, IReadOnlySet<string> closed)
    {
        Builder builder = new(query, closed);
        foreach (ProjectCases project in projects)
        {
            builder.Add(project);
        }

        return new CaseTreeResult(builder.Nodes, builder.Shown, projects.Sum(project => project.List.Features.Sum(feature => feature.Cases.Count)));
    }

    /// <summary>The categories of the cases, for the filter. The search finds an ID, so the category with the ID is not here.</summary>
    public static IReadOnlyList<string> TagsOf(IReadOnlyList<ProjectCases> projects) =>
    [
        .. projects.SelectMany(project => project.List.Features).SelectMany(feature => feature.Cases).SelectMany(item => item.Case.Tags.Where(tag => tag != item.Case.Id))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase),
    ];

    public static bool Matches(CaseItem item, CaseQuery query) =>
        (query.Tag.Length == 0 || item.Case.Tags.Contains(query.Tag, StringComparer.Ordinal))
        && query.Result switch
        {
            ResultFilter.All => true,
            ResultFilter.NotRun => item.Result is null,
            ResultFilter.Outdated => item.Result?.IsOutdated == true,
            ResultFilter.Passed => item.Result?.Outcome == CaseOutcome.Passed,
            ResultFilter.Failed => item.Result?.Outcome == CaseOutcome.Failed,
            _ => item.Result?.Outcome == CaseOutcome.Skipped,
        }
        && (query.Text.Length == 0
            || Has(item.Case.Id, query.Text)
            || Has(item.Case.Title, query.Text)
            || item.Case.Tags.Any(tag => Has(tag, query.Text)));

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.CurrentCultureIgnoreCase);

    private sealed class Builder(CaseQuery query, IReadOnlySet<string> closed)
    {
        public List<CaseNode> Nodes { get; } = [];

        public List<(string, CaseItem)> Shown { get; } = [];

        public void Add(ProjectCases project)
        {
            (CaseFeature Feature, CaseItem[] Cases)[] features =
            [
                .. project.List.Features.Select(feature => (feature, feature.Cases.Where(item => Matches(item, query)).ToArray()))
                    .Where(pair => pair.Item2.Length > 0 || (!pair.feature.IsValid && query == CaseQuery.Everything)),
            ];
            if (features.Length == 0)
            {
                return;
            }

            CaseItem[] all = [.. features.SelectMany(pair => pair.Cases)];
            Shown.AddRange(all.Select(item => (project.ProjectFile, item)));
            if (!Group(project, project.ProjectFile, 0, Path.GetFileNameWithoutExtension(project.ProjectFile), all, null, null))
            {
                return;
            }

            foreach ((CaseFeature feature, CaseItem[] cases) in features)
            {
                string key = project.ProjectFile + "|" + feature.Path;
                if (Group(project, key, 1, Path.GetFileName(feature.Path), cases, new SourcePosition(feature.Path, 1, 1), feature.IsValid ? null : Strings.CasesInvalidFile))
                {
                    // The cases outside a rule come first in a feature.
                    foreach (IGrouping<string?, CaseItem> rule in cases.GroupBy(item => item.Case.Rule))
                    {
                        AddRule(project, feature, key, rule);
                    }
                }
            }
        }

        private void AddRule(ProjectCases project, CaseFeature feature, string parent, IGrouping<string?, CaseItem> rule)
        {
            int level = 2;
            if (rule.Key is not null)
            {
                level = 3;
                parent += "|rule " + rule.Key;
                if (!Group(project, parent, 2, rule.Key, [.. rule], new SourcePosition(feature.Path, rule.First().Case.Line, 1), null))
                {
                    return;
                }
            }

            foreach (IGrouping<int, CaseItem> scenario in rule.GroupBy(item => item.Case.Line))
            {
                CaseItem first = scenario.First();
                int caseLevel = level;
                if (first.Case.ExampleLine is not null)
                {
                    // The ID of the first example names the outline, because its line changes while the user types.
                    string title = UsageText.Format(Strings.CasesExamples, first.Case.Title, scenario.Count());
                    if (!Group(project, parent + "|outline " + first.Case.Id, level, title, [.. scenario], new SourcePosition(feature.Path, first.Case.Line, 1), null))
                    {
                        continue;
                    }

                    caseLevel++;
                }

                foreach (CaseItem item in scenario)
                {
                    Nodes.Add(new CaseNode(
                        project.ProjectFile + "|" + feature.Path + "|case " + item.Case.Id,
                        caseLevel,
                        item.Case.Id + "  " + item.Case.Title,
                        string.Join(' ', item.Case.Tags.Where(tag => tag != item.Case.Id).Select(tag => "@" + tag)),
                        project.ProjectFile,
                        [item.Case.Id],
                        [item.Result])
                    {
                        Place = new SourcePosition(feature.Path, item.Case.ExampleLine ?? item.Case.Line, 1),
                    });
                }
            }
        }

        /// <summary>Adds the line of a group and tells if the user has it open.</summary>
        private bool Group(ProjectCases project, string key, int level, string text, CaseItem[] cases, SourcePosition? place, string? note)
        {
            bool isExpanded = !closed.Contains(key);
            Nodes.Add(new CaseNode(
                key, level, text, string.Empty, project.ProjectFile, [.. cases.Select(item => item.Case.Id)], [.. cases.Select(item => item.Result)])
            {
                IsGroup = true,
                IsExpanded = isExpanded,
                Place = place,
                Note = note,
            });
            return isExpanded;
        }
    }
}
