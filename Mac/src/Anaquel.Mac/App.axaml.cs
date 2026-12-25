using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.Platform;

namespace Anaquel.Mac;

public sealed class App : Application
{
    internal static MacSingleInstanceService? InstanceService { get; set; }
    private bool _quitApplication;
    private bool _quitRequestInProgress;
    private DateTime _quitRequestStarted;
    private Window? _notificationStatusWindow;

    public override void Initialize()
    {
        MacAppLog.Info("Avalonia: cargando App.axaml.");
        AvaloniaXamlLoader.Load(this);
        if (OperatingSystem.IsMacOS()) ConfigureNativeApplicationMenu();
        MacAppLog.Info("Avalonia: App.axaml cargado.");
    }

    private void ConfigureNativeApplicationMenu()
    {
        var nativeAppMenu = NativeMenu.GetMenu(this) ?? new NativeMenu();
        nativeAppMenu.Items.Clear();

        var about = new NativeMenuItem { Header = "Acerca de Scrinium…" };
        about.Click += async (_, _) => await ShowAboutAsync();
        nativeAppMenu.Items.Add(about);
        nativeAppMenu.Items.Add(new NativeMenuItemSeparator());

        var notificationStatus = new NativeMenuItem { Header = "Estado de notificaciones…" };
        notificationStatus.Click += async (_, _) => await ShowNotificationStatusAsync();
        nativeAppMenu.Items.Add(notificationStatus);

        var preferences = new NativeMenuItem { Header = "Ajustes…", Gesture = ParseNativeGesture("Meta+OemComma") };
        preferences.Click += (_, _) =>
        {
            if (RevealMainWindow() is { } owner)
                owner.OpenGeneralSettingsFromNativeMenu();
        };
        nativeAppMenu.Items.Add(preferences);

        var hide = new NativeMenuItem { Header = "Ocultar Scrinium", Gesture = ParseNativeGesture("Meta+H") };
        hide.Click += (_, _) =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow owner })
                owner.Hide();
        };
        nativeAppMenu.Items.Add(new NativeMenuItemSeparator());
        nativeAppMenu.Items.Add(hide);

        var quit = new NativeMenuItem { Header = "Salir de Scrinium", Gesture = ParseNativeGesture("Meta+Q") };
        quit.Click += async (_, _) => await RequestQuitAsync(userInitiated: true);
        nativeAppMenu.Items.Add(new NativeMenuItemSeparator());
        nativeAppMenu.Items.Add(quit);
        NativeMenu.SetMenu(this, nativeAppMenu);
    }

    private async Task ShowNotificationStatusAsync()
    {
        RevealMainWindow();
        if (_notificationStatusWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var status = await MacNotificationService.GetAuthorizationStatusAsync();
        var statusText = new TextBlock { Text = status, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var testNotification = new Button { Content = "Enviar notificación de prueba" };
        testNotification.Click += async (_, _) =>
        {
            testNotification.IsEnabled = false;
            statusText.Text = "Enviando una notificación de prueba…";
            var error = await MacNotificationService.ShowAsync(
                "Scrinium", "Prueba de notificaciones", "Las notificaciones de Scrinium están funcionando.");
            statusText.Text = error is null
                ? "macOS aceptó la notificación de prueba. Consulta el Centro de notificaciones si no apareció el aviso."
                : "No se pudo enviar la notificación de prueba: " + error;
            testNotification.IsEnabled = true;
        };
        var dialog = new Window
        {
            Title = "Notificaciones de Scrinium",
            Width = 440,
            MinWidth = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Spacing = 14,
                Margin = new Thickness(24),
                Children =
                {
                    statusText,
                    new TextBlock
                    {
                        Text = "La consulta del estado no cambia permisos. La prueba envía un aviso y macOS puede pedir autorización si aún no has decidido.",
                        Opacity = 0.7,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    },
                    testNotification,
                    new Button { Content = "Cerrar", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right },
                }
            }
        };
        if (dialog.Content is StackPanel panel && panel.Children[^1] is Button close)
            close.Click += (_, _) => dialog.Close();
        // This command lives in the macOS application menu, which remains available while
        // Anaquel is hidden in the status item. Keep the diagnostic window unowned so a
        // visibility transition on the main window cannot make ShowDialog throw.
        _notificationStatusWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_notificationStatusWindow, dialog)) _notificationStatusWindow = null;
        };
        dialog.Show();
        dialog.Activate();
        MacAppLog.Info("Notificaciones: se abrió el diagnóstico sin ventana propietaria.");
    }

    private async Task ShowAboutAsync()
    {
        var owner = RevealMainWindow();
        if (owner is null) return;
        var version = typeof(App).Assembly.GetName().Version;
        var screen = owner.Screens.ScreenFromVisual(owner) ?? owner.Screens.Primary;
        var dialog = new AboutWindow(version is null ? "no disponible" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}",
            owner.DataDirectory, screen is null ? 900 : screen.WorkingArea.Height / screen.Scaling - 20);
        await dialog.ShowDialog(owner);
    }

    private MainWindow? RevealMainWindow()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow owner }) return null;
        // Native application-menu commands can be used while Anaquel is hidden in the status item.
        // Avalonia dialogs require a visible owner, so restore the main window before opening one.
        if (!owner.IsVisible) owner.Show();
        owner.Activate();
        return owner;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MacAppLog.Info("Avalonia: creando MainWindow.");
            MainWindow? mainWindow = null;
            Dispatcher.UIThread.UnhandledException += (_, eventArgs) =>
                MacUiExceptionHandler.Handle(
                    eventArgs.Exception,
                    () => eventArgs.Handled = true,
                    exception => MacAppLog.Error("Excepción no controlada en la interfaz: " + exception),
                    exception => mainWindow?.ReportUnhandledUiException(exception));
            var window = new MainWindow();
            mainWindow = window;
            if (Program.StartHidden)
            {
                var restoreState = window.WindowState;
                window.WindowState = WindowState.Minimized;
                window.ShowInTaskbar = false;
                // Once, and only while still minimised. macOS may not open a minimised window until it is shown: started at login with the
                // screen asleep, «Opened» came when the window was brought up hours later, and hiding it then left an empty window (and every
                // later «Opened» hid it again)
                void HideAtStart(object? sender, EventArgs e)
                {
                    window.Opened -= HideAtStart;
                    window.ShowInTaskbar = true;
                    if (window.WindowState == WindowState.Minimized)
                    {
                        MacAppLog.Info("Inicio en segundo plano: ventana oculta.");
                        window.Hide();
                        window.WindowState = restoreState;
                    }
                    else
                    {
                        MacAppLog.Info("Inicio en segundo plano: la ventana se abrió al mostrarla; se deja visible.");
                        if (restoreState == WindowState.Maximized) window.WindowState = WindowState.Maximized;
                    }
                }
                window.Opened += HideAtStart;
            }
            MacAppLog.Info("Avalonia: MainWindow creado.");
            desktop.MainWindow = window;
            // scrinium://doc/<uuid> links (the scheme is declared in the Info.plist of the normal bundle) arrive as an activation, also at a cold start
            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                activatable.Activated += (_, args) =>
                {
                    // A click on the Dock icon while the window is hidden (closed to the menu bar) or minimised
                    if (args.Kind is ActivationKind.Reopen)
                        Dispatcher.UIThread.Post(window.BringToFront);
                    if (args is ProtocolActivatedEventArgs { Kind: ActivationKind.OpenUri } link)
                        Dispatcher.UIThread.Post(() => _ = window.OpenDocLinkAsync(link.Uri.OriginalString));
                };
            if (InstanceService is not null)
            {
                InstanceService.Activated += () => Dispatcher.UIThread.Post(window.BringToFront);
                InstanceService.QuitRequested += () => Dispatcher.UIThread.Post(() => _ = RequestQuitAsync(userInitiated: false));
            }

            if (OperatingSystem.IsMacOS())
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                // A quit asked from outside (an Apple Event: osascript, the installer script, logging out, shutting down) tried to close the
                // windows, which the main one refused by hiding to the menu bar: Anaquel never quit and macOS saw a refusal. Now it is let
                // through (the main window cleans up as it closes); only with work in progress (audio, the queue) is it stopped to ask, as ⌘Q does.
                desktop.ShutdownRequested += (_, e) =>
                {
                    if (_quitApplication) return;
                    if (desktop.MainWindow is MainWindow { HasWorkInProgress: true })
                    {
                        e.Cancel = true;
                        MacAppLog.Info("Salir: macOS pide cerrar la aplicación con trabajo en marcha; se pregunta.");
                        Dispatcher.UIThread.Post(() => _ = RequestQuitAsync(userInitiated: true));
                        return;
                    }
                    MacAppLog.Info("Salir: macOS pide cerrar la aplicación.");
                    _quitApplication = true;
                    desktop.Shutdown();
                };
                window.Closing += (_, e) =>
                {
                    if (_quitApplication) return;
                    if (MacWindowClosePolicy.ShouldHideToStatusItem(window.CloseToTray, _quitApplication))
                    {
                        e.Cancel = true;
                        window.HideToStatusItem();
                        return;
                    }
                    e.Cancel = true;
                    _ = RequestQuitAsync(userInitiated: true);
                };
                var trayMenu = new NativeMenu();
                var show = new NativeMenuItem { Header = "Mostrar Scrinium" };
                show.Click += (_, _) => window.BringToFront();
                var audio = new NativeMenuItem { Header = "Audio…" };
                audio.Click += (_, _) => window.OpenAudioWindowFromNativeMenu();
                var trayPreferences = new NativeMenuItem { Header = "Ajustes…", Gesture = ParseNativeGesture("Meta+OemComma") };
                trayPreferences.Click += (_, _) => window.OpenGeneralSettingsFromNativeMenu();
                var quit = new NativeMenuItem { Header = "Salir de Scrinium" };
                trayMenu.Items.Add(show);
                trayMenu.Items.Add(audio);
                trayMenu.Items.Add(trayPreferences);
                trayMenu.Items.Add(new NativeMenuItemSeparator());
                trayMenu.Items.Add(quit);
                quit.Click += async (_, _) => await RequestQuitAsync(userInitiated: true);

                var trayIcons = new TrayIcons();
                var tray = new TrayIcon
                {
                    Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ScriniumMac/Assets/anaquel-template.png"))),
                    ToolTipText = "Scrinium",
                    Menu = trayMenu,
                };
                MacOSProperties.SetIsTemplateIcon(tray, true);
                trayIcons.Add(tray);
                TrayIcon.SetIcons(this, trayIcons);
                desktop.Exit += (_, _) => tray.Dispose();
            }
        }

        base.OnFrameworkInitializationCompleted();
        MacAppLog.Info("Avalonia: inicialización del framework completada.");
    }

    private async Task RequestQuitAsync(bool userInitiated)
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            MacAppLog.Warn("Salir: no hay ciclo de vida de escritorio; no se puede cerrar.");
            return;
        }
        MacAppLog.Info("Salir: petición " + (userInitiated ? "del usuario" : "de otra instancia") + ".");
        if (_quitRequestInProgress)
        {
            // A second request while the first is stuck (waiting for something that never ends) quits anyway
            var waiting = DateTime.UtcNow - _quitRequestStarted;
            if (waiting < TimeSpan.FromSeconds(5))
            {
                MacAppLog.Info("Salir: ya hay una salida en curso.");
                return;
            }
            MacAppLog.Warn($"Salir: la salida anterior lleva {waiting.TotalSeconds:0} s sin terminar; se cierra igualmente.");
            _quitApplication = true;
            desktop.Shutdown();
            return;
        }
        _quitRequestInProgress = true;
        _quitRequestStarted = DateTime.UtcNow;
        try
        {
            if (desktop.MainWindow is MainWindow owner && !await owner.PrepareForApplicationExitAsync(userInitiated))
            {
                MacAppLog.Info("Salir: cancelado por el usuario.");
                return;
            }
            _quitApplication = true;
            MacAppLog.Info("Salir: cerrando la aplicación.");
            desktop.Shutdown();
        }
        catch (Exception ex)
        {
            // Whatever failed while preparing, the person asked to quit
            MacAppLog.Error("Salir: falló la preparación del cierre; se cierra igualmente: " + ex);
            _quitApplication = true;
            desktop.Shutdown();
        }
        finally
        {
            if (!_quitApplication) _quitRequestInProgress = false;
        }
    }

    private static KeyGesture? ParseNativeGesture(string gesture)
    {
        try { return KeyGesture.Parse(gesture); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return null; }
    }
}
