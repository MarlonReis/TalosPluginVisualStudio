using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TalosStep.VisualStudio.InProc.Tests;

/// <summary>The window with one picture.</summary>
[TestClass]
public sealed class PictureTests : StudioTest
{
    [TestMethod]
    public async Task ThePictureFollowsTheBoardWhileItIsLoaded()
    {
        await OnInterfaceAsync(() =>
        {
            byte[] png = CreatePng();
            PictureView view = new();
            Image image = ImageOf(view);
            PictureBoard.Set(("A-1", "before", png));
            Assert.IsNull(image.Source);

            Raise(view, FrameworkElement.LoadedEvent);
            Assert.AreEqual((4, 3), (((BitmapSource)image.Source!).PixelWidth, ((BitmapSource)image.Source).PixelHeight));
            Raise(view, FrameworkElement.LoadedEvent);
            PictureBoard.Set(("A-2", "after", png));
            Assert.AreEqual("A-2" + Environment.NewLine + "after", AutomationProperties.GetName(image));
            Assert.AreEqual(AutomationProperties.GetName(image), ((TextBlock)view.Children[0]).Text);

            PictureBoard.Set(null);
            Assert.IsNull(image.Source);
            Assert.AreEqual(string.Empty, ((TextBlock)view.Children[0]).Text);
            Raise(view, FrameworkElement.UnloadedEvent);
            PictureBoard.Set(("A-3", "later", png));
            Assert.IsNull(image.Source);
            PictureBoard.Set(null);
        });
    }

    [TestMethod]
    public async Task TheZoomNeedsTheControlKey()
    {
        await OnInterfaceAsync(() =>
        {
            PictureView view = new();
            using HwndSource source = new(new HwndSourceParameters("TalosStep test") { WindowStyle = 0 });
            ScaleTransform zoom = (ScaleTransform)ImageOf(view).LayoutTransform;
            Assert.IsFalse(Turn(120) || Press(Key.Add));
            Assert.AreEqual(1, zoom.ScaleX);
            Native.HoldControl(true);
            try
            {
                Assert.IsTrue(Turn(120));
                Assert.AreEqual((1.25, 1.25), (zoom.ScaleX, zoom.ScaleY));
                Assert.IsTrue(Turn(-120));
                Assert.AreEqual(1, zoom.ScaleX, 0.0001);
                foreach ((Key key, double expected) in new[]
                {
                    (Key.OemPlus, 1.25), (Key.Add, 1.5625), (Key.OemMinus, 1.25), (Key.Subtract, 1), (Key.Add, 1.25), (Key.D0, 1), (Key.Subtract, 0.8), (Key.NumPad0, 1),
                })
                {
                    Assert.IsTrue(Press(key));
                    Assert.AreEqual(expected, zoom.ScaleX, 0.0001, key.ToString());
                }

                foreach (Key other in new[] { Key.Up, Key.A, Key.NumPad1, Key.Separator, Key.F1, Key.OemComma, Key.OemPeriod })
                {
                    Assert.IsFalse(Press(other), other.ToString());
                }

                for (int count = 0; count < 20; count++)
                {
                    Turn(120);
                }

                Assert.AreEqual(10, zoom.ScaleX);
                for (int count = 0; count < 40; count++)
                {
                    Turn(-120);
                }

                Assert.AreEqual(0.1, zoom.ScaleY);
            }
            finally
            {
                Native.HoldControl(false);
            }

            bool Turn(int delta) => Send(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

            bool Press(Key key) => Send(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });

            bool Send(RoutedEventArgs e)
            {
                view.RaiseEvent(e);
                return e.Handled;
            }
        });
    }

    [TestMethod]
    public async Task AClosedWindowKeepsNoPicture()
    {
        BridgeTests.Broker broker = new();
        SetExtensionContext(new ServiceCollection().AddSingleton(BridgeTests.CreateExtensibility(broker)).BuildServiceProvider(), broker);
        PictureWindow window = new();
        Assert.AreEqual("TalosStep", window.Title);
        Assert.AreEqual(ToolWindowPlacement.DocumentWell, window.ToolWindowConfiguration.Placement);
        Assert.IsNotNull(await window.GetContentAsync(Token));

        await OnInterfaceAsync(() => PictureBoard.Set(("A-1", "", CreatePng())));
        await window.OnHideAsync(Token);
        Assert.IsNull(PictureBoard.Current);
    }

    private static Image ImageOf(PictureView view) => (Image)((ScrollViewer)view.Children[1]).Content;

    private static void Raise(PictureView view, RoutedEvent moment) => view.RaiseEvent(new RoutedEventArgs(moment));

    private static byte[] CreatePng()
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 3, 96, 96, PixelFormats.Gray8, null, new byte[12], 4)));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
