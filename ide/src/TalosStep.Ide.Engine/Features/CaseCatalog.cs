using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using TalosStep.Gherkin;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Features;

/// <summary>Follows the generator of the framework: file name order, and IDs that ignore letter case.</summary>
public sealed class CaseCatalog : ICaseCatalog
{
    public ImmutableArray<DiagnosticInfo> FindDuplicates(IEnumerable<FeatureDocument> documents)
    {
        Dictionary<string, SourcePosition> first = new(StringComparer.OrdinalIgnoreCase);
        ImmutableArray<DiagnosticInfo>.Builder result = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (FeatureDocument document in documents
            .OrderBy(item => Path.GetFileName(item.Path), StringComparer.Ordinal)
            .ThenBy(item => item.Path, StringComparer.Ordinal))
        {
            foreach (ScenarioCase item in document.Cases)
            {
                Location at = item.Example ?? item.Origin;
                SourcePosition position = new(document.Path, at.Line, at.Column);
                if (!first.TryAdd(item.Id, position))
                {
                    result.Add(new DiagnosticInfo(
                        position, at.Column, DiagnosticCode.DuplicateCaseId, DiagnosticSeverity.Error, "Duplicate test ID: " + item.Id)
                    {
                        Related = first[item.Id],
                    });
                }
            }
        }

        return result.ToImmutable();
    }

    public ImmutableArray<CaseInfo> List(FeatureDocument document) =>
    [
        .. document.Cases.Select(item => new CaseInfo
        {
            Id = item.Id,
            Title = item.Title,
            Rule = item.Rule,
            Tags = item.Tags,
            Line = item.Origin.Line,
            ExampleLine = item.Example?.Line,
        }),
    ];
}
