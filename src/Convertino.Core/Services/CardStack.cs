namespace Convertino.Services;

/// <summary>
/// Where the cards in the corner of a screen go: from the bottom right upwards, then in further columns to the left, so none
/// leaves the screen. When there isn't room for all, questions get their places first and what is left over lies on top of
/// other cards, never on a question.
/// </summary>
public static class CardStack
{
    /// <param name="Work">The part of the screen that is free for windows, in its pixels; cards with the same one share it.</param>
    /// <param name="Edge">Between the cards and the edge of the screen.</param>
    /// <param name="Gap">Between two cards.</param>
    public readonly record struct Card(Spot Work, int W, int H, int Edge, int Gap, bool Asks);

    /// <summary>The top left corners, in the order of the cards.</summary>
    public static (int X, int Y)[] Place(IReadOnlyList<Card> cards)
    {
        var r = new (int X, int Y)[cards.Count];
        foreach (var screen in Enumerable.Range(0, cards.Count).GroupBy(i => cards[i].Work))
            if (!Fill(cards, [.. screen], r, false)) Fill(cards, [.. screen.OrderBy(i => !cards[i].Asks)], r, true);
        return r;
    }

    static bool Fill(IReadOnlyList<Card> cards, int[] order, (int X, int Y)[] r, bool all)
    {
        Spot At(int i) => new(r[i].X, r[i].Y, cards[i].W, cards[i].H);
        int column = 0, bottom = int.MinValue;
        for (int n = 0; n < order.Length; n++)
        {
            var c = cards[order[n]];
            int low = c.Work.Bottom - c.Edge, top = c.Work.Y + c.Gap;
            if (bottom == int.MinValue) bottom = low;
            // one that is higher than the screen shows its top, where the title is
            if (bottom - c.H < top && bottom != low) { column++; bottom = low; }
            int x = c.Work.Right - c.Edge - c.W - column * (c.W + c.Gap), y = Math.Max(top, bottom - c.H);
            if (x < c.Work.X && column > 0)
            {
                if (!all) return false;
                (int X, int Y) Over(int o) => (r[o].X, Math.Max(top, r[o].Y + cards[o].H - c.H));
                var placed = order[..n];
                var under = placed.Reverse().Where(o => !cards[o].Asks).Select(o => (int?)o)
                    .FirstOrDefault(o => !placed.Any(q => cards[q].Asks && At(q).Meets(new(Over(o!.Value).X, Over(o.Value).Y, c.W, c.H))));
                r[order[n]] = Over(under ?? placed[^1]);
                continue;
            }
            r[order[n]] = (x, y);
            bottom = y - c.Gap;
        }
        return true;
    }
}
