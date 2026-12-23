using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Convertino.Services;
using static Convertino.Services.PdfForms;

namespace Convertino.Editors;

sealed class FormSurface : PageSurface
{
    public List<(Field Field, Place Place)> Here = [];
    public Field? Current;
    public required Func<Field, string> Value { get; init; }
    public HashSet<Field> Touched = [];
    public event Action<Field, Place>? Clicked;

    Rect Box(Place p) => ToView(new Rect(p.View.X * ImageSize.Width, p.View.Y * ImageSize.Height, p.View.Width * ImageSize.Width, p.View.Height * ImageSize.Height));

    protected override void DrawOverlay(DrawingContext dc, Rect r)
    {
        var accent = ((SolidColorBrush)Application.Current.Resources["Convertino.Accent"]).Color;
        foreach (var (f, p) in Here)
        {
            var v = Box(p);
            if (v.Width < 1 || v.Height < 1) continue;
            if (Touched.Contains(f)) DrawValue(dc, f, p, v);
            bool now = f == Current;
            Brush A(byte a) => new SolidColorBrush(Color.FromArgb(a, accent.R, accent.G, accent.B));
            dc.DrawRectangle(A((byte)(now ? 40 : 18)), new Pen(A((byte)(now ? 255 : 110)), now ? 2 : 1), v);
        }
    }

    /// <summary>What was typed, over what the page shows; saving draws it properly.</summary>
    void DrawValue(DrawingContext dc, Field f, Place p, Rect v)
    {
        dc.DrawRectangle(Brushes.White, null, v);
        var value = Value(f);
        if (f.Kind is FieldKind.Check or FieldKind.Radio)
        {
            dc.DrawRectangle(null, new Pen(Brushes.Gray, 1), v);
            if (f.Kind == FieldKind.Check ? value.Length == 0 : value != p.State) return;
            double s = Math.Min(v.Width, v.Height);
            var c = new Point(v.X + v.Width / 2, v.Y + v.Height / 2);
            if (f.Kind == FieldKind.Radio) { dc.DrawEllipse(Brushes.Black, null, c, s * .25, s * .25); return; }
            var pen = new Pen(Brushes.Black, Math.Max(1.5, s * .12));
            dc.DrawLine(pen, new Point(c.X - s * .28, c.Y), new Point(c.X - s * .08, c.Y + s * .22));
            dc.DrawLine(pen, new Point(c.X - s * .08, c.Y + s * .22), new Point(c.X + s * .28, c.Y - s * .24));
            return;
        }
        var label = f.Shown(value);
        if (label.Length == 0) return;
        bool many = f.Multiline || f.List;
        double size = many ? Math.Max(6, 11 * Scale) : Math.Clamp(v.Height * .62, 5, Math.Max(5, 13 * Scale));
        var t = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Arial"), size, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(4, v.Width - 4), Trimming = TextTrimming.None,
        };
        if (!many) t.MaxLineCount = 1;
        dc.PushClip(new RectangleGeometry(v));
        dc.DrawText(t, new Point(v.X + 2, many ? v.Y + 2 : v.Y + (v.Height - t.Height) / 2));
        dc.Pop();
    }

    protected override void OnMouseMove(MouseEventArgs e) => Cursor = Here.Any(h => Box(h.Place).Contains(e.GetPosition(this))) ? Cursors.Hand : Cursors.Arrow;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (Here.LastOrDefault(h => Box(h.Place).Contains(p)) is not { Field: not null } hit) return;
        Clicked?.Invoke(hit.Field, hit.Place);
        e.Handled = true;
    }
}

