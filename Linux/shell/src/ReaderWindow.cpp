#include "ReaderWindow.h"

#include <QCloseEvent>

#include <QDesktopServices>
#include <QHash>
#include <QInputDialog>
#include <QKeySequence>
#include <QLabel>
#include <QPointer>
#include <QSettings>
#include <QShortcut>
#include <QVBoxLayout>
#include <QWebEnginePage>
#include <QWebEngineProfile>
#include <QWebEngineView>

namespace
{
/// What tells one web app from another: its name on screen, where its address is kept, the address it has before anyone changes it, where a bare
/// server leads, the question that asks for it, and its browser profile (each keeps its own session).
struct AppInfo
{
    QString name;
    QString settingKey;
    QString defaultAddress;
    QString defaultPath;
    QString promptTitle;
    QString prompt;
    QString profile;
};

AppInfo infoOf(ReaderWindow::App app)
{
    switch (app) {
    case ReaderWindow::App::Crucigramix:
        return {QStringLiteral("CruciGramix"), QStringLiteral("crucigramix/url"), QString(), QStringLiteral("/"),
                QStringLiteral("CruciGramix"), QStringLiteral("Dirección de CruciGramix (por ejemplo mi-nas:5543; se completa con https://):"),
                QStringLiteral("crucigramix")};
    case ReaderWindow::App::Repub:
        return {QStringLiteral("rePub"), QStringLiteral("repub/url"), QString(), QStringLiteral("/"),
                QStringLiteral("rePub"), QStringLiteral("Dirección de rePub (por ejemplo mi-nas:5443; se completa con https://):"),
                QStringLiteral("repub")};
    case ReaderWindow::App::Reader:
        break;
    }
    return {QStringLiteral("Lector"), QStringLiteral("reader/url"), QString(), QStringLiteral("/lector"), QStringLiteral("Lector del servidor"),
            QStringLiteral("Dirección del servidor (por ejemplo mi-servidor:8787; se completa con https:// y /lector):"), QStringLiteral("lector")};
}

bool sameServer(const QUrl &home, const QUrl &target)
{
    if (target.scheme() == QLatin1String("about") || target.scheme() == QLatin1String("data") || target.scheme() == QLatin1String("blob")) {
        return true;
    }
    return target.scheme() == home.scheme() && target.host().compare(home.host(), Qt::CaseInsensitive) == 0
        && target.port(home.scheme() == QLatin1String("https") ? 443 : 80) == home.port(home.scheme() == QLatin1String("https") ? 443 : 80);
}

void openOutside(const QUrl &url)
{
    if (url.scheme() == QLatin1String("http") || url.scheme() == QLatin1String("https")) {
        QDesktopServices::openUrl(url);
    }
}

/// The reader's own pages stay; an article's original, or a link inside one, goes to the browser, where the person's sessions and protections are.
class ReaderPage : public QWebEnginePage
{
public:
    ReaderPage(QWebEngineProfile *profile, const QUrl &home, QObject *parent) : QWebEnginePage(profile, parent), m_home(home) { }

protected:
    bool acceptNavigationRequest(const QUrl &url, NavigationType type, bool isMainFrame) override
    {
        if (!isMainFrame || sameServer(m_home, url)) {
            return QWebEnginePage::acceptNavigationRequest(url, type, isMainFrame);
        }
        openOutside(url);
        return false;
    }

    // «Abrir el original» asks for a new window: a throwaway page that only looks at where it was going
    QWebEnginePage *createWindow(WebWindowType) override
    {
        auto *probe = new QWebEnginePage(profile(), this);
        QPointer<ReaderPage> self(this);
        connect(probe, &QWebEnginePage::urlChanged, probe, [self, probe](const QUrl &url) {
            if (self && sameServer(self->m_home, url)) {
                self->setUrl(url);
            } else {
                openOutside(url);
            }
            probe->deleteLater();
        });
        return probe;
    }

private:
    QUrl m_home;
};

QHash<int, QPointer<ReaderWindow>> openWindows;
}

QUrl ReaderWindow::normalize(const QString &typed, const QString &defaultPath)
{
    QString text = typed.trimmed();
    if (text.isEmpty()) {
        return {};
    }
    if (!text.contains(QLatin1String("://"))) {
        text = QStringLiteral("https://") + text;
    }
    QUrl url(text, QUrl::StrictMode);
    if (!url.isValid() || url.host().isEmpty() || (url.scheme() != QLatin1String("http") && url.scheme() != QLatin1String("https"))) {
        return {};
    }
    url.setFragment(QString());
    if (url.path().isEmpty() || url.path() == QLatin1String("/")) {
        url.setPath(defaultPath);
    }
    return url;
}

