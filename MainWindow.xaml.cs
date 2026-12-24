using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BrowserDockBox;

public partial class MainWindow : Window
{
    private const int HOTKEY_ID = 9001;

    private enum TimerState
    {
        Idle,       // Green (standby or paused mid-countdown)
        Running,    // Yellow (all bound windows docked & counting down)
        Expired     // Red (00:00 time up!)
    }

    private readonly DockConfig _config;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _countdownTimer;
    private IntPtr _selfHwnd = IntPtr.Zero;
    private HwndSource? _hwndSource;
    private bool _isInitializing = true;

    private TimerState _timerState = TimerState.Idle;
    private TimeSpan _remaining;
    private DateTime _lastTickUtc;

    private class BoundSlot
    {
        public int Index { get; init; }
        public IntPtr TargetHwnd { get; set; } = IntPtr.Zero;
        public string ShortTag { get; set; } = "";
        public NativeMethods.RECT? SavedNormalRect { get; set; }
        public bool WasMaximized { get; set; }
        public bool IsDocked { get; set; }
        public ClickOverlayWindow? ClickOverlay { get; set; }
    }

    private readonly BoundSlot _slot1 = new() { Index = 1 };
    private readonly BoundSlot _slot2 = new() { Index = 2 };

    private bool IsCornerPeekMode => _config.LayoutMode is 0 or 1;

    public MainWindow()
    {
        InitializeComponent();
        _config = DockConfig.Load();

        Left = ClampX(_config.Left);
        Top = ClampY(_config.Top);
        Topmost = _config.Topmost;
        TglTopmost.IsChecked = _config.Topmost;

        SelectPeekSizeCombo(_config.PeekWidth, _config.PeekHeight);
        HighlightModeButtons();

        int mins = Math.Clamp(_config.TimerMinutes, 1, 180);
        _config.TimerMinutes = mins;
        _remaining = TimeSpan.FromMinutes(mins);
        TxtCustomMin.Text = mins.ToString();
        HighlightTimerPresetButtons();
        UpdateTimerUI();

        // Initialize sound controls
        TglSound.IsChecked = _config.SoundEnabled;
        UpdateSoundToggleIcon();
        CmbSoundTrack.ItemsSource = SoundSynthesizer.Tracks;
        SelectSoundTrackCombo(_config.SoundTrackId);
        HighlightVolumeButtons();

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _syncTimer.Tick += SyncTimer_Tick;

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _countdownTimer.Tick += CountdownTimer_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += (_, _) =>
        {
            _syncTimer.Start();
            _countdownTimer.Start();
        };

        _isInitializing = false;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _selfHwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_selfHwnd);
        _hwndSource?.AddHook(WndProc);

        // Global hotkey Alt+Q to dock bound windows back to corner
        NativeMethods.RegisterHotKey(_selfHwnd, HOTKEY_ID, NativeMethods.MOD_ALT, NativeMethods.VK_Q);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            DockAllBound();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static double ClampX(double left)
    {
        double minX = SystemParameters.VirtualScreenLeft;
        double maxX = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 260;
        if (left < minX || left > maxX) return SystemParameters.WorkArea.Right - 560;
        return left;
    }

    private static double ClampY(double top)
    {
        double minY = SystemParameters.VirtualScreenTop;
        double maxY = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;
        if (top < minY || top > maxY) return SystemParameters.WorkArea.Top + 20;
        return top;
    }

    private void SelectPeekSizeCombo(int w, int h)
    {
        string target = $"{w},{h}";
        foreach (ComboBoxItem item in CmbPeekSize.Items)
        {
            if (item.Tag?.ToString() == target)
            {
                CmbPeekSize.SelectedItem = item;
                return;
            }
        }
        CmbPeekSize.SelectedIndex = 1; // 110x55
    }

