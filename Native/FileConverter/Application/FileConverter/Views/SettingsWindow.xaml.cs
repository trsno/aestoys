// <copyright file="SettingsWindow.xaml.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Views
{
    using System.ComponentModel;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;

    using FileConverter.Diagnostics;
    using FileConverter.ViewModels;

    /// <summary>
    /// Interaction logic for Settings.
    /// </summary>
    public partial class SettingsWindow : Wpf.Ui.Controls.FluentWindow
    {
        private TextBox selectedPresetNameTextBox;
        private TextBox selectedFolderNameTextBox;
        private string focusMessage;
        private bool dragInProgress = false;

        private enum DragDropTargetPosition
        {
            Before,
            In,
            After,
        }

        public static readonly DependencyProperty IsPaneOpenProperty =
            DependencyProperty.Register(nameof(IsPaneOpen), typeof(bool), typeof(SettingsWindow), new PropertyMetadata(true));

        private const double PaneOpenWidth = 260;
        private const double PaneCompactWidth = 56;
        private const string PaneOpenRegistryValue = "SettingsPaneOpen";

        /// <summary>
        /// False: the navigation pane shows only icons, like aestoys and HotkeyP.
        /// </summary>
        public bool IsPaneOpen
        {
            get => (bool)this.GetValue(IsPaneOpenProperty);
            set => this.SetValue(IsPaneOpenProperty, value);
        }

        public SettingsWindow()
        {
            this.InitializeComponent();

            this.Navigation.Loaded += (sender, args) => this.SetPane(ReadPaneOpen(), animate: false);

            SettingsViewModel settingsViewModel = this.DataContext as SettingsViewModel;
            settingsViewModel.OnPresetCreated += this.SettingsWindow_OnPresetCreated;
            settingsViewModel.OnFolderCreated += this.SettingsWindow_OnFolderCreated;

            settingsViewModel.PropertyChanged += this.SettingsWindow_PropertyChanged;

            this.PresetTreeView.MouseDown += this.TreeView_MouseDown;
            this.PresetTreeView.MouseUp += this.TreeView_MouseUp;
        }

        private static bool ReadPaneOpen()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\FileConverter"))
                {
                    return !(key?.GetValue(PaneOpenRegistryValue) is string value) || !bool.TryParse(value, out bool open) || open;
                }
            }
            catch (System.Exception)
            {
                return true;
            }
        }

        private void PaneToggle_Click(object sender, RoutedEventArgs args)
        {
            this.SetPane(!this.IsPaneOpen, animate: true);
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\FileConverter"))
                {
                    key?.SetValue(PaneOpenRegistryValue, this.IsPaneOpen.ToString());
                }
            }
            catch (System.Exception exception)
            {
                Debug.Log($"Can't save the navigation pane state: {exception.Message}");
            }
        }

        private void SetPane(bool open, bool animate)
        {
            this.IsPaneOpen = open;
            if (!(this.Navigation.Template?.FindName("Pane", this.Navigation) is FrameworkElement pane))
            {
                return;
            }

            string toggleText = open ? Properties.Resources.CollapseMenu : Properties.Resources.ExpandMenu;
            this.PaneToggle.ToolTip = toggleText;
            System.Windows.Automation.AutomationProperties.SetName(this.PaneToggle, toggleText);

            // Collapsed, the names move to tooltips.
            foreach (object item in this.Navigation.Items)
            {
                if (item is TabItem tab)
                {
                    tab.ToolTip = open ? null : System.Windows.Automation.AutomationProperties.GetName(tab);
                }
            }

            double width = open ? PaneOpenWidth : PaneCompactWidth;
            if (!animate || !SystemParameters.ClientAreaAnimation)
            {
                pane.BeginAnimation(WidthProperty, null);
                pane.Width = width;
                return;
            }

            pane.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(width, System.TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            });
        }

        private void SettingsWindow_OnPresetCreated()
        {
            this.focusMessage = "PresetName";
            this.selectedPresetNameTextBox?.Focus();
            this.selectedPresetNameTextBox?.SelectAll();
        }

        private void SettingsWindow_OnFolderCreated()
        {
            this.focusMessage = "FolderName";
            this.selectedFolderNameTextBox?.Focus();
            this.selectedFolderNameTextBox?.SelectAll();
        }

        private void SettingsWindow_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "SelectedItem")
            {
                TreeViewItem selectedItem = this.GetTreeViewItem(this.PresetTreeView, this.PresetTreeView.SelectedItem);
                selectedItem?.BringIntoView();
            }
        }

        private void TreeView_MouseDown(object sender, MouseButtonEventArgs args)
        {
            FrameworkElement element = args.OriginalSource as FrameworkElement;
            TreeViewItem treeViewItem = this.GetNearestContainer(element);
            if (treeViewItem != null)
            {
                treeViewItem.IsSelected = true;
                this.dragInProgress = args.ChangedButton == MouseButton.Left;
            }
            else
            {
                this.dragInProgress = false;
            }
        }

        private void TreeView_MouseUp(object sender, MouseButtonEventArgs args)
        {
            this.dragInProgress = false;
        }

        private void TreeView_MouseMove(object sender, MouseEventArgs args)
        {
            if (this.dragInProgress &&
                args.LeftButton == MouseButtonState.Pressed && 
                this.PresetTreeView.SelectedItem is AbstractTreeNode nodeToDrag)
            {
                var dataObj = new DataObject();
                dataObj.SetData("DragSource", nodeToDrag);

                DragDropEffects dropEffect = DragDrop.DoDragDrop(this.PresetTreeView, dataObj, DragDropEffects.Move);
                if (dropEffect == DragDropEffects.Move)
                {
                    TreeViewItem draggedItemParent = this.GetTreeViewItem(this.PresetTreeView, nodeToDrag.Parent);
                    if (draggedItemParent != null)
                    {
                        draggedItemParent.IsExpanded = true;
                    }

                    TreeViewItem draggedItem = this.GetTreeViewItem(this.PresetTreeView, nodeToDrag);
                    Debug.Assert(draggedItem != null, "draggedItem != null");
                    draggedItem.IsSelected = true;
                }

                if (dataObj.GetData("HighlightedItem") is TreeViewItem highlightedItem)
                {
                    DropIndicatorAdorner.Clear(highlightedItem);
                }
            }
        }

        private void TreeView_DragOver(object sender, DragEventArgs args)
        {
            args.Effects = DragDropEffects.None;
            args.Handled = true;

            if (args.Data.GetData("HighlightedItem") is TreeViewItem highlightedItem)
            {
                DropIndicatorAdorner.Clear(highlightedItem);
            }

            if (this.TryComputeDropTarget(args, out AbstractTreeNode target, out DragDropTargetPosition position))
            {
                args.Effects = DragDropEffects.Move;
                args.Handled = true;

                FrameworkElement element = args.OriginalSource as FrameworkElement;
                TreeViewItem item = this.GetNearestContainer(element);

                args.Data.SetData("HighlightedItem", item);

                switch (position)
                {
                    case DragDropTargetPosition.Before:
                        DropIndicatorAdorner.Show(item, this.PresetTreeView, DropIndicatorAdorner.Mode.Before);
                        break;

                    case DragDropTargetPosition.In:
                        DropIndicatorAdorner.Show(item, this.PresetTreeView, DropIndicatorAdorner.Mode.In);
                        break;

                    case DragDropTargetPosition.After:
                        DropIndicatorAdorner.Show(item, this.PresetTreeView, DropIndicatorAdorner.Mode.After);
                        break;
                }
            }
        }

        private void TreeView_Drop(object sender, DragEventArgs args)
        {
            args.Effects = DragDropEffects.None;
            args.Handled = true;

            if (this.TryComputeDropTarget(args, out AbstractTreeNode target, out DragDropTargetPosition position))
            {
                // Remove the drop indicator while the target item is still in the tree.
                if (args.Data.GetData("HighlightedItem") is TreeViewItem highlightedItem)
                {
                    DropIndicatorAdorner.Clear(highlightedItem);
                }

                AbstractTreeNode nodeToDrag = (AbstractTreeNode)args.Data.GetData("DragSource");
                Debug.Assert(nodeToDrag != null, "nodeToDrag != null");

                this.MoveItem(nodeToDrag, target, position);

                args.Effects = DragDropEffects.Move;
            }
        }

        private bool TryComputeDropTarget(DragEventArgs args, out AbstractTreeNode target, out DragDropTargetPosition position)
        {
            FrameworkElement source = args.OriginalSource as FrameworkElement;
            TreeViewItem item = this.GetNearestContainer(source);
            
            target = item?.DataContext as AbstractTreeNode;

            Debug.Assert(source != null, "source should not be null");
            Point relativePosition = args.GetPosition(source);

            if (target is PresetFolderNode)
            {
                if (item.IsExpanded)
                {
                    if (relativePosition.Y - (source.ActualHeight / 2) < 0)
                    {
                        position = DragDropTargetPosition.Before;
                    }
                    else
                    {
                        position = DragDropTargetPosition.In;
                    }
                }
                else
                {
                    if (relativePosition.Y < source.ActualHeight / 3)
                    {
                        position = DragDropTargetPosition.Before;
                    }
                    else if (relativePosition.Y < 2 * (source.ActualHeight / 3))
                    {
                        position = DragDropTargetPosition.In;
                    }
                    else
                    {
                        position = DragDropTargetPosition.After;
                    }
                }
            }
            else
            {
                if (relativePosition.Y - (source.ActualHeight / 2) < 0)
                {
                    position = DragDropTargetPosition.Before;
                }
                else
                {
                    position = DragDropTargetPosition.After;
                }
            }

            // Null when something else is dragged here, a file from Explorer for example.
            AbstractTreeNode nodeToDrag = args.Data.GetData("DragSource") as AbstractTreeNode;

            return nodeToDrag != null && target != null && this.CheckDropTarget(nodeToDrag, target);
        }

        private bool CheckDropTarget(AbstractTreeNode sourceItem, AbstractTreeNode targetItem)
        {
            // Check whether the target item is meeting your condition
            if (targetItem == null)
            {
                return false;
            }

            AbstractTreeNode folder = targetItem;
            while (folder != null)
            {
                if (folder == sourceItem)
                {
                    return false;
                }

                folder = folder.Parent;
            }

            return true;
        }

        private void MoveItem(AbstractTreeNode sourceItem, AbstractTreeNode targetItem, DragDropTargetPosition targetPosition)
        {
            switch (targetPosition)
            {
                case DragDropTargetPosition.Before:
                    {
                        sourceItem.Parent.Children.Remove(sourceItem);
                        int indexOfNode = targetItem.Parent.Children.IndexOf(targetItem);
                        targetItem.Parent.Children.Insert(indexOfNode, sourceItem);
                        sourceItem.Parent = targetItem.Parent;
                    }

                    break;

                case DragDropTargetPosition.In:
                    {
                        if (targetItem is PresetFolderNode newParent)
                        {
                            sourceItem.Parent.Children.Remove(sourceItem);
                            newParent.Children.Insert(0, sourceItem);
                            sourceItem.Parent = newParent;
                        }
                        else
                        {
                            Debug.LogError("Can move element in target.");
                        }
                    }

                    break;

                case DragDropTargetPosition.After:
                    {
                        sourceItem.Parent.Children.Remove(sourceItem);
                        int indexOfNode = targetItem.Parent.Children.IndexOf(targetItem);
                        targetItem.Parent.Children.Insert(indexOfNode + 1, sourceItem);
                        sourceItem.Parent = targetItem.Parent;
                    }

                    break;
            }
        }

        private TreeViewItem GetNearestContainer(UIElement element)
        {
            // Walk up the element tree to the nearest tree view item.
            TreeViewItem container = element as TreeViewItem;
            while (container == null && element != null)
            {
                element = VisualTreeHelper.GetParent(element) as UIElement;
                container = element as TreeViewItem;
            }

            return container;
        }

        /// <summary>
        /// Recursively search for an item in this subtree.
        /// </summary>
        /// <param name="container">The parent ItemsControl. This can be a TreeView or a TreeViewItem.</param>
        /// <param name="item">The item to search for.</param>
        /// <returns>The TreeViewItem that contains the specified item.</returns>
        /// Source: https://docs.microsoft.com/fr-fr/dotnet/framework/wpf/controls/how-to-find-a-treeviewitem-in-a-treeview
        private TreeViewItem GetTreeViewItem(ItemsControl container, object item)
        {
            if (container != null)
            {
                if (container.DataContext == item)
                {
                    return container as TreeViewItem;
                }

                for (int i = 0, count = container.Items.Count; i < count; i++)
                {
                    TreeViewItem subContainer = (TreeViewItem)container.ItemContainerGenerator.ContainerFromIndex(i);
                    if (subContainer != null)
                    {
                        // Search the next level for the object.
                        TreeViewItem resultContainer = this.GetTreeViewItem(subContainer, item);
                        if (resultContainer != null)
                        {
                            return resultContainer;
                        }
                    }
                }
            }

            return null;
        }

        private void SelectedPresetName_OnLoaded(object sender, RoutedEventArgs e)
        {
            this.selectedPresetNameTextBox = (TextBox)sender;
            if (this.focusMessage == "PresetName")
            {
                this.selectedPresetNameTextBox.Focus();
                this.focusMessage = null;
            }
        }

        private void SelectedFolderName_OnLoaded(object sender, RoutedEventArgs e)
        {
            this.selectedFolderNameTextBox = (TextBox)sender;
            if (this.focusMessage == "FolderName")
            {
                this.selectedFolderNameTextBox.Focus();
                this.focusMessage = null;
            }
        }
    }
}
