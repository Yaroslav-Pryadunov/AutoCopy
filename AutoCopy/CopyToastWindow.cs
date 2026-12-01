using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace AutoCopy;

internal sealed class CopyToastWindow : Window
{
    private const int ToastWidth = 160;
    private const int ToastHeight = 44;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsBorder = 0x00800000;
    private const long WsDialogFrame = 0x00400000;
    private const long WsThickFrame = 0x00040000;
    private const long WsExWindowEdge = 0x00000100;
    private const long WsExClientEdge = 0x00000200;
    private const long WsExLayered = 0x00080000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint LwaAlpha = 0x2;
    private const byte WindowOpacity = 191;

    public CopyToastWindow()
    {
        Content = new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 48, 48, 48)),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock
            {
                Text = "Скопировано!",
                FontSize = 16.8,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 231, 236, 247)),
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.Resize(new SizeInt32(ToastWidth, ToastHeight));

        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowStyle = GetWindowLongPtr(windowHandle, GwlStyle).ToInt64();
        SetWindowLongPtr(windowHandle, GwlStyle, new IntPtr(windowStyle & ~(WsBorder | WsDialogFrame | WsThickFrame)));
        var extendedStyle = GetWindowLongPtr(windowHandle, GwlExStyle).ToInt64();
        SetWindowLongPtr(windowHandle, GwlExStyle, new IntPtr((extendedStyle & ~(WsExWindowEdge | WsExClientEdge)) | WsExLayered));
        SetWindowPos(windowHandle, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        if (!SetLayeredWindowAttributes(windowHandle, 0, WindowOpacity, LwaAlpha))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Не удалось задать прозрачность окна подсказки.");
        }
    }

    public void ShowAtCursor()
    {
        if (!GetCursorPos(out var cursorPosition))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Не удалось определить положение курсора.");
        }

        var displayArea = DisplayArea.GetFromPoint(cursorPosition, DisplayAreaFallback.Nearest);
        var workArea = displayArea.WorkArea;
        var x = Math.Clamp(cursorPosition.X + 16, workArea.X, workArea.X + workArea.Width - ToastWidth);
        var y = Math.Clamp(cursorPosition.Y + 16, workArea.Y, workArea.Y + workArea.Height - ToastHeight);
        AppWindow.Move(new PointInt32(x, y));
        AppWindow.Show(activateWindow: false);
    }

    public void CloseToast() => Close();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr windowHandle, int index, IntPtr newValue);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr windowHandle, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointInt32 point);
}
