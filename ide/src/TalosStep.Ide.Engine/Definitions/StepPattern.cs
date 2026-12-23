using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>What a pattern did with one text.</summary>
internal enum PatternResult
{
    NoMatch,
    Match,
    TimedOut,

    /// <summary>The pattern was too slow before, so it was not tried.</summary>
    Unknown,
}

/// <summary>A regular expression with the options and the time limit of the framework.</summary>
internal sealed class StepPattern(Regex regex)
{
    /// <summary>After this many timeouts the pattern is not tried again, so one bad pattern cannot stop the analysis.</summary>
    internal const int MaxTimeouts = 3;

    private int timeouts;

    /// <summary>Returns null when the framework would refuse the pattern.</summary>
    public static StepPattern? TryCreate(string pattern)
    {
        try
        {
            return new StepPattern(new Regex(
                @"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public PatternResult Match(string text)
    {
        if (Volatile.Read(ref timeouts) >= MaxTimeouts)
        {
            return PatternResult.Unknown;
        }

        try
        {
            return regex.IsMatch(text) ? PatternResult.Match : PatternResult.NoMatch;
        }
        catch (RegexMatchTimeoutException)
        {
            Interlocked.Increment(ref timeouts);
            return PatternResult.TimedOut;
        }
    }
}