    private void HighlightModeButtons()
    {
        SetActiveBtn(BtnModePeekH, _config.LayoutMode == 0);
        SetActiveBtn(BtnModePeekV, _config.LayoutMode == 1);
        SetActiveBtn(BtnModeShrinkV, _config.LayoutMode == 3 || _config.LayoutMode == 2);

        BtnShrinkAll.Content = IsCornerPeekMode ? "📥 縮到角落 (Alt+Q)" : "📥 全部縮小 (Alt+Q)";
    }

    private static void SetActiveBtn(Button btn, bool active)
    {
        btn.Background = active
            ? new SolidColorBrush(Color.FromRgb(42, 76, 134))
            : new SolidColorBrush(Color.FromRgb(37, 42, 54));
        btn.BorderBrush = active
            ? new SolidColorBrush(Color.FromRgb(86, 146, 255))
            : new SolidColorBrush(Color.FromRgb(56, 64, 82));
    }

    private void BindSlot(BoundSlot slot, WindowInfo win)
    {
        BoundSlot other = slot.Index == 1 ? _slot2 : _slot1;
        if (other.TargetHwnd == win.Handle)
        {
            MessageBox.Show("這個視窗已經綁定在另一個槽位了，請選擇不同的視窗。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        UnbindSlot(slot, restoreIfDocked: true);

        slot.TargetHwnd = win.Handle;
        slot.ShortTag = win.ProcessName.ToLowerInvariant() switch
        {
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "firefox" => "Firefox",
            "brave" => "Brave",
            _ => win.ProcessName
        };

        CaptureNormalState(slot);
        UpdateSlotUI(slot);
        EvaluateTimerState();
    }

    private static void CaptureNormalState(BoundSlot slot)
    {
        if (slot.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(slot.TargetHwnd)) return;

        slot.WasMaximized = NativeMethods.IsZoomed(slot.TargetHwnd);
        if (!slot.WasMaximized && NativeMethods.GetWindowRect(slot.TargetHwnd, out var rect) && rect.Width > 200 && rect.Height > 150)
        {
            slot.SavedNormalRect = rect;
        }
    }

    private void UnbindSlot(BoundSlot slot, bool restoreIfDocked)
    {
        HideClickOverlay(slot);

        if (restoreIfDocked && slot.IsDocked && slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
        {
            NativeMethods.BringToFront(slot.TargetHwnd, slot.SavedNormalRect, clearTopmost: true, restoreMaximized: slot.WasMaximized);
        }

        slot.IsDocked = false;
        slot.TargetHwnd = IntPtr.Zero;
        slot.ShortTag = "";
        slot.SavedNormalRect = null;
        slot.WasMaximized = false;

        UpdateSlotUI(slot);
        EvaluateTimerState();
    }

    private void UpdateSlotUI(BoundSlot slot)
    {
        TextBlock txt = slot.Index == 1 ? TxtSlot1 : TxtSlot2;
        Button btn = slot.Index == 1 ? BtnToggle1 : BtnToggle2;
        Border box = slot.Index == 1 ? Slot1Box : Slot2Box;

        if (slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
        {
            string fullTitle = NativeMethods.GetTitle(slot.TargetHwnd);
            string displayTitle = fullTitle.Length > 13 ? fullTitle.Substring(0, 13) + "…" : fullTitle;
            string prefix = slot.IsDocked ? "▪ " : "⤢ ";
            txt.Text = $"{prefix}{slot.ShortTag}: {displayTitle}";
            btn.ToolTip = slot.IsDocked
                ? $"[已在角落掛機] {fullTitle}\n點擊還原回原本大小操作"
                : $"[展開操作中] {fullTitle}\n點擊單獨縮到角落掛機";

            box.BorderBrush = slot.IsDocked
                ? new SolidColorBrush(Color.FromRgb(50, 58, 76))
                : (slot.Index == 1 ? new SolidColorBrush(Color.FromRgb(74, 134, 245)) : new SolidColorBrush(Color.FromRgb(63, 185, 132)));
        }
        else
        {
            txt.Text = "未選擇";
            btn.ToolTip = "尚未綁定視窗，請點左邊「選」按鈕挑選";
            box.BorderBrush = new SolidColorBrush(Color.FromRgb(50, 58, 76));
        }
    }

    private (int winX, int winY, NativeMethods.RECT visiblePeekRect) ComputeCornerPeekPlacement(int slotIndex)
    {
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int workRightPx = (int)Math.Round(SystemParameters.WorkArea.Right * scaleX);
        int workBottomPx = (int)Math.Round(SystemParameters.WorkArea.Bottom * scaleY);

        int pw = Math.Max(50, _config.PeekWidth);
        int ph = Math.Max(32, _config.PeekHeight);
        const int gap = 4;

        if (_config.LayoutMode == 0)
        {
            // Horizontal bottom-right corner peek:
            // Slot 1 sits to the left of Slot 2; Slot 2 sits on top Z-order so only pw x ph of each is visible!
            int x = slotIndex == 1 ? (workRightPx - (pw * 2 + gap)) : (workRightPx - pw);
            int y = workBottomPx - ph;
            var rect = new NativeMethods.RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            return (x, y, rect);
        }
        else
        {
            // Vertical bottom-right corner peek:
            // Slot 1 sits above Slot 2; Slot 2 sits on top Z-order so only pw x ph of each is visible!
            int x = workRightPx - pw;
            int y = slotIndex == 1 ? (workBottomPx - (ph * 2 + gap)) : (workBottomPx - ph);
            var rect = new NativeMethods.RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            return (x, y, rect);
        }
    }

    private (int x, int y) ComputeRealShrinkPositionPx(int slotIndex)
    {
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int barLeftPx = (int)Math.Round(Left * scaleX);
        int barTopPx = (int)Math.Round(Top * scaleY);
        int barBottomPx = (int)Math.Round((Top + ActualHeight) * scaleY) + 4;

        int w = _config.ShrinkWidth;
        int h = _config.ShrinkHeight;

        int workLeftPx = (int)Math.Round(SystemParameters.WorkArea.Left * scaleX);
        int workTopPx = (int)Math.Round(SystemParameters.WorkArea.Top * scaleY);
        int workRightPx = (int)Math.Round(SystemParameters.WorkArea.Right * scaleX);
        int workBottomPx = (int)Math.Round(SystemParameters.WorkArea.Bottom * scaleY);

        int baseY = barBottomPx;
        if (baseY + h * 2 + 6 > workBottomPx)
        {
            baseY = Math.Max(workTopPx, barTopPx - (h * 2 + 6) - 4);
        }

        int baseX = Math.Max(workLeftPx, Math.Min(barLeftPx, workRightPx - w));
        if (slotIndex == 1) return (baseX, baseY);

        int slot1ActualH = h;
        if (_slot1.IsDocked && _slot1.TargetHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_slot1.TargetHwnd, out var r1))
        {
            slot1ActualH = Math.Max(h, r1.Height);
        }

        return (baseX, Math.Min(baseY + slot1ActualH + 6, Math.Max(workTopPx, workBottomPx - h)));
    }

    private void DockSlot(BoundSlot slot, bool reorderZOrderAfter = true)
    {
        if (slot.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(slot.TargetHwnd)) return;

        if (!slot.IsDocked)
        {
            CaptureNormalState(slot);
        }

        if (IsCornerPeekMode)
        {
            var (wx, wy, visibleRect) = ComputeCornerPeekPlacement(slot.Index);
            // Keep original full size so neither browser min-width nor game min-size is ever triggered!
            NativeMethods.MoveWindowKeepSize(slot.TargetHwnd, wx, wy, topmost: _config.Topmost);
            slot.IsDocked = true;
            ShowClickOverlay(slot, visibleRect);
        }
        else
        {
            var (x, y) = ComputeRealShrinkPositionPx(slot.Index);
            NativeMethods.ShrinkAndDock(slot.TargetHwnd, x, y, _config.ShrinkWidth, _config.ShrinkHeight, topmost: _config.Topmost);
            slot.IsDocked = true;
            if (NativeMethods.GetWindowRect(slot.TargetHwnd, out var actualRect))
            {
                ShowClickOverlay(slot, actualRect);
            }
        }

        UpdateSlotUI(slot);

        if (reorderZOrderAfter)
        {
            EnforceDockZOrder();
            EvaluateTimerState();
        }
    }

    private void EnforceDockZOrder()
    {
        // Crucial for CornerPeek: Slot 2 MUST sit above Slot 1 in Z-order so Slot 1's off-to-the-right body
        // never covers Slot 2's peek area, and both click overlays sit above both browsers!
        if (_slot1.IsDocked && _slot1.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot1.TargetHwnd))
        {
            NativeMethods.SetWindowPos(
                _slot1.TargetHwnd,
                _config.Topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        if (_slot2.IsDocked && _slot2.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot2.TargetHwnd))
        {
            NativeMethods.SetWindowPos(
                _slot2.TargetHwnd,
                _config.Topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_TOP,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        _slot1.ClickOverlay?.EnsureAboveShrunkWindow();
        _slot2.ClickOverlay?.EnsureAboveShrunkWindow();
    }

    private void RestoreSlot(BoundSlot slot)
    {
        if (slot.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(slot.TargetHwnd)) return;

        HideClickOverlay(slot);
        NativeMethods.BringToFront(slot.TargetHwnd, slot.SavedNormalRect, clearTopmost: true, restoreMaximized: slot.WasMaximized);
        slot.IsDocked = false;

        UpdateSlotUI(slot);
        EvaluateTimerState();
    }

    private void DockAllBound()
    {
        bool any = false;
        if (_slot1.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot1.TargetHwnd))
        {
            DockSlot(_slot1, reorderZOrderAfter: false);
            any = true;
        }
        if (_slot2.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot2.TargetHwnd))
        {
            DockSlot(_slot2, reorderZOrderAfter: false);
            any = true;
        }

        EnforceDockZOrder();
        EvaluateTimerState();

        if (!any)
        {
            MessageBox.Show("請先點「選 #1」和「選 #2」挑選你要縮小掛機的特定視窗。", "尚未選擇視窗", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void RepositionDockedSlots()
    {
        if (_slot1.IsDocked) DockSlot(_slot1, reorderZOrderAfter: false);
        if (_slot2.IsDocked) DockSlot(_slot2, reorderZOrderAfter: false);
        EnforceDockZOrder();
    }

    private void ShowClickOverlay(BoundSlot slot, NativeMethods.RECT targetRect)
    {
        if (slot.ClickOverlay == null)
        {
            var overlay = new ClickOverlayWindow($"#{slot.Index} {slot.ShortTag}", isSlot1: slot.Index == 1);
            overlay.Clicked += () => RestoreSlot(slot);
            overlay.SetAlertRed(_timerState == TimerState.Expired);
            overlay.PositionOverPhysicalRect(targetRect, this);
            overlay.Show();
            slot.ClickOverlay = overlay;
        }
        else
        {
            slot.ClickOverlay.SetAlertRed(_timerState == TimerState.Expired);
            slot.ClickOverlay.PositionOverPhysicalRect(targetRect, this);
            slot.ClickOverlay.EnsureAboveShrunkWindow();
        }
    }

    private static void HideClickOverlay(BoundSlot slot)
    {
        if (slot.ClickOverlay != null)
        {
            try { slot.ClickOverlay.Close(); } catch { }
            slot.ClickOverlay = null;
        }
    }

    private void PickWindowForSlot(BoundSlot slot)
    {
        var dlg = new WindowPickerDialog($"#{slot.Index}", _selfHwnd) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.SelectedWindow != null)
        {
            BindSlot(slot, dlg.SelectedWindow);
        }
    }

    private void SyncTimer_Tick(object? sender, EventArgs e)
    {
        CheckSlotAlive(_slot1);
        CheckSlotAlive(_slot2);
    }

    private void CheckSlotAlive(BoundSlot slot)
    {
        if (slot.TargetHwnd == IntPtr.Zero) return;
        if (!NativeMethods.IsWindow(slot.TargetHwnd))
        {
            UnbindSlot(slot, restoreIfDocked: false);
            return;
        }

        if (slot.IsDocked && !IsCornerPeekMode && slot.ClickOverlay != null &&
            NativeMethods.GetWindowRect(slot.TargetHwnd, out var cur))
        {
            slot.ClickOverlay.PositionOverPhysicalRect(cur, this);
        }

        UpdateSlotUI(slot);
    }

    // --- Event Handlers ---

    private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            if (!IsCornerPeekMode)
            {
                RepositionDockedSlots();
            }
        }
    }

    private void BtnPick1_Click(object sender, RoutedEventArgs e) => PickWindowForSlot(_slot1);
    private void BtnPick2_Click(object sender, RoutedEventArgs e) => PickWindowForSlot(_slot2);
    private void BtnClear1_Click(object sender, RoutedEventArgs e) => UnbindSlot(_slot1, restoreIfDocked: true);
    private void BtnClear2_Click(object sender, RoutedEventArgs e) => UnbindSlot(_slot2, restoreIfDocked: true);

    private void BtnToggle1_Click(object sender, RoutedEventArgs e)
    {
        if (_slot1.TargetHwnd == IntPtr.Zero) { PickWindowForSlot(_slot1); return; }
        if (_slot1.IsDocked) RestoreSlot(_slot1); else DockSlot(_slot1);
    }

    private void BtnToggle2_Click(object sender, RoutedEventArgs e)
    {
        if (_slot2.TargetHwnd == IntPtr.Zero) { PickWindowForSlot(_slot2); return; }
        if (_slot2.IsDocked) RestoreSlot(_slot2); else DockSlot(_slot2);
    }

    private void BtnShrinkAll_Click(object sender, RoutedEventArgs e) => DockAllBound();

    private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
    {
        if (_slot1.IsDocked) RestoreSlot(_slot1);
        if (_slot2.IsDocked) RestoreSlot(_slot2);
    }

    private void TglSettings_Changed(object sender, RoutedEventArgs e)
    {
        PanelSettings.Visibility = TglSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (!IsCornerPeekMode)
        {
            Dispatcher.BeginInvoke(new Action(RepositionDockedSlots), DispatcherPriority.Loaded);
        }
    }

    private void SwitchMode(int newMode)
    {
        bool wasCorner = IsCornerPeekMode;
        bool willBeCorner = newMode is 0 or 1;
        bool slot1WasDocked = _slot1.IsDocked;
        bool slot2WasDocked = _slot2.IsDocked;

        // If switching between CornerPeek and RealShrink, restore first so SavedNormalRect stays clean
        if (wasCorner != willBeCorner)
        {
            if (slot1WasDocked) RestoreSlot(_slot1);
            if (slot2WasDocked) RestoreSlot(_slot2);
        }

        _config.LayoutMode = newMode;
        HighlightModeButtons();

        if (slot1WasDocked) DockSlot(_slot1, reorderZOrderAfter: false);
        if (slot2WasDocked) DockSlot(_slot2, reorderZOrderAfter: false);
        EnforceDockZOrder();
        EvaluateTimerState();
    }

    // --- Countdown Timer Logic (Rule 1B: pause mid-way, auto-reset after red expiry) ---

    private bool HasAnyBoundWindow()
    {
        bool b1 = _slot1.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot1.TargetHwnd);
        bool b2 = _slot2.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot2.TargetHwnd);
        return b1 || b2;
    }

    private bool AreAllBoundWindowsDocked()
    {
        bool b1 = _slot1.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot1.TargetHwnd);
        bool b2 = _slot2.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(_slot2.TargetHwnd);
        if (!b1 && !b2) return false;
        if (b1 && !_slot1.IsDocked) return false;
        if (b2 && !_slot2.IsDocked) return false;
        return true;
    }

