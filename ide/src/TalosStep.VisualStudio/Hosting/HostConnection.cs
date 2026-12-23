using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Hosting;

/// <inheritdoc cref="IHostConnection"/>
/// <remarks>A crash is repaired by the next request, so an idle solution never starts processes in a loop.</remarks>
/// <param name="readTrust">Reads the folders whose projects MSBuild may evaluate. Without it, there is none.</param>
internal sealed class HostConnection(
    IHostLauncher launcher,
    RestartBudget budget,
    OpenDocuments documents,
    IExtensionLog log,
    Func<CancellationToken, Task<string>>? readTrust = null) : IHostConnection
{
    private readonly ReentrantSemaphore gate = ReentrantSemaphore.Create(
        1, joinableTaskContext: null, ReentrantSemaphore.ReentrancyMode.NotRecognized);

    private readonly CancellationTokenSource disposal = new();
    private IHostSession? session;
    private InitializeResult? details;
    private string? sessionFolder;
    private string sessionTrust = string.Empty;
    private int sentVersion;
    private bool recovering;
    private bool limitReached;

    public Task<InitializeResult> ConnectAsync(string solutionFolder, CancellationToken cancellationToken) =>
        RunExclusiveAsync(token => ConnectCoreAsync(solutionFolder, token), cancellationToken);

    public async Task<T> InvokeAsync<T>(string solutionFolder, string method, object request, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                // Other requests can run at the same time, but the documents must arrive in order.
                IHostSession? current = null;
                await RunExclusiveAsync(
                    async token =>
                    {
                        InitializeResult result = await ConnectCoreAsync(solutionFolder, token).ConfigureAwait(false);
                        current = session!;
                        await SendDocumentsAsync(current, token).ConfigureAwait(false);
                        return result;
                    },
                    cancellationToken).ConfigureAwait(false);
                return await current!.InvokeAsync<T>(method, request, cancellationToken).ConfigureAwait(false);
            }
            catch (HostStartException exception) when (attempt == 1 && !IsAboutRuns(method))
            {
                // The next attempt starts a new process, within the limit.
                log.Write($"The helper process did not answer: {exception.Message}");
            }
            catch (HostStartException exception)
            {
                throw new HostUnavailableException(HostFailure.Rejected, exception.Message, exception);
            }
        }
    }

    /// <summary>A request about runs is never sent twice: the first one may already have started tests, and the next process does not know them.</summary>
    private static bool IsAboutRuns(string method) => method.StartsWith(ProtocolInfo.RunMethods, StringComparison.Ordinal);

    public Task<InitializeResult> RestartAsync(string solutionFolder, CancellationToken cancellationToken) =>
        RunExclusiveAsync(
            async token =>
            {
                await EndSessionAsync().ConfigureAwait(false);
                budget.Reset();
                recovering = false;
                limitReached = false;
                return await ConnectCoreAsync(solutionFolder, token).ConfigureAwait(false);
            },
            cancellationToken);

    public Task StopAsync() => gate.ExecuteAsync(async () =>
    {
        await EndSessionAsync().ConfigureAwait(false);
        recovering = false;
    });

    public async ValueTask DisposeAsync()
    {
        // Cancels a start in progress, so closing the IDE does not wait for its timeout.
        await disposal.CancelAsync().ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);
    }

    private async Task<InitializeResult> RunExclusiveAsync(
        Func<CancellationToken, Task<InitializeResult>> action,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposal.Token);
        return await gate.ExecuteAsync(
            async () => await action(linked.Token).ConfigureAwait(false),
            linked.Token).ConfigureAwait(false);
    }

    private async Task<InitializeResult> ConnectCoreAsync(string solutionFolder, CancellationToken cancellationToken)
    {
        // A change of the option counts at once, because taking the trust back must stop the evaluation.
        string trust = await ReadTrustAsync(cancellationToken).ConfigureAwait(false);
        if (session is { IsAlive: true } && sessionFolder == solutionFolder && sessionTrust == trust)
        {
            return details!;
        }

        if (session is { IsAlive: false })
        {
            log.Write("The helper process ended unexpectedly.");
            recovering = true;
        }

        await EndSessionAsync().ConfigureAwait(false);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (limitReached || (recovering && !budget.TryTake()))
            {
                limitReached = true;
                throw new HostUnavailableException(
                    HostFailure.RestartLimitReached,
                    "The helper process failed too many times. Use Restart TalosStep to try again.");
            }

            try
            {
                return await StartAsync(solutionFolder, trust, cancellationToken).ConfigureAwait(false);
            }
            catch (HostStartException exception)
            {
                log.Write($"The helper process did not start: {exception.Message}");
                recovering = true;
            }
        }
    }

    private async Task<InitializeResult> StartAsync(string solutionFolder, string trust, CancellationToken cancellationToken)
    {
        IHostSession started = await launcher.LaunchAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            InitializeRequest request = new()
            {
                ProtocolVersion = ProtocolInfo.Version,
                SolutionFolder = solutionFolder,
                TrustedFolders = trust,
            };
            InitializeResult result = await started.InitializeAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.ProtocolVersion != ProtocolInfo.Version)
            {
                throw new HostUnavailableException(
                    HostFailure.IncompatibleProtocol,
                    $"The helper process uses protocol version {result.ProtocolVersion}, but the extension uses version {ProtocolInfo.Version}.");
            }

            session = started;
            sentVersion = 0;
            sessionFolder = solutionFolder;
            sessionTrust = trust;
            details = result;
            recovering = false;
            log.Write($"The helper process {result.HostVersion} is running.");
            return result;
        }
        finally
        {
            if (session != started)
            {
                await started.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<string> ReadTrustAsync(CancellationToken cancellationToken)
    {
        if (readTrust is null)
        {
            return string.Empty;
        }

        try
        {
            return await readTrust(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"The options cannot be read, so no project is evaluated: {exception.GetType().Name}.");
            return string.Empty;
        }
    }

    private async Task SendDocumentsAsync(IHostSession current, CancellationToken cancellationToken)
    {
        (int version, IReadOnlyList<DocumentChange> changes) = documents.Since(sentVersion);
        if (changes.Count > 0)
        {
            await current.InvokeAsync<bool>(ProtocolInfo.ChangeDocumentsMethod, new ChangeDocumentsRequest { Changes = changes }, cancellationToken)
                .ConfigureAwait(false);
            sentVersion = version;
        }
    }

    private async Task EndSessionAsync()
    {
        if (session is { } current)
        {
            session = null;
            await current.DisposeAsync().ConfigureAwait(false);
        }
    }
}
