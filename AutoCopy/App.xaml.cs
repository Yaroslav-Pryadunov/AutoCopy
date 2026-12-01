using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace AutoCopy
{
    /// <summary>
    /// RU: Точка входа WinUI-приложения; создаёт главное окно при запуске.
    /// EN: The WinUI application entry point; creates the main window when launched.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;

        internal LocalizationService Localization { get; }

        /// <summary>
        /// RU: Возвращает созданное главное окно и явно сообщает об ошибке, если запуск ещё не завершился.
        /// EN: Returns the created main window and explicitly fails if application startup has not created it yet.
        /// </summary>
        internal Window MainWindow => _window ?? throw new InvalidOperationException("The main window has not been created.");

        /// <summary>
        /// RU: Инициализирует единственный объект приложения и сгенерированные ресурсы XAML.
        /// EN: Initializes the singleton application object and its generated XAML resources.
        /// </summary>
        public App()
        {
            InitializeComponent();
            Localization = new LocalizationService(System.IO.Path.Combine(AppContext.BaseDirectory, "Langs"));
        }

        /// <summary>
        /// RU: Создаёт главное окно один раз при запуске и активирует его.
        /// EN: Creates the main window on launch and activates it.
        /// </summary>
        /// <param name="args">RU: Параметры запуска приложения. EN: Application launch details.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            _window = new MainWindow();
            _window.Activate();
        }
    }
}
