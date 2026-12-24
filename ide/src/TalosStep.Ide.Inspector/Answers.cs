using System;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using TalosStep.Core;

namespace TalosStep.Ide.Inspector;

/// <summary>Questions to an application that can close its window, or stop, while it answers.</summary>
internal static class Answers
{
    /// <summary>Returns the answer, or <paramref name="gone"/> when what was asked about does not exist any more.</summary>
    public static T OrGone<T>(Func<T> question, T gone)
    {
        try
        {
            return question();
        }
        catch (Exception exception) when (IsGone(exception))
        {
            return gone;
        }
    }

    /// <summary>Returns the answer, or <paramref name="ambiguous"/> when the framework found more than one control.</summary>
    public static T OrAmbiguous<T>(Func<T> question, T ambiguous)
    {
        try
        {
            return question();
        }
        catch (InvalidOperationException exception) when (exception.Data["Code"] is "AmbiguousElement")
        {
            return ambiguous;
        }
    }

    /// <summary>What Windows, UI Automation and the framework throw for a window, a control or a process that closed or does not answer.</summary>
    private static bool IsGone(Exception exception) => exception
        is ElementNotAvailableException or ExternalException or InvalidOperationException or ArgumentException or TimeoutException or InfrastructureException;
}
