#include "PdfTextsDialog.h"

#include "BasePicker.h"
#include "CoreClient.h"

#include <QCheckBox>
#include <QComboBox>
#include <QCoreApplication>
#include <QDateTime>
#include <QDesktopServices>
#include <QFileInfo>
#include <QFontDatabase>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QJsonDocument>
#include <QLabel>
#include <QLocale>
#include <QMessageBox>
#include <QPixmap>
#include <QPlainTextEdit>
#include <QPointer>
#include <QProcess>
#include <QProgressBar>
#include <QPushButton>
#include <QScrollArea>
#include <QSplitter>
#include <QTemporaryFile>
#include <QTimer>
#include <QTransform>
#include <QTreeWidget>
#include <QUrl>
#include <QVBoxLayout>
#include <csignal>

namespace {
constexpr int IndexRole = Qt::UserRole + 1; // place in the list of the window
constexpr int SortRole = Qt::UserRole + 2;  // what a column is sorted by when its text does not do

enum Column { Name, Base, Folder, SizeColumn, Trouble, Quality, Verdict };

class Row : public QTreeWidgetItem
{
public:
    using QTreeWidgetItem::QTreeWidgetItem;
    bool operator<(const QTreeWidgetItem &other) const override
    {
        const int column = treeWidget() ? treeWidget()->sortColumn() : 0;
        const QVariant mine = data(column, SortRole), theirs = other.data(column, SortRole);
        if (mine.isValid() && theirs.isValid()) {
            return mine.toDouble() < theirs.toDouble();
        }
        return text(column).localeAwareCompare(other.text(column)) < 0;
    }
};

QString count(qint64 n, const char *one, const char *many)
{
    return QLocale().toString(n) + QLatin1Char(' ') + QString::fromUtf8(n == 1 ? one : many);
}

QString sizeText(double bytes)
{
    return QLocale().formattedDataSize(static_cast<qint64>(bytes), 1, QLocale::DataSizeTraditionalFormat);
}

QString troubleOf(const QString &kind)
{
    return kind == QLatin1String("NoText") ? QStringLiteral("Sin texto")
        : kind == QLatin1String("Doubtful") ? QStringLiteral("Texto dudoso")
        : kind == QLatin1String("Repeated") ? QStringLiteral("Letras repetidas")
                                            : QStringLiteral("Solo lo lee Scrinium");
}

bool confirm(QWidget *parent, const QString &title, const QString &text, const QString &action, bool danger = false)
{
    QMessageBox box(danger ? QMessageBox::Warning : QMessageBox::Question, title, text, QMessageBox::NoButton, parent);
    QPushButton *go = box.addButton(action, danger ? QMessageBox::DestructiveRole : QMessageBox::AcceptRole);
    QPushButton *cancel = box.addButton(QStringLiteral("Cancelar"), QMessageBox::RejectRole);
    box.setDefaultButton(danger ? cancel : go);
    box.setEscapeButton(cancel);
    box.exec();
    return box.clickedButton() == go;
}
}

