using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Inspection;

/// <summary>Tells which commands work with a control.</summary>
public static class CommandCatalog
{
    private static readonly ImmutableArray<(ControlPattern Pattern, TestCommand Command)> _actions =
    [
        (ControlPattern.Invoke, TestCommand.Click),
        (ControlPattern.Value, TestCommand.Fill),
        (ControlPattern.Selection, TestCommand.Select),
        (ControlPattern.Toggle, TestCommand.SetChecked),
        (ControlPattern.Scroll, TestCommand.Scroll),
    ];

    /// <summary>The commands of a control, actions first.</summary>
    public static ImmutableArray<TestCommand> For(ControlDetail detail) =>
    [
        .. _actions.Where(item => detail.Patterns.Contains(item.Pattern) && !(item.Command == TestCommand.Fill && detail.IsReadOnly))
            .Select(item => item.Command),
        TestCommand.ShouldDisplay,
        TestCommand.ShouldNotDisplay,
        TestCommand.ShouldBeEnabled,
        .. detail.Patterns.Contains(ControlPattern.Value) && !detail.Control.IsPassword ? (IEnumerable<TestCommand>)[TestCommand.ShouldHaveValue] : [],
    ];

    /// <summary>Checks have no scope in the fluent API.</summary>
    public static bool IsCheck(TestCommand command) => command >= TestCommand.ShouldDisplay;
}
