using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>Asks the helper process about one file. It starts no process for a solution without TalosStep.</summary>
internal sealed class NavigationService(IHostConnection host, ISolutionReader solutions, SolutionCloseWatcher watcher, TimeProvider clock)
{
    /// <summary>The editor asks after each pause in typing, and reading the solution is slow.</summary>
    internal static readonly TimeSpan MissingLifetime = TimeSpan.FromSeconds(30);

    private Answer? known;

    /// <summary>Returns null when the solution does not use TalosStep.</summary>
    /// <exception cref="HostUnavailableException">The helper process cannot answer.</exception>
    public Task<UsageListResult?> ListUsagesAsync(string path, CancellationToken cancellationToken) =>
        AskAsync<UsageListResult>(ProtocolInfo.ListUsagesMethod, new FileRequest { Path = path }, cancellationToken);

    /// <inheritdoc cref="ListUsagesAsync"/>
    public Task<ResultListResult?> ListResultsAsync(string path, CancellationToken cancellationToken) =>
        AskAsync<ResultListResult>(ProtocolInfo.ListResultsMethod, new FileRequest { Path = path }, cancellationToken);

    /// <inheritdoc cref="ListUsagesAsync"/>
    public Task<RenameSentenceResult?> RenameAsync(SourcePosition definition, string oldText, string newText, CancellationToken cancellationToken) =>
        AskAsync<RenameSentenceResult>(
            ProtocolInfo.RenameSentenceMethod,
            new RenameSentenceRequest { Definition = definition, OldText = oldText, NewText = newText },
            cancellationToken);

    private async Task<T?> AskAsync<T>(string method, object request, CancellationToken cancellationToken)
        where T : class =>
        await FindFolderAsync(cancellationToken).ConfigureAwait(false) is { } folder
            ? await host.InvokeAsync<T>(folder, method, request, cancellationToken).ConfigureAwait(false)
            : null;

    private async Task<string?> FindFolderAsync(CancellationToken cancellationToken)
    {
        if (known is { } answer
            && answer.Solution == watcher.Changes
            && (answer.Folder is not null || clock.GetElapsedTime(answer.Time) < MissingLifetime))
        {
            return answer.Folder;
        }

        SolutionInfo solution = await solutions.ReadAsync(cancellationToken).ConfigureAwait(false);
        known = new Answer(solution.TalosStepFolder, watcher.Changes, clock.GetTimestamp());
        return known.Folder;
    }

    private sealed record Answer(string? Folder, int Solution, long Time);
}