PdfTextsDialog::PdfTextsDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Texto de los PDF"));
    setWindowFlag(Qt::WindowMaximizeButtonHint);
    resize(1180, 780);
    auto *layout = new QVBoxLayout(this);
    m_bases = new BasePicker(core, QStringLiteral("pdf-texts"), true, true, this);
    layout->addWidget(m_bases);

    auto *top = new QHBoxLayout;
    m_search = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-find")), QStringLiteral("Buscar"), this);
    m_kind = new QComboBox(this);
    m_kind->addItem(QStringLiteral("Sin texto o con texto dudoso"), QStringList{QStringLiteral("NoText"), QStringLiteral("Doubtful")});
    m_kind->addItem(QStringLiteral("Sin texto"), QStringList{QStringLiteral("NoText")});
    m_kind->addItem(QStringLiteral("Con texto dudoso"), QStringList{QStringLiteral("Doubtful")});
    m_kind->addItem(QStringLiteral("Solo los lee Scrinium"), QStringList{QStringLiteral("OnlyInIndex")});
    m_kind->addItem(QStringLiteral("Letras repetidas"), QStringList{QStringLiteral("Repeated")});
    m_kind->addItem(QStringLiteral("Reemplazados (originales guardados)"), QStringList());
    m_showAccepted = new QCheckBox(QStringLiteral("Ver también los aceptados"), this);
    m_help = new QLabel(this);
    top->addWidget(m_search);
    top->addWidget(m_kind);
    top->addWidget(m_showAccepted);
    top->addWidget(m_help, 1);
    layout->addLayout(top);

    auto *split = new QSplitter(Qt::Vertical, this);
    split->setChildrenCollapsible(false);
    auto *upper = new QWidget(split);
    auto *upperLayout = new QVBoxLayout(upper);
    upperLayout->setContentsMargins(0, 0, 0, 0);
    const auto makeTree = [this, upper, upperLayout](const QStringList &headers) {
        auto *tree = new QTreeWidget(upper);
        tree->setRootIsDecorated(false);
        tree->setUniformRowHeights(true);
        tree->setAlternatingRowColors(true);
        tree->setSelectionMode(QAbstractItemView::ExtendedSelection);
        tree->setHeaderLabels(headers);
        tree->setTextElideMode(Qt::ElideMiddle);
        tree->header()->setSortIndicator(-1, Qt::AscendingOrder); // the worst first, as the core gives them, until a column is clicked
        tree->setSortingEnabled(true);
        connect(tree, &QTreeWidget::itemSelectionChanged, this, &PdfTextsDialog::updateButtons);
        upperLayout->addWidget(tree, 1);
        return tree;
    };
    m_list = makeTree({QStringLiteral("Nombre"), QStringLiteral("Base"), QStringLiteral("Carpeta"), QStringLiteral("Tamaño"), QStringLiteral("Qué le pasa"), QStringLiteral("Bien"), QStringLiteral("Comprobado")});
    m_originals = makeTree({QStringLiteral("Nombre"), QStringLiteral("Carpeta"), QStringLiteral("Reemplazado"), QStringLiteral("Tamaño"), QStringLiteral("Qué se cambió")});
    const auto widths = [](QTreeWidget *tree, const QList<int> &sizes) {
        for (int i = 0; i < sizes.size(); ++i) {
            tree->setColumnWidth(i, sizes[i]);
        }
    };
    widths(m_list, {320, 110, 200, 80, 200, 60});
    widths(m_originals, {300, 260, 130, 80});

    const auto makeBar = [upper, upperLayout] {
        auto *bar = new QWidget(upper);
        auto *row = new QHBoxLayout(bar);
        row->setContentsMargins(0, 0, 0, 0);
        upperLayout->addWidget(bar);
        return bar;
    };
    const auto button = [](QWidget *bar, const char *icon, const QString &text, const QString &tip) {
        auto *push = new QPushButton(QIcon::fromTheme(QString::fromLatin1(icon)), text, bar);
        push->setToolTip(tip);
        push->setAutoDefault(false);
        bar->layout()->addWidget(push);
        return push;
    };
    m_search->setAutoDefault(false);
    m_listBar = makeBar();
    m_check = button(m_listBar, "view-split-left-right", QStringLiteral("Comprobar"), QStringLiteral("Lee cinco páginas de los seleccionados y compara nuestro texto con el que tienen. No cambia nada"));
    m_reread = button(m_listBar, "view-refresh", QStringLiteral("Leer de nuevo"), QStringLiteral("Vuelve a guardar en el índice el texto de los que tienen letras repetidas. No toca el PDF"));
    m_replace = button(m_listBar, "document-replace", QStringLiteral("Reemplazar…"), QStringLiteral("Cambia el PDF por una copia con nuestro texto, en los comprobados en los que es mejor. El original se guarda"));
    m_accept = button(m_listBar, "dialog-ok-apply", QStringLiteral("Aceptar"), QStringLiteral("Están bien así: no vuelven a salir mientras no cambien"));
    m_open = button(m_listBar, "document-open", QStringLiteral("Abrir"), QString());
    m_reveal = button(m_listBar, "folder-open", QStringLiteral("Ir a su carpeta"), QString());
    static_cast<QHBoxLayout *>(m_listBar->layout())->addStretch();
    m_originalsBar = makeBar();
    m_openOriginal = button(m_originalsBar, "document-open", QStringLiteral("Abrir el original"), QString());
    m_openCurrent = button(m_originalsBar, "document-open", QStringLiteral("Abrir el actual"), QString());
    m_recover = button(m_originalsBar, "edit-undo", QStringLiteral("Recuperar el anterior"), QStringLiteral("El original vuelve a su sitio y el que hay ahora va a la papelera"));
    m_delete = button(m_originalsBar, "edit-delete", QStringLiteral("Eliminar definitivamente"), QStringLiteral("Borra para siempre los originales seleccionados. Los PDF que hay ahora no se tocan"));
    static_cast<QHBoxLayout *>(m_originalsBar->layout())->addStretch();
    split->addWidget(upper);

    auto *lower = new QWidget(split);
    auto *lowerLayout = new QVBoxLayout(lower);
    lowerLayout->setContentsMargins(0, 0, 0, 0);
    m_noComparison = new QLabel(lower);
    m_noComparison->setAlignment(Qt::AlignCenter);
    m_noComparison->setWordWrap(true);
    lowerLayout->addWidget(m_noComparison, 1);
    m_comparison = new QWidget(lower);
    auto *comparison = new QVBoxLayout(m_comparison);
    comparison->setContentsMargins(0, 0, 0, 0);
    auto *pageRow = new QHBoxLayout;
    m_previous = new QPushButton(QIcon::fromTheme(QStringLiteral("go-previous")), QString(), m_comparison);
    m_previous->setToolTip(QStringLiteral("Página comprobada anterior"));
    m_next = new QPushButton(QIcon::fromTheme(QStringLiteral("go-next")), QString(), m_comparison);
    m_next->setToolTip(QStringLiteral("Página comprobada siguiente"));
    m_previous->setAutoDefault(false);
    m_next->setAutoDefault(false);
    m_pageText = new QLabel(m_comparison);
    pageRow->addWidget(m_previous);
    pageRow->addWidget(m_next);
    pageRow->addWidget(m_pageText, 1);
    comparison->addLayout(pageRow);
    auto *sides = new QSplitter(Qt::Horizontal, m_comparison);
    m_pictureArea = new QScrollArea(sides);
    m_picture = new QLabel(m_pictureArea);
    m_pictureArea->setWidget(m_picture);
    m_pictureArea->setAlignment(Qt::AlignHCenter | Qt::AlignTop);
    m_pictureArea->setVerticalScrollBarPolicy(Qt::ScrollBarAlwaysOn);
    sides->addWidget(m_pictureArea);
    const auto side = [sides](QLabel *&title, QPlainTextEdit *&text) {
        auto *box = new QWidget(sides);
        auto *column = new QVBoxLayout(box);
        column->setContentsMargins(0, 0, 0, 0);
        title = new QLabel(box);
        text = new QPlainTextEdit(box);
        text->setReadOnly(true);
        column->addWidget(title);
        column->addWidget(text, 1);
        sides->addWidget(box);
    };
    side(m_currentTitle, m_current);
    side(m_oursTitle, m_ours);
    sides->setSizes({460, 350, 350});
    connect(sides, &QSplitter::splitterMoved, this, &PdfTextsDialog::fitPicture);
    comparison->addWidget(sides, 1);
    lowerLayout->addWidget(m_comparison, 1);
    split->addWidget(lower);
    split->setSizes({300, 330});
    layout->addWidget(split, 1);

    m_progress = new QProgressBar(this);
    m_progress->setRange(0, 1000);
    m_progress->setTextVisible(false);
    m_progress->setMaximumHeight(8);
    layout->addWidget(m_progress);
    auto *bottom = new QHBoxLayout;
    m_status = new QLabel(QStringLiteral("Elige dónde buscar y pulsa «Buscar». La primera vez tarda unos minutos; después solo se miran los PDF nuevos o cambiados."), this);
    m_status->setWordWrap(true);
    m_status->setTextInteractionFlags(Qt::TextSelectableByMouse);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    close->setAutoDefault(false);
    bottom->addWidget(m_status, 1);
    bottom->addWidget(close);
    layout->addLayout(bottom);

    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_search, &QPushButton::clicked, this, [this] { search(); });
    connect(m_check, &QPushButton::clicked, this, &PdfTextsDialog::check);
    connect(m_reread, &QPushButton::clicked, this, &PdfTextsDialog::reread);
    connect(m_replace, &QPushButton::clicked, this, &PdfTextsDialog::replace);
    connect(m_accept, &QPushButton::clicked, this, &PdfTextsDialog::toggleAccepted);
    connect(m_open, &QPushButton::clicked, this, [this] { openPath(m_items[chosen().first()].path()); });
    connect(m_reveal, &QPushButton::clicked, this, [this] { Q_EMIT showInFolder(m_items[chosen().first()].path()); });
    connect(m_openOriginal, &QPushButton::clicked, this, [this] { openPath(chosenOriginals().first().value(QStringLiteral("original")).toString()); });
    connect(m_openCurrent, &QPushButton::clicked, this, [this] { openPath(chosenOriginals().first().value(QStringLiteral("path")).toString()); });
    connect(m_recover, &QPushButton::clicked, this, &PdfTextsDialog::recover);
    connect(m_delete, &QPushButton::clicked, this, &PdfTextsDialog::deleteOriginals);
    connect(m_list, &QTreeWidget::itemDoubleClicked, this, [this](QTreeWidgetItem *item) { openPath(m_items[item->data(0, IndexRole).toInt()].path()); });
    connect(m_list, &QTreeWidget::currentItemChanged, this, [this](QTreeWidgetItem *item) { showPages(item ? item->data(0, IndexRole).toInt() : -1, 0); });
    connect(m_previous, &QPushButton::clicked, this, [this] { showPages(m_shown, m_page - 1); });
    connect(m_next, &QPushButton::clicked, this, [this] { showPages(m_shown, m_page + 1); });
    connect(m_kind, &QComboBox::currentIndexChanged, this, &PdfTextsDialog::rebuild);
    connect(m_showAccepted, &QCheckBox::toggled, this, &PdfTextsDialog::rebuild);
    connect(m_bases, &BasePicker::selectionChanged, this, &PdfTextsDialog::updateButtons);
    rebuild();
}

