#include "BasePicker.h"

#include "CoreClient.h"

#include <QComboBox>
#include <QHBoxLayout>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QListWidget>
#include <QPushButton>
#include <QSettings>
#include <QVBoxLayout>

namespace
{
constexpr int RootRole = Qt::UserRole + 1;
constexpr int GroupRole = Qt::UserRole + 2;
}

BasePicker::BasePicker(CoreClient *core, const QString &key, bool onlyIndexed, bool withInbox, QWidget *parent)
    : QWidget(parent)
    , m_key(QStringLiteral("bases-choice/") + key)
{
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    auto *head = new QHBoxLayout;
    head->addWidget(new QLabel(QStringLiteral("Bases (clic para marcar o desmarcar varias):"), this));
    head->addStretch();
    m_toggle = new QPushButton(this);
    m_group = new QComboBox(this);
    m_group->setToolTip(QStringLiteral("Marcar solo las bases de un grupo"));
    m_group->hide(); // until there is a group with bases to mark
    head->addWidget(m_group);
    head->addWidget(m_toggle);
    layout->addLayout(head);
    m_list = new QListWidget(this);
    m_list->setSelectionMode(QAbstractItemView::MultiSelection);
    m_list->setMaximumHeight(120);
    layout->addWidget(m_list);

    // One button for both ways: with something selected it clears the selection, with nothing selected it selects everything
    connect(m_toggle, &QPushButton::clicked, this, [this] {
        if (m_list->selectedItems().isEmpty()) {
            m_list->selectAll();
        } else {
            m_list->clearSelection();
        }
    });
    connect(m_list, &QListWidget::itemSelectionChanged, this, [this] {
        updateToggle();
        if (!m_loading) {
            save();
            Q_EMIT selectionChanged();
        }
    });
    connect(m_group, &QComboBox::activated, this, [this](int index) {
        const QString group = m_group->itemData(index).toString();
        if (!group.isEmpty()) {
            selectGroup(group);
            save();
        }
    });
    updateToggle();

    core->run({QStringLiteral("where"), QStringLiteral("--json")}, this, [this, onlyIndexed, withInbox](int, const QByteArray &out, const QByteArray &) {
        const QJsonArray bases = QJsonDocument::fromJson(out).object().value(QStringLiteral("bases")).toArray();
        const QSettings settings;
        const QStringList chosen = settings.value(m_key).toStringList();
        // A remembered choice only counts while it still names a base that exists (bases come and go); otherwise everything starts selected
        bool remembered = false;
        for (const QJsonValue &value : bases) {
            remembered = remembered || chosen.contains(value.toObject().value(QStringLiteral("name")).toString());
        }
        for (const QJsonValue &value : bases) {
            const QJsonObject base = value.toObject();
            if ((base.value(QStringLiteral("isInbox")).toBool() && !withInbox) || (onlyIndexed && !base.value(QStringLiteral("indexed")).toBool()) || !base.value(QStringLiteral("exists")).toBool()) {
                continue;
            }
            const QString name = base.value(QStringLiteral("name")).toString();
            auto *item = new QListWidgetItem(name, m_list);
            item->setData(RootRole, base.value(QStringLiteral("root")).toString());
            item->setToolTip(base.value(QStringLiteral("root")).toString());
            const QString group = base.value(QStringLiteral("group")).toString();
            item->setData(GroupRole, group);
            if (!group.isEmpty() && m_group->findData(group) < 0) {
                if (m_group->count() == 0) {
                    m_group->addItem(QStringLiteral("Solo un grupo…"));
                }
                m_group->addItem(group, group);
            }
            item->setSelected(!remembered || chosen.contains(name));
        }
        m_list->setMaximumHeight(qBound(48, m_list->count() * 22 + 8, 120));
        m_group->setVisible(m_group->count() > 0);
        m_loading = false;
        if (!m_wantedGroup.isEmpty()) {
            selectGroup(m_wantedGroup);
        }
        updateToggle();
        Q_EMIT selectionChanged();
    });
}

void BasePicker::selectGroup(const QString &group)
{
    if (m_loading) {
        m_wantedGroup = group;
        return;
    }
    if (m_group->findData(group) < 0) {
        return; // none of its bases can be used here (no index yet): the choice stays as it was
    }
    {
        const QSignalBlocker blocker(m_list);
        for (int i = 0; i < m_list->count(); ++i) {
            m_list->item(i)->setSelected(m_list->item(i)->data(GroupRole).toString() == group);
        }
    }
    updateToggle();
    Q_EMIT selectionChanged();
}

/// The group whose bases are exactly the ones marked, or none.
QString BasePicker::selectedGroup() const
{
    QString group;
    for (int i = 0; i < m_list->count(); ++i) {
        if (m_list->item(i)->isSelected()) {
            const QString own = m_list->item(i)->data(GroupRole).toString();
            if (own.isEmpty() || (!group.isEmpty() && own != group)) {
                return QString();
            }
            group = own;
        }
    }
    for (int i = 0; i < m_list->count() && !group.isEmpty(); ++i) {
        if (!m_list->item(i)->isSelected() && m_list->item(i)->data(GroupRole).toString() == group) {
            return QString();
        }
    }
    return group;
}

void BasePicker::updateToggle()
{
    m_group->setCurrentIndex(qMax(0, m_group->findData(selectedGroup(), Qt::UserRole, Qt::MatchExactly | Qt::MatchCaseSensitive)));
    m_toggle->setText(m_list->selectedItems().isEmpty() ? QStringLiteral("Seleccionar todas") : QStringLiteral("Quitar la selección"));
}

QStringList BasePicker::selectedNames() const
{
    QStringList names;
    for (auto *item : m_list->selectedItems()) names << item->text();
    return names;
}

QStringList BasePicker::selectedRoots() const
{
    QStringList roots;
    for (auto *item : m_list->selectedItems()) roots << item->data(RootRole).toString();
    return roots;
}

bool BasePicker::allSelected() const
{
    return m_list->count() > 0 && m_list->selectedItems().size() == m_list->count();
}

QStringList BasePicker::nameArguments() const
{
    QStringList arguments;
    if (!allSelected()) {
        for (const QString &name : selectedNames()) {
            arguments << QStringLiteral("--base") << name;
        }
    }
    return arguments;
}

void BasePicker::save()
{
    QSettings().setValue(m_key, selectedNames());
}
