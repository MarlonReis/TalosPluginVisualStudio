using System.Threading;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Matching;

/// <summary>Finds the definition of each step.</summary>
public interface IStepMatcher
{
    /// <param name="document">The feature. The steps of all its cases are compared after their placeholders were replaced.</param>
    /// <param name="bindings">The registries of the project.</param>
    /// <param name="isPartial">Copied to the result.</param>
    /// <param name="cancellationToken">Stops the comparison between two steps.</param>
    StepMatchResult Match(FeatureDocument document, BindingSnapshot bindings, bool isPartial, CancellationToken cancellationToken);
}
