using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TalosStep.VisualStudio.InProc.Tests;

/// <summary>The icons beside the scenarios.</summary>
[TestClass]
public sealed class MarginTests : StudioTest
{
    private const string Feature = @"C:\p\Audit.FEATURE";

    [TestMethod]
    public void OnlyTheTextOfAFeatureHasIcons()
    {
        RunGlyphTaggerProvider provider = new();
        Editor feature = new(Feature, 3);
        Editor code = new(@"C:\p\Steps.cs", 3);
        Assert.IsNotNull(provider.CreateTagger<RunGlyphTag>(feature.View, feature.Buffer));
        Assert.IsNull(provider.CreateTagger<RunGlyphTag>(feature.View, code.Buffer));
        Assert.IsNull(provider.CreateTagger<RunGlyphTag>(code.View, code.Buffer));
        ITextBuffer plain = Stub.Of<ITextBuffer>((name, _) => name == "get_Properties" ? new PropertyCollection() : null);
        Assert.IsNull(provider.CreateTagger<RunGlyphTag>(Stub.Of<ITextView>((name, _) => name == "get_TextBuffer" ? plain : null), plain));
        feature.Close();
    }

    [TestMethod]
    public void IconsAreInTheLinesOfTheirScenarios()
    {
        Editor editor = new(Feature, 5);
        RunGlyphTagger tagger = new(editor.View, editor.Document);
        MarginBoard.Set(Feature, [.. new[] { 0, 1, 3, 5, 6 }.Select(line => new RunMark { Line = line })]);

        CollectionAssert.AreEqual(new[] { 1, 3, 5 }, LinesOf(editor.All));
        CollectionAssert.AreEqual(new[] { 3 }, LinesOf(new NormalizedSnapshotSpanCollection(new SnapshotSpan(editor.Snapshot, 23, 4))));
        Assert.IsEmpty(tagger.GetTags([]));
        ITagSpan<RunGlyphTag> tag = tagger.GetTags(editor.All).First();
        Assert.AreEqual((Feature, 0, 10), (tag.Tag.Path, tag.Span.Start.Position, tag.Span.Length));

        int[] LinesOf(NormalizedSnapshotSpanCollection spans) => [.. tagger.GetTags(spans).Select(item => item.Tag.Mark.Line)];
    }

    [TestMethod]
    public void NewIconsAreDrawnUntilTheFileCloses()
    {
        Editor editor = new(Feature, 2);
        RunGlyphTagger tagger = new(editor.View, editor.Document);
        MarginBoard.Set(Feature, []);
        List<Span> changes = [];
        tagger.TagsChanged += (_, e) => changes.Add(e.Span.Span);

        MarginBoard.Set(@"C:\p\Other.feature", []);
        Assert.IsEmpty(changes);
        MarginBoard.Set(Feature.ToLowerInvariant(), []);
        Assert.AreEqual(new Span(0, 22), changes.Single());

        Assert.IsTrue(editor.IsWatched);
        editor.Close();
        MarginBoard.Set(Feature, []);
        Assert.HasCount(1, changes);
        Assert.IsFalse(editor.IsWatched);
    }

    [TestMethod]
    public async Task EachStateHasItsShapeAndColor()
    {
        await OnInterfaceAsync(() =>
        {
            IGlyphFactory factory = new RunGlyphFactoryProvider().GetGlyphFactory(null!, null!);
            Assert.IsNull(factory.GenerateGlyph(null!, Stub.Of<IGlyphTag>((_, _) => null)));
            HashSet<string> shapes = [];
            foreach ((RunMarkState state, Brush color, bool isFilled) in new[]
            {
                (RunMarkState.None, Brushes.ForestGreen, true), (RunMarkState.Passed, Brushes.ForestGreen, false), (RunMarkState.Failed, Brushes.Crimson, false),
                (RunMarkState.Skipped, Brushes.DarkOrange, false), (RunMarkState.Running, Brushes.SteelBlue, true),
            })
            {
                System.Windows.Shapes.Path path = ShapeOf(Draw(state));
                Assert.AreSame(color, path.Stroke);
                Assert.AreEqual((isFilled ? 0d : 2d, isFilled ? color : null), (path.StrokeThickness, path.Fill));
                Assert.IsTrue(shapes.Add(path.Data.ToString()));
            }

            // A result that is not known has the shape of "run" without its color inside.
            System.Windows.Shapes.Path unknown = ShapeOf(Draw(RunMarkState.Unknown));
            Assert.IsFalse(shapes.Add(unknown.Data.ToString()));
            Assert.IsNull(unknown.Fill);
        });
    }

    [TestMethod]
    public async Task AClickOnAnIconIsReported()
    {
        await OnInterfaceAsync(() =>
        {
            Grid glyph = Draw(RunMarkState.Passed);
            Assert.AreEqual(("Run A-1", "Run A-1"), ((string)glyph.ToolTip, AutomationProperties.GetName(glyph)));
            foreach (RoutedEvent moment in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
            {
                MouseButtonEventArgs click = new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = moment };
                glyph.RaiseEvent(click);
                Assert.IsTrue(click.Handled);
            }
        });

        RunClick found = await MarginBoard.WaitForClickAsync(Token);
        Assert.AreEqual((Feature, 4), (found.Path, found.Line));
    }

    private static Grid Draw(RunMarkState state) =>
        (Grid)new RunGlyphFactory().GenerateGlyph(null!, new RunGlyphTag(Feature, new RunMark { Line = 4, State = state, Text = "Run A-1" }))!;

    private static System.Windows.Shapes.Path ShapeOf(Grid glyph) => (System.Windows.Shapes.Path)glyph.Children[0];
}