    private void EvaluateTimerState()
    {
        if (!HasAnyBoundWindow())
        {
            _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
            _timerState = TimerState.Idle;
            SyncOverlayAlertColor();
            UpdateTimerUI();
            return;
        }

        bool allDocked = AreAllBoundWindowsDocked();

        if (allDocked)
        {
            if (_timerState == TimerState.Idle)
            {
                if (_remaining <= TimeSpan.Zero)
                {
                    _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
                }
                _lastTickUtc = DateTime.UtcNow;
                _timerState = TimerState.Running;
            }
        }
        else
        {
            if (_timerState == TimerState.Expired)
            {
                // Opened a window after time-up (red) -> auto reset to full duration & green standby, stop alert sound
                SoundSynthesizer.Stop();
                _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
                _timerState = TimerState.Idle;
            }
            else if (_timerState == TimerState.Running)
            {
                // Rule 1B: opened a window mid-countdown -> pause and keep remaining time (green)
                var elapsed = DateTime.UtcNow - _lastTickUtc;
                if (elapsed > TimeSpan.Zero)
                {
                    _remaining -= elapsed;
                    if (_remaining < TimeSpan.Zero) _remaining = TimeSpan.Zero;
                }
                _timerState = TimerState.Idle;
            }
        }

        SyncOverlayAlertColor();
        UpdateTimerUI();
    }

