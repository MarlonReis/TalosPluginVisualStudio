using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace TalosStep.VisualStudio.InProc;

/// <summary>An icon that runs a scenario.</summary>
internal sealed class RunGlyphTag(string path, RunMark mark) : IGlyphTag
{
    public string Path { get; } = path;

    public RunMark Mark { get; } = mark;
}

/// <summary>Puts the icons of <see cref="MarginBoard"/> in the feature files.</summary>
[Export(typeof(IViewTaggerProvider))]
[ContentType("text")]
[TagType(typeof(RunGlyphTag))]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class RunGlyphTaggerProvider : IViewTaggerProvider
{
    /// <inheritdoc/>
    public ITagger<T>? CreateTagger<T>(ITextView textView, ITextBuffer buffer)
        where T : ITag =>
        textView.TextBuffer == buffer
        && buffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument document)
        && document.FilePath.EndsWith(".feature", StringComparison.OrdinalIgnoreCase)
            ? new RunGlyphTagger(textView, document) as ITagger<T>
            : null;
}

/// <inheritdoc cref="RunGlyphTaggerProvider"/>
internal sealed class RunGlyphTagger : ITagger<RunGlyphTag>
{
    private readonly ITextView view;
    private readonly ITextDocument document;

    public RunGlyphTagger(ITextView view, ITextDocument document)
    {
        this.view = view;
        this.document = document;
        MarginBoard.Changed += OnChanged;
        view.Closed += OnClosed;
    }

    /// <inheritdoc/>
    public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

    /// <inheritdoc/>
    public IEnumerable<ITagSpan<RunGlyphTag>> GetTags(NormalizedSnapshotSpanCollection spans)
    {
        if (spans.Count == 0)
        {
            return [];
        }

        ITextSnapshot snapshot = spans[0].Snapshot;
        return MarginBoard.Find(document.FilePath)
            .Where(mark => mark.Line >= 1 && mark.Line <= snapshot.LineCount)
            .Select(mark => new TagSpan<RunGlyphTag>(snapshot.GetLineFromLineNumber(mark.Line - 1).Extent, new RunGlyphTag(document.FilePath, mark)))
            .Where(tag => spans.IntersectsWith(tag.Span));
    }

    private void OnChanged(string path)
    {
        if (path.Equals(document.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ITextSnapshot snapshot = view.TextSnapshot;
            TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
        }
    }

    private void OnClosed(object sender, EventArgs e)
    {
        MarginBoard.Changed -= OnChanged;
        view.Closed -= OnClosed;
    }
}

/// <summary>Draws the icons.</summary>
[Export(typeof(IGlyphFactoryProvider))]
[Name("TalosStepRunGlyph")]
[Order(After = "VsTextMarker")]
[ContentType("text")]
[TagType(typeof(RunGlyphTag))]
internal sealed class RunGlyphFactoryProvider : IGlyphFactoryProvider
{
    /// <inheritdoc/>
    public IGlyphFactory GetGlyphFactory(IWpfTextView view, IWpfTextViewMargin margin) => new RunGlyphFactory();
}

/// <inheritdoc cref="RunGlyphFactoryProvider"/>
internal sealed class RunGlyphFactory : IGlyphFactory
{
    private const string Play = "M 3,1 L 13,7.5 3,14 Z";
    private const string Check = "M 2,8 L 6,12 13,3";
    private const string Cross = "M 3,3 L 12,12 M 12,3 L 3,12";
    private const string Bar = "M 3,7.5 L 12,7.5";
    private const string Square = "M 3,3 L 12,3 12,12 3,12 Z";

    /// <inheritdoc/>
    public UIElement? GenerateGlyph(IWpfTextViewLine line, IGlyphTag tag)
    {
        if (tag is not RunGlyphTag run)
        {
            return null;
        }

        // The shape tells the state too, because some users do not see the difference between the colors.
        (string shape, Brush color, bool isFilled) = run.Mark.State switch
        {
            RunMarkState.Passed => (Check, Brushes.ForestGreen, false),
            RunMarkState.Failed => (Cross, Brushes.Crimson, false),
            RunMarkState.Skipped => (Bar, Brushes.DarkOrange, false),
            RunMarkState.Running => (Square, Brushes.SteelBlue, true),
            _ => (Play, Brushes.ForestGreen, run.Mark.State == RunMarkState.None),
        };
        Grid glyph = new()
        {
            Width = 16,
            Height = 16,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = run.Mark.Text,
            Children =
            {
                new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Stroke = color, StrokeThickness = isFilled ? 0 : 2, Fill = isFilled ? color : null },
            },
        };
        AutomationProperties.SetName(glyph, run.Mark.Text);
        glyph.MouseLeftButtonDown += (_, e) => e.Handled = true;
        glyph.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            MarginBoard.Click(run.Path, run.Mark.Line);
        };
        return glyph;
    }
}
