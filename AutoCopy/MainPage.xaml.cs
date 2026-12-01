using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using Windows.System;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace AutoCopy
{
    /// <summary>
    /// The main content page displayed inside the application window.
    /// Add your UI logic, event handlers, and data binding here.
    /// </summary>
    public sealed partial class MainPage : Page
    {
        private static readonly string SettingsDirectoryPath =
            System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("LOCALAPPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoCopy");
        private static readonly string SettingsFilePath =
            System.IO.Path.Combine(SettingsDirectoryPath, "settings.json");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private bool _isInitializingSettings = true;
        private readonly HashSet<ExceptionEntry> _observedExceptions = [];
        private readonly DispatcherTimer _processCheckTimer;
        private readonly DispatcherTimer _copyToastTimer;
        private CopyToastWindow? _copyToastWindow;
        private readonly MediaPlayer _copySoundPlayer = new()
        {
            Source = MediaSource.CreateFromUri(new Uri("ms-appx:///Assets/click.mp3"))
        };
        private SelectionCopyMonitor? _selectionCopyMonitor;
        private bool _isChangingSelectionCopyToggle;
        private bool _isProcessCheckRunning;
        private bool _settingsCanBeSaved = true;
        private bool _createSettingsFile;
        private string? _settingsLoadError;

        public ObservableCollection<ExceptionEntry> Exceptions { get; } = [];

        public MainPage()
        {
            InitializeComponent();
            Exceptions.CollectionChanged += Exceptions_CollectionChanged;
            LoadSettings();

            _processCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _processCheckTimer.Tick += ProcessCheckTimer_Tick;
            _copyToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _copyToastTimer.Tick += CopyToastTimer_Tick;
            Loaded += MainPage_Loaded;
            Unloaded += MainPage_Unloaded;
        }

        private async void ProcessCheckTimer_Tick(object? sender, object e)
        {
            await RefreshProcessStatusesAsync();
        }

        private void MainPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _processCheckTimer.Stop();
            _copyToastTimer.Stop();
            CloseCopyToast();
            _selectionCopyMonitor?.Dispose();
            _selectionCopyMonitor = null;
        }

        private void CopyToastTimer_Tick(object? sender, object e)
        {
            _copyToastTimer.Stop();
            CloseCopyToast();
        }

        private void CloseCopyToast()
        {
            if (_copyToastWindow is null)
            {
                return;
            }

            _copyToastWindow.CloseToast();
            _copyToastWindow = null;
        }

        private async void SelectionCopyToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isInitializingSettings || _isChangingSelectionCopyToggle)
            {
                return;
            }

            try
            {
                UpdateSelectionCopyMonitor(SelectionCopyToggle.IsOn);
            }
            catch (Win32Exception exception)
            {
                _isChangingSelectionCopyToggle = true;
                SelectionCopyToggle.IsOn = false;
                _isChangingSelectionCopyToggle = false;
                await ShowSettingsErrorAsync($"Не удалось включить отслеживание выделения: {exception.Message}");
            }

            await SaveSettingsAsync();
        }

        private void UpdateSelectionCopyMonitor(bool enabled)
        {
            if (enabled && _selectionCopyMonitor is null)
            {
                _selectionCopyMonitor = new SelectionCopyMonitor(DispatcherQueue);
                _selectionCopyMonitor.CopyFailed += SelectionCopyMonitor_CopyFailed;
                _selectionCopyMonitor.CopyCompleted += SelectionCopyMonitor_CopyCompleted;
            }
            else if (!enabled && _selectionCopyMonitor is not null)
            {
                _selectionCopyMonitor.CopyFailed -= SelectionCopyMonitor_CopyFailed;
                _selectionCopyMonitor.CopyCompleted -= SelectionCopyMonitor_CopyCompleted;
                _selectionCopyMonitor.Dispose();
                _selectionCopyMonitor = null;
            }
        }

        private async void SelectionCopyMonitor_CopyFailed(string message)
        {
            await ShowSettingsErrorAsync(message);
        }

        private async void SelectionCopyMonitor_CopyCompleted()
        {
            if (SoundToggle.IsOn)
            {
                _copySoundPlayer.Pause();
                _copySoundPlayer.Position = TimeSpan.Zero;
                _copySoundPlayer.Play();
            }

            if (BubbleToggle.IsOn)
            {
                try
                {
                    CloseCopyToast();
                    _copyToastWindow = new CopyToastWindow();
                    _copyToastWindow.ShowAtCursor();
                    _copyToastTimer.Stop();
                    _copyToastTimer.Start();
                }
                catch (Win32Exception exception)
                {
                    await ShowSettingsErrorAsync($"Не удалось показать всплывающую подсказку: {exception.Message}");
                }
            }
        }

        private async Task RefreshProcessStatusesAsync()
        {
            if (_isProcessCheckRunning)
            {
                return;
            }

            _isProcessCheckRunning = true;
            try
            {
                var runningPaths = await Task.Run(GetRunningExecutablePaths);
                foreach (var exception in Exceptions)
                {
                    exception.IsActive = TryNormalizePath(exception.Path, out var path) && runningPaths.Contains(path);
                }
            }
            finally
            {
                _isProcessCheckRunning = false;
            }
        }

        private static HashSet<string> GetRunningExecutablePaths()
        {
            var runningPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    var executablePath = TryGetExecutablePath(process.Id);
                    if (executablePath is not null && TryNormalizePath(executablePath, out var normalizedPath))
                    {
                        runningPaths.Add(normalizedPath);
                    }
                }
            }

            return runningPaths;
        }

        private static string? TryGetExecutablePath(int processId)
        {
            using var processHandle = OpenProcess(0x1000, false, (uint)processId);
            if (processHandle.IsInvalid)
            {
                return null;
            }

            var pathBuffer = new StringBuilder(32768);
            var pathLength = (uint)pathBuffer.Capacity;
            return QueryFullProcessImageName(processHandle, 0, pathBuffer, ref pathLength)
                ? pathBuffer.ToString()
                : null;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(
            SafeProcessHandle processHandle,
            uint flags,
            StringBuilder executablePath,
            ref uint pathLength);

        private static bool TryNormalizePath(string path, out string normalizedPath)
        {
            try
            {
                normalizedPath = System.IO.Path.GetFullPath(path);
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                normalizedPath = string.Empty;
                return false;
            }
        }

        private async void Exceptions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            var currentExceptions = Exceptions.ToHashSet();
            foreach (var removedException in _observedExceptions.Except(currentExceptions).ToArray())
            {
                removedException.PropertyChanged -= ExceptionEntry_PropertyChanged;
                _observedExceptions.Remove(removedException);
            }

            foreach (var addedException in currentExceptions.Except(_observedExceptions))
            {
                addedException.PropertyChanged += ExceptionEntry_PropertyChanged;
                _observedExceptions.Add(addedException);
            }

            if (!_isInitializingSettings)
            {
                await RefreshProcessStatusesAsync();
                await SaveSettingsAsync();
            }
        }

        private async void ExceptionEntry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_isInitializingSettings && e.PropertyName is nameof(ExceptionEntry.Name) or nameof(ExceptionEntry.Path))
            {
                await SaveSettingsAsync();
            }
        }

        private async void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            _processCheckTimer.Start();
            await RefreshProcessStatusesAsync();
            if (SelectionCopyToggle.IsOn)
            {
                try
                {
                    UpdateSelectionCopyMonitor(true);
                }
                catch (Win32Exception exception)
                {
                    _isChangingSelectionCopyToggle = true;
                    SelectionCopyToggle.IsOn = false;
                    _isChangingSelectionCopyToggle = false;
                    await ShowSettingsErrorAsync($"Не удалось включить отслеживание выделения: {exception.Message}");
                    await SaveSettingsAsync();
                }
            }

            if (_settingsLoadError is not null)
            {
                await ShowSettingsErrorAsync(_settingsLoadError);
            }
            else if (_createSettingsFile)
            {
                await SaveSettingsAsync();
            }
        }

        private void LoadSettings()
        {
            AppSettings settings;
            if (!System.IO.File.Exists(SettingsFilePath))
            {
                settings = new AppSettings();
                _createSettingsFile = true;
            }
            else
            {
                try
                {
                    var json = System.IO.File.ReadAllText(SettingsFilePath);
                    settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                        ?? throw new JsonException("Файл настроек содержит пустое значение.");
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    settings = new AppSettings();
                    _settingsCanBeSaved = false;
                    _settingsLoadError = $"Не удалось загрузить файл настроек: {exception.Message}";
                }
            }

            AutostartToggle.IsOn = settings.Autostart;
            SoundToggle.IsOn = settings.Sound;
            BubbleToggle.IsOn = settings.Bubble;
            SelectionCopyToggle.IsOn = settings.CopySelection;
            Exceptions.Clear();
            foreach (var exclusion in settings.Exclusions ?? [])
            {
                Exceptions.Add(new ExceptionEntry(exclusion.Path, exclusion.Name));
            }

            _isInitializingSettings = false;
        }

        private async void SettingsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isInitializingSettings)
            {
                await SaveSettingsAsync();
            }
        }

        private async Task SaveSettingsAsync()
        {
            if (!_settingsCanBeSaved)
            {
                await ShowSettingsErrorAsync(_settingsLoadError ?? "Сохранение настроек невозможно.");
                return;
            }

            var settings = new AppSettings
            {
                Autostart = AutostartToggle.IsOn,
                Sound = SoundToggle.IsOn,
                Bubble = BubbleToggle.IsOn,
                CopySelection = SelectionCopyToggle.IsOn,
                Exclusions = Exceptions.Select(entry => new ExclusionSetting
                {
                    Name = entry.Name,
                    Path = entry.Path
                }).ToList()
            };

            try
            {
                System.IO.Directory.CreateDirectory(SettingsDirectoryPath);
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                await System.IO.File.WriteAllTextAsync(SettingsFilePath, json);
                _createSettingsFile = false;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                await ShowSettingsErrorAsync($"Не удалось сохранить файл настроек «{SettingsFilePath}»: {exception.Message}");
            }
        }

        private async Task ShowSettingsErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = "Ошибка настроек",
                Content = message,
                CloseButtonText = "ОК",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }

        private async void AddException_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                WinRT.Interop.WindowNative.GetWindowHandle(((App)Application.Current).MainWindow));

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            var entry = new ExceptionEntry(file.Path);
            Exceptions.Add(entry);
            ExceptionsList.SelectedItem = entry;
        }

        private void DeleteException_Click(object sender, RoutedEventArgs e)
        {
            if (ExceptionsList.SelectedItem is ExceptionEntry selectedException)
            {
                Exceptions.Remove(selectedException);
            }
        }

        private void ExceptionsList_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.F2 || ExceptionsList.SelectedItem is not ExceptionEntry)
            {
                return;
            }

            if (ExceptionsList.ContainerFromItem(ExceptionsList.SelectedItem) is ListViewItem itemContainer &&
                FindVisualChild<Grid>(itemContainer) is Grid itemGrid)
            {
                BeginEdit(itemGrid);
                e.Handled = true;
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match)
                {
                    return match;
                }

                var descendant = FindVisualChild<T>(child);
                if (descendant is not null)
                {
                    return descendant;
                }
            }

            return null;
        }

        private void ExceptionItem_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Grid itemGrid)
            {
                itemGrid.Children.OfType<Button>().First().Visibility = Visibility.Visible;
            }
        }

        private void ExceptionItem_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Grid itemGrid)
            {
                itemGrid.Children.OfType<Button>().First().Visibility = Visibility.Collapsed;
            }
        }

        private void EditException_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && VisualTreeHelper.GetParent(button) is Grid itemGrid)
            {
                BeginEdit(itemGrid);
            }
        }

        private void ExceptionName_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (sender is TextBlock name && VisualTreeHelper.GetParent(name) is Grid itemGrid)
            {
                BeginEdit(itemGrid);
                e.Handled = true;
            }
        }

        private void BeginEdit(Grid itemGrid)
        {
            if (itemGrid.DataContext is not ExceptionEntry exception)
            {
                return;
            }

            var name = itemGrid.Children.OfType<TextBlock>().First(child => Equals(child.Tag, "ExceptionName"));
            var editor = itemGrid.Children.OfType<TextBox>().First();
            ExceptionsList.SelectedItem = exception;
            editor.Text = exception.Name;
            name.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            editor.Focus(FocusState.Programmatic);
            editor.SelectAll();
        }

        private void ExceptionEditor_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (sender is not TextBox editor || VisualTreeHelper.GetParent(editor) is not Grid itemGrid)
            {
                return;
            }

            if (e.Key == VirtualKey.Enter)
            {
                var newName = editor.Text.Trim();
                if (!string.IsNullOrWhiteSpace(newName) && ExceptionsList.SelectedItem is ExceptionEntry selectedException)
                {
                    Exceptions[ExceptionsList.SelectedIndex] = new ExceptionEntry(
                        selectedException.Path,
                        newName);
                }

                CloseEditor(itemGrid);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                CloseEditor(itemGrid);
                e.Handled = true;
            }
        }

        private static void CloseEditor(Grid itemGrid)
        {
            itemGrid.Children.OfType<TextBlock>().First(child => Equals(child.Tag, "ExceptionName")).Visibility = Visibility.Visible;
            itemGrid.Children.OfType<TextBox>().First().Visibility = Visibility.Collapsed;
        }
    }

    public sealed class ExceptionEntry : INotifyPropertyChanged
    {
        private string _name;
        private string _path;
        private bool _isActive;

        public ExceptionEntry(string path, string? name = null)
        {
            _path = path;
            _name = name ?? System.IO.Path.GetFileNameWithoutExtension(path);
        }

        public string Name
        {
            get => _name;
            set
            {
                if (_name == value)
                {
                    return;
                }

                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public string Path
        {
            get => _path;
            set
            {
                if (_path == value)
                {
                    return;
                }

                _path = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Path)));
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive == value)
                {
                    return;
                }

                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusIndicator)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlowVisibility)));
            }
        }

        public string StatusIndicator => IsActive ? "🟢" : "⚪";
        public Visibility GlowVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class AppSettings
    {
        public bool Autostart { get; set; } = true;
        public bool Sound { get; set; } = true;
        public bool Bubble { get; set; } = true;
        public bool CopySelection { get; set; }
        public List<ExclusionSetting> Exclusions { get; set; } = [];
    }

    public sealed class ExclusionSetting
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
    }
}
