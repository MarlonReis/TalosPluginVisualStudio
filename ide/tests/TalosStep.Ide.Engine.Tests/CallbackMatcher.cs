using System;
using System.Threading;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

internal sealed class CallbackMatcher : IStepMatcher
{
    public Action Called { get; set; } = () => { };

    public TalosStep.Ide.Protocol.StepMatchResult Match(FeatureDocument document, BindingSnapshot bindings, bool isPartial, CancellationToken cancellationToken)
    {
        var result = new StepMatcher().Match(document, bindings, isPartial, cancellationToken);
        Called();
        return result;
    }
}
