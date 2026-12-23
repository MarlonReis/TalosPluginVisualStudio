using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>Something that happened in the application.</summary>
/// <param name="Command">The command that repeats it.</param>
/// <param name="Control">The control, or null when it disappeared first.</param>
/// <param name="Suggestion">The best selector, or null when none finds only this control.</param>
public sealed record ScreenAction(TestCommand Command, ControlDetail? Control, SelectorSuggestion? Suggestion)
{
    /// <summary>The text, the item, the state or the percentage. Null for a password.</summary>
    public string? Argument { get; init; }

    /// <summary>The user used the mouse or the keyboard on this control just before.</summary>
    public bool IsByPerson { get; init; }
}

/// <summary>Turns what happened into commands. It keeps typed texts, but only gives one away when the user asks for it.</summary>
public sealed class RecordingBuilder
{
    private const int MostSteps = 1000;

    private readonly List<(RecordedStep Step, string ControlId, string? Value)> steps = [];
    private readonly List<RecordingDoubt> doubts = [];
    private ScreenAction? scroll;

    /// <summary>Adds what the user did, or lists it as a doubt.</summary>
    public void Add(ScreenAction action)
    {
        if (action.Command == TestCommand.Scroll)
        {
            // Only the next action tells if the scroll was necessary.
            scroll = action.IsByPerson ? action : scroll;
            return;
        }

        if (ReasonAgainst(action) is { } reason)
        {
            Doubt(action, reason);
            return;
        }

        if (scroll is { Control: { } container } && action.Control!.Ancestors.Any(item => item.Id == container.Control.Id))
        {
            if (scroll.Suggestion is null)
            {
                Doubt(scroll, DoubtReason.NoSelector);
            }
            else
            {
                Append(scroll);
            }
        }

        scroll = null;
        Append(action);
    }

    /// <summary>Adds a check that the user asked for. Null means that it was added.</summary>
    public DoubtReason? AddCheck(ScreenAction check)
    {
        DoubtReason? reason = ReasonAgainst(check with { IsByPerson = true })
            ?? (check.Suggestion!.Scopes.Count > 0 ? DoubtReason.CheckNeedsScope : null);
        if (reason is null)
        {
            Append(check);
        }

        return reason;
    }

    /// <summary>The recording without the typed texts.</summary>
    public RecordingState Read(bool isActive) => new(isActive, [.. steps.Select(item => item.Step)], [.. doubts])
    {
        HasCheck = steps.Any(item => CommandCatalog.IsCheck(item.Step.Command)),
    };

    /// <summary>Returns the text of one step after the user asked for it.</summary>
    /// <exception cref="EngineException">There is no such text, or it belongs to a password field.</exception>
    public RecordedStep Include(int number)
    {
        (RecordedStep Step, string ControlId, string? Value) found = steps.FirstOrDefault(item => item.Step.Number == number);
        if (found.Step is not { NeedsValue: true })
        {
            throw new EngineException(ProtocolErrorCodes.NoRecording, "The recording has no text with this number.");
        }

        return found is { Step.IsSecret: false, Value: { } value }
            ? found.Step with { Argument = value, NeedsValue = false }
            : throw new EngineException(ProtocolErrorCodes.SecretValue, "The text of a password field is never read.");
    }

    private static DoubtReason? ReasonAgainst(ScreenAction action) =>
        action.Control is null ? DoubtReason.Gone
        : !action.IsByPerson ? DoubtReason.NotByPerson
        : action.Suggestion is null ? DoubtReason.NoSelector
        : null;

    private static bool IsText(TestCommand command) => command is TestCommand.Fill or TestCommand.ShouldHaveValue;

    private void Doubt(ScreenAction action, DoubtReason reason)
    {
        RecordingDoubt doubt = new(action.Command, NameOf(action.Control?.Control), reason);
        if (!doubts.Contains(doubt) && doubts.Count < MostSteps)
        {
            doubts.Add(doubt);
        }
    }

    private static string NameOf(ScreenControl? control) =>
        control is null ? string.Empty
        : control.Name.Length > 0 ? control.Name
        : control.AutomationId.Length > 0 ? "#" + control.AutomationId
        : control.Type;

    private void Append(ScreenAction action)
    {
        ScreenControl control = action.Control!.Control;
        bool isText = IsText(action.Command);
        RecordedStep step = new()
        {
            Number = steps.Count == 0 ? 1 : steps[^1].Step.Number + 1,
            Command = action.Command,
            Selector = action.Suggestion!.Selector,
            Scopes = action.Suggestion.Scopes,
            Argument = isText ? null : action.Argument,
            NeedsValue = isText,
            IsSecret = isText && control.IsPassword,
            Control = NameOf(control),
        };

        // Typing sends an event for each letter, and the arrow keys select each item on the way. Only the last state counts.
        if (steps.Count > 0 && steps[^1].ControlId == control.Id && steps[^1].Step.Command == action.Command
            && action.Command is (TestCommand.Fill or TestCommand.Select or TestCommand.SetChecked))
        {
            step = step with { Number = steps[^1].Step.Number };
            steps.RemoveAt(steps.Count - 1);
        }

        if (steps.Count < MostSteps)
        {
            steps.Add((step, control.Id, control.IsPassword ? null : action.Argument));
        }
    }

    /// <summary>The text of a percentage for <c>Scroll</c>.</summary>
    public static string PercentOf(double percent) =>
        ((int)Math.Clamp(Math.Round(percent), 0, 100)).ToString(CultureInfo.InvariantCulture);
}
