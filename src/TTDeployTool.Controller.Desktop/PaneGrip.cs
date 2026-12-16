using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace TTDeployTool.Controller.Desktop;

/// <summary>
/// 左のメニューの右の端のつまみ（No.94。Blazor 版の Nav.Grip と同じ）。ドラッグで幅を変え、フォーカスして ←/→ で 10 ずつ、ダブルクリックで既定の幅に戻す。
/// 幅の決まり（180〜420・既定 240・保存）は Core の <see cref="Core.ViewModels.NavigationPaneViewModel"/> が持ち、ここは入力を渡すだけにする。
/// </summary>
public sealed partial class PaneGrip : ContentControl
{
    private bool _dragging;

    public PaneGrip()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        AutomationProperties.SetName(this, "メニューの幅（←・→ で変える、ダブルクリックで元の幅）");
        PointerPressed += (_, e) =>
        {
            _dragging = CapturePointer(e.Pointer);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (_dragging && Parent is UIElement parent)
                WidthRequested.Invoke(e.GetCurrentPoint(parent).Position.X);
        };
        PointerReleased += (_, e) => Release(e);
        PointerCaptureLost += (_, _) => _dragging = false;
        DoubleTapped += (_, _) => ResetRequested.Invoke();
        KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Left or VirtualKey.Right)
            {
                NudgeRequested.Invoke(e.Key == VirtualKey.Right ? 1 : -1);
                e.Handled = true;
            }
        };
    }

    /// <summary>ドラッグで、メニューの幅（親の左からの位置）を変えてほしいとき。</summary>
    public event Action<double> WidthRequested = _ => { };

    /// <summary>←/→ で、10 ずつ変えてほしいとき（-1・+1）。</summary>
    public event Action<int> NudgeRequested = _ => { };

    /// <summary>ダブルクリックで、既定の幅に戻してほしいとき。</summary>
    public event Action ResetRequested = () => { };

    private void Release(PointerRoutedEventArgs e)
    {
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
    }
}
