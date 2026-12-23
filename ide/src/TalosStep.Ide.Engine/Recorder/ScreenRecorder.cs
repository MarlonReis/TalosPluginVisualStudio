using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>A change that the application reported.</summary>
/// <param name="Command">The command that causes the same change.</param>
/// <param name="ControlId">The control.</param>
/// <param name="Argument">The text, the item, the state or the percentage. Always null for a password.</param>
/// <param name="SinceInput">How long ago the user last used the mouse or the keyboard.</param>
/// <param name="IsTouched">The control has the focus or is under the pointer.</param>
public sealed record ScreenEvent(TestCommand Command, string ControlId, string? Argument, TimeSpan SinceInput, bool IsTouched);

/// <summary>Records one window. It only listens, and it has no way to send input.</summary>
/// <param name="masks">The AutomationIds that the suite masks.</param>
public sealed class ScreenRecorder(IReadOnlyCollection<string> masks)
{
    /// <summary>A change that comes later was the work of the application.</summary>
    private static readonly TimeSpan _reaction = TimeSpan.FromSeconds(1);

    private readonly Lock gate = new();
    private readonly RecordingBuilder builder = new();

    // What is known stays known, because a dialog can close before its event arrives.
    private readonly Dictionary<string, (ControlDetail Detail, SelectorSuggestion? Suggestion)> known = [];
    private bool isActive = true;

    /// <summary>Remembers the controls of the screen with their selectors. The recorder calls it at the start and after each change.</summary>
    public void Learn(ScreenIndex index)
    {
        foreach (ScreenNode node in index.Nodes.Where(node => node.Patterns.Count > 0))
        {
            ControlDetail detail = index.Read(node.Control.Id)!;
            SelectorSuggestion? suggestion = SelectorAdvisor.Advise(detail, masks, index.Find).FirstOrDefault();
            lock (gate)
            {
                known[node.Control.Id] = (detail, suggestion);
            }
        }
    }

    /// <summary>A control that appeared after the last <see cref="Learn"/> is not known yet.</summary>
    public bool Knows(string controlId)
    {
        lock (gate)
        {
            return known.ContainsKey(controlId);
        }
    }

    public void Add(ScreenEvent item)
    {
        lock (gate)
        {
            if (!isActive)
            {
                return;
            }

            bool isKnown = known.TryGetValue(item.ControlId, out (ControlDetail Detail, SelectorSuggestion? Suggestion) found);
            builder.Add(new ScreenAction(item.Command, isKnown ? found.Detail : null, found.Suggestion)
            {
                Argument = item.Argument,
                IsByPerson = item.IsTouched && item.SinceInput <= _reaction,
            });
        }
    }

    public DoubtReason? AddCheck(ScreenAction check)
    {
        lock (gate)
        {
            return builder.AddCheck(check);
        }
    }

    public RecordingState Read()
    {
        lock (gate)
        {
            return builder.Read(isActive);
        }
    }

    public RecordedStep Include(int number)
    {
        lock (gate)
        {
            return builder.Include(number);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            isActive = false;
        }
    }
}
