// FilesForm: a file browser that only shows the Fold (its storage folder is the top; you can't go above it).
// Double-click a folder to open it, select files, Import copies them into the target folder.
using System.Runtime.InteropServices;

namespace FoldImport;

sealed class FilesForm : Form
{
    readonly Phone _phone;
    readonly string _target;
    string _dir;
    readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, BorderStyle = BorderStyle.None };
    readonly ImageList _icons = new() { ImageSize = new Size(20, 20), ColorDepth = ColorDepth.Depth32Bit };
    readonly Button _back = new() { Text = "←", Width = 36, Height = 30 };
    readonly Label _crumb = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 10f) };
    readonly Label _info = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button _import = new() { Text = "Import", Width = 110, Height = 32, Enabled = false };
    readonly Button _cancel = new() { Text = "Cancel", Width = 90, Height = 32 };

    public FilesForm(Phone phone, string target)
    {
        _phone = phone; _target = target; _dir = phone.Storage;
        Text = $"Files - {phone.Name}";
        ClientSize = new Size(860, 600); MinimumSize = new Size(520, 360);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 44, ColumnCount = 2, Padding = new Padding(8, 7, 8, 5) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.Controls.Add(_back, 0, 0); top.Controls.Add(_crumb, 1, 0);

        _list.Columns.Add("Name", 400); _list.Columns.Add("Date Modified", 170); _list.Columns.Add("Size", 90, HorizontalAlignment.Right); _list.Columns.Add("Kind", 140);
        _list.SmallImageList = _icons;

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 52, ColumnCount = 3, Padding = new Padding(12, 10, 12, 10) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_info, 0, 0); bottom.Controls.Add(_cancel, 1, 0); bottom.Controls.Add(_import, 2, 0);

        Controls.Add(_list); Controls.Add(top); Controls.Add(bottom);
        Placement.Apply(this);
        CancelButton = _cancel;
        _cancel.Click += (_, _) => Close();
        _back.Click += (_, _) => Up();
        _import.Click += (_, _) => ImportSelected();
        _list.ItemActivate += (_, _) => Activate_();
        _list.SelectedIndexChanged += (_, _) => UpdateInfo();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Back) Up(); };
        Shown += (_, _) => Navigate(_dir);
    }

    void Navigate(string dir)
    {
        // never leave the phone
        if (!Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_phone.Storage), StringComparison.OrdinalIgnoreCase)) dir = _phone.Storage;
        _dir = dir;
        _list.BeginUpdate(); _list.Items.Clear();
        try
        {
            var di = new DirectoryInfo(dir);
            foreach (var d in di.EnumerateDirectories().Where(d => !d.Name.StartsWith('.')).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                _list.Items.Add(new ListViewItem([d.Name, d.LastWriteTime.ToString("g"), "--", "Folder"], IconIndex(d.FullName, true)) { Tag = d });
            foreach (var f in di.EnumerateFiles().Where(f => !f.Name.StartsWith('.')).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                _list.Items.Add(new ListViewItem([f.Name, f.LastWriteTime.ToString("g"), SizeText(f.Length), Kind(f.Extension)], IconIndex(f.FullName, false)) { Tag = f });
        }
        catch (Exception ex) { _info.Text = $"Can't open this folder: {ex.Message}"; }
        _list.EndUpdate();
        var rel = Path.GetRelativePath(_phone.Storage, dir);
        _crumb.Text = _phone.Name + (rel == "." ? "" : "  ›  " + rel.Replace("\\", "  ›  "));
        _back.Enabled = !string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(_phone.Storage).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        UpdateInfo();
    }

    void Up() { if (_back.Enabled) Navigate(Path.GetDirectoryName(_dir)!); }

    void Activate_()
    {
        if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is DirectoryInfo d) Navigate(d.FullName);
        else ImportSelected();
    }

    void UpdateInfo()
    {
        int files = _list.SelectedItems.Cast<ListViewItem>().Count(i => i.Tag is FileInfo);
        _import.Enabled = files > 0;
        _import.Text = files > 1 ? $"Import {files}" : "Import";
        _info.Text = files > 0 ? $"{files} file{(files == 1 ? "" : "s")} selected" : $"Importing into {_target}";
    }

    void ImportSelected()
    {
        var files = _list.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<FileInfo>().Select(f => f.FullName).ToList();
        if (ImportProgress.Run(this, files, _target)) Close();
    }

    static string SizeText(long b) => b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0.#} KB" : b < 1 << 30 ? $"{b / 1048576.0:0.#} MB" : $"{b / 1073741824.0:0.##} GB";
    static string Kind(string ext) => string.IsNullOrEmpty(ext) ? "File" : ext.TrimStart('.').ToUpperInvariant() + " file";

    // icons by type only (SHGFI_USEFILEATTRIBUTES): never touches the file, so nothing downloads from the phone
    readonly Dictionary<string, int> _iconIdx = [];
    int IconIndex(string path, bool folder)
    {
        string key = folder ? "<dir>" : Path.GetExtension(path).ToLowerInvariant();
        if (_iconIdx.TryGetValue(key, out int i)) return i;
        var info = new SHFILEINFO();
        IntPtr r = SHGetFileInfo(folder ? "folder" : "x" + key, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1 | 0x10);
        if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
        {
            using var ic = System.Drawing.Icon.FromHandle(info.hIcon);
            _icons.Images.Add(ic.ToBitmap()); DestroyIcon(info.hIcon);
            i = _icons.Images.Count - 1;
        }
        else i = -1;
        _iconIdx[key] = i;
        return i;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint dwAttributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string p, uint attr, ref SHFILEINFO i, uint cb, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}
