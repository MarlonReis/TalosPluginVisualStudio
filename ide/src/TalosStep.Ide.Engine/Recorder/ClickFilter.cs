using System;
using System.Threading;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>
/// Tells which reports of a click are new. A button of Windows Forms does not say that it was invoked. It only reports its name again, and
/// older versions do both.
/// </summary>
public sealed class ClickFilter
{
    /// <summary>The two reports of one click come together. A person needs longer for the next one.</summary>
    private static readonly TimeSpan _oneClick = TimeSpan.FromMilliseconds(300);

    private readonly Lock gate = new();
    private (string ControlId, bool IsInvoked, TimeSpan Time)? last;

    /// <param name="controlId">The button.</param>
    /// <param name="isInvoked">It said that it was invoked, so two of these are always two clicks.</param>
    /// <param name="now">A clock that only goes forward.</param>
    public bool IsNew(string controlId, bool isInvoked, TimeSpan now)
    {
        lock (gate)
        {
            if (last is { } known && known.ControlId == controlId && !(isInvoked && known.IsInvoked) && now - known.Time < _oneClick)
            {
                return false;
            }

            last = (controlId, isInvoked, now);
            return true;
        }
    }
}
