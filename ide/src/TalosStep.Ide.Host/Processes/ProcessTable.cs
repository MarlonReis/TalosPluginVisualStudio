using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using TalosStep.Ide.Platform;

namespace TalosStep.Ide.Host.Processes;

/// <summary>One process. The ID and the start time together never name another one.</summary>
internal sealed record ProcessIdentity(int Id, DateTime StartedUtc, string Name)
{
    /// <summary>The text for the user when the process may still be open.</summary>
    public override string ToString() => $"{Name} ({Id.ToString(CultureInfo.InvariantCulture)})";
}

/// <summary>Reads and ends processes of the system.</summary>
internal interface IProcessTable
{
    /// <summary>The ID and the parent ID of every process.</summary>
    IReadOnlyList<(int Id, int Parent)> Read();

    /// <summary>Returns null when the process ended or cannot be read.</summary>
    ProcessIdentity? Find(int id);

    /// <summary>Ends one process if it is still the same one, and waits for a moment.</summary>
    /// <returns>False when nothing confirms that it ended.</returns>
    bool End(ProcessIdentity process);
}

/// <inheritdoc/>
internal sealed class ProcessTable : IProcessTable
{
    private static readonly TimeSpan ExitTime = TimeSpan.FromSeconds(5);

    public static ProcessTable Current { get; } = new();

    public IReadOnlyList<(int Id, int Parent)> Read() => PlatformProcesses.Read();

    public ProcessIdentity? Find(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return new ProcessIdentity(id, process.StartTime.ToUniversalTime(), process.ProcessName);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    public bool End(ProcessIdentity process)
    {
        try
        {
            using Process current = Process.GetProcessById(process.Id);

            // The system can give the ID of a process that ended to a new one.
            if (current.StartTime.ToUniversalTime() != process.StartedUtc)
            {
                return true;
            }

            current.Kill();
            return current.WaitForExit(ExitTime);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // It already ended.
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
