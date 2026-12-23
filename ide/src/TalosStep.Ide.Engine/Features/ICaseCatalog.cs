using System.Collections.Generic;
using System.Collections.Immutable;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Features;

/// <summary>The cases of a whole project.</summary>
public interface ICaseCatalog
{
    /// <summary>Case IDs that repeat in different files. Each document already reports the ones that repeat inside it.</summary>
    ImmutableArray<DiagnosticInfo> FindDuplicates(IEnumerable<FeatureDocument> documents);

    /// <summary>The cases of one document, in file order.</summary>
    ImmutableArray<CaseInfo> List(FeatureDocument document);
}
