using System.Globalization;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>Command line of the helper process.</summary>
internal sealed record HostOptions(string Mode, string PipeName, int ParentProcessId, string TrustedFolders = "")
{
    public const string Usage =
        "Usage: dotnet TalosStep.Ide.Host.dll lsp [--trusted-folders <list>] [--pipe <name>] | api --pipe <name> --parent-pid <id>";

    /// <summary>Returns null when the arguments are not valid.</summary>
    public static HostOptions? Parse(string[] args) => args switch
    {
        [ProtocolInfo.LspMode] => new HostOptions(ProtocolInfo.LspMode, string.Empty, 0),
        [ProtocolInfo.LspMode, ProtocolInfo.TrustOption, var folders] => new HostOptions(ProtocolInfo.LspMode, string.Empty, 0, folders),
        [ProtocolInfo.LspMode, ProtocolInfo.PipeOption, { Length: > 0 } pipe] => new HostOptions(ProtocolInfo.LspMode, pipe, 0),
        [ProtocolInfo.LspMode, ProtocolInfo.TrustOption, var folders, ProtocolInfo.PipeOption, { Length: > 0 } pipe]
            => new HostOptions(ProtocolInfo.LspMode, pipe, 0, folders),
        [ProtocolInfo.ApiMode, ProtocolInfo.PipeOption, { Length: > 0 } pipe, ProtocolInfo.ParentProcessOption, var id]
            when int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int parent)
            => new HostOptions(ProtocolInfo.ApiMode, pipe, parent),
        _ => null,
    };
}
