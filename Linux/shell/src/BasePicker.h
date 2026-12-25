#pragma once

#include <QStringList>
#include <QWidget>

class CoreClient;
class QComboBox;
class QListWidget;
class QPushButton;

/// A checklist of the bases (and, optionally, the Inbox) to work on: what the Verify, Duplicates and Ask windows scan. The choice is remembered per window.
class BasePicker : public QWidget
{
    Q_OBJECT
public:
    /// \a key names the window in the saved settings; \a onlyIndexed hides bases without an index; \a withInbox adds the Inbox.
    BasePicker(CoreClient *core, const QString &key, bool onlyIndexed, bool withInbox, QWidget *parent = nullptr);

    QStringList selectedNames() const;
    QStringList selectedRoots() const;
    bool allSelected() const;
    bool anySelected() const { return !selectedNames().isEmpty(); }

    /// Marks only the bases of \a group, now or once the list is read. It is not remembered: it comes from what is open.
    void selectGroup(const QString &group);

    /// «--base NAME» for each chosen base, or nothing when all of them are chosen (the core's default).
    QStringList nameArguments() const;

Q_SIGNALS:
    void selectionChanged();

private:
    void save();
    void updateToggle();
    QString selectedGroup() const;

    QString m_key;
    QListWidget *m_list;
    QPushButton *m_toggle;
    QComboBox *m_group;
    QString m_wantedGroup;
    bool m_loading = true;
};
