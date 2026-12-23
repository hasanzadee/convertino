using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Convertino.Services;
using ImageMagick;

namespace Convertino.Editors;

sealed class WatermarkEditor : PdfEditor
{
    readonly PdfPages.Book? _book;
    readonly List<string> _files;
    readonly WatermarkLook _look;
    readonly ImageSurface _surface = new();
    readonly PageBar _bar;
    readonly StackPanel _controls = new();
    readonly TextBox _text;
    readonly Button _logo;
    readonly WrapPanel _colors = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _opacity, _size;
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(90) };
    readonly Dictionary<int, MagickImage> _plain = [];
    Task _drawn = Task.CompletedTask;
    int _turn;

    /// <param name="book">The first file when it's a PDF: its pages are flipped through. Pictures are flipped through one by one.</param>
    public WatermarkEditor(Job job, PdfPages.Book? book) : base(job)
    {
        _book = book;
        _files = [.. job.Inputs];
        _look = Settings.Current.Watermark.Clone();
        if (_look.UseLogo && !File.Exists(_look.Logo)) _look.UseLogo = false;
        if (_look.Text.Length == 0) _look.Text = L.T("CONFIDENTIAL");
        _bar = new PageBar(book?.Count ?? _files.Count);
        _bar.Changed += Redraw;
        _later.Tick += (_, _) => { _later.Stop(); Redraw(); };

        _text = PdfEditors.Box(_look.Text);
        _text.Width = 260;
        _text.MaxLength = 200;
        _text.Margin = new Thickness(4, 0, 12, 6);
        _text.TextChanged += (_, _) => { _look.Text = _text.Text; Soon(); };
        _logo = UiKit.Btn(_look.Logo == null ? L.T("Picture…") : Short(_look.Logo), AskLogo);
        _logo.Margin = new Thickness(4, 0, 12, 6);

        var top = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Right);
        top.Children.Add(_bar);
        top.Children.Add(UiKit.Row(
            UiKit.Chip(L.T("Text"), "wmkind", !_look.UseLogo, () => { _look.UseLogo = false; ShowKind(); }),
            UiKit.Chip(L.T("Picture"), "wmkind", _look.UseLogo, () => { _look.UseLogo = true; ShowKind(); if (_look.Logo == null && Shell?.IsVisible == true) AskLogo(); }),
            _text, _logo, _colors));
        foreach (var chip in ((WrapPanel)top.Children[1]).Children.OfType<RadioButton>()) chip.VerticalAlignment = VerticalAlignment.Center;
        _controls.Children.Add(top);

        TextBlock? opacity = null, size = null;
        var o = UiKit.LabeledSlider(L.T("Opacity"), UiKit.Slider(5, 100, _look.Opacity * 100, v => { _look.Opacity = v / 100; opacity!.Text = $"{v:0}%"; Soon(); }, 170), out opacity, 0);
        var s = UiKit.LabeledSlider(L.T("Size"), UiKit.Slider(5, 100, _look.Size * 100, v => { _look.Size = v / 100; size!.Text = $"{v:0}%"; Soon(); }, 170), out size, 0);
        (_opacity, _size) = (opacity, size);
        _opacity.Text = $"{_look.Opacity * 100:0}%";
        _size.Text = $"{_look.Size * 100:0}%";
        _controls.Children.Add(new WrapPanel { Children = { o, s } });

        var place = new WrapPanel();
        foreach (var (id, label, tip) in new[]
        {
            ("center", L.T("Center"), ""), ("tiled", L.T("Tiled"), ""), ("tl", "↖", L.T("Top left")), ("tr", "↗", L.T("Top right")), ("bl", "↙", L.T("Bottom left")), ("br", "↘", L.T("Bottom right")),
        })
        {
            var c = UiKit.Chip(label, "wmplace", _look.Place == id, () => { _look.Place = id; Soon(); });
            if (tip.Length > 0) c.ToolTip = tip;
            place.Children.Add(c);
        }
        _controls.Children.Add(place);
        if (_files.Count > 1)
        {
            var note = PdfEditors.Text(L.N(_files.Count, "Goes on {0} file, each saved as a copy", "Goes on {0} files, each saved as a copy"), 11.5);
            note.Margin = new Thickness(0, 6, 0, 0);
            _controls.Children.Add(note);
        }
        ShowColors();
        ShowKind();
    }

    static string Short(string f) { var n = Path.GetFileName(f); return n.Length > 28 ? n[..18] + "…" + n[^8..] : n; }

    void AskLogo()
    {
        if (PdfEditors.AskPicture(Shell) is not { } f) return;
        _look.Logo = f;
        _logo.Content = Short(f);
        Soon();
    }

    void ShowColors()
    {
        _colors.Children.Clear();
        foreach (var c in WatermarkLook.Colors) _colors.Children.Add(UiKit.Swatch(new SolidColorBrush(UiKit.Hex(c)), c == _look.Color, () => { _look.Color = c; ShowColors(); Soon(); }, size: 22));
    }

    void ShowKind()
    {
        _text.Visibility = _colors.Visibility = _look.UseLogo ? Visibility.Collapsed : Visibility.Visible;
        _logo.Visibility = _look.UseLogo ? Visibility.Visible : Visibility.Collapsed;
        Soon();
    }

    void Soon()
    {
        _later.Stop();
        if (Shell == null) Redraw(); else _later.Start();
    }

    void Redraw() => _drawn = Draw();

    async Task Draw()
    {
        int turn = ++_turn, at = _bar.Page;
        var look = _look.Clone();
        try
        {
            if (!_plain.TryGetValue(at, out var plain))
            {
                byte[]? png = _book == null ? null : await _book.Png(at);
                plain = await Task.Run(() =>
                {
                    var m = png != null ? new MagickImage(png) : Images.Load(_files[at]);
                    if (Math.Max(m.Width, m.Height) > 1300) m.Resize(new MagickGeometry(1300, 1300));
                    return m;
                });
                if (_plain.Count > 5) _plain.Clear();
                _plain[at] = plain;
            }
            if (turn != _turn) return;
            var shown = await Task.Run(() =>
            {
                using var m = new MagickImage(plain);
                if (look.Ready) { using var p = new Watermark.Painter(look); p.Draw(m); }
                return Wpf.ToBitmapSource(m);
            });
            if (turn != _turn) return;
            _surface.Image = shown;
            _surface.ImageSize = new Size(shown.PixelWidth, shown.PixelHeight);
            _surface.InvalidateVisual();
        }
        catch (Exception ex) { Log.Error("watermark preview", ex); }
    }

    public override string Title => L.T("Watermark");
    public override FrameworkElement Preview => _surface;
    public override FrameworkElement Controls => _controls;
    internal override Task Ready => _drawn;
    internal override void DevPrepare() { _look.Place = "tiled"; _look.Size = .35; Redraw(); }
    public override void Reset() => _text.Text = L.T("CONFIDENTIAL");

    protected override async Task Apply()
    {
        await Watermark.Run(Job, _look);
        Settings.Current.Watermark = _look.Clone();
        Settings.Current.Save();
    }
}
