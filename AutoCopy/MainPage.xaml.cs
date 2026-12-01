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
    /// RU: Главная страница настроек: связывает элементы интерфейса с настройками, списком исключений и функциями копирования.
    /// EN: The main settings page, connecting the UI to persisted preferences, exclusions, and selection-copy features.
    /// </summary>
    public sealed partial class MainPage : Page
    {
        // RU: Храним настройки в профиле текущего пользователя, не требуя прав администратора.
        // EN: Store preferences in the current user's local profile without requiring administrator access.
        private static readonly string SettingsDirectoryPath =
            System.IO.Path.Combine(
                Environment.GetEnvironmentVariable("LOCALAPPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoCopy");
        private static readonly string SettingsFilePath =
            System.IO.Path.Combine(SettingsDirectoryPath, "settings.json");
        // RU: Форматирование с отступами упрощает ручную диагностику JSON-файла.
        // EN: Indented JSON is easier to inspect and diagnose manually.
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private bool _isInitializingSettings = true;
        private readonly HashSet<ExceptionEntry> _observedExceptions = [];
        private HashSet<string> _excludedExecutablePaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly LocalizationService _localization;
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
        private int? _windowPositionX;
        private int? _windowPositionY;
        private string? _settingsLoadError;

        public ObservableCollection<ExceptionEntry> Exceptions { get; } = [];

        internal (int X, int Y)? SavedWindowPosition =>
            _windowPositionX is int x && _windowPositionY is int y ? (x, y) : null;

        internal async Task SaveWindowPositionAsync(int x, int y)
        {
            _windowPositionX = x;
            _windowPositionY = y;
            await SaveSettingsAsync();
        }

        /// <summary>
        /// RU: Инициализирует страницу, загружает настройки и подключает таймеры и обработчики жизненного цикла.
        /// EN: Initializes the page, loads preferences, and wires its timers and lifecycle handlers.
        /// </summary>
        public MainPage()
        {
            InitializeComponent();
            _localization = ((App)Application.Current).Localization;
            LanguageSelector.ItemsSource = _localization.Languages;
            LanguageSelector.DisplayMemberPath = nameof(LanguageOption.DisplayName);
            LanguageSelector.SelectedValuePath = nameof(LanguageOption.Locale);
            Exceptions.CollectionChanged += Exceptions_CollectionChanged;
            LoadSettings();

            _processCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _processCheckTimer.Tick += ProcessCheckTimer_Tick;
            _copyToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _copyToastTimer.Tick += CopyToastTimer_Tick;
            Loaded += MainPage_Loaded;
            Unloaded += MainPage_Unloaded;
        }

        /// <summary>
        /// RU: Обновляет индикаторы процессов по периодическому таймеру.
        /// EN: Refreshes process status indicators on each timer tick.
        /// </summary>
        private async void ProcessCheckTimer_Tick(object? sender, object e)
        {
            await RefreshProcessStatusesAsync();
        }

        /// <summary>
        /// RU: Останавливает фоновые задачи и освобождает глобальные хуки при выгрузке страницы.
        /// EN: Stops background timers and releases global hooks when the page is unloaded.
        /// </summary>
        private void MainPage_Unloaded(object sender, RoutedEventArgs e) => Shutdown();

        internal void Shutdown()
        {
            _processCheckTimer.Stop();
            _copyToastTimer.Stop();
            CloseCopyToast();
            _selectionCopyMonitor?.Dispose();
            _selectionCopyMonitor = null;
        }

        /// <summary>
        /// RU: Закрывает уведомление после установленного времени показа.
        /// EN: Closes the toast when its display interval elapses.
        /// </summary>
        private void CopyToastTimer_Tick(object? sender, object e)
        {
            _copyToastTimer.Stop();
            CloseCopyToast();
        }

        /// <summary>
        /// RU: Закрывает окно подсказки полностью, чтобы оно не оставалось скрытым в фоне.
        /// EN: Closes the toast window completely so it cannot remain hidden in the background.
        /// </summary>
        private void CloseCopyToast()
        {
            if (_copyToastWindow is null)
            {
                return;
            }

            _copyToastWindow.CloseToast();
            _copyToastWindow = null;
        }

        private async void LanguageSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingSettings || LanguageSelector.SelectedValue is not string locale)
            {
                return;
            }

            _localization.SetLanguage(locale);
            ApplyLocalization();
            await SaveSettingsAsync();
        }

        private void ApplyLocalization()
        {
            LanguageTitleText.Text = _localization.GetString("Settings.Lang.Title");
            LanguageDescriptionText.Text = _localization.GetString("Settings.Lang.Description");
            AutostartTitleText.Text = _localization.GetString("Settings.Autostart.Title");
            AutostartDescriptionText.Text = _localization.GetString("Settings.Autostart.Description");
            SoundTitleText.Text = _localization.GetString("Settings.Sound.Title");
            SoundDescriptionText.Text = _localization.GetString("Settings.Sound.Description");
            BubbleTitleText.Text = _localization.GetString("Settings.Bubble.Title");
            BubbleDescriptionText.Text = _localization.GetString("Settings.Bubble.Description");
            SelectionCopyTitleText.Text = _localization.GetString("Settings.CopySelection.Title");
            SelectionCopyDescriptionText.Text = _localization.GetString("Settings.CopySelection.Description");
            ExceptionsTitleText.Text = _localization.GetString("Exceptions.Title");
            AddExceptionText.Text = _localization.GetString("Exceptions.Add");
            RemoveExceptionText.Text = _localization.GetString("Exceptions.Remove");
        }

        /// <summary>
        /// RU: Включает или выключает монитор выделения; при ошибке установки хука возвращает переключатель в выключенное состояние.
        /// EN: Enables or disables selection monitoring; if hook installation fails, resets the toggle to off.
        /// </summary>
        private async void SelectionCopyToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isInitializingSettings || _isChangingSelectionCopyToggle)
            {
                return;
            }

            await SetAutomaticCopyEnabledAsync(SelectionCopyToggle.IsOn, false);
        }

        /// <summary>
        /// RU: Переключает автокопирование по глобальному хоткею и показывает подтверждение у текущего положения мыши.
        /// EN: Toggles automatic copying from the global hotkey and shows confirmation at the current cursor position.
        /// </summary>
        public Task ToggleAutomaticCopyFromHotkeyAsync() =>
            SetAutomaticCopyEnabledAsync(!SelectionCopyToggle.IsOn, true);

        private async Task SetAutomaticCopyEnabledAsync(bool enabled, bool showStateToast)
        {
            SetSelectionCopyToggle(enabled);
            try
            {
                UpdateSelectionCopyMonitor(enabled);
            }
            catch (Win32Exception exception)
            {
                SetSelectionCopyToggle(false);
                await ShowSettingsErrorAsync(_localization.GetString("Errors.SelectionMonitorStart", exception.Message));
                await SaveSettingsAsync();
                return;
            }

            if (showStateToast)
            {
                var toastKey = enabled ? "Toast.Enabled" : "Toast.Disabled";
                await ShowToastAsync(_localization.GetString(toastKey));
            }

            await SaveSettingsAsync();
        }

        private void SetSelectionCopyToggle(bool isOn)
        {
            _isChangingSelectionCopyToggle = true;
            try
            {
                SelectionCopyToggle.IsOn = isOn;
            }
            finally
            {
                _isChangingSelectionCopyToggle = false;
            }
        }

        /// <summary>
        /// RU: Создаёт монитор глобальных ввода-событий при включении функции и снимает хуки при выключении.
        /// EN: Installs the global input monitor when enabled and unhooks it when the feature is disabled.
        /// </summary>
        private void UpdateSelectionCopyMonitor(bool enabled)
        {
            if (enabled && _selectionCopyMonitor is null)
            {
                _selectionCopyMonitor = new SelectionCopyMonitor(DispatcherQueue, _localization, IsExcludedProcess);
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

        /// <summary>
        /// RU: Передаёт ошибку записи в буфер обмена в стандартный диалог приложения.
        /// EN: Routes clipboard-copy failures to the application's standard error dialog.
        /// </summary>
        private async void SelectionCopyMonitor_CopyFailed(string message)
        {
            await ShowSettingsErrorAsync(message);
        }

        /// <summary>
        /// RU: Выполняет дополнительные действия после копирования: звук и необязательную подсказку у курсора.
        /// EN: Runs post-copy feedback: an optional sound and a toast positioned near the cursor.
        /// </summary>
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
                await ShowToastAsync(_localization.GetString("Toast.Copied"));
            }
        }

        private async Task ShowToastAsync(string text)
        {
            try
            {
                CloseCopyToast();
                _copyToastWindow = new CopyToastWindow(_localization, text);
                _copyToastWindow.ShowAtCursor();
                _copyToastTimer.Stop();
                _copyToastTimer.Start();
            }
            catch (Win32Exception exception)
            {
                await ShowSettingsErrorAsync(_localization.GetString("Errors.ToastShow", exception.Message));
            }
        }

        /// <summary>
        /// RU: Сверяет пути исключений с запущенными процессами; флаг предотвращает параллельные проверки.
        /// EN: Matches exclusion paths against running processes; the guard prevents overlapping scans.
        /// </summary>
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

        /// <summary>
        /// RU: Собирает нормализованные пути исполняемых файлов; сравнение без учёта регистра соответствует Windows.
        /// EN: Collects normalized executable paths using case-insensitive comparison, as expected on Windows.
        /// </summary>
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

        /// <summary>
        /// RU: Получает полный путь процесса через ограниченный дескриптор, не открывая его для изменения.
        /// EN: Reads a process image path through a limited-information handle without requesting write access.
        /// </summary>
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

        /// <summary>
        /// RU: Приводит путь к абсолютному виду; некорректный путь возвращает false, а не прерывает общий обход.
        /// EN: Converts a path to an absolute form; invalid paths return false instead of aborting the whole scan.
        /// </summary>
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

        private bool IsExcludedProcess(int processId)
        {
            var excludedPaths = Volatile.Read(ref _excludedExecutablePaths);
            var executablePath = TryGetExecutablePath(processId);
            return executablePath is not null &&
                TryNormalizePath(executablePath, out var normalizedPath) &&
                excludedPaths.Contains(normalizedPath);
        }

        private void UpdateExcludedExecutablePaths()
        {
            var excludedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var exception in Exceptions)
            {
                if (TryNormalizePath(exception.Path, out var normalizedPath))
                {
                    excludedPaths.Add(normalizedPath);
                }
            }

            Volatile.Write(ref _excludedExecutablePaths, excludedPaths);
        }

        /// <summary>
        /// RU: Подписывается на изменения добавленных моделей и отписывается от удалённых, затем обновляет статусы и файл настроек.
        /// EN: Subscribes to added models and unsubscribes removed ones, then refreshes statuses and persists the collection.
        /// </summary>
        private async void Exceptions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateExcludedExecutablePaths();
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

        /// <summary>
        /// RU: Сохраняет изменения пользовательского имени или пути; статус активности в файл настроек не записывается.
        /// EN: Persists user-edited names and paths; the transient active-process status is not stored.
        /// </summary>
        private async void ExceptionEntry_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ExceptionEntry.Path))
            {
                UpdateExcludedExecutablePaths();
            }

            if (!_isInitializingSettings && e.PropertyName is nameof(ExceptionEntry.Name) or nameof(ExceptionEntry.Path))
            {
                await SaveSettingsAsync();
            }
        }

        /// <summary>
        /// RU: Запускает первичную проверку процессов и восстанавливает включённые функции из настроек.
        /// EN: Starts the initial process scan and restores enabled features from persisted settings.
        /// </summary>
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
                    await ShowSettingsErrorAsync(_localization.GetString("Errors.SelectionMonitorStart", exception.Message));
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

            if (((App)Application.Current).MainWindow is MainWindow mainWindow &&
                mainWindow.HotkeyRegistrationError is { } hotkeyError)
            {
                mainWindow.HotkeyRegistrationError = null;
                await ShowSettingsErrorAsync(_localization.GetString("Errors.HotkeyRegister", hotkeyError.Message));
            }
        }

        /// <summary>
        /// RU: Загружает JSON настроек; при ошибке показывает значения по умолчанию и запрещает перезапись повреждённого файла.
        /// EN: Loads JSON preferences; on failure it uses defaults and prevents overwriting the unreadable file.
        /// </summary>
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
                        ?? throw new JsonException(_localization.GetString("Errors.SettingsEmpty"));
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    settings = new AppSettings();
                    _settingsCanBeSaved = false;
                    _settingsLoadError = _localization.GetString("Errors.SettingsLoad", exception.Message);
                }
            }

            _windowPositionX = settings.WindowPositionX;
            _windowPositionY = settings.WindowPositionY;
            _localization.SetLanguage(settings.Language);
            LanguageSelector.SelectedValue = _localization.CurrentLocale;
            ApplyLocalization();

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

        /// <summary>
        /// RU: Сохраняет изменения обычных настроек, игнорируя события, вызванные первоначальной загрузкой.
        /// EN: Persists ordinary setting changes while ignoring events raised during initial loading.
        /// </summary>
        private async void SettingsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isInitializingSettings)
            {
                await SaveSettingsAsync();
            }
        }

        /// <summary>
        /// RU: Сохраняет текущие значения переключателей и исключений в settings.json.
        /// EN: Persists the current toggle values and exclusions to settings.json.
        /// </summary>
        private async Task SaveSettingsAsync()
        {
            if (!_settingsCanBeSaved)
            {
                await ShowSettingsErrorAsync(_settingsLoadError ?? _localization.GetString("Errors.SettingsCannotSave"));
                return;
            }

            var settings = new AppSettings
            {
                Language = _localization.CurrentLocale,
                Autostart = AutostartToggle.IsOn,
                Sound = SoundToggle.IsOn,
                Bubble = BubbleToggle.IsOn,
                CopySelection = SelectionCopyToggle.IsOn,
                WindowPositionX = _windowPositionX,
                WindowPositionY = _windowPositionY,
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
                await ShowSettingsErrorAsync(_localization.GetString("Errors.SettingsSave", SettingsFilePath, exception.Message));
            }
        }

        /// <summary>
        /// RU: Показывает ошибку в диалоге, привязанном к корню текущей страницы WinUI.
        /// EN: Displays an error in a dialog attached to this page's WinUI root.
        /// </summary>
        private async Task ShowSettingsErrorAsync(string message)
        {
            var dialog = new ContentDialog
            {
                Title = _localization.GetString("Dialog.SettingsError.Title"),
                Content = message,
                CloseButtonText = _localization.GetString("Dialog.Common.Ok"),
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }

        /// <summary>
        /// RU: Открывает системный выбор EXE-файла и добавляет выбранное приложение в исключения.
        /// EN: Opens the system picker for an EXE file and adds the selected application to exclusions.
        /// </summary>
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

        /// <summary>
        /// RU: Удаляет только выбранную запись; изменение ObservableCollection запускает обновление и сохранение.
        /// EN: Removes only the selected entry; ObservableCollection change handling refreshes and persists it.
        /// </summary>
        private void DeleteException_Click(object sender, RoutedEventArgs e)
        {
            if (ExceptionsList.SelectedItem is ExceptionEntry selectedException)
            {
                Exceptions.Remove(selectedException);
            }
        }

        /// <summary>
        /// RU: Разрешает начать переименование выбранного исключения клавишей F2.
        /// EN: Allows the selected exclusion to enter rename mode with F2.
        /// </summary>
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

        /// <summary>
        /// RU: Рекурсивно ищет первый визуальный дочерний элемент нужного типа для управления шаблоном списка.
        /// EN: Recursively finds the first visual descendant of a type, allowing the list item template to be controlled.
        /// </summary>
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

        /// <summary>
        /// RU: Показывает кнопку редактирования только пока указатель находится над строкой исключения.
        /// EN: Shows the edit button only while the pointer is over an exclusion row.
        /// </summary>
        private void ExceptionItem_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Grid itemGrid)
            {
                var editButton = itemGrid.Children.OfType<Button>().First();
                ToolTipService.SetToolTip(editButton, _localization.GetString("Exceptions.Edit"));
                editButton.Visibility = Visibility.Visible;
            }
        }

        private void ExceptionItem_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Grid itemGrid)
            {
                itemGrid.Children.OfType<Button>().First().Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// RU: Переводит строку, содержащую нажатую кнопку редактирования, в режим переименования.
        /// EN: Enters rename mode for the row containing the clicked edit button.
        /// </summary>
        private void EditException_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && VisualTreeHelper.GetParent(button) is Grid itemGrid)
            {
                BeginEdit(itemGrid);
            }
        }

        /// <summary>
        /// RU: Поддерживает двойной щелчок по имени как альтернативный способ начать редактирование.
        /// EN: Supports double-clicking the displayed name as an alternative way to begin editing.
        /// </summary>
        private void ExceptionName_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (sender is TextBlock name && VisualTreeHelper.GetParent(name) is Grid itemGrid)
            {
                BeginEdit(itemGrid);
                e.Handled = true;
            }
        }

        /// <summary>
        /// RU: Переключает строку исключения из режима отображения в редактирование и выделяет текущее имя.
        /// EN: Switches an exclusion row into edit mode and selects its current name for quick replacement.
        /// </summary>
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

        /// <summary>
        /// RU: Enter сохраняет непустое имя, Escape отменяет редактирование без изменения модели.
        /// EN: Enter saves a non-empty name; Escape exits edit mode without changing the model.
        /// </summary>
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

        /// <summary>
        /// RU: Возвращает строку к обычному отображению, не изменяя модель.
        /// EN: Restores the row's display state without modifying its model.
        /// </summary>
        private static void CloseEditor(Grid itemGrid)
        {
            itemGrid.Children.OfType<TextBlock>().First(child => Equals(child.Tag, "ExceptionName")).Visibility = Visibility.Visible;
            itemGrid.Children.OfType<TextBox>().First().Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// RU: Модель исключения с уведомлениями для привязок UI и сохранения изменений.
    /// EN: An exclusion model that notifies UI bindings and persistence when its properties change.
    /// </summary>
    public sealed class ExceptionEntry : INotifyPropertyChanged
    {
        // RU: Имя и путь сохраняются; IsActive вычисляется во время работы и остаётся только UI-состоянием.
        // EN: Name and path are persisted; IsActive is calculated at runtime and remains presentation state.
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

        // RU: Эти свойства производны от IsActive и используются шаблоном списка для индикатора и свечения.
        // EN: These derived properties drive the status indicator and glow in the list item template.
        public string StatusIndicator => IsActive ? "🟢" : "⚪";
        public Visibility GlowVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// RU: DTO настроек приложения, сериализуемый в JSON.
    /// EN: Data-transfer object for application preferences, serialized to JSON.
    /// </summary>
    public sealed class AppSettings
    {
        public string Language { get; set; } = LocalizationService.DefaultLocale;
        public bool Autostart { get; set; } = true;
        public bool Sound { get; set; } = true;
        public bool Bubble { get; set; } = true;
        public bool CopySelection { get; set; }
        public int? WindowPositionX { get; set; }
        public int? WindowPositionY { get; set; }
        public List<ExclusionSetting> Exclusions { get; set; } = [];
    }

    /// <summary>
    /// RU: Сериализуемое представление исключения: отображаемое имя и полный путь к приложению.
    /// EN: Serializable exclusion record containing its display name and application path.
    /// </summary>
    public sealed class ExclusionSetting
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
    }
}
