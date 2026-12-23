using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Host.Inspection;

namespace TalosStep.Ide.Inspector;

/// <summary>The UI Automation thread of the framework. It is never disposed, because that waits for an application that may hang.</summary>
internal sealed class ScreenWorker : IScreenWorker
{
    private readonly MtaWorker worker = new();

    public Task<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken) => worker.InvokeAsync(action, cancellationToken);
}
