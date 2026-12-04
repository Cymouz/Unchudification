using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Unchudification.ViewModels;

namespace Unchudification.Views;

public partial class ProfileEditorView : UserControl
{
    private Point _dragStart;
    private bool _isDragging;

    public ProfileEditorView()
    {
        InitializeComponent();
    }

    private void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel viewModel ||
            !viewModel.IsFrameCaptured)
        {
            return;
        }

        _dragStart = e.GetPosition(SelectionCanvas);
        _isDragging = true;
        DragRectangle.Width = 0;
        DragRectangle.Height = 0;
        Canvas.SetLeft(DragRectangle, _dragStart.X);
        Canvas.SetTop(DragRectangle, _dragStart.Y);
        DragRectangle.Visibility = Visibility.Visible;
        SelectionCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        UpdateDragRectangle(e.GetPosition(SelectionCanvas));
    }

    private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging || DataContext is not ProfileEditorViewModel viewModel)
        {
            return;
        }

        var end = e.GetPosition(SelectionCanvas);
        UpdateDragRectangle(end);
        _isDragging = false;
        SelectionCanvas.ReleaseMouseCapture();
        DragRectangle.Visibility = Visibility.Collapsed;

        var left = Canvas.GetLeft(DragRectangle);
        var top = Canvas.GetTop(DragRectangle);
        var width = DragRectangle.Width;
        var height = DragRectangle.Height;

        if (viewModel.FrameWidth <= 0 || viewModel.FrameHeight <= 0)
        {
            return;
        }

        viewModel.ApplyRegionSelection(
            left / viewModel.FrameWidth,
            top / viewModel.FrameHeight,
            width / viewModel.FrameWidth,
            height / viewModel.FrameHeight);
        e.Handled = true;
    }

    private void UpdateDragRectangle(Point current)
    {
        var startX = Math.Clamp(_dragStart.X, 0, SelectionCanvas.ActualWidth);
        var startY = Math.Clamp(_dragStart.Y, 0, SelectionCanvas.ActualHeight);
        var currentX = Math.Clamp(current.X, 0, SelectionCanvas.ActualWidth);
        var currentY = Math.Clamp(current.Y, 0, SelectionCanvas.ActualHeight);

        Canvas.SetLeft(DragRectangle, Math.Min(startX, currentX));
        Canvas.SetTop(DragRectangle, Math.Min(startY, currentY));
        DragRectangle.Width = Math.Abs(currentX - startX);
        DragRectangle.Height = Math.Abs(currentY - startY);
    }

    private void DeleteRecognitionProfile_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel viewModel)
        {
            return;
        }

        var result = MessageBox.Show(
            "Delete this game's recognition profile? The configured game will remain.",
            "Delete recognition profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result == MessageBoxResult.Yes)
        {
            viewModel.DeleteRecognitionProfileCommand.Execute(null);
        }
    }
}
