using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>A call in C# that changes a setting.</summary>
/// <param name="Name">The JSON name of the setting.</param>
/// <param name="Value">The value as text, or null when only the run knows it.</param>
/// <param name="Place">The place of the call.</param>
internal sealed record CodeSetting(string Name, string? Value, SourcePosition Place);

/// <summary>Finds the fluent calls that win over the file and the variables. The code is only read. It never runs.</summary>
internal static class CodeSettings
{
    private enum Argument
    {
        None,
        Constant,
        Time,
    }

    /// <summary>The setting that each method changes. A method without argument has a fixed value.</summary>
    private static readonly FrozenDictionary<string, (string Setting, Argument Argument, string? Fixed)> _methods =
        new Dictionary<string, (string, Argument, string?)>
        {
            ["Application"] = ("application", Argument.Constant, null),
            ["MainWindow"] = ("mainWindow", Argument.Constant, null),
            ["Window"] = ("mainWindow", Argument.Constant, null),
            ["AttachToWindow"] = ("mainWindow", Argument.Constant, null),
            ["ReadyWhen"] = ("readyControl", Argument.Constant, null),
            ["OpenTimeout"] = ("openTimeoutMs", Argument.Time, null),
            ["StepTimeout"] = ("stepTimeoutMs", Argument.Time, null),
            ["AttemptTimeout"] = ("attemptTimeoutMs", Argument.Time, null),
            ["PollEvery"] = ("pollMs", Argument.Time, null),
            ["ScreenshotOnFailure"] = ("screenshotOnFailure", Argument.Constant, "true"),
            ["VideoOnFailure"] = ("video", Argument.None, "OnFailure"),
            ["AlwaysRecordVideo"] = ("video", Argument.None, "Always"),
            ["DisableVideo"] = ("video", Argument.None, "Off"),
            ["Directory"] = ("evidenceDirectory", Argument.Constant, null),
            ["Required"] = ("evidenceRequired", Argument.Constant, null),
            ["FramesPerSecond"] = ("framesPerSecond", Argument.Constant, null),
            ["QueueCapacity"] = ("queueCapacity", Argument.Constant, null),
            ["FinalizeWithin"] = ("finalizationTimeoutMs", Argument.Time, null),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, double> _units = new Dictionary<string, double>
    {
        ["FromMilliseconds"] = 1,
        ["FromSeconds"] = 1000,
        ["FromMinutes"] = 60_000,
        ["FromHours"] = 3_600_000,
        ["FromDays"] = 86_400_000,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static ImmutableArray<CodeSetting> Read(SourceCode code, CancellationToken cancellationToken) =>
    [
        .. code.Models.SelectMany(pair => Read(pair.Tree, pair.Model, cancellationToken))
            .DistinctBy(setting => (setting.Name, setting.Place))
            .OrderBy(setting => setting.Place.Path, StringComparer.Ordinal).ThenBy(setting => setting.Place.Line).ThenBy(setting => setting.Place.Column),
    ];

    private static IEnumerable<CodeSetting> Read(SyntaxTree tree, Lazy<SemanticModel> model, CancellationToken cancellationToken)
    {
        foreach (InvocationExpressionSyntax call in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (call.Expression is MemberAccessExpressionSyntax access
                && _methods.TryGetValue(access.Name.Identifier.ValueText, out (string Setting, Argument Argument, string? Fixed) method)
                && MethodOf(call, model.Value, cancellationToken)?.ContainingType is { Name: "Talos" or "SuiteBuilder" or "EvidenceBuilder" } type
                && type.ContainingNamespace.ToDisplayString() == "TalosStep")
            {
                LinePosition(access.Name, out SourcePosition place);
                bool isConditional = SourceFactReader.IsConditional(call);
                yield return new CodeSetting(method.Setting, isConditional ? null : ValueOf(method, call.ArgumentList.Arguments, model.Value, cancellationToken), place);
            }
        }
    }

    /// <summary>A call with an argument that does not compile still says which method it wants.</summary>
    private static ISymbol? MethodOf(InvocationExpressionSyntax call, SemanticModel model, CancellationToken cancellationToken)
    {
        SymbolInfo info = model.GetSymbolInfo(call, cancellationToken);
        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }

    private static void LinePosition(SyntaxNode node, out SourcePosition place)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        place = new SourcePosition(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }

    private static string? ValueOf(
        (string Setting, Argument Argument, string? Fixed) method, SeparatedSyntaxList<ArgumentSyntax> arguments, SemanticModel model, CancellationToken cancellationToken)
    {
        if (arguments is not [var argument])
        {
            return method.Fixed;
        }

        return method.Argument == Argument.Time
            ? TimeOf(argument.Expression, model, cancellationToken)
            : TextOf(model.GetConstantValue(argument.Expression, cancellationToken));
    }

    private static string? TextOf(Optional<object?> constant) => constant.Value switch
    {
        true => "true",
        false => "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        var other => other as string,
    };

    /// <summary>Understands <c>TimeSpan.FromSeconds(5)</c> and the methods like it.</summary>
    private static string? TimeOf(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellationToken) =>
        expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access, ArgumentList.Arguments: [var amount] }
        && _units.TryGetValue(access.Name.Identifier.ValueText, out double unit)
        && model.GetSymbolInfo(expression, cancellationToken).Symbol?.ContainingType.ToDisplayString() == "System.TimeSpan"
        && model.GetConstantValue(amount.Expression, cancellationToken).Value is IConvertible number
            ? ((long)(number.ToDouble(CultureInfo.InvariantCulture) * unit)).ToString(CultureInfo.InvariantCulture)
            : null;
}
