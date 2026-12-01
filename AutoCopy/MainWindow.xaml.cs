using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace AutoCopy
{
    /// <summary>
    /// The application window. This hosts a Frame that displays pages. Add your
    /// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
    /// can use Page features such as navigation events and the Loaded lifecycle.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private const uint TrayCallbackMessage = 0x8001;
        private const uint TrayIconId = 1;
        private const uint TrayMenuShow = 1001;
        private const uint TrayMenuExit = 1002;
        private const uint NimAdd = 0;
        private const uint NimDelete = 2;
        private const uint NifMessage = 1;
        private const uint NifIcon = 2;
        private const uint NifTip = 4;
        private const uint ImageIcon = 1;
        private const uint LoadFromFile = 0x10;
        private const uint DefaultSize = 0x40;
        private const uint WmContextMenu = 0x007B;
        private const uint WmRButtonUp = 0x0205;
        private const uint WmLButtonDblClk = 0x0203;
        private const uint WmNcDestroy = 0x0082;
        private const uint MfOwnerDraw = 0x100;
        private const uint TpmRightButton = 2;
        private const uint WmDrawItem = 0x002B;
        private const uint WmMeasureItem = 0x002C;
        private const uint OdtMenu = 1;
        private const uint OdsSelected = 1;
        private const uint MenuFontHeight = 15;
        private const uint MenuItemHeight = 40;
        private const uint MenuHorizontalPadding = 32;
        private const int FwNormal = 400;
        private const uint DtLeft = 0;
        private const uint DtVCenter = 4;
        private const uint DtSingleLine = 0x20;
        private const int TransparentBackground = 1;
        private const int ColorMenu = 4;
        private const int ColorMenuText = 7;
        private const int ColorHighlight = 13;
        private const int ColorHighlightText = 14;
        private const uint TpmReturnCommand = 0x100;
        private static readonly UIntPtr SubclassId = new(1);

        private readonly IntPtr _windowHandle;
        private readonly IntPtr _trayIconHandle;
        private readonly SubclassProcedure _subclassProcedure;
        private bool _isExiting;

        public MainWindow()
        {
            InitializeComponent();

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            AppWindow.SetIcon("Assets/AppIcon.ico");
            AppWindow.Resize(new SizeInt32(504, 506));
            AppWindow.Closing += AppWindow_Closing;

            _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _subclassProcedure = WindowSubclassProcedure;
            if (!SetWindowSubclass(_windowHandle, _subclassProcedure, SubclassId, UIntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось подключить системный трей.");
            }

            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            _trayIconHandle = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LoadFromFile | DefaultSize);
            if (_trayIconHandle == IntPtr.Zero)
            {
                RemoveWindowSubclass(_windowHandle, _subclassProcedure, SubclassId);
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось загрузить иконку системного трея.");
            }

            AddTrayIcon();
            RootFrame.Navigate(typeof(MainPage));
        }

        private void AddTrayIcon()
        {
            var trayIconData = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(),
                WindowHandle = _windowHandle,
                Id = TrayIconId,
                Flags = NifMessage | NifIcon | NifTip,
                CallbackMessage = TrayCallbackMessage,
                IconHandle = _trayIconHandle,
                Tip = "AutoCopy",
                State = 0,
                StateMask = 0,
                Info = string.Empty,
                TimeoutOrVersion = 0,
                InfoTitle = string.Empty,
                InfoFlags = 0,
                ItemGuid = Guid.Empty,
                BalloonIconHandle = IntPtr.Zero
            };

            if (!Shell_NotifyIcon(NimAdd, ref trayIconData))
            {
                DestroyIcon(_trayIconHandle);
                RemoveWindowSubclass(_windowHandle, _subclassProcedure, SubclassId);
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось добавить иконку в системный трей.");
            }
        }

        private IntPtr WindowSubclassProcedure(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData)
        {
            if (message == WmMeasureItem && MeasureTrayMenuItem(lParam))
            {
                return new IntPtr(1);
            }

            if (message == WmDrawItem && DrawTrayMenuItem(lParam))
            {
                return new IntPtr(1);
            }

            if (message == TrayCallbackMessage)
            {
                var trayEvent = unchecked((uint)lParam.ToInt64());
                if (trayEvent is WmContextMenu or WmRButtonUp)
                {
                    ShowTrayContextMenu();
                    return IntPtr.Zero;
                }

                if (trayEvent == WmLButtonDblClk)
                {
                    ShowMainWindow();
                    return IntPtr.Zero;
                }
            }
            else if (message == WmNcDestroy)
            {
                RemoveWindowSubclass(windowHandle, _subclassProcedure, SubclassId);
            }

            return DefSubclassProc(windowHandle, message, wParam, lParam);
        }

        private void ShowTrayContextMenu()
        {
            var menu = CreatePopupMenu();
            if (menu == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось создать меню системного трея.");
            }

            var menuFont = CreateFont(
                -checked((int)MenuFontHeight),
                0,
                0,
                0,
                FwNormal,
                false,
                false,
                false,
                1,
                0,
                0,
                5,
                0,
                "Segoe UI");
            if (menuFont == IntPtr.Zero)
            {
                DestroyMenu(menu);
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось создать шрифт меню.");
            }

            try
            {
                AddTrayMenuItem(menu, TrayMenuShow);
                AddTrayMenuItem(menu, TrayMenuExit);

                if (!GetCursorPos(out var cursorPosition))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось определить положение курсора.");
                }

                SetForegroundWindow(_windowHandle);
                _activeMenuFont = menuFont;
                var command = TrackPopupMenu(
                    menu,
                    TpmRightButton | TpmReturnCommand,
                    cursorPosition.X,
                    cursorPosition.Y,
                    0,
                    _windowHandle,
                    IntPtr.Zero);
                _activeMenuFont = IntPtr.Zero;
                if (command == TrayMenuShow)
                {
                    ShowMainWindow();
                }
                else if (command == TrayMenuExit)
                {
                    ExitApplication();
                }
            }
            finally
            {
                _activeMenuFont = IntPtr.Zero;
                DestroyMenu(menu);
                DeleteObject(menuFont);
            }
        }

        private void AddTrayMenuItem(IntPtr menu, uint commandId)
        {
            var menuItem = new MenuItemInfo
            {
                Size = (uint)Marshal.SizeOf<MenuItemInfo>(),
                Mask = 0x122,
                Type = MfOwnerDraw,
                Id = commandId,
                ItemData = new UIntPtr(commandId)
            };

            var itemPosition = GetMenuItemCount(menu);
            if (itemPosition < 0 || !InsertMenuItem(menu, (uint)itemPosition, true, ref menuItem))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось добавить команду в меню системного трея.");
            }
        }

        private bool MeasureTrayMenuItem(IntPtr itemPointer)
        {
            var item = Marshal.PtrToStructure<MeasureItemInfo>(itemPointer);
            if (item.ControlType != OdtMenu || !TryGetTrayMenuText(item.ItemId, out var text))
            {
                return false;
            }

            var deviceContext = GetDC(IntPtr.Zero);
            if (deviceContext == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                var previousFont = SelectObject(deviceContext, _activeMenuFont);
                try
                {
                    if (!GetTextExtentPoint32(deviceContext, text, text.Length, out var textSize))
                    {
                        return false;
                    }

                    item.ItemWidth = (uint)(textSize.Width + MenuHorizontalPadding);
                    item.ItemHeight = MenuItemHeight;
                    Marshal.StructureToPtr(item, itemPointer, false);
                    return true;
                }
                finally
                {
                    SelectObject(deviceContext, previousFont);
                }
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, deviceContext);
            }
        }

        private IntPtr _activeMenuFont;

        private bool DrawTrayMenuItem(IntPtr itemPointer)
        {
            var item = Marshal.PtrToStructure<DrawItemInfo>(itemPointer);
            if (item.ControlType != OdtMenu || !TryGetTrayMenuText(item.ItemId, out var text))
            {
                return false;
            }

            var isSelected = (item.ItemState & OdsSelected) != 0;
            var backgroundBrush = GetSysColorBrush(isSelected ? ColorHighlight : ColorMenu);
            FillRect(item.DeviceContext, ref item.ItemRectangle, backgroundBrush);
            SetBkMode(item.DeviceContext, TransparentBackground);
            SetTextColor(item.DeviceContext, GetSysColor(isSelected ? ColorHighlightText : ColorMenuText));

            var previousFont = SelectObject(item.DeviceContext, _activeMenuFont);
            try
            {
                var textRectangle = item.ItemRectangle;
                textRectangle.Left += (int)(MenuHorizontalPadding / 2);
                textRectangle.Right -= (int)(MenuHorizontalPadding / 2);
                DrawText(item.DeviceContext, text, text.Length, ref textRectangle, DtLeft | DtVCenter | DtSingleLine);
            }
            finally
            {
                SelectObject(item.DeviceContext, previousFont);
            }

            return true;
        }

        private static bool TryGetTrayMenuText(uint itemId, out string text)
        {
            text = itemId switch
            {
                TrayMenuShow => "◉  Показать",
                TrayMenuExit => "×  Закрыть приложение",
                _ => string.Empty
            };
            return text.Length > 0;
        }

        private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_isExiting)
            {
                return;
            }

            args.Cancel = true;
            AppWindow.Hide();
        }

        private void ShowMainWindow()
        {
            AppWindow.Show();
            Activate();
        }

        private void ExitApplication()
        {
            if (_isExiting)
            {
                return;
            }

            _isExiting = true;
            var trayIconData = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(),
                WindowHandle = _windowHandle,
                Id = TrayIconId
            };
            Shell_NotifyIcon(NimDelete, ref trayIconData);
            DestroyIcon(_trayIconHandle);
            RemoveWindowSubclass(_windowHandle, _subclassProcedure, SubclassId);
            Application.Current.Exit();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MenuItemInfo
        {
            public uint Size;
            public uint Mask;
            public uint Type;
            public uint State;
            public uint Id;
            public IntPtr SubMenu;
            public IntPtr CheckedBitmap;
            public IntPtr UncheckedBitmap;
            public UIntPtr ItemData;
            public IntPtr TypeData;
            public uint CharacterCount;
            public IntPtr ItemBitmap;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MeasureItemInfo
        {
            public uint ControlType;
            public uint ControlId;
            public uint ItemId;
            public uint ItemWidth;
            public uint ItemHeight;
            public UIntPtr ItemData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DrawItemInfo
        {
            public uint ControlType;
            public uint ControlId;
            public uint ItemId;
            public uint ItemAction;
            public uint ItemState;
            public IntPtr ItemWindow;
            public IntPtr DeviceContext;
            public NativeRect ItemRectangle;
            public UIntPtr ItemData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public uint Size;
            public IntPtr WindowHandle;
            public uint Id;
            public uint Flags;
            public uint CallbackMessage;
            public IntPtr IconHandle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State;
            public uint StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint TimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid ItemGuid;
            public IntPtr BalloonIconHandle;
        }

        private delegate IntPtr SubclassProcedure(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData);

        [DllImport("comctl32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowSubclass(IntPtr windowHandle, SubclassProcedure callback, UIntPtr subclassId, UIntPtr referenceData);

        [DllImport("comctl32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveWindowSubclass(IntPtr windowHandle, SubclassProcedure callback, UIntPtr subclassId);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int desiredWidth, int desiredHeight, uint loadOptions);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr iconHandle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMenuItemCount(IntPtr menu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InsertMenuItem(IntPtr menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool itemByPosition, ref MenuItemInfo menuItemInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr windowHandle, IntPtr excludedRectangle);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyMenu(IntPtr menu);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out PointInt32 point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr windowHandle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr windowHandle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int ReleaseDC(IntPtr windowHandle, IntPtr deviceContext);

        [DllImport("user32.dll")]
        private static extern IntPtr GetSysColorBrush(int index);

        [DllImport("user32.dll")]
        private static extern uint GetSysColor(int index);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, [MarshalAs(UnmanagedType.Bool)] bool italic, [MarshalAs(UnmanagedType.Bool)] bool underline, [MarshalAs(UnmanagedType.Bool)] bool strikeOut, uint characterSet, uint outputPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr objectHandle);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr objectHandle);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTextExtentPoint32(IntPtr deviceContext, string text, int characterCount, out NativeSize size);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern int SetBkMode(IntPtr deviceContext, int mode);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern uint SetTextColor(IntPtr deviceContext, uint color);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int FillRect(IntPtr deviceContext, ref NativeRect rectangle, IntPtr brush);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int DrawText(IntPtr deviceContext, string text, int characterCount, ref NativeRect rectangle, uint format);
    }
}
