using System.IO.Pipes;

namespace TalosStep.Ide.Host;

/// <summary>Named pipes that only the same user can open.</summary>
internal static class Pipes
{
    public static NamedPipeServerStream Create(string name) => new(
        name,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}
