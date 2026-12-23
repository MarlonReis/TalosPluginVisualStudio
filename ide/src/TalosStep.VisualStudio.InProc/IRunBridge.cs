using System;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;

namespace TalosStep.VisualStudio.InProc;

/// <summary>What the icon in the margin shows.</summary>
public enum RunMarkState
{
    None = 0,
    Passed = 1,
    Failed = 2,
    Skipped = 3,
    Running = 4,

    /// <summary>Cancelled, without a result or older than the code.</summary>
    Unknown = 5,
}

/// <summary>An icon beside a scenario.</summary>
[DataContract]
public sealed class RunMark
{
    /// <summary>The line of the scenario. The first line is 1.</summary>
    [DataMember(Order = 0)]
    public int Line { get; set; }

    [DataMember(Order = 1)]
    public RunMarkState State { get; set; }

    /// <summary>The text for the user when the mouse stops over the icon.</summary>
    [DataMember(Order = 2)]
    public string Text { get; set; } = string.Empty;
}

/// <summary>A click on an icon.</summary>
[DataContract]
public sealed class RunClick
{
    [DataMember(Order = 0)]
    public string Path { get; set; } = string.Empty;

    [DataMember(Order = 1)]
    public int Line { get; set; }
}

/// <summary>Brokered service for the parts of a run that need devenv.exe: the debugger and the icons in the margin.</summary>
public interface IRunBridge
{
    /// <summary>Attaches the managed debugger to a process if it is still the one that the run started.</summary>
    /// <returns>False when the process is another one, ended or cannot be debugged.</returns>
    Task<bool> AttachAsync(int processId, DateTime startedUtc, string name, CancellationToken cancellationToken);

    /// <summary>Replaces the icons of one file.</summary>
    Task SetMarksAsync(string path, RunMark[] marks, CancellationToken cancellationToken);

    /// <summary>Waits until the user clicks an icon.</summary>
    Task<RunClick> WaitForClickAsync(CancellationToken cancellationToken);

    /// <summary>Identity of the service, shared by both processes.</summary>
    public static class Configuration
    {
        public const string ServiceName = "TalosStep.RunBridge";

        public static readonly Version ServiceVersion = new(1, 0);

        public static ServiceRpcDescriptor ServiceDescriptor => new ServiceJsonRpcDescriptor(
            new ServiceMoniker(ServiceName, ServiceVersion),
            ServiceJsonRpcDescriptor.Formatters.MessagePack,
            ServiceJsonRpcDescriptor.MessageDelimiters.BigEndianInt32LengthHeader);
    }
}
