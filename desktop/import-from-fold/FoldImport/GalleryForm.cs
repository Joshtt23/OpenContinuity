// GalleryForm: a photo-library style picker of every photo and video on the Fold (newest first), All / Photos /
// Videos, click to select, Import copies the originals into the target folder.
using System.Collections.Concurrent;

namespace FoldImport;

sealed class GalleryForm : Form
{
    static readonly Color Bg = Color.FromArgb(28, 28, 30), Bar = Color.FromArgb(44, 44, 46), Accent = Color.FromArgb(10, 132, 255);
    readonly Phone _phone;
    readonly string _target;
    readonly bool _selfTest;
    readonly Grid _grid;
    readonly Label _info = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.Gainsboro };
    readonly Button _import = new() { Text = "Import", Width = 110, Height = 32, Enabled = false };
    readonly Button _cancel = new() { Text = "Cancel", Width = 90, Height = 32 };
    List<FileInfo> _all = [];

    public GalleryForm(Phone phone, string target, bool selfTest)
    {
        _phone = phone; _target = target; _selfTest = selfTest;
        Text = $"Photos - {phone.Name}";
        ClientSize = new Size(940, 680); MinimumSize = new Size(520, 400);
        BackColor = Bg; ForeColor = Color.White; KeyPreview = true;

        // top: All / Photos / Videos
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(12, 9, 12, 6), BackColor = Bar };
        foreach (var (label, filter) in new[] { ("All", 0), ("Photos", 1), ("Videos", 2) })
        {
            var rb = new RadioButton
            {
                Text = label, Appearance = Appearance.Button, Width = 84, Height = 30, TextAlign = ContentAlignment.MiddleCenter,
                FlatStyle = FlatStyle.Flat, Checked = filter == 0, BackColor = Bar, ForeColor = Color.White, Margin = new Padding(0, 0, 4, 0),
            };
            rb.FlatAppearance.BorderSize = 0; rb.FlatAppearance.CheckedBackColor = Color.FromArgb(72, 72, 74);
            rb.CheckedChanged += (_, _) => { if (rb.Checked) ApplyFilter(filter); };
            top.Controls.Add(rb);
        }

        _grid = new Grid { Dock = DockStyle.Fill };
        _grid.SelectionChanged += UpdateInfo;
        _grid.ItemActivated += i => Import([_grid.Items[i].FullName]);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 52, ColumnCount = 3, Padding = new Padding(12, 10, 12, 10), BackColor = Bar };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var b in new[] { _cancel, _import }) { b.FlatStyle = FlatStyle.System; }
        bottom.Controls.Add(_info, 0, 0); bottom.Controls.Add(_cancel, 1, 0); bottom.Controls.Add(_import, 2, 0);

        Controls.Add(_grid); Controls.Add(top); Controls.Add(bottom);
        Placement.Apply(this);
        AcceptButton = _import; CancelButton = _cancel;
        _cancel.Click += (_, _) => Close();
        _import.Click += (_, _) => Import(_grid.SelectedItems.Select(f => f.FullName).ToList());
        KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.A) { _grid.SelectAll(); e.Handled = true; } };

        Shown += async (_, _) =>
        {
            _info.Text = "Reading the Fold's library...";
            _all = await Task.Run(_phone.ScanMedia);
            ApplyFilter(0);
            if (_selfTest) await SelfTestAsync();
        };
        FormClosed += (_, _) => _grid.Dispose();
    }

    void ApplyFilter(int filter)
    {
        _grid.SetItems(filter switch
        {
            1 => _all.Where(f => !Phone.IsVideo(f.FullName)).ToList(),
            2 => _all.Where(f => Phone.IsVideo(f.FullName)).ToList(),
            _ => _all,
        });
        UpdateInfo();
    }

    void UpdateInfo()
    {
        int n = _grid.SelectedCount;
        _info.Text = n == 0 ? $"{_grid.Items.Count} items on {_phone.Name}  -  importing into {_target}" : $"{n} selected";
        _import.Enabled = n > 0;
        _import.Text = n > 1 ? $"Import {n}" : "Import";
    }

    void Import(List<string> files)
    {
        if (ImportProgress.Run(this, files, _target)) Close();
    }

    // --selftest: wait for the first thumbnails, save a screenshot of the window and import the newest item
    async Task SelfTestAsync()
    {
        for (int i = 0; i < 40 && _grid.LoadedThumbs < Math.Min(12, _grid.Items.Count); i++) await Task.Delay(250);
        using (var shot = new Bitmap(Width, Height)) { DrawToBitmap(shot, new Rectangle(0, 0, Width, Height)); shot.Save(Path.Combine(_target, "_gallery-selftest.png")); }
        if (_grid.Items.Count > 0) ImportProgress.Run(this, [_grid.Items[0].FullName], _target);
        Close();
    }

    // ------------------------------------------------------------------------------------------------------------
    sealed class Grid : Control
    {
        const int Tile = 150, Gap = 4;
        public List<FileInfo> Items { get; private set; } = [];
        readonly HashSet<int> _sel = [];
        int _anchor = -1, _scroll;
        readonly VScrollBar _bar = new() { Dock = DockStyle.Right };
        readonly ConcurrentDictionary<string, Bitmap?> _thumbs = new();
        readonly BlockingCollection<string> _queue = new();
        readonly ConcurrentDictionary<string, byte> _queued = new();
        readonly Thread _loader;
        volatile bool _dead;
        public int LoadedThumbs => _thumbs.Count;
        public int SelectedCount => _sel.Count;
        public IEnumerable<FileInfo> SelectedItems => _sel.OrderBy(i => i).Select(i => Items[i]);
        public event Action? SelectionChanged;
        public event Action<int>? ItemActivated;

        public Grid()
        {
            DoubleBuffered = true; BackColor = Bg; TabStop = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserMouse, true);
            Controls.Add(_bar);
            _bar.Scroll += (_, _) => { _scroll = _bar.Value; Invalidate(); };
            // shell thumbnails are COM: one STA worker thread
            _loader = new Thread(Load) { IsBackground = true };
            _loader.SetApartmentState(ApartmentState.STA);
            _loader.Start();
        }

        void Load()
        {
            try
            {
                foreach (var path in _queue.GetConsumingEnumerable())
                {
                    if (_dead) return;
                    var bmp = Phone.Thumbnail(path, 256) ?? Phone.Thumbnail(path, 256, thumbnailOnly: false);
                    _thumbs[path] = bmp;
                    try { BeginInvoke(Invalidate); } catch { }
                }
            }
            catch (InvalidOperationException) { }
        }

        public void SetItems(List<FileInfo> items) { Items = items; _sel.Clear(); _anchor = -1; _scroll = 0; Relayout(); SelectionChanged?.Invoke(); }
        public void SelectAll() { for (int i = 0; i < Items.Count; i++) _sel.Add(i); Invalidate(); SelectionChanged?.Invoke(); }

        int Cols => Math.Max(1, (ClientSize.Width - _bar.Width - Gap) / (Tile + Gap));
        int CellW => (ClientSize.Width - _bar.Width - Gap) / Cols - Gap;
        int Rows => (Items.Count + Cols - 1) / Cols;

        void Relayout()
        {
            int content = Rows * (CellW + Gap) + Gap;
            _bar.Maximum = Math.Max(0, content);
            _bar.LargeChange = Math.Max(1, ClientSize.Height);
            _bar.SmallChange = CellW / 2 + 1;
            _bar.Enabled = content > ClientSize.Height;
            _scroll = Math.Clamp(_scroll, 0, Math.Max(0, content - ClientSize.Height));
            _bar.Value = Math.Min(_scroll, _bar.Maximum);
            Invalidate();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, _bar.Maximum - _bar.LargeChange + 1);
            _scroll = Math.Clamp(_scroll - e.Delta, 0, max);
            _bar.Value = _scroll; Invalidate();
        }

        Rectangle CellRect(int i) { int c = i % Cols, r = i / Cols, w = CellW; return new Rectangle(Gap + c * (w + Gap), Gap + r * (w + Gap) - _scroll, w, w); }
        int HitTest(Point p) { for (int i = FirstVisible(); i < Items.Count; i++) { var r = CellRect(i); if (r.Top > ClientSize.Height) break; if (r.Contains(p)) return i; } return -1; }
        int FirstVisible() => Math.Max(0, (_scroll / (CellW + Gap)) * Cols);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(Bg);
            if (Items.Count == 0) return;
            using var ph = new SolidBrush(Color.FromArgb(58, 58, 60));
            using var shade = new SolidBrush(Color.FromArgb(90, 0, 0, 0));
            using var ring = new Pen(Accent, 4);
            using var badgeFont = new Font(Font.FontFamily, 9f, FontStyle.Bold);
            for (int i = FirstVisible(); i < Items.Count; i++)
            {
                var r = CellRect(i);
                if (r.Top > ClientSize.Height) break;
                var path = Items[i].FullName;
                if (_thumbs.TryGetValue(path, out var bmp) && bmp != null)
                {
                    // fill the square (crop like a photo grid)
                    float s = Math.Max((float)r.Width / bmp.Width, (float)r.Height / bmp.Height);
                    float w = bmp.Width * s, h = bmp.Height * s;
                    var state = g.Save(); g.SetClip(r);
                    g.DrawImage(bmp, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                    g.Restore(state);
                }
                else
                {
                    g.FillRectangle(ph, r);
                    if (!_thumbs.ContainsKey(path) && _queued.TryAdd(path, 0)) _queue.Add(path);
                }
                if (Phone.IsVideo(path))
                {
                    var br = new Rectangle(r.X + 6, r.Bottom - 24, 28, 18);
                    g.FillRectangle(shade, br);
                    TextRenderer.DrawText(g, "▶", badgeFont, br, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                if (_sel.Contains(i))
                {
                    g.FillRectangle(shade, r);
                    g.DrawRectangle(ring, r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
                    var c = new Rectangle(r.Right - 30, r.Bottom - 30, 22, 22);
                    using var cb = new SolidBrush(Accent); g.FillEllipse(cb, c);
                    g.DrawEllipse(Pens.White, c);
                    TextRenderer.DrawText(g, "✓", badgeFont, c, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = HitTest(e.Location);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            if ((ModifierKeys & Keys.Shift) != 0 && _anchor >= 0)
            {
                for (int k = Math.Min(_anchor, i); k <= Math.Max(_anchor, i); k++) _sel.Add(k);
            }
            else
            {
                if (!_sel.Remove(i)) _sel.Add(i);   // click toggles, like a phone photo picker
                _anchor = i;
            }
            Invalidate(); SelectionChanged?.Invoke();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int i = HitTest(e.Location);
            if (i >= 0) ItemActivated?.Invoke(i);
        }

        protected override void Dispose(bool disposing)
        {
            _dead = true; _queue.CompleteAdding();
            base.Dispose(disposing);
        }
    }
}
