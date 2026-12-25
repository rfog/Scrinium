#pragma once

#include <QString>
#include <QUrl>
#include <QWidget>

class QLabel;
class QWebEngineView;

/// The server's feed reader (/lector) in a window of its own, as in Windows and Mac, and the same window for the web apps of the NAS (CruciGramix,
/// rePub). The page is the server's: it runs its scripts and keeps its
/// session in a profile of its own; Chromium must trust the server's certificate (its authority in the NSS store, ~/.pki/nssdb). Only the server's own
/// addresses load here; the rest opens in the desktop's browser.
class ReaderWindow : public QWidget
{
public:
    /// Opens it, or brings it to the front; asks for the address the first time or with askAddress.
    static void open(QWidget *parent, bool askAddress);

    /// A web app shown the same way; each has its window, its address in the settings and its profile.
    enum class App { Reader, Crucigramix, Repub };
    static void open(QWidget *parent, App app, bool askAddress);

    /// «mi-servidor:8787» → «https://mi-servidor:8787/lector»; empty when it is not a web address. defaultPath is where a bare server leads.
    static QUrl normalize(const QString &typed, const QString &defaultPath = QStringLiteral("/lector"));

protected:
    /// Where it is and how big, kept for the next time (per app: «webwindow/<profile>/geometry»).
    void closeEvent(QCloseEvent *event) override;

private:
    ReaderWindow(const QUrl &address, const QString &name, const QString &profileName);
    QWebEngineView *m_view = nullptr;
    QLabel *m_problem = nullptr;
    QUrl m_address;
    QString m_name;
    QString m_profile;
};
