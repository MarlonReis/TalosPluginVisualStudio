using System;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using TalosStep.Ide.Engine.Editor;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>A part of a text and what replaces it.</summary>
public sealed record TextChange(TextRange Range, string NewText);

/// <summary>What must change in one file.</summary>
/// <param name="Path">Absolute path of the file.</param>
/// <param name="Original">The text that the changes belong to, or null for a file that must be created.</param>
/// <param name="Changes">In file order, without overlaps.</param>
public sealed record FileChange(string Path, string? Original, ImmutableArray<TextChange> Changes)
{
    /// <summary>Identifies the state of the file. It does not reveal its text.</summary>
    public string Stamp => StampOf(Original);

    /// <summary>Two texts with the same stamp are the same text.</summary>
    public static string StampOf(string? text) => text is null ? string.Empty : Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text)));
}
