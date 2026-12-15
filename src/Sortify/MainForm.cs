using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sortify
{
    public class MainForm : Form
    {
        readonly TextBox folderBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        readonly Button browseButton = new Button { Text = "Choose folder...", AutoSize = true };
        readonly NumericUpDown partsBox = new NumericUpDown { Minimum = 1, Maximum = 50, Value = 6, Width = 60 };
        readonly Button previewButton = new Button { Text = "Preview", AutoSize = true };
        readonly Button moveButton = new Button { Text = "Move files", AutoSize = true, Enabled = false };
        readonly Button undoButton = new Button { Text = "Undo last move", AutoSize = true, Enabled = false };
        readonly ListView list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        readonly ProgressBar progressBar = new ProgressBar { Dock = DockStyle.Fill, Height = 18 };
        readonly Label status = new Label { Dock = DockStyle.Fill, AutoSize = true, Text = "Choose the folder with your photos and videos." };

        Plan plan;

        public MainForm()
        {
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Sortify - split photos into folders";
            Font = new Font("Segoe UI", 9.5f);
            ClientSize = new Size(720, 460);
            MinimumSize = new Size(560, 380);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            float scale = 1f;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            list.Columns.Add("Folder that will be created", (int)(360 * scale));
            list.Columns.Add("Files", (int)(90 * scale), HorizontalAlignment.Right);
            list.Columns.Add("Size", (int)(110 * scale), HorizontalAlignment.Right);

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(10, 10, 10, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Folder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            top.Controls.Add(folderBox, 1, 0);
            top.Controls.Add(browseButton, 2, 0);

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 6, 10, 6), WrapContents = false };
            row2.Controls.Add(new Label { Text = "Split into", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            row2.Controls.Add(partsBox);
            row2.Controls.Add(new Label { Text = "folders", AutoSize = true, Margin = new Padding(3, 7, 20, 3) });
            row2.Controls.Add(previewButton);
            row2.Controls.Add(moveButton);
            row2.Controls.Add(undoButton);

            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, Padding = new Padding(10, 4, 10, 10) };
            bottom.Controls.Add(progressBar, 0, 0);
            bottom.Controls.Add(status, 0, 1);

            var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0) };
            middle.Controls.Add(list);

            Controls.Add(middle);
            Controls.Add(bottom);
            Controls.Add(row2);
            Controls.Add(top);

            browseButton.Click += (s, e) => ChooseFolder();
            previewButton.Click += async (s, e) => await Preview();
            moveButton.Click += async (s, e) => await MoveFiles();
            undoButton.Click += async (s, e) => await UndoMove();
            partsBox.ValueChanged += (s, e) => { plan = null; moveButton.Enabled = false; list.Items.Clear(); };
        }

        void ChooseFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choose the folder with your photos and videos", ShowNewFolderButton = false })
            {
                if (Directory.Exists(folderBox.Text)) dlg.SelectedPath = folderBox.Text;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                folderBox.Text = dlg.SelectedPath;
                plan = null;
                list.Items.Clear();
                moveButton.Enabled = false;
                undoButton.Enabled = Splitter.CanUndo(folderBox.Text);
                status.Text = "Click Preview to see how the files will be split. Nothing is moved yet.";
            }
        }

        void SetBusy(bool busy)
        {
            browseButton.Enabled = previewButton.Enabled = partsBox.Enabled = !busy;
            moveButton.Enabled = !busy && plan != null;
            undoButton.Enabled = !busy && Splitter.CanUndo(folderBox.Text);
            UseWaitCursor = busy;
        }

        async Task Preview()
        {
            string folder = folderBox.Text;
            if (!Directory.Exists(folder))
            {
                MessageBox.Show(this, "Please choose a folder first.", "Sortify");
                return;
            }
            int parts = (int)partsBox.Value;
            plan = null;
            list.Items.Clear();
            SetBusy(true);
            progressBar.Style = ProgressBarStyle.Marquee;
            var prog = new Progress<string>(m => status.Text = m);
            try
            {
                var p = await Task.Run(() => Splitter.MakePlan(folder, parts, prog));
                if (p.TotalFiles == 0)
                {
                    status.Text = "There are no files directly inside this folder.";
                }
                else
                {
                    plan = p;
                    foreach (var part in p.Parts.Where(x => x.Groups.Count > 0))
                    {
                        var item = new ListViewItem(part.FolderName);
                        item.SubItems.Add(part.FileCount.ToString("N0"));
                        item.SubItems.Add(Splitter.FormatSize(part.Size));
                        list.Items.Add(item);
                    }
                    status.Text = string.Format("{0:N0} files, {1} in total. This is only a preview. Click \"Move files\" to do it.",
                        p.TotalFiles, Splitter.FormatSize(p.TotalSize));
                }
            }
            catch (Exception ex)
            {
                status.Text = "Something went wrong: " + ex.Message;
            }
            finally
            {
                progressBar.Style = ProgressBarStyle.Blocks;
                progressBar.Value = 0;
                SetBusy(false);
            }
        }

        async Task MoveFiles()
        {
            if (plan == null) return;
            var answer = MessageBox.Show(this,
                string.Format("Move {0:N0} files into {1} folders?\n\nYou can put everything back later with \"Undo last move\".",
                    plan.TotalFiles, plan.Parts.Count(x => x.Groups.Count > 0)),
                "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            var p = plan;
            SetBusy(true);
            progressBar.Maximum = Math.Max(1, p.TotalFiles);
            var prog = new Progress<int>(n =>
            {
                progressBar.Value = Math.Min(n, progressBar.Maximum);
                status.Text = string.Format("Moving... {0:N0} of {1:N0}", n, p.TotalFiles);
            });
            try
            {
                var r = await Task.Run(() => Splitter.Execute(p, prog));
                plan = null;
                ShowResult("Done! Moved " + r.Moved.ToString("N0") + " files.", r);
            }
            catch (Exception ex)
            {
                status.Text = "Something went wrong: " + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        async Task UndoMove()
        {
            string folder = folderBox.Text;
            if (!Splitter.CanUndo(folder)) return;
            int count = Splitter.UndoCount(folder);
            var answer = MessageBox.Show(this,
                string.Format("Move {0:N0} files back to where they were?", count),
                "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            SetBusy(true);
            list.Items.Clear();
            plan = null;
            progressBar.Maximum = Math.Max(1, count);
            var prog = new Progress<int>(n =>
            {
                progressBar.Value = Math.Min(n, progressBar.Maximum);
                status.Text = string.Format("Putting back... {0:N0} of {1:N0}", n, count);
            });
            try
            {
                var r = await Task.Run(() => Splitter.Undo(folder, prog));
                ShowResult("Done! Put back " + r.Moved.ToString("N0") + " files.", r);
            }
            catch (Exception ex)
            {
                status.Text = "Something went wrong: " + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        void ShowResult(string message, MoveResult r)
        {
            status.Text = message + (r.Skipped > 0 ? " " + r.Skipped + " files were skipped." : "");
            if (r.Skipped > 0)
            {
                MessageBox.Show(this, message + "\n\nThese files were skipped:\n" +
                    string.Join("\n", r.Problems.Take(15)) + (r.Problems.Count > 15 ? "\n..." : ""),
                    "Sortify", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show(this, message, "Sortify", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
