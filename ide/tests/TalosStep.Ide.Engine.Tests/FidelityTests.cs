using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>The engine must give the answers of the framework.</summary>
[TestClass]
public sealed class FidelityTests
{
    public TestContext TestContext { get; set; } = null!;

    public static IEnumerable<object[]> RepositoryFeatures() => Directory
        .EnumerateFiles(TestFolder.Repository, "*.feature", SearchOption.AllDirectories)
        .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
        .Select(path => new object[] { Path.GetRelativePath(TestFolder.Repository, path) });

    [TestMethod]
    [DynamicData(nameof(RepositoryFeatures))]
    public void CasesAreTheOnesOfTheFramework(string file)
    {
        string path = Path.Combine(TestFolder.Repository, file);

        FeatureDocument document = new FeatureAnalyzer().Analyze(path, File.ReadAllText(path), 1, null, TestContext.CancellationToken);

        Assert.IsTrue(document.IsValid);
        Assert.AreEqual(JsonSerializer.Serialize(FeatureReader.Read(path)), JsonSerializer.Serialize(document.Cases));
    }

    [TestMethod]
    [DynamicData(nameof(RepositoryFeatures))]
    public void RecoveryGivesTheSameCasesForAValidFile(string file)
    {
        string path = Path.Combine(TestFolder.Repository, file);
        FeatureSource source = FeatureSource.Load(path);

        FeatureDocument document = new FeatureRecovery(path, source, TestContext.CancellationToken).Run(1, null);

        Assert.IsTrue(document.IsValid);
        Assert.AreEqual(JsonSerializer.Serialize(FeatureReader.Read(path)), JsonSerializer.Serialize(document.Cases));
    }

    [TestMethod]
    [DataRow("a step", "a step", false)]
    [DataRow("price is 5.00 (net)", "price is 5.00 (net)", false)]
    [DataRow("price is 5.00 (net)", "price is 5x00 (net)", false)]
    [DataRow("a # b", "a # b", false)]
    [DataRow("A step", "a step", false)]
    [DataRow("a step", "a step more", false)]
    [DataRow(@"I add (\d+)", "I add 5", true)]
    [DataRow(@"I add (\d+)", "I add 5 items", true)]
    [DataRow("a|b", "a", true)]
    [DataRow("a|b", "ab", true)]
    [DataRow("^a$", "a", true)]
    [DataRow("(?i)save", "SAVE", true)]
    [DataRow("caf\u00e9", "cafe\u0301", true)]
    [DataRow(@"\w+", "\u0131", true)]
    public void MatchesAreTheOnesOfTheFramework(string definition, string text, bool isPattern)
    {
        Bindings<object> framework = isPattern
            ? new Bindings<object>().Define(definition, (_, _) => 0, (_, _, _) => Task.CompletedTask)
            : new Bindings<object>().Define(definition, (_, _) => { });
        ScenarioCase item = new("X", "F", null, "T", new Location("f", 1, 1), null, [],
            [new Step("Given", "Given", text, new Location("f", 2, 1), null, [])]);
        bool expected;
        try
        {
            expected = framework.Bind(item).Steps.Length == 1;
        }
        catch (FormatException)
        {
            expected = false;
        }

        DefinitionInfo info = new()
        {
            Position = new SourcePosition("a.cs", 1, 1),
            Form = isPattern ? DefinitionForm.Pattern : DefinitionForm.Sentence,
            Status = DefinitionStatus.Resolved,
            Text = definition,
            IsConditional = false,
        };
        Registry registry = new(
            info.Position, "object", true, [new StepDefinition(info, isPattern ? StepPattern.TryCreate(definition) : null)]);

        Assert.AreEqual(expected ? StepStatus.Matched : StepStatus.Undefined, registry.Match(text).Status);
    }

    [TestMethod]
    [DataRow("XmlValidation.feature")]
    [DataRow("01-start.feature")]
    [DataRow("a b.feature")]
    [DataRow(".feature")]
    [DataRow("Donn\u00e9es.feature")]
    public void SuiteNameIsTheOneOfTheGenerator(string name)
    {
        using TestFolder folder = new();
        string path = folder.Write(name, "Feature: F\nScenario: S\nGiven a");

        string code = SuiteGenerator.Generate([path], "N", "B");

        StringAssert.Contains(code, "partial class " + SuiteNames.For(path) + " :");
    }

    /// <summary>The framework runs these files, so the editor must not underline anything in them.</summary>
    [TestMethod]
    public async Task EditorFindsNoProblemInTheRepository()
    {
        string project = Path.Combine(TestFolder.Repository, "tests", "TalosStep.Windows.Tests", "TalosStep.Windows.Tests.csproj");
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        workspace.SetTrust(TestFolder.Everything);
        ProjectSnapshot snapshot = await workspace.ReadAsync(project, TestContext.CancellationToken);
        ProblemFinder finder = new(new StepMatcher(), new CaseCatalog());

        string[] problems = [.. snapshot.Documents.SelectMany(document => finder.Find(snapshot, document, TestContext.CancellationToken)
            .Select(problem => $"{document.Path}({problem.Range.Start.Line + 1}): {problem.Code} {problem.Message}"))];

        Assert.HasCount(5, snapshot.Documents);
        Assert.AreEqual(string.Empty, string.Join('\n', problems));
    }

    /// <summary>
    /// The suites of the framework pass, so every step of a feature with a hand-written suite class has exactly one definition.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StepsOfTheRepositoryHaveOneDefinition(bool isTrusted)
    {
        string project = Path.Combine(TestFolder.Repository, "tests", "TalosStep.Windows.Tests", "TalosStep.Windows.Tests.csproj");
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        workspace.SetTrust(isTrusted ? TestFolder.Everything : string.Empty);
        FeatureListResult features = await workspace.ListFeaturesAsync(project, TestContext.CancellationToken);
        Assert.AreEqual(!isTrusted, features.IsPartial);
        if (isTrusted)
        {
            Assert.HasCount(5, features.Features);
        }

        foreach (string file in Directory.EnumerateFiles(Path.Combine(TestFolder.Repository, "support"), "*.feature"))
        {
            StepMatchResult result = await workspace.MatchAsync(
                new FeatureRequest { ProjectFile = project, Path = file }, TestContext.CancellationToken);

            Assert.IsTrue(result.IsAssociationCertain, file);
            Assert.IsTrue(result.Steps.All(step => step.Status == StepStatus.Matched), file);
        }
    }
}
