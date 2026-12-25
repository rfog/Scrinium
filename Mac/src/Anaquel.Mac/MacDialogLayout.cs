using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anaquel.Mac;

/// <summary>
/// The pieces of the settings windows, as the settings of Anaquel for Windows: tabs with headings, path boxes that leave room for their buttons, and the
/// messages and the buttons of the window below the tabs, always visible.
/// </summary>
internal static class MacDialogLayout
{
    public static StackPanel Page() => new() { Spacing = 8, Margin = new Thickness(18, 14) };

    public static TextBlock Heading(string text, bool top = true) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, top ? 10 : 0, 0, 0),
    };

    public static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };

    /// <summary>The first control takes the width left by the others, so the buttons never fall outside the window.</summary>
    public static Grid Fill(params Control[] controls)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < controls.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(i == 0 ? GridLength.Star : GridLength.Auto));
            Grid.SetColumn(controls[i], i);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }

    /// <summary>A label of fixed width and its field; a field without a width of its own takes the rest of the row.</summary>
    public static Grid Labeled(string label, Control field, double labelWidth = 200)
    {
        var grid = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions($"{labelWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},*") };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        grid.Children.Add(text);
        if (!double.IsNaN(field.Width)) field.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(field, 1);
        grid.Children.Add(field);
        return grid;
    }

    /// <summary><see cref="Fill(Control[])"/> for a row already built as a horizontal panel.</summary>
    public static Grid Fill(StackPanel row)
    {
        var children = row.Children.ToArray();
        row.Children.Clear();
        return Fill(children);
    }

    /// <summary>A list with its buttons below on the left and the fields of the selected item on the right, as the rule lists of Anaquel for Windows.</summary>
    public static Grid ListAndFields(ListBox list, Control listButtons, Control fields)
    {
        var left = new DockPanel { Margin = new Thickness(14, 14, 6, 0) };
        listButtons.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(listButtons, Dock.Bottom);
        left.Children.Add(listButtons);
        list.MinHeight = 0;
        left.Children.Add(list);
        var right = new ScrollViewer { Content = fields };
        Grid.SetColumn(right, 1);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("250,*") };
        body.Children.Add(left);
        body.Children.Add(right);
        return body;
    }

    /// <summary>Puts the pages in tabs and, below, the status text on the left and the buttons on the right.</summary>
    public static void Tabbed(Window window, IEnumerable<(string Header, StackPanel Page)> pages, Control buttons, TextBlock? status = null)
    {
        var tabs = new TabControl { Margin = new Thickness(8, 4, 8, 0) };
        foreach (var (header, page) in pages)
            tabs.Items.Add(new TabItem { Header = header, FontSize = 15, Content = new ScrollViewer { Content = page } });
        Frame(window, tabs, buttons, status);
    }

    /// <summary>A settings window of one page: the page and, below it, the status text on the left and the buttons on the right.</summary>
    public static void Single(Window window, StackPanel page, Control buttons, TextBlock? status = null)
    {
        page.Margin = new Thickness(20, 16, 20, 0);
        Frame(window, new ScrollViewer { Content = page }, buttons, status);
    }

    private static void Frame(Window window, Control body, Control buttons, TextBlock? status)
    {
        var footer = new DockPanel { Margin = new Thickness(18, 12, 18, 16) };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.VerticalAlignment = VerticalAlignment.Bottom;
        footer.Children.Add(buttons);
        if (status is not null)
        {
            status.TextWrapping = TextWrapping.Wrap;
            status.VerticalAlignment = VerticalAlignment.Center;
            status.Margin = new Thickness(0, 0, 12, 0);
            footer.Children.Add(status);
        }
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(body);
        window.Content = root;
    }

    /// <summary>Cancel and the main button of a settings window, in the order of macOS, with Esc and Intro.</summary>
    public static void MarkButtons(Button cancel, Button save)
    {
        cancel.IsCancel = true;
        save.IsDefault = true;
        if (!save.Classes.Contains("accent")) save.Classes.Add("accent");
    }
}