    private void CountdownTimer_Tick(object? sender, EventArgs e)
    {
        if (_timerState != TimerState.Running) return;

        var now = DateTime.UtcNow;
        var elapsed = now - _lastTickUtc;
        _lastTickUtc = now;

        if (elapsed > TimeSpan.Zero)
        {
            _remaining -= elapsed;
        }

        if (_remaining <= TimeSpan.Zero)
        {
            _remaining = TimeSpan.Zero;
            _timerState = TimerState.Expired;
            SyncOverlayAlertColor();
            if (_config.SoundEnabled)
            {
                SoundSynthesizer.Play(_config.SoundTrackId, _config.SoundVolume);
            }
        }

        UpdateTimerUI();
    }

    private void SyncOverlayAlertColor()
    {
        bool isRed = _timerState == TimerState.Expired;
        _slot1.ClickOverlay?.SetAlertRed(isRed);
        _slot2.ClickOverlay?.SetAlertRed(isRed);
    }

    private void UpdateTimerUI()
    {
        int totalSec = (int)Math.Ceiling(_remaining.TotalSeconds);
        if (totalSec < 0) totalSec = 0;
        int min = totalSec / 60;
        int sec = totalSec % 60;
        TxtTimer.Text = $"⏱ {min:00}:{sec:00}";

        switch (_timerState)
        {
            case TimerState.Idle:
                // Green (standby / paused)
                TimerPill.Background = new SolidColorBrush(Color.FromRgb(26, 59, 46));
                TimerPill.BorderBrush = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                TxtTimer.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                break;

            case TimerState.Running:
                // Yellow (counting down while all bound windows are docked)
                TimerPill.Background = new SolidColorBrush(Color.FromRgb(62, 48, 18));
                TimerPill.BorderBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                TxtTimer.Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71));
                break;

