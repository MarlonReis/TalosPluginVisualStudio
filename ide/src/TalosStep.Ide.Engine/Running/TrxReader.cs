using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Running;

/// <summary>The result of one test in a TRX file.</summary>
/// <param name="Categories">The tags of the scenario and the ID of the case.</param>
/// <param name="Outcome">Passed, failed or skipped.</param>
/// <param name="DurationMs">How long it ran.</param>
/// <param name="EvidenceFolder">The folder of the attached manifest, or null.</param>
public sealed record TrxResult(ImmutableArray<string> Categories, CaseOutcome Outcome, double DurationMs, string? EvidenceFolder)
{
    /// <summary>When the test ended.</summary>
    public DateTime EndUtc { get; init; }
}

/// <summary>Reads the results that the test program writes. Messages of failures stay in the file, because they can hold text of the screen.</summary>
public static class TrxReader
{
    private const string Manifest = "manifest.json";

    private static readonly XmlReaderSettings _settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>Returns the results of every TRX file in the folder, or null when there is none or one cannot be read.</summary>
    public static ImmutableArray<TrxResult>? ReadFolder(string folder)
    {
        try
        {
            string[] files = [.. Directory.EnumerateFiles(folder, "*.trx").Order(StringComparer.Ordinal)];
            if (files.Length == 0)
            {
                return null;
            }

            return [.. files.SelectMany(file => Read(file))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static List<TrxResult> Read(string file)
    {
        using XmlReader reader = XmlReader.Create(file, _settings);
        XElement root = XDocument.Load(reader).Root!;
        Dictionary<string, ImmutableArray<string>> categories = root.Descendants()
            .Where(element => element.Name.LocalName == "UnitTest")
            .GroupBy(element => Text(element, "id"))
            .ToDictionary(
                group => group.Key,
                group => group.Descendants().Where(element => element.Name.LocalName == "TestCategoryItem")
                    .Select(element => Text(element, "TestCategory")).ToImmutableArray());
        string attachments = Path.Combine(
            Path.GetDirectoryName(file)!,
            root.Descendants().Where(element => element.Name.LocalName == "Deployment").Select(element => Text(element, "runDeploymentRoot")).FirstOrDefault(string.Empty),
            "In");
        return
        [
            .. root.Descendants().Where(element => element.Name.LocalName == "UnitTestResult")
                .Select(element => new TrxResult(
                    categories.GetValueOrDefault(Text(element, "testId"), []),
                    OutcomeOf(Text(element, "outcome")),
                    DurationOf(Text(element, "duration")),
                    EvidenceOf(element, attachments))
                {
                    EndUtc = DateOf(Text(element, "endTime")),
                }),
        ];
    }

    private static double DurationOf(string text) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan duration) ? duration.TotalMilliseconds : 0;

    private static DateTime DateOf(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date.UtcDateTime : DateTime.MaxValue;

    /// <summary>Only what the file calls passed is passed.</summary>
    private static CaseOutcome OutcomeOf(string outcome) => outcome switch
    {
        "Passed" => CaseOutcome.Passed,
        "NotExecuted" or "Inconclusive" or "NotRunnable" or "Pending" => CaseOutcome.Skipped,
        _ => CaseOutcome.Failed,
    };

    private static string? EvidenceOf(XElement result, string attachments) => result.Descendants()
        .Where(element => element.Name.LocalName == "ResultFile")
        .Select(element => Path.GetFullPath(Path.Combine(
            attachments, Text(result, "relativeResultsDirectory"), Text(element, "path").Replace('\\', Path.DirectorySeparatorChar))))
        .Where(path => Path.GetFileName(path).Equals(Manifest, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        .Select(path => Path.GetDirectoryName(path)).FirstOrDefault();

    private static string Text(XElement element, string attribute) => element.Attribute(attribute)?.Value ?? string.Empty;
}
