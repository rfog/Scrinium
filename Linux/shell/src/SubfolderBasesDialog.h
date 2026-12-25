#pragma once

#include <QDialog>
#include <QStringList>

class CoreClient;
class QCheckBox;
class QComboBox;
class QLabel;
class QListWidget;
class QPushButton;

/// «Una base por cada subcarpeta»: which subfolders become a base of their own, and the group that keeps them together in the tree.
class SubfolderBasesDialog : public QDialog
{
    Q_OBJECT
public:
    SubfolderBasesDialog(CoreClient *core, const QString &folder, const QStringList &groups, QWidget *parent = nullptr);

    /// The order for the core once accepted.
    QStringList arguments() const;

    /// Whether the base of the whole folder goes too.
    bool removesParent() const;
    /// The folder is inside one of the subfolders ticked.
    bool isInChosen(const QString &folder) const;

private:
    void updateAccept();

    QString m_folder;
    QListWidget *m_list;
    QLabel *m_note;
    QCheckBox *m_useGroup;
    QComboBox *m_group;
    QCheckBox *m_local;
    QCheckBox *m_removeParent;
    QLabel *m_removeNote;
    QPushButton *m_accept;
};
