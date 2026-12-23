using System;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Results;

/// <summary>The last result of each case.</summary>
public interface ICaseResults
{
    /// <summary>
    /// Prepares the answers for one request. The function returns the last result of a case of a feature, or null when it did not run.
    /// </summary>
    Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project);
}

/// <summary>Knows no result. The editor process uses it, because it never shows one.</summary>
public sealed class NoCaseResults : ICaseResults
{
    public Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project) => (_, _) => null;
}
