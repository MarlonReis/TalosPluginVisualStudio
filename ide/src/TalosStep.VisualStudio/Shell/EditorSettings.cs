#pragma warning disable VSEXTPREVIEW_SETTINGS // The settings API is a preview in 17.14. docs/architecture.md records the risk.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Settings;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Reads the options that TalosStep.VisualStudio.InProc declares.</summary>
internal static class EditorSettings
{
    private static readonly SettingIdentifier<bool> _isEnabled = SettingIdentifier.Custom<bool>(EditorOptions.EnabledSetting);
    private static readonly SettingIdentifier<string> _trustedFolders = SettingIdentifier.Custom<string>(EditorOptions.TrustedSetting);

    private static readonly SettingIdentifier<bool> _isLensOnMethod = SettingIdentifier.Custom<bool>(EditorOptions.LensOnMethodSetting);

    /// <summary>True shows the usages above the method instead of above each definition.</summary>
    public static async Task<bool> IsLensOnMethodAsync(VisualStudioExtensibility extensibility, CancellationToken cancellationToken) =>
        (await extensibility.Settings().ReadEffectiveValuesAsync([EditorOptions.LensOnMethodSetting], cancellationToken).ConfigureAwait(false))
            .ValueOrDefault(_isLensOnMethod, false);

    public static async Task<EditorOptions> ReadAsync(VisualStudioExtensibility extensibility, CancellationToken cancellationToken) =>
        Convert(await extensibility.Settings()
            .ReadEffectiveValuesAsync([EditorOptions.EnabledSetting, EditorOptions.TrustedSetting], cancellationToken).ConfigureAwait(false));

    /// <summary>Calls back at every change until the result is disposed.</summary>
    public static Task<IDisposable> SubscribeAsync(
        VisualStudioExtensibility extensibility, Action<EditorOptions> changed, CancellationToken cancellationToken) =>
        extensibility.Settings().SubscribeAsync(
            (IReadOnlyCollection<SettingIdentifier>)[_isEnabled, _trustedFolders], cancellationToken, values => changed(Convert(values)));

    private static EditorOptions Convert(SettingValues values) => new(
        values.ValueOrDefault(_isEnabled, EditorOptions.Default.IsEnabled),
        values.ValueOrDefault(_trustedFolders, EditorOptions.Default.TrustedFolders));
}
