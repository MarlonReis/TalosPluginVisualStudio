using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Tests;

[TestClass]
public sealed class BindingIndexTests
{
    private readonly Dictionary<string, string> files = [];

    public TestContext TestContext { get; set; } = null!;

    /// <summary>The compiler refuses this call, and the editor still has to read the file.</summary>
    [TestMethod]
    public void DefinitionWithAWrongArgumentNameHasNoCommand()
    {
        var definition = Registries("class S { object a = new Bindings<int>().Define(\"x\", wrong: (w, s) => { }); }").Single().Definitions.Single();

        Assert.AreEqual("x", definition.Text);
        Assert.IsNull(definition.Command);
    }

    [TestMethod]
    public void SignatureDecidesTheForm()
    {
        RegistryInfo registry = Registries(
            """
            class W { }
            class S
            {
                object a = new Bindings<W>()
                    .Define("one", (w, s) => { })
                    .DefineAsync("two", (w, s, t) => Task.CompletedTask)
                    .Define(@"three (\d)", (m, s) => m.Groups[1].Value, (w, x, t) => Task.CompletedTask)
                    .Define<int>(convert: (m, s) => 1, execute: (w, x, t) => Task.CompletedTask, pattern: "four");
            }
            """).Single();

        CollectionAssert.AreEqual(
            new[] { "Pattern four", "Pattern three (\\d)", "AsyncSentence two", "Sentence one" },
            registry.Definitions.Select(item => $"{item.Form} {item.Text}").ToArray());
        Assert.AreEqual("W", registry.ContextType);
        Assert.IsTrue(registry.IsComplete);
        Assert.AreEqual(new SourcePosition("/p/A.cs", 5, 10), registry.Definitions[^1].Position);
    }

    [TestMethod]
    public void ConstantsAreResolvedAcrossFiles()
    {
        files["/p/Texts.cs"] = "static class Texts { public const string A = \"a\" + B; public const string B = \"b\"; public static readonly string C = \"c\"; }";
        RegistryInfo registry = Registries(
            """
            class S
            {
                object a = new Bindings<int>()
                    .Define(Texts.A, (w, s) => { })
                    .Define("x " + Texts.B, (w, s) => { })
                    .Define($"y {Texts.B}", (w, s) => { })
                    .Define(nameof(S), (w, s) => { })
                    .Define(Texts.C, (w, s) => { })
                    .Define(null!, (w, s) => { })
                    .Define(Missing.D, (w, s) => { });
            }
            """).Single();

        CollectionAssert.AreEqual(
            new[] { "ab", "x b", "y b", "S", "?", "?", "?" },
            registry.Definitions.Reverse().Select(item => item.Status == DefinitionStatus.Resolved ? item.Text : "?").ToArray());
        Assert.AreEqual(8, registry.Definitions[2].Position.Line);
    }

    [TestMethod]
    public void InvalidPatternIsMarked()
    {
        DefinitionInfo item = Registries(
            "class S { object a = new Bindings<int>().Define(\"(\", (m, s) => 0, (w, x, t) => Task.CompletedTask); }").Single().Definitions.Single();

        Assert.AreEqual(DefinitionStatus.InvalidPattern, item.Status);
        Assert.AreEqual("(", item.Text);
    }

    [TestMethod]
    public void OtherMethodsNamedDefineAreIgnored() => Assert.IsEmpty(Registries(
        """
        class Bindings<T> { public Bindings<T> Define(string a, Action<T, int> b) => this; }
        class S { object a = new Bindings<int>().Define("x", (w, s) => { }); void Define(string a) { Define("b"); } }
        """));

