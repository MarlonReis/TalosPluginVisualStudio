using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace TalosStep.Ide.Inspector.TestApp;

/// <summary>The application that the tests of the inspector look at. It is another program, as the application of a user is.</summary>
internal static class Program
{
    public const string Secret = "hunter2-secret";

    [STAThread]
    private static int Main(string[] args)
    {
        switch (args.Single())
        {
            case "forms":
                Forms.Application.Run(CreateForm());
                return 0;
            case "frozen":
                Forms.Application.Run(Freeze(CreateForm()));
                return 0;
            case "choices":
                return new Application().Run(CreateChoices());
            default:
                return 1;
        }
    }

    private static Forms.Form CreateForm()
    {
        Forms.Form form = new() { Text = "Forms", Name = "forms", Width = 420, Height = 320, TopMost = true };
        Forms.GroupBox address = new() { Name = "panelA", Text = "Address", Top = 90, Width = 180, Height = 80 };
        address.Controls.Add(new Forms.Button { Name = "sameA", Text = "Same", Top = 30, Left = 10 });
        Forms.GroupBox contact = new() { Name = "panelB", Text = "Contact", Top = 90, Left = 200, Width = 180, Height = 80 };
        contact.Controls.Add(new Forms.Button { Name = "sameB", Text = "Same", Top = 30, Left = 10 });
        Forms.Button save = new() { Name = "save", Text = "Save", Top = 200, Left = 10 };
        Forms.Label state = new() { Name = "state", Text = "Waiting", Top = 240, Left = 10 };
        save.Click += (_, _) => state.Text = "Clicked";
        Forms.Panel outer = new() { Name = "outer", Top = 200, Left = 200, Width = 180, Height = 60 };
        Forms.Panel inner = new() { Name = "inner", Top = 5, Left = 5, Width = 170, Height = 50 };
        inner.Controls.Add(new Forms.TextBox { Name = "deep", Top = 10, Left = 10, Width = 100 });
        outer.Controls.Add(inner);
        form.Controls.AddRange(
        [
            new Forms.TextBox { Name = "user", Top = 10, Left = 10, Width = 150 },
            new Forms.TextBox { Name = "pin", Top = 45, Left = 10, Width = 150, UseSystemPasswordChar = true, Text = Secret },
            address,
            contact,
            outer,
            save,
            state,
        ]);
        return form;
    }

    /// <summary>Shows the window and then never answers again.</summary>
    private static Forms.Form Freeze(Forms.Form form)
    {
        Forms.Timer timer = new() { Interval = 300 };
        timer.Tick += (_, _) => Thread.Sleep(Timeout.Infinite);
        form.Shown += (_, _) => timer.Start();
        return form;
    }

    /// <summary>One control for each kind of action that the recorder knows.</summary>
    private static Window CreateChoices()
    {
        TextBox street = Identify(new TextBox { Height = 26 }, "street");
        ListBox sizes = Identify(new ListBox { Height = 70, ItemsSource = new[] { "Small", "Large" } }, "sizes");
        CheckBox agree = Identify(new CheckBox { Content = "Agree", IsThreeState = true, IsChecked = null }, "agree");
        Button reset = Identify(new Button { Content = "Reset", Height = 26 }, "reset");
        Button renamed = Identify(new Button { Content = "Before", Height = 26 }, "renamed");
        StackPanel rows = new();
        foreach (int number in Enumerable.Range(0, 30))
        {
            rows.Children.Add(Identify(new Button { Content = $"Row {number}", Height = 20 }, $"row{number}"));
        }

        // The person did not touch the list or the other button here. The application changed them.
        reset.Click += (_, _) =>
        {
            sizes.SelectedIndex = 0;
            AutomationProperties.SetName(renamed, "After");
        };
        StackPanel all = new() { Margin = new Thickness(12) };
        foreach (UIElement child in new UIElement[]
        {
            street,
            sizes,
            agree,
            reset,
            renamed,
            Identify(new Raw(AutomationControlType.Document) { Content = "Page", Height = 26 }, "page"),
            Identify(new Raw(AutomationControlType.Custom) { Content = "Chip", Height = 26 }, "chip"),
            Identify(new ScrollViewer { Height = 60, Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Visible }, "scroller"),
        })
        {
            all.Children.Add(child);
        }

        return new Window { Title = "Choices", Width = 420, Height = 460, Left = 20, Top = 20, Topmost = true, Content = all };
    }

    private static T Identify<T>(T element, string id)
        where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    /// <summary>A control that a company made. A click reports a text and a selection, and the selection has no list.</summary>
    private sealed class Raw(AutomationControlType type) : Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new RawPeer(this, type);

        protected override void OnClick()
        {
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(this);
            peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, "before", "after");
            peer.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
        }
    }

    private sealed class RawPeer(Raw owner, AutomationControlType type) : FrameworkElementAutomationPeer(owner), IValueProvider, ISelectionItemProvider
    {
        public string Value => "after";

        public bool IsReadOnly => false;

        public bool IsSelected => true;

        public IRawElementProviderSimple? SelectionContainer => null;

        public override object GetPattern(PatternInterface patternInterface) =>
            patternInterface is PatternInterface.Value or PatternInterface.SelectionItem ? this : base.GetPattern(patternInterface);

        public void SetValue(string value)
        {
        }

        public void Select()
        {
        }

        public void AddToSelection()
        {
        }

        public void RemoveFromSelection()
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => type;

        protected override string GetNameCore() => ((Raw)Owner).Content.ToString()!;
    }
}
