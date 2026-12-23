#pragma warning disable VSEXTPREVIEW_SETTINGS // The settings API is a preview in 17.14. docs/architecture.md records the risk.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Settings;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Shell;

/// <inheritdoc/>
internal sealed class RunSupport(VisualStudioExtensibility extensibility, OutputLog log) : IRunSupport
{
    /// <summary>Identifiers of the settings that TalosStep.VisualStudio.InProc declares.</summary>
    internal static readonly IReadOnlyDictionary<RunNotice, string> Settings = new Dictionary<RunNotice, string>
    {
        [RunNotice.Desktop] = "talosStep.warnBeforeRun",
        [RunNotice.Breakpoints] = "talosStep.explainBreakpoints",
    };

    internal const string VideoSetting = "talosStep.keepPassingVideo";

    public async Task<bool> IsWantedAsync(RunNotice notice, CancellationToken cancellationToken) =>
        (await extensibility.Settings().ReadEffectiveValuesAsync([Settings[notice]], cancellationToken).ConfigureAwait(false))
            .ValueOrDefault(SettingIdentifier.Custom<bool>(Settings[notice]), true);

    public async Task TurnOffAsync(RunNotice notice, CancellationToken cancellationToken)
    {
        SettingIdentifier<bool> setting = SettingIdentifier.Custom<bool>(Settings[notice]);
        await extensibility.Settings().WriteAsync(
            batch => batch.WriteSetting(setting, false), Strings.DoNotShowAgain, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> KeepsVideosAsync(CancellationToken cancellationToken) =>
        (await extensibility.Settings().ReadEffectiveValuesAsync([VideoSetting], cancellationToken).ConfigureAwait(false))
            .ValueOrDefault(SettingIdentifier.Custom<bool>(VideoSetting), false);

    public async Task KeepVideosAsync(CancellationToken cancellationToken)
    {
        SettingIdentifier<bool> setting = SettingIdentifier.Custom<bool>(VideoSetting);
        await extensibility.Settings().WriteAsync(batch => batch.WriteSetting(setting, true), Strings.EvidenceKeepVideos, cancellationToken).ConfigureAwait(false);
    }

    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        await extensibility.Documents().SaveAllAsync(cancellationToken).ConfigureAwait(false);
        await log.OpenAsync(extensibility, cancellationToken).ConfigureAwait(false);
        await extensibility.Shell().ShowToolWindowAsync<RunWindow>(activate: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> AttachAsync(DebugTarget target, CancellationToken cancellationToken)
    {
        IRunBridge? bridge = await extensibility.ServiceBroker.GetProxyAsync<IRunBridge>(
            IRunBridge.Configuration.ServiceDescriptor, cancellationToken).ConfigureAwait(false);
        using (bridge as IDisposable)
        {
            return bridge is not null && await bridge.AttachAsync(target.ProcessId, target.StartedUtc, target.Name, cancellationToken).ConfigureAwait(false);
        }
    }
}
