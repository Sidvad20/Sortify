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
        readonly Theme theme = Theme.FromSystem();
        readonly float s;

        readonly Label title = new Label { Text = "Sortify", AutoSize = true };
        readonly Label subtitle = new Label { Text = "Split photos and videos into folders by date, each about the same size.", AutoSize = true };
        readonly FolderCard folderCard = new FolderCard();
        readonly Label partsLabel = new Label { Text = "Number of folders", AutoSize = true };
        readonly PartsPicker picker = new PartsPicker();
        readonly PartsView view = new PartsView();
        readonly ProgressLine progress = new ProgressLine();
        readonly Label status = new Label { AutoEllipsis = true };
        readonly RoundButton undoButton = new RoundButton { Text = "Undo last move", Kind = ButtonKind.Ghost };
        readonly RoundButton moveButton = new RoundButton { Text = "Move files", Kind = ButtonKind.Primary };

        Plan plan;
        bool busy;
        int previewVersion;

        public MainForm(string startFolder = null)
        {
            AutoScaleMode = AutoScaleMode.None;
            s = PaintedControl.DeviceDpiScale(this);
            Text = "Sortify";
            BackColor = theme.Background;
            ForeColor = theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            // Fit small or highly-scaled screens: never taller or wider than the free screen area.
            var area = Screen.PrimaryScreen.WorkingArea;
            int chromeH = SystemInformation.CaptionHeight + 2 * SystemInformation.FrameBorderSize.Height + (int)(8 * s);
            ClientSize = new Size(Math.Min((int)(760 * s), area.Width - (int)(40 * s)),
                                  Math.Min((int)(620 * s), area.Height - chromeH - (int)(20 * s)));
            MinimumSize = new Size(Math.Min((int)(560 * s), area.Width), Math.Min((int)(480 * s), area.Height));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            string family = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
            Font = new Font(family, 10f);
            var small = new Font(family, 9f);
            title.Font = new Font(family, 22f, FontStyle.Bold);
            subtitle.Font = new Font(family, 10f);
            subtitle.ForeColor = theme.Muted;
            partsLabel.ForeColor = theme.Text;
            status.ForeColor = theme.Muted;
            status.Font = small;

            foreach (var c in new PaintedControl[] { folderCard, picker, view, progress, undoButton, moveButton })
                c.Theme = theme;
            folderCard.Font = new Font(family, 11f, FontStyle.Bold);
            folderCard.SmallFont = small;
            view.Font = Font;
            view.SmallFont = small;
            view.BoldFont = new Font(family, 10f, FontStyle.Bold);
            view.EmptyMessage = "Choose a folder to see how your photos will be split.\nNothing is moved until you click \"Move files\".";
            moveButton.Font = new Font(family, 10f, FontStyle.Bold);
            undoButton.Font = Font;
            moveButton.Enabled = false;
            undoButton.Visible = false;
            progress.Value = 0;

            Controls.AddRange(new Control[] { title, subtitle, folderCard, partsLabel, picker, view, progress, status, undoButton, moveButton });

            folderCard.Click += (o, e) => ChooseFolder();
            folderCard.FolderDropped += (o, f) => SetFolder(f);
            picker.ValueChanged += async (o, e) => await Preview();
            moveButton.Click += async (o, e) => await MoveFiles();
            undoButton.Click += async (o, e) => await UndoMove();

            if (startFolder != null && Directory.Exists(startFolder))
                Shown += (o, e) => SetFolder(startFolder);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyTitleBar(this);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (s == 0) return;
            int pad = (int)(28 * s), w = ClientSize.Width - 2 * pad;
            int y = (int)(22 * s);
            title.Location = new Point(pad - (int)(3 * s), y);
            y = title.Bottom + (int)(2 * s);
            subtitle.Location = new Point(pad, y);
            y = subtitle.Bottom + (int)(20 * s);

            folderCard.Bounds = new Rectangle(pad, y, w, (int)(72 * s));
            y = folderCard.Bottom + (int)(18 * s);

            int pickerH = (int)(38 * s), pickerW = (int)(300 * s);
            picker.Bounds = new Rectangle(pad + w - pickerW, y, pickerW, pickerH);
            partsLabel.Location = new Point(pad, y + (pickerH - partsLabel.Height) / 2);
            y = picker.Bottom + (int)(18 * s);

            int btnH = (int)(42 * s);
            int footerY = ClientSize.Height - pad - btnH + (int)(6 * s);
            moveButton.Bounds = new Rectangle(pad + w - (int)(150 * s), footerY, (int)(150 * s), btnH);
            undoButton.Bounds = new Rectangle(moveButton.Left - (int)(150 * s), footerY, (int)(142 * s), btnH);
            progress.Bounds = new Rectangle(pad, footerY - (int)(18 * s), w, (int)(5 * s));
            int statusRight = (undoButton.Visible ? undoButton.Left : moveButton.Left) - (int)(12 * s);
            status.Bounds = new Rectangle(pad, footerY, statusRight - pad, btnH);
            status.TextAlign = ContentAlignment.MiddleLeft;

            view.Bounds = new Rectangle(pad, y, w, progress.Top - (int)(14 * s) - y);
        }

        void ChooseFolder()
        {
            if (busy) return;
            using (var dlg = new FolderBrowserDialog { Description = "Choose the folder with your photos and videos", ShowNewFolderButton = false })
            {
                if (folderCard.Folder != null) dlg.SelectedPath = folderCard.Folder;
                if (dlg.ShowDialog(this) == DialogResult.OK) SetFolder(dlg.SelectedPath);
            }
        }

        async void SetFolder(string folder)
        {
            if (busy) return;
            folderCard.Folder = folder;
            folderCard.Invalidate();
            RefreshButtons();
            await Preview();
        }

        void RefreshButtons()
        {
            moveButton.Enabled = !busy && plan != null;
            undoButton.Visible = !busy && Splitter.CanUndo(folderCard.Folder);
            folderCard.Enabled = picker.Enabled = !busy;
            UseWaitCursor = busy;
            PerformLayout();
        }

        async Task Preview()
        {
            string folder = folderCard.Folder;
            if (busy || folder == null) return;
            if (!Directory.Exists(folder)) { status.Text = "That folder can't be found."; return; }
            int parts = picker.Value;
            int version = ++previewVersion;
            plan = null;
            RefreshButtons();
            progress.Value = -1;
            status.Text = "Looking at your files...";
            try
            {
                var p = await Task.Run(() => Splitter.MakePlan(folder, parts));
                if (version != previewVersion) return;   // a newer preview started meanwhile
                if (p.TotalFiles == 0)
                {
                    view.EmptyMessage = "There are no photos or videos directly inside this folder.";
                    view.SetParts(Enumerable.Empty<Part>());
                    status.Text = "";
                }
                else
                {
                    plan = p;
                    view.SetParts(p.Parts.Where(x => x.Groups.Count > 0));
                    status.Text = string.Format("{0:N0} files  ·  {1}  ·  Preview only, nothing moved yet",
                        p.TotalFiles, Splitter.FormatSize(p.TotalSize));
                }
            }
            catch (Exception ex)
            {
                if (version == previewVersion) status.Text = "Something went wrong: " + ex.Message;
            }
            finally
            {
                if (version == previewVersion) progress.Value = 0;
                RefreshButtons();
            }
        }

        async Task MoveFiles()
        {
            if (plan == null || busy) return;
            var p = plan;
            int count = p.Parts.Count(x => x.Groups.Count > 0);
            if (MessageBox.Show(this,
                    string.Format("Move {0:N0} files into {1} folders?\n\nYou can put everything back later with \"Undo last move\".", p.TotalFiles, count),
                    "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            busy = true;
            RefreshButtons();
            var prog = new Progress<int>(n =>
            {
                progress.Value = Math.Max(0.001, (double)n / p.TotalFiles);
                status.Text = string.Format("Moving {0:N0} of {1:N0}...", n, p.TotalFiles);
            });
            try
            {
                var r = await Task.Run(() => Splitter.Execute(p, prog));
                plan = null;
                view.EmptyMessage = string.Format("Done! {0:N0} files are now in {1} folders.", r.Moved, count);
                view.SetParts(Enumerable.Empty<Part>());
                Finish("Done! Moved " + r.Moved.ToString("N0") + " files.", r);
            }
            catch (Exception ex) { status.Text = "Something went wrong: " + ex.Message; }
            finally { busy = false; progress.Value = 0; RefreshButtons(); }
        }

        async Task UndoMove()
        {
            string folder = folderCard.Folder;
            if (busy || !Splitter.CanUndo(folder)) return;
            int count = Splitter.UndoCount(folder);
            if (MessageBox.Show(this, string.Format("Move {0:N0} files back to where they were?", count),
                    "Sortify", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            busy = true;
            plan = null;
            RefreshButtons();
            var prog = new Progress<int>(n =>
            {
                progress.Value = Math.Max(0.001, (double)n / Math.Max(1, count));
                status.Text = string.Format("Putting back {0:N0} of {1:N0}...", n, count);
            });
            bool ok = false;
            try
            {
                var r = await Task.Run(() => Splitter.Undo(folder, prog));
                Finish("Done! Put back " + r.Moved.ToString("N0") + " files.", r);
                ok = true;
            }
            catch (Exception ex) { status.Text = "Something went wrong: " + ex.Message; }
            finally { busy = false; progress.Value = 0; RefreshButtons(); }
            if (ok)
            {
                string msg = status.Text;
                await Preview();
                status.Text = msg;
            }
        }

        void Finish(string message, MoveResult r)
        {
            status.Text = message + (r.Skipped > 0 ? "  " + r.Skipped + " skipped." : "");
            if (r.Skipped > 0)
                MessageBox.Show(this, message + "\n\nThese files were skipped:\n" + string.Join("\n", r.Problems.Take(15)) +
                    (r.Problems.Count > 15 ? "\n..." : ""), "Sortify", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // A folder can be passed in, e.g. by dragging it onto Sortify.exe.
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }
}
