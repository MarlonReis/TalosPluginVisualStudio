using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>The "dotnet" command that is installed on the computer.</summary>
internal interface IDotnetCommand
{
    /// <summary>Gets the absolute path, or null when the command is not installed.</summary>
    string? Path { get; }

    /// <summary>Runs the command and returns its output, or null when it fails.</summary>
    Task<string?> ReadAsync(IReadOnlyList<string> arguments, string? folder, CancellationToken cancellationToken);
}

internal sealed class DotnetCommand(string? path) : IDotnetCommand
{
    public string? Path { get; } = path;

    /// <summary>
    /// Searches the absolute entries of PATH and then the default folder. Windows would also search the
    /// current folder, which could run a program stored next to the user's solution.
    /// </summary>
    public static string? Find(string? searchPath, string programFiles, string fileName, Func<string, bool> exists) =>
        (searchPath ?? string.Empty)
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(System.IO.Path.Combine(programFiles, "dotnet"))
            .Select(folder => folder.Trim('"'))
            .Where(System.IO.Path.IsPathFullyQualified)
            .Select(folder => System.IO.Path.Combine(folder, fileName))
            .FirstOrDefault(exists);

    private static string FileName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static DotnetCommand Installed() => new(Find(
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        FileName,
        File.Exists));

    public async Task<string?> ReadAsync(IReadOnlyList<string> arguments, string? folder, CancellationToken cancellationToken)
    {
        if (Path is null)
        {
            return null;
        }

        using Process process = new() { StartInfo = CreateStartInfo(Path, arguments, folder) };
        process.Start();
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(output, error);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 ? await output : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string program, IReadOnlyList<string> arguments, string? folder)
    {
        ProcessStartInfo start = new(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // The command must never read the input of the process that hosts the extension.
            RedirectStandardInput = true,
            WorkingDirectory = folder ?? string.Empty,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}
