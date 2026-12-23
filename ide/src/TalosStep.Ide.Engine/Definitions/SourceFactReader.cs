using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>
/// Reads one C# file. It only uses symbols and constants of the compiler. Nothing is emitted, loaded or run. Code with errors is
/// normal here, because the user is typing or because a package is missing.
/// </summary>
internal sealed class SourceFactReader(SemanticModel model, SourceFacts facts, CancellationToken cancellationToken)
{
    private static readonly string[] _words = ["Bindings", "Define", SuiteNames.Suffix];

    /// <summary>A quick test that avoids the compiler for files that cannot say anything about registries.</summary>
    public static bool IsRelevant(string text) => _words.Any(word => text.Contains(word, StringComparison.Ordinal));

    public void Read()
    {
        foreach (SyntaxNode node in model.SyntaxTree.GetRoot(cancellationToken).DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case InvocationExpressionSyntax call when MethodOf(call, call.ArgumentList) is { } method:
                    ReadCall(call, method);
                    break;
                case BaseObjectCreationExpressionSyntax { ArgumentList: { } list } creation when MethodOf(creation, list) is { } constructor:
                    ReadArguments(Arguments(constructor, list, null));
                    break;
                case VariableDeclaratorSyntax { Initializer: { } initializer } variable:
                    ReadFlow(model.GetDeclaredSymbol(variable, cancellationToken), initializer.Value);
                    break;
                case PropertyDeclarationSyntax { Initializer: { } initializer } property:
                    ReadFlow(model.GetDeclaredSymbol(property, cancellationToken), initializer.Value);
                    break;
                case AssignmentExpressionSyntax assignment:
                    ReadFlow(SymbolOf(assignment.Left), assignment.Right);
                    break;
                case ReturnStatementSyntax { Expression: { } value }:
                    ReadReturn(value);
                    break;
                case ArrowExpressionClauseSyntax arrow:
                    ReadReturn(arrow.Expression);
                    break;
            }

            if (node is ExpressionSyntax expression)
            {
                ReadSuite(expression);
            }
        }
    }

    /// <summary>True for <c>Bindings&lt;T&gt;</c> and for the interface that it implements.</summary>
    private static bool IsRegistry(ITypeSymbol? type) => type is INamedTypeSymbol { Arity: 1, Name: "Bindings" or "IStepBinder" } named
        && named.ContainingNamespace.ToDisplayString() == "TalosStep.Gherkin";

    private static bool IsRegistryMember(IMethodSymbol method, params ReadOnlySpan<string> names) =>
        IsRegistry(method.ContainingType) && names.Contains(method.Name);

    private static bool IsDefinition(IMethodSymbol method) => IsRegistryMember(method, "Define", "DefineAsync");

    private static string ContextOf(ITypeSymbol? type) =>
        ((INamedTypeSymbol)type!).TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static ExpressionSyntax? ReceiverOf(InvocationExpressionSyntax call) =>
        (call.Expression as MemberAccessExpressionSyntax)?.Expression;

    /// <summary>
    /// The name of a member, or the place of a symbol that only its own file can use. Null for a symbol of an assembly. A name stays
    /// the same when the text above it changes, so the facts of other files stay valid.
    /// </summary>
    private static string? IdOf(ISymbol symbol)
    {
        ISymbol definition = symbol.OriginalDefinition;
        if (definition.DeclaringSyntaxReferences is not [var first, ..])
        {
            return null;
        }

        return definition is IParameterSymbol parameter && parameter.ContainingSymbol.GetDocumentationCommentId() is { } member
            ? $"{member}#{parameter.Ordinal}"
            : definition.GetDocumentationCommentId() ?? $"{first.SyntaxTree.FilePath}#{first.Span}";
    }

    /// <summary>The signature decides the form. The name does not.</summary>
    private static DefinitionForm FormOf(IMethodSymbol method) =>
        method.IsGenericMethod ? DefinitionForm.Pattern
        : method.Parameters[1].Type.Name == "Action" ? DefinitionForm.Sentence
        : DefinitionForm.AsyncSentence;

    /// <summary>True when the call is in a branch or loop of its own member, so it may run never or many times.</summary>
    internal static bool IsConditional(SyntaxNode node) => node.Ancestors()
        .TakeWhile(parent => parent is not (MemberDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
        .Any(parent => parent is IfStatementSyntax or SwitchStatementSyntax or SwitchExpressionSyntax or ConditionalExpressionSyntax
            or CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax or CatchClauseSyntax);

    private void ReadCall(InvocationExpressionSyntax call, IMethodSymbol method)
    {
        if (!IsDefinition(method))
        {
            ReadArguments(Arguments(method, call.ArgumentList, ReceiverOf(call)));
            return;
        }

        (IParameterSymbol Parameter, ExpressionSyntax Value)[] arguments = [.. Arguments(method, call.ArgumentList, null)];
        ExpressionSyntax? text = arguments.FirstOrDefault(pair => pair.Parameter.Ordinal == 0).Value;
        ExpressionSyntax? execute = arguments.FirstOrDefault(pair => pair.Parameter.Ordinal == method.Parameters.Length - 1).Value;
        string? constant = text is null ? null : model.GetConstantValue(text, cancellationToken).Value as string;
        SyntaxNode name = call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression;
        facts.Definitions.Add(new DefinitionFact(
            SourcesOf(ReceiverOf(call), call),
            new DefinitionInfo
            {
                Position = PositionOf(name.GetLocation()),
                Form = FormOf(method),
                Status = constant is null ? DefinitionStatus.Unresolved : DefinitionStatus.Resolved,
                Text = constant,
                IsConditional = IsConditional(call),
                Command = (execute is LambdaExpressionSyntax lambda ? lambda.Body : execute)?.ToString(),
            }));
    }

    private void ReadArguments(IEnumerable<(IParameterSymbol Parameter, ExpressionSyntax Value)> arguments)
    {
        foreach ((IParameterSymbol parameter, ExpressionSyntax value) in arguments)
        {
            // Code that only receives the interface cannot add definitions.
            if (IsRegistry(parameter.Type) && parameter.Type.Name == "Bindings")
            {
                facts.Arguments.Add(new ArgumentFact(SourceOf(value, parameter) as ParameterRegistry, SourcesOf(value, value)));
            }
        }
    }

    private void ReadFlow(ISymbol? target, ExpressionSyntax value)
    {
        if (target is not null && IsRegistry(TypeOf(target)) && IdOf(target) is { } id)
        {
            facts.Flows.Add(new FlowFact(id, SourcesOf(value, value)));
        }
    }

    private void ReadReturn(ExpressionSyntax value)
    {
        if (model.GetEnclosingSymbol(value.SpanStart, cancellationToken) is IMethodSymbol method && IsRegistry(method.ReturnType))
        {
            ReadFlow(method.AssociatedSymbol ?? method, value);
        }
    }

    /// <summary>Collects the registries that a suite class names. The generated part of the class names none.</summary>
    private void ReadSuite(ExpressionSyntax expression)
    {
        // The rest of the chain gives the same registry.
        if (expression.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Define" or "DefineAsync" }
            || expression.Ancestors().OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(type => type.Identifier.ValueText.EndsWith(SuiteNames.Suffix, StringComparison.Ordinal)) is not { } suite)
        {
            return;
        }

        string name = suite.Identifier.ValueText;
        if (expression is InvocationExpressionSyntax call
            && MethodOf(call, call.ArgumentList) is { } method
            && IsRegistryMember(method, "Bind", "Resolve"))
        {
            facts.Suites.Add(new SuiteFact(name, true, SourcesOf(ReceiverOf(call), call)));
        }
        else if (expression is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or SimpleNameSyntax
            && SymbolOf(expression) is { } symbol
            && (symbol is not IMethodSymbol || expression is not SimpleNameSyntax)
            && IsRegistry(TypeOf(symbol)))
        {
            facts.Suites.Add(new SuiteFact(name, false, SourcesOf(expression, expression)));
        }
    }

    private static ITypeSymbol? TypeOf(ISymbol symbol) => symbol switch
    {
        ILocalSymbol local => local.Type,
        IParameterSymbol parameter => parameter.Type,
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => constructor.ContainingType,
        IMethodSymbol method => method.ReturnType,
        _ => null,
    };

    /// <summary>Follows an expression to the objects that it can be.</summary>
    /// <param name="expression">The expression, or null when the syntax does not name one.</param>
    /// <param name="place">Gives the position when the expression is null.</param>
    private ImmutableArray<RegistrySource> SourcesOf(ExpressionSyntax? expression, ExpressionSyntax place)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax inner:
                    expression = inner.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax inner:
                    expression = inner.Operand;
                    continue;
                case CastExpressionSyntax inner:
                    expression = inner.Expression;
                    continue;
                case AssignmentExpressionSyntax assignment:
                    expression = assignment.Right;
                    continue;
                case ConditionalExpressionSyntax choice:
                    return [.. SourcesOf(choice.WhenTrue, choice), .. SourcesOf(choice.WhenFalse, choice)];
                case BinaryExpressionSyntax choice:
                    return [.. SourcesOf(choice.Left, choice), .. SourcesOf(choice.Right, choice)];
                case InvocationExpressionSyntax call when MethodOf(call, call.ArgumentList) is { } method:
                    if (IsDefinition(method))
                    {
                        place = call;
                        expression = ReceiverOf(call);
                        continue;
                    }

                    return [Returned(call, method)];
                case LiteralExpressionSyntax:
                    // Null and default hold no registry.
                    return [];
                case not null when SymbolOf(expression) is { } symbol && IsRegistry(TypeOf(symbol)):
                    return [SourceOf(expression, symbol)];
                default:
                    return [Unknown(expression ?? place)];
            }
        }
    }

    private RegistrySource SourceOf(ExpressionSyntax expression, ISymbol symbol)
    {
        string context = ContextOf(TypeOf(symbol));
        if (symbol is IMethodSymbol)
        {
            return new CreatedRegistry(IdOf(expression), PositionOf(expression.GetLocation()), context);
        }

        if (IdOf(symbol) is not { } id)
        {
            return Unknown(expression);
        }

        SourcePosition position = PositionOf(expression.GetLocation());
        return symbol switch
        {
            IParameterSymbol => new ParameterRegistry(id, position, context),
            IPropertySymbol property when HasBody(property) => new ReturnedRegistry(
                IdOf(expression), position, context, id, ImmutableDictionary<string, ImmutableArray<RegistrySource>>.Empty),
            _ => new StoredRegistry(id, position, context, symbol is not ILocalSymbol),
        };
    }

    private RegistrySource Returned(InvocationExpressionSyntax call, IMethodSymbol method)
    {
        IMethodSymbol target = method.ReducedFrom ?? method;
        if (!IsRegistry(method.ReturnType) || IdOf(target) is not { } member)
        {
            return Unknown(call);
        }

        ImmutableDictionary<string, ImmutableArray<RegistrySource>> arguments = Arguments(method, call.ArgumentList, ReceiverOf(call))
            .Where(pair => IsRegistry(pair.Parameter.Type))
            .DistinctBy(pair => pair.Parameter.Ordinal)
            .ToImmutableDictionary(pair => IdOf(pair.Parameter)!, pair => SourcesOf(pair.Value, pair.Value));
        return new ReturnedRegistry(IdOf(call), PositionOf(call.GetLocation()), ContextOf(method.ReturnType), member, arguments);
    }

    private RegistrySource Unknown(ExpressionSyntax expression)
    {
        ITypeSymbol? type = model.GetTypeInfo(expression, cancellationToken).Type;
        return new UnknownRegistry(
            IdOf(expression), PositionOf(expression.GetLocation()), IsRegistry(type) ? ContextOf(type) : string.Empty);
    }

    private bool HasBody(IPropertySymbol property) =>
        property.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is PropertyDeclarationSyntax declaration
        && (declaration.ExpressionBody is not null
            || declaration.AccessorList!.Accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null));

    /// <summary>Pairs each argument with its parameter, including named arguments and the first one of an extension method.</summary>
    private static IEnumerable<(IParameterSymbol Parameter, ExpressionSyntax Value)> Arguments(
        IMethodSymbol method, ArgumentListSyntax list, ExpressionSyntax? receiver)
    {
        ImmutableArray<IParameterSymbol> parameters = (method.ReducedFrom ?? method).Parameters;
        int offset = 0;
        if (method.ReducedFrom is not null && receiver is not null)
        {
            yield return (parameters[0], receiver);
            offset = 1;
        }

        for (int index = 0; index < list.Arguments.Count; index++)
        {
            ArgumentSyntax argument = list.Arguments[index];
            IParameterSymbol? parameter = argument.NameColon is { } name
                ? parameters.FirstOrDefault(item => item.Name == name.Name.Identifier.ValueText)
                : parameters.ElementAtOrDefault(index + offset);
            if (parameter is not null)
            {
                yield return (parameter, argument.Expression);
            }
        }
    }

    /// <summary>When a mistake inside a callback stops the compiler, the number of arguments still tells the overload.</summary>
    private IMethodSymbol? MethodOf(ExpressionSyntax expression, ArgumentListSyntax list)
    {
        SymbolInfo info = model.GetSymbolInfo(expression, cancellationToken);
        return info.Symbol as IMethodSymbol
            ?? info.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault(method => method.Parameters.Length == list.Arguments.Count);
    }

    private ISymbol? SymbolOf(ExpressionSyntax expression) => expression is InvocationExpressionSyntax call
        ? MethodOf(call, call.ArgumentList)
        : model.GetSymbolInfo(expression, cancellationToken).Symbol;

    private static string IdOf(SyntaxNode node) => $"{node.SyntaxTree.FilePath}#{node.Span}";

    private static SourcePosition PositionOf(Microsoft.CodeAnalysis.Location location)
    {
        FileLinePositionSpan span = location.GetLineSpan();
        return new SourcePosition(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }
}
