using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Scrinium.Core.Config;

namespace Anaquel
{
    /// <summary>
    /// The server's feed reader (/lector) in a window of its own, and the same window for the web apps of the NAS (CruciGramix, rePub). The page is the server's: it runs its scripts, keeps its session in the app's WebView2
    /// profile and needs the server's certificate to be trusted by Windows, as the browser does. Only the server's own addresses load here; the rest opens in
    /// the system browser. A certificate the system does not trust stops the page: it is never accepted from here.
    /// </summary>
    internal sealed partial class ReaderWindow : Window
    {
        readonly string _address;
        readonly string _name;

        /// <param name="name">What the window shows: «Lector», «CruciGramix», «rePub».</param>
        /// <param name="reader">The server's reader, with its own icon; the others keep the program's.</param>
        public ReaderWindow(string address, string name = "Lector", bool reader = true)
        {
            InitializeComponent();
            _address = address;
            _name = name;
            Title = name + " · Scrinium";
            if (reader) Icon = AppIcon.CreateReaderImageSource(64);
            Loaded += async (_, __) => await LoadAsync();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F5 && Viewer.CoreWebView2 != null) { Viewer.CoreWebView2.Reload(); e.Handled = true; }
            };
        }

        async Task LoadAsync()
        {
            try
            {
                await Viewer.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
                var core = Viewer.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.NavigationStarting += (s, e) =>
                {
                    if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && ReaderAddress.SameServer(_address, target)) return;
                    e.Cancel = true;
                    Open(e.Uri);
                };
                // «Abrir el original» and the like ask for a new window: the server's own pages stay here, the rest goes to the browser
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && ReaderAddress.SameServer(_address, target)) core.Navigate(e.Uri);
                    else Open(e.Uri);
                };
                core.NavigationCompleted += (s, e) =>
                {
                    if (e.IsSuccess) { ProblemText.Visibility = Visibility.Collapsed; Viewer.Visibility = Visibility.Visible; return; }
                    if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    App.Info(_name + ": no se pudo abrir " + _address + " (" + e.WebErrorStatus + ")");
                    ShowProblem(e.WebErrorStatus);
                };
                core.DocumentTitleChanged += (s, e) => Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? _name + " · Scrinium" : core.DocumentTitle;
                core.Navigate(_address);
            }
            catch (Exception ex)
            {
                App.Log("ReaderWindow.Load", ex);
                ProblemText.Text = "No se pudo abrir " + _name + ": " + ex.Message;
                ProblemText.Visibility = Visibility.Visible;
            }
        }

        void ShowProblem(CoreWebView2WebErrorStatus status)
        {
            var certificate = status == CoreWebView2WebErrorStatus.CertificateIsInvalid || status == CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
                || status == CoreWebView2WebErrorStatus.CertificateExpired || status == CoreWebView2WebErrorStatus.ClientCertificateContainsErrors
                || status == CoreWebView2WebErrorStatus.CertificateRevoked;
            ProblemText.Text = certificate
                ? "Windows no confía en el certificado del servidor (" + _address + "). Instala en este equipo la autoridad del servidor, como en el móvil: abre /ca.cer en el navegador y añádela a «Entidades de certificación raíz de confianza». Después, F5."
                : "No se pudo llegar a " + _name + " (" + _address + "). Comprueba que el servidor está encendido, que este equipo está en la misma red o en la VPN y que la dirección es la buena (se cambia con el botón derecho sobre su botón de la barra lateral). Después, F5.";
            ProblemText.Visibility = Visibility.Visible;
            Viewer.Visibility = Visibility.Collapsed;
        }

        static void Open(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("ReaderWindow.Open " + url, ex); }
        }
    }
}
