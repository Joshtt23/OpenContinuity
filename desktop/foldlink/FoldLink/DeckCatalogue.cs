// The Control Deck's PC-side catalogue (deck.json). The phone can only run what the owner listed here, by id: a
// compromised phone cannot make the PC run arbitrary command lines. Command lines and paths never go to the phone.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FoldLink;

sealed record DeckItem(string Id, string Name, string Kind, string Target, string? Args, string? Icon, string? Window);

sealed class DeckCatalogue
{
    public bool AllowInput = true;
    public readonly List<DeckItem> Items = new();
    public readonly List<string> Problems = new();          // skipped items and why (for the log)

    public DeckItem? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    public static readonly string[] Kinds = { "app", "folder", "url", "command", "keys" };
    public static readonly string[] WindowStyles = { "normal", "minimized", "maximized", "hidden" };
    static readonly Regex IdRx = new("^[a-z0-9._-]{1,40}$");
    static readonly Regex IconRx = new("^[A-Za-z0-9._-]{1,64}$");

    public static bool ValidId(string? id) => id != null && IdRx.IsMatch(id);

    /// http/https with a host; ms-settings: too when allowSettings (catalogue items only, never deck.url from the phone).
    public static bool IsAllowedUrl(string? s, bool allowSettings, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(s) || s.Length > 2048 || s.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(s.Trim(), UriKind.Absolute, out var u)) return false;
        bool ok = (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Length > 0
                  || allowSettings && u.Scheme == "ms-settings";
        if (ok) uri = u;
        return ok;
    }

    public const string DefaultText = """
// Control Deck shortcuts (FoldLink). The Fold can only run the items listed here, by their id.
// Edit, save, then FoldLink tray > Control Deck > Reload Shortcuts.
//   id      a-z 0-9 . _ - (up to 40 characters), what the phone refers to
//   name    shown on the phone
//   kind    app      run "target" (+ optional "args"); %VARIABLES% are expanded
//           folder   open the folder "target"
//           url      open "target" (http, https or ms-settings: only)
//           command  run "target" with "args"; optional "window": normal | minimized | maximized | hidden
//           keys     press the key combination "target", e.g. "ctrl+shift+esc"
//   icon    optional symbol name for the phone tile
// allowInput = false stops the Fold from moving the mouse or typing (same as the tray switch).
{
  "allowInput": true,
  "items": [
    {"id": "explorer", "name": "File Explorer", "kind": "app", "target": "explorer.exe"},
    {"id": "downloads", "name": "Downloads", "kind": "folder", "target": "%USERPROFILE%\\Downloads"},
    {"id": "github", "name": "GitHub", "kind": "url", "target": "https://github.com"},
    {"id": "taskmgr", "name": "Task Manager", "kind": "keys", "target": "ctrl+shift+esc"}
  ]
}
""";

    /// Reads deck.json, creating it with the defaults when missing.
    public static DeckCatalogue Load(string path)
    {
        try
        {
            if (!File.Exists(path)) File.WriteAllText(path, DefaultText);
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            var c = new DeckCatalogue();
            c.Problems.Add("deck.json unreadable: " + e.Message);
            return c;
        }
    }

