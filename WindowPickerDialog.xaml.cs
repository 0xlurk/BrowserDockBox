using System;
using System.Windows;
using System.Windows.Input;

namespace BrowserDockBox;

public partial class WindowPickerDialog : Window
{
    private readonly IntPtr _excludeHwnd;
    public WindowInfo? SelectedWindow { get; private set; }

    public WindowPickerDialog(string slotLabel, IntPtr excludeHwnd)
    {
        InitializeComponent();
        _excludeHwnd = excludeHwnd;
        TxtHeader.Text = $"請選擇要綁定到 {slotLabel} 的視窗（Edge / Chrome 優先排序，雙擊即可綁定）：";
        LoadWindows();
    }

    private void LoadWindows()
    {
        var list = NativeMethods.ListTopLevelWindows(_excludeHwnd);
        LstWindows.ItemsSource = list;
        if (list.Count > 0)
        {
            LstWindows.SelectedIndex = 0;
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => LoadWindows();

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (LstWindows.SelectedItem is WindowInfo info)
        {
            SelectedWindow = info;
            DialogResult = true;
        }
        else
        {
            MessageBox.Show("請先選擇一個視窗。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LstWindows_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstWindows.SelectedItem is WindowInfo info)
        {
            SelectedWindow = info;
            DialogResult = true;
        }
    }
}
