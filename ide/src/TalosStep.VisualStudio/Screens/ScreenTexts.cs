using System;
using System.Collections.Generic;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Screens;

/// <summary>The sentences of the inspector and the recorder.</summary>
internal static class ScreenTexts
{
    /// <summary>A type and a name, such as <c>Button "Save" #SaveAddress</c>. It never has the value of a field.</summary>
    public static string Name(ScreenControl control) =>
        control.Type + (control.Name.Length > 0 ? $" \"{control.Name}\"" : string.Empty) + (control.AutomationId.Length > 0 ? $" #{control.AutomationId}" : string.Empty);

    /// <summary>A selector with its scopes, as the test names them.</summary>
    public static string Selector(string selector, IEnumerable<ScreenScope> scopes) => string.Concat(
        scopes.Select(scope => $"{(scope.IsDialog ? "InDialog" : "Within")}(\"{scope.Selector}\") \u203A ")) + $"\"{selector}\"";

    public static string Result(SelectorResult result) => result.Status switch
    {
        SelectorStatus.Found => Strings.SelectorFound,
        SelectorStatus.Waiting => Strings.SelectorWaiting,
        SelectorStatus.Ambiguous => UsageText.Format(Strings.SelectorAmbiguous, result.Matches.Count),
        SelectorStatus.ScopeMissing => Strings.SelectorScopeMissing,
        SelectorStatus.ScopeAmbiguous => Strings.SelectorScopeAmbiguous,
        _ => Strings.SelectorInvalid,
    };

    public static string Warnings(IEnumerable<SelectorWarning> warnings) => string.Join(' ', warnings.Select(warning => Strings.Get("Selector" + warning)));

    public static string Explain(EditRefusal refusal) => Strings.Get("Edit" + refusal);

    public static string Explain(DoubtReason reason) => Strings.Get("Doubt" + reason);

    public static string Details(ControlDetail detail) => string.Join(Environment.NewLine, new[]
    {
        Line(Strings.DetailType, detail.Control.Type),
        Line(Strings.DetailName, detail.Control.Name),
        Line("AutomationId", detail.Control.AutomationId),
        Line(Strings.DetailPanel, string.Join(" \u203A ", detail.Ancestors.Where(item => item.Name.Length + item.AutomationId.Length > 0).Select(Name))),
        Line(Strings.DetailState, string.Join(", ", StatesOf(detail))),
        Line(Strings.DetailPatterns, string.Join(", ", detail.Patterns)),
    });

    private static string Line(string label, string value) => $"{label}: {(value.Length == 0 ? Strings.DetailNone : value)}";

    private static IEnumerable<string> StatesOf(ControlDetail detail)
    {
        yield return detail.Control.IsEnabled ? Strings.StateEnabled : Strings.StateDisabled;
        if (detail.Control.IsOffscreen)
        {
            yield return Strings.StateOffscreen;
        }

        if (detail.IsReadOnly)
        {
            yield return Strings.StateReadOnly;
        }

        if (detail.Control.IsPassword)
        {
            yield return Strings.StatePassword;
        }
    }
}
