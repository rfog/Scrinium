using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Anaquel.Mac;

/// <summary>
/// The rows of a level of the tree with thousands of folders: only the ones in view exist. Not Avalonia's own virtualizing panel, which guesses the place of a row from the
/// average height: opening one folder made the list jump, and going to a far one fell a thousand rows short. Here every row is as tall as a closed one, except the ones
/// known to be open. For items that are their own containers, which stay as children once made (hidden while out of view), as Avalonia does.
/// </summary>
internal sealed class TreeLevelPanel : VirtualizingPanel
{
    private const int SpareRows = 6, FirstRows = 60;

    private readonly SortedDictionary<int, double> _open = new();
    private readonly SortedDictionary<int, Control> _shown = new();
    private readonly HashSet<Control> _made = new();
    private Rect? _viewport;
    private double _row = 28, _width;
    private int _wanted = -1;

    public TreeLevelPanel() => EffectiveViewportChanged += (_, e) =>
    {
        _viewport = e.EffectiveViewport;
        var (first, last) = Range();
        if (first <= last && !(_shown.ContainsKey(first) && _shown.ContainsKey(last))) InvalidateMeasure();
    };

    private double TopOf(int index)
    {
        var top = index * _row;
        foreach (var (at, height) in _open)
        {
            if (at >= index) break;
            top += height - _row;
        }
        return top;
    }

    private int IndexAt(double y)
    {
        double extra = 0;
        foreach (var (at, height) in _open)
        {
            var top = at * _row + extra;
            if (y < top) break;
            if (y < top + height) return at;
            extra += height - _row;
        }
        return Math.Clamp((int)Math.Floor((y - extra) / _row), 0, Math.Max(0, Items.Count - 1));
    }

    private (int First, int Last) Range()
    {
        if (Items.Count == 0) return (0, -1);
        if (_viewport is not { } view) return (0, Math.Min(Items.Count, FirstRows) - 1);
        if (view.Height <= 0) return (0, -1);
        return (IndexAt(view.Top), IndexAt(view.Bottom));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (first, last) = Range();
        if (first <= last) (first, last) = (Math.Max(0, first - SpareRows), Math.Min(Items.Count - 1, last + SpareRows));
        // The row with the keyboard stays: hiding it would leave the keyboard nowhere
        foreach (var (index, control) in _shown.Where(row => (row.Key < first || row.Key > last) && row.Key != _wanted && !row.Value.IsKeyboardFocusWithin).ToList())
        {
            control.SetCurrentValue(IsVisibleProperty, false);
            _shown.Remove(index);
        }
        for (var index = first; index <= last; index++) Realize(index);
        if (_wanted >= 0 && _wanted < Items.Count) Realize(_wanted);
        foreach (var (index, control) in _shown)
        {
            control.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            _width = Math.Max(_width, control.DesiredSize.Width);
            if (control is TreeViewItem { IsExpanded: true }) _open[index] = control.DesiredSize.Height;
            else { _open.Remove(index); _row = control.DesiredSize.Height; }
        }
        return new Size(_width, TopOf(Items.Count));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, control) in _shown) control.Arrange(new Rect(0, TopOf(index), finalSize.Width, control.DesiredSize.Height));
        return finalSize;
    }

    private void Realize(int index)
    {
        if (_shown.ContainsKey(index) || Items[index] is not Control control) return;
        _shown[index] = control;
        if (!_made.Add(control)) { control.SetCurrentValue(IsVisibleProperty, true); return; }
        ItemContainerGenerator!.PrepareItemContainer(control, control, index);
        AddInternalChild(control);
        ItemContainerGenerator.ItemContainerPrepared(control, control, index);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        // A level is always replaced whole
        foreach (var control in _made)
        {
            ItemContainerGenerator!.ClearItemContainer(control);
            RemoveInternalChild(control);
            control.SetCurrentValue(IsVisibleProperty, true);
        }
        _made.Clear();
        _shown.Clear();
        _open.Clear();
        _wanted = -1;
        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible) return null;
        _wanted = index;
        InvalidateMeasure();
        UpdateLayout();
        var control = ContainerFromIndex(index);
        control?.BringIntoView();
        UpdateLayout();
        _wanted = -1;
        return control;
    }

    protected override Control? ContainerFromIndex(int index) => _shown.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, control) in _shown) if (ReferenceEquals(control, container)) return index;
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _shown.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var current = from is Control control ? IndexFromContainer(control) : -1;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Next or NavigationDirection.Down => current + 1,
            NavigationDirection.Previous or NavigationDirection.Up => current - 1,
            _ => -1,
        };
        return target >= 0 && target < Items.Count ? ScrollIntoView(target) : null;
    }
}
