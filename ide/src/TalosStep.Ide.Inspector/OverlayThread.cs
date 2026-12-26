using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TalosStep.Ide.Inspector;

/// <summary>Draws outlines over the screen on its own thread, so a slow application never freezes them.</summary>
internal sealed class OverlayThread : IDisposable
{
    /// <summary>Long enough to find the mark. After that the application may have moved or closed, and the mark would show nothing.</summary>
    private const int Shown = 5000;

    private readonly Thread thread;
    private readonly List<OutlineForm> marks = [];
    private Control dispatcher = null!;
    private System.Windows.Forms.Timer end = null!;

    public OverlayThread()
    {
        using ManualResetEventSlim ready = new();
        thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            dispatcher = new Control();
            _ = dispatcher.Handle;
            end = new System.Windows.Forms.Timer { Interval = Shown };
            end.Tick += (_, _) => Show([]);
            ready.Set();
            Application.Run();
        })
        { IsBackground = true, Name = "TalosStep overlay" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
    }

    /// <summary>Runs work on the thread that has the message loop.</summary>
    public void Post(Action action) => dispatcher.BeginInvoke(action);

    /// <summary>Replaces the marks. An empty list removes them, and so do some seconds.</summary>
    public void Show(IReadOnlyList<Rectangle> areas) => Post(() =>
    {
        // Starts the time again
        end.Stop();
        end.Enabled = areas.Count > 0;
        while (marks.Count > areas.Count)
        {
            marks[^1].Dispose();
            marks.RemoveAt(marks.Count - 1);
        }

        while (marks.Count < areas.Count)
        {
            marks.Add(new OutlineForm(Color.OrangeRed, string.Empty));
        }

        foreach ((OutlineForm mark, Rectangle area) in marks.Zip(areas))
        {
            mark.Surround(area);
        }
    });

    public void Dispose() => Post(Application.ExitThread);
}

/// <summary>A hollow frame. It takes no click and no focus, and it is no window of the task bar.</summary>
internal sealed class OutlineForm : Form
{
    private const int Thickness = 3;
    private const int LabelHeight = 22;
    private const int Transparent = 0x20;
    private const int NoActivate = 0x08000000;
    private const int Layered = 0x80000;
    private const int TopMostStyle = 8;

    private readonly string label;

    public OutlineForm(Color color, string label)
    {
        this.label = label;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = color;
        ForeColor = Color.White;
        Opacity = 0.9;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= Transparent | NoActivate | Layered | TopMostStyle | NativeMethods.ToolWindow;
            return parameters;
        }
    }

    /// <summary>Only the frame is part of the window, so the control stays visible and reachable. An empty area hides the frame.</summary>
    public void Surround(Rectangle area)
    {
        Rectangle outer = Rectangle.Inflate(area, Thickness, Thickness);
        if (area.IsEmpty)
        {
            Hide();
            return;
        }

        if (Bounds != outer || Region is null)
        {
            Bounds = outer;
            Region frame = new(new Rectangle(Point.Empty, outer.Size));
            frame.Exclude(new Rectangle(Thickness, Thickness, area.Width, area.Height));
            if (label.Length > 0)
            {
                frame.Union(LabelArea);
            }

            Region = frame;
        }

        if (!Visible)
        {
            Show();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (label.Length > 0)
        {
            TextRenderer.DrawText(e.Graphics, label, Font, LabelArea, ForeColor);
        }
    }

    private Rectangle LabelArea => new(0, 0, Math.Min(Width, TextRenderer.MeasureText(label, Font).Width + 12), LabelHeight);
}
