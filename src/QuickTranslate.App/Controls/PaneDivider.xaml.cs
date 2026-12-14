using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickTranslate.App.Core.Models;

namespace QuickTranslate.App.Controls;

/// <summary>
/// 可拖拽分栏分隔条（支持上下/左右方向，全局屏幕坐标增量防抖动，双击复位默认比例）。
/// </summary>
public partial class PaneDivider : UserControl
{
    public static readonly DependencyProperty OrientationProperty =
        DependencyProperty.Register(
            nameof(Orientation),
            typeof(Orientation),
            typeof(PaneDivider),
            new PropertyMetadata(Orientation.Horizontal, OnOrientationChanged));

    public static readonly DependencyProperty CurrentFractionProperty =
        DependencyProperty.Register(
            nameof(CurrentFraction),
            typeof(double),
            typeof(PaneDivider),
            new PropertyMetadata(0.5));

    private bool _isHovering;
    private bool _isDragging;
    private double _dragStartFraction;
    private Point _dragStartScreenDip;

    public PaneDivider()
    {
        InitializeComponent();
        ApplyOrientationVisuals();
    }

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double CurrentFraction
    {
        get => (double)GetValue(CurrentFractionProperty);
        set => SetValue(CurrentFractionProperty, value);
    }

    public event Action<double, double>? FractionDragged;
    public event Action? ResetRequested;

    private static void OnOrientationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PaneDivider divider)
        {
            divider.ApplyOrientationVisuals();
        }
    }

    private void ApplyOrientationVisuals()
    {
        var isVerticalBar = Orientation == Orientation.Vertical;

        if (isVerticalBar)
        {
            Width = PaneLayoutMath.DividerSize;
            Height = double.NaN;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Stretch;
            Cursor = Cursors.SizeWE;
            ToolTip = "拖动调整区域宽度，双击恢复默认";

            HairlineRect.Width = 0.5;
            HairlineRect.Height = double.NaN;
            HairlineRect.HorizontalAlignment = HorizontalAlignment.Center;
            HairlineRect.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            Height = PaneLayoutMath.DividerSize;
            Width = double.NaN;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = Cursors.SizeNS;
            ToolTip = "拖动调整区域高度，双击恢复默认";

            HairlineRect.Height = 0.5;
            HairlineRect.Width = double.NaN;
            HairlineRect.HorizontalAlignment = HorizontalAlignment.Stretch;
            HairlineRect.VerticalAlignment = VerticalAlignment.Center;
        }

        UpdateActiveVisuals();
    }

    private void UpdateActiveVisuals()
    {
        var isActive = _isHovering || _isDragging;
        var isVerticalBar = Orientation == Orientation.Vertical;

        HairlineRect.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            isActive ? "HairlineActiveBrush" : "HairlineBrush");

        var grabberKey = _isDragging
            ? "GrabberDragBrush"
            : (_isHovering ? "GrabberHoverBrush" : "GrabberBrush");
        GrabberPill.SetResourceReference(Border.BackgroundProperty, grabberKey);

        var longDim = isActive ? 40.0 : 32.0;
        var shortDim = isActive ? 3.5 : 3.0;
        if (isVerticalBar)
        {
            GrabberPill.Width = shortDim;
            GrabberPill.Height = longDim;
        }
        else
        {
            GrabberPill.Width = longDim;
            GrabberPill.Height = shortDim;
        }
    }

    private Point GetScreenDipPosition(MouseEventArgs e)
    {
        var screenPx = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return new Point(screenPx.X / scaleX, screenPx.Y / scaleY);
    }

    private void OnMouseEnterDivider(object sender, MouseEventArgs e)
    {
        _isHovering = true;
        UpdateActiveVisuals();
    }

    private void OnMouseLeaveDivider(object sender, MouseEventArgs e)
    {
        _isHovering = false;
        UpdateActiveVisuals();
    }

    private void OnMouseLeftButtonDownDivider(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _isDragging = false;
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            UpdateActiveVisuals();
            ResetRequested?.Invoke();
            e.Handled = true;
            return;
        }

        _dragStartFraction = CurrentFraction;
        _dragStartScreenDip = GetScreenDipPosition(e);
        _isDragging = true;
        CaptureMouse();
        UpdateActiveVisuals();
        e.Handled = true;
    }

    private void OnMouseMoveDivider(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;

        var currentDip = GetScreenDipPosition(e);
        var delta = Orientation == Orientation.Vertical
            ? currentDip.X - _dragStartScreenDip.X
            : currentDip.Y - _dragStartScreenDip.Y;

        FractionDragged?.Invoke(_dragStartFraction, delta);
    }

    private void OnMouseLeftButtonUpDivider(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        UpdateActiveVisuals();
        e.Handled = true;
    }

    private void OnLostMouseCaptureDivider(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        UpdateActiveVisuals();
    }
}
