using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>A definition with the type of its context.</summary>
public sealed record DefinitionDetails(DefinitionInfo Info, string ContextType)
{
    /// <summary>Longer code is cut. The place of the definition leads to the rest.</summary>
    private const int MaxCommand = 600;

    /// <summary>The name of the called method, which starts at the position of the definition.</summary>
    internal int NameLength => Info.Form == DefinitionForm.AsyncSentence ? "DefineAsync".Length : "Define".Length;

    /// <summary>The place of that name.</summary>
    public TextRange NameRange => ProblemFinder.PlaceOf(Info.Position, NameLength, string.Empty).Range;

    /// <summary>File, line and context, in one line.</summary>
    public string Summary => $"{Path.GetFileName(Info.Position.Path)}:{Info.Position.Line} \u00B7 {ContextType}";

    /// <summary>Describes the definition. The text of the project is always inside a code block, so it is never read as Markdown.</summary>
    public string Describe(bool useMarkdown)
    {
        string command = Command();
        string place = $"{Info.Text}\n{Path.GetFileName(Info.Position.Path)}, line {Info.Position.Line}\nContext: {ContextType}";
        return useMarkdown
            ? Block("text", place) + (command.Length == 0 ? string.Empty : "\n\n" + Block("csharp", command))
            : place + (command.Length == 0 ? string.Empty : "\nRuns: " + command);
    }

    /// <summary>Returns the definition at a place, or null when it moved or does not exist any more.</summary>
    public static DefinitionDetails? Find(BindingSnapshot bindings, SourcePosition position) => All(bindings).GetValueOrDefault(position);

    /// <summary>Every definition with a known text, by place. Several registries and frameworks can share one.</summary>
    internal static Dictionary<SourcePosition, DefinitionDetails> All(BindingSnapshot bindings)
    {
        Dictionary<SourcePosition, DefinitionDetails> result = [];
        foreach (RegistryInfo registry in bindings.Targets.SelectMany(target => target.Registries).Select(registry => registry.Info))
        {
            foreach (DefinitionInfo info in registry.Definitions)
            {
                result.TryAdd(info.Position, new DefinitionDetails(info, registry.ContextType));
            }
        }

        return result;
    }

    private static string Block(string language, string text)
    {
        string fence = "```";
        while (text.Contains(fence, StringComparison.Ordinal))
        {
            fence += '`';
        }

        return $"{fence}{language}\n{text}\n{fence}";
    }

    /// <summary>The code without the indentation that all lines after the first one share.</summary>
    private string Command()
    {
        string[] lines = (Info.Command ?? string.Empty).ReplaceLineEndings("\n").Split('\n');
        int indent = lines.Skip(1).Where(line => line.Trim().Length > 0)
            .Select(line => line.Length - line.TrimStart().Length).DefaultIfEmpty(0).Min();
        string text = string.Join('\n', lines.Select((line, index) => index == 0 ? line : line[Math.Min(indent, line.Length)..]));
        return text.Length > MaxCommand ? text[..MaxCommand] + "\u2026" : text;
    }
}
