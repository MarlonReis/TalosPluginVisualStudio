using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Starts "dotnet TalosStep.Ide.Host.dll" in one of its modes.</summary>
internal sealed class HostProgram(IDotnetCommand dotnet, string assembly, IExtensionLog log, string framework = DotnetRuntime.Base)
{
    /// <param name="arguments">The mode and its options.</param>
    /// <param name="usesStreams">True when the caller talks through the standard input and output.</param>
    /// <param name="cancellationToken">Stops the search for the runtime.</param>
    /// <exception cref="HostUnavailableException">The .NET 10 runtime is missing.</exception>
    /// <exception cref="HostStartException">The files of the helper process are missing.</exception>
    public async Task<Process> StartAsync(IEnumerable<string> arguments, bool usesStreams, CancellationToken cancellationToken)
    {
        string? runtimes = await dotnet.ReadAsync(["--list-runtimes"], null, cancellationToken).ConfigureAwait(false);
        if (dotnet.Path is not { } dotnetPath || !DotnetRuntime.IsInstalled(runtimes, framework))
        {
            throw new HostUnavailableException(
                HostFailure.RuntimeMissing,
                $"The .NET {DotnetRuntime.RequiredMajor} runtime was not found.");
        }

        if (!File.Exists(assembly))
        {
            throw new HostStartException("The helper process files are missing from the extension folder.");
        }

        ProcessStartInfo start = new(dotnetPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = usesStreams,
            RedirectStandardOutput = usesStreams,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(assembly),
        };
        start.ArgumentList.Add(assembly);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process = new() { StartInfo = start };
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is { } text)
            {
                log.Write($"[host] {text}");
            }
        };
        process.Start();
        process.BeginErrorReadLine();
        return process;
    }
}
