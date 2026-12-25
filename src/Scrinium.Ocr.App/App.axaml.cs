using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;

namespace Scrinium.Ocr.App;

internal sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Name = AppInfo.Name;
        if (OperatingSystem.IsMacOS()) SetMacMenu();
    }

    /// <summary>The one Avalonia brings is in English and says «About Avalonia»: Program turns it off.</summary>
    void SetMacMenu()
    {
        IClassicDesktopStyleApplicationLifetime Desktop() => ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var about = new NativeMenuItem("Acerca de " + AppInfo.Name);
        about.Click += async (_, _) =>
        {
            if (Desktop()?.MainWindow is { } window && window.OwnedWindows.Count == 0) await MessageWindow.AskAsync(window, AppInfo.Name + " " + AppInfo.Version + "\nConvierte escaneados y fotos de páginas en PDF con texto.");
        };
        var hide = new NativeMenuItem("Ocultar " + AppInfo.Name) { Gesture = new KeyGesture(Key.H, KeyModifiers.Meta) };
        hide.Click += (_, _) => this.TryGetFeature<IActivatableLifetime>()?.TryEnterBackground();
        var quit = new NativeMenuItem("Salir de " + AppInfo.Name) { Gesture = new KeyGesture(Key.Q, KeyModifiers.Meta) };
        quit.Click += (_, _) => Desktop()?.TryShutdown();
        var menu = new NativeMenu();
        foreach (var item in new NativeMenuItemBase[] { about, new NativeMenuItemSeparator(), hide, new NativeMenuItemSeparator(), quit }) menu.Items.Add(item);
        NativeMenu.SetMenu(this, menu);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            var files = (desktop.Args ?? Array.Empty<string>()).Where(a => File.Exists(a) || Directory.Exists(a)).ToList();
            if (files.Count > 0) window.Opened += async (_, _) => await window.OpenAsync(files);

            // On the Mac, what is opened from Finder or dropped on the Dock comes this way
            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
                activatable.Activated += async (_, e) =>
                {
                    if (e is not FileActivatedEventArgs opened) return;
                    var paths = opened.Files.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
                    if (paths.Count > 0) await window.ReceiveAsync(paths);
                };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
