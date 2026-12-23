using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>
/// Finds what a check expected in the code of its step definition. The evidence does not have this value, and only a constant is certain.
/// </summary>
public static class ExpectedValue
{
    private static readonly Dictionary<string, string> _methods = new(StringComparer.Ordinal)
    {
        ["Fill"] = "Fill", ["Click"] = "Click", ["Select"] = "Select", ["SetChecked"] = "SetChecked", ["Scroll"] = "Scroll",
        ["Display"] = "ShouldDisplay", ["Missing"] = "ShouldNotDisplay", ["Enabled"] = "ShouldBeEnabled", ["Value"] = "ShouldHaveValue",
    };

    /// <summary>Returns the value or the selector of one check, or null when it is not certain.</summary>
    /// <param name="code">The code of the project.</param>
    /// <param name="definition">The definition of the sentence.</param>
    /// <param name="operations">The operations that ran for the sentence, in order. The last one is the check.</param>
    /// <param name="masks">The IDs that the project protects.</param>
    public static string? Find(SourceCode code, SourcePosition definition, IReadOnlyList<string> operations, IReadOnlyCollection<string> masks)
    {
        InvocationExpressionSyntax owner = code.CallAt(definition);
        SemanticModel model = code.Find(definition.Path)!.Value.Model;
        InvocationExpressionSyntax[] calls =
        [
            .. owner.ArgumentList.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression is MemberAccessExpressionSyntax access && _methods.ContainsValue(access.Name.Identifier.ValueText)
                    && model.GetSymbolInfo(call).Symbol?.ContainingType is { Name: "IActions" or "IChecks" } type && type.ContainingNamespace.ToDisplayString() == "TalosStep")
                .OrderBy(call => ((MemberAccessExpressionSyntax)call.Expression).Name.SpanStart),
        ];

        // A condition, a loop or a call to another method makes the order uncertain. The names of the operations show most of these cases.
        if (operations.Count == 0 || calls.Length < operations.Count || calls.Any(call => SourceFactReader.IsConditional(call) || !RunsOnce(call, owner))
            || !operations.Select((operation, index) => _methods.GetValueOrDefault(operation) == NameOf(calls[index])).All(isEqual => isEqual))
        {
            return null;
        }

        IReadOnlyList<ArgumentSyntax> arguments = calls[operations.Count - 1].ArgumentList.Arguments;
        string? selector = TextOf(0);

        // Named arguments can have another order.
        bool isHidden = selector is null || arguments.Any(argument => argument.NameColon is not null) || masks.Contains(selector.TrimStart('#'));
        return isHidden ? null : operations[^1] switch
        {
            "Value" => TextOf(1),
            "Display" or "Missing" or "Enabled" => selector,
            _ => null,
        };

        string? TextOf(int index) => model.GetConstantValue(arguments[index].Expression).Value as string;
    }

    /// <summary>Only the lambda of the definition and the ones that open a scope run exactly one time.</summary>
    private static bool RunsOnce(InvocationExpressionSyntax call, InvocationExpressionSyntax owner) => call.Ancestors().TakeWhile(node => node != owner)
        .OfType<AnonymousFunctionExpressionSyntax>()
        .Select(lambda => lambda.FirstAncestorOrSelf<InvocationExpressionSyntax>()!)
        .All(parent => parent == owner || parent.Expression.ToString().Split('.')[^1] is "Within" or "InDialog");

    private static string NameOf(InvocationExpressionSyntax call) => ((MemberAccessExpressionSyntax)call.Expression).Name.Identifier.ValueText;
}
