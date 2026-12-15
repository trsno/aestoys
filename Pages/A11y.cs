using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Aestoys.Pages;

/// <summary>
/// Names for controls that show their label beside them rather than in them (switches, sliders,
/// combo boxes, icon buttons): Narrator and UI Automation read the name, not the TextBlock next to it.
/// </summary>
internal static class A11y
{
    /// <summary>Sets the name unless one is already set.</summary>
    public static void Name(FrameworkElement e, string name)
    {
        if (string.IsNullOrEmpty(AutomationProperties.GetName(e)))
            AutomationProperties.SetName(e, name);
    }

    /// <summary>Names the input controls in a row's control part (it may be a panel holding a slider
    /// and its value) after the row's label.</summary>
    public static void NameInputs(object? control, string label)
    {
        switch (control)
        {
            case ContentControl { Content: string text } when !string.IsNullOrWhiteSpace(text):
                break;   // a check box or radio button that says what it is
            case ToggleButton or RangeBase or Selector or TextBox or PasswordBox:
                Name((FrameworkElement)control, label);
                break;
            case Panel p:
                foreach (var c in p.Children) NameInputs(c, label);
                break;
            case Decorator d:
                NameInputs(d.Child, label);
                break;
        }
    }

    /// <summary>A header's text: itself if it's a string, else its first non-empty TextBlock.</summary>
    public static string? HeaderText(object? header) => header switch
    {
        string s => s,
        TextBlock t when !string.IsNullOrWhiteSpace(t.Text) => t.Text,
        Panel p => p.Children.Cast<object>().Select(HeaderText).FirstOrDefault(x => x is not null),
        Decorator d => HeaderText(d.Child),
        ContentControl c => HeaderText(c.Content),
        _ => null,
    };

    /// <summary>Names icon-only template parts that FindName can't reach from a class handler (the
    /// navigation toggle and the menu's scroll buttons, whose UIA name was their icon's, "CaretUp24").</summary>
    public static void NameTemplateParts(DependencyObject root)
    {
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement f)
            {
                string id = AutomationProperties.GetAutomationId(f);
                string? label = id == "NavigationToggleButton" ? "Navigation" : f.Name switch
                {
                    "NavigationToggleButton" => "Navigation",
                    "PART_ButtonScrollUp" => "Scroll up",
                    "PART_ButtonScrollDown" => "Scroll down",
                    _ => f is RepeatButton { Command: { } cmd } ? ScrollLabel(cmd) : null,
                };
                if (label is not null) Name(f, label);
            }
            NameTemplateParts(c);
        }
    }

    private static string? ScrollLabel(System.Windows.Input.ICommand cmd) =>
        cmd == ScrollBar.LineUpCommand ? "Scroll up" : cmd == ScrollBar.LineDownCommand ? "Scroll down"
        : cmd == ScrollBar.LineLeftCommand ? "Scroll left" : cmd == ScrollBar.LineRightCommand ? "Scroll right" : null;

    /// <summary>Once at startup: names the parts of WPF-UI's templates that have no text, and the
    /// control in each card after the card's header.</summary>
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(Wpf.Ui.Controls.CardExpander), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) =>
        {
            if (o is Wpf.Ui.Controls.CardExpander x && x.Template?.FindName("ExpanderToggleButton", x) is FrameworkElement t && HeaderText(x.Header) is { } h)
                Name(t, h + " settings");
        }));
        // A page's scroll bar first shows when its content outgrows the window (e.g. after expanding a
        // card), after the window's walk. Loaded isn't raised for template parts without a handler of
        // their own, so this waits for the scroll bar to get a size.
        EventManager.RegisterClassHandler(typeof(ScrollBar), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((o, _) => NameTemplateParts((DependencyObject)o)));
        EventManager.RegisterClassHandler(typeof(Wpf.Ui.Controls.CardControl), FrameworkElement.LoadedEvent, new RoutedEventHandler((o, _) =>
        {
            if (o is Wpf.Ui.Controls.CardControl c && HeaderText(c.Header) is { } h) NameInputs(c.Content, h);
        }));
    }
}
