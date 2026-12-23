using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Shell;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Shows the versions and offers the restart action when the helper process is unavailable.</summary>
internal sealed class AboutPrompt(
    VisualStudioExtensibility extensibility,
    AboutService about,
    OutputLog log)
{
    public async Task ShowAsync(bool restart, CancellationToken cancellationToken)
    {
        await log.OpenAsync(extensibility, cancellationToken).ConfigureAwait(false);
        bool again = restart;
        do
        {
            PromptContent content = await DescribeAsync(again, cancellationToken).ConfigureAwait(false);
            again = await extensibility.Shell()
                .ShowPromptAsync(content.Text, Options(content.CanRestart), cancellationToken)
                .ConfigureAwait(false);
        }
        while (again);
    }

    private static PromptOptions<bool> Options(bool canRestart)
    {
        PromptOptions<bool> options = new() { DismissedReturns = false };
        if (canRestart)
        {
            options.Choices.Add(Strings.RestartAction, true);
        }

        options.Choices.Add(Strings.CloseAction, false);
        return options;
    }

    private async Task<PromptContent> DescribeAsync(bool restart, CancellationToken cancellationToken)
    {
        try
        {
            return restart
                ? await about.RestartAsync(cancellationToken).ConfigureAwait(false)
                : await about.DescribeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Last barrier: a failure becomes a message with an action. The type is enough for the log.
            log.Write($"The operation failed: {exception.GetType().Name}.");
            return new PromptContent(Strings.UnexpectedError, CanRestart: true);
        }
    }
}
