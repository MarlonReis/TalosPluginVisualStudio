using System;
using System.Collections.Generic;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>Connects the steps of an attempt with the positions of its recording and with its pictures.</summary>
internal static class EvidenceTimeline
{
    /// <summary>The step that ran at a position: the last one that started before it. Null when no step has a position.</summary>
    public static int? StepAt(IReadOnlyList<EvidenceStep> steps, double position)
    {
        int? found = null;
        for (int index = 0; index < steps.Count; index++)
        {
            if (steps[index].OffsetMs is { } offset && (found is null || offset <= position))
            {
                found = index;
            }
        }

        return found;
    }

    /// <summary>The picture of the closest step, or null. A later picture wins over an earlier one at the same distance.</summary>
    public static EvidencePicture? Nearest(IReadOnlyList<EvidencePicture> pictures, int order) => pictures
        .Where(picture => picture.Order is not null)
        .OrderBy(picture => Math.Abs(picture.Order!.Value - order)).ThenByDescending(picture => picture.Order)
        .FirstOrDefault();

    /// <summary>The time of the last known position, until the recording tells its length.</summary>
    public static double LengthOf(IReadOnlyList<EvidenceStep> steps) =>
        steps.Where(step => step.OffsetMs is not null).Select(step => step.OffsetMs!.Value + step.DurationMs).DefaultIfEmpty(0).Max();

    /// <summary>Tells if the window had another size. A recording always has the same size, so only the captures know.</summary>
    public static ((int Width, int Height) Current, (int Width, int Height) Passed)? OtherSize(EvidenceAttempt current, EvidenceAttempt passed) =>
        current.Pictures.Count > 0 && passed.Pictures.Count > 0
        && (current.Pictures[^1].Width, current.Pictures[^1].Height) is var first && (passed.Pictures[^1].Width, passed.Pictures[^1].Height) is var second
        && first != second ? (first, second) : null;
}