PdfTextsDialog::~PdfTextsDialog()
{
    if (!m_process) {
        return;
    }
    // It may be in the middle of putting a PDF in its place or of an index: it is asked to stop and ends by itself, without the window
    disconnect(m_process, nullptr, this, nullptr);
    m_process->setParent(QCoreApplication::instance());
    connect(m_process, &QProcess::finished, m_process, &QObject::deleteLater);
    connect(m_process, &QProcess::readyReadStandardOutput, m_process, &QProcess::readAllStandardOutput);
    ::kill(static_cast<pid_t>(m_process->processId()), SIGINT);
}

// ---- Running the core ----

void PdfTextsDialog::run(QPushButton *button, const QStringList &arguments, const QJsonArray &list, std::function<void(const QJsonObject &)> line, std::function<void(int, const QString &)> done)
{
    QStringList all = QStringList{QStringLiteral("pdf-texts"), QStringLiteral("--json"), QStringLiteral("--progress")} + arguments;
    QTemporaryFile *file = nullptr;
    if (!list.isEmpty()) {
        file = new QTemporaryFile(this); // there may be more than a command line can hold
        if (!file->open() || file->write(QJsonDocument(list).toJson(QJsonDocument::Compact)) < 0 || !file->flush()) {
            m_status->setText(QStringLiteral("No se pudo preparar la lista."));
            file->deleteLater();
            return;
        }
        all << QStringLiteral("--list") << file->fileName();
    }
    m_running = button;
    m_runningText = button->text();
    m_stopped = false;
    button->setText(QStringLiteral("Parar"));
    m_progress->setValue(0);

    m_process = m_core->spawn(all, this);
    const auto read = [this, line](bool last) {
        while (m_process->canReadLine() || (last && m_process->bytesAvailable() > 0)) {
            const QByteArray text = m_process->readLine().trimmed();
            if (text.startsWith("@progreso ")) {
                const int bar = text.indexOf('|');
                m_progress->setValue(qRound(text.mid(10, bar - 10).toDouble() * 1000));
                if (!m_stopped) {
                    m_status->setText(QString::fromUtf8(text.mid(bar + 1)));
                }
            } else if (text.startsWith('{')) {
                line(QJsonDocument::fromJson(text).object());
            }
        }
    };
    const auto end = [this, file, done, read](int exitCode) {
        if (!m_process) {
            return;
        }
        read(true);
        const QStringList errors = QString::fromUtf8(m_process->readAllStandardError()).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
        m_process->deleteLater();
        m_process = nullptr;
        if (file) {
            file->deleteLater();
        }
        m_running->setText(m_runningText);
        m_running = nullptr;
        updateButtons();
        done(exitCode, errors.isEmpty() ? QStringLiteral("no se pudo ejecutar scrinium-core") : errors.last().trimmed());
    };
    connect(m_process, &QProcess::readyReadStandardOutput, this, [read] { read(false); });
    connect(m_process, &QProcess::finished, this, [end](int exitCode, QProcess::ExitStatus status) { end(status == QProcess::NormalExit ? exitCode : -1); });
    connect(m_process, &QProcess::errorOccurred, this, [end](QProcess::ProcessError error) {
        if (error == QProcess::FailedToStart) {
            end(-1);
        }
    });
    updateButtons();
}

