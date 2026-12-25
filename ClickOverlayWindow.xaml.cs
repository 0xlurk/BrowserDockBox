using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace BrowserDockBox;

public partial class ClickOverlayWindow : Window
{
    public event Action? Clicked;
    private readonly Color _accentColor;
    private string _normalLabel;
    private bool _isAlertRed = false;
    private bool _isHovered = false;

    public ClickOverlayWindow(string label, Color accentColor)
    {
        InitializeComponent();
        _normalLabel = label;
        _accentColor = accentColor;
        TxtHint.Text = _normalLabel;
        ApplyCurrentStyle();
    }

    public void UpdateLabel(string label)
    {
        _normalLabel = label;
        TxtHint.Text = _isAlertRed ? $"⏰ {_normalLabel}" : _normalLabel;
    }

    public void SetAlertRed(bool isRed)
    {
        if (_isAlertRed == isRed) return;
        _isAlertRed = isRed;
        TxtHint.Text = isRed ? $"⏰ {_normalLabel}" : _normalLabel;
        ApplyCurrentStyle();
    }

    private void ApplyCurrentStyle()
    {
        Color baseColor = _isAlertRed ? Color.FromRgb(239, 68, 68) : _accentColor;

        if (_isHovered)
        {
            FrameBorder.Background = new SolidColorBrush(Color.FromArgb(120, baseColor.R, baseColor.G, baseColor.B));
            FrameBorder.BorderBrush = new SolidColorBrush(Colors.White);
            HintBadge.Background = new SolidColorBrush(Color.FromArgb(245, _isAlertRed ? (byte)120 : (byte)18, _isAlertRed ? (byte)20 : (byte)22, _isAlertRed ? (byte)24 : (byte)32));
            HintBadge.BorderBrush = new SolidColorBrush(Colors.White);
            TxtHint.Foreground = new SolidColorBrush(Colors.White);
        }
        else if (_isAlertRed)
        {
            FrameBorder.Background = new SolidColorBrush(Color.FromArgb(105, 220, 38, 38));
            FrameBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            HintBadge.Background = new SolidColorBrush(Color.FromArgb(230, 127, 29, 29));
            HintBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 165, 165));
            TxtHint.Foreground = new SolidColorBrush(Color.FromRgb(255, 241, 242));
        }
        else
        {
            FrameBorder.Background = new SolidColorBrush(Color.FromArgb(40, 16, 20, 30));
            FrameBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(160, baseColor.R, baseColor.G, baseColor.B));
            HintBadge.Background = new SolidColorBrush(Color.FromArgb(195, 18, 22, 32));
            HintBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(140, baseColor.R, baseColor.G, baseColor.B));
            TxtHint.Foreground = new SolidColorBrush(Color.FromRgb(240, 244, 255));
        }
    }

    internal void PositionOverPhysicalRect(NativeMethods.RECT rect, Visual referenceVisual)
    {
        var source = PresentationSource.FromVisual(referenceVisual);
        double scaleX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        Left = rect.Left * scaleX;
        Top = rect.Top * scaleY;
        Width = Math.Max(36, rect.Width * scaleX);
        Height = Math.Max(28, rect.Height * scaleY);
    }

    public void EnsureAboveShrunkWindow(bool topmost = true)
    {
        Topmost = topmost;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        ApplyCurrentStyle();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        ApplyCurrentStyle();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke();
    }
}
