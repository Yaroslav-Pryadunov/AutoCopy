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
    /// RU: Главное окно приложения: размещает страницу настроек и управляет значком и меню системного трея.
    /// EN: The main application window; hosts the settings page and manages the notification-area icon and menu.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        // RU: Идентификаторы команд и сообщения для взаимодействия окна с областью уведомлений Windows.
        // EN: Command IDs and callback message used to communicate with the Windows notification area.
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
        // RU: Глобальная комбинация Ctrl+Alt+C переключает автокопирование, даже когда его монитор отключён.
        // EN: The global Ctrl+Alt+C shortcut toggles automatic copying even while its monitor is disabled.
        private const uint WmHotkey = 0x0312;
        private const int AutomaticCopyHotkeyId = 0xAC01;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkC = 0x43;
        // RU: Параметры owner-draw меню и форматирования; измерение текста определяет ширину по содержимому.
        // EN: Owner-draw and layout settings; measuring text lets the menu width follow its content.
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

        private readonly LocalizationService _localization;
        private readonly IntPtr _windowHandle;
        private readonly IntPtr _trayIconHandle;
        private readonly SubclassProcedure _subclassProcedure;
        private bool _isExiting;
        private bool _automaticCopyHotkeyRegistered;

        public Win32Exception? HotkeyRegistrationError { get; set; }

        /// <summary>
        /// RU: Настраивает окно, подключает Win32 subclass для сообщений трея и создаёт страницу приложения.
        /// EN: Configures the window, installs a Win32 subclass for tray messages, and creates the application page.
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            _localization = ((App)Application.Current).Localization;

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            AppWindow.SetIcon("Assets/AppIcon.ico");
            AppWindow.Resize(new SizeInt32(504, 506));
            AppWindow.Closing += AppWindow_Closing;
            AppWindow.Changed += AppWindow_Changed;

            _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _subclassProcedure = WindowSubclassProcedure;
            if (!SetWindowSubclass(_windowHandle, _subclassProcedure, SubclassId, UIntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayConnect"));
            }

            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            _trayIconHandle = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LoadFromFile | DefaultSize);
            if (_trayIconHandle == IntPtr.Zero)
            {
                RemoveWindowSubclass(_windowHandle, _subclassProcedure, SubclassId);
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayIconLoad"));
            }

            AddTrayIcon();
            // RU: Конфликт хоткея не блокирует запуск приложения, но сохраняется для сообщения после загрузки интерфейса.
            // EN: A hotkey conflict does not block startup; it is retained for a warning after the UI loads.
            if (RegisterHotKey(_windowHandle, AutomaticCopyHotkeyId, ModControl | ModAlt | ModNoRepeat, VkC))
            {
                _automaticCopyHotkeyRegistered = true;
            }
            else
            {
                HotkeyRegistrationError = new Win32Exception(Marshal.GetLastWin32Error());
            }

            RootFrame.Navigate(typeof(MainPage));
            RestoreMainWindowPosition();
        }

        private void RestoreMainWindowPosition()
        {
            if (RootFrame.Content is not MainPage mainPage || mainPage.SavedWindowPosition is not { } position)
            {
                return;
            }

            var savedPoint = new PointInt32(position.X, position.Y);
            var workArea = DisplayArea.GetFromPoint(savedPoint, DisplayAreaFallback.Nearest).WorkArea;
            var windowSize = AppWindow.Size;
            var maxX = Math.Max(workArea.X, workArea.X + workArea.Width - windowSize.Width);
            var maxY = Math.Max(workArea.Y, workArea.Y + workArea.Height - windowSize.Height);
            var x = Math.Clamp(position.X, workArea.X, maxX);
            var y = Math.Clamp(position.Y, workArea.Y, maxY);
            AppWindow.Move(new PointInt32(x, y));
        }

        private async Task SaveMainWindowPositionAsync()
        {
            if (RootFrame.Content is MainPage mainPage)
            {
                var position = AppWindow.Position;
                await mainPage.SaveWindowPositionAsync(position.X, position.Y);
            }
        }

        private async void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (args.DidPresenterChange && sender.Presenter is OverlappedPresenter presenter &&
                presenter.State == OverlappedPresenterState.Minimized)
            {
                await SaveMainWindowPositionAsync();
            }
        }

        /// <summary>
        /// RU: Регистрирует иконку и callback-сообщение в Shell_NotifyIcon; ошибка регистрации прерывает запуск.
        /// EN: Registers the icon and callback with Shell_NotifyIcon; registration failure aborts startup.
        /// </summary>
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
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayIconAdd"));
            }
        }

        /// <summary>
        /// RU: Перехватывает сообщения иконки и owner-draw меню, передавая все не обработанные сообщения дальше в Win32.
        /// EN: Handles tray and owner-draw menu messages, forwarding all unhandled messages to the next Win32 procedure.
        /// </summary>
        private IntPtr WindowSubclassProcedure(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData)
        {
            if (message == WmHotkey && wParam.ToUInt32() == AutomaticCopyHotkeyId)
            {
                if (RootFrame.Content is MainPage mainPage)
                {
                    _ = mainPage.ToggleAutomaticCopyFromHotkeyAsync();
                }

                return IntPtr.Zero;
            }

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
                UnregisterAutomaticCopyHotkey();
                RemoveWindowSubclass(windowHandle, _subclassProcedure, SubclassId);
            }

            return DefSubclassProc(windowHandle, message, wParam, lParam);
        }

        /// <summary>
        /// RU: Создаёт временное owner-draw меню, показывает его у курсора и выполняет выбранную команду.
        /// EN: Builds a temporary owner-drawn menu, displays it at the cursor, and executes the selected command.
        /// </summary>
        private void ShowTrayContextMenu()
        {
            var menu = CreatePopupMenu();
            if (menu == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayMenuCreate"));
            }

            // RU: Шрифт и меню временные: оба GDI/Win32-ресурса освобождаются в finally после закрытия меню.
            // EN: The font and menu are temporary native resources and are released in finally after the menu closes.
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
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayMenuFontCreate"));
            }

            try
            {
                AddTrayMenuItem(menu, TrayMenuShow);
                AddTrayMenuItem(menu, TrayMenuExit);

                if (!GetCursorPos(out var cursorPosition))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.CursorPosition"));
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

        /// <summary>
        /// RU: Добавляет owner-draw пункт, используя позицию, поскольку меню строится последовательно.
        /// EN: Appends an owner-drawn item by position because the menu is built sequentially.
        /// </summary>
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
                throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.TrayMenuItemAdd"));
            }
        }

        /// <summary>
        /// RU: Измеряет подпись выбранным шрифтом и сообщает Windows нужную ширину и высоту пункта меню.
        /// EN: Measures the label with the chosen font and reports the required menu-item width and height to Windows.
        /// </summary>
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

        // RU: Доступен только пока TrackPopupMenu синхронно доставляет сообщения отрисовки.
        // EN: Valid only while TrackPopupMenu synchronously dispatches menu drawing messages.
        private IntPtr _activeMenuFont;

        /// <summary>
        /// RU: Рисует фон с системными цветами состояния и подпись пункта выбранным шрифтом.
        /// EN: Draws the item label with the selected font and system colors for its current state.
        /// </summary>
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

        /// <summary>
        /// RU: Централизует подписи меню, чтобы измерение и отрисовка использовали одинаковый текст.
        /// EN: Centralizes menu labels so measurement and drawing always use identical text.
        /// </summary>
        private bool TryGetTrayMenuText(uint itemId, out string text)
        {
            text = itemId switch
            {
                TrayMenuShow => _localization.GetString("Tray.Show"),
                TrayMenuExit => _localization.GetString("Tray.Exit"),
                _ => string.Empty
            };
            return text.Length > 0;
        }

        /// <summary>
        /// RU: Перехватывает обычное закрытие крестиком и скрывает окно; явный выход из меню разрешает завершение.
        /// EN: Converts a normal close into hiding the window; an explicit tray Exit allows shutdown.
        /// </summary>
        private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_isExiting)
            {
                return;
            }

            args.Cancel = true;
            await SaveMainWindowPositionAsync();
            AppWindow.Hide();
        }

        /// <summary>
        /// RU: Показывает скрытое главное окно и возвращает ему фокус.
        /// EN: Reveals the hidden main window and gives it focus.
        /// </summary>
        private void ShowMainWindow()
        {
            AppWindow.Show();
            Activate();
        }

        /// <summary>
        /// RU: Удаляет иконку трея, снимает subclass и завершает приложение ровно один раз.
        /// EN: Removes the tray icon, unregisters the subclass, and exits the application exactly once.
        /// </summary>
        private async void ExitApplication()
        {
            if (_isExiting)
            {
                return;
            }

            _isExiting = true;
            UnregisterAutomaticCopyHotkey();
            await SaveMainWindowPositionAsync();
            if (RootFrame.Content is MainPage mainPage)
            {
                mainPage.Shutdown();
            }

            var trayIconData = new NotifyIconData
            {
                Size = (uint)Marshal.SizeOf<NotifyIconData>(),
                WindowHandle = _windowHandle,
                Id = TrayIconId
            };
            Shell_NotifyIcon(NimDelete, ref trayIconData);
            DestroyIcon(_trayIconHandle);
            Close();
            Application.Current.Exit();
        }

        /// <summary>
        /// RU: Освобождает зарегистрированную глобальную комбинацию при закрытии окна.
        /// EN: Releases the registered global shortcut when the window is destroyed.
        /// </summary>
        private void UnregisterAutomaticCopyHotkey()
        {
            if (!_automaticCopyHotkeyRegistered)
            {
                return;
            }

            UnregisterHotKey(_windowHandle, AutomaticCopyHotkeyId);
            _automaticCopyHotkeyRegistered = false;
        }

        // RU: Win32-структуры ниже должны сохранять нативный порядок и выравнивание полей.
        // EN: The Win32 structures below must preserve native field order and alignment.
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

        // RU: Win32 передаёт эту структуру при WM_MEASUREITEM; размеры возвращаются в тех же полях.
        // EN: Win32 supplies this structure for WM_MEASUREITEM; updated dimensions are returned in the same fields.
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

        // RU: Данные WM_DRAWITEM включают контекст рисования, границы и состояние выбранного пункта.
        // EN: WM_DRAWITEM data includes the drawing context, item bounds, and selection state.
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

        // RU: Размер и порядок полей должны соответствовать NOTIFYICONDATAW из Windows Shell API.
        // EN: Field order and size must match NOTIFYICONDATAW from the Windows Shell API.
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

        // RU: Делегат callback удерживается полем экземпляра, чтобы сборщик мусора не удалил его во время работы Win32.
        // EN: The callback delegate is held by an instance field so the GC cannot collect it while Win32 uses it.
        private delegate IntPtr SubclassProcedure(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData);

        // RU: P/Invoke-функции Comctl32 устанавливают и обслуживают оконную subclass-процедуру.
        // EN: These Comctl32 P/Invokes install and service the window subclass procedure.
        [DllImport("comctl32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowSubclass(IntPtr windowHandle, SubclassProcedure callback, UIntPtr subclassId, UIntPtr referenceData);

        [DllImport("comctl32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveWindowSubclass(IntPtr windowHandle, SubclassProcedure callback, UIntPtr subclassId);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr windowHandle, uint message, UIntPtr wParam, IntPtr lParam);

        // RU: Shell_NotifyIcon регистрирует/удаляет значок, а функции User32 управляют меню и окном.
        // EN: Shell_NotifyIcon adds/removes the icon; User32 functions manage the menu and window.
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr windowHandle, int id, uint modifiers, uint virtualKey);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);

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

        // RU: GDI/User32-функции ниже выделяют контекст устройства, выбирают шрифт и рисуют owner-draw меню.
        // EN: The following GDI/User32 functions acquire a device context, select fonts, and paint the owner-drawn menu.
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr windowHandle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int ReleaseDC(IntPtr windowHandle, IntPtr deviceContext);

        [DllImport("user32.dll")]
        private static extern IntPtr GetSysColorBrush(int index);

        [DllImport("user32.dll")]
        private static extern uint GetSysColor(int index);

        // RU: GDI-вызовы создают шрифт, измеряют подписи и рисуют текст owner-draw пунктов.
        // EN: GDI calls create the font, measure labels, and draw text for owner-drawn menu items.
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
