using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>The definitions of the step below the mouse.</summary>
/// <param name="Range">The whole step.</param>
/// <param name="Sentence">The step without its keyword.</param>
/// <param name="Definitions">At least one. An ambiguous step has several.</param>
public sealed record Hover(TextRange Range, TextRange Sentence, ImmutableArray<DefinitionDetails> Definitions);

/// <summary>Explains the step at a place.</summary>
public sealed class HoverFinder(IStepMatcher matcher)
{
    /// <summary>Returns null when the place is not a step with a definition.</summary>
    public Hover? Find(ProjectSnapshot project, FeatureDocument document, TextPosition position, CancellationToken cancellationToken)
    {
        EditorDocument editor = new(document);
        int line = editor.Text.Locate(position).Line;
        SourcePosition[] places =
        [
            .. matcher.Match(document, project.Bindings, project.IsPartial, cancellationToken).Steps
                .Where(step => step.Position.Line == line + 1)
                .SelectMany(step => step.Definitions)
                .Distinct(),
        ];
        if (places.Length == 0)
        {
            return null;
        }

        Dictionary<SourcePosition, DefinitionDetails> definitions = DefinitionDetails.All(project.Bindings);
        return new Hover(editor.Content(line), editor.Sentence(line), [.. places.Select(place => definitions[place])]);
    }
}