// ---- The list ----

void PdfTextsDialog::search(const QString &before)
{
    if (m_process) {
        // Any button that says «Parar» comes here, or to its own action, which does the same
        m_stopped = true;
        m_status->setText(QStringLiteral("Parando…"));
        ::kill(static_cast<pid_t>(m_process->processId()), SIGINT);
        return;
    }
    if (!m_bases->anySelected()) {
        m_status->setText(QStringLiteral("Marca al menos una base."));
        return;
    }
    m_status->setText(QStringLiteral("Mirando el texto de los PDF…"));
    run(m_search, m_bases->nameArguments(), {}, [this, before](const QJsonObject &reply) {
        QList<Item> items;
        const auto suspects = reply.value(QStringLiteral("suspects")).toArray();
        items.reserve(suspects.size());
        QHash<QString, int> known;
        for (int i = 0; i < m_items.size(); ++i) {
            if (m_items[i].checked()) {
                known.insert(m_items[i].path(), i);
            }
        }
        QHash<QString, int> counts;
        for (const auto &value : suspects) {
            Item item;
            item.source = value.toObject();
            const int old = known.value(item.path(), -1);
            if (old >= 0 && m_items[old].source.value(QStringLiteral("ticks")) == item.source.value(QStringLiteral("ticks"))
                && m_items[old].source.value(QStringLiteral("size")) == item.source.value(QStringLiteral("size"))) {
                item.pages = m_items[old].pages;
                item.verdict = m_items[old].verdict;
                item.better = m_items[old].better;
            }
            if (!item.accepted()) {
                ++counts[item.kind()];
            }
            items.append(item);
        }
        m_shown = -1;
        m_items = items;
        rebuild();
        const auto of = [&counts](const char *kind) { return QLocale().toString(counts.value(QString::fromLatin1(kind))); };
        const int pending = reply.value(QStringLiteral("pending")).toInt();
        m_status->setText(before + QStringLiteral("%1 PDF: %2 sin texto, %3 con texto dudoso, %4 que solo lee Scrinium, %5 con letras repetidas%6 (%7 s)")
                              .arg(QLocale().toString(reply.value(QStringLiteral("pdfs")).toInt()), of("NoText"), of("Doubtful"), of("OnlyInIndex"), of("Repeated"),
                                   pending > 0 ? QStringLiteral("; %1 aún sin indexar").arg(QLocale().toString(pending)) : QString(), QString::number(reply.value(QStringLiteral("seconds")).toInt())));
    }, [this](int exitCode, const QString &error) {
        if (m_stopped) {
            m_status->setText(QStringLiteral("Búsqueda detenida. Lo mirado queda guardado: vuelve a buscar para continuar donde se quedó."));
        } else if (exitCode != 0) {
            m_status->setText(QStringLiteral("Error al buscar: ") + error);
        }
    });
}

bool PdfTextsDialog::showingOriginals() const
{
    return m_kind->currentData().toStringList().isEmpty();
}

