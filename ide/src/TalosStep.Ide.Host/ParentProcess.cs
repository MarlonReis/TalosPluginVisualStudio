using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.Ide.Host;

internal interface IParentProcess
{
    /// <summary>Completes when the parent ends, or at once when it has already ended.</summary>
    Task WaitForExitAsync(CancellationToken cancellationToken);
}

internal sealed class ParentProcess(int processId) : IParentProcess
{
    public async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        Process parent;
        try
        {
            parent = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (parent)
        {
            await parent.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
