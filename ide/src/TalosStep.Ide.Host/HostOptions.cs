using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>Command line of the helper process.</summary>
internal sealed record HostOptions(string Mode, string PipeName, int ParentProcessId, string TrustedFolders = "")
{
    public const string Usage =
        "Usage: dotnet TalosStep.Ide.Host.dll lsp [--trusted-folders <list>] [--pipe <name>] | api --pipe <name> --parent-pid <id>";

    public static bool TryParse(string[] args, [NotNullWhen(true)] out HostOptions? options)
    {
        options = args switch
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
        return options is not null;
    }
}
