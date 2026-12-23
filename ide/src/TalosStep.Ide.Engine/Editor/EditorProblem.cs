using System.Collections.Immutable;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>The codes that the editor shows. They never change their meaning.</summary>
public static class ProblemCodes
{
    public const string Syntax = "TSG001";
    public const string Language = "TSG002";
    public const string UndefinedStep = "TSG003";
    public const string AmbiguousStep = "TSG004";
    public const string CaseId = "TSG005";
    public const string UnsafeCaseId = "TSG006";
    public const string MissingColumn = "TSG007";
    public const string GeneratedName = "TSG008";
    public const string UnusedDefinition = "TSG009";
}

/// <summary>A problem with its exact place in the editor.</summary>
/// <param name="Code">One of <see cref="ProblemCodes"/>.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Range">The text to underline.</param>
/// <param name="Message">The explanation, in English.</param>
/// <param name="Related">Other places that take part in the problem.</param>
public sealed record EditorProblem(
    string Code, DiagnosticSeverity Severity, TextRange Range, string Message, ImmutableArray<RelatedPlace> Related);

/// <summary>Another place that explains a problem.</summary>
public sealed record RelatedPlace(string Path, TextRange Range, string Message);
