using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
    private const int MaxSlots = 6;

    // Distinct accent palette for slots #1 .. #6
    private static readonly Color[] SlotPalette =
    {
        Color.FromRgb(74, 134, 245),  // #1 Blue
        Color.FromRgb(63, 185, 132),  // #2 Green
        Color.FromRgb(167, 139, 250), // #3 Violet
        Color.FromRgb(251, 146, 60),  // #4 Orange
        Color.FromRgb(244, 114, 182), // #5 Pink
        Color.FromRgb(56, 189, 248),  // #6 Sky Cyan
    };

    private enum TimerState
    {
        Idle,       // Green (standby or paused mid-countdown)
        Running,    // Yellow (all bound windows docked & counting down)
        Expired     // Red (00:00 time up!)
    }

    private class BoundSlot
    {
        public IntPtr TargetHwnd { get; set; } = IntPtr.Zero;
        public string ShortTag { get; set; } = "";
        public NativeMethods.RECT? SavedNormalRect { get; set; }
        public bool WasMaximized { get; set; }
        public bool IsDocked { get; set; }
        public ClickOverlayWindow? ClickOverlay { get; set; }

        // Dynamic UI controls for this slot
        public Border Container { get; init; } = null!;
        public Button BtnPick { get; init; } = null!;
        public Button BtnToggle { get; init; } = null!;
        public TextBlock TxtLabel { get; init; } = null!;
        public Button BtnClear { get; init; } = null!;
    }

    private readonly DockConfig _config;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly List<BoundSlot> _slots = new();

    private IntPtr _selfHwnd = IntPtr.Zero;
    private HwndSource? _hwndSource;
    private bool _isInitializing = true;
    private bool _isModalDialogOpen = false;
    private bool _isDragging = false;
    private bool _isRunningPresets = false;

    private TimerState _timerState = TimerState.Idle;
    private TimeSpan _remaining;
    private DateTime _lastTickUtc;

    private bool IsCornerPeekMode => _config.LayoutMode is 0 or 1;

    public MainWindow()
    {
        InitializeComponent();
        _config = DockConfig.Load();

        // Start ultra-compact with 1 slot by default; click "+" anytime to expand up to 6 slots
        AddNewSlotControl();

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

        // Initialize preset controls
        ChkAutoLaunchPresets.IsChecked = _config.AutoLaunchPresetsOnStartup;
        RefreshPresetUI();

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _syncTimer.Tick += SyncTimer_Tick;

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _countdownTimer.Tick += CountdownTimer_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += async (_, _) =>
        {
            _syncTimer.Start();
            _countdownTimer.Start();
            EnsureAlwaysOnTop(includeSelf: true);

            if (_config.AutoLaunchPresetsOnStartup && _config.PresetSlots.Count > 0)
            {
                await RunPresetsAsync();
            }
        };

        _isInitializing = false;
    }

    private Color GetSlotAccent(int zeroBasedIndex) => SlotPalette[zeroBasedIndex % SlotPalette.Length];

    private Color GetSlotTextAccent(int zeroBasedIndex)
    {
        Color c = GetSlotAccent(zeroBasedIndex);
        // Lighten slightly for crisp legibility on dark button background
        byte r = (byte)Math.Min(255, c.R + 55);
        byte g = (byte)Math.Min(255, c.G + 45);
        byte b = (byte)Math.Min(255, c.B + 45);
        return Color.FromRgb(r, g, b);
    }

    private BoundSlot AddNewSlotControl()
    {
        var miniBtnStyle = (Style)FindResource("MiniBtn");
        var groupBorderStyle = (Style)FindResource("SlotGroupBorder");

        var btnPick = new Button
        {
            Style = miniBtnStyle,
            Padding = new Thickness(6, 3, 6, 3),
            Content = "選 #1"
        };

        var txtLabel = new TextBlock
        {
            Text = "未選擇",
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var btnToggle = new Button
        {
            Style = miniBtnStyle,
            MinWidth = 84,
            MaxWidth = 140,
            Padding = new Thickness(7, 3, 7, 3),
            Content = txtLabel
        };

        var btnClear = new Button
        {
            Style = miniBtnStyle,
            Content = "✕",
            Padding = new Thickness(4, 3, 4, 3),
            Foreground = new SolidColorBrush(Color.FromRgb(154, 166, 188))
        };

        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(btnPick);
        stack.Children.Add(btnToggle);
        stack.Children.Add(btnClear);

        var container = new Border
        {
            Style = groupBorderStyle,
            Child = stack
        };

        var slot = new BoundSlot
        {
            Container = container,
            BtnPick = btnPick,
            BtnToggle = btnToggle,
            TxtLabel = txtLabel,
            BtnClear = btnClear
        };

        btnPick.Click += (_, _) => PickWindowForSlot(slot);
        btnToggle.Click += (_, _) => ToggleSlot(slot);
        btnClear.Click += (_, _) => RemoveOrClearSlot(slot);

        _slots.Add(slot);
        SlotsPanel.Children.Add(container);
        RefreshAllSlotIndexesAndUI();
        return slot;
    }

    private void RefreshAllSlotIndexesAndUI()
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            int num = i + 1;
            slot.BtnPick.Content = $"選 #{num}";
            slot.BtnPick.ToolTip = $"挑選特定視窗 #{num}";
            slot.BtnClear.ToolTip = _slots.Count > 1
                ? $"移除槽位 #{num}（若已停靠會自動還原原大小）"
                : $"解除綁定 #{num}（還原原大小）";
            slot.TxtLabel.Foreground = new SolidColorBrush(GetSlotTextAccent(i));

            if (slot.ClickOverlay != null && slot.TargetHwnd != IntPtr.Zero)
            {
                slot.ClickOverlay.UpdateLabel($"#{num} {slot.ShortTag}");
            }

            UpdateSlotUI(slot);
        }

        BtnAddSlot.Visibility = _slots.Count < MaxSlots ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _selfHwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_selfHwnd);
        _hwndSource?.AddHook(WndProc);

        // Global hotkey Alt+Q to dock all bound windows back to corner
        NativeMethods.RegisterHotKey(_selfHwnd, HOTKEY_ID, NativeMethods.MOD_ALT, NativeMethods.VK_Q);
        EnsureAlwaysOnTop(includeSelf: true);
    }

    private bool HasOpenDropdown()
    {
        return CmbPeekSize.IsDropDownOpen || CmbSoundTrack.IsDropDownOpen;
    }

    private void EnsureAlwaysOnTop(bool includeSelf)
    {
        if (!_config.Topmost) return;

        // 1. Keep docked windows & overlays in ascending slot Z-order
        foreach (var slot in _slots)
        {
            if (slot.IsDocked && slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
            {
                NativeMethods.SetTopmost(slot.TargetHwnd, true);
            }
        }

        foreach (var slot in _slots)
        {
            if (slot.IsDocked)
            {
                slot.ClickOverlay?.EnsureAboveShrunkWindow(true);
            }
        }

        // 2. Keep the main control bar on the very top without stealing focus
        if (includeSelf && _selfHwnd != IntPtr.Zero && !_isModalDialogOpen && !_isDragging && !HasOpenDropdown())
        {
            if (!Topmost) Topmost = true;
            NativeMethods.SetTopmost(_selfHwnd, true);
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_config.Topmost || _isModalDialogOpen || _isDragging) return;
        Dispatcher.BeginInvoke(new Action(() => EnsureAlwaysOnTop(includeSelf: true)), DispatcherPriority.Background);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            ToggleDockAllBound();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static double ClampX(double left)
    {
        double minX = SystemParameters.VirtualScreenLeft;
        double maxX = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 220;
        if (left < minX || left > maxX) return SystemParameters.WorkArea.Right - 460;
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

        UpdateToggleAllButtonUI();
    }

    private void UpdateToggleAllButtonUI()
    {
        if (AreAllBoundWindowsDocked())
        {
            BtnShrinkAll.Content = "📤 全部打開 (Alt+Q)";
            BtnShrinkAll.Background = new SolidColorBrush(Color.FromRgb(29, 118, 88));
            BtnShrinkAll.BorderBrush = new SolidColorBrush(Color.FromRgb(52, 211, 153));
        }
        else
        {
            BtnShrinkAll.Content = IsCornerPeekMode ? "📥 縮到角落 (Alt+Q)" : "📥 全部縮小 (Alt+Q)";
            BtnShrinkAll.Background = new SolidColorBrush(Color.FromRgb(45, 108, 223));
            BtnShrinkAll.BorderBrush = new SolidColorBrush(Color.FromRgb(74, 134, 245));
        }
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

    private bool BindSlot(BoundSlot slot, WindowInfo win)
    {
        if (_slots.Any(s => s != slot && s.TargetHwnd == win.Handle))
        {
            ShowModalInfo("這個視窗已經綁定在其他槽位了，請選擇不同的視窗。", "提示");
            return false;
        }

        UnbindSlotData(slot, restoreIfDocked: true);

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
        return true;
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

    private void UnbindSlotData(BoundSlot slot, bool restoreIfDocked)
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
    }

    private void RemoveOrClearSlot(BoundSlot slot)
    {
        UnbindSlotData(slot, restoreIfDocked: true);

        if (_slots.Count > 1)
        {
            _slots.Remove(slot);
            SlotsPanel.Children.Remove(slot.Container);
        }

        RefreshAllSlotIndexesAndUI();
        RepositionDockedSlots();
        EvaluateTimerState();
    }

    private void UpdateSlotUI(BoundSlot slot)
    {
        int idx = _slots.IndexOf(slot);
        if (idx < 0) return;

        if (slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
        {
            string fullTitle = NativeMethods.GetTitle(slot.TargetHwnd);
            string displayTitle = fullTitle.Length > 12 ? fullTitle.Substring(0, 12) + "…" : fullTitle;
            string prefix = slot.IsDocked ? "▪ " : "⤢ ";
            slot.TxtLabel.Text = $"{prefix}{slot.ShortTag}: {displayTitle}";
            slot.BtnToggle.ToolTip = slot.IsDocked
                ? $"[已在角落掛機] {fullTitle}\n點擊還原回原本大小操作"
                : $"[展開操作中] {fullTitle}\n點擊單獨縮到角落掛機";

            slot.Container.BorderBrush = slot.IsDocked
                ? new SolidColorBrush(Color.FromRgb(50, 58, 76))
                : new SolidColorBrush(GetSlotAccent(idx));
        }
        else
        {
            slot.TxtLabel.Text = "未選擇";
            slot.BtnToggle.ToolTip = "尚未綁定視窗，請點左邊「選」按鈕挑選";
            slot.Container.BorderBrush = new SolidColorBrush(Color.FromRgb(50, 58, 76));
        }
    }

    private (int winX, int winY, NativeMethods.RECT visiblePeekRect) ComputeCornerPeekPlacement(int activeOrderIdx, int activeTotalCount)
    {
        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int workRightPx = (int)Math.Round(SystemParameters.WorkArea.Right * scaleX);
        int workBottomPx = (int)Math.Round(SystemParameters.WorkArea.Bottom * scaleY);

        int pw = Math.Max(50, _config.PeekWidth);
        int ph = Math.Max(32, _config.PeekHeight);
        const int gap = 4;

        int stepsFromEnd = (activeTotalCount - 1) - activeOrderIdx;

        if (_config.LayoutMode == 0)
        {
            // Horizontal bottom-right corner peek for N windows:
            // Later slots sit further right and higher in Z-order so every slot exposes exactly pw x ph!
            int x = workRightPx - pw - stepsFromEnd * (pw + gap);
            int y = workBottomPx - ph;
            var rect = new NativeMethods.RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            return (x, y, rect);
        }
        else
        {
            // Vertical bottom-right corner peek for N windows:
            // Later slots sit lower and higher in Z-order so every slot exposes exactly pw x ph!
            int x = workRightPx - pw;
            int y = workBottomPx - ph - stepsFromEnd * (ph + gap);
            var rect = new NativeMethods.RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            return (x, y, rect);
        }
    }

    private void DockSlotsCore(IEnumerable<BoundSlot> targetsToEnsureDocked)
    {
        foreach (var s in targetsToEnsureDocked)
        {
            if (s.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(s.TargetHwnd)) continue;
            if (!s.IsDocked)
            {
                CaptureNormalState(s);
            }
            s.IsDocked = true;
        }

        // Layout all currently bound slots that have valid handles (preserve consistent slot positions!)
        var boundSlots = _slots.Where(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd)).ToList();
        int totalBound = boundSlots.Count;

        if (IsCornerPeekMode)
        {
            for (int bIdx = 0; bIdx < totalBound; bIdx++)
            {
                var slot = boundSlots[bIdx];
                if (!slot.IsDocked) continue;

                var (wx, wy, visibleRect) = ComputeCornerPeekPlacement(bIdx, totalBound);
                NativeMethods.MoveWindowKeepSize(slot.TargetHwnd, wx, wy, topmost: _config.Topmost);
                ShowClickOverlay(slot, visibleRect);
                UpdateSlotUI(slot);
            }
        }
        else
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

            int baseX = Math.Max(workLeftPx, Math.Min(barLeftPx, workRightPx - w));
            int curY = barBottomPx;
            if (curY + h > workBottomPx)
            {
                curY = Math.Max(workTopPx, barTopPx - h - 4);
            }

            foreach (var slot in boundSlots)
            {
                if (!slot.IsDocked) continue;

                int clampedY = Math.Min(curY, Math.Max(workTopPx, workBottomPx - h));
                NativeMethods.ShrinkAndDock(slot.TargetHwnd, baseX, clampedY, w, h, topmost: _config.Topmost);

                int actualH = h;
                if (NativeMethods.GetWindowRect(slot.TargetHwnd, out var actualRect))
                {
                    actualH = Math.Max(h, actualRect.Height);
                    ShowClickOverlay(slot, actualRect);
                }

                curY = clampedY + actualH + 6;
                UpdateSlotUI(slot);
            }
        }

        EnforceDockZOrder();
        EvaluateTimerState();
    }

    private void EnforceDockZOrder()
    {
        // Crucial for CornerPeek with N windows: apply Topmost in ascending slot order (0 .. N-1)
        // so slot k+1 sits cleanly above slot k and never gets covered by slot k's offscreen body!
        foreach (var slot in _slots)
        {
            if (slot.IsDocked && slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
            {
                NativeMethods.SetWindowPos(
                    slot.TargetHwnd,
                    _config.Topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }

        foreach (var slot in _slots)
        {
            if (slot.IsDocked)
            {
                slot.ClickOverlay?.EnsureAboveShrunkWindow(_config.Topmost);
            }
        }

        if (_selfHwnd != IntPtr.Zero && !_isModalDialogOpen && !_isDragging && !HasOpenDropdown())
        {
            NativeMethods.SetTopmost(_selfHwnd, _config.Topmost);
        }
    }

    private void ShowModalInfo(string message, string title)
    {
        _isModalDialogOpen = true;
        try
        {
            MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _isModalDialogOpen = false;
            EnsureAlwaysOnTop(includeSelf: true);
        }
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

    private void ToggleDockAllBound()
    {
        var validSlots = _slots.Where(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd)).ToList();
        if (validSlots.Count == 0)
        {
            ShowModalInfo("請先點「選 #1」挑選要縮小掛機的視窗（多開可點「＋」新增槽位）。", "尚未選擇視窗");
            return;
        }

        if (validSlots.All(s => s.IsDocked))
        {
            foreach (var slot in validSlots)
            {
                RestoreSlot(slot);
            }
            EnsureAlwaysOnTop(includeSelf: true);
        }
        else
        {
            DockSlotsCore(validSlots);
        }
    }

    private void DockAllBound()
    {
        var validSlots = _slots.Where(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd)).ToList();
        if (validSlots.Count == 0)
        {
            ShowModalInfo("請先點「選 #1」挑選要縮小掛機的視窗（多開可點「＋」新增槽位）。", "尚未選擇視窗");
            return;
        }

        DockSlotsCore(validSlots);
    }

    private void RepositionDockedSlots()
    {
        var docked = _slots.Where(s => s.IsDocked && s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd)).ToList();
        if (docked.Count > 0)
        {
            DockSlotsCore(docked);
        }
    }

    private void ShowClickOverlay(BoundSlot slot, NativeMethods.RECT targetRect)
    {
        int idx = _slots.IndexOf(slot);
        int num = idx >= 0 ? idx + 1 : 1;
        string label = $"#{num} {slot.ShortTag}";

        if (slot.ClickOverlay == null)
        {
            var overlay = new ClickOverlayWindow(label, GetSlotAccent(Math.Max(0, idx)))
            {
                Topmost = _config.Topmost
            };
            overlay.Clicked += () => RestoreSlot(slot);
            overlay.SetAlertRed(_timerState == TimerState.Expired);
            overlay.PositionOverPhysicalRect(targetRect, this);
            overlay.Show();
            slot.ClickOverlay = overlay;
        }
        else
        {
            slot.ClickOverlay.UpdateLabel(label);
            slot.ClickOverlay.SetAlertRed(_timerState == TimerState.Expired);
            slot.ClickOverlay.PositionOverPhysicalRect(targetRect, this);
            slot.ClickOverlay.EnsureAboveShrunkWindow(_config.Topmost);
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

    private bool PickWindowForSlot(BoundSlot slot)
    {
        int num = _slots.IndexOf(slot) + 1;
        _isModalDialogOpen = true;
        try
        {
            var dlg = new WindowPickerDialog($"#{num}", _selfHwnd) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.SelectedWindow != null)
            {
                return BindSlot(slot, dlg.SelectedWindow);
            }
            return false;
        }
        finally
        {
            _isModalDialogOpen = false;
            EnsureAlwaysOnTop(includeSelf: true);
        }
    }

    private void ToggleSlot(BoundSlot slot)
    {
        if (slot.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(slot.TargetHwnd))
        {
            PickWindowForSlot(slot);
            return;
        }

        if (slot.IsDocked)
        {
            RestoreSlot(slot);
        }
        else
        {
            DockSlotsCore(new[] { slot });
        }
    }

    private void SyncTimer_Tick(object? sender, EventArgs e)
    {
        bool anyClosed = false;
        foreach (var slot in _slots.ToList())
        {
            if (slot.TargetHwnd == IntPtr.Zero) continue;
            if (!NativeMethods.IsWindow(slot.TargetHwnd))
            {
                UnbindSlotData(slot, restoreIfDocked: false);
                UpdateSlotUI(slot);
                anyClosed = true;
                continue;
            }

            if (slot.IsDocked && !IsCornerPeekMode && slot.ClickOverlay != null &&
                NativeMethods.GetWindowRect(slot.TargetHwnd, out var cur))
            {
                slot.ClickOverlay.PositionOverPhysicalRect(cur, this);
            }

            UpdateSlotUI(slot);
        }

        if (anyClosed)
        {
            RepositionDockedSlots();
            EvaluateTimerState();
        }

        // Periodically reinforce Always-on-Top without interfering with tooltips or dropdowns
        if (_config.Topmost && !_isModalDialogOpen && !_isDragging && !HasOpenDropdown())
        {
            bool lostTopmost = _selfHwnd != IntPtr.Zero && !NativeMethods.IsWindowTopmost(_selfHwnd);
            bool needSelfRaise = lostTopmost || !IsMouseOver;
            EnsureAlwaysOnTop(includeSelf: needSelfRaise);
        }
    }

    // --- Event Handlers ---

    private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            _isDragging = true;
            try
            {
                DragMove();
            }
            finally
            {
                _isDragging = false;
            }

            if (!IsCornerPeekMode)
            {
                RepositionDockedSlots();
            }
            EnsureAlwaysOnTop(includeSelf: true);
        }
    }

    private void BtnAddSlot_Click(object sender, RoutedEventArgs e)
    {
        if (_slots.Count >= MaxSlots) return;

        // Open picker immediately when clicking "+" so adding a 2nd/3rd window takes just 1 step!
        int nextNum = _slots.Count + 1;
        _isModalDialogOpen = true;
        WindowInfo? picked = null;
        try
        {
            var dlg = new WindowPickerDialog($"#{nextNum}", _selfHwnd) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                picked = dlg.SelectedWindow;
            }
        }
        finally
        {
            _isModalDialogOpen = false;
            EnsureAlwaysOnTop(includeSelf: true);
        }

        if (picked != null)
        {
            if (_slots.Any(s => s.TargetHwnd == picked.Handle))
            {
                ShowModalInfo("這個視窗已經綁定在清單中了，請選擇其他視窗。", "提示");
                return;
            }

            var newSlot = AddNewSlotControl();
            BindSlot(newSlot, picked);
        }
    }

    private void BtnShrinkAll_Click(object sender, RoutedEventArgs e) => ToggleDockAllBound();

    private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var slot in _slots)
        {
            if (slot.IsDocked) RestoreSlot(slot);
        }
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
        var previouslyDocked = _slots.Where(s => s.IsDocked).ToList();

        if (wasCorner != willBeCorner)
        {
            foreach (var s in previouslyDocked)
            {
                RestoreSlot(s);
            }
        }

        _config.LayoutMode = newMode;
        HighlightModeButtons();

        if (previouslyDocked.Count > 0)
        {
            DockSlotsCore(previouslyDocked);
        }
    }

    // --- Countdown Timer Logic (Rule 1B: pause mid-way, auto-reset after red expiry) ---

    private bool HasAnyBoundWindow()
    {
        return _slots.Any(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd));
    }

    private bool AreAllBoundWindowsDocked()
    {
        var bound = _slots.Where(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd)).ToList();
        return bound.Count > 0 && bound.All(s => s.IsDocked);
    }

    private void EvaluateTimerState()
    {
        if (!HasAnyBoundWindow())
        {
            SoundSynthesizer.Stop();
            _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
            _timerState = TimerState.Idle;
            SyncOverlayAlertColor();
            UpdateTimerUI();
            UpdateToggleAllButtonUI();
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
                SoundSynthesizer.Stop();
                _remaining = TimeSpan.FromMinutes(_config.TimerMinutes);
                _timerState = TimerState.Idle;
            }
            else if (_timerState == TimerState.Running)
            {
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
        UpdateToggleAllButtonUI();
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
        foreach (var slot in _slots)
        {
            slot.ClickOverlay?.SetAlertRed(isRed);
        }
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
                TimerPill.Background = new SolidColorBrush(Color.FromRgb(26, 59, 46));
                TimerPill.BorderBrush = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                TxtTimer.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
                break;

            case TimerState.Running:
                TimerPill.Background = new SolidColorBrush(Color.FromRgb(62, 48, 18));
                TimerPill.BorderBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                TxtTimer.Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71));
                break;

            case TimerState.Expired:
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
        bool enableTopmost = TglTopmost.IsChecked == true;
        Topmost = enableTopmost;
        _config.Topmost = enableTopmost;
        _config.Save();

        if (_selfHwnd != IntPtr.Zero)
        {
            NativeMethods.SetTopmost(_selfHwnd, enableTopmost);
        }

        EnforceDockZOrder();
        RepositionDockedSlots();
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        if (_isInitializing || WindowState != WindowState.Normal) return;
        _config.Left = Left;
        _config.Top = Top;
    }

    // --- One-Click Preset Launch / Align / Bind ---

    private void RefreshPresetUI()
    {
        int count = _config.PresetSlots?.Count ?? 0;
        BtnLaunchPresets.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtPresetSummary.Text = count > 0 ? $"已設定 {count} 組預設" : "尚未設定預設";
    }

    private void ChkAutoLaunchPresets_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _config.AutoLaunchPresetsOnStartup = ChkAutoLaunchPresets.IsChecked == true;
        _config.Save();
    }

    private async void BtnLaunchPresets_Click(object sender, RoutedEventArgs e)
    {
        await RunPresetsAsync();
    }

    private void BtnSavePresets_Click(object sender, RoutedEventArgs e)
    {
        var boundSlots = _slots
            .Where(s => s.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(s.TargetHwnd))
            .ToList();

        if (boundSlots.Count == 0)
        {
            ShowModalInfo("請先綁定至少一個視窗，再點「記住目前位置」。", "尚無綁定視窗");
            return;
        }

        var oldPresets = _config.PresetSlots ?? new List<PresetSlotConfig>();
        var newPresets = new List<PresetSlotConfig>();

        for (int i = 0; i < boundSlots.Count; i++)
        {
            var slot = boundSlots[i];
            NativeMethods.GetWindowThreadProcessId(slot.TargetHwnd, out uint pid);
            string procName = "";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { }

            string exePath = NativeMethods.TryGetProcessExecutablePath((int)pid);
            string title = NativeMethods.GetTitle(slot.TargetHwnd);

            NativeMethods.RECT rect;
            bool isMax;
            if (slot.IsDocked && slot.SavedNormalRect.HasValue)
            {
                rect = slot.SavedNormalRect.Value;
                isMax = slot.WasMaximized;
            }
            else
            {
                isMax = NativeMethods.IsZoomed(slot.TargetHwnd);
                NativeMethods.GetWindowRect(slot.TargetHwnd, out rect);
            }

            // Preserve existing URL / Profile / TitleKeyword if matching same slot & process
            PresetSlotConfig? prev = null;
            if (i < oldPresets.Count &&
                string.Equals(oldPresets[i].ProcessName, procName, StringComparison.OrdinalIgnoreCase))
            {
                prev = oldPresets[i];
            }
            else
            {
                prev = oldPresets.FirstOrDefault(p =>
                    string.Equals(p.ProcessName, procName, StringComparison.OrdinalIgnoreCase) &&
                    !newPresets.Any(np => ReferenceEquals(np, p)));
            }

            var preset = new PresetSlotConfig
            {
                ProcessName = procName,
                ExecutablePath = !string.IsNullOrWhiteSpace(exePath) ? exePath : (prev?.ExecutablePath ?? ""),
                ProfileDirectory = prev?.ProfileDirectory ?? "",
                Url = prev?.Url ?? "",
                TitleKeyword = !string.IsNullOrWhiteSpace(prev?.TitleKeyword)
                    ? prev!.TitleKeyword
                    : ExtractDefaultTitleKeyword(title),
                Left = rect.Left,
                Top = rect.Top,
                Width = rect.Width,
                Height = rect.Height,
                Maximized = isMax
            };

            newPresets.Add(preset);
        }

        _config.PresetSlots = newPresets;
        _config.AutoLaunchPresetsOnStartup = true;
        _isInitializing = true;
        ChkAutoLaunchPresets.IsChecked = true;
        _isInitializing = false;
        _config.Save();
        RefreshPresetUI();

        ShowModalInfo($"已記住 {newPresets.Count} 個視窗的位置與大小，下次開啟雙開器會自動就位並綁定！", "預設已更新");
    }

    private static string ExtractDefaultTitleKeyword(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        int dashIdx = title.IndexOf(" - ", StringComparison.Ordinal);
        string core = dashIdx > 0 ? title.Substring(0, dashIdx).Trim() : title.Trim();
        return core.Length > 24 ? core.Substring(0, 24) : core;
    }

    private WindowInfo? FindMatchingExistingWindow(PresetSlotConfig preset, HashSet<IntPtr> excludedHandles)
    {
        var all = NativeMethods.ListTopLevelWindows(_selfHwnd);
        foreach (var w in all)
        {
            if (excludedHandles.Contains(w.Handle)) continue;
            if (!string.IsNullOrWhiteSpace(preset.ProcessName) &&
                !string.Equals(w.ProcessName, preset.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(preset.TitleKeyword))
            {
                if (w.Title.IndexOf(preset.TitleKeyword, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
            }

            if (NativeMethods.GetWindowRect(w.Handle, out var rect) && rect.Width >= 200 && rect.Height >= 150)
            {
                return w;
            }
        }
        return null;
    }

    private static string BuildBrowserLaunchArgs(PresetSlotConfig preset)
    {
        var parts = new List<string>();
        bool isChromium = preset.ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase) ||
                          preset.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase) ||
                          preset.ProcessName.Equals("brave", StringComparison.OrdinalIgnoreCase);

        if (isChromium)
        {
            parts.Add("--new-window");
            if (!string.IsNullOrWhiteSpace(preset.ProfileDirectory))
            {
                parts.Add($"--profile-directory=\"{preset.ProfileDirectory}\"");
            }
            if (!preset.Maximized && preset.Width >= 200 && preset.Height >= 150)
            {
                parts.Add($"--window-position={preset.Left},{preset.Top}");
                parts.Add($"--window-size={preset.Width},{preset.Height}");
            }
        }

        if (!string.IsNullOrWhiteSpace(preset.Url))
        {
            parts.Add($"\"{preset.Url}\"");
        }

        return string.Join(" ", parts);
    }

    private static string ResolveExecutablePath(PresetSlotConfig preset)
    {
        if (!string.IsNullOrWhiteSpace(preset.ExecutablePath) && File.Exists(preset.ExecutablePath))
        {
            return preset.ExecutablePath;
        }

        string proc = (preset.ProcessName ?? "").ToLowerInvariant();
        string[] candidates = proc switch
        {
            "chrome" => new[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            },
            "msedge" => new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
            },
            _ => Array.Empty<string>()
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        return preset.ExecutablePath ?? "";
    }

    private async Task RunPresetsAsync()
    {
        if (_isRunningPresets) return;
        var presets = _config.PresetSlots;
        if (presets == null || presets.Count == 0) return;

        _isRunningPresets = true;
        BtnLaunchPresets.IsEnabled = false;
        BtnLaunchPresets.Content = "⏳";

        try
        {
            int count = Math.Min(presets.Count, MaxSlots);
            while (_slots.Count < count)
            {
                AddNewSlotControl();
            }

            // Track handles already claimed by slots during this pass
            var claimedHandles = new HashSet<IntPtr>();
            var pendingLaunches = new List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)>();
            var newlyBoundForRecheck = new List<(BoundSlot Slot, PresetSlotConfig Preset)>();

            // Pass 1: Match existing open windows first; collect missing ones to launch
            for (int i = 0; i < count; i++)
            {
                var preset = presets[i];
                var slot = _slots[i];

                // If slot already holds a valid window matching this preset's process, just align it!
                if (slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
                {
                    if (!slot.IsDocked)
                    {
                        ApplyPresetBoundsAndSave(slot, preset);
                    }
                    claimedHandles.Add(slot.TargetHwnd);
                    continue;
                }

                var existing = FindMatchingExistingWindow(preset, claimedHandles);
                if (existing != null)
                {
                    BindSlot(slot, existing);
                    ApplyPresetBoundsAndSave(slot, preset);
                    claimedHandles.Add(existing.Handle);
                    continue;
                }

                // Need to launch a fresh window for this preset
                var before = new HashSet<IntPtr>(
                    NativeMethods.ListTopLevelWindows(_selfHwnd)
                        .Where(w => string.Equals(w.ProcessName, preset.ProcessName, StringComparison.OrdinalIgnoreCase))
                        .Select(w => w.Handle));

                pendingLaunches.Add((i, preset, before));
            }

            // Pass 2: Launch missing windows (parallel across different browsers, sequential within same browser)
            var launchedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parallelGroup = new List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)>();
            var sequentialGroup = new List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)>();

            foreach (var item in pendingLaunches)
            {
                if (launchedProcesses.Add(item.Preset.ProcessName))
                    parallelGroup.Add(item);
                else
                    sequentialGroup.Add(item);
            }

            // Start parallel group all at once
            var activeWaiters = new List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)>();
            foreach (var item in parallelGroup)
            {
                if (TryLaunchPresetProcess(item.Preset))
                {
                    activeWaiters.Add(item);
                }
            }

            if (activeWaiters.Count > 0)
            {
                await WaitAndBindLaunchedWindowsAsync(activeWaiters, claimedHandles, newlyBoundForRecheck);
            }

            // Handle any additional windows sharing the same browser process sequentially
            foreach (var item in sequentialGroup)
            {
                var freshBefore = new HashSet<IntPtr>(
                    NativeMethods.ListTopLevelWindows(_selfHwnd)
                        .Where(w => string.Equals(w.ProcessName, item.Preset.ProcessName, StringComparison.OrdinalIgnoreCase))
                        .Select(w => w.Handle));

                if (TryLaunchPresetProcess(item.Preset))
                {
                    await WaitAndBindLaunchedWindowsAsync(
                        new List<(int, PresetSlotConfig, HashSet<IntPtr>)> { (item.Index, item.Preset, freshBefore) },
                        claimedHandles,
                        newlyBoundForRecheck);
                }
            }

            // Pass 3: Secondary position alignment pass for freshly spawned Chromium windows
            // (Chromium sometimes adjusts its own window bounds right after initial paint)
            if (newlyBoundForRecheck.Count > 0)
            {
                await Task.Delay(700);
                foreach (var (slot, preset) in newlyBoundForRecheck)
                {
                    if (!slot.IsDocked && slot.TargetHwnd != IntPtr.Zero && NativeMethods.IsWindow(slot.TargetHwnd))
                    {
                        ApplyPresetBoundsAndSave(slot, preset);
                    }
                }
            }

            EnsureAlwaysOnTop(includeSelf: true);
        }
        finally
        {
            BtnLaunchPresets.Content = "🚀";
            BtnLaunchPresets.IsEnabled = true;
            _isRunningPresets = false;
        }
    }

    private static bool TryLaunchPresetProcess(PresetSlotConfig preset)
    {
        string exe = ResolveExecutablePath(preset);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = BuildBrowserLaunchArgs(preset),
                UseShellExecute = false
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task WaitAndBindLaunchedWindowsAsync(
        List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)> waiters,
        HashSet<IntPtr> claimedHandles,
        List<(BoundSlot Slot, PresetSlotConfig Preset)> newlyBoundForRecheck)
    {
        var remaining = new List<(int Index, PresetSlotConfig Preset, HashSet<IntPtr> BeforeHandles)>(waiters);
        var startedUtc = DateTime.UtcNow;
        var keywordGraceUntil = startedUtc.AddSeconds(2.5);
        var deadline = startedUtc.AddSeconds(15);

        while (remaining.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            var windows = NativeMethods.ListTopLevelWindows(_selfHwnd);
            bool pastGrace = DateTime.UtcNow >= keywordGraceUntil;

            for (int k = remaining.Count - 1; k >= 0; k--)
            {
                var (slotIdx, preset, beforeHandles) = remaining[k];
                string hostHint = "";
                if (!string.IsNullOrWhiteSpace(preset.Url) && Uri.TryCreate(preset.Url, UriKind.Absolute, out var uri))
                {
                    hostHint = uri.Host;
                }

                // 1st priority: brand-new top-level window matching TitleKeyword or target URL host
                // (avoids grabbing restored session windows when browser cold-starts with previous tabs)
                WindowInfo? matched = windows.FirstOrDefault(w =>
                    !claimedHandles.Contains(w.Handle) &&
                    !beforeHandles.Contains(w.Handle) &&
                    string.Equals(w.ProcessName, preset.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrWhiteSpace(preset.TitleKeyword) && w.Title.IndexOf(preset.TitleKeyword, StringComparison.OrdinalIgnoreCase) >= 0) ||
                     (!string.IsNullOrWhiteSpace(hostHint) && w.Title.IndexOf(hostHint, StringComparison.OrdinalIgnoreCase) >= 0)) &&
                    NativeMethods.GetWindowRect(w.Handle, out var r1) && r1.Width >= 250 && r1.Height >= 180);

                // 2nd priority (after grace period or if no keyword configured): any brand-new top-level window of target browser
                if (matched == null && (pastGrace || string.IsNullOrWhiteSpace(preset.TitleKeyword)))
                {
                    matched = windows.FirstOrDefault(w =>
                        !claimedHandles.Contains(w.Handle) &&
                        !beforeHandles.Contains(w.Handle) &&
                        string.Equals(w.ProcessName, preset.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                        NativeMethods.GetWindowRect(w.Handle, out var r2) && r2.Width >= 250 && r2.Height >= 180);
                }

                // 3rd priority: existing window that navigated to TitleKeyword (fallback if browser reused a window)
                if (matched == null && !string.IsNullOrWhiteSpace(preset.TitleKeyword))
                {
                    matched = windows.FirstOrDefault(w =>
                        !claimedHandles.Contains(w.Handle) &&
                        string.Equals(w.ProcessName, preset.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                        w.Title.IndexOf(preset.TitleKeyword, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        NativeMethods.GetWindowRect(w.Handle, out var r3) && r3.Width >= 250 && r3.Height >= 180);
                }

                if (matched != null)
                {
                    var slot = _slots[slotIdx];
                    await Task.Delay(250);
                    BindSlot(slot, matched);
                    ApplyPresetBoundsAndSave(slot, preset);
                    claimedHandles.Add(matched.Handle);
                    newlyBoundForRecheck.Add((slot, preset));
                    remaining.RemoveAt(k);
                }
            }
        }
    }

    private static void ApplyPresetBoundsAndSave(BoundSlot slot, PresetSlotConfig preset)
    {
        if (slot.TargetHwnd == IntPtr.Zero || !NativeMethods.IsWindow(slot.TargetHwnd)) return;

        if (preset.Width >= 200 && preset.Height >= 150)
        {
            NativeMethods.SetWindowBounds(slot.TargetHwnd, preset.Left, preset.Top, preset.Width, preset.Height, preset.Maximized);
            slot.SavedNormalRect = new NativeMethods.RECT
            {
                Left = preset.Left,
                Top = preset.Top,
                Right = preset.Left + preset.Width,
                Bottom = preset.Top + preset.Height
            };
            slot.WasMaximized = preset.Maximized;
        }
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

        foreach (var slot in _slots)
        {
            UnbindSlotData(slot, restoreIfDocked: true);
        }

        _config.Left = Left;
        _config.Top = Top;
        _config.Save();
    }
}
