using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Sortify
{
    /// <summary>Colors for light and dark mode. Follows the Windows app theme.</summary>
    public class Theme
    {
        public Color Background, Card, Border, Text, Muted, Accent, AccentHover, AccentText, Track, Hover;
        public bool Dark;

        public static Theme Light => new Theme
        {
            Background = Color.FromArgb(246, 246, 249),
            Card = Color.White,
            Border = Color.FromArgb(228, 228, 234),
            Text = Color.FromArgb(28, 28, 34),
            Muted = Color.FromArgb(120, 120, 132),
            Accent = Color.FromArgb(91, 91, 214),
            AccentHover = Color.FromArgb(76, 76, 196),
            AccentText = Color.White,
            Track = Color.FromArgb(236, 236, 244),
            Hover = Color.FromArgb(240, 240, 247),
        };

        public static Theme DarkTheme => new Theme
        {
            Dark = true,
            Background = Color.FromArgb(24, 24, 28),
            Card = Color.FromArgb(34, 34, 40),
            Border = Color.FromArgb(52, 52, 60),
            Text = Color.FromArgb(236, 236, 240),
            Muted = Color.FromArgb(150, 150, 162),
            Accent = Color.FromArgb(124, 124, 240),
            AccentHover = Color.FromArgb(142, 142, 248),
            AccentText = Color.White,
            Track = Color.FromArgb(46, 46, 56),
            Hover = Color.FromArgb(44, 44, 52),
        };

        public static Theme FromSystem()
        {
            var forced = Environment.GetEnvironmentVariable("SORTIFY_THEME");
            if (forced == "dark") return DarkTheme;
            if (forced == "light") return Light;
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key?.GetValue("AppsUseLightTheme") is int v && v == 0) return DarkTheme;
                }
            }
            catch { }
            return Light;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Makes the title bar dark on Windows 10 (20H1+) and 11.</summary>
        public void ApplyTitleBar(Form f)
        {
            if (!Dark) return;
            try { int on = 1; DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch { }
        }
    }

    static class Draw
    {
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static void Text(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags flags) =>
            TextRenderer.DrawText(g, s, f, r, c, flags | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    /// <summary>Base for custom-painted controls: double buffered, transparent to the parent color.</summary>
    public class PaintedControl : Control
    {
        public Theme Theme;
        protected bool Hovered, Pressed;

        public PaintedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        }

        protected float S => DeviceDpiScale(this);

        public static float DeviceDpiScale(Control c)
        {
            using (var g = c.CreateGraphics()) return g.DpiX / 96f;
        }

        protected override void OnMouseEnter(EventArgs e) { Hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hovered = false; Pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    }

    public enum ButtonKind { Primary, Secondary, Ghost }

    public class RoundButton : PaintedControl
    {
        public ButtonKind Kind = ButtonKind.Secondary;

        public RoundButton()
        {
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill, border, text;
            switch (Kind)
            {
                case ButtonKind.Primary:
                    fill = !Enabled ? Theme.Track : (Hovered ? Theme.AccentHover : Theme.Accent);
                    border = fill;
                    text = Enabled ? Theme.AccentText : Theme.Muted;
                    break;
                case ButtonKind.Ghost:
                    fill = Hovered && Enabled ? Theme.Hover : (Parent?.BackColor ?? Theme.Background);
                    border = fill;
                    text = Enabled ? Theme.Muted : Theme.Border;
                    break;
                default:
                    fill = Hovered && Enabled ? Theme.Hover : Theme.Card;
                    border = Theme.Border;
                    text = Enabled ? Theme.Text : Theme.Muted;
                    break;
            }
            if (Pressed && Enabled) r.Inflate(-1, -1);
            using (var path = Draw.Round(r, 9 * S))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            if (Focused && ShowFocusCues)
            {
                var fr = RectangleF.Inflate(r, -3, -3);
                using (var path = Draw.Round(fr, 7 * S))
                using (var p = new Pen(Color.FromArgb(120, text)) { DashStyle = DashStyle.Dot })
                    g.DrawPath(p, path);
            }
            Draw.Text(g, Text, Font, text, ClientRectangle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Pill-shaped number picker: 2 3 4 5 6 7 8.</summary>
    public class PartsPicker : PaintedControl
    {
        public int Min = 2, Max = 8;
        /// <summary>Optional text for each option; then Value is the option's index.</summary>
        public string[] Labels;
        int value = 6;
        int hoverIndex = -1;
        public event EventHandler ValueChanged;

        public int Value
        {
            get => value;
            set { if (this.value != value) { this.value = value; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); } }
        }

        public PartsPicker() { Cursor = Cursors.Hand; TabStop = true; }

        int Count => Labels?.Length ?? Max - Min + 1;
        float Cell => (float)Width / Count;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = (int)(e.X / Cell);
            if (i != hoverIndex) { hoverIndex = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (!Enabled) return;
            int i = Math.Max(0, Math.Min(Count - 1, (int)(e.X / Cell)));
            Value = Min + i;
            base.OnMouseClick(e);
        }

        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left && Value > Min) Value--;
            if (e.KeyCode == Keys.Right && Value < Max) Value++;
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Draw.Round(outer, Height / 2f))
            using (var b = new SolidBrush(Theme.Track))
                g.FillPath(b, path);

            for (int i = 0; i < Count; i++)
            {
                var cell = new RectangleF(i * Cell + 3 * S, 3 * S, Cell - 6 * S, Height - 7 * S);
                bool selected = Min + i == value;
                if (selected || (i == hoverIndex && Enabled))
                {
                    using (var path = Draw.Round(cell, cell.Height / 2))
                    using (var b = new SolidBrush(selected ? Theme.Accent : Theme.Hover))
                        g.FillPath(b, path);
                }
                var color = selected ? Theme.AccentText : (Enabled ? Theme.Text : Theme.Muted);
                Draw.Text(g, Labels != null ? Labels[i] : (Min + i).ToString(), Font, color, Rectangle.Round(cell),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if (Focused && ShowFocusCues)
            {
                using (var path = Draw.Round(outer, Height / 2f))
                using (var p = new Pen(Theme.Accent))
                    g.DrawPath(p, path);
            }
        }
    }

    /// <summary>Clickable card that shows the chosen folder. Also accepts a dropped folder.</summary>
    public class FolderCard : PaintedControl
    {
        public string Folder;
        public Font SmallFont;
        public event EventHandler<string> FolderDropped;

        public FolderCard()
        {
            Cursor = Cursors.Hand;
            AllowDrop = true;
            TabStop = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        static string DroppedFolder(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
            var items = (string[])e.Data.GetData(DataFormats.FileDrop);
            return items != null && items.Length == 1 && System.IO.Directory.Exists(items[0]) ? items[0] : null;
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = DroppedFolder(e) != null ? DragDropEffects.Link : DragDropEffects.None;
            Hovered = e.Effect != DragDropEffects.None;
            Invalidate();
            base.OnDragEnter(e);
        }

        protected override void OnDragLeave(EventArgs e) { Hovered = false; Invalidate(); base.OnDragLeave(e); }

        protected override void OnDragDrop(DragEventArgs e)
        {
            Hovered = false;
            var f = DroppedFolder(e);
            if (f != null) FolderDropped?.Invoke(this, f);
            base.OnDragDrop(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Draw.Round(r, 12 * S))
            using (var b = new SolidBrush(Hovered && Enabled ? Theme.Hover : Theme.Card))
            using (var p = new Pen(Hovered && Enabled ? Theme.Accent : Theme.Border) { DashStyle = Folder == null ? DashStyle.Dash : DashStyle.Solid })
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            // Folder icon
            float ix = 18 * S, iy = Height / 2f - 11 * S, iw = 28 * S, ih = 22 * S;
            using (var b = new SolidBrush(Theme.Accent))
            using (var tab = Draw.Round(new RectangleF(ix, iy, iw * 0.45f, ih * 0.4f), 3 * S))
            using (var body = Draw.Round(new RectangleF(ix, iy + ih * 0.18f, iw, ih * 0.82f), 4 * S))
            {
                g.FillPath(b, tab);
                g.FillPath(b, body);
            }

            int tx = (int)(60 * S);
            var right = (int)(110 * S);
            if (Folder == null)
            {
                Draw.Text(g, "Choose a folder", Font, Theme.Text, new Rectangle(tx, 0, Width - tx - right, Height / 2 + (int)(2 * S)),
                    TextFormatFlags.Left | TextFormatFlags.Bottom);
                Draw.Text(g, "Click here, or drag a folder onto this box", SmallFont, Theme.Muted,
                    new Rectangle(tx, Height / 2 + (int)(4 * S), Width - tx - right, Height / 2), TextFormatFlags.Left | TextFormatFlags.Top);
            }
            else
            {
                string name = System.IO.Path.GetFileName(Folder.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(name)) name = Folder;
                Draw.Text(g, name, Font, Theme.Text, new Rectangle(tx, 0, Width - tx - right, Height / 2 + (int)(2 * S)),
                    TextFormatFlags.Left | TextFormatFlags.Bottom);
                Draw.Text(g, Folder, SmallFont, Theme.Muted, new Rectangle(tx, Height / 2 + (int)(4 * S), Width - tx - right, Height / 2),
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.PathEllipsis);
            }
            Draw.Text(g, Folder == null ? "Browse" : "Change", SmallFont, Theme.Accent,
                new Rectangle(Width - right, 0, right - (int)(18 * S), Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>The preview: one row per folder, with a bar showing its size (or how much is moved).</summary>
    public class PartsView : PaintedControl
    {
        public Font SmallFont, BoldFont;
        public string EmptyMessage = "";
        List<Part> parts = new List<Part>();
        int moved = -1;        // files moved so far while moving, -1 when not moving
        float scroll;          // pixels scrolled down

        public PartsView() { SetStyle(ControlStyles.Selectable, true); }

        public void SetParts(IEnumerable<Part> p)
        {
            parts = new List<Part>(p);
            moved = -1;
            scroll = 0;
            Invalidate();
        }

        /// <summary>While moving: how many files are done, in plan order.</summary>
        public int Moved
        {
            get => moved;
            set { moved = value; ScrollToActive(); Invalidate(); }
        }

        float Pad => 18 * S;
        float RowH => 48 * S;
        float ContentH => parts.Count * RowH + 2 * Pad;
        float MaxScroll => Math.Max(0, ContentH - Height);

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll - e.Delta / 120f * RowH));
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseEnter(EventArgs e) { Focus(); base.OnMouseEnter(e); }
        protected override void OnResize(EventArgs e) { scroll = Math.Min(scroll, MaxScroll); base.OnResize(e); }

        void ScrollToActive()
        {
            if (moved < 0) return;
            int before = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (moved < before + parts[i].FileCount || i == parts.Count - 1)
                {
                    float top = Pad + i * RowH;
                    if (top < scroll || top + RowH > scroll + Height)
                        scroll = Math.Max(0, Math.Min(MaxScroll, top - Height / 2f + RowH / 2));
                    return;
                }
                before += parts[i].FileCount;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var cardPath = Draw.Round(card, 12 * S))
            {
                using (var b = new SolidBrush(Theme.Card))
                    g.FillPath(b, cardPath);

                if (parts.Count == 0)
                {
                    Draw.Text(g, EmptyMessage, Font, Theme.Muted, ClientRectangle,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                else
                {
                    var oldClip = g.Clip;
                    g.SetClip(cardPath);
                    PaintRows(g);
                    g.Clip = oldClip;
                }
                using (var p = new Pen(Theme.Border))
                    g.DrawPath(p, cardPath);
            }
        }

        void PaintRows(Graphics g)
        {
            long max = 1;
            foreach (var p in parts) max = Math.Max(max, p.Size);

            float pad = Pad, rowH = RowH;
            float y0 = pad - scroll;
            if (ContentH < Height) y0 = (Height - parts.Count * rowH) / 2;
            int badge = (int)(26 * S);
            int movedBefore = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                float top = y0 + i * rowH;
                int partMoved = moved < 0 ? -1 : Math.Max(0, Math.Min(p.FileCount, moved - movedBefore));
                movedBefore += p.FileCount;
                if (top + rowH < 0 || top > Height) continue;

                bool done = partMoved >= 0 && partMoved == p.FileCount;
                var br = new RectangleF(pad, top + (rowH - badge) / 2, badge, badge);
                using (var b = new SolidBrush(done ? Theme.Accent : Theme.Track))
                    g.FillEllipse(b, br);
                Draw.Text(g, done ? "✓" : p.Number.ToString(), SmallFont, done ? Theme.AccentText : Theme.Accent, Rectangle.Round(br),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                int tx = (int)(pad + badge + 14 * S);
                int sizeW = (int)(150 * S);
                int textW = Width - tx - sizeW - (int)pad;
                int lineTop = (int)(top + rowH / 2 - 20 * S);
                Draw.Text(g, p.Title ?? p.FolderName, Font, Theme.Text, new Rectangle(tx, lineTop, textW, (int)(20 * S)),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                float barY = top + rowH / 2 + 5 * S, barH = 6 * S;
                var track = new RectangleF(tx, barY, textW, barH);
                using (var path = Draw.Round(track, barH / 2))
                using (var b = new SolidBrush(Theme.Track))
                    g.FillPath(b, path);
                float frac = partMoved >= 0 ? (p.FileCount == 0 ? 1 : (float)partMoved / p.FileCount) : (float)p.Size / max;
                if (frac > 0)
                {
                    var fill = new RectangleF(tx, barY, Math.Max(barH, textW * frac), barH);
                    using (var path = Draw.Round(fill, barH / 2))
                    using (var b = new SolidBrush(Theme.Accent))
                        g.FillPath(b, path);
                }

                var sr = new Rectangle(Width - sizeW - (int)pad, (int)top, sizeW, (int)rowH);
                Draw.Text(g, Splitter.FormatSize(p.Size), BoldFont, Theme.Text,
                    new Rectangle(sr.X, lineTop, sr.Width, (int)(20 * S)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                string sub = partMoved >= 0 ? string.Format("{0:N0} of {1:N0} moved", partMoved, p.FileCount) : p.FileCount.ToString("N0") + " files";
                Draw.Text(g, sub, SmallFont, Theme.Muted,
                    new Rectangle(sr.X, (int)(barY - 6 * S), sr.Width, (int)(20 * S)), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }

            if (MaxScroll > 0)
            {
                float trackH = Height - 2 * 10 * S;
                float thumbH = Math.Max(30 * S, trackH * Height / ContentH);
                float thumbY = 10 * S + (trackH - thumbH) * scroll / MaxScroll;
                var thumb = new RectangleF(Width - 8 * S, thumbY, 4 * S, thumbH);
                using (var path = Draw.Round(thumb, 2 * S))
                using (var b = new SolidBrush(Theme.Border))
                    g.FillPath(b, path);
            }
        }
    }

    /// <summary>One line of text with an optional segmented choice on the right (used for duplicates).</summary>
    public class NoticeBar : PaintedControl
    {
        public Font BoldFont;
        public string Headline = "", Detail = "";

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Draw.Round(r, 10 * S))
            using (var b = new SolidBrush(Theme.Card))
            using (var p = new Pen(Theme.Border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            int x = (int)(16 * S);
            var hs = TextRenderer.MeasureText(g, Headline, BoldFont, Size.Empty, TextFormatFlags.NoPadding);
            Draw.Text(g, Headline, BoldFont, Theme.Text, new Rectangle(x, 0, hs.Width + 2, Height), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            int right = Controls.Count > 0 ? Controls[0].Left - (int)(8 * S) : Width - x;
            Draw.Text(g, Detail, Font, Theme.Muted, new Rectangle(x + hs.Width + (int)(8 * S), 0, Math.Max(0, right - x - hs.Width - (int)(8 * S)), Height),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Thin rounded progress line. Value 0..1, or -1 for "working" (animated).</summary>
    public class ProgressLine : PaintedControl
    {
        double value;
        readonly Timer timer = new Timer { Interval = 30 };
        float phase;

        public ProgressLine()
        {
            timer.Tick += (s, e) => { phase = (phase + 0.02f) % 1.4f; Invalidate(); };
        }

        public double Value
        {
            get => value;
            set
            {
                this.value = value;
                timer.Enabled = value < 0;
                Visible = value != 0;
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Smooth(g);
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var path = Draw.Round(r, Height / 2f))
            using (var b = new SolidBrush(Theme.Track))
                g.FillPath(b, path);
            RectangleF f;
            if (value < 0)
            {
                float w = Width * 0.3f;
                float x = (phase - 0.3f) * Width;
                f = RectangleF.Intersect(r, new RectangleF(x, 0, w, Height - 1));
            }
            else f = new RectangleF(0, 0, (float)(Width * Math.Min(1, value)), Height - 1);
            if (f.Width < 1) return;
            using (var path = Draw.Round(f, Height / 2f))
            using (var b = new SolidBrush(Theme.Accent))
                g.FillPath(b, path);
        }
    }
}
