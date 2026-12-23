#pragma warning disable VSEXTPREVIEW_OUTPUTWINDOW // The output window API is a preview in 17.14 and has the same shape in 18.x.
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Documents;
using Microsoft.VisualStudio.Threading;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Writes to the TalosStep channel. Messages wait in a queue until the channel opens.</summary>
internal sealed class OutputLog : IExtensionLog, IRunOutput, IDisposable
{
    private readonly Channel<string> messages = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly ReentrantSemaphore gate = ReentrantSemaphore.Create(
        1, joinableTaskContext: null, ReentrantSemaphore.ReentrancyMode.NotRecognized);

    private OutputChannel? output;

    public void Write(string message) => messages.Writer.TryWrite($"{DateTime.Now:HH:mm:ss} {message}");

    /// <summary>Shows a line of the build or of the test program. It only goes to the window of the user, as in a terminal.</summary>
    public void WriteLine(string line) => messages.Writer.TryWrite(line);

    public Task OpenAsync(VisualStudioExtensibility extensibility, CancellationToken cancellationToken) =>
        gate.ExecuteAsync(
            async () =>
            {
                if (output is null)
                {
                    output = await extensibility.Views().Output
                        .CreateOutputChannelAsync("TalosStep", cancellationToken).ConfigureAwait(false);
                    _ = PumpAsync(output);
                }
            },
            cancellationToken);

    public void Dispose()
    {
        messages.Writer.TryComplete();
        gate.Dispose();
    }

    private async Task PumpAsync(OutputChannel channel)
    {
        try
        {
            await foreach (string message in messages.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await channel.WriteLineAsync(message).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The IDE closed the channel. Losing diagnostics must not affect the user's work.
            messages.Writer.TryComplete();
        }
    }
}