/// <summary>The page on the left with its fields marked, the same fields to type into on the right.</summary>
sealed class FormEditor : PdfEditor
{
    readonly List<Field> _fields;
    readonly Dictionary<Field, string> _values = [];
    readonly FormSurface _page;
    readonly PageBar _bar;
    readonly StackPanel _list = new() { Margin = new Thickness(14, 10, 14, 10) };
    readonly ScrollViewer _scroll;
    readonly Grid _preview = new();
    readonly DockPanel _controls = new();
    readonly CheckMark _flat = new(L.T("Turn it into a plain page: nobody can change the answers any more"), false);
    readonly Dictionary<Field, FrameworkElement> _inputs = [];
    const int MostShown = 250;

    public FormEditor(Job job, PdfPages.Book book, List<Field> fields) : base(job)
    {
        if (fields.Count == 0) throw new IOException(L.En("This PDF has no form to fill in"));
        _fields = fields;
        _page = new FormSurface { Book = book, Value = Get };
        _page.Clicked += Click;
        _bar = new PageBar(book.Count);
        _bar.Changed += Turn;
        _scroll = PdfEditors.Scroller(_list);
        _preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.72, GridUnitType.Star), MinWidth = 250, MaxWidth = 380 });
        Grid.SetColumn(_scroll, 1);
        _preview.Children.Add(_page);
        _preview.Children.Add(_scroll);
        DockPanel.SetDock(_bar, Dock.Right);
        _controls.Children.Add(_bar);
        _controls.Children.Add(_flat);
        _bar.Page = fields[0].Places[0].Page;
        if (_bar.Page == 0) Turn();
    }

    string Get(Field f) => _values.GetValueOrDefault(f, f.Value);

    void Set(Field f, string v)
    {
        if (Get(f) == v) return;
        _values[f] = v;
        _page.Touched.Add(f);
        _page.InvalidateVisual();
    }

    void Turn()
    {
        _page.Here = [.. _fields.SelectMany(f => f.Places.Where(p => p.Page == _bar.Page).Select(p => (f, p)))];
        _page.Current = null;
        _page.Show(_bar.Page);
        _list.Children.Clear();
        _inputs.Clear();
        var here = _page.Here.Select(h => h.Field).Distinct().ToList();
        if (here.Count == 0) _list.Children.Add(PdfEditors.Text(L.T("No fields on this page")));
        foreach (var f in here.Take(MostShown)) _list.Children.Add(Input(f));
        if (here.Count > MostShown) _list.Children.Add(PdfEditors.Text(L.T("Only the first {0} fields of this page are listed here", MostShown)));
        _scroll.ScrollToTop();
    }

    void Focused(Field f) { _page.Current = f; _page.InvalidateVisual(); }

    FrameworkElement Input(Field f)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12), IsEnabled = !f.ReadOnly, Opacity = f.ReadOnly ? .55 : 1 };
        var label = f.Label + (f.Required ? " *" : "");
        if (f.Kind == FieldKind.Check)
        {
            var c = new CheckMark(label, Get(f).Length > 0);
            c.Changed += on => { Focused(f); Set(f, on ? "on" : ""); };
            box.Children.Add(c);
            _inputs[f] = c;
            return box;
        }
        var name = PdfEditors.Text(label, 12);
        name.Margin = new Thickness(0, 0, 0, 4);
        box.Children.Add(name);
        FrameworkElement input = f.Kind == FieldKind.Radio || f.Kind == FieldKind.Choice && !f.Editable && !f.Multi && f.Options.Count is > 0 and <= 5 ? Chips(f)
            : f.Kind == FieldKind.Choice && f.Options.Count > 0 ? Options(f) : f.Password ? Secret(f) : Line(f);
        box.Children.Add(input);
        _inputs[f] = input;
        return box;
    }

    WrapPanel Chips(Field f)
    {
        var chips = new WrapPanel();
        foreach (var o in f.Options)
        {
            var c = UiKit.Chip(o.Label.Length > 0 ? o.Label : "–", "field-" + f.Name, Get(f) == o.Value, () => { Focused(f); Set(f, o.Value); });
            c.MaxWidth = 300;
            c.Margin = new Thickness(0, 0, 6, 6);
            chips.Children.Add(c);
        }
        return chips;
    }

    StackPanel Options(Field f)
    {
        var stack = new StackPanel();
        TextBox? own = null;
        if (f.Editable)
        {
            own = Line(f);
            own.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(own);
        }
        var list = new ListBox
        {
            MaxHeight = 130, SelectionMode = f.Multi ? SelectionMode.Multiple : SelectionMode.Single, Background = Brushes.Transparent,
            BorderThickness = new Thickness(1), BorderBrush = PdfEditors.Edge, FontSize = 12.5,
        };
        list.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), PdfEditors.ThinBar.Value);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var chosen = Get(f).Split('\n');
        foreach (var o in f.Options)
        {
            var text = PdfEditors.Text(o.Label, 12.5, true);
            list.Items.Add(new ListBoxItem { Content = text, Tag = o.Value, IsSelected = chosen.Contains(o.Value) });
        }
        list.SelectionChanged += (_, _) =>
        {
            Focused(f);
            var v = string.Join('\n', list.Items.OfType<ListBoxItem>().Where(i => i.IsSelected).Select(i => (string)i.Tag));
            if (own == null) Set(f, v); else if (v.Length > 0) own.Text = v;
        };
        stack.Children.Add(list);
        return stack;
    }

    PasswordBox Secret(Field f)
    {
        var secret = PdfEditors.Secret();
        secret.Password = Get(f);
        secret.PasswordChanged += (_, _) => Set(f, secret.Password);
        secret.GotKeyboardFocus += (_, _) => Focused(f);
        return secret;
    }

    TextBox Line(Field f)
    {
        var text = PdfEditors.Box(Get(f).ReplaceLineEndings("\n"));
        text.MaxLength = f.MaxLength;
        if (f.Multiline)
        {
            text.AcceptsReturn = true;
            text.TextWrapping = TextWrapping.Wrap;
            text.MinHeight = 74;
            text.MaxHeight = 160;
            text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        text.TextChanged += (_, _) => Set(f, text.Text.ReplaceLineEndings("\n"));
        text.GotKeyboardFocus += (_, _) => Focused(f);
        return text;
    }

    void Click(Field f, Place p)
    {
        Focused(f);
        if (f.ReadOnly || _inputs.GetValueOrDefault(f) is not { } input) return;
        if (input is CheckMark c) c.On = !c.On;
        else if (f.Kind == FieldKind.Radio && input is WrapPanel chips && f.Options.FindIndex(o => o.Value == p.State) is >= 0 and var i) ((RadioButton)chips.Children[i]).IsChecked = true;
        input.BringIntoView();
        (input is StackPanel { Children: [UIElement first, ..] } and not CheckMark ? first : input).Focus();
    }

    public override Size Preferred => new(1100, 780);
    public override string Title => L.T("Fill in the form");
    public override FrameworkElement Preview => _preview;
    public override FrameworkElement Controls => _controls;
    internal override Task Ready => _page.Shown;

    internal override void DevPrepare()
    {
        foreach (var f in _fields.Where(f => !f.ReadOnly))
            Set(f, f.Kind switch
            {
                FieldKind.Check => "on",
                FieldKind.Text => f.MaxLength is > 0 and < 13 ? "ƏЖ42" : "Əli Пример 42",
                _ => f.Options.LastOrDefault().Value ?? "",
            });
        Turn();
        _page.Current = _fields[0];
    }

    public override void Reset() { _values.Clear(); _page.Touched.Clear(); Turn(); }

    public override void OnKey(KeyEventArgs e)
    {
        if (e.Key == Key.PageDown) { _bar.Page++; e.Handled = true; }
        else if (e.Key == Key.PageUp) { _bar.Page--; e.Handled = true; }
    }

    protected override Task Apply() => PdfForms.Run(Job, _values.ToDictionary(v => _fields.IndexOf(v.Key), v => v.Value), _flat.On);
}
