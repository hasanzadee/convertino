using Avalonia.Input;

namespace Convertino.Ui;

/// <summary>A key press in the flower's own window as the petal search takes it.</summary>
static class PetalKeys
{
    /// <summary>The letter or digit as on a US keyboard and as the user's layout has it; '\b' for Backspace; null for other keys and shortcuts.</summary>
    public static (char Latin, char Local)? Of(KeyEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return null;
        if (e.Key == Key.Back) return ('\b', '\b');
        var name = e.PhysicalKey.ToString();
        char latin = e.PhysicalKey switch
        {
            >= PhysicalKey.A and <= PhysicalKey.Z => char.ToLowerInvariant(name[0]),
            >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 or >= PhysicalKey.NumPad0 and <= PhysicalKey.NumPad9 => name[^1],
            PhysicalKey.Semicolon => ';', PhysicalKey.Quote => '\'', PhysicalKey.Comma => ',', PhysicalKey.Period => '.',
            PhysicalKey.BracketLeft => '[', PhysicalKey.BracketRight => ']', PhysicalKey.Backquote => '`',
            _ => '\0',
        };
        char local = e.KeySymbol is { Length: 1 } s && char.IsLetterOrDigit(s[0]) ? s[0] : latin;
        return char.IsLetterOrDigit(local) ? (latin == '\0' ? local : latin, local) : null;
    }
}
