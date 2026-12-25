#include "SubfolderBasesDialog.h"

#include "CoreClient.h"

#include <QCheckBox>
#include <QComboBox>
#include <QDialogButtonBox>
#include <QFileInfo>
#include <QHBoxLayout>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QListWidget>
#include <QPushButton>
#include <QVBoxLayout>

SubfolderBasesDialog::SubfolderBasesDialog(CoreClient *core, const QString &folder, const QStringList &groups, QWidget *parent)
    : QDialog(parent)
    , m_folder(folder)
{
    setWindowTitle(QStringLiteral("Una base por cada subcarpeta"));
    resize(520, 480);
    auto *layout = new QVBoxLayout(this);
    auto *help = new QLabel(QStringLiteral("Cada subcarpeta marcada de «%1» será una base con su propio índice. No se mueve ni se copia nada.").arg(QFileInfo(folder).fileName()), this);
    help->setWordWrap(true);
    layout->addWidget(help);
    m_list = new QListWidget(this);
    layout->addWidget(m_list, 1);
    m_note = new QLabel(this);
    m_note->setWordWrap(true);
    layout->addWidget(m_note);
    auto *row = new QHBoxLayout;
    m_useGroup = new QCheckBox(QStringLiteral("Juntarlas en el grupo:"), this);
    m_useGroup->setChecked(true);
    m_group = new QComboBox(this);
    m_group->setEditable(true);
    m_group->addItems(groups);
    row->addWidget(m_useGroup);
    row->addWidget(m_group, 1);
    layout->addLayout(row);
    m_local = new QCheckBox(QStringLiteral("Solo en este equipo (no pasan a la configuración compartida)"), this);
    layout->addWidget(m_local);
    m_removeParent = new QCheckBox(QStringLiteral("Quitar de la lista la base grande"), this);
    m_removeParent->hide();
    layout->addWidget(m_removeParent);
    m_removeNote = new QLabel(QStringLiteral("Si la quitas, se borra también su índice, y no podrás buscar en esos documentos hasta crear los de las bases nuevas. "
                                             "Si la dejas, todo saldrá dos veces al buscar hasta que la quites."), this);
    m_removeNote->setWordWrap(true);
    m_removeNote->hide();
    layout->addWidget(m_removeNote);
    auto *buttons = new QDialogButtonBox(QDialogButtonBox::Ok | QDialogButtonBox::Cancel, this);
    m_accept = buttons->button(QDialogButtonBox::Ok);
    m_accept->setText(QStringLiteral("Crear las bases"));
    layout->addWidget(buttons);
    connect(buttons, &QDialogButtonBox::accepted, this, &QDialog::accept);
    connect(buttons, &QDialogButtonBox::rejected, this, &QDialog::reject);
    connect(m_useGroup, &QCheckBox::toggled, this, [this](bool on) { m_group->setEnabled(on); updateAccept(); });
    connect(m_group, &QComboBox::editTextChanged, this, [this] { updateAccept(); });
    connect(m_list, &QListWidget::itemChanged, this, [this] { updateAccept(); });
    updateAccept();

    core->run({QStringLiteral("bases"), QStringLiteral("subfolders"), folder, QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            m_note->setText(QString::fromUtf8(err).trimmed());
            return;
        }
        m_group->setEditText(reply.value(QStringLiteral("suggested")).toString());
        for (const QJsonValue &value : reply.value(QStringLiteral("folders")).toArray()) {
            const QJsonObject o = value.toObject();
            const bool isBase = o.value(QStringLiteral("isBase")).toBool();
            auto *item = new QListWidgetItem(o.value(QStringLiteral("name")).toString() + (isBase ? QStringLiteral("  (ya es una base: solo entra en el grupo)") : QString()), m_list);
            item->setData(Qt::UserRole, o.value(QStringLiteral("path")).toString());
            item->setFlags(Qt::ItemIsEnabled | Qt::ItemIsUserCheckable);
            item->setCheckState(Qt::Checked);
        }
        const int loose = reply.value(QStringLiteral("looseFiles")).toInt();
        QStringList notes;
        if (m_list->count() == 0) {
            notes << QStringLiteral("Esa carpeta no tiene subcarpetas.");
        }
        if (loose > 0) {
            notes << QStringLiteral("Hay %1 fichero(s) sueltos en la carpeta: no estarían en ninguna de estas bases.").arg(loose);
        }
        if (reply.value(QStringLiteral("isBase")).toBool()) {
            if (reply.value(QStringLiteral("canRemoveParent")).toBool()) {
                m_removeParent->show();
                m_removeNote->show();
            } else {
                notes << QStringLiteral("La carpeta ya es una base de la configuración compartida: para quitarla, usa Windows o el Mac.");
            }
        }
        m_note->setText(notes.join(QLatin1Char('\n')));
        updateAccept();
    });
}

void SubfolderBasesDialog::updateAccept()
{
    bool any = false;
    for (int i = 0; i < m_list->count(); ++i) {
        any = any || m_list->item(i)->checkState() == Qt::Checked;
    }
    m_accept->setEnabled(any && (!m_useGroup->isChecked() || !m_group->currentText().trimmed().isEmpty()));
}

QStringList SubfolderBasesDialog::arguments() const
{
    QStringList arguments{QStringLiteral("bases"), QStringLiteral("subfolders"), m_folder, QStringLiteral("--add")};
    for (int i = 0; i < m_list->count(); ++i) {
        if (m_list->item(i)->checkState() == Qt::Checked) {
            arguments << QStringLiteral("--only") << m_list->item(i)->data(Qt::UserRole).toString();
        }
    }
    if (m_useGroup->isChecked()) {
        arguments << QStringLiteral("--group") << m_group->currentText().trimmed();
    }
    if (m_local->isChecked()) {
        arguments << QStringLiteral("--local");
    }
    if (removesParent()) {
        arguments << QStringLiteral("--remove-parent");
    }
    return arguments;
}

bool SubfolderBasesDialog::removesParent() const
{
    return m_removeParent->isChecked();
}

bool SubfolderBasesDialog::isInChosen(const QString &folder) const
{
    for (int i = 0; i < m_list->count(); ++i) {
        const QString path = m_list->item(i)->data(Qt::UserRole).toString();
        if (m_list->item(i)->checkState() == Qt::Checked && (folder == path || folder.startsWith(path + QLatin1Char('/')))) {
            return true;
        }
    }
    return false;
}
