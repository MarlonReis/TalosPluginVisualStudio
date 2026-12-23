using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Runs <c>dotnet msbuild</c> without a target, so nothing is compiled and nothing is written.</summary>
internal sealed class DotnetEvaluator(string dotnetPath, TimeSpan timeout) : IMsBuildEvaluator
{
    private const string Items =
        "-getItem:Compile,None,Content,EmbeddedResource,AdditionalFiles,ProjectReference,PackageReference,Reference,Using";

    private const string Properties = "-getProperty:TargetFramework,TargetFrameworks,DefineConstants,ProjectAssetsFile";


    public async Task<JsonElement?> EvaluateAsync(string projectFile, string? framework, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using Process process = new() { StartInfo = CreateStartInfo(projectFile, framework) };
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
            // The error stream can hold text of the project, so it is read and dropped.
            Task<string> output = process.StandardOutput.ReadToEndAsync(limit.Token);
            Task errors = process.StandardError.ReadToEndAsync(limit.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(await output.ConfigureAwait(false)) : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static JsonElement? Parse(string output)
    {
        try
        {
            return JsonElement.Parse(output);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private ProcessStartInfo CreateStartInfo(string projectFile, string? framework)
    {
        ProcessStartInfo info = new(dotnetPath)
        {
            WorkingDirectory = Path.GetDirectoryName(projectFile),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            UseShellExecute = false,
            Environment =
            {
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                ["DOTNET_NOLOGO"] = "1",
            },
        };
        // A response file of the solution could ask for a target, and a target runs commands. An evaluation needs none.
        foreach (string argument in (string[])["msbuild", projectFile, "-noAutoResponse", "-nologo", "-nodeReuse:false", Items, Properties])
        {
            info.ArgumentList.Add(argument);
        }

        if (framework is not null)
        {
            info.ArgumentList.Add("-property:TargetFramework=" + framework);
        }

        return info;
    }
}