void PdfTextsDialog::rebuild()
{
    const bool originals = showingOriginals();
    m_list->setVisible(!originals);
    m_listBar->setVisible(!originals);
    m_showAccepted->setVisible(!originals);
    m_originals->setVisible(originals);
    m_originalsBar->setVisible(originals);
    if (originals) {
        showOriginals();
        showPages(-1, 0);
        return;
    }
    const QStringList kinds = m_kind->currentData().toStringList();
    m_help->setText(kinds.contains(QStringLiteral("OnlyInIndex")) ? QStringLiteral("Los encuentras en Scrinium, pero no con otros programas")
                    : kinds.contains(QStringLiteral("Repeated"))  ? QStringLiteral("Scrinium los leyó mal: pulsa «Leer de nuevo»")
                    : kinds.contains(QStringLiteral("Doubtful"))  ? QStringLiteral("Las fórmulas, las tablas y los anuncios también salen como dudosos")
                                                                  : QString());
    const int selected = m_shown;
    QTreeWidgetItem *again = nullptr;
    {
        const QSignalBlocker quiet(m_list);
        m_list->clear();
        QList<QTreeWidgetItem *> rows;
        for (int i = 0; i < m_items.size(); ++i) {
            const Item &item = m_items[i];
            if (!kinds.contains(item.kind()) || (item.accepted() && !m_showAccepted->isChecked())) {
                continue;
            }
            const QString relative = item.source.value(QStringLiteral("relative")).toString();
            const int slash = relative.lastIndexOf(QLatin1Char('/'));
            const double quality = item.source.value(QStringLiteral("wellFormed")).toDouble();
            const double size = item.source.value(QStringLiteral("size")).toDouble();
            const bool doubtful = item.kind() == QLatin1String("Doubtful");
            auto *row = new Row({relative.mid(slash + 1), item.source.value(QStringLiteral("index")).toString(), slash < 0 ? QString() : relative.left(slash), sizeText(size),
                                 troubleOf(item.kind()) + (item.accepted() ? QStringLiteral(" (aceptado)") : QString()), doubtful ? QStringLiteral("%1 %").arg(qRound(quality * 100)) : QString(),
                                 item.problem.isEmpty() ? item.verdict : QStringLiteral("No se pudo leer")});
            row->setData(0, IndexRole, i);
            row->setData(SizeColumn, SortRole, size);
            row->setData(Quality, SortRole, doubtful ? quality : -1);
            row->setTextAlignment(SizeColumn, Qt::AlignRight | Qt::AlignVCenter);
            row->setTextAlignment(Quality, Qt::AlignRight | Qt::AlignVCenter);
            row->setToolTip(0, item.path());
            row->setToolTip(Verdict, item.problem);
            rows.append(row);
            if (i == selected) {
                again = row;
            }
        }
        m_list->addTopLevelItems(rows);
        if (again) {
            m_list->setCurrentItem(again);
        }
    }
    if (!again) {
        showPages(-1, 0);
    }
    updateButtons();
}

QList<int> PdfTextsDialog::chosen() const
{
    QList<int> result;
    const auto rows = m_list->selectedItems();
    for (const auto *row : rows) {
        result.append(row->data(0, IndexRole).toInt());
    }
    return result;
}

QJsonArray PdfTextsDialog::sourcesOf(const QList<Item> &items, const QList<int> &chosen)
{
    QJsonArray list;
    for (const int i : chosen) {
        list.append(items[i].source);
    }
    return list;
}

void PdfTextsDialog::updateButtons()
{
    const QList<int> files = chosen();
    const QList<QJsonObject> kept = chosenOriginals();
    const bool idle = !m_process;
    const auto any = [this, &files](auto wanted) { return std::any_of(files.begin(), files.end(), [this, &wanted](int i) { return wanted(m_items[i]); }); };
    const auto placed = [&kept] { return std::any_of(kept.begin(), kept.end(), [](const QJsonObject &o) { return !o.value(QStringLiteral("path")).toString().isEmpty(); }); };
    m_search->setEnabled(idle && m_bases->anySelected());
    m_check->setEnabled(idle && any([](const Item &i) { return i.kind() != QLatin1String("Repeated"); }));
    m_reread->setEnabled(idle && any([](const Item &i) { return i.kind() == QLatin1String("Repeated"); }));
    m_replace->setEnabled(idle && any([](const Item &i) { return i.better; }));
    m_accept->setEnabled(idle && !files.isEmpty());
    if (m_running != m_accept) {
        m_accept->setText(!files.isEmpty() && !any([](const Item &i) { return !i.accepted(); }) ? QStringLiteral("Quitar el aceptado") : QStringLiteral("Aceptar"));
    }
    m_open->setEnabled(files.size() == 1);
    m_reveal->setEnabled(files.size() == 1);
    m_openOriginal->setEnabled(kept.size() == 1);
    m_openCurrent->setEnabled(kept.size() == 1 && placed());
    m_recover->setEnabled(idle && placed());
    m_delete->setEnabled(idle && !kept.isEmpty());
    m_kind->setEnabled(idle);
    m_bases->setEnabled(idle);
    m_progress->setVisible(!idle);
    if (m_running) {
        m_running->setEnabled(true); // it says «Parar»
    }
}

void PdfTextsDialog::openPath(const QString &path)
{
    if (!QFileInfo::exists(path)) {
        m_status->setText(QStringLiteral("Ya no está en su sitio: ") + path);
        return;
    }
    QDesktopServices::openUrl(QUrl::fromLocalFile(path));
}

void PdfTextsDialog::toggleAccepted()
{
    if (m_process) {
        search();
        return;
    }
    const QList<int> files = chosen();
    const bool accept = std::any_of(files.begin(), files.end(), [this](int i) { return !m_items[i].accepted(); });
    run(m_accept, {accept ? QStringLiteral("--accept") : QStringLiteral("--unaccept")}, sourcesOf(m_items, files), [](const QJsonObject &) {}, [this, files, accept](int exitCode, const QString &error) {
        if (exitCode != 0) {
            m_status->setText(QStringLiteral("No se pudo guardar: ") + error);
            return;
        }
        for (const int i : files) {
            m_items[i].source.insert(QStringLiteral("accepted"), accept);
        }
        rebuild();
        m_status->setText(accept ? count(files.size(), "PDF aceptado: no volverá a salir mientras no cambie.", "PDF aceptados: no volverán a salir mientras no cambien.")
                                 : count(files.size(), "PDF vuelve a la lista.", "PDF vuelven a la lista."));
    });
}

