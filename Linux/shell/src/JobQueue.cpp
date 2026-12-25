#include "JobQueue.h"

#include "CoreClient.h"

#include <QFileInfo>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QIcon>
#include <QLabel>
#include <QProcess>
#include <QPushButton>
#include <QRegularExpression>
#include <QTreeWidget>
#include <QUrl>
#include <QVBoxLayout>

#include <csignal>

namespace
{
constexpr int IdRole = Qt::UserRole + 1;
constexpr int FinishedKept = 100; // rows of ended jobs; the oldest go first
constexpr int CancelledExit = 130;

QString stateText(JobQueue::State state)
{
    switch (state) {
    case JobQueue::Waiting: return QStringLiteral("En espera");
    case JobQueue::Running: return QStringLiteral("En marcha");
    case JobQueue::Done: return QStringLiteral("Hecho");
    case JobQueue::Failed: return QStringLiteral("Falló");
    case JobQueue::Cancelled: return QStringLiteral("Cancelado");
    }
    return {};
}

bool ended(JobQueue::State state)
{
    return state != JobQueue::Waiting && state != JobQueue::Running;
}

QString lastLine(const QByteArray &bytes)
{
    QString text = QString::fromUtf8(bytes);
    text.replace(QLatin1Char('\r'), QLatin1Char('\n'));
    const QStringList lines = text.split(QLatin1Char('\n'), Qt::SkipEmptyParts);
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}
}

JobQueue::JobQueue(CoreClient *core, QObject *parent)
    : QObject(parent)
    , m_core(core)
{
}

QString JobQueue::subjectOf(const QStringList &arguments)
{
    QStringList names;
    for (const QString &argument : arguments.mid(1)) {
        if (argument.startsWith(QLatin1Char('/'))) {
            names << QFileInfo(argument).fileName();
        } else if (argument.startsWith(QLatin1String("http"))) {
            names << QUrl(argument).host();
        }
    }
    return names.size() > 3 ? QStringLiteral("%1 y %2 más").arg(names.first()).arg(names.size() - 1) : names.join(QStringLiteral(", "));
}

int JobQueue::pending() const
{
    int count = 0;
    for (const Job &job : m_jobs) {
        count += ended(job.state) ? 0 : 1;
    }
    return count;
}

JobQueue::Job *JobQueue::find(int id)
{
    for (Job &job : m_jobs) {
        if (job.id == id) {
            return &job;
        }
    }
    return nullptr;
}

void JobQueue::add(const QString &title, const QList<QStringList> &jobs)
{
    QList<Job> fresh;
    for (const QStringList &arguments : jobs) {
        bool already = false; // a second click on the button must not make the same file twice
        for (const Job &job : std::as_const(m_jobs)) {
            already = already || (!ended(job.state) && job.arguments == arguments);
        }
        if (!already && !arguments.isEmpty()) {
            Job job;
            job.id = ++m_lastId;
            job.title = title;
            job.arguments = arguments;
            fresh << job;
        }
    }
    if (fresh.isEmpty()) {
        return;
    }
    const int batch = ++m_lastBatch;
    m_reports[batch].title = title;
    for (Job &job : fresh) {
        job.batch = batch;
        m_jobs << job;
    }
    int old = m_jobs.size() - pending() - FinishedKept;
    for (int i = 0; i < m_jobs.size() && old > 0;) {
        if (ended(m_jobs.at(i).state)) {
            m_jobs.removeAt(i);
            --old;
        } else {
            ++i;
        }
    }
    next();
    Q_EMIT changed();
}