void ReaderWindow::open(QWidget *parent, bool askAddress)
{
    open(parent, App::Reader, askAddress);
}

void ReaderWindow::open(QWidget *parent, App app, bool askAddress)
{
    const AppInfo info = infoOf(app);
    QSettings settings;
    const QString stored = settings.value(info.settingKey, info.defaultAddress).toString();
    QUrl address = normalize(stored, info.defaultPath);
    QPointer<ReaderWindow> &window = openWindows[int(app)];
    if (askAddress || address.isEmpty()) {
        bool ok = false;
        const QString typed = QInputDialog::getText(parent, info.promptTitle, info.prompt, QLineEdit::Normal, stored, &ok);
        if (!ok) {
            return;
        }
        address = normalize(typed, info.defaultPath);
        if (address.isEmpty()) {
            return;
        }
        settings.setValue(info.settingKey, address.toString());
        if (window && window->m_address != address) {
            window->close();
            window.clear(); // it deletes itself later: without this the old address would come back to the front
        }
    }
    if (!window) {
        window = new ReaderWindow(address, info.name, info.profile);
        window->setAttribute(Qt::WA_DeleteOnClose);
        // As it was the last time; restoreGeometry keeps it on a screen that still exists
        if (!window->restoreGeometry(QSettings().value(QStringLiteral("webwindow/%1/geometry").arg(info.profile)).toByteArray())) {
            window->resize(1280, 860);
        }
    }
    window->show();
    window->raise();
    window->activateWindow();
}

ReaderWindow::ReaderWindow(const QUrl &address, const QString &name, const QString &profileName)
    : QWidget(nullptr, Qt::Window), m_address(address), m_name(name), m_profile(profileName)
{
    setWindowTitle(m_name + QStringLiteral(" · Scrinium"));
    // A profile of its own per app and on disk: the session survives closing the window and the app, as in the browser, and two apps of the same
    // host (the NAS, on two ports) do not share cookies
    static QHash<QString, QWebEngineProfile *> profiles;
    QWebEngineProfile *&profile = profiles[profileName];
    if (!profile) {
        profile = new QWebEngineProfile(profileName);
        profile->setPersistentCookiesPolicy(QWebEngineProfile::AllowPersistentCookies);
    }
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    m_view = new QWebEngineView(this);
    m_view->setPage(new ReaderPage(profile, address, m_view));
    m_problem = new QLabel(this);
    m_problem->setWordWrap(true);
    m_problem->setAlignment(Qt::AlignCenter);
    m_problem->setMargin(24);
    m_problem->hide();
    layout->addWidget(m_view);
    layout->addWidget(m_problem);

    connect(m_view, &QWebEngineView::titleChanged, this, [this](const QString &title) {
        setWindowTitle(title.isEmpty() ? m_name + QStringLiteral(" · Scrinium") : title);
    });
    connect(m_view, &QWebEngineView::loadFinished, this, [this](bool ok) {
        m_problem->setVisible(!ok);
        m_view->setVisible(ok);
        if (!ok) {
            m_problem->setText(QStringLiteral("No se pudo abrir %2 (%1). Comprueba que el servidor está encendido, que este equipo está en la misma red o "
                                              "en la VPN, y que confía en su certificado: la autoridad del servidor (/ca.cer) añadida al almacén de Chromium, "
                                              "por ejemplo con «certutil -d sql:$HOME/.pki/nssdb -A -t C,, -n Scrinium -i ca.cer». Después, F5.")
                                   .arg(m_address.toString(), m_name));
        }
    });
    auto *reload = new QShortcut(QKeySequence::Refresh, this);
    connect(reload, &QShortcut::activated, this, [this] {
        m_problem->hide();
        m_view->show();
        m_view->setUrl(m_address);
    });
    m_view->setUrl(address);
}

void ReaderWindow::closeEvent(QCloseEvent *event)
{
    QSettings().setValue(QStringLiteral("webwindow/%1/geometry").arg(m_profile), saveGeometry());
    QWidget::closeEvent(event);
}