void PdfTextsDialog::reread()
{
    if (m_process) {
        search();
        return;
    }
    QList<int> files = chosen();
    files.removeIf([this](int i) { return m_items[i].kind() != QLatin1String("Repeated"); });
    m_status->setText(QStringLiteral("Leyendo de nuevo…"));
    auto reply = std::make_shared<QJsonObject>();
    run(m_reread, {QStringLiteral("--reread")}, sourcesOf(m_items, files), [reply](const QJsonObject &line) { *reply = line; }, [this, reply](int exitCode, const QString &error) {
        if (!m_stopped && exitCode != 0) {
            m_status->setText(QStringLiteral("Error: ") + error);
            return;
        }
        const int failed = reply->value(QStringLiteral("failed")).toInt();
        search(m_stopped ? QStringLiteral("Lectura detenida; lo leído queda guardado. ")
                         : count(reply->value(QStringLiteral("read")).toInt(), "PDF leído de nuevo", "PDF leídos de nuevo") + (failed > 0 ? QStringLiteral("; %1 no se pudieron leer").arg(failed) : QString()) + QStringLiteral(". "));
    });
}

// ---- The comparison ----

void PdfTextsDialog::check()
{
    if (m_process) {
        search();
        return;
    }
    QList<int> files = chosen();
    files.removeIf([this](int i) { return m_items[i].kind() == QLatin1String("Repeated"); });
    m_status->setText(QStringLiteral("Leyendo las páginas…"));
    auto verdicts = std::make_shared<QStringList>();
    run(m_check, {QStringLiteral("--check"), QStringLiteral("--pictures"), m_pictures.path()}, sourcesOf(m_items, files), [this, verdicts](const QJsonObject &line) {
        const QString path = line.value(QStringLiteral("path")).toString();
        const QString problem = line.value(QStringLiteral("problem")).toString();
        verdicts->append(problem.isEmpty() ? line.value(QStringLiteral("verdict")).toString() : QStringLiteral("No se pudo leer"));
        for (int i = 0; i < m_items.size(); ++i) { // a file can be in two bases
            Item &item = m_items[i];
            if (item.path() != path) {
                continue;
            }
            item.problem = problem;
            item.verdict = line.value(QStringLiteral("verdict")).toString();
            item.better = line.value(QStringLiteral("better")).toBool();
            item.pages = line.value(QStringLiteral("pages")).toArray();
            for (int r = 0; r < m_list->topLevelItemCount(); ++r) {
                auto *row = m_list->topLevelItem(r);
                if (row->data(0, IndexRole).toInt() == i) {
                    row->setText(Verdict, verdicts->last());
                    row->setToolTip(Verdict, problem);
                    break;
                }
            }
            if (i == m_shown) {
                showPages(i, 0);
            }
        }
    }, [this, verdicts, files](int exitCode, const QString &error) {
        if (m_stopped) {
            m_status->setText(QStringLiteral("Comprobación detenida: %1 de %2.").arg(verdicts->size()).arg(files.size()));
        } else if (exitCode != 0) {
            m_status->setText(QStringLiteral("Error al comprobar: ") + error);
        } else if (files.size() == 1) {
            const Item &item = m_items[files.first()];
            m_status->setText(QFileInfo(item.path()).fileName() + QStringLiteral(": ") + verdicts->value(0).toLower() + (item.problem.isEmpty() ? QString() : QStringLiteral(" (%1)").arg(item.problem)));
        } else {
            QStringList parts, kinds = *verdicts;
            kinds.removeDuplicates();
            for (const QString &kind : std::as_const(kinds)) {
                parts << QStringLiteral("%1: %2").arg(kind).arg(verdicts->count(kind));
            }
            m_status->setText(QStringLiteral("%1 PDF comprobados. ").arg(verdicts->size()) + parts.join(QStringLiteral(" · ")));
        }
    });
}

void PdfTextsDialog::showPages(int index, int page)
{
    m_shown = index;
    const Item *item = index >= 0 && index < m_items.size() ? &m_items[index] : nullptr;
    const bool any = item && item->problem.isEmpty() && !item->pages.isEmpty();
    m_comparison->setVisible(any);
    m_noComparison->setVisible(!any);
    m_picture->clear();
    m_pagePicture = QPixmap();
    if (!any) {
        m_noComparison->setText(item && !item->problem.isEmpty() ? QStringLiteral("No se pudo leer este PDF: ") + item->problem
                                : item && item->kind() == QLatin1String("Repeated")
                                    ? QStringLiteral("Este PDF dibuja cada letra varias veces y Scrinium las guardó todas («llaa»), así que no se encuentra al buscar.\nEl PDF está bien: no necesita OCR. Pulsa «Leer de nuevo» para guardar bien su texto.")
                                : showingOriginals()
                                    ? QStringLiteral("Abre el original y el actual para compararlos. «Recuperar el anterior» deja el PDF como estaba.\nLos originales no se borran solos: elimínalos cuando estés conforme con los nuevos.")
                                    : QStringLiteral("Selecciona un PDF y pulsa «Comprobar» para ver aquí la página, el texto que tiene y el nuestro."));
        return;
    }
    m_page = qBound(0, page, static_cast<int>(item->pages.size()) - 1);
    const QJsonObject shown = item->pages.at(m_page).toObject();
    const auto text = [&shown](const char *key) { return shown.value(QLatin1String(key)).toString(); };
    m_previous->setEnabled(m_page > 0);
    m_next->setEnabled(m_page < item->pages.size() - 1);
    m_pageText->setText(QStringLiteral("Página %1 (%2 de %3 comprobadas): %4. En conjunto: %5.")
                            .arg(shown.value(QStringLiteral("page")).toInt()).arg(m_page + 1).arg(item->pages.size()).arg(text("verdict"), item->verdict.toLower()));
    m_currentTitle->setText(text("currentTitle"));
    m_oursTitle->setText(text("oursTitle"));
    m_current->setPlainText(text("current").trimmed().isEmpty() ? QStringLiteral("(no tiene)") : text("current"));
    m_ours->setPlainText(text("ours").trimmed().isEmpty() ? QStringLiteral("(no se lee nada)") : text("ours"));
    QPixmap picture(text("picture"));
    if (!picture.isNull()) {
        const int turns = shown.value(QStringLiteral("turns")).toInt();
        if (turns != 0) {
            picture = picture.transformed(QTransform().rotate(90 * turns)); // upright, as it was read
        }
    }
    m_pagePicture = picture;
    fitPicture();
    // The first time, the panel has just been shown and does not know its width yet
    QTimer::singleShot(0, this, &PdfTextsDialog::fitPicture);
}