void JobQueue::next()
{
    if (m_process) {
        return;
    }
    for (Job &job : m_jobs) {
        if (job.state != Waiting) {
            continue;
        }
        job.state = Running;
        const int id = m_running = job.id;
        QProcess *process = m_process = m_core->spawn(job.arguments, this, true);
        // The core client reads the error output (it may carry a question); what it keeps is the progress
        connect(process, &QProcess::readyReadStandardError, this, [this, process, id] {
            const QString line = lastLine(process->property("aqErrors").toByteArray());
            Job *running = find(id);
            if (running && !line.isEmpty() && running->detail != line) {
                running->detail = line;
                Q_EMIT changed();
            }
        });
        connect(process, &QProcess::finished, this, [this, process, id](int exitCode, QProcess::ExitStatus status) {
            finish(id, status == QProcess::NormalExit ? exitCode : -1, process->readAllStandardOutput(), CoreClient::errorsOf(process));
        });
        connect(process, &QProcess::errorOccurred, this, [this, id](QProcess::ProcessError error) {
            if (error == QProcess::FailedToStart) { // finished() never comes then
                finish(id, -2, QByteArray(), QStringLiteral("No se pudo ejecutar %1").arg(m_core->program()).toUtf8());
            }
        });
        return;
    }
}

void JobQueue::finish(int id, int exitCode, const QByteArray &out, const QByteArray &err)
{
    if (m_process) {
        m_process->deleteLater();
        m_process = nullptr;
    }
    m_running = 0;
    Job *job = find(id);
    if (!job) {
        next();
        return;
    }
    Report &report = m_reports[job->batch];
    QStringList saved;
    QString summary;
    static const QStringList savedPrefixes = {QStringLiteral("PDF:"), QStringLiteral("Guardado en el Inbox:"), QStringLiteral("Texto reconocido:"), QStringLiteral("PDF con texto:")};
    for (const QString &line : QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
        if (line.contains(QLatin1String("cambio(s)")) || line.trimmed().startsWith(QLatin1String("Terminado:"))) {
            summary = line.trimmed();
        }
        for (const QString &prefix : savedPrefixes) {
            if (line.startsWith(prefix)) {
                // «/ruta/Nombre (2).pdf (3 página(s), …)»: what follows the extension is not the name
                static const QRegularExpression details(QStringLiteral("(\\.\\w{2,8})\\s+\\(.*$"));
                saved << QFileInfo(line.mid(prefix.size()).trimmed().replace(details, QStringLiteral("\\1"))).fileName();
            }
        }
    }
    report.saved << saved;
    if (!summary.isEmpty()) {
        report.summary = summary;
    }
    if (exitCode == 0) {
        job->state = Done;
        job->detail = !saved.isEmpty() ? saved.join(QStringLiteral("  ·  ")) : summary;
    } else if (exitCode == CancelledExit) {
        job->state = Cancelled;
        job->detail.clear();
        ++report.cancelled;
    } else {
        job->state = Failed;
        const QString message = lastLine(err);
        job->detail = message.isEmpty() ? QStringLiteral("Falló (código %1).").arg(exitCode) : message;
        const QString subject = subjectOf(job->arguments);
        report.errors << (subject.isEmpty() ? job->detail : subject + QStringLiteral(": ") + job->detail);
    }
    const int batch = job->batch;
    next(); // before anyone hears of it: a message box of the report must not hold the others
    closeBatch(batch);
    Q_EMIT changed();
}

void JobQueue::closeBatch(int batch)
{
    for (const Job &job : std::as_const(m_jobs)) {
        if (job.batch == batch && !ended(job.state)) {
            return;
        }
    }
    if (m_reports.contains(batch)) {
        const Report report = m_reports.take(batch);
        QMetaObject::invokeMethod(this, [this, report] { Q_EMIT batchFinished(report); }, Qt::QueuedConnection);
    }
}

void JobQueue::cancel(int id)
{
    Job *job = find(id);
    if (!job) {
        return;
    }
    if (job->state == Running && m_process && m_running == id) {
        job->detail = QStringLiteral("Cancelando…");
        ::kill(static_cast<pid_t>(m_process->processId()), SIGINT); // as Ctrl+C: the core closes what it has open and ends its own programs
    } else if (job->state == Waiting) {
        job->state = Cancelled;
        ++m_reports[job->batch].cancelled;
        closeBatch(job->batch);
    }
    Q_EMIT changed();
}

void JobQueue::cancelAll()
{
    QList<int> ids;
    for (const Job &job : std::as_const(m_jobs)) {
        if (!ended(job.state)) {
            ids.prepend(job.id); // the waiting ones first, or the next would start as the running one ends
        }
    }
    for (int id : ids) {
        cancel(id);
    }
}

