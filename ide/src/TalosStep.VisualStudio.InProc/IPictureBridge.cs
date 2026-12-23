using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;

namespace TalosStep.VisualStudio.InProc;

/// <summary>
/// The parts of the windows that need devenv.exe: a picture from memory and the clipboard. The bindings of the other windows cannot carry the bytes of a picture, and this one must not be a file.
/// </summary>
public interface IPictureBridge
{
    /// <summary>Opens the window with a PNG. Only the last picture stays in memory.</summary>
    Task ShowAsync(string title, string description, byte[] png, CancellationToken cancellationToken);

    /// <summary>Puts a text in the clipboard. It returns false when another program uses the clipboard.</summary>
    Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken);

    /// <summary>How both sides find the service.</summary>
    public static class Configuration
    {
        /// <summary>The name of the service.</summary>
        public const string ServiceName = "TalosStep.PictureBridge";

        /// <summary>The version of the service.</summary>
        public static readonly Version ServiceVersion = new(1, 0);

        /// <summary>The descriptor of the service.</summary>
        public static ServiceRpcDescriptor ServiceDescriptor => new ServiceJsonRpcDescriptor(
            new ServiceMoniker(ServiceName, ServiceVersion),
            ServiceJsonRpcDescriptor.Formatters.MessagePack,
            ServiceJsonRpcDescriptor.MessageDelimiters.BigEndianInt32LengthHeader);
    }
}
