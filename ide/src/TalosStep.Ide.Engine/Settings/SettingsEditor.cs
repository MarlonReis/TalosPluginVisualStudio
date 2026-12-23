using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>Explains and changes <c>talosstep.json</c>.</summary>
/// <param name="readProject">Returns the project of a file, or null when it has none.</param>
/// <param name="variable">Returns an environment variable. Test processes receive the environment of this process.</param>
public sealed class SettingsEditor(Func<string, CancellationToken, Task<ProjectSnapshot?>> readProject, Func<string, string?> variable)
{
    public async Task<SettingsResult> ReadAsync(string path, CancellationToken cancellationToken)
    {
        Check(path);
        string? text = await SettingsFile.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        ProjectSnapshot? project = await readProject(path, cancellationToken).ConfigureAwait(false);
        ImmutableArray<CodeSetting> code = project is null ? [] : CodeSettings.Read(project.Sources, cancellationToken);
        string folder = Path.GetDirectoryName(project?.ProjectFile ?? path)!;
        return SettingsAnalyzer.Analyze(text, variable, code, folder, isCodePartial: project is null or { IsPartial: true });
    }

    public Task<SaveSettingsResult> SaveAsync(SaveSettingsRequest request, CancellationToken cancellationToken)
    {
        Check(request.Path);
        return SettingsFile.SaveAsync(request, cancellationToken);
    }

    /// <summary>This process only writes the one file that it is for.</summary>
    private static void Check(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetFileName(path).Equals("talosstep.json", StringComparison.OrdinalIgnoreCase))
        {
            throw new EngineException(ProtocolErrorCodes.InvalidDocument, "The settings file must be the absolute path of a talosstep.json file.");
        }
    }
}
