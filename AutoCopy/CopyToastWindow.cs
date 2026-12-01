using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace AutoCopy;

/// <summary>
/// RU: Небольшое отдельное окно подтверждения копирования, отображаемое поверх остальных окон.
/// EN: A small standalone copy-confirmation window shown above other windows.
/// </summary>
internal sealed partial class CopyToastWindow : Window
{
    // RU: Минимальная ширина сохраняет компактный вид коротких сообщений; длинные измеряются по содержимому.
    // EN: A minimum width keeps short messages compact; longer messages are sized to their content.
    private const int MinimumToastWidth = 160;
    private const int HorizontalPadding = 28;
    private const int VerticalPadding = 28;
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
    private readonly LocalizationService _localization;
    private readonly int _toastWidth;
    private readonly int _toastHeight;

    /// <summary>
    /// RU: Создаёт безрамочное окно и применяет полупрозрачность через layered-window API Windows.
    /// EN: Creates a borderless window and applies translucency through the Windows layered-window API.
    /// </summary>
    internal CopyToastWindow(LocalizationService localization, string text)
    {
        InitializeComponent();
        _localization = localization;
        ToastText.Text = text;
        ToastText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var contentWidth = Math.Max(
            (int)Math.Ceiling(ToastText.DesiredSize.Width),
            MinimumToastWidth - HorizontalPadding);
        _toastWidth = contentWidth + HorizontalPadding;
        _toastHeight = (int)Math.Ceiling(ToastText.DesiredSize.Height) + VerticalPadding;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);

        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpiScale = GetDpiForWindow(windowHandle) / 96d;
        _toastWidth = (int)Math.Ceiling(_toastWidth * dpiScale);
        _toastHeight = (int)Math.Ceiling(_toastHeight * dpiScale);
        AppWindow.Resize(new SizeInt32(_toastWidth, _toastHeight));

        var windowStyle = GetWindowLongPtr(windowHandle, GwlStyle).ToInt64();
        SetWindowLongPtr(windowHandle, GwlStyle, new IntPtr(windowStyle & ~(WsBorder | WsDialogFrame | WsThickFrame)));
        var extendedStyle = GetWindowLongPtr(windowHandle, GwlExStyle).ToInt64();
        SetWindowLongPtr(windowHandle, GwlExStyle, new IntPtr((extendedStyle & ~(WsExWindowEdge | WsExClientEdge)) | WsExLayered));
        SetWindowPos(windowHandle, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        if (!SetLayeredWindowAttributes(windowHandle, 0, WindowOpacity, LwaAlpha))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), _localization.GetString("Errors.ToastOpacity"));
        }
    }

    /// <summary>
    /// RU: Размещает подсказку рядом с курсором, ограничивая координаты рабочей областью ближайшего монитора.
    /// EN: Places the toast near the cursor while clamping its position to the nearest monitor's work area.
    /// </summary>
    public void ShowAtCursor()
    {
        if (!GetCursorPos(out var cursorPosition))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), _localization.GetString("Errors.CursorPosition"));
        }

        var displayArea = DisplayArea.GetFromPoint(cursorPosition, DisplayAreaFallback.Nearest);
        var workArea = displayArea.WorkArea;
        var x = Math.Clamp(cursorPosition.X + 16, workArea.X, workArea.X + workArea.Width - _toastWidth);
        var y = Math.Clamp(cursorPosition.Y + 16, workArea.Y, workArea.Y + workArea.Height - _toastHeight);
        AppWindow.Move(new PointInt32(x, y));
        AppWindow.Show(activateWindow: false);
    }

    /// <summary>
    /// RU: Закрывает окно, а не просто скрывает его, чтобы не удерживать ресурсы приложения.
    /// EN: Closes rather than merely hides the window so it does not retain application resources.
    /// </summary>
    public void CloseToast() => Close();

    // RU: Импорт Win32 нужен для удаления рамки, перемещения окна и управления его альфа-каналом.
    // EN: These Win32 imports remove the frame, position the window, and control its alpha transparency.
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

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr windowHandle);
}