void PdfTextsDialog::fitPicture()
{
    if (!m_pagePicture.isNull()) {
        const qreal ratio = devicePixelRatioF();
        QPixmap fitted = m_pagePicture.scaledToWidth(qRound(qMax(200, m_pictureArea->viewport()->width()) * ratio), Qt::SmoothTransformation);
        fitted.setDevicePixelRatio(ratio);
        m_picture->setPixmap(fitted);
    }
    m_picture->adjustSize();
}

void PdfTextsDialog::resizeEvent(QResizeEvent *event)
{
    QDialog::resizeEvent(event);
    fitPicture();
}

// ---- Replacing, and going back ----

void PdfTextsDialog::replace()
{
    if (m_process) {
        search();
        return;
    }
    QList<int> files;
    QStringList paths;
    double size = 0;
    for (const int i : chosen()) {
        if (m_items[i].better && !paths.contains(m_items[i].path())) {
            files.append(i);
            paths.append(m_items[i].path());
            size += m_items[i].source.value(QStringLiteral("size")).toDouble();
        }
    }
    const bool one = files.size() == 1;
    const QString question = (one ? QStringLiteral("«%1» se cambiará por una copia igual, pero con nuestro texto.").arg(QFileInfo(paths.first()).fileName())
                                  : QStringLiteral("%1 PDF se cambiarán por copias iguales, pero con nuestro texto.").arg(files.size()))
        + QStringLiteral("\n\nSe leen todas las páginas, así que puede tardar. %1 (%2) y podrás %3 en «Reemplazados».")
              .arg(one ? QStringLiteral("El original se guarda") : QStringLiteral("Los originales se guardan"), sizeText(size), one ? QStringLiteral("recuperarlo") : QStringLiteral("recuperarlos"))
        + QStringLiteral("\n\nSi %1 en Okular, ciérralo antes: al guardar allí se perdería el cambio.").arg(one ? QStringLiteral("lo tienes abierto") : QStringLiteral("tienes alguno abierto"));
    if (!confirm(this, QStringLiteral("Reemplazar PDF"), question, QStringLiteral("Reemplazar"))) {
        return;
    }
    m_status->setText(QStringLiteral("Preparando…"));
    auto notes = std::make_shared<QStringList>();
    auto problems = std::make_shared<QStringList>();
    auto replaced = std::make_shared<QStringList>();
    run(m_replace, {QStringLiteral("--replace")}, sourcesOf(m_items, files), [notes, problems, replaced](const QJsonObject &line) {
        const QString path = line.value(QStringLiteral("path")).toString();
        if (line.value(QStringLiteral("replaced")).toBool()) {
            replaced->append(path);
            notes->append(QFileInfo(path).fileName() + QStringLiteral(" reemplazado: ") + line.value(QStringLiteral("note")).toString());
        } else {
            problems->append(QFileInfo(path).fileName() + QStringLiteral(": ") + line.value(QStringLiteral("problem")).toString());
        }
    }, [this, notes, problems, replaced](int exitCode, const QString &error) {
        m_items.removeIf([&replaced](const Item &item) { return replaced->contains(item.path()); });
        m_shown = -1; // the places have changed
        rebuild();
        if (!replaced->isEmpty()) {
            Q_EMIT filesChanged();
        }
        QString text = m_stopped ? QStringLiteral("Detenido. ") : exitCode != 0 ? QStringLiteral("Error: %1. ").arg(error) : QString();
        text += notes->size() == 1 ? notes->first() + QStringLiteral(". ") : notes->size() > 1 ? QStringLiteral("%1 PDF reemplazados. ").arg(notes->size()) : QString();
        if (!problems->isEmpty()) {
            text += (problems->size() == 1 ? QStringLiteral("Sin cambiar, ") : QStringLiteral("%1 sin cambiar: ").arg(problems->size())) + problems->join(QStringLiteral(" · "));
        }
        m_status->setText(text);
    });
}

void PdfTextsDialog::showOriginals()
{
    m_core->run({QStringLiteral("pdf-texts"), QStringLiteral("--originals"), QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        if (!showingOriginals()) {
            return;
        }
        m_originals->clear();
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            m_help->setText(QStringLiteral("No se puede leer la carpeta de originales: ") + QString::fromUtf8(err).trimmed());
            return;
        }
        double total = 0;
        const auto files = reply.value(QStringLiteral("originals")).toArray();
        for (const auto &value : files) {
            const QJsonObject file = value.toObject();
            const QString path = file.value(QStringLiteral("path")).toString();
            const QDateTime when = QDateTime::fromString(file.value(QStringLiteral("replaced")).toString(), Qt::ISODate);
            const double size = file.value(QStringLiteral("size")).toDouble();
            total += size;
            auto *row = new Row({path.isEmpty() ? file.value(QStringLiteral("file")).toString() : QFileInfo(path).fileName(), path.isEmpty() ? QStringLiteral("(no se sabe dónde estaba)") : QFileInfo(path).path(),
                                 QLocale().toString(when, QLocale::ShortFormat), sizeText(size), file.value(QStringLiteral("note")).toString()});
            row->setData(0, IndexRole, file);
            row->setData(2, SortRole, static_cast<double>(when.toSecsSinceEpoch()));
            row->setData(3, SortRole, size);
            row->setTextAlignment(3, Qt::AlignRight | Qt::AlignVCenter);
            row->setToolTip(0, path);
            row->setToolTip(4, file.value(QStringLiteral("note")).toString());
            m_originals->addTopLevelItem(row);
        }
        m_help->setText(files.isEmpty() ? QStringLiteral("No hay ninguno") : count(files.size(), "original guardado, ocupa ", "originales guardados, ocupan ") + sizeText(total));
        m_help->setToolTip(reply.value(QStringLiteral("folder")).toString());
        updateButtons();
    });
}

