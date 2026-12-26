using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.VSSdkCompatibility;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using Microsoft.VisualStudio.Shell;

namespace TalosStep.VisualStudio.InProc;

/// <summary>The last picture. It is only in memory, and only the thread of the interface changes it.</summary>
internal static class PictureBoard
{
    private static (string Title, string Description, byte[] Png)? _current;

    public static event Action? Changed;

    public static (string Title, string Description, byte[] Png)? Current => _current;

    public static void Set((string Title, string Description, byte[] Png)? picture)
    {
        _current = picture;
        Changed?.Invoke();
    }
}

/// <summary>Receives pictures from the other process of the extension.</summary>
[VisualStudioContribution]
internal sealed class PictureBridge(VisualStudioExtensibility extensibility) : IPictureBridge
{
    /// <summary>The registration of the service.</summary>
    [VisualStudioContribution]
    public static BrokeredServiceConfiguration BrokeredServiceConfiguration => new(
        IPictureBridge.Configuration.ServiceName,
        IPictureBridge.Configuration.ServiceVersion,
        typeof(PictureBridge))
    {
        // Visual Studio refuses the other process of the extension without Public.
        ServiceAudience = BrokeredServiceAudience.Local | BrokeredServiceAudience.Public,
    };

    /// <inheritdoc/>
    public async Task ShowAsync(string title, string description, byte[] png, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        PictureBoard.Set((title, description, png));
        await extensibility.Shell().ShowToolWindowAsync<PictureWindow>(activate: true, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}

/// <summary>Shows one picture, with zoom.</summary>
[VisualStudioContribution]
internal sealed class PictureWindow : Microsoft.VisualStudio.Extensibility.ToolWindows.ToolWindow
{
    /// <summary>Visual Studio creates it.</summary>
    public PictureWindow() => Title = "TalosStep";

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new() { Placement = ToolWindowPlacement.DocumentWell };

    /// <inheritdoc/>
    public override async Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        return new WpfControlWrapper(new PictureView());
    }

    /// <summary>A closed window keeps no picture of the application.</summary>
    public override async Task OnHideAsync(CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        PictureBoard.Set(null);
    }
}

/// <summary>The picture at its own size or a multiple of it. The wheel with Ctrl changes the zoom.</summary>
internal sealed class PictureView : DockPanel
{
    private const double Step = 1.25;
    private readonly TextBlock text = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly Image image = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ScaleTransform zoom = new(1, 1);

    public PictureView()
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, VsBrushes.ToolWindowTextKey);
        SetResourceReference(BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
        image.LayoutTransform = zoom;
        SetDock(text, System.Windows.Controls.Dock.Top);
        _ = Children.Add(text);
        _ = Children.Add(new ScrollViewer
        {
            Content = image,
            Focusable = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                Zoom(e.Delta > 0 ? Step : 1 / Step);
                e.Handled = true;
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            double factor = Keyboard.Modifiers != ModifierKeys.Control ? 0 : e.Key switch
            {
                Key.OemPlus or Key.Add => Step,
                Key.OemMinus or Key.Subtract => 1 / Step,
                Key.D0 or Key.NumPad0 => 1 / zoom.ScaleX,
                _ => 0,
            };
            if (factor > 0)
            {
                Zoom(factor);
                e.Handled = true;
            }
        };

        // The view can be loaded again when the user moves the window.
        Loaded += (_, _) =>
        {
            PictureBoard.Changed -= Show;
            PictureBoard.Changed += Show;
            Show();
        };
        Unloaded += (_, _) => PictureBoard.Changed -= Show;
    }

    private void Zoom(double factor) => zoom.ScaleX = zoom.ScaleY = Math.Max(0.1, Math.Min(zoom.ScaleX * factor, 10));

    private void Show()
    {
        image.Source = PictureBoard.Current is { } picture ? Read(picture.Png) : null;
        text.Text = PictureBoard.Current is { } shown ? shown.Title + Environment.NewLine + shown.Description : string.Empty;
        AutomationProperties.SetName(image, text.Text);
    }

    private static BitmapSource Read(byte[] png)
    {
        using MemoryStream stream = new(png);
        return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }
}
