using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Live;

/// <summary>Turns the fixed words of the framework into sentences. The words themselves are never translated on the way.</summary>
internal static class LiveTexts
{
    private static readonly HashSet<string> _failures = new(StringComparer.Ordinal)
    {
        "TimeoutException", "DispatchException", "InfrastructureException", "OperationCanceledException", "TaskCanceledException",
    };

    private static readonly HashSet<string> _causes = new(StringComparer.Ordinal)
    {
        "CommandFailed", "CommandTimeout", "DependencyExited", "DependencyTimeout", "ApplicationFailed", "ApplicationForcedExit",
        "ProcessExitUnconfirmed", "ApplicationAlreadyRunning", "AttemptTimeout",
    };

    private static readonly HashSet<string> _states = new(StringComparer.Ordinal) { "Passed", "Ready", "Started", "Exited", "ForcedExit" };

    /// <summary>The name that the user writes in C# for an operation.</summary>
    public static string Command(LiveCommand command)
    {
        string name = command.Operation switch
        {
            "Display" => "ShouldDisplay",
            "Missing" => "ShouldNotDisplay",
            "Enabled" => "ShouldBeEnabled",
            "Value" => "ShouldHaveValue",
            "Screenshot" => "CaptureScreenshot",
            "Fixture" => "Arrange",
            _ => command.Operation,
        };
        return command.Operation == "Fixture" ? name : name + " " + command.Selector;
    }

    /// <summary>Why a step failed, with the type name for a search.</summary>
    public static string Failure(string type) => $"{Strings.Get(_failures.Contains(type) ? "Failure" + type : "FailureOther")} ({type})";

    /// <summary>What a cause of the lifecycle means and what to do, or null.</summary>
    public static string? Cause(string? code) => code is not null && _causes.Contains(code) ? $"{code}: {Strings.Get("Cause" + code)}" : null;

    public static string State(LiveProcess process) => _states.Contains(process.State) ? Strings.Get("Process" + process.State)
        : process.State == "ExitUnconfirmed" ? Strings.ProcessExitUnconfirmed
        : Strings.ProcessFailed;

    /// <summary>The process ID, the time and the exit code, as far as they are known.</summary>
    public static string Facts(LiveProcess process) => string.Join(", ", new[]
    {
        process.ProcessId is { } id ? UsageText.Format(Strings.LivePid, id.ToString(CultureInfo.InvariantCulture)) : null,
        Seconds(process.DurationMs),
        process.ExitCode is { } code ? UsageText.Format(Strings.LiveExitCode, code.ToString(CultureInfo.InvariantCulture)) : null,
    }.OfType<string>());

    public static string Seconds(double milliseconds) => UsageText.Format(Strings.LiveSeconds, Number(milliseconds));

    /// <summary>The time of a command. A running one shows how much of its limit it used.</summary>
    public static string Time(LiveCommand command, DateTime utcNow)
    {
        if (command.State != LiveState.Running)
        {
            return command.State == LiveState.Unknown ? Strings.LiveUnknown : Seconds(command.DurationMs);
        }

        double elapsed = Since(command.StartedUtc, utcNow);
        return command.LimitMs is { } limit
            ? UsageText.Format(Strings.LiveOfLimit, Number(elapsed), (limit / 1000).ToString("0.#", CultureInfo.CurrentCulture))
            : Seconds(elapsed);
    }

    /// <summary>The milliseconds since the start, and none when the clocks of both processes differ a little.</summary>
    public static double Since(DateTime startedUtc, DateTime utcNow) =>
        new[] { TimeSpan.Zero, utcNow - startedUtc }.Max().TotalMilliseconds;

    /// <summary>What the user must know about the source of the steps, or an empty text.</summary>
    public static string View(LiveCase item, bool isOver) => item.View switch
    {
        LiveView.Lost when !isOver => Strings.LiveLost,
        LiveView.Lost => item.IsFromEvidence ? Strings.LiveLostCompleted : Strings.LiveLostIncomplete,
        LiveView.Unavailable => item.IsFromEvidence ? Strings.LiveUnavailableCompleted : Strings.LiveUnavailable,
        _ => string.Empty,
    };

    private static string Number(double milliseconds) => (milliseconds / 1000).ToString("0.0", CultureInfo.CurrentCulture);
}
