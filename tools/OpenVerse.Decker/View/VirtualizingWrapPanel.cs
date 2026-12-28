using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVerse.Decker.View;

public class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(120d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemRatioProperty = DependencyProperty.Register(
        nameof(ItemRatio), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    // minimum width, the items of a row share what is left over
    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    // width divided by height
    public double ItemRatio
    {
        get => (double)GetValue(ItemRatioProperty);
        set => SetValue(ItemRatioProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    private const double SmallestItem = 80, LargestItem = 400;

    private double RowHeight => _itemSize.Height + Gap;

    private Size _itemSize;
    private int _columns = 1;
    private int _firstRow;
    private double _wheelNotches;

    protected override Size MeasureOverride(Size availableSize)
    {
        // ItemContainerGenerator stays null until InternalChildren is touched at least once
        _ = InternalChildren;

        var itemCount = ItemCount;
        var first = FirstVisibleIndex;
        var least = Math.Clamp(ItemWidth, SmallestItem, LargestItem);
        _columns = Math.Max(1, (int)((availableSize.Width + Gap) / (least + Gap)));
        _firstRow = first / _columns;
        var width = Math.Max(least, Math.Floor((availableSize.Width + Gap) / _columns - Gap));
        _itemSize = new Size(width, Math.Round(width / ItemRatio));
        var rows = (int)Math.Ceiling(itemCount / (double)_columns);

        UpdateScrollInfo(availableSize, new Size(_columns * (_itemSize.Width + Gap) - Gap, rows * RowHeight));
        RealizeRange(FirstVisibleIndex, LastVisibleIndex(itemCount), itemCount);

        return availableSize;
    }

    // The generator has already dropped these. Left in InternalChildren they would shift the indices of all later ones
    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                if (args.ItemUICount > 0)
                {
                    RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                }
                break;
            case NotifyCollectionChangedAction.Reset:
                RemoveInternalChildRange(0, InternalChildren.Count);
                SetVerticalOffset(0);
                break;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var itemCount = ItemCount;
        var first = FirstVisibleIndex;

        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = first + i;
            var row = index / _columns;
            var column = index % _columns;
            InternalChildren[i].Arrange(new Rect(
                column * (_itemSize.Width + Gap) - _offset.X,
                row * RowHeight - _offset.Y,
                _itemSize.Width,
                _itemSize.Height));
        }
        return finalSize;
    }

    private int ItemCount =>
        ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    private int FirstVisibleIndex => _firstRow * _columns;

    private int LastVisibleIndex(int itemCount)
    {
        var lastRow = (int)Math.Floor((_offset.Y + _viewport.Height) / RowHeight);
        return Math.Min(itemCount - 1, ((lastRow + 1) * _columns) - 1);
    }

    private void RealizeRange(int first, int last, int itemCount)
    {
        if (itemCount == 0)
        {
            RemoveInternalChildRange(0, InternalChildren.Count);
            return;
        }

        var generator = ItemContainerGenerator;
        var startPos = generator.GeneratorPositionFromIndex(first);
        var childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;

        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (var i = first; i <= last; i++, childIndex++)
            {
                // isNewlyRealized is false for a recycled container too, although it is no longer in the panel
                var child = (UIElement)generator.GenerateNext(out _);
                if (childIndex >= InternalChildren.Count)
                {
                    AddInternalChild(child);
                    generator.PrepareItemContainer(child);
                }
                else if (!ReferenceEquals(InternalChildren[childIndex], child))
                {
                    InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(_itemSize);
            }
        }

        CleanUpOutside(first, last);
    }

    private void CleanUpOutside(int first, int last)
    {
        var generator = ItemContainerGenerator;
        var recycler = (IRecyclingItemContainerGenerator)generator;
        for (var i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(position);
            if (index < first || index > last)
            {
                recycler.Recycle(position, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    private Size _extent;
    private Size _viewport;
    private Vector _offset;

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    // The pixel offset always comes from the first visible row. On its own it can end up between two rows and clip the top one
    private int MaxFirstRow =>
        Math.Max(0, (int)Math.Ceiling(Math.Max(0, _extent.Height - _viewport.Height) / RowHeight));

    private void ScrollToRow(int row)
    {
        _firstRow = Math.Clamp(row, 0, MaxFirstRow);
        _offset.Y = _firstRow * RowHeight;
    }

    private void UpdateScrollInfo(Size viewport, Size extent)
    {
        var changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;
        ScrollToRow(_firstRow);

        if (changed)
        {
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    public void SetVerticalOffset(double offset)
    {
        var row = Math.Clamp((int)Math.Round(offset / RowHeight), 0, MaxFirstRow);
        if (row == _firstRow)
        {
            return;
        }
        ScrollToRow(row);
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double offset)
    {
    }

    public void LineUp() => ScrollByRows(-1);
    public void LineDown() => ScrollByRows(1);
    public void PageUp() => ScrollByRows(-RowsPerPage);
    public void PageDown() => ScrollByRows(RowsPerPage);

    private int RowsPerPage => Math.Max(1, (int)(_viewport.Height / RowHeight));

    private void ScrollByRows(int rows) => SetVerticalOffset((_firstRow + rows) * RowHeight);
    public void MouseWheelUp() => ScrollByRows(-1);
    public void MouseWheelDown() => ScrollByRows(1);

    // ScrollViewer reads only the sign of Delta, so an event that merges several notches would move a single row
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // A high resolution wheel sends fractions of a notch, so the rest is carried over
        _wheelNotches += e.Delta / (double)Mouse.MouseWheelDeltaForOneLine;
        var notches = (int)_wheelNotches;
        _wheelNotches -= notches;

        if (notches != 0 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Resize(_columns - Math.Sign(notches));
        }
        else if (notches != 0)
        {
            ScrollByRows(-notches);
        }
        e.Handled = true;
    }

    private void Resize(int columns)
    {
        // Counts a scroll bar in even without one, or this list would get one more item per row than the one next to it
        var width = Math.Floor((_viewport.Width - SystemParameters.VerticalScrollBarWidth + Gap) / Math.Max(1, columns)) - Gap;
        if (width is >= SmallestItem and <= LargestItem)
        {
            SetCurrentValue(ItemWidthProperty, width);
        }
    }

    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}
