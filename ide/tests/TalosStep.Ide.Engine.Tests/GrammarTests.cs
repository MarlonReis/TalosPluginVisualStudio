using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Engine.Editor;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>
/// Runs the TextMate grammar with a small reader of the rules that it uses. Visual Studio has the real one, so this proves the rules
/// and not the final colors.
/// </summary>
[TestClass]
public sealed class GrammarTests
{
    private static readonly string Folder = typeof(GrammarTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "InProcFolder").Value!;

    private static readonly Dictionary<string, object> Grammar = Load();

    [TestMethod]
    [DataRow("# language: en", "comment[# language: en]")]
    [DataRow("  # Given a", "comment[  # Given a]")]
    [DataRow("Feature: a <b>", "keyword[Feature] punctuation[:] entity.name.section[ a ] variable[<b>]")]
    [DataRow("  Scenario Outline: x", "keyword[Scenario Outline] punctuation[:] entity.name.section[ x]")]
    [DataRow("Examples:", "keyword[Examples] punctuation[:]")]
    [DataRow("Scenario without colon", "")]
    [DataRow("@A-1 @b # c", "entity.name.tag[@A-1] entity.name.tag[@b]")]
    [DataRow("  Given I <v> \"a <b> c\" x", "keyword[Given] variable[<v>] string[\"a ] variable[<b>] string[ c\"]")]
    [DataRow("* a", "keyword[*]")]
    [DataRow("Givens a", "")]
    [DataRow("| a\\|b | <c> | \\n \\\\ |", "punctuation[|] constant[\\|] punctuation[|] variable[<c>] punctuation[|] constant[\\n] constant[\\\\] punctuation[|]")]
    [DataRow("\"\"\"xml\nGiven <a>\n```\n \"\"\" \nThen b", "punctuation[\"\"\"] storage[xml]\nstring[Given ] variable[<a>]\nstring[```]\npunctuation[\"\"\"]\nkeyword[Then]")]
    [DataRow("```\n\"\"\"\n```\n@t", "punctuation[```]\nstring[\"\"\"]\npunctuation[```]\nentity.name.tag[@t]")]
    [DataRow("Given \u00E9 \uD83D\uDE00 <\u00E9>", "keyword[Given] variable[<\u00E9>]")]
    public void TextIsColored(string text, string expected) => Assert.AreEqual(expected, Color(text));

    /// <summary>Fails when the framework gets a keyword without a color.</summary>
    [TestMethod]
    public void EveryKeywordHasAColor()
    {
        foreach (string keyword in Keywords.Headers.Select(item => item.Text))
        {
            Assert.AreEqual($"keyword[{keyword}] punctuation[:]", Color(keyword + ":"));
        }

        foreach (string keyword in Keywords.Steps)
        {
            Assert.AreEqual($"keyword[{keyword}]", Color(keyword + " a"));
        }
    }

