// <copyright file="DropIndicatorAdorner.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Views
{
    using System.Collections.Generic;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Documents;
    using System.Windows.Media;

    /// <summary>
    /// Shows where a dragged preset will land in the preset tree: a line above/below the target item, or an outline
    /// around a folder when dropping into it. Drawn as an adorner because themed TreeViewItem templates ignore BorderThickness.
    /// </summary>
    public class DropIndicatorAdorner : Adorner
    {
        private static readonly Dictionary<TreeViewItem, DropIndicatorAdorner> Current = new Dictionary<TreeViewItem, DropIndicatorAdorner>();

        private readonly Mode mode;
        private readonly double width;
        private readonly Pen pen;

        private DropIndicatorAdorner(UIElement header, Mode mode, double width, Brush brush)
            : base(header)
        {
            this.mode = mode;
            this.width = width;
            this.pen = new Pen(brush, 2);
            this.pen.Freeze();
            this.IsHitTestVisible = false;
        }

        public enum Mode
        {
            Before,
            In,
            After,
        }

        public static void Show(TreeViewItem item, FrameworkElement tree, Mode mode)
        {
            Clear(item);

            FrameworkElement header = FindHeader(item) ?? item;
            AdornerLayer layer = AdornerLayer.GetAdornerLayer(header);
            if (layer == null)
            {
                return;
            }

            // Span from the header to the right edge of the tree, so the line reads as a row separator.
            double left = header.TranslatePoint(new Point(0, 0), tree).X;
            double width = System.Math.Max(header.ActualWidth, tree.ActualWidth - left - 12);
            Brush brush = (tree.TryFindResource("AccentFillColorDefaultBrush") as Brush) ?? SystemColors.HighlightBrush;

            var adorner = new DropIndicatorAdorner(header, mode, width, brush);
            layer.Add(adorner);
            Current[item] = adorner;
        }

        public static void Clear(TreeViewItem item)
        {
            if (item != null && Current.TryGetValue(item, out DropIndicatorAdorner adorner))
            {
                AdornerLayer.GetAdornerLayer(adorner.AdornedElement)?.Remove(adorner);
                Current.Remove(item);
            }
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            double height = this.AdornedElement.RenderSize.Height;
            switch (this.mode)
            {
                case Mode.Before:
                    drawingContext.DrawLine(this.pen, new Point(-4, -1), new Point(this.width, -1));
                    break;
                case Mode.After:
                    drawingContext.DrawLine(this.pen, new Point(-4, height + 1), new Point(this.width, height + 1));
                    break;
                default:
                    drawingContext.DrawRoundedRectangle(null, this.pen, new Rect(-6, -3, this.width + 6, height + 6), 4, 4);
                    break;
            }
        }

        /// <summary>
        /// Finds the element that presents the item's own header (not its children).
        /// </summary>
        private static FrameworkElement FindHeader(TreeViewItem item)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(item);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                if (current is ContentPresenter presenter && ReferenceEquals(presenter.Content, item.Header))
                {
                    return presenter;
                }

                if (current is ItemsPresenter)
                {
                    continue; // Children of the item: not its header.
                }

                for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(current, index));
                }
            }

            return null;
        }
    }
}
