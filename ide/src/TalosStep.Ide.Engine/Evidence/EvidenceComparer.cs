using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>
/// Puts the steps of two runs side by side. The number of a step says nothing, because one new command moves all the numbers after it.
/// </summary>
public static class EvidenceComparer
{
    /// <summary>Finds the longest list of steps that both runs have in the same order.</summary>
    public static (ImmutableArray<EvidencePair> Pairs, int? FirstDifference) Compare(IReadOnlyList<EvidenceStep> current, IReadOnlyList<EvidenceStep> passed)
    {
        ImmutableArray<EvidencePair>.Builder pairs = ImmutableArray.CreateBuilder<EvidencePair>();
        int[,] longest = LongestFrom(current, passed);
        int left = 0;
        int right = 0;
        while (left < current.Count || right < passed.Count)
        {
            if (left < current.Count && right < passed.Count && IsSame(current[left], passed[right]) && longest[left, right] == longest[left + 1, right + 1] + 1)
            {
                pairs.Add(new EvidencePair(current[left].State == passed[right].State ? PairKind.Same : PairKind.OtherState, left, right)
                {
                    DifferenceMs = current[left].DurationMs - passed[right].DurationMs,
                });
                left++;
                right++;
            }
            else if (left < current.Count && (right == passed.Count || longest[left + 1, right] >= longest[left, right + 1]))
            {
                pairs.Add(new EvidencePair(PairKind.Added, left++, null));
            }
            else
            {
                pairs.Add(new EvidencePair(PairKind.Removed, null, right++));
            }
        }

        int first = pairs.TakeWhile(pair => pair.Kind == PairKind.Same).Count();
        return (pairs.ToImmutable(), first < pairs.Count ? first : null);
    }

    /// <summary>The operation and the origin. A hidden selector is equal to every other hidden one, so it only separates visible ones.</summary>
    private static bool IsSame(EvidenceStep first, EvidenceStep second) =>
        (first.Operation, first.Selector, first.Line) == (second.Operation, second.Selector, second.Line)
        && string.Equals(first.Source, second.Source, StringComparison.OrdinalIgnoreCase);

    /// <summary>For every pair of positions, how many steps the rest of both lists have in common.</summary>
    private static int[,] LongestFrom(IReadOnlyList<EvidenceStep> current, IReadOnlyList<EvidenceStep> passed)
    {
        int[,] longest = new int[current.Count + 1, passed.Count + 1];
        for (int left = current.Count - 1; left >= 0; left--)
        {
            for (int right = passed.Count - 1; right >= 0; right--)
            {
                longest[left, right] = IsSame(current[left], passed[right])
                    ? longest[left + 1, right + 1] + 1
                    : Math.Max(longest[left + 1, right], longest[left, right + 1]);
            }
        }

        return longest;
    }
}
