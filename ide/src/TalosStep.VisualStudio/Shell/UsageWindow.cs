using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Lists the steps that use a definition, by feature and case.</summary>
[VisualStudioContribution]
internal sealed class UsageWindow : ToolWindow
{
    private readonly UsageListData data;

    public UsageWindow(UsageListData data)
    {
        this.data = data;
        Title = Strings.UsagesTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new()
    {
        Placement = ToolWindowPlacement.DocumentWell,
        DockDirection = Dock.Bottom,
    };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new UsageWindowContent(data));
}

/// <summary>Visual Studio finds the XAML by the name of this class.</summary>
internal sealed class UsageWindowContent(UsageListData data) : RemoteUserControl(data);

/// <summary>The content of the list. There is one for the whole extension, because there is one window.</summary>
[DataContract]
internal sealed class UsageListData : NotifyPropertyChangedObject
{
    private string message = Strings.UsagesEmpty;

    /// <summary>A note above the list, or empty.</summary>
    [DataMember]
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    /// <summary>Name of the list for a screen reader.</summary>
    [DataMember]
    public string ListText { get; } = Strings.UsagesTitle;

    [DataMember]
    public ObservableList<UsageItem> Items { get; } = [];

    public void Show(IReadOnlyList<UsageNode> nodes, bool isPartial, Func<SourcePosition, CancellationToken, Task> open)
    {
        Message = isPartial ? Strings.UsagesPartial : string.Empty;
        Items.Clear();
        Items.AddRange(nodes.Select(node => new UsageItem(node, open)));
    }
}

/// <summary>One line of the list.</summary>
[DataContract]
internal sealed class UsageItem
{
    public UsageItem(UsageNode node, Func<SourcePosition, CancellationToken, Task> open)
    {
        Text = node.Text;
        Children = [.. node.Children.Select(child => new UsageItem(child, open))];
        Open = new AsyncCommand((_, cancellationToken) => node.Target is { } target ? open(target, cancellationToken) : Task.CompletedTask)
        {
            CanExecute = node.Target is not null,
        };
    }

    [DataMember]
    public string Text { get; }

    [DataMember]
    public IReadOnlyList<UsageItem> Children { get; }

    [DataMember]
    public AsyncCommand Open { get; }
}
