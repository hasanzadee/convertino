using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino.Editors;

/// <summary>
/// The Read aloud window: a voice for the language of the text, how fast, and what comes out; "Listen" plays the beginning.
/// What it knows is in <see cref="SpeakForm"/>; the Avalonia twin is in Convertino.Linux/Editors.
/// </summary>
sealed class SpeakEditor : ChoiceEditor
{
    readonly SpeakForm _form;
    readonly WrapPanel _voices = new(), _languages = new();
    readonly TextBlock _note = Text("", 12, sub: true), _speed;
    readonly Slider _slider;
    readonly Button _listen;
    readonly System.Windows.Controls.Primitives.ToggleButton _split;
    readonly Task _ready;
    int _listening;

    public SpeakEditor(IReadOnlyList<string> files)
    {
        _form = new(files);
        TextBlock Head(string s, double above) { var t = Text(s, weight: FontWeights.SemiBold); t.Margin = new Thickness(0, above, 0, 8); return t; }
        Preview = PdfEditors.Scroller(new StackPanel { Margin = new Thickness(18, 14, 10, 10), Children = { Head(L.T("Voice"), 0), _voices, Head(L.T("Language of the text"), 12), _languages } });
        _slider = UiKit.Slider(.5, 2.5, _form.Speed, v => { _form.Speed = Math.Round(v / .05) * .05; Show(); }, 200);
        var speed = UiKit.LabeledSlider(L.T("Speed"), _slider, out _speed);
        _listen = UiKit.Btn(L.T("Listen"), () => _ = Listen());
        _listen.Margin = new Thickness(0, 0, 0, 6);
        var formats = new List<UIElement> { Beside(L.T("Save as")) };
        foreach (var f in Speak.Available) formats.Add(Spaced(UiKit.Chip(f.ToUpperInvariant(), "speak-as", f == _form.Format, () => _form.Format = f)));
        _split = UiKit.Toggle(L.T("A file for each chapter"), false, on => _form.Split = on);
        formats.Add(Spaced(_split));
        _note.Margin = new Thickness(0, 0, 0, 4);
        _note.MinHeight = 34; // two lines in the longer languages, so nothing jumps
        Controls = new StackPanel { Children = { UiKit.Row(speed, _listen), UiKit.Row([.. formats]), _note } };
        Show();
        _ready = Load();
    }

    static TextBlock Beside(string text) { var l = UiKit.Label(text); l.Margin = new Thickness(0, 0, 10, 6); return l; }
    static UIElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 0, 8, 6); return e; }

    async Task Load()
    {
        try { await _form.Load(Stop.Token); Fill(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Info($"speak window: {ex.Message}"); _note.Text = L.Saved(ex.Message); }
    }

    void Fill()
    {
        _languages.Children.Clear();
        foreach (var (code, name) in _form.Languages) _languages.Children.Add(Spaced(UiKit.Chip(name, "speak-language", code == _form.Language, () => { _form.Speech(code); Voices(); })));
        Voices();
    }

    void Voices()
    {
        _form.Hush();
        _voices.Children.Clear();
        foreach (var v in _form.Voices) _voices.Children.Add(Spaced(UiKit.Chip(_form.Label(v), "speak-voice", v == _form.Voice, () => { _form.Use(v); Show(); })));
        if (_voices.Children.Count == 0) _voices.Children.Add(Text(L.T("None for this language"), sub: true));
        Show();
    }

    void Show()
    {
        _speed.Text = _form.Speed.ToString("0.0#", System.Globalization.CultureInfo.CurrentCulture) + "×";
        _note.Text = _form.Note;
        _split.Visibility = _form.CanSplit ? Visibility.Visible : Visibility.Collapsed;
        _listen.IsEnabled = _form.Ready && _form.Voice != null;
    }

    async Task Listen()
    {
        int mine = ++_listening;
        try
        {
            _listen.Content = L.T("Stop");
            var seconds = await _form.Listen(Stop.Token);
            if (seconds > 0) await Task.Delay(TimeSpan.FromSeconds(seconds), Stop.Token);
            if (mine != _listening) return;
            _form.Hush();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _note.Text = L.Saved(ex.Message); }
        if (mine == _listening) _listen.Content = L.T("Listen");
    }

    public override string Title => L.T("Read aloud");
    public override string SaveLabel => L.T("Start");
    public override FrameworkElement Preview { get; }
    public override FrameworkElement Controls { get; }
    public override void Reset() => _slider.Value = 1;
    public override void Closed() { base.Closed(); _form.Dispose(); }
    internal override Task Ready() => _ready;
    protected override PetalAction Choose() => _form.Choose();
}
