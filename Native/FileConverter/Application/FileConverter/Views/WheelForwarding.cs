// <copyright file="WheelForwarding.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Views
{
    using System.Windows;
    using System.Windows.Input;

    /// <summary>
    /// Lets the mouse wheel scroll the parent page when it is over a control that has its own (unused) scroll viewer,
    /// such as a TreeView or FlowDocumentScrollViewer laid out at full height inside a page ScrollViewer.
    /// </summary>
    public static class WheelForwarding
    {
        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(WheelForwarding), new PropertyMetadata(false, OnEnabledChanged));

        public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

        public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is UIElement element)
            {
                element.PreviewMouseWheel -= OnPreviewMouseWheel;
                if ((bool)e.NewValue)
                {
                    element.PreviewMouseWheel += OnPreviewMouseWheel;
                }
            }
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs args)
        {
            if (args.Handled || sender is not UIElement element)
            {
                return;
            }

            args.Handled = true;
            var forwarded = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender,
            };

            (System.Windows.Media.VisualTreeHelper.GetParent(element) as UIElement)?.RaiseEvent(forwarded);
        }
    }
}
