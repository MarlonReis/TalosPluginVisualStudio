using System;
using System.Globalization;
using System.Resources;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Resources;

/// <summary>The texts that the editor shows as they are. English is the default, with a pt-BR translation.</summary>
internal sealed class EditorTexts(CultureInfo culture)
{
    public static ResourceManager Manager { get; } = new("TalosStep.Ide.Host.Resources.EditorTexts", typeof(EditorTexts).Assembly);

    /// <summary>Uses the language of the client, or the one of the system when the client gives none that exists.</summary>
    public static EditorTexts For(string? locale)
    {
        try
        {
            return new EditorTexts(string.IsNullOrEmpty(locale) ? CultureInfo.CurrentUICulture : CultureInfo.GetCultureInfo(locale));
        }
        catch (CultureNotFoundException)
        {
            return new EditorTexts(CultureInfo.CurrentUICulture);
        }
    }

    public string Get(string name, params object[] values) => string.Format(CultureInfo.InvariantCulture, Manager.GetString(name, culture)!, values);

    public string Explain(RenameRefusal refusal) => Get("Refusal" + refusal);
}
