#pragma warning disable VSEXTPREVIEW_LSP // The language server API is a preview in 17.14. docs/architecture.md records the risk.
using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.LanguageServer;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.RpcContracts.LanguageServerProvider;
using Microsoft.VisualStudio.Threading;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>
/// Connects the feature files to the language server. The server decides by project, so a feature outside a TalosStep project only gets
/// the colors.
/// </summary>
[VisualStudioContribution]
internal sealed class GherkinLanguageServer : LanguageServerProvider
{
    private readonly EditorServer server;
    private readonly OutputLog log;
    private readonly ReentrantSemaphore gate = ReentrantSemaphore.Create(
        1, joinableTaskContext: null, ReentrantSemaphore.ReentrancyMode.NotRecognized);

    private EditorOptions? options;
    private IDisposable? subscription;

    public GherkinLanguageServer(EditorServer server, OutputLog log)
    {
        this.server = server;
        this.log = log;
        server.Failed += OnFailed;
        server.RestartRequested += Restart;
    }

    [VisualStudioContribution]
    public static DocumentTypeConfiguration GherkinDocumentType => new("talosstep-gherkin")
    {
        FileExtensions = [".feature"],
        BaseDocumentType = LanguageServerBaseDocumentType,
    };

    /// <inheritdoc/>
    public override LanguageServerProviderConfiguration LanguageServerProviderConfiguration => new(
        "%TalosStep.Editor.DisplayName%",
        [DocumentFilter.FromDocumentType(GherkinDocumentType)]);

    /// <inheritdoc/>
    public override async Task<IDuplexPipe?> CreateServerConnectionAsync(CancellationToken cancellationToken)
    {
        IDuplexPipe? connection = null;
        await gate.ExecuteAsync(
            async () =>
            {
                options = await ReadOptionsAsync(cancellationToken).ConfigureAwait(false);
                connection = await server.StartAsync(options, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <inheritdoc/>
    public override Task OnServerInitializationResultAsync(
        ServerInitializationResult serverInitializationResult,
        LanguageServerInitializationFailureInfo? initializationFailureInfo,
        CancellationToken cancellationToken)
    {
        if (serverInitializationResult == ServerInitializationResult.Failed && options?.IsEnabled != false)
        {
            log.Write("Visual Studio could not start the language server.");
            server.ReportFailure();
        }

        return base.OnServerInitializationResultAsync(serverInitializationResult, initializationFailureInfo, cancellationToken);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing)
        {
            server.Failed -= OnFailed;
            server.RestartRequested -= Restart;
            subscription?.Dispose();
            gate.Dispose();
        }

        base.Dispose(isDisposing);
    }

    private async Task<EditorOptions> ReadOptionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            subscription ??= await EditorSettings.SubscribeAsync(Extensibility, OnOptionsChanged, CancellationToken.None).ConfigureAwait(false);
            return await EditorSettings.ReadAsync(Extensibility, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"The settings are not available: {exception.GetType().Name}.");
            return EditorOptions.Default;
        }
    }

    private void OnOptionsChanged(EditorOptions changed)
    {
        // The subscription also reports the values that are already in use.
        if (options is null || options == changed)
        {
            return;
        }

        options = changed;
        Restart();
    }

    /// <summary>Visual Studio ends the connection when the provider is off and asks for a new one when it is on again.</summary>
    private void Restart()
    {
        Enabled = false;
        Enabled = options?.IsEnabled != false;
    }

    private void OnFailed(string message)
    {
        // Without this, Visual Studio could start a server that fails again and again.
        Enabled = false;
        _ = AskAsync(message);
    }

    private async Task AskAsync(string message)
    {
        try
        {
            PromptOptions<bool> choices = new()
            {
                Choices = { { Strings.RestartAction, true }, { Strings.CloseAction, false } },
                DismissedReturns = false,
            };
            if (await Extensibility.Shell().ShowPromptAsync(message, choices, CancellationToken.None).ConfigureAwait(false))
            {
                Restart();
            }
        }
        catch (Exception exception)
        {
            // Last barrier of a background task. Visual Studio may be closing.
            log.Write($"The message could not be shown: {exception.GetType().Name}.");
        }
    }
}
