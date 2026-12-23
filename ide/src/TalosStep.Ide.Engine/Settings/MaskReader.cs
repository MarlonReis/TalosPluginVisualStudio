using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>Reads the AutomationIds that <c>Evidence(evidence => evidence.Mask(...))</c> protects.</summary>
public static class MaskReader
{
    public static MaskList Read(ProjectSnapshot project, CancellationToken cancellationToken)
    {
        SortedSet<string> ids = new(StringComparer.Ordinal);
        bool isCertain = true;
        foreach ((Microsoft.CodeAnalysis.SyntaxTree tree, Lazy<Microsoft.CodeAnalysis.SemanticModel> model) in project.Sources.Models)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Any call with this name counts. One mask too many only covers one field more.
            foreach (InvocationExpressionSyntax call in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Mask" }))
            {
                foreach (ExpressionSyntax argument in call.ArgumentList.Arguments.SelectMany(argument => ItemsOf(argument.Expression)))
                {
                    if (model.Value.GetConstantValue(argument, cancellationToken).Value is string id)
                    {
                        ids.Add(id.TrimStart('#'));
                    }
                    else
                    {
                        isCertain = false;
                    }
                }
            }
        }

        return new MaskList([.. ids], isCertain);
    }

    private static IEnumerable<ExpressionSyntax> ItemsOf(ExpressionSyntax expression) => expression switch
    {
        CollectionExpressionSyntax list => list.Elements.Select(element => element is ExpressionElementSyntax item ? item.Expression : expression),
        ArrayCreationExpressionSyntax { Initializer: { } items } => items.Expressions,
        ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
        _ => [expression],
    };
}
