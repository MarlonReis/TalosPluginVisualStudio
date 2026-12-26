using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Checks what the VSIX contains. The package itself can only be created on Windows.</summary>
[TestClass]
public sealed class PackageTests
{
    private static readonly string Project = HostProcessTests.Metadata("InProcFolder");
    private static readonly string Output = Path.Combine(Project, "bin", HostProcessTests.Metadata("Configuration"), "vs17_14");

    [TestMethod]
    public void ManifestTargetsBothVersions() =>
        AssertManifest(XDocument.Load(Path.Combine(Project, "source.extension.vsixmanifest")));

    /// <summary>One version for the extension, the helper processes, their messages and the package.</summary>
    [TestMethod]
    public void EveryPartHasTheSameVersion()
    {
        XNamespace schema = "http://schemas.microsoft.com/developer/vsx-schema/2011";
        string manifest = XDocument.Load(Path.Combine(Project, "source.extension.vsixmanifest")).Descendants(schema + "Identity").Single().Attribute("Version")!.Value;
        string shared = XDocument.Load(Path.Combine(Project, "..", "..", "Directory.Build.props")).Descendants("Version").Single().Value;

        CollectionAssert.AreEqual(new[] { ProtocolInfo.Version, ProtocolInfo.Version }, new[] { manifest, shared });
        Assert.AreEqual(ProtocolInfo.Version + ".0", typeof(EditorOptions).Assembly.GetName().Version!.ToString());
    }