QList<QJsonObject> PdfTextsDialog::chosenOriginals() const
{
    QList<QJsonObject> result;
    const auto rows = m_originals->selectedItems();
    for (const auto *row : rows) {
        result.append(row->data(0, IndexRole).toJsonObject());
    }
    return result;
}

void PdfTextsDialog::recover()
{
    if (m_process) {
        search();
        return;
    }
    QJsonArray names;
    QString name;
    for (const QJsonObject &file : chosenOriginals()) {
        if (!file.value(QStringLiteral("path")).toString().isEmpty()) {
            names.append(file.value(QStringLiteral("file")));
            name = QFileInfo(file.value(QStringLiteral("path")).toString()).fileName();
        }
    }
    m_status->setText(QStringLiteral("Mirando si han cambiado…"));
    auto changed = std::make_shared<int>(0);
    run(m_recover, {QStringLiteral("--originals"), QStringLiteral("--states")}, names, [changed](const QJsonObject &line) {
        *changed += line.value(QStringLiteral("state")).toString() == QLatin1String("Changed") ? 1 : 0;
    }, [this, names, name, changed](int exitCode, const QString &error) {
        m_status->setText(m_stopped || exitCode == 0 ? QString() : QStringLiteral("Error: ") + error);
        if (m_stopped || exitCode != 0) {
            return;
        }
        QString text = (names.size() == 1 ? QStringLiteral("«%1» volverá a ser el original").arg(name) : QStringLiteral("%1 PDF volverán a ser los originales").arg(names.size()))
            + QStringLiteral(" y el que hay ahora irá a la papelera.");
        if (*changed > 0) {
            text += QStringLiteral("\n\nATENCIÓN: %1 después de reemplazarlo. Lo añadido desde entonces (notas, subrayados) no está en el original.")
                        .arg(names.size() == 1 ? QStringLiteral("se ha cambiado") : *changed == 1 ? QStringLiteral("uno se ha cambiado") : QStringLiteral("%1 se han cambiado").arg(*changed));
        }
        if (!confirm(this, QStringLiteral("Recuperar el anterior"), text, QStringLiteral("Recuperar"))) {
            return;
        }
        auto done = std::make_shared<int>(0);
        auto problems = std::make_shared<QStringList>();
        run(m_recover, {QStringLiteral("--originals"), QStringLiteral("--recover")}, names, [done, problems](const QJsonObject &line) {
            if (line.value(QStringLiteral("recovered")).toBool()) {
                ++*done;
            }
            const QString problem = line.value(QStringLiteral("problem")).toString() + line.value(QStringLiteral("warning")).toString();
            if (!problem.isEmpty()) {
                problems->append(QFileInfo(line.value(QStringLiteral("path")).toString()).fileName() + QStringLiteral(": ") + problem);
            }
        }, [this, done, problems](int code, const QString &failure) {
            rebuild();
            if (*done > 0) {
                Q_EMIT filesChanged();
            }
            m_status->setText((m_stopped ? QStringLiteral("Detenido. ") : code != 0 ? QStringLiteral("Error: %1. ").arg(failure) : QString())
                              + (*done > 0 ? count(*done, "PDF recuperado. ", "PDF recuperados. ") : QString()) + problems->join(QStringLiteral(" · ")));
        });
    });
}

void PdfTextsDialog::deleteOriginals()
{
    if (m_process) {
        search();
        return;
    }
    QJsonArray names;
    double size = 0;
    QString name;
    for (const QJsonObject &file : chosenOriginals()) {
        names.append(file.value(QStringLiteral("file")));
        size += file.value(QStringLiteral("size")).toDouble();
        name = QFileInfo(file.value(QStringLiteral("path")).toString()).fileName();
    }
    const QString text = (names.size() == 1 ? QStringLiteral("El original de «%1» se borrará").arg(name) : QStringLiteral("%1 originales se borrarán").arg(names.size()))
        + QStringLiteral(" para siempre (%1), sin pasar por la papelera. Los PDF que hay ahora en tus carpetas no se tocan.").arg(sizeText(size));
    if (!confirm(this, QStringLiteral("Eliminar originales"), text, QStringLiteral("Eliminar definitivamente"), true)) {
        return;
    }
    run(m_delete, {QStringLiteral("--originals"), QStringLiteral("--delete")}, names, [](const QJsonObject &) {}, [this, names, size](int exitCode, const QString &error) {
        rebuild();
        m_status->setText(exitCode != 0 ? QStringLiteral("No se pudo eliminar: ") + error : count(names.size(), "original eliminado", "originales eliminados") + QStringLiteral(": %1 libres.").arg(sizeText(size)));
    });
}
