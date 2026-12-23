using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>The time limits of a debug run. A breakpoint must not make a step fail.</summary>
public static class DebugLimits
{
    private static readonly ImmutableArray<SettingField> _limits =
        [.. SettingFields.All.Where(field => field.Name.EndsWith("TimeoutMs", StringComparison.Ordinal))];

    /// <summary>The environment variables that give every limit its largest value.</summary>
    public static IReadOnlyDictionary<string, string> Variables { get; } =
        _limits.ToDictionary(field => field.Variable, field => field.Maximum.ToString(CultureInfo.InvariantCulture));

    /// <summary>The calls in C# that win over those variables.</summary>
    public static ImmutableArray<SourcePosition> FindFixed(SourceCode code, CancellationToken cancellationToken) =>
        [.. CodeSettings.Read(code, cancellationToken).Where(call => _limits.Any(field => field.Name == call.Name)).Select(call => call.Place)];
}
