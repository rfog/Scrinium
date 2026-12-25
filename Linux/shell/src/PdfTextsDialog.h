#pragma once

#include <QDialog>
#include <QJsonArray>
#include <QJsonObject>
#include <QList>
#include <QPixmap>
#include <QTemporaryDir>
#include <functional>

class BasePicker;
class CoreClient;
class QCheckBox;
class QComboBox;
class QLabel;
class QPlainTextEdit;
class QProcess;
class QProgressBar;
class QPushButton;
class QScrollArea;
class QTreeWidget;

/// «Texto de los PDF»: the ones with no text or with a badly recognised one. Compares it with our OCR, changes it where ours is better and keeps the originals.
class PdfTextsDialog : public QDialog
{
    Q_OBJECT
public:
    PdfTextsDialog(CoreClient *core, QWidget *parent = nullptr);
    ~PdfTextsDialog() override;

Q_SIGNALS:
    void filesChanged();
    void showInFolder(const QString &path);

protected:
    void resizeEvent(QResizeEvent *event) override;

private:
    struct Item {
        QJsonObject source; // as the core listed it, and as it is given back
        QJsonArray pages;
        QString verdict;
        QString problem;
        bool better = false;

        QString path() const { return source.value(QStringLiteral("path")).toString(); }
        QString kind() const { return source.value(QStringLiteral("kind")).toString(); }
        bool accepted() const { return source.value(QStringLiteral("accepted")).toBool(); }
        bool checked() const { return !pages.isEmpty() || !verdict.isEmpty(); }
    };

    void search(const QString &before = QString());
    void check();
    void reread();
    void toggleAccepted();
    void replace();
    void showOriginals();
    void recover();
    void deleteOriginals();
    void rebuild();
    void updateButtons();
    void showPages(int item, int page);
    void fitPicture();
    void openPath(const QString &path);

    bool showingOriginals() const;
    QList<int> chosen() const;
    QList<QJsonObject> chosenOriginals() const;
    static QJsonArray sourcesOf(const QList<Item> &items, const QList<int> &chosen);

    /// Runs the core with \a list in a file; \a line gets each JSON line as it comes. \a button turns into «Parar» meanwhile.
    void run(QPushButton *button, const QStringList &arguments, const QJsonArray &list, std::function<void(const QJsonObject &)> line, std::function<void(int exitCode, const QString &error)> done);

    CoreClient *m_core;
    BasePicker *m_bases;
    QComboBox *m_kind;
    QCheckBox *m_showAccepted;
    QLabel *m_help;
    QTreeWidget *m_list;
    QTreeWidget *m_originals;
    QWidget *m_listBar;
    QWidget *m_originalsBar;
    QPushButton *m_search;
    QPushButton *m_check;
    QPushButton *m_reread;
    QPushButton *m_accept;
    QPushButton *m_replace;
    QPushButton *m_open;
    QPushButton *m_reveal;
    QPushButton *m_openOriginal;
    QPushButton *m_openCurrent;
    QPushButton *m_recover;
    QPushButton *m_delete;
    QWidget *m_comparison;
    QLabel *m_noComparison;
    QLabel *m_pageText;
    QPushButton *m_previous;
    QPushButton *m_next;
    QLabel *m_picture;
    QScrollArea *m_pictureArea;
    QPixmap m_pagePicture;
    QLabel *m_currentTitle;
    QLabel *m_oursTitle;
    QPlainTextEdit *m_current;
    QPlainTextEdit *m_ours;
    QProgressBar *m_progress;
    QLabel *m_status;

    QTemporaryDir m_pictures;
    QList<Item> m_items;
    QProcess *m_process = nullptr;
    QPushButton *m_running = nullptr; // the button of what is being done
    QString m_runningText;
    bool m_stopped = false;
    int m_shown = -1;
    int m_page = 0;
};
