using Microsoft.UI.Dispatching;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Windows.ApplicationModel.DataTransfer;

namespace AutoCopy;

/// <summary>
/// RU: Отслеживает отпускание кнопки мыши, Shift и Ctrl+A, затем читает выделение через UI Automation.
/// EN: Watches mouse release, Shift, and Ctrl+A, then reads the selection through UI Automation.
/// </summary>
internal sealed class SelectionCopyMonitor : IDisposable
{
    // RU: Идентификаторы низкоуровневых событий Win32, используемые глобальными хуками.
    // EN: Win32 low-level event identifiers consumed by the global hooks.
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int HcAction = 0;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmLButtonUp = 0x0202;
    private const int VkA = 0x41;
    private const int VkShift = 0x10;
    private const int VkLeftShift = 0xA0;
    private const int VkRightShift = 0xA1;
    private const int VkControl = 0x11;
    private const int VkLeftControl = 0xA2;
    private const int VkRightControl = 0xA3;
    private static readonly TimeSpan SelectionDelay = TimeSpan.FromMilliseconds(120);

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly LocalizationService _localization;
    private readonly Func<int, bool> _isExcludedProcess;
    private readonly HookProcedure _keyboardProcedure;
    private readonly HookProcedure _mouseProcedure;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private int _copyRequestId;
    private bool _selectAllShortcutPressed;
    private volatile bool _isDisposed;

