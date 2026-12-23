using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>The choice to keep the recording of a run that passes. Only runs that the IDE starts have it.</summary>
public static class KeptVideo
{
    private const string Always = "Always";

    /// <summary>The environment variable that keeps every recording.</summary>
    public static KeyValuePair<string, string> Variable { get; } = new(SettingFields.All.Single(field => field.Name == "video").Variable, Always);

    /// <summary>The calls in C# that win over the variable and choose something else.</summary>
    public static ImmutableArray<SourcePosition> FindFixed(SourceCode code, CancellationToken cancellationToken) =>
        [.. CodeSettings.Read(code, cancellationToken).Where(call => call.Name == "video" && call.Value != Always).Select(call => call.Place)];
}
