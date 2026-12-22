using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// A folder stack: click a pinned folder (Downloads, say) and its newest files
/// open in a glass grid above the dock. Click one to open it, right-click for
/// more, or drag it straight out into any app, the desktop or another folder.
/// </summary>
internal sealed class StackView : PopupView
{
    private const float Cell = 100, CellH = 104, Pad = 16, HeaderH = 46, FooterH = 52, MaxItems = 20;

    private AppEntry? _folder;
    private string _path = "";
    private List<FileSystemInfo> _files = new();
    private int _pressed = -1;
    private Vector2 _pressPos;
    private bool _footerPressed;
    private long _loadedAt;

    public AppEntry? Folder => _folder;

    public void SetFolder(AppEntry folder)
    {
        _folder = folder;
        _path = folder.Id[4..];
        Reload();
    }

    private void Reload()
    {
        _files = new List<FileSystemInfo>();
        try
        {
            var dir = new DirectoryInfo(_path);
            // Newest first, by when it arrived in the folder (creation time), like "date added".
            _files = dir.EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderByDescending(f => f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc)
                .Take((int)MaxItems)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"Stack {_path}: {ex.Message}");
        }
        _loadedAt = Environment.TickCount64;
        Invalidate();
    }

    private int Cols => Math.Clamp(_files.Count, 3, 5);
    private int Rows => Math.Max(1, (int)Math.Ceiling(_files.Count / (double)Cols));

    public override float CornerRadius => 24;

    public override Vector2 Measure() =>
        new(Cols * Cell + 2 * Pad, HeaderH + (_files.Count == 0 ? 70 : Rows * CellH) + FooterH);

    private RectF CellRect(int i)
    {
        int row = i / Cols, col = i % Cols;
        return new RectF(G.X + Pad + col * Cell, G.Y + HeaderH + row * CellH, Cell, CellH);
    }

    private RectF FooterButton => new(G.X + Pad, G.Bottom - FooterH + 8, G.W - 2 * Pad, 34);

    public override bool Update(float dt)
    {
        // Keep it fresh while open (a download finishing, a file being saved).
        if (Panel.Wanted && Environment.TickCount64 - _loadedAt > 2000) Reload();
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        string title = _folder?.Name ?? "";
        dc.Text(title, new RectF(G.X + Pad + 2, G.Y + 12, G.W - 2 * Pad, 26), 15, dc.InkColor(0.95f), HAlign.Left, FontWeight.SemiBold);

        if (_files.Count == 0)
        {
            dc.Text(L.T("stack.empty"), new RectF(G.X, G.Y + HeaderH, G.W, 64), 13, dc.InkColor(0.6f), HAlign.Center);
        }
        int px = (int)(MathF.Ceiling(56 * Panel.Scale / 16f) * 16);
        for (int i = 0; i < _files.Count; i++)
        {
            var c = CellRect(i);
            var f = _files[i];
            bool hover = Hover(c);
            if (hover || i == _pressed)
            {
                Ui.Raised(dc, c.Inflate(-3), Ui.CardRadius, 1f, true, i == _pressed);
            }
            var box = new RectF(c.X + (c.W - 56) / 2, c.Y + 8, 56, 56);
            var thumb = App.Icons.Get("thumb:" + f.FullName, px) ?? App.Icons.Get(f.FullName, px);
            if (thumb is not null)
            {
                // Keep a photo's shape inside the square.
                float k = MathF.Min(box.W / thumb.Width, box.H / thumb.Height);
                var r = RectF.FromCenter(box.CenterX, box.CenterY, thumb.Width * k, thumb.Height * k);
                dc.Image(thumb, r);
            }
            dc.Text(f.Name, new RectF(c.X + 6, c.Y + 68, c.W - 12, 32), 11, dc.InkColor(0.9f), HAlign.Center, FontWeight.Normal, wrap: true);
        }

        var fb = FooterButton;
        Ui.LinkRow(dc, fb, Glyphs.Folder, L.T("stack.open.folder"), Hover(fb), false);
    }

    private int Hit(Vector2 p)
    {
        for (int i = 0; i < _files.Count; i++) if (CellRect(i).Inflate(-3).Contains(p)) return i;
        return -1;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = button == MouseButton.Left ? Hit(p) : -1;
        _pressPos = p;
        _footerPressed = button == MouseButton.Left && FooterButton.Contains(p);
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_pressed >= 0 && Vector2.Distance(p, _pressPos) > 6 && Native.GetKeyState(0x01) < 0)
        {
            // Dragged out: hand the file to the shell, so it can go anywhere.
            var file = _files[_pressed];
            _pressed = -1;
            Invalidate();
            uint effect = ShellFiles.DragOut(Panel.InputHandle, file.FullName);
            if (effect != DropTarget.DROPEFFECT_NONE) Reload();
        }
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        int pressed = _pressed;
        bool footer = _footerPressed;
        _pressed = -1;
        _footerPressed = false;
        Invalidate();
        if (button == MouseButton.Right)
        {
            int i = Hit(p);
            if (i >= 0) ShowFileMenu(_files[i], p);
            return;
        }
        if (footer && FooterButton.Contains(p))
        {
            App.ClosePopups();
            ShellFiles.Open(_path);
            return;
        }
        int hit = Hit(p);
        if (hit >= 0 && hit == pressed)
        {
            App.ClosePopups();
            ShellFiles.Open(_files[hit].FullName);
        }
    }

    private void ShowFileMenu(FileSystemInfo f, Vector2 p)
    {
        var items = new List<MenuItem>
        {
            new(f.Name, Header: true, Icon: App.Icons.Get(f.FullName, 32)),
            new(L.T("open"), Glyphs.Open, () => { App.ClosePopups(); ShellFiles.Open(f.FullName); }),
            new(L.T("show.in.folder"), Glyphs.Folder, () => { App.ClosePopups(); ShellFiles.ShowInFolder(f.FullName); }),
            new(L.T("phone.send"), PhoneView.PhoneGlyph, () => App.SendToPhone(new[] { f.FullName }, Anchor.X)),
        };
        App.ShowMenuAt(items, Panel.ToScreen(p));
    }

    public override void OnHidden()
    {
        base.OnHidden();
        _pressed = -1;
    }
}
