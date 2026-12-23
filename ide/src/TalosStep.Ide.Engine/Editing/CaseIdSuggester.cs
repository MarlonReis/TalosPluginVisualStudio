using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Workspace;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>Replaces a blank or repeated case ID with the next one that nobody uses.</summary>
public static class CaseIdSuggester
{
    /// <summary>The numbers that a 64-bit integer can always hold.</summary>
    private static readonly Regex _id = new(@"(?<![\w-])([A-Za-z]+-)([0-9]{1,18})(?![\w-])", RegexOptions.CultureInvariant);

    /// <summary>Returns the new ID and the change, or null when the place has no ID that can be numbered.</summary>
    public static (string Id, FileChange Change)? Create(ProjectSnapshot project, FeatureDocument document, EditorProblem problem)
    {
        EditorText text = new(document.Text);
        string current = text.Slice(problem.Range);

        // A blank cell follows the ID that is written last above it.
        string written = current is "" ? text.Slice(new TextRange(default, problem.Range.Start)) : current;
        if (_id.Matches(written).LastOrDefault() is not { } model
            || (current is not "" && model.Length != current.TrimStart('@').Length))
        {
            return null;
        }

        // Text also has the IDs of files with errors, and the ones that only a comment mentions. Avoiding those does no harm.
        string prefix = model.Groups[1].Value;
        ImmutableHashSet<long> used =
        [
            .. project.Documents.SelectMany(item => (IEnumerable<Match>)_id.Matches(item.Text))
                .Where(match => match.Groups[1].Value.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(match => Number(match)),
        ];

        // The model is one of them, so the first free number is a later one.
        long next = Number(model);
        while (used.Contains(next))
        {
            next++;
        }

        string id = prefix + next.ToString("D" + model.Groups[2].Length, CultureInfo.InvariantCulture);
        return (id, new FileChange(
            document.Path, document.Text, [new TextChange(problem.Range, current.StartsWith('@') ? "@" + id : id)]));
    }

    private static long Number(Match match) => long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
}