void JobQueue::clearFinished()
{
    m_jobs.removeIf([](const Job &job) { return ended(job.state); });
    Q_EMIT changed();
}

// ---------------- JobsDialog ----------------

JobsDialog::JobsDialog(JobQueue *queue, QWidget *parent)
    : QDialog(parent)
    , m_queue(queue)
{
    setWindowTitle(QStringLiteral("Trabajos"));
    resize(760, 380);
    auto *layout = new QVBoxLayout(this);
    m_list = new QTreeWidget(this);
    m_list->setHeaderLabels({QStringLiteral("Trabajo"), QStringLiteral("Fichero"), QStringLiteral("Estado"), QStringLiteral("Detalle")});
    m_list->setRootIsDecorated(false);
    m_list->setAlternatingRowColors(true);
    m_list->setSelectionMode(QAbstractItemView::ExtendedSelection);
    m_list->setColumnWidth(0, 170);
    m_list->setColumnWidth(1, 220);
    m_list->setColumnWidth(2, 90);
    layout->addWidget(m_list, 1);
    m_status = new QLabel(this);
    layout->addWidget(m_status);
    auto *buttons = new QHBoxLayout;
    m_cancel = new QPushButton(QIcon::fromTheme(QStringLiteral("dialog-cancel")), QStringLiteral("Cancelar los elegidos"), this);
    m_cancelAll = new QPushButton(QStringLiteral("Cancelar todos"), this);
    m_clear = new QPushButton(QStringLiteral("Limpiar terminados"), this);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    close->setToolTip(QStringLiteral("Los trabajos siguen aunque cierres esta ventana"));
    buttons->addWidget(m_cancel);
    buttons->addWidget(m_cancelAll);
    buttons->addWidget(m_clear);
    buttons->addStretch();
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(m_cancel, &QPushButton::clicked, this, [this] {
        QList<int> ids;
        for (const QTreeWidgetItem *item : m_list->selectedItems()) {
            ids.prepend(item->data(0, IdRole).toInt());
        }
        for (int id : ids) {
            m_queue->cancel(id);
        }
    });
    connect(m_cancelAll, &QPushButton::clicked, m_queue, &JobQueue::cancelAll);
    connect(m_clear, &QPushButton::clicked, m_queue, &JobQueue::clearFinished);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_queue, &JobQueue::changed, this, &JobsDialog::refresh);
    connect(m_list, &QTreeWidget::itemSelectionChanged, this, [this] { m_cancel->setEnabled(!m_list->selectedItems().isEmpty()); });
    refresh();
}

void JobsDialog::refresh()
{
    // Row by row, so the selection survives the progress of the running one
    const QList<JobQueue::Job> &jobs = m_queue->jobs();
    while (m_list->topLevelItemCount() > jobs.size()) {
        delete m_list->takeTopLevelItem(m_list->topLevelItemCount() - 1);
    }
    for (int i = 0; i < jobs.size(); ++i) {
        const JobQueue::Job &job = jobs.at(i);
        QTreeWidgetItem *item = i < m_list->topLevelItemCount() ? m_list->topLevelItem(i) : new QTreeWidgetItem(m_list);
        if (item->data(0, IdRole).toInt() != job.id) {
            item->setSelected(false);
            item->setData(0, IdRole, job.id);
        }
        item->setText(0, job.title);
        item->setText(1, JobQueue::subjectOf(job.arguments));
        item->setText(2, stateText(job.state));
        item->setText(3, job.detail);
        item->setToolTip(3, job.detail);
    }
    const int pending = m_queue->pending();
    m_status->setText(pending == 0 ? QStringLiteral("No hay trabajos pendientes.") : pending == 1 ? QStringLiteral("1 trabajo pendiente.") : QStringLiteral("%1 trabajos pendientes; se hacen de uno en uno.").arg(pending));
    m_cancelAll->setEnabled(pending > 0);
    m_clear->setEnabled(jobs.size() > pending);
    m_cancel->setEnabled(!m_list->selectedItems().isEmpty());
}
