using Microsoft.UI.Dispatching;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Windows.ApplicationModel.DataTransfer;

namespace AutoCopy;

internal sealed class SelectionCopyMonitor : IDisposable
{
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
    private readonly HookProcedure _keyboardProcedure;
    private readonly HookProcedure _mouseProcedure;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private int _copyRequestId;
    private bool _selectAllShortcutPressed;
    private volatile bool _isDisposed;

    public SelectionCopyMonitor(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue;
        _keyboardProcedure = KeyboardHookCallback;
        _mouseProcedure = MouseHookCallback;

        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProcedure, IntPtr.Zero, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось установить клавиатурный хук.");
        }

        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProcedure, IntPtr.Zero, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(error, "Не удалось установить хук мыши.");
        }
    }

    public event Action<string>? CopyFailed;
    public event Action? CopyCompleted;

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

    private IntPtr MouseHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == HcAction && wParam.ToInt32() == WmLButtonUp)
        {
            ScheduleSelectionCopy();
        }

        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void ScheduleSelectionCopy()
    {
        var requestId = Interlocked.Increment(ref _copyRequestId);
        _ = CopySelectionAfterDelayAsync(requestId);
    }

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
                CopyFailed?.Invoke($"Не удалось поместить выделенный текст в буфер обмена: {exception.Message}");
            }
        });
    }

    private static bool IsShiftPressed() =>
        GetAsyncKeyState(VkShift) < 0 || GetAsyncKeyState(VkLeftShift) < 0 || GetAsyncKeyState(VkRightShift) < 0;

    private static bool IsControlPressed() =>
        GetAsyncKeyState(VkControl) < 0 || GetAsyncKeyState(VkLeftControl) < 0 || GetAsyncKeyState(VkRightControl) < 0;

    private static string? GetFocusedSelectionText()
    {
        try
        {
            var focusedElement = AutomationElement.FocusedElement;
            if (focusedElement is null || focusedElement.Current.ProcessId == Environment.ProcessId || focusedElement.Current.IsPassword)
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

    private delegate IntPtr HookProcedure(int code, IntPtr wParam, IntPtr lParam);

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
