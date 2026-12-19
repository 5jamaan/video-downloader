using System;
using System.Drawing;
using System.Windows.Forms;

namespace VideoIndirici
{
    internal sealed partial class MainForm
    {
        private int BrowserTabLimit
        {
            get { return preferences.BrowserTabs > 0 ? Math.Min(MaxAssistTabs, preferences.BrowserTabs) : MaxAssistTabs; }
        }

        private void ShowSettings()
        {
            using (var dialog = new Form {
                Text = Ui.T("Settings"), Font = Font, ClientSize = new Size(390, 308),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Canvas, Padding = new Padding(12)
            })
            {
                var layout = Grid(1, 23, 29, 24, 29, 24, 29, 32, 38, 38);
                dialog.Controls.Add(layout);
                var language = SelectField("English", "Türkçe");
                language.SelectedIndex = Ui.Language == "tr" ? 1 : 0;
                language.AccessibleName = Ui.T("Language");
                layout.Controls.Add(Caption(Ui.T("Language"), Ink, 10), 0, 0);
                layout.Controls.Add(language, 0, 1);
                var concurrent = SelectField("1", "2", "3", "4", "5", "6", "7", "8");
                concurrent.AccessibleName = Ui.T("Parallel downloads");
                concurrent.SelectedIndex = parallel.SelectedIndex;
                var tabs = SelectField("1", "2", "3", "4", "5", "6", "7", "8");
                tabs.AccessibleName = Ui.T("Browser tab limit");
                tabs.SelectedIndex = BrowserTabLimit - 1;
                layout.Controls.Add(Caption(Ui.T("Parallel downloads"), Ink, 10), 0, 2);
                layout.Controls.Add(concurrent, 0, 3);
                layout.Controls.Add(Caption(Ui.T("Browser tab limit"), Ink, 10), 0, 4);
                layout.Controls.Add(tabs, 0, 5);
                layout.Controls.Add(Caption(Ui.T("The app restarts to apply the new language."), Muted, 10), 0, 6);
                var buttons = Grid(2, 34);
                var cancel = ActionButton(Ui.T("Cancel"));
                var save = ActionButton(Ui.T("Save"), true);
                cancel.DialogResult = DialogResult.Cancel;
                save.DialogResult = DialogResult.OK;
                buttons.Controls.Add(cancel, 0, 0);
                buttons.Controls.Add(save, 1, 0);
                layout.Controls.Add(buttons, 0, 7);
                var browserSetup = ActionButton(Ui.T("Browser connection…"));
                browserSetup.Click += (sender, e) => ShowBrowserSetup();
                layout.Controls.Add(browserSetup, 0, 8);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                string original = preferences.Language;
                int previousLimit = preferences.BrowserTabs;
                string selected = language.SelectedIndex == 1 ? "tr" : "en";
                preferences.Language = selected;
                preferences.BrowserTabs = tabs.SelectedIndex + 1;
                preferences.Save(preferencesPath);
                DownloadPreferences saved = DownloadPreferences.Load(preferencesPath);
                if (saved.Language != selected || saved.BrowserTabs != preferences.BrowserTabs)
                {
                    preferences.Language = original;
                    preferences.BrowserTabs = previousLimit;
                    SetStatus(Ui.T("Could not save settings."), true);
                    return;
                }
                parallel.SelectedIndex = concurrent.SelectedIndex;
                if (Ui.Language == selected)
                    return;
                RestartRequested = true;
                Close();
            }
        }
    }
}