    /// <summary>
    /// RU: Устанавливает клавиатурный и мышиный хуки; при частичной ошибке сразу снимает уже установленный хук.
    /// EN: Installs keyboard and mouse hooks, rolling back the first hook if installation of the second fails.
    /// </summary>
    public SelectionCopyMonitor(DispatcherQueue dispatcherQueue, LocalizationService localization, Func<int, bool> isExcludedProcess)
    {
        _dispatcherQueue = dispatcherQueue;
        _localization = localization;
        _isExcludedProcess = isExcludedProcess;
        _keyboardProcedure = KeyboardHookCallback;
        _mouseProcedure = MouseHookCallback;

        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProcedure, IntPtr.Zero, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), _localization.GetString("Errors.KeyboardHookInstall"));
        }

        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProcedure, IntPtr.Zero, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(error, _localization.GetString("Errors.MouseHookInstall"));
        }
    }

    public event Action<string>? CopyFailed;
    public event Action? CopyCompleted;

    /// <summary>
    /// RU: Запоминает Ctrl+A и запускает чтение после отпускания Ctrl; Shift проверяется при отпускании.
    /// EN: Records Ctrl+A and schedules the read after Ctrl is released; Shift-based selection is checked on release.
    /// </summary>
    private IntPtr KeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == HcAction)
        {
            var message = wParam.ToInt32();
            var keyInfo = Marshal.PtrToStructure<KeyboardLowLevelHookData>(lParam);

            if ((message == WmKeyDown || message == WmSysKeyDown) &&
                keyInfo.VirtualKey == VkA && IsControlPressed())
            {
                _selectAllShortcutPressed = true;
            }
            else if ((message == WmKeyUp || message == WmSysKeyUp) &&
                     keyInfo.VirtualKey is VkControl or VkLeftControl or VkRightControl)
            {
                if (_selectAllShortcutPressed)
                {
                    _selectAllShortcutPressed = false;
                    ScheduleSelectionCopy();
                }
            }
            else if ((message == WmKeyUp || message == WmSysKeyUp) &&
                     keyInfo.VirtualKey is VkShift or VkLeftShift or VkRightShift)
            {
                ScheduleSelectionCopy();
            }
        }

        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    /// <summary>
    /// RU: Запрашивает чтение выделения после отпускания левой кнопки мыши.
    /// EN: Schedules a selection read after the left mouse button is released.
    /// </summary>
    private IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == HcAction && wParam.ToInt32() == WmLButtonUp)
        {
            ScheduleSelectionCopy();
        }

        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    /// <summary>
    /// RU: Создаёт новую заявку; её идентификатор позволяет отбросить устаревшие параллельные чтения.
    /// EN: Creates a new request; its ID lets later work discard stale overlapping reads.
    /// </summary>
    private void ScheduleSelectionCopy()
    {
        var requestId = Interlocked.Increment(ref _copyRequestId);
        _ = CopySelectionAfterDelayAsync(requestId);
    }

    /// <summary>
    /// RU: Даёт целевому приложению время обновить UIA-выделение, затем читает текст вне UI-потока и обновляет Clipboard через DispatcherQueue.
    /// EN: Allows the target app to update its UIA selection, reads off the UI thread, then updates Clipboard through the DispatcherQueue.
    /// </summary>
    private async Task CopySelectionAfterDelayAsync(int requestId)
    {
        await Task.Delay(SelectionDelay).ConfigureAwait(false);
        if (_isDisposed || requestId != Volatile.Read(ref _copyRequestId) || IsShiftPressed())
        {
            return;
        }

        var selectedText = await Task.Run(GetFocusedSelectionText).ConfigureAwait(false);
        if (string.IsNullOrEmpty(selectedText) || _isDisposed || requestId != Volatile.Read(ref _copyRequestId))
        {
            return;
        }

        _dispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed || requestId != Volatile.Read(ref _copyRequestId))
            {
                return;
            }

            var dataPackage = new DataPackage();
            dataPackage.SetText(selectedText);
            try
            {
                Clipboard.SetContent(dataPackage);
                CopyCompleted?.Invoke();
            }
            catch (COMException exception)
            {
                CopyFailed?.Invoke(_localization.GetString("Errors.ClipboardWrite", exception.Message));
            }
        });
    }

    private static bool IsShiftPressed() =>
        GetAsyncKeyState(VkShift) < 0 || GetAsyncKeyState(VkLeftShift) < 0 || GetAsyncKeyState(VkRightShift) < 0;

    private static bool IsControlPressed() =>
        GetAsyncKeyState(VkControl) < 0 || GetAsyncKeyState(VkLeftControl) < 0 || GetAsyncKeyState(VkRightControl) < 0;

    /// <summary>
    /// RU: Ищет TextPattern у сфокусированного элемента и его родителей; исключает окно AutoCopy и парольные поля.
    /// EN: Searches TextPattern on the focused element and its ancestors, excluding AutoCopy and password controls.
    /// </summary>
    private string? GetFocusedSelectionText()
    {
        try
        {
            var focusedElement = AutomationElement.FocusedElement;
            if (focusedElement is null)
            {
                return null;
            }

            var processId = focusedElement.Current.ProcessId;
            if (processId == Environment.ProcessId || focusedElement.Current.IsPassword || _isExcludedProcess(processId))
            {
                return null;
            }

            var element = focusedElement;
            for (var depth = 0; depth < 8 && element is not null; depth++)
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                {
                    var ranges = ((TextPattern)pattern).GetSelection();
                    var selectedText = new StringBuilder();
                    foreach (var range in ranges)
                    {
                        selectedText.Append(range.GetText(-1));
                    }

                    return selectedText.Length == 0 ? null : selectedText.ToString();
                }

                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// RU: Делает остановку идемпотентной, отменяет ожидающие заявки и снимает оба системных хука.
    /// EN: Stops idempotently, invalidates pending requests, and removes both system hooks.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Interlocked.Increment(ref _copyRequestId);

        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    // RU: Сигнатура callback должна совпадать с ABI низкоуровневого хука Win32.
    // EN: The callback signature must match the Win32 low-level hook ABI.
    private delegate IntPtr HookProcedure(int code, IntPtr wParam, IntPtr lParam);

    // RU: Структура содержит виртуальную клавишу и служебные поля события клавиатуры.
    // EN: This structure carries the virtual key and metadata for a keyboard event.
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardLowLevelHookData
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, HookProcedure callback, IntPtr moduleHandle, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hookHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hookHandle, int code, IntPtr wParam, IntPtr lParam);
}
