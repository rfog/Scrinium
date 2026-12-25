#pragma once

#include <QDialog>
#include <QList>
#include <QObject>
#include <QStringList>

class CoreClient;
class QLabel;
class QProcess;
class QPushButton;
class QTreeWidget;

/// The jobs of the core (OCR, summaries, translations, PDFs…), one after another: a new one waits its turn instead of blocking the window.
class JobQueue : public QObject
{
    Q_OBJECT
public:
    enum State { Waiting, Running, Done, Failed, Cancelled };

    struct Job {
        int id = 0;
        int batch = 0;       // the ones asked for together: they report together
        QString title;
        QStringList arguments;
        State state = Waiting;
        QString detail;      // what it is doing, what it saved or why it failed
    };

    /// What a whole batch left, once its last job ends.
    struct Report {
        QString title;
        QStringList saved;   // names of the files made
        QString summary;     // of the jobs that say how it went instead («3 cambio(s)»)
        QStringList errors;
        int cancelled = 0;
    };

    explicit JobQueue(CoreClient *core, QObject *parent = nullptr);

    void add(const QString &title, const QList<QStringList> &jobs);
    void cancel(int id);
    void cancelAll();
    void clearFinished();

    const QList<Job> &jobs() const { return m_jobs; }
    /// Waiting or running.
    int pending() const;

    /// The file or folder a job works on, for its row.
    static QString subjectOf(const QStringList &arguments);

Q_SIGNALS:
    void changed();
    void batchFinished(const JobQueue::Report &report);

private:
    void next();
    void finish(int id, int exitCode, const QByteArray &out, const QByteArray &err);
    void closeBatch(int batch);
    Job *find(int id);

    CoreClient *m_core;
    QList<Job> m_jobs;
    QHash<int, Report> m_reports;
    QProcess *m_process = nullptr;
    int m_running = 0; // id of the job of m_process
    int m_lastId = 0;
    int m_lastBatch = 0;
};

/// «Trabajos»: what is being done, what waits and how each one ended.
class JobsDialog : public QDialog
{
    Q_OBJECT
public:
    JobsDialog(JobQueue *queue, QWidget *parent = nullptr);

private:
    void refresh();

    JobQueue *m_queue;
    QTreeWidget *m_list;
    QLabel *m_status;
    QPushButton *m_cancel;
    QPushButton *m_cancelAll;
    QPushButton *m_clear;
};