    [TestMethod]
    public void MergedMetadataHasBothComponents()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, ".vsextension", "extension.json")));
        string?[] folders = [.. json.RootElement.GetProperty("services").EnumerateArray()
            .Select(service => service.GetProperty("serviceBaseDirectory").GetString()!.Replace('\\', '/')).Distinct().Order(StringComparer.Ordinal)];
        JsonElement menu = json.RootElement.GetProperty("controlPlacements").EnumerateArray()
            .Single(item => item.GetProperty("controlName").GetString()!.EndsWith(".TalosStepMenu"));

        Assert.AreEqual(". ./OutOfProc", string.Join(' ', folders));
        Assert.AreEqual(0x0104, menu.GetProperty("parent").GetProperty("legacyParentId").GetProperty("id").GetInt32());
    }

    [TestMethod]
    public void EditorIsRegisteredForFeatureFiles()
    {
        string metadata = File.ReadAllText(Path.Combine(Output, ".vsextension", "extension.json"));

        foreach (string text in new[] { "talosstep-gherkin", "\".feature\"", "code-languageserver-preview" })
        {
            StringAssert.Contains(metadata, text);
        }
    }

    /// <summary>
    /// The SDK puts every assembly of the output into the package, so each one must be registered. The check of the package drops the end
    /// ".resources" of a name, so the list has these names without it.
    /// </summary>
    [TestMethod]
    public void EveryAssemblyOfTheExtensionIsRegistered()
    {
        string folder = Path.Combine(Project, "..", "TalosStep.VisualStudio", "bin", HostProcessTests.Metadata("Configuration"), "vs17_14");
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Project, "..", "..", "docs", "dependencies.json")));
        string[] registered = [.. json.RootElement.GetProperty("packaged").EnumerateArray()
            .Single(item => item.GetProperty("folder").GetString() == "OutOfProc").GetProperty("assemblies").EnumerateArray().Select(item => item.GetString()!)];
        string[] built = [.. Directory.EnumerateFiles(folder, "*.dll", SearchOption.AllDirectories)
            .Select(file => Path.GetFileNameWithoutExtension(file).Replace(".resources", "", StringComparison.OrdinalIgnoreCase)).Distinct().Order(StringComparer.Ordinal)];

        CollectionAssert.AreEqual(built, registered.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The context menu of the editor has the commands, and the code information has its providers.</summary>
    [TestMethod]
    public void NavigationIsRegistered()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, ".vsextension", "extension.json")));
        string[] commands = [.. json.RootElement.GetProperty("controlPlacements").EnumerateArray()
            .Where(item => item.GetProperty("parent").TryGetProperty("legacyParentId", out JsonElement parent) && parent.GetProperty("id").GetInt32() == 0x02B1)
            .Select(item => item.GetProperty("controlName").GetString()!.Split('.')[^1])];
        string[] parts = [.. json.RootElement.GetProperty("parts").EnumerateArray()
            .Select(item => item.GetProperty("serviceMoniker").GetProperty("name").GetString()!.Split('.')[^1])];

        CollectionAssert.AreEquivalent(new[] { "DebugHereCommand", "FindUsagesCommand", "GoToGherkinCommand", "RenameSentenceCommand", "RunHereCommand" }, commands);
        CollectionAssert.IsSubsetOf(
            new[] { "DefinitionTaggerProvider", "DefinitionLensProvider", "ScenarioTaggerProvider", "ScenarioLensProvider", "RunLensProvider", "DebugLensProvider", "DocumentListener" }, parts);
    }

    /// <summary>Visual Studio looks for the XAML by the full name of the class.</summary>
    [TestMethod]
    [DataRow("UsageWindowContent")]
    [DataRow("SettingsContent")]
    [DataRow("NewProjectContent")]
    [DataRow("CasesContent")]
    [DataRow("RunContent")]
    [DataRow("InspectorContent")]
    [DataRow("RecorderContent")]
    [DataRow("EvidenceContent")]
    public void EveryScreenHasItsContent(string name)
    {
        using Stream? content = typeof(EditorOptions).Assembly.GetManifestResourceStream($"TalosStep.VisualStudio.Shell.{name}.xaml");

        XDocument screen = XDocument.Load(content!);
        Assert.AreEqual("DataTemplate", screen.Root!.Name.LocalName);

        // Without it, the text of a list inside the window is black, also in the dark theme.
        XElement layout = screen.Root.Elements().Last();
        StringAssert.Contains(layout.Attribute("TextElement.Foreground")!.Value, "ToolWindowTextBrushKey");

        // A screen reader says only the type of a control without a name.
        string[] unnamed = [.. screen.Descendants()
            .Where(item => item.Name.LocalName is "TextBox" or "ComboBox" or "ListBox" or "TreeView" or "Slider" or "Button" or "CheckBox")
            .Where(item => item.Attribute("AutomationProperties.Name") is null && item.Attribute("Content") is null)
            .Select(item => item.Name.LocalName)];
        Assert.IsEmpty(unnamed, string.Join(", ", unnamed));
    }

    [TestMethod]
    public void SettingsHaveTheNamesAndDefaultsThatTheEditorReads()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, ".vsextension", "settingsRegistration.json")));
        JsonElement settings = json.RootElement.GetProperty("properties");

        Assert.AreEqual(EditorOptions.Default.IsEnabled, settings.GetProperty(EditorOptions.EnabledSetting).GetProperty("default").GetBoolean());
        Assert.AreEqual(EditorOptions.Default.TrustedFolders, settings.GetProperty(EditorOptions.TrustedSetting).GetProperty("default").GetString());
        Assert.IsTrue(settings.GetProperty("talosStep.warnBeforeRun").GetProperty("default").GetBoolean());
        Assert.IsTrue(settings.GetProperty("talosStep.explainBreakpoints").GetProperty("default").GetBoolean());
        Assert.IsFalse(settings.GetProperty(EditorOptions.LensOnMethodSetting).GetProperty("default").GetBoolean());
    }

    /// <summary>Visual Studio ignores a wrong path without a message, so the colors would only be missing.</summary>
    [TestMethod]
    public void RegisteredGrammarFilesExist()
    {
        XNamespace schema = "http://schemas.microsoft.com/developer/vsx-schema/2011";
        string[] registrations = [.. XDocument.Load(Path.Combine(Project, "source.extension.vsixmanifest"))
            .Descendants(schema + "Asset")
            .Where(asset => asset.Attribute("Type")!.Value == "Microsoft.VisualStudio.VsPackage")
            .Select(asset => asset.Attribute("Path")!.Value)];
        string[] paths = [.. registrations.SelectMany(file => File.ReadAllLines(Path.Combine(Project, file)))
            .Where(line => line.Contains("$PackageFolder$"))
            .Select(line => line.Split("$PackageFolder$\\")[1].TrimEnd('"'))];

        CollectionAssert.AreEqual(new[] { "Grammars", "gherkin-language-configuration.json", @"Host\Templates" }, paths);

        // The build copies the template package, and VsixHasTheExpectedContent looks for it.
        foreach (string file in paths.SkipLast(1).Append("Grammars/gherkin.tmLanguage").Concat(registrations))
        {
            Assert.IsTrue(Path.Exists(Path.Combine(Project, file)), file);
        }
    }

    [TestMethod]
    public void EveryMetadataTextIsTranslated()
    {
        string metadata = File.ReadAllText(Path.Combine(Output, ".vsextension", "extension.json"))
            + File.ReadAllText(Path.Combine(Output, ".vsextension", "settingsRegistration.json"));
        string[] english = Keys(Path.Combine(Output, ".vsextension", "string-resources.json"));
        string[] portuguese = Keys(Path.Combine(Output, ".vsextension", "pt-BR", "string-resources.json"));

        CollectionAssert.AreEquivalent(english, portuguese);
        Assert.IsTrue(english.All(key => metadata.Contains($"%{key}%")));
    }

    [TestMethod]
    public void VsixHasTheExpectedContent()
    {
        string? package = Directory.EnumerateFiles(Output, "*.vsix").FirstOrDefault();
        if (package is null)
        {
            Assert.Inconclusive("Pending: the VSIX is created only on Windows.");
        }

        using ZipArchive archive = ZipFile.OpenRead(package);
        string[] names = [.. archive.Entries.Select(entry => entry.FullName)];
        string[] expected =
        [
            "extension.vsixmanifest", "icon.png", "LICENSE.txt", ".vsextension/extension.json",
            ".vsextension/pt-BR/string-resources.json", ".vsextension/settingsRegistration.json", "TalosStep.VisualStudio.InProc.dll",
            "OutOfProc/TalosStep.VisualStudio.dll", "OutOfProc/pt-BR/TalosStep.VisualStudio.resources.dll",
            "gherkin-language-configuration.json", "TalosStep.Grammar.pkgdef", "TalosStep.Templates.pkgdef", "Grammars/gherkin.tmLanguage",
            "Host/TalosStep.Ide.Host.dll", "Host/TalosStep.Ide.Host.runtimeconfig.json", "Inspector/TalosStep.Ide.Inspector.dll", "Inspector/TalosStep.Ide.Inspector.runtimeconfig.json", "Host/StreamJsonRpc.dll",
            "Host/pt-BR/TalosStep.Ide.Host.resources.dll", "Host/Templates/TalosStep.Templates.nupkg", "Schemas/talosstep.schema.json",
        ];
        CollectionAssert.IsSubsetOf(expected, names);
        using Stream manifest = archive.GetEntry("extension.vsixmanifest")!.Open();
        AssertManifest(XDocument.Load(manifest));
    }

    private static string[] Keys(string file)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
        return [.. json.RootElement.EnumerateObject().Select(item => item.Name)];
    }

    private static void AssertManifest(XDocument manifest)
    {
        XNamespace schema = "http://schemas.microsoft.com/developer/vsx-schema/2011";
        XElement metadata = manifest.Root!.Element(schema + "Metadata")!;
        XElement installation = manifest.Root.Element(schema + "Installation")!;
        XElement[] targets = [.. installation.Elements(schema + "InstallationTarget")];

        Assert.AreEqual(
            "TalosStep.VisualStudio.7d0a4c52-6f0e-4b52-9d59-0c6d1f7a3b11",
            metadata.Element(schema + "Identity")!.Attribute("Id")!.Value);
        Assert.AreEqual("TalosStep", metadata.Element(schema + "DisplayName")!.Value);
        CollectionAssert.IsSubsetOf(
            new[] { "TalosStep.Grammar.pkgdef", "TalosStep.Templates.pkgdef" },
            manifest.Descendants(schema + "Asset").Select(asset => asset.Attribute("Path")!.Value).ToArray());
        Assert.AreEqual("icon.png", metadata.Element(schema + "Icon")!.Value);
        Assert.AreEqual("LICENSE.txt", metadata.Element(schema + "License")!.Value);
        Assert.IsTrue(targets.All(target => target.Attribute("Version")!.Value.Replace(" ", "") == "[17.14,)"));
        CollectionAssert.AreEquivalent(
            new[] { "amd64", "arm64" },
            targets.Select(target => target.Element(schema + "ProductArchitecture")!.Value).ToArray());
    }
}
