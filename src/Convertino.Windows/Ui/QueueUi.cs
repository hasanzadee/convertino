using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Convertino.Native;

namespace Convertino.Ui;

/// <summary>The card of a big batch: pause and stop while it runs, "Retry" when some failed. A click on it only hides it.</summary>
sealed class BatchView : IBatchView
{
    readonly ScreenPoint _where;
    ToastWindow _t;

    public BatchView(ScreenPoint where, string? icon, Action pause, Action stop)
    {
        _where = where;
        _t = Toasts.Create(new POINT(where.X, where.Y));
        _t.SetRunning("", " ", Icons.Glyph(icon) ?? "\uE8B7");
        _t.SetBatch(pause);
        _t.OnCancel = stop;
        Toasts.Show(_t);
    }

    public void Update(BatchLook look) => _t.Update(look);

    public void Done(string title, string text, IReadOnlyList<string> outputs, string? icon, bool error, string? button, Action? onButton)
    {
        if (_t.Gone) // hidden while it ran: what came of it is still worth a card
        {
            _t = Toasts.Create(new POINT(_where.X, _where.Y));
            Toasts.Show(_t);
        }
        _t.Outputs.AddRange(outputs);
        _t.SetDone(title, text, null, Icons.Glyph(icon) ?? "\uE73E", error);
        if (button != null) _t.SetRetry(button, onButton!);
    }

    public void Dismiss() => _t.Dismiss();
}

/// <summary>The panel's Queue card: big batches at work, paused, cut short or with failures (<see cref="JobQueue"/>).</summary>
public sealed partial class Flyout
{
    readonly StackPanel _queue = new();
    readonly List<Action> _queueLive = []; // rewrite a row's numbers in place
    DispatcherTimer? _queueTimer;

    UIElement QueueSection()
    {
        (_queue.Parent as Panel)?.Children.Remove(_queue); // from the build before
        FillQueue();
        if (_queueTimer == null)
        {
            _queueTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _queueTimer.Tick += (_, _) => { if (IsVisible) foreach (var a in _queueLive) a(); };
            _queueTimer.Start();
            JobQueue.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible) FillQueue(); });
        }
        return _queue;
    }

    void FillQueue()
    {
        _queue.Children.Clear();
        _queueLive.Clear();
        var all = JobQueue.All();
        if (all.Count == 0) return;
        var body = new StackPanel();
        foreach (var b in all) body.Children.Add(QueueRow(b));
        _queue.Children.Add(Label(L.T("Queue")));
        _queue.Children.Add(Card(body, new Thickness(0)));
    }

    UIElement QueueRow(Batch b)
    {
        const double Wide = W - 26 - 40 - 60; // the card's padding, the icon, two buttons
        var status = new TextBlock { Text = b.Status(file: false), FontFamily = TextF, FontSize = 11, Foreground = B(T.SubText), TextWrapping = TextWrapping.Wrap };
        var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Background = new LinearGradientBrush(T.AccentA, T.AccentB, 0), Width = Wide * b.Progress };
        var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = B(A(T.SubText, .16)), Child = bar, Margin = new Thickness(0, 5, 0, 2) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = b.Title, FontFamily = TextF, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = B(T.Text), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(status);
        if (b.Left > 0) text.Children.Add(track);
        _queueLive.Add(() => { status.Text = b.Status(file: false); bar.Width = Wide * b.Progress; });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (b.Left > 0)
        {
            bool goes = b.State is BatchState.Running or BatchState.Waiting;
            buttons.Children.Add(QueueButton(goes ? "\uE769" : "\uE768", goes ? L.T("Pause") : L.T("Continue"), () => { if (goes) JobQueue.Pause(b); else JobQueue.Resume(b); }));
        }
        buttons.Children.Add(QueueButton("\uE711", b.Left > 0 ? L.T("Stop; the files that are ready stay") : L.T("Take it off the list"), () => JobQueue.Cancel(b)));
        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(Beside(IconBox(b.Info.Icon is { } i && Ui.Icons.Glyph(i) != null ? i : "picture"), text));

        var all = new StackPanel { Margin = new Thickness(0, 5, 0, 5), Children = { row } };
        if (b.Failed == 0) return all;
        var bad = b.Files.Where(f => f.State == FileState.Failed).ToList();
        foreach (var f in bad.Take(4))
            all.Children.Add(new TextBlock
            {
                Text = $"{System.IO.Path.GetFileName(f.Path)}: {L.Saved(f.Why ?? "")}", FontFamily = TextF, FontSize = 11, Foreground = B(T.Danger), ToolTip = f.Path,
                TextWrapping = TextWrapping.Wrap, MaxHeight = 45, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(40, 3, 0, 0),
            });
        if (bad.Count > 4) all.Children.Add(new TextBlock { Text = L.N(bad.Count - 4, "and {0} more", "and {0} more"), FontFamily = TextF, FontSize = 11, Foreground = B(T.SubText), Margin = new Thickness(40, 3, 0, 0) });
        var retry = (FrameworkElement)FooterButton("\uE72C", L.T("Retry the failed ones"), () => JobQueue.Retry(b));
        retry.Margin = new Thickness(30, 2, 0, 0);
        all.Children.Add(retry);
        return all;
    }

    /// <summary>A real button: Tab reaches it, Space and Enter press it.</summary>
    Button QueueButton(string glyph, string tip, Action click)
    {
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border), "bd");
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;
        foreach (var on in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var t = new Trigger { Property = on, Value = true };
            t.Setters.Add(new Setter(Border.BackgroundProperty, B(T.IsDark ? A(Colors.White, .1) : A(Colors.White, .7)), "bd"));
            tpl.Triggers.Add(t);
        }
        var b = new Button
        {
            Template = tpl, Width = 30, Height = 30, ToolTip = tip, Cursor = Cursors.Hand,
            Content = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 12, Foreground = B(T.SubText) },
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }
}
