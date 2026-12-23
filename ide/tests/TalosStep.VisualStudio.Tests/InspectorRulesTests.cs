using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TalosStep.VisualStudio.Tests;

/// <summary>Rules of the compiled inspector that hold on every system, without a desktop.</summary>
[TestClass]
public sealed class InspectorRulesTests
{
    private static readonly string Inspector = Path.Combine(
        HostProcessTests.Metadata("InProcFolder"), "..", "TalosStep.Ide.Inspector", "bin", HostProcessTests.Metadata("Configuration"),
        "net10.0-windows10.0.19041.0", "TalosStep.Ide.Inspector.dll");

    /// <summary>Inspecting and recording cannot send input when the program has no call that does it.</summary>
    [TestMethod]
    public void TheInspectorHasNoCallThatSendsInput()
    {
        using PEReader file = new(File.OpenRead(Inspector));
        MetadataReader reader = file.GetMetadataReader();
        string[] calls =
        [
            .. reader.MemberReferences.Select(reader.GetMemberReference).Where(member => member.Parent.Kind == HandleKind.TypeReference).Select(member =>
                $"{reader.GetString(reader.GetTypeReference((TypeReferenceHandle)member.Parent).Name)}.{reader.GetString(member.Name)}"),
        ];
        string[] natives =
        [
            .. reader.MethodDefinitions.Select(reader.GetMethodDefinition)
                .Where(method => !method.GetImport().Name.IsNil).Select(method => reader.GetString(method.GetImport().Name)),
        ];

        // The searches of this test work: both of these are allowed and must be found.
        CollectionAssert.Contains(calls, "AutomationElement.FromHandle");
        Assert.IsTrue(natives.Any(name => name.StartsWith("GetCursorPos", StringComparison.Ordinal)));

        string[] patterns = ["InvokePattern", "ValuePattern", "SelectionItemPattern", "TogglePattern", "ScrollPattern", "ExpandCollapsePattern", "WindowPattern", "ScrollItemPattern"];
        string[] allowed = [".get_Current", ".get_Cached"];
        CollectionAssert.AreEqual(
            Array.Empty<string>(),
            calls.Where(call => (patterns.Any(pattern => call.StartsWith(pattern + ".", StringComparison.Ordinal))
                    && !allowed.Any(end => call.EndsWith(end, StringComparison.Ordinal))
                    && !IsField(call))
                || call is "AutomationElement.SetFocus" || call.StartsWith("SendKeys.", StringComparison.Ordinal)
                || call.StartsWith("UiDriver", StringComparison.Ordinal)).ToArray());
        string[] forbidden = ["SendInput", "mouse_event", "keybd_event", "PostMessage", "SendMessage", "SetCursorPos", "SetForegroundWindow", "SetFocus", "BlockInput"];
        CollectionAssert.AreEqual(Array.Empty<string>(), natives.Where(name => forbidden.Any(item => name.StartsWith(item, StringComparison.Ordinal))).ToArray());

        // The identifiers of a pattern, its events and its properties are static fields.
        bool IsField(string call) => call.EndsWith("Pattern.Pattern", StringComparison.Ordinal)
            || call.EndsWith("Event", StringComparison.Ordinal) || call.EndsWith("Property", StringComparison.Ordinal);
    }

    /// <summary>A picture of the application must stay in memory.</summary>
    [TestMethod]
    public void TheInspectorWritesNoFile()
    {
        using PEReader file = new(File.OpenRead(Inspector));
        MetadataReader reader = file.GetMetadataReader();
        HashSet<string> types = [.. reader.TypeReferences.Select(reader.GetTypeReference).Select(type => reader.GetString(type.Name))];

        Assert.Contains("AutomationElement", types);
        foreach (string type in new[] { "File", "FileStream", "StreamWriter", "Directory", "HttpClient", "Clipboard" })
        {
            Assert.DoesNotContain(type, types);
        }
    }
}