    public static DeckCatalogue Parse(string text)
    {
        var c = new DeckCatalogue();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException e)
        {
            // a broken file must not silently turn the owner's "allowInput": false back on
            var (at, _, _) = ScanAllowInput(text);
            c.AllowInput = at < 0 || text[at] == 't';
            c.Problems.Add($"deck.json is not valid JSON ({e.Message}); no shortcuts loaded");
            return c;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { c.Problems.Add("deck.json: the top level must be an object"); return c; }
            if (root.TryGetProperty("allowInput", out var ai))
            {
                if (ai.ValueKind is JsonValueKind.True or JsonValueKind.False) c.AllowInput = ai.GetBoolean();
                else c.Problems.Add("allowInput must be true or false");
            }
            if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return c;
            int n = 0;
            foreach (var e in items.EnumerateArray())
            {
                n++;
                if (ItemOf(e, out var item) is string why) { c.Problems.Add($"item {n} skipped: {why}"); continue; }
                if (c.Find(item!.Id) != null) { c.Problems.Add($"item {n} skipped: duplicate id {item.Id}"); continue; }
                c.Items.Add(item);
            }
        }
        return c;
    }

    /// null = valid (item set), else the reason it is skipped.
    static string? ItemOf(JsonElement e, out DeckItem? item)
    {
        item = null;
        if (e.ValueKind != JsonValueKind.Object) return "not an object";
        string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string? id = S("id"), name = S("name"), kind = S("kind"), target = S("target"), args = S("args"), icon = S("icon"), window = S("window");
        if (!ValidId(id)) return "id must be 1-40 characters of a-z 0-9 . _ -";
        if (string.IsNullOrWhiteSpace(name) || name.Length > 60) return $"{id}: name missing or longer than 60";
        if (kind == null || !Kinds.Contains(kind)) return $"{id}: kind must be one of {string.Join(", ", Kinds)}";
        if (string.IsNullOrWhiteSpace(target) || target.Length > 1024) return $"{id}: target missing or too long";
        if (args != null && args.Length > 2048) return $"{id}: args too long";
        if (icon != null && !IconRx.IsMatch(icon)) return $"{id}: icon must be a symbol name";
        if (window != null && !WindowStyles.Contains(window)) return $"{id}: window must be one of {string.Join(", ", WindowStyles)}";
        if (kind == "url" && !IsAllowedUrl(target, true, out _)) return $"{id}: url must be http, https or ms-settings";
        if (kind == "keys" && !DeckInput.TryParseCombo(target, out _)) return $"{id}: unknown key combination";
        item = new DeckItem(id!, name.Trim(), kind, target, kind is "app" or "command" ? args : null, icon, kind == "command" ? window : null);
        return null;
    }

    /// The file text with allowInput set, keeping the owner's comments and layout.
    public static string SetAllowInput(string text, bool on)
    {
        string v = on ? "true" : "false";
        var (at, len, root) = ScanAllowInput(text);
        if (at >= 0) return text[..at] + v + text[(at + len)..];
        if (root < 0) return SetAllowInput(DefaultText, on);
        return text[..(root + 1)] + $"{Environment.NewLine}  \"allowInput\": {v}," + text[(root + 1)..];
    }

    /// Finds the top-level "allowInput": true|false literal (its index and length) and the root object's '{',
    /// skipping comments and strings, so a mention in a comment or an item's args is never touched. -1 = not found.
    /// Works on broken JSON too, as far as it gets.
    static (int at, int len, int root) ScanAllowInput(string s)
    {
        int depth = 0, root = -1, i = SkipGap(s, 0);
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '"')
            {
                int start = ++i;
                while (i < s.Length && s[i] != '"') i += s[i] == '\\' ? 2 : 1;
                string str = s[start..Math.Min(i, s.Length)];
                i = SkipGap(s, i + 1);
                if (depth == 1 && str == "allowInput" && i < s.Length && s[i] == ':')
                {
                    int j = SkipGap(s, i + 1);
                    foreach (var lit in new[] { "true", "false" })
                        if (string.CompareOrdinal(s, j, lit, 0, lit.Length) == 0) return (j, lit.Length, root);
                }
                continue;
            }
            if (c is '{' or '[') { if (depth == 0 && c == '{' && root < 0) root = i; depth++; }
            else if (c is '}' or ']') depth--;
            i = SkipGap(s, i + 1);
        }
        return (-1, 0, root);
    }

    /// Past whitespace and // or /* */ comments.
    static int SkipGap(string s, int i)
    {
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i])) i++;
            else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { int e = s.IndexOf('\n', i); i = e < 0 ? s.Length : e + 1; }
            else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; }
            else break;
        }
        return i;
    }
}
