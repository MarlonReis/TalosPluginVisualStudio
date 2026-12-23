using System.IO;
using System.Text.RegularExpressions;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>The class name that <c>SuiteGenerator</c> gives to a feature file.</summary>
internal static class SuiteNames
{
    public const string Suffix = "FeatureTests";

    private static readonly Regex _notIdentifier = new(@"[^\p{L}\p{Nd}_]", RegexOptions.CultureInvariant);

    /// <summary>The name of the test method of a case.</summary>
    public static string MethodFor(string caseId) => "Case_" + Identifier(caseId);

    public static string For(string featurePath) => TypeName(Path.GetFileNameWithoutExtension(featurePath)) + Suffix;

    /// <summary>Makes a name that a type can have when something follows it.</summary>
    public static string TypeName(string value)
    {
        string name = Identifier(value);
        return (name.Length == 0 || char.IsDigit(name[0]) ? "_" : string.Empty) + name;
    }

    private static string Identifier(string value) => _notIdentifier.Replace(value, "_");
}
