using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Creation;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Screens;
using TalosStep.VisualStudio.Shell;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Visual Studio reads the data of a window by the names in its XAML, so the compiler does not find a mistake there.</summary>
[TestClass]
public sealed partial class WindowDataTests
{
    private static readonly Assembly Extension = typeof(CasesModel).Assembly;

    private readonly CultureInfo language = CultureInfo.CurrentUICulture;

    [TestCleanup]
    public void Restore() => CultureInfo.CurrentUICulture = language;

    [TestMethod]
    public void EveryBindingHasAProperty()
    {
        HashSet<string> known =
        [
            .. Extension.GetTypes().SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                .Where(property => property.IsDefined(typeof(DataMemberAttribute))).Select(property => property.Name),
        ];
        string[] windows = [.. Extension.GetManifestResourceNames().Where(name => name.EndsWith(".xaml", StringComparison.Ordinal))];
        Assert.IsGreaterThan(6, windows.Length);
        List<string> wrong = [];
        foreach (string window in windows)
        {
            using System.IO.StreamReader reader = new(Extension.GetManifestResourceStream(window)!);
            wrong.AddRange(Bindings().Matches(reader.ReadToEnd()).Select(match => match.Groups[1].Value)
                .Where(path => path.Length > 0 && !known.Contains(path)).Select(path => window + ": " + path));
        }

        Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
    }

    /// <summary>Visual Studio shows an error instead of the window when a style or a color does not exist.</summary>
    [TestMethod]
    public void EveryStyleAndColorExistsInVisualStudio()
    {
        string shell = System.IO.Path.Combine(
            HostProcessTests.Metadata("InProcFolder"), "bin", HostProcessTests.Metadata("Configuration"), "vs17_14", "Microsoft.VisualStudio.Shell.15.0.dll");
        using System.Reflection.PortableExecutable.PEReader file = new(System.IO.File.OpenRead(shell));
        MetadataReader library = file.GetMetadataReader();
        HashSet<string> known = [];
        foreach (TypeDefinition type in library.TypeDefinitions.Select(library.GetTypeDefinition))
        {
            string name = library.GetString(type.Name) + ".";
            known.UnionWith(type.GetProperties().Select(item => name + library.GetString(library.GetPropertyDefinition(item).Name)));
            known.UnionWith(type.GetFields().Select(item => name + library.GetString(library.GetFieldDefinition(item).Name)));
        }

        List<string> used = [];
        foreach (string window in Extension.GetManifestResourceNames().Where(name => name.EndsWith(".xaml", StringComparison.Ordinal)))
        {
            using System.IO.StreamReader reader = new(Extension.GetManifestResourceStream(window)!);
            used.AddRange(StaticNames().Matches(reader.ReadToEnd()).Select(match => match.Groups[1].Value));
        }

        Assert.IsNotEmpty(used);
        string[] wrong = [.. used.Distinct().Where(name => !known.Contains(name))];
        Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
    }

    [TestMethod]
    public async Task EveryWindowOpensWithItsTexts()
    {
        await using FakeStudio studio = new();
        using RecorderModel recorder = studio.Get<RecorderModel>();
        object[] windows =
        [
            studio.Get<CasesModel>(), studio.Get<EvidenceModel>(), studio.Get<LiveModel>(), studio.Get<SettingsModel>(), studio.Get<InspectorModel>(), recorder,
            studio.Get<UsageListData>(), new NewProjectModel(studio.Get<HostService>(), studio.Get<IShell>(), () => { }),
        ];

        // Only a choice and a picture can be empty when a window opens.
        string[] empty = [nameof(NewProjectModel.SelectedWindow), nameof(CasesModel.Selected), nameof(EvidenceModel.Image), nameof(EvidenceModel.PassedImage)];
        foreach (object window in windows)
        {
            PropertyInfo[] properties =
                [.. window.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.IsDefined(typeof(DataMemberAttribute)))];
            Assert.IsNotEmpty(properties);
            foreach (PropertyInfo property in properties)
            {
                object? value = property.GetValue(window);
                Assert.IsTrue(value is not null || empty.Contains(property.Name), $"{window.GetType().Name}.{property.Name}");
                Assert.IsFalse(value is "" && property.Name.EndsWith("Text", StringComparison.Ordinal), $"{window.GetType().Name}.{property.Name}");
            }
        }
    }

    [TestMethod]
    [DataRow("en")]
    [DataRow("pt-BR")]
    public void EveryTextIsInTheResources(string name)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(name);
        PropertyInfo[] texts = [.. typeof(Strings).GetProperties(BindingFlags.Static | BindingFlags.Public).Where(property => property.PropertyType == typeof(string))];
        Assert.IsGreaterThan(200, texts.Length);
        foreach (PropertyInfo text in texts)
        {
            Assert.AreEqual(Strings.Manager.GetString(text.Name), text.GetValue(null), text.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace((string?)text.GetValue(null)), text.Name);
        }
    }

    [GeneratedRegex(@"\{Binding (?:Path=)?(?:DataContext\.|Selected(?:Item|Value)\b\.?)?(\w*)")]
    private static partial Regex Bindings();

    [GeneratedRegex(@"\{x:Static \w+:(\w+\.\w+)\}")]
    private static partial Regex StaticNames();
}
