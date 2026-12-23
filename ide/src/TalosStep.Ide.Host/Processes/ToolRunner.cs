using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Host.Processes;

/// <summary>A command to run. Data only travels in <paramref name="Arguments"/>, so no shell ever reads it.</summary>
/// <param name="Program">Absolute path of the program.</param>
/// <param name="Arguments">One item for each argument.</param>
/// <param name="Folder">The working folder.</param>
internal sealed record ToolCommand(string Program, IReadOnlyList<string> Arguments, string Folder);

/// <summary>Runs a short command to its end.</summary>
internal interface IToolRunner
{
    /// <param name="command">What to run.</param>
    /// <param name="write">Receives each line of the output and of the errors. Never at the same time.</param>
    /// <param name="cancellationToken">Ends the command and the processes that it started.</param>
    /// <returns>The exit code, or null when the program could not start.</returns>
    Task<int?> RunAsync(ToolCommand command, Action<string> write, CancellationToken cancellationToken);
}

/// <inheritdoc/>
internal sealed class ToolRunner : IToolRunner
{
    public async Task<int?> RunAsync(ToolCommand command, Action<string> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process process = new() { StartInfo = CreateStartInfo(command) };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return null;
        }

        try
        {
            process.StandardInput.Close();
            Lock gate = new();
            await Task.WhenAll(Pump(process.StandardOutput, gate), Pump(process.StandardError, gate)).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        async Task Pump(StreamReader reader, Lock gate)
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                lock (gate)
                {
                    write(line);
                }
            }
        }
    }

    public static ProcessStartInfo CreateStartInfo(ToolCommand command)
    {
        ProcessStartInfo start = new(command.Program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // The command must never read the messages that this process receives.
            RedirectStandardInput = true,
            WorkingDirectory = command.Folder,
        };
        foreach (string argument in command.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}
