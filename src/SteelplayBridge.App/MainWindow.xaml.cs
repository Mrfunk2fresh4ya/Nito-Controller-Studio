using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SteelplayBridge.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF owns Window lifetime; Closing awaits the model's DisposeAsync.")]
public partial class MainWindow : Window
{
    private readonly DashboardViewModel model = new();
    private bool closing;
    private bool cleanupComplete;
    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        // The primary-monitor clamp above is only a first guess: fit to whichever monitor the window is really on,
        // and again whenever it is dragged to another one.
        SourceInitialized += (_, _) => FitToCurrentScreen(growToScreen: true);
        LocationChanged += (_, _) => FitToCurrentScreen();
        DataContext = model;
        Loaded += (_, _) => model.Start();
        Closing += CloseAsync;
    }
    /// <summary>Keeps the whole window inside the work area (screen minus taskbar) of the monitor it is on.</summary>
    private void FitToCurrentScreen(bool growToScreen = false)
    {
        if (WindowState != WindowState.Normal) return;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(handle, 2), ref info)) return;
        // Monitor rectangles are in pixels; WPF sizes are in DPI-independent units.
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var top = info.Work.Top / dpi.DpiScaleY;
        var width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
        var height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        if (width <= 0 || height <= 0) return;
        if (MinWidth > width) MinWidth = width;
        if (MinHeight > height) MinHeight = height;
        if (Width > width) Width = width;
        if (Height > height) Height = height;
        // On start-up use most of the screen's height, so as little as possible needs scrolling.
        if (growToScreen && Height < height * 0.92)
        {
            Height = Math.Floor(height * 0.92);
            Top = top + (height - Height) / 2;
        }
        // Only pull the window back when its bottom or title bar would be unreachable.
        if (Top + Height > top + height) Top = Math.Max(top, top + height - Height);
        if (Top < top) Top = top;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    private void MacroButton_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: { } data })
        {
            model.SelectMacroSource(data);
            e.Handled = true;
        }
    }

    private void ImportDs4_Click(object sender, RoutedEventArgs e)
    {
        try { ChooseImportFolder(); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, error.Message, "Unable to import profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ChooseImportFolder()
    {
        var detected = DashboardViewModel.FindDs4ProfileFolders();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose your DS4Windows Profiles folder (it is only read, never changed)",
            InitialDirectory = detected.Count > 0 ? detected[0] : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (detected.Count > 0) dialog.FolderName = detected[0];
        if (dialog.ShowDialog(this) != true) return;

        var conflicts = model.Ds4ImportConflicts(dialog.FolderName);
        var replace = false;
        if (conflicts.Count > 0)
        {
            var answer = MessageBox.Show(this,
                $"{conflicts.Count} of these profiles were imported before ({string.Join(", ", conflicts.Take(6))}{(conflicts.Count > 6 ? ", …" : "")}).\n\n" +
                "Yes: replace them with a fresh import (edits made here are lost).\nNo: keep them and import copies with new names.",
                "Import DS4Windows profiles", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Cancel) return;
            replace = answer == MessageBoxResult.Yes;
        }
        model.ImportDs4Profiles(dialog.FolderName, replace);
    }

    private async void CloseAsync(object? sender, CancelEventArgs e)
    {
        if (cleanupComplete) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        try { await model.DisposeAsync(); }
        catch (Exception error) { MessageBox.Show(this, "The recording may be unfinished. Recover the partial file from the capture folder.\n" + error.Message, "Capture cleanup"); }
        finally
        {
            // Cleanup can complete synchronously. End the first Closing event before calling Close again.
            _ = Dispatcher.BeginInvoke(() =>
            {
                cleanupComplete = true;
                Close();
            });
        }
    }
}
