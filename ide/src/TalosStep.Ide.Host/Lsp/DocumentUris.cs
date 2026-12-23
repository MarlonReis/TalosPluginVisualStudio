using System;
using System.IO;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>Converts between the addresses of the protocol and paths.</summary>
internal static class DocumentUris
{
    /// <summary>Returns the absolute path of a feature file on disk, or null for anything else.</summary>
    public static string? ToFeaturePath(string uri)
    {
        // Some clients escape the colon after the drive letter, which System.Uri would not read as a drive.
        return Uri.TryCreate(uri.Replace("%3A", ":", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out Uri? parsed)
            && parsed.IsFile
            && parsed.LocalPath.EndsWith(".feature", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(parsed.LocalPath)
                : null;
    }

    public static string FromPath(string path) => new Uri(path).AbsoluteUri;
}
