using System;
using System.Threading.Tasks;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>The connection of the inspector. The type tells it apart from the connection that reads the code.</summary>
internal sealed class InspectorHost(IHostConnection connection) : IAsyncDisposable
{
    public IHostConnection Connection { get; } = connection;

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