    [TestMethod]
    public void TypingRulesAreValid()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "gherkin-language-configuration.json")));
        JsonElement root = json.RootElement;
        Regex indents = new(root.GetProperty("onEnterRules")[0].GetProperty("beforeText").GetString()!);

        Assert.AreEqual("#", root.GetProperty("comments").GetProperty("lineComment").GetString());
        CollectionAssert.AreEqual(
            new[] { "\"\"", "<>" },
            root.GetProperty("autoClosingPairs").EnumerateArray().Select(pair => $"{pair.GetProperty("open")}{pair.GetProperty("close")}").ToArray());
        Assert.IsTrue(Keywords.Headers.All(item => indents.IsMatch($"  {item.Text}: name")));
        Assert.IsFalse(indents.IsMatch("  Given a: b"));
    }

    private static Dictionary<string, object> Load()
    {
        XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore };
        using XmlReader reader = XmlReader.Create(Path.Combine(Folder, "Grammars", "gherkin.tmLanguage"), settings);
        return (Dictionary<string, object>)Read(XDocument.Load(reader).Root!.Elements().Single());

        static object Read(XElement element) => element.Name.LocalName switch
        {
            "dict" => element.Elements("key").ToDictionary(key => key.Value, key => Read(key.ElementsAfterSelf().First())),
            "array" => element.Elements().Select(Read).ToArray(),
            _ => element.Value,
        };
    }

    /// <summary>One line for each line with colors, and one part for each run of the same scope.</summary>
    private static string Color(string text)
    {
        List<string> lines = [];
        Dictionary<string, object>? open = null;
        string end = string.Empty;
        foreach (string line in text.Split('\n'))
        {
            string[] scopes = [.. Enumerable.Repeat(string.Empty, line.Length)];
            if (open is not null)
            {
                Array.Fill(scopes, NameOf(open));
                if (Regex.Match(line, end) is { Success: true } last)
                {
                    Array.Fill(scopes, string.Empty);
                    Capture(open, "endCaptures", last, scopes);
                    open = null;
                }
                else
                {
                    Apply(Patterns(open), line, 0, line.Length, scopes);
                }
            }
            else if (Patterns(Grammar).FirstOrDefault(rule => rule.ContainsKey("begin") && Regex.IsMatch(line, (string)rule["begin"])) is { } block)
            {
                Match first = Regex.Match(line, (string)block["begin"]);
                Capture(block, "beginCaptures", first, scopes);
                (open, end) = (block, ((string)block["end"]).Replace(@"\1", Regex.Escape(first.Groups[1].Value)));
            }
            else
            {
                Apply(Patterns(Grammar).Where(rule => rule.ContainsKey("match")), line, 0, line.Length, scopes);
            }

            string colored = Runs(line, scopes);
            if (colored.Length > 0)
            {
                lines.Add(colored);
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>At each place the rule that matches first wins, and the order of the rules decides between equal places.</summary>
    private static void Apply(IEnumerable<Dictionary<string, object>> rules, string line, int start, int end, string[] scopes)
    {
        while (start < end)
        {
            var found = rules
                .Select(rule => (Rule: rule, Match: new Regex((string)rule["match"]).Match(line[..end], start)))
                .Where(item => item.Match is { Success: true, Length: > 0 })
                .OrderBy(item => item.Match.Index)
                .FirstOrDefault();
            if (found.Rule is null)
            {
                return;
            }

            Fill(scopes, found.Match, NameOf(found.Rule));
            Capture(found.Rule, "captures", found.Match, scopes);
            start = found.Match.Index + found.Match.Length;
        }
    }

    private static void Capture(Dictionary<string, object> rule, string key, Match match, string[] scopes)
    {
        if (!rule.TryGetValue(key, out object? captures))
        {
            return;
        }

        foreach ((string group, object value) in (Dictionary<string, object>)captures)
        {
            Group part = match.Groups[int.Parse(group)];
            Dictionary<string, object> inner = (Dictionary<string, object>)value;
            Fill(scopes, part, NameOf(inner));
            if (inner.ContainsKey("patterns"))
            {
                // TextMate runs these rules on the text of the group alone, so "^" can match its start.
                string[] own = scopes[part.Index..(part.Index + part.Length)];
                Apply(Patterns(inner), part.Value, 0, part.Length, own);
                own.CopyTo(scopes, part.Index);
            }
        }
    }

    private static void Fill(string[] scopes, Group part, string name)
    {
        if (name.Length > 0)
        {
            Array.Fill(scopes, name, part.Index, part.Length);
        }
    }

    private static string NameOf(Dictionary<string, object> rule) =>
        rule.TryGetValue("name", out object? name) ? Shorten((string)name) : string.Empty;

    private static string Shorten(string name)
    {
        Assert.EndsWith(".talosstep.gherkin", name);
        return name.StartsWith("entity", StringComparison.Ordinal) ? string.Join('.', name.Split('.')[..3]) : name.Split('.')[0];
    }

    private static IEnumerable<Dictionary<string, object>> Patterns(Dictionary<string, object> rule) => ((object[])rule["patterns"])
        .Cast<Dictionary<string, object>>()
        .Select(item => item.TryGetValue("include", out object? name)
            ? (Dictionary<string, object>)((Dictionary<string, object>)Grammar["repository"])[((string)name)[1..]]
            : item);

    private static string Runs(string line, string[] scopes)
    {
        List<string> runs = [];
        for (int start = 0, index = 1; index <= line.Length; index++)
        {
            if (index == line.Length || scopes[index] != scopes[start] || line[index] == '@')
            {
                if (scopes[start].Length > 0)
                {
                    runs.Add($"{scopes[start]}[{line[start..index]}]");
                }

                start = index;
            }
        }

        return string.Join(' ', runs);
    }
}
