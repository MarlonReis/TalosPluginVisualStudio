using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>Adds what the evidence leaves out on purpose: the sentence, the definition and a constant that a check expected.</summary>
public static class EvidenceDescriber
{
    private static readonly HashSet<string> _withoutLimit = new(StringComparer.Ordinal) { "Screenshot", "Fixture" };

    /// <param name="attempt">What the files say.</param>
    /// <param name="outline">The case as the feature has it now, or null when it is gone.</param>
    /// <param name="code">The code of the project.</param>
    /// <param name="limitMs">The time limit of a step in the settings of now, or null when the code sets it.</param>
    /// <param name="masks">The IDs that the project protects.</param>
    public static EvidenceAttempt Describe(
        EvidenceAttempt attempt, CaseOutline? outline, SourceCode code, double? limitMs, IReadOnlyCollection<string> masks)
    {
        Dictionary<int, OutlineStep> sentences = (outline?.Steps ?? []).ToDictionary(step => step.Position.Line);
        string? file = Path.GetFileName(outline?.FeaturePath);
        List<EvidenceStep> steps = [];
        Dictionary<int, List<string>> operations = [];
        foreach (EvidenceStep step in attempt.Steps)
        {
            EvidenceStep described = _withoutLimit.Contains(step.Operation) ? step : step with { LimitMs = limitMs };
            if (step.Line is { } line && string.Equals(step.Source, file, StringComparison.OrdinalIgnoreCase) && sentences.TryGetValue(line, out OutlineStep? sentence))
            {
                if (!operations.TryGetValue(line, out List<string>? before))
                {
                    operations.Add(line, before = []);
                }

                if (!_withoutLimit.Contains(step.Operation))
                {
                    before.Add(step.Operation);
                }

                described = described with
                {
                    Sentence = $"{sentence.Keyword} {sentence.Text}",
                    Position = sentence.Position,
                    Definition = sentence.Definition,
                    Expected = step.State != "Passed" && sentence.Definition is { } definition ? ExpectedValue.Find(code, definition, before, masks) : null,
                };
            }

            steps.Add(described);
        }

        return attempt with { Steps = steps, ExampleLine = outline?.ExampleLine };
    }

    /// <summary>Tells one content of a feature from another. The ends of the lines do not count.</summary>
    public static string HashOf(string feature) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(feature.ReplaceLineEndings("\n"))))[..16];
}
