using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>Writes the code of a recording. The user sees it, and can change it, before anything is inserted.</summary>
public static class TestWriter
{
    private const string Unit = "    ";
    private const string FeatureUnit = "  ";

    private static readonly Regex _caseId = new(@"\A[A-Za-z]+-\d+\z", RegexOptions.CultureInvariant);

    public static WriteTestResult Write(ProjectSnapshot? project, WriteTestRequest request)
    {
        EditRefusal refusal = project is null ? EditRefusal.NoProject
            : request.Steps.Count == 0 ? EditRefusal.NothingRecorded
            : request.Steps.Any(step => CommandCatalog.IsCheck(step.Command) && step.Scopes.Count > 0) ? EditRefusal.ScopedCheck
            : EditRefusal.None;
        return refusal != EditRefusal.None ? Refuse(refusal)
            : request.Style == TestStyle.Fluent ? WriteFluent(project!, request)
            : WriteGherkin(project!, request);
    }

    private static WriteTestResult Refuse(EditRefusal refusal) => new(refusal, string.Empty, string.Empty, []);

    private static WriteTestResult WriteFluent(ProjectSnapshot project, WriteTestRequest request)
    {
        (SyntaxTree Tree, SemanticModel Model)? file = project.Sources.Find(request.Path);
        if (file?.Tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault() is not { } type)
        {
            return Refuse(EditRefusal.NotInClass);
        }

        SemanticModel model = file.Value.Model;
        int place = type.OpenBraceToken.Span.End;
        string NameOf(string space, string name) => project.Sources.NameOf(model, place, space, name);
        ISymbol[] members = [.. model.LookupSymbols(place)];

        HashSet<string> names = [.. members.Select(member => member.Name)];
        List<string> constants = [];
        List<string> calls = [];
        foreach (RecordedStep step in request.Steps)
        {
            string value = CommandCode.ValueOf(step);
            if (IsText(step))
            {
                value = CommandCode.NameOf(step, names);
                constants.Add(Unit + CommandCode.Declare(step, value, NameOf));
            }

            calls.Add(CommandCode.Write(step, value, name => !names.Contains(name)));
        }

        string id = _caseId.IsMatch(request.CaseId) ? CommandCode.Quote(request.CaseId) : string.Empty;
        string token = members.Any(member => member is IPropertySymbol { Name: "TestContext" }) ? "TestContext.CancellationToken" : string.Empty;
        string method = Enumerable.Range(1, int.MaxValue)
            .Select(number => MethodOf(request.Title) + (number == 1 ? string.Empty : number.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .First(name => !names.Contains(name));

        // Packages that are not restored hide the type, but the other tests of the class show that the short name works.
        bool hasTests = type.DescendantNodes().OfType<AttributeSyntax>().Any(attribute => attribute.Name.ToString() == "TestMethod");
        string[] lines =
        [
            $"[{(hasTests ? "TestMethod" : NameOf("Microsoft.VisualStudio.TestTools.UnitTesting", "TestMethod"))}]",
            $"public async {NameOf("System.Threading.Tasks", "Task")} {method}()",
            "{",
            .. constants,
            .. constants.Count == 0 ? (IEnumerable<string>)[] : [string.Empty],
            $"{Unit}await {SuiteOf(members) ?? $"{NameOf("TalosStep", "Talos")}.Configure().MainWindow({CommandCode.Quote(request.Window)}).Build()"}.Direct({id})",
            .. calls.Select(call => Unit + Unit + call),
            $"{Unit}{Unit}.RunAsync({token});",
            "}",
        ];
        return new WriteTestResult(EditRefusal.None, string.Join('\n', lines), string.Empty, []);
    }

    private static bool IsText(RecordedStep step) => step.Command is TestCommand.Fill or TestCommand.ShouldHaveValue;

    private static string MethodOf(string title)
    {
        string name = SuiteNames.TypeName(StepSentence.OneLine(title));
        return name == "_" ? "RecordedTest" : name;
    }

    /// <summary>The suite that the class already has. It knows the application and the evidence of the project.</summary>
    private static string? SuiteOf(IEnumerable<ISymbol> members) => members
        .Select(member => (member.Name, Type: member switch
        {
            IFieldSymbol field => field.Type.ToDisplayString(),
            IPropertySymbol property => property.Type.ToDisplayString(),
            _ => string.Empty,
        }))
        .Where(member => member.Type is "TalosStep.Suite" or "System.Lazy<TalosStep.Suite>")
        .Select(member => member.Name + (member.Type == "TalosStep.Suite" ? string.Empty : ".Value"))
        .FirstOrDefault();

    private static WriteTestResult WriteGherkin(ProjectSnapshot project, WriteTestRequest request)
    {
        if (project.Find(request.Path) is null)
        {
            return Refuse(EditRefusal.InvalidFeature);
        }

        Registry? registry = StepGenerator.RegistryOf(project, request.Path);
        InsertionPoint? place = registry is null ? null : InsertionPoint.Find(project.Sources, registry.Info);
        if (place is null)
        {
            return Refuse(EditRefusal.NoRegistry);
        }

        Dictionary<string, RecordedStep> sentences = [];
        List<string> reused = [];
        List<string> definitions = [];
        List<string> lines = _caseId.IsMatch(request.CaseId) ? ["@" + request.CaseId] : [];
        string title = StepSentence.OneLine(request.Title);
        lines.Add($"Scenario: {(title.Length == 0 ? "Recorded test" : title)}");
        ContextCode context = ContextCode.For(place.Context);
        foreach ((RecordedStep step, string keyword) in request.Steps.Zip(StepSentence.KeywordsOf(request.Steps)))
        {
            // Two texts that nobody wrote yet are two different texts.
            string text = Enumerable.Range(1, int.MaxValue).Select(number => StepSentence.Of(step) + (number == 1 ? string.Empty : $" ({number})"))
                .First(item => !sentences.TryGetValue(item, out RecordedStep? other) || IsSame(step, other));
            lines.Add($"{FeatureUnit}{keyword} {text}");
            if (!sentences.TryAdd(text, step))
            {
                continue;
            }

            if (registry!.Match(text).Status == StepStatus.Undefined)
            {
                definitions.AddRange(context.Define(step, text, place));
            }
            else
            {
                reused.Add(text);
            }
        }

        return new WriteTestResult(EditRefusal.None, string.Join('\n', lines), string.Join('\n', definitions), reused);
    }

    /// <summary>A step without its value is never the same. The other one then has an argument that differs.</summary>
    private static bool IsSame(RecordedStep step, RecordedStep other) =>
        !step.NeedsValue && step.Command == other.Command && step.Selector == other.Selector
        && step.Argument == other.Argument && step.Scopes.SequenceEqual(other.Scopes);

    /// <summary>How a definition gives commands to its context.</summary>
    private sealed record ContextCode(string? Receiver, bool IsPlan)
    {
        /// <summary>The context itself, or its first public member that can receive commands.</summary>
        public static ContextCode For(ITypeSymbol context) => Kind(context, "context") ?? context.GetMembers()
            .Where(member => member is { DeclaredAccessibility: Accessibility.Public or Accessibility.Internal, IsStatic: false })
            .Select(member => member switch
            {
                IFieldSymbol field => Kind(field.Type, "context." + field.Name),
                IPropertySymbol property => Kind(property.Type, "context." + property.Name),
                _ => null,
            })
            .FirstOrDefault(item => item is not null)
            ?? new ContextCode(null, IsPlan: default);

        public IEnumerable<string> Define(RecordedStep step, string text, InsertionPoint place)
        {
            string start = $".Define({CommandCode.Quote(text)}, (context, step) =>";
            if (Receiver is null)
            {
                return [$"{start} throw new {place.NameOf("System", "NotImplementedException")}({CommandCode.Quote(text)}))"];
            }

            bool isText = IsText(step);
            string value = isText ? CommandCode.NameOf(step, new HashSet<string> { "context", "step", "ui", "dialog", "panel" }) : string.Empty;
            string command = CommandCode.Write(step, value, name => name != "ui");
            string call = IsPlan
                ? $"{Receiver}.{(CommandCatalog.IsCheck(step.Command) ? "Check" : "Act")}(new {place.NameOf("TalosStep.Core", "StepOrigin")}(step.Phase, step.Text, step.Origin.File, step.Origin.Line), ui => ui{command})"
                : Receiver + command;
            return isText
                ? [start, "{", place.Unit + CommandCode.Declare(step, value, place.NameOf), $"{place.Unit}{call};", "})"]
                : [$"{start} {call})"];
        }

        private static ContextCode? Kind(ITypeSymbol type, string receiver) => type.ToDisplayString() switch
        {
            "TalosStep.BusinessPlan" => new ContextCode(receiver, true),
            "TalosStep.IDirect" => new ContextCode(receiver, false),
            _ => null,
        };
    }
}
