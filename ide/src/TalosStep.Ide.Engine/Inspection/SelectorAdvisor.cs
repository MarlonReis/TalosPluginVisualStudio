using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Inspection;

/// <summary>Finds selectors for a control. Every one of them was tested with the search of the framework.</summary>
public static class SelectorAdvisor
{
    private const int MostTests = 24;
    private const int MostSuggestions = 3;

    // A long number, a GUID or another long hexadecimal text, or a name with a counter of three digits.
    private static readonly Regex _generated = new(
        @"^\d+$|[0-9a-fA-F]{8,}(?:-[0-9a-fA-F]{4}|$)|(?:^|_)ctl\d+|\D\d{3,}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Tries the AutomationId, the name, and then both inside each panel, from the nearest one. A control of a dialog always gets the scope
    /// of the dialog, because the framework sends input to the window of the last dialog scope.
    /// </summary>
    /// <param name="detail">The control.</param>
    /// <param name="masks">The AutomationIds that the suite masks.</param>
    /// <param name="find">Searches the screen.</param>
    /// <returns>The best selectors, or an empty list.</returns>
    public static ImmutableArray<SelectorSuggestion> Advise(
        ControlDetail detail, IReadOnlyCollection<string> masks, Func<string, IReadOnlyList<ScreenScope>, SelectorResult> find)
    {
        string[] selectors = [.. SelectorsOf(detail.Control, isIdFirst: true)];
        IEnumerable<ScreenScope[]> dialogs = detail.Dialog is null ? [[]]
            : SelectorsOf(detail.Dialog, isIdFirst: false).Select(selector => new[] { new ScreenScope(selector, true) });
        IEnumerable<(string Selector, ScreenScope[] Scopes)> candidates = dialogs.SelectMany(dialog =>
            detail.Ancestors.Reverse().SelectMany(panel => SelectorsOf(panel, isIdFirst: false))
                .Select(panel => (ScreenScope[])[.. dialog, new ScreenScope(panel, false)])
                .Prepend(dialog)
                .SelectMany(scopes => selectors.Select(selector => (selector, scopes))));
        return
        [
            .. candidates.Take(MostTests)
                .Where(item => find(item.Selector, item.Scopes) is { Status: SelectorStatus.Found } result && IsSame(result.Matches[0], detail))
                .Take(MostSuggestions)
                .Select(item => new SelectorSuggestion(item.Selector, item.Scopes, WarningsOf(item.Selector, masks))),
        ];
    }

    /// <summary>What can go wrong with a selector later.</summary>
    public static ImmutableArray<SelectorWarning> WarningsOf(string selector, IReadOnlyCollection<string> masks)
    {
        ImmutableArray<SelectorWarning>.Builder warnings = ImmutableArray.CreateBuilder<SelectorWarning>();
        if (selector.StartsWith('#') ? _generated.IsMatch(selector[1..]) : selector.Any(char.IsLetter))
        {
            warnings.Add(selector.StartsWith('#') ? SelectorWarning.GeneratedId : SelectorWarning.DependsOnLanguage);
        }

        if (EvidenceReport.SafeSelector(selector, masks) != selector)
        {
            warnings.Add(SelectorWarning.HiddenInEvidence);
        }

        return warnings.ToImmutable();
    }

    /// <summary>The label inside a button counts as the button, because the framework keeps the outermost match.</summary>
    private static bool IsSame(ScreenControl match, ControlDetail detail) =>
        match.Id == detail.Control.Id || detail.Ancestors.Any(ancestor => ancestor.Id == match.Id);

    /// <summary>A name that starts with <c>#</c> would be read as an AutomationId.</summary>
    private static IEnumerable<string> SelectorsOf(ScreenControl control, bool isIdFirst)
    {
        string[] id = string.IsNullOrWhiteSpace(control.AutomationId) ? [] : ["#" + control.AutomationId];
        string[] name = string.IsNullOrWhiteSpace(control.Name) || control.Name.StartsWith('#') ? [] : [control.Name];
        return isIdFirst ? id.Concat(name) : name.Concat(id);
    }
}
