using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NkHubNative;

/// <summary>
/// 只创建"可见行"容器的换行面板。
///
/// 为什么需要它：
///   WPF 自带的 WrapPanel 不支持虚拟化。ItemsControl 一旦用它，就退化成"所有子元素都真实存在"，
///   箱子聚合页 400 张卡在滚动时整屏重绘——这是列表滚动卡顿的根因。
///
/// 实现思路（和 Web 虚拟列表一致，但 WPF 要自己实现 IScrollInfo）：
///   1) 卡片尺寸固定（ItemWidth/ItemHeight），按容器宽度算每行几张；
///   2) 只对可见行生成容器，滚出屏幕的回收；
///   3) 实现 IScrollInfo，让外层 ScrollViewer 把滚动交给我们（要求 ScrollViewer.CanContentScroll=True）。
///
/// 前提：ItemTemplate 里每张卡的宽高必须和 ItemWidth/ItemHeight 一致（含 Margin），
/// 否则行高算错、卡片会叠在一起。
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    // 198 = 卡片 186 + 右边距 12；162 = 卡片 150 + 下边距 12（见 ChestsView.xaml 的 DataTemplate）
    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(198.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty =
        DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(162.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth { get => (double)GetValue(ItemWidthProperty); set => SetValue(ItemWidthProperty, value); }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }

    private Size _extent;
    private Size _viewport;
    private Point _offset;
    private int _columns = 1;
    private double _cellWidth = 198;   // 视口宽 / 列数，>= ItemWidth

    // ==================== IScrollInfo ====================

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    public void LineUp() => SetVerticalOffset(_offset.Y - ItemHeight * 0.3);
    public void LineDown() => SetVerticalOffset(_offset.Y + ItemHeight * 0.3);
    public void LineLeft() => SetHorizontalOffset(_offset.X - 16);
    public void LineRight() => SetHorizontalOffset(_offset.X + 16);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - ItemHeight * 2);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + ItemHeight * 2);
    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - 48);
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + 48);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void PageLeft() => SetHorizontalOffset(_offset.X - _viewport.Width);
    public void PageRight() => SetHorizontalOffset(_offset.X + _viewport.Width);

    public Rect MakeVisible(System.Windows.Media.Visual visual, Rect rectangle) => rectangle;

    public void SetHorizontalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, _extent.Width - _viewport.Width));
        if (Math.Abs(offset - _offset.X) < 0.01) return;
        _offset.X = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Max(0, Math.Min(offset, _extent.Height - _viewport.Height));
        if (Math.Abs(offset - _offset.Y) < 0.01) return;
        _offset.Y = offset;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    // ==================== 布局 ====================

    protected override Size MeasureOverride(Size availableSize)
    {
        var itemsControl = ItemsControl.GetItemsOwner(this);
        if (itemsControl == null) return new Size(0, 0);

        int itemCount = itemsControl.Items.Count;
        double viewportWidth = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        double viewportHeight = double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height;

        _columns = Math.Max(1, (int)Math.Floor(viewportWidth / Math.Max(1, ItemWidth)));
        // 列数取整后剩下的余量平分到每列，卡片在单元里居中——
        // 否则余数全堆在最右边，窗口一窄右边就空一条。
        _cellWidth = Math.Max(ItemWidth, viewportWidth / _columns);
        int rows = (int)Math.Ceiling(itemCount / (double)_columns);
        _viewport = new Size(viewportWidth, viewportHeight);
        _extent = new Size(_columns * ItemWidth, rows * ItemHeight);

        // 视口比内容大时把偏移夹回去（否则缩小窗口后滚动位置会悬空）
        double maxY = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > maxY) _offset.Y = maxY;
        if (_offset.Y < 0) _offset.Y = 0;

        if (itemCount == 0)
        {
            CleanupItems(0, -1);
            return _viewport;
        }

        // 多算上下各一行，滚动时不会露出空白
        int firstRow = Math.Max(0, (int)(_offset.Y / ItemHeight) - 1);
        int lastRow = Math.Min(rows - 1, (int)((_offset.Y + _viewport.Height) / ItemHeight) + 1);
        int firstIndex = firstRow * _columns;
        int lastIndex = Math.Min(itemCount - 1, (lastRow + 1) * _columns - 1);

        CleanupItems(firstIndex, lastIndex);

        var generator = ItemContainerGenerator;
        var startPos = generator.GeneratorPositionFromIndex(firstIndex);
        int childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;

        using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
        {
            for (int i = firstIndex; i <= lastIndex; i++, childIndex++)
            {
                if (generator.GenerateNext(out bool isNewlyRealized) is not UIElement child) continue;
                if (isNewlyRealized)
                {
                    if (childIndex >= InternalChildren.Count) AddInternalChild(child);
                    else InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }
                child.Measure(new Size(ItemWidth, ItemHeight));
            }
        }

        ScrollOwner?.InvalidateScrollInfo();
        return _viewport;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;

        // 列宽按视口均分：floor(视口宽/ItemWidth) 算出来的列数一定用不满整行，
        // 余数以前全丢在右边（窗口一窄右边就空一条）。余量平分到每列两侧，卡片居中。
        double padX = (_cellWidth - ItemWidth) / 2;

        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            int itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (itemIndex < 0) continue;

            int row = itemIndex / _columns;
            int col = itemIndex % _columns;
            // 减去滚动偏移：panel 自己的坐标从第一行开始，滚动 = 整体上移
            child.Arrange(new Rect(col * _cellWidth + padX, row * ItemHeight - _offset.Y, ItemWidth, ItemHeight));
        }
        return finalSize;
    }

    /// <summary>把不在 [first,last] 范围里的容器回收掉（不回收就会无限增长）。</summary>
    private void CleanupItems(int first, int last)
    {
        var generator = ItemContainerGenerator;
        for (int i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(pos);
            if (itemIndex < first || itemIndex > last)
            {
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }
}
