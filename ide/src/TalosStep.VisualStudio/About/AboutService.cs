using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.About;

/// <summary>Text of a prompt and whether it offers the restart action.</summary>
internal sealed record PromptContent(string Text, bool CanRestart);

/// <summary>Collects the versions shown by "About TalosStep".</summary>
internal sealed class AboutService(
    IHostConnection host,
    ISolutionReader solutions,
    IDotnetCommand dotnet,
    Func<CancellationToken, Task<string?>> readVisualStudioVersion,
    string extensionVersion)
{
    public Task<PromptContent> DescribeAsync(CancellationToken cancellationToken) =>
        DescribeAsync(host.ConnectAsync, cancellationToken);

    public Task<PromptContent> RestartAsync(CancellationToken cancellationToken) =>
        DescribeAsync(host.RestartAsync, cancellationToken);

    private async Task<PromptContent> DescribeAsync(
        Func<string, CancellationToken, Task<InitializeResult>> connect,
        CancellationToken cancellationToken)
    {
        SolutionInfo solution = await solutions.ReadAsync(cancellationToken).ConfigureAwait(false);
        string? folder = solution.TalosStepFolder;
        (string helper, bool canRestart) = folder is null
            ? (Strings.HelperNotNeeded, false)
            : await DescribeHelperAsync(connect, folder, cancellationToken).ConfigureAwait(false);
        string? visualStudio = await readVisualStudioVersion(cancellationToken).ConfigureAwait(false);
        // Since .NET 10 a global.json can name folders with an SDK. "dotnet --version" would run the program of that folder.
        string? sdk = SdkFolders.AreNamed(folder) ? null : await dotnet.ReadAsync(["--version"], folder, cancellationToken).ConfigureAwait(false);

        string text = string.Join(
            Environment.NewLine,
            Line(Strings.ExtensionLabel, extensionVersion),
            Line(Strings.HelperLabel, helper),
            Line(Strings.VisualStudioLabel, visualStudio ?? Strings.Unknown),
            Line(Strings.SdkLabel, sdk?.Trim() ?? Strings.Unknown));
        return new PromptContent(text, canRestart);
    }

    private static async Task<(string Text, bool CanRestart)> DescribeHelperAsync(
        Func<string, CancellationToken, Task<InitializeResult>> connect,
        string folder,
        CancellationToken cancellationToken)
    {
        try
        {
            InitializeResult result = await connect(folder, cancellationToken).ConfigureAwait(false);
            return ($"{result.HostVersion} (.NET {result.RuntimeVersion})", false);
        }
        catch (HostUnavailableException exception)
        {
            string message = exception.Failure switch
            {
                HostFailure.RuntimeMissing => Strings.RuntimeMissing,
                HostFailure.IncompatibleProtocol => Strings.IncompatibleProtocol,
                HostFailure.RestartLimitReached => Strings.RestartLimitReached,
                _ => Strings.HelperRejected,
            };
            return (message, true);
        }
    }

    private static string Line(string label, string value) =>
        string.Format(CultureInfo.CurrentCulture, "{0}: {1}", label, value);
}
