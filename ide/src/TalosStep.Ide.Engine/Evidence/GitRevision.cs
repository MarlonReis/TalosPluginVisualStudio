using System;
using System.IO;
using System.Linq;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>Reads the current commit from the files of Git. It starts no program, because a repository can configure what Git runs.</summary>
public static class GitRevision
{
    private const int ShortLength = 10;

    /// <summary>The first letters of the commit, or null.</summary>
    public static string? Read(string folder)
    {
        try
        {
            for (string? parent = folder; parent is not null; parent = Path.GetDirectoryName(parent))
            {
                string git = Path.Combine(parent, ".git");
                if (File.Exists(git))
                {
                    // A linked working folder has a file with the place of its own data.
                    string text = File.ReadAllText(git).Trim();
                    return text.StartsWith("gitdir: ", StringComparison.Ordinal) ? ReadHead(Path.GetFullPath(text["gitdir: ".Length..], parent)) : null;
                }

                if (Directory.Exists(git))
                {
                    return ReadHead(git);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The history only loses one detail.
        }

        return null;
    }

    private static string? ReadHead(string git)
    {
        string head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
        if (!head.StartsWith("ref: ", StringComparison.Ordinal))
        {
            return Shorten(head);
        }

        string name = head["ref: ".Length..];
        string link = Path.Combine(git, "commondir");
        string common = File.Exists(link) ? Path.GetFullPath(File.ReadAllText(link).Trim(), git) : git;
        string packed = Path.Combine(common, "packed-refs");
        return !name.StartsWith("refs/", StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal) ? null
            : File.Exists(Path.Combine(common, name)) ? Shorten(File.ReadAllText(Path.Combine(common, name)).Trim())
            : !File.Exists(packed) ? null
            : File.ReadLines(packed).Where(line => line.EndsWith(" " + name, StringComparison.Ordinal)).Select(Shorten).FirstOrDefault();
    }

    private static string? Shorten(string text) =>
        text.Length >= ShortLength && text.AsSpan(0, ShortLength).ContainsAnyExcept("0123456789abcdef") == false ? text[..ShortLength] : null;
}
