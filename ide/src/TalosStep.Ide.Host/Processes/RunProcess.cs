using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Platform;

namespace TalosStep.Ide.Host.Processes;

/// <summary>A program that this extension started and that it can stop.</summary>
internal interface IRunProcess : IDisposable
{
    /// <summary>Ends with the exit code, after the last line of the output.</summary>
    Task<int> Exit { get; }

    /// <summary>Asks for a normal end, as Ctrl+C does.</summary>
    void Interrupt();

    /// <summary>Ends the program and every process that it started.</summary>
    /// <returns>The processes that may still be open.</returns>
    IReadOnlyList<ProcessIdentity> End();

    /// <summary>Returns the identity of a process when this program started it.</summary>
    ProcessIdentity? FindChild(int processId);
}

/// <summary>Starts programs.</summary>
internal interface IRunProcessStarter
{
    /// <returns>The program, or null when it could not start.</returns>
    IRunProcess? Start(ToolCommand command, IReadOnlyDictionary<string, string> variables, Action<string> write);
}

/// <inheritdoc/>
internal sealed class RunProcessStarter(IProcessTable table) : IRunProcessStarter
{
    public IRunProcess? Start(ToolCommand command, IReadOnlyDictionary<string, string> variables, Action<string> write)
    {
        ProcessStartInfo start = ToolRunner.CreateStartInfo(command);
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }

        PlatformProcesses.Separate(start);
        Process process = new() { StartInfo = start };
        try
        {
            process.Start();
            process.StandardInput.Close();
            return new RunProcess(process, table, write);
        }
        catch (Win32Exception)
        {
            process.Dispose();
            return null;
        }
    }
}

/// <inheritdoc/>
internal sealed class RunProcess : IRunProcess
{
    /// <summary>A process that stays open can keep the output open too, so the last lines have a limit.</summary>
    private static readonly TimeSpan LastLinesTime = TimeSpan.FromSeconds(2);

    private readonly Process process;
    private readonly IProcessTable table;
    private readonly Lock gate = new();
    private readonly Dictionary<int, ProcessIdentity> known = [];
    private readonly CancellationTokenSource closed = new();
    private readonly nint job;

    public RunProcess(Process process, IProcessTable table, Action<string> write)
    {
        this.process = process;
        this.table = table;
        job = PlatformProcesses.Guard(process);

        // The table does not show a process that already ended.
        ProcessIdentity root = table.Find(process.Id) ?? new ProcessIdentity(process.Id, DateTime.UtcNow, Path.GetFileNameWithoutExtension(process.StartInfo.FileName));
        known.Add(root.Id, root);
        Exit = WaitAsync(Task.WhenAll(PumpAsync(process.StandardOutput, write), PumpAsync(process.StandardError, write)));
    }

    public Task<int> Exit { get; }

    public void Interrupt() => PlatformProcesses.Interrupt(process.Id, [.. Refresh().Select(item => item.Id)]);

    public IReadOnlyList<ProcessIdentity> End()
    {
        List<ProcessIdentity> left = [];
        HashSet<int> ended = [];

        // A process can start another one while the tree is ending, so the second look finds what is new.
        EndNew();
        EndNew();
        return left;

        void EndNew()
        {
            foreach (ProcessIdentity item in Refresh().Where(item => ended.Add(item.Id)))
            {
                if (!table.End(item))
                {
                    left.Add(item);
                }
            }
        }
    }

    public ProcessIdentity? FindChild(int processId) => Refresh().FirstOrDefault(item => item.Id == processId);

    public void Dispose()
    {
        PlatformProcesses.Release(job);
        closed.Cancel();
        process.Dispose();
    }

    /// <summary>
    /// Adds the new processes of the tree. The ones found before stay, because a process whose parent ended no longer shows where it came
    /// from. A child never starts before its parent, so an ID that the system used again does not join the tree.
    /// </summary>
    private IReadOnlyList<ProcessIdentity> Refresh()
    {
        ILookup<int, int> children = table.Read().ToLookup(item => item.Parent, item => item.Id);
        lock (gate)
        {
            Queue<ProcessIdentity> pending = new(known.Values);
            while (pending.TryDequeue(out ProcessIdentity? parent))
            {
                foreach (int id in children[parent.Id].Where(id => !known.ContainsKey(id)))
                {
                    if (table.Find(id) is { } child && child.StartedUtc >= parent.StartedUtc)
                    {
                        known.Add(id, child);
                        pending.Enqueue(child);
                    }
                }
            }

            return [.. known.Values];
        }
    }

    private async Task<int> WaitAsync(Task output)
    {
        await process.WaitForExitAsync();
        closed.CancelAfter(LastLinesTime);
        await output.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return process.ExitCode;
    }

    private async Task PumpAsync(StreamReader reader, Action<string> write)
    {
        // Lines that are already there must not be shown while the caller still starts the program.
        await Task.Yield();
        while (await reader.ReadLineAsync(closed.Token) is { } line)
        {
            lock (gate)
            {
                write(line);
            }
        }
    }
}