    [TestMethod]
    [DataRow("var r = new Bindings<int>(); r.Define(\"a\", (w, s) => { }); r.Define(\"b\", (w, s) => { });")]
    [DataRow("Bindings<int> r = new(); (r).Define(\"a\", (w, s) => { }); r!.Define(\"b\", (w, s) => { });")]
    [DataRow("Bindings<int> r; r = new(); r = r.Define(\"a\", (w, s) => { }); ((Bindings<int>)r).Define(\"b\", (w, s) => { });")]
    [DataRow("Bindings<int> r = null; r = new Bindings<int>().Define(\"a\", (w, s) => { }); r.Define(\"b\", (w, s) => { });")]
    [DataRow("Bindings<int> r, q; q = r = new Bindings<int>().Define(\"a\", (w, s) => { }); q.Define(\"b\", (w, s) => { });")]
    [DataRow("var r = Create(); r.Define(\"b\", (w, s) => { });")]
    [DataRow("var r = Local(); r.Define(\"b\", (w, s) => { }); Bindings<int> Local() { var x = new Bindings<int>(); x.Define(\"a\", (w, s) => { }); return x; }")]
    [DataRow("var r = Computed.Define(\"b\", (w, s) => { });")]
    [DataRow("var r = Block; r.Define(\"b\", (w, s) => { });")]
    [DataRow("var r = Getter; r.Define(\"b\", (w, s) => { });")]
    [DataRow("var r = new Bindings<int>().AddA().Define(\"b\", (w, s) => { });")]
    [DataRow("var r = new Bindings<int>().Define(\"b\", (w, s) => { }); AddNested(r);")]
    [DataRow("var r = new Bindings<int>().Define(\"b\", (w, s) => { }); new Helper(r);")]
    [DataRow("shared.Define(\"a\", (w, s) => { }); Auto.Define(\"b\", (w, s) => { });")]
    [DataRow("shared.Define(\"a\", (w, s) => { }); Same().Define(\"b\", (w, s) => { });")]
    public void DefinitionsBelongToTheObjectThatReceivesThem(string body)
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            $$"""
            class S
            {
                static Bindings<int> shared = new();
                static Bindings<int> Auto { get; } = shared;
                static Bindings<int> Same() => shared;
                static Bindings<int> Computed => new Bindings<int>().Define("a", (w, s) => { });
                static Bindings<int> Block { get { return new Bindings<int>().Define("a", (w, s) => { }); } }
                static Bindings<int> Getter { get => new Bindings<int>().Define("a", (w, s) => { }); }
                static Bindings<int> Create() => new Bindings<int>().Define("a", (w, s) => { });
                static void AddNested(Bindings<int> n) { n.AddA(); }
                void Run() { {{body}} }
            }
            class Helper { Bindings<int> field; public Helper(Bindings<int> p) { field = p; field.Define("a", (w, s) => { }); } }
            static class Extensions
            {
                public static Bindings<int> AddA(this Bindings<int> e) { return e.Define("a", (w, s) => { }); }
            }
            """);

        RegistryInfo registry = registries.Single(item => item.Definitions.Any(definition => definition.Text == "b"));
        CollectionAssert.AreEquivalent(new[] { "a", "b" }, registry.Definitions.Select(item => item.Text).ToArray());
        Assert.IsTrue(registry.IsComplete);
    }

    [TestMethod]
    public void AnUnchangedResultOfAMethodIsTheRegistryOfTheMethod()
    {
        RegistryInfo registry = Registries(
            "class S { static Bindings<int> Create() => new Bindings<int>().Define(\"a\", (w, s) => { });\nobject b = Create(); }").Single();

        Assert.AreEqual(1, registry.Position.Line);
    }

    [TestMethod]
    public void AMethodThatReturnsASharedRegistryAddsNoOther()
    {
        RegistryInfo registry = Registries(
            """
            class S
            {
                static readonly Bindings<int> shared = new Bindings<int>().Define("a", (w, s) => { });
                static Bindings<int> Same() => shared;
                static S() { Same().Define("b", (w, s) => { }); }
            }
            """).Single();

        Assert.AreEqual(3, registry.Position.Line);

        CollectionAssert.AreEquivalent(new[] { "a", "b" }, registry.Definitions.Select(item => item.Text).ToArray());
    }

    [TestMethod]
    public void AnExtensionMethodReceivesItsSecondArgument()
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            """
            static class Extensions
            {
                public static void Fill(this string name, int count, Bindings<int> target) { target.Define("b", (w, s) => { }); }
            }
            class S
            {
                static readonly Bindings<int> shared = new Bindings<int>().Define("a", (w, s) => { });
                static S() { "x".Fill(1, shared); }
            }
            """);

        CollectionAssert.AreEquivalent(
            new[] { "a", "b" }, registries.Single(item => item.Definitions.Any(definition => definition.Text == "a")).Definitions.Select(item => item.Text).ToArray());
    }

    [TestMethod]
    public void EachCallOfAFactoryIsAnotherRegistry()
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            """
            class S
            {
                static Bindings<int> Create() => new Bindings<int>().Define("a", (w, s) => { });
                object x = Create().Define("x", (w, s) => { });
                object y = Create().Define("x", (w, s) => { });
            }
            """);

        CollectionAssert.AreEqual(new[] { 2, 2 }, registries.Select(item => item.Definitions.Count).ToArray());
    }

    [TestMethod]
    [DataRow("Add(Missing()); void Add(Bindings<int> p) => p.Define(\"a\", (w, s) => { });", "")]
    [DataRow("var r = Factory().Define(\"a\", (w, s) => { });", "int")]
    [DataRow("Bindings<int> r = null!; r?.Define(\"a\", (w, s) => { });", "int")]
    [DataRow("new Data(empty).Steps.Define(\"a\", (w, s) => { });", "int")]
    [DataRow("list[0].Define(\"a\", (w, s) => { });", "int")]
    [DataRow("lazy.Value.Define(\"a\", (w, s) => { });", "int")]
    [DataRow("empty.Define(\"a\", (w, s) => { });", "int")]
    [DataRow("lazy.GetType(); System.Threading.Volatile.Read(ref empty).Define(\"a\", (w, s) => { });", "int")]
    public void UnknownReceiverGivesAnIncompleteRegistry(string body, string context)
    {
        RegistryInfo registry = Registries(
            $$"""
            record Data(Bindings<int> Steps);
            abstract class S
            {
                List<Bindings<int>> list; Lazy<Bindings<int>> lazy; Bindings<int> empty;
                protected abstract Bindings<int> Factory();
                void Run() { {{body}} }
            }
            """).Single(item => item.Definitions.Count > 0);

        Assert.IsFalse(registry.IsComplete);
        Assert.AreEqual(context, registry.ContextType);
    }

    [TestMethod]
    public void AParameterThatReceivesNoDefinitionIsNoRegistry() => Assert.IsEmpty(
        Registries("class S { void First(Bindings<int> one) => Second(one); void Second(Bindings<int> two) { } }"));

    /// <summary>A property with code gives another registry each time, as a method does.</summary>
    [TestMethod]
    [DataRow("{ get { return new Bindings<int>().Define(\"a\", (w, s) => { }); } }")]
    [DataRow("{ get => new Bindings<int>().Define(\"a\", (w, s) => { }); }")]
    [DataRow("=> new Bindings<int>().Define(\"a\", (w, s) => { });")]
    public void EachReadingOfAPropertyWithCodeIsARegistry(string code)
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            $$"""
            class S
            {
                static Bindings<int> Make {{code}}
                object one = Make.Define("b", (w, s) => { });
                object two = Make.Define("c", (w, s) => { });
            }
            """);

        CollectionAssert.AreEquivalent(new[] { "a b", "a c" }, registries.Select(item => string.Join(' ', item.Definitions.Select(definition => definition.Text).Order())).ToArray());
    }

    /// <summary>Code that only receives the interface cannot add definitions, so the registry is complete.</summary>
    [TestMethod]
    public void TheInterfaceOfARegistryIsOnlyRead() => Assert.IsTrue(Registries(
        "class S { void Run(System.Action<IStepBinder<int>> read) => read(new Bindings<int>().Define(\"a\", (w, s) => { })); }").Single().IsComplete);

    [TestMethod]
    public void RegistryPassedToCodeWithoutSourceIsIncomplete()
    {
        // Volatile.Write<T> takes the registry as a parameter of type Bindings<int>.
        RegistryInfo registry = Registries(
            """
            class S
            {
                Bindings<int> field;
                void Run()
                {
                    var r = new Bindings<int>().Define("a", (w, s) => { });
                    System.Threading.Volatile.Write(ref field, r);
                }
            }
            """).Single(item => item.Definitions.Count > 0);

        Assert.IsFalse(registry.IsComplete);
    }

    [TestMethod]
    public void EveryBranchOfAChoiceReceivesTheDefinition()
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            """
            class S
            {
                void Run(bool c)
                {
                    var a = new Bindings<int>();
                    Bindings<int>? b = new Bindings<int>();
                    (c ? a : b).Define("x", (w, s) => { });
                    (b ?? a).Define("y", (w, s) => { });
                }
            }
            """);

        CollectionAssert.AreEqual(new[] { 2, 2 }, registries.Select(item => item.Definitions.Count).ToArray());
    }

    [TestMethod]
    public void CyclesEnd()
    {
        IReadOnlyList<RegistryInfo> registries = Registries(
            """
            class S
            {
                Bindings<int> a, b;
                Bindings<int> One(bool c) => c ? Two() : new Bindings<int>();
                Bindings<int> Two() => One(true);
                void Add(Bindings<int> p) { p.Define("x", (w, s) => { }); Add(p); }
                void Run() { a = b; b = a; a.Define("lost", (w, s) => { }); Add(One(false)); }
            }
            """);

        Assert.AreEqual("x", registries.Single(item => item.Definitions.Count > 0).Definitions.Single().Text);
    }

    [TestMethod]
    [DataRow("if (c) r.Define(\"a\", (w, s) => { });", true)]
    [DataRow("foreach (var i in new int[2]) r.Define(\"a\", (w, s) => { });", true)]
    [DataRow("r.Define(\"a\", (w, s) => { });", false)]
    [DataRow("if (c) { Action f = () => r.Define(\"a\", (w, s) => { }); }", false)]
    public void CallInABranchIsConditional(string body, bool expected) => Assert.AreEqual(
        expected,
        Registries($"class S {{ void Run(bool c, Bindings<int> r) {{ {body} }} }}").Single().Definitions.Single().IsConditional);

    [TestMethod]
    public void MistakesInCallbacksDoNotHideDefinitions()
    {
        RegistryInfo registry = Registries(
            """
            class S
            {
                object a = new Bindings<Missing>()
                    .Define("a", (w, s) => w.Do(Unknown.Value))
                    .Define("b (.)", (m, s) => Unknown.Parse(m), async (w, x, t) => await Nothing(x))
                    .Define("c", (w, s) => { int x = "text"; })
                    .Define("d", 5)
                    .Define(sentense: "typo", (w, s) => { })
                    .Define("e", (w, s) => { }, extra, more, extra: 2);
            }
            """).Single();

        Assert.AreEqual(DefinitionStatus.Unresolved, registry.Definitions.Single(item => item.Text is null).Status);
        CollectionAssert.IsSubsetOf(new[] { "a", "b (.)", "c", "d" }, registry.Definitions.Select(item => item.Text).ToArray());
    }

    [TestMethod]
    [DataRow("object x() => Steps().Bind(null!);", "one")]
    [DataRow("object x() => Steps().Bind(null!); object y() => Steps().Bind(null!);", "one")]
    [DataRow("object x() { var r = Steps(); return r.Resolve(null!); }", "one")]
    [DataRow("object x() { var r = Steps(); return Run(r); } object Run(IStepBinder<int> b) => b.Bind(null!);", "one")]
    [DataRow("Bindings<int> own = Other(); object x() => Steps().Bind(null!);", "one")]
    [DataRow("IStepBinder<int> own = Steps();", "one")]
    [DataRow("object own = new Bindings<int>().Define(\"three\", (w, s) => { });", "three")]
    [DataRow("object x() => Steps(); object y() => Other();", null)]
    [DataRow("object x() => 1;", null)]
    [DataRow("object x() => new Custom().Bind(null!);", null)]
    public void SuiteClassNamesItsRegistry(string members, string? expected)
    {
        files["/p/Steps.cs"] =
            """
            static class Texts
            {
                public static Bindings<int> Steps() => new Bindings<int>().Define("one", (w, s) => { });
                public static Bindings<int> Other() => new Bindings<int>().Define("two", (w, s) => { });
            }
            class Custom : IStepBinder<int> { public StepExecution<int> Bind(ScenarioCase item) => null!; }
            """;

        TargetBindings target = Index($"using static Texts; partial class LoginFeatureTests {{ {members} }}").Current.Targets.Single();

        Registry? registry = target.Suites.GetValueOrDefault("LoginFeatureTests");
        Assert.AreEqual(expected, registry?.Info.Definitions.FirstOrDefault()?.Text);
    }

    [TestMethod]
    public void EachTargetFrameworkHasItsOwnDefinitions()
    {
        files["/p/A.cs"] =
            """
            class S
            {
                object a = new Bindings<int>()
            #if NEW
                    .Define("new", (w, s) => { })
            #endif
                    .Define("both", (w, s) => { });
            }
            """;
        ProjectTarget old = Target("net8.0");
        BindingIndex index = BindingIndex.Create(
            new ProjectSources("/p/P.csproj", false, [old, old with { Framework = "net10.0", Symbols = ["NEW"] }], []),
            files.GetValueOrDefault,
            TestContext.CancellationToken);

        CollectionAssert.AreEqual(
            new[] { "net8.0 1", "net10.0 2" },
            index.Current.Targets.Select(target => $"{target.Framework} {target.Registries.Single().Info.Definitions.Count}").ToArray());
    }

    [TestMethod]
    public void UpdateFollowsChangesOfOtherFiles()
    {
        files["/p/Texts.cs"] = "static class Texts { public const string A = \"old\"; }";
        BindingIndex index = Index("class S { object a = new Bindings<int>().Define(Texts.A, (w, s) => { }); }");
        string? Text() => index.Current.Targets.Single().Registries.Single().Info.Definitions.Single().Text;
        Assert.AreEqual("old", Text());

        index.Update([new("/p/Texts.cs", "static class Texts { public const string A = \"new\"; }")], TestContext.CancellationToken);
        Assert.AreEqual("new", Text());

        index.Update([new("/p/Texts.cs", null), new("/p/None.cs", null)], TestContext.CancellationToken);
        Assert.IsNull(Text());
        Assert.IsFalse(index.Contains("/p/Texts.cs"));

        index.Update([new("/p/More.cs", "static class Texts { public const string A = \"more\"; }")], TestContext.CancellationToken);
        Assert.AreEqual("more", Text());
        Assert.IsTrue(index.Contains("/p/More.cs"));
    }

    /// <summary>Most changes are inside a method. Reading every file again for them would make a large project slow.</summary>
    [TestMethod]
    public void AChangeInsideAMethodReadsNoOtherFileAgain()
    {
        files["/p/Other.cs"] = "class Other { int x() { return 1; } }";
        BindingIndex index = Index("class S { object a = new Bindings<int>().Define(\"a\", (w, s) => { }); }");
        DefinitionInfo Read() => index.Current.Targets.Single().Registries.Single().Info.Definitions.Single();
        DefinitionInfo first = Read();

        index.Update([new("/p/Other.cs", "class Other { int x() { return 2; } }")], TestContext.CancellationToken);
        Assert.AreSame(first, Read());

        index.Update([new("/p/Other.cs", "class Other { int y() { return 2; } }")], TestContext.CancellationToken);
        Assert.AreNotSame(first, Read());
    }

    [TestMethod]
    public void ChangeInsideAMethodReachesTheFilesThatUseIt()
    {
        files["/p/Steps.cs"] = "class T { public static void Add(Bindings<int> p) { p.Define(\"a\", (w, s) => { }); } public static Bindings<int> Get() { return new(); } }";
        BindingIndex index = Index("class LoginFeatureTests { object x() { var r = T.Get(); T.Add(r); return r.Bind(null!); } }");
        string Texts() => string.Join(',', index.Current.Targets.Single().Suites["LoginFeatureTests"].Info.Definitions.Select(item => $"{item.Position.Line}{item.Text}"));
        Assert.AreEqual("1a", Texts());

        index.Update(
            [new("/p/Steps.cs", "\n// text\n" + files["/p/Steps.cs"].Replace("p.Define", "p.Define(\"b\", (w, s) => { });\np.Define", StringComparison.Ordinal))],
            TestContext.CancellationToken);

        Assert.AreEqual("3b,4a", Texts());
    }

    [TestMethod]
    public void APlaceIsTheSyntaxThatStartsThere()
    {
        SourceCode sources = Index("class S\n{\n    int x;\n}").Sources;

        Assert.AreEqual("x", sources.Locate(new SourcePosition("/p/A.cs", 3, 9)).Node.ToString());
    }

    /// <summary>A large file without registries has nothing else that notices the end.</summary>
    [TestMethod]
    public void ReadingAFileCanBeCanceled()
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText("class A { }", cancellationToken: TestContext.CancellationToken);
        SourceFactReader reader = new(CSharpCompilation.Create("a", [tree]).GetSemanticModel(tree), new SourceFacts(), new CancellationToken(canceled: true));

        Assert.ThrowsExactly<OperationCanceledException>(reader.Read);
    }

    [TestMethod]
    public void CanceledUpdateKeepsTheOldResult()
    {
        BindingIndex index = Index("class S { object a = new Bindings<int>(); }");
        BindingSnapshot before = index.Current;

        Assert.Throws<OperationCanceledException>(() => index.Update([new("/p/A.cs", "")], new CancellationToken(true)));

        Assert.AreSame(before, index.Current);
    }

    [TestMethod]
    public void PackageThatRepeatsABaseLibraryIsIgnored()
    {
        files["/p/A.cs"] = "class S { object a = new Bindings<int>().Define(\"a\", (w, s) => { }); }";
        string own = typeof(BindingIndexTests).Assembly.Location;

        BindingIndex index = BindingIndex.Create(
            new ProjectSources("/p/P.csproj", false, [Target("net10.0") with { References = ["/none/System.Runtime.dll", own] }], []),
            files.GetValueOrDefault,
            TestContext.CancellationToken);

        Assert.HasCount(1, index.Current.Targets.Single().Registries);
    }

    private IReadOnlyList<RegistryInfo> Registries(string source) =>
        [.. Index(source).Current.Targets.Single().Registries.Select(item => item.Info)];

    private BindingIndex Index(string source)
    {
        files["/p/A.cs"] = source;
        return BindingIndex.Create(
            new ProjectSources("/p/P.csproj", false, [Target("net10.0")], []), files.GetValueOrDefault, TestContext.CancellationToken);
    }

    private ProjectTarget Target(string framework) => new(
        framework,
        [.. files.Keys, "/p/Unreadable.cs"],
        [],
        [],
        ["System", "System.Collections.Generic", "System.Threading.Tasks", "TalosStep.Gherkin"]);
}