            case TimerState.Expired:
                // Red (time is up!)
                TimerPill.Background = new SolidColorBrush(Color.FromRgb(127, 29, 29));
                TimerPill.BorderBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
                TxtTimer.Foreground = new SolidColorBrush(Color.FromRgb(255, 228, 230));
                break;
        }
    }

    private void ResetTimerManual()
    {
        SoundSynthesizer.Stop();
        _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
        if (AreAllBoundWindowsDocked())
        {
            _lastTickUtc = DateTime.UtcNow;
            _timerState = TimerState.Running;
        }
        else
        {
            _timerState = TimerState.Idle;
        }
        SyncOverlayAlertColor();
        UpdateTimerUI();
    }

    private void SetTimerMinutes(int minutes)
    {
        int clamped = Math.Clamp(minutes, 1, 180);
        _config.TimerMinutes = clamped;
        TxtCustomMin.Text = clamped.ToString();
        HighlightTimerPresetButtons();
        ResetTimerManual();
        _config.Save();
    }

    private void HighlightTimerPresetButtons()
    {
        SetActiveBtn(BtnTimer3, _config.TimerMinutes == 3);
        SetActiveBtn(BtnTimer5, _config.TimerMinutes == 5);
        SetActiveBtn(BtnTimer10, _config.TimerMinutes == 10);
    }

    private void BtnResetTimer_Click(object sender, RoutedEventArgs e) => ResetTimerManual();

    private void BtnTimerPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int mins))
        {
            SetTimerMinutes(mins);
        }
    }

    private void BtnApplyCustomMin_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TxtCustomMin.Text.Trim(), out int mins) && mins >= 1 && mins <= 180)
        {
            SetTimerMinutes(mins);
        }
        else
        {
            TxtCustomMin.Text = _config.TimerMinutes.ToString();
        }
    }

    private void TxtCustomMin_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnApplyCustomMin_Click(sender, e);
        }
    }

    // --- Sound Alert Controls ---

    private void SelectSoundTrackCombo(string trackId)
    {
        for (int i = 0; i < SoundSynthesizer.Tracks.Length; i++)
        {
            if (SoundSynthesizer.Tracks[i].Id == trackId)
            {
                CmbSoundTrack.SelectedIndex = i;
                return;
            }
        }
        CmbSoundTrack.SelectedIndex = 0;
    }

    private void UpdateSoundToggleIcon()
    {
        TglSound.Content = _config.SoundEnabled ? "🔔" : "🔕";
    }

    private void HighlightVolumeButtons()
    {
        SetActiveBtn(BtnVolLow, _config.SoundVolume <= 0.45);
        SetActiveBtn(BtnVolMid, _config.SoundVolume > 0.45 && _config.SoundVolume <= 0.80);
        SetActiveBtn(BtnVolHigh, _config.SoundVolume > 0.80);
    }

    private void TglSound_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _config.SoundEnabled = TglSound.IsChecked == true;
        UpdateSoundToggleIcon();
        if (!_config.SoundEnabled)
        {
            SoundSynthesizer.Stop();
        }
        _config.Save();
    }

    private void CmbSoundTrack_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbSoundTrack.SelectedItem is SoundTrackInfo info)
        {
            _config.SoundTrackId = info.Id;
            _config.Save();
        }
    }

    private void BtnPreviewSound_Click(object sender, RoutedEventArgs e)
    {
        SoundSynthesizer.Play(_config.SoundTrackId, _config.SoundVolume);
    }

    private void BtnStopSound_Click(object sender, RoutedEventArgs e)
    {
        SoundSynthesizer.Stop();
    }

    private void BtnVolume_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && double.TryParse(btn.Tag?.ToString(), out double vol))
        {
            _config.SoundVolume = vol;
            HighlightVolumeButtons();
            _config.Save();
            SoundSynthesizer.Play(_config.SoundTrackId, _config.SoundVolume);
        }
    }

    private void BtnModePeekH_Click(object sender, RoutedEventArgs e) => SwitchMode(0);
    private void BtnModePeekV_Click(object sender, RoutedEventArgs e) => SwitchMode(1);
    private void BtnModeShrinkV_Click(object sender, RoutedEventArgs e) => SwitchMode(3);

    private void CmbPeekSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbPeekSize.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            var parts = tag.Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            {
                _config.PeekWidth = w;
                _config.PeekHeight = h;
                RepositionDockedSlots();
            }
        }
    }

    private void TglTopmost_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        Topmost = TglTopmost.IsChecked == true;
        _config.Topmost = Topmost;
        RepositionDockedSlots();
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        if (_isInitializing || WindowState != WindowState.Normal) return;
        _config.Left = Left;
        _config.Top = Top;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SoundSynthesizer.Stop();
        _syncTimer.Stop();
        _countdownTimer.Stop();
        if (_selfHwnd != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_selfHwnd, HOTKEY_ID);
        }

        UnbindSlot(_slot1, restoreIfDocked: true);
        UnbindSlot(_slot2, restoreIfDocked: true);

        _config.Left = Left;
        _config.Top = Top;
        _config.Save();
    }
}
