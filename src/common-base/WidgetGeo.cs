// WidgetGeo.cs - ONE coordinate space for widget placement (posfix 2026-12-05).
// Everything here is in SCREEN pixels (= window pixels; the widgets are per-monitor DPI unaware forms on a 100 % scale screen,
// but the math does not assume that). CSS px from a page are converted ONCE, in FsStable.HandleVisibleRect via CssToClient
// (WebView ZoomFactor x DPI, e.g. Sistem / Ag zoom ~0.915), and stored here as the card's client rect. No other place converts.
//
// card     = the visible glass card (what the user sees), without the transparent shadow pad
// envelope = the open-size area the host window covers (card + room to grow), shares ONE corner (the anchor) with the card
// anchor   = "tl" | "tr" | "bl" | "br": the card corner that never moves on expand / collapse. Picked from where the card is:
//            a card in the right half grows to the left, a card in the lower half grows upwards. So a card in the bottom-right
//            corner grows left + up from its bottom-right corner, a card in the top-left corner grows right + down.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

static class WidgetGeo
{
    public const int Margin = 16;   // designer margin to the screen edges / taskbar
    public const int Gap = 16;      // gap kept to a neighbour when a drop is moved off it
    public const int Snap = 16;     // a card dropped within this distance of the margin line sticks to the margin

    // ---------------- visible card store (client px of the window, set from the page's "vr:" report) ----------------
    static readonly Dictionary<IntPtr, Rectangle> vis = new Dictionary<IntPtr, Rectangle>();
    public static void SetVisible(Form f, Rectangle clientCard) { try { if (f != null && f.IsHandleCreated) vis[f.Handle] = clientCard; } catch { } }
    public static bool TryVisible(Form f, out Rectangle clientCard)
    {
        clientCard = Rectangle.Empty;
        try { return f != null && f.IsHandleCreated && vis.TryGetValue(f.Handle, out clientCard) && clientCard.Width > 4 && clientCard.Height > 4; } catch { return false; }
    }
    // visible card in screen px (window position + client rect), or fallback when the page has not reported yet
    public static Rectangle ScreenCard(Form f, Rectangle fallback)
    {
        Rectangle c;
        if (TryVisible(f, out c)) return new Rectangle(f.Left + c.X, f.Top + c.Y, c.Width, c.Height);
        return fallback;
    }

    // ---------------- anchor / envelope ----------------
    public static string AnchorFor(Rectangle card, Rectangle area)
    {
        bool right = card.Left + card.Width / 2.0 > area.Left + area.Width / 2.0;
        bool bottom = card.Top + card.Height / 2.0 > area.Top + area.Height / 2.0;
        return (bottom ? "b" : "t") + (right ? "r" : "l");
    }
    public static string Norm(string a) { return a == "tl" || a == "tr" || a == "bl" || a == "br" ? a : ""; }
    public static bool Right(string a) { return a != null && a.Length == 2 && a[1] == 'r'; }
    public static bool Bottom(string a) { return a != null && a.Length == 2 && a[0] == 'b'; }
    public static Point Corner(Rectangle r, string a) { return new Point(Right(a) ? r.Right : r.Left, Bottom(a) ? r.Bottom : r.Top); }
    // rectangle of size s that has its anchor corner at p
    public static Rectangle AtCorner(Point p, Size s, string a) { return new Rectangle(Right(a) ? p.X - s.Width : p.X, Bottom(a) ? p.Y - s.Height : p.Y, s.Width, s.Height); }

    // Envelope that shares the anchor corner with the card, as large as the open size but never past the far margin line:
    // it shrinks instead of shifting, so the anchor corner stays exactly where the card is (0 px).
    public static Rectangle Envelope(string a, Rectangle card, Size open, Rectangle area)
    {
        int w = Math.Max(card.Width, open.Width), h = Math.Max(card.Height, open.Height);
        int availW = Right(a) ? card.Right - (area.Left + Margin) : (area.Right - Margin) - card.Left;
        int availH = Bottom(a) ? card.Bottom - (area.Top + Margin) : (area.Bottom - Margin) - card.Top;
        w = Math.Max(card.Width, Math.Min(w, availW));
        h = Math.Max(card.Height, Math.Min(h, availH));
        return AtCorner(Corner(card, a), new Size(w, h), a);
    }

    // fix 2026-12-11: open (expanded) rect of a fixed-size panel. Same as Envelope when it fits from the anchor corner;
    // when it would cross the work area edge it is shifted (not shrunk) so it stays Margin px inside.
    public static Rectangle OpenRect(string a, Rectangle card, Size open, Rectangle area)
    {
        int w = Math.Max(card.Width, open.Width), h = Math.Max(card.Height, open.Height);
        Rectangle r = AtCorner(Corner(card, a), new Size(w, h), a);
        if (r.Left >= area.Left && r.Top >= area.Top && r.Right <= area.Right && r.Bottom <= area.Bottom) return r;
        int x = r.X, y = r.Y;
        if (r.Right > area.Right) x = area.Right - Margin - w;
        if (r.Bottom > area.Bottom) y = area.Bottom - Margin - h;
        if (x < area.Left) x = area.Left + Margin;
        if (y < area.Top) y = area.Top + Margin;
        if (w > area.Width - 2 * Margin) x = area.Left + Math.Max(0, (area.Width - w) / 2);
        if (h > area.Height - 2 * Margin) y = area.Top + Math.Max(0, (area.Height - h) / 2);
        return new Rectangle(x, y, w, h);
    }

    // ---------------- drop: keep where dropped; stay on screen; edge stick; no overlap ----------------
    public static Rectangle Inside(Rectangle r, Rectangle area)
    {
        int x = r.X, y = r.Y;
        if (x + r.Width > area.Right) x = area.Right - r.Width;
        if (y + r.Height > area.Bottom) y = area.Bottom - r.Height;
        if (x < area.Left) x = area.Left;
        if (y < area.Top) y = area.Top;
        return new Rectangle(x, y, r.Width, r.Height);
    }
    public static Rectangle StickEdges(Rectangle r, Rectangle area)
    {
        int x = r.X, y = r.Y;
        if (x - area.Left < Margin + Snap) x = area.Left + Margin;
        else if (area.Right - r.Right < Margin + Snap) x = area.Right - Margin - r.Width;
        if (y - area.Top < Margin + Snap) y = area.Top + Margin;
        else if (area.Bottom - r.Bottom < Margin + Snap) y = area.Bottom - Margin - r.Height;
        if (r.Width > area.Width - 2 * Margin) x = r.X;     // does not fit between the margins: keep
        if (r.Height > area.Height - 2 * Margin) y = r.Y;
        return Inside(new Rectangle(x, y, r.Width, r.Height), area);
    }
    static bool Hit(Rectangle r, List<Rectangle> peers, int gap)
    {
        foreach (Rectangle p in peers)
        {
            Rectangle q = gap > 0 ? Rectangle.Inflate(p, gap - 1, gap - 1) : p;
            if (r.IntersectsWith(q)) return true;
        }
        return false;
    }
    public static bool Overlaps(Rectangle r, List<Rectangle> peers) { return Hit(r, peers, 0); }

    // card = where the user let go (screen px). prev = where the card was before the drag (used when no free spot exists).
    // Returns the final card rect. why: "" (as dropped), "edge" (stuck to the margin), "gap" (moved next to a neighbour), "blocked".
    public static Rectangle Drop(string self, Rectangle card, Rectangle prev, Rectangle area, out string why)
    {
        why = "";
        List<Rectangle> peers = WidgetLayout.PeerCards(self);
        Rectangle c = StickEdges(card, area);
        if (c.Location != card.Location) why = "edge";
        if (!Overlaps(c, peers)) return c;
        // nearest free spot that keeps Gap px to every neighbour; candidates: beside / above / below each neighbour,
        // aligned with it, the margin lines, and the dropped position itself
        var xs = new List<int> { c.X, area.Left + Margin, area.Right - Margin - c.Width };
        var ys = new List<int> { c.Y, area.Top + Margin, area.Bottom - Margin - c.Height };
        foreach (Rectangle p in peers)
        {
            xs.Add(p.Right + Gap); xs.Add(p.Left - Gap - c.Width); xs.Add(p.Left); xs.Add(p.Right - c.Width);
            ys.Add(p.Bottom + Gap); ys.Add(p.Top - Gap - c.Height); ys.Add(p.Top); ys.Add(p.Bottom - c.Height);
        }
        Rectangle best = Rectangle.Empty; double bestD = double.MaxValue;
        foreach (int x in xs) foreach (int y in ys)
        {
            Rectangle k = new Rectangle(x, y, c.Width, c.Height);
            if (k.Left < area.Left || k.Top < area.Top || k.Right > area.Right || k.Bottom > area.Bottom) continue;
            if (Hit(k, peers, Gap)) continue;
            double dx = k.X - card.X, dy = k.Y - card.Y, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = k; }
        }
        if (best != Rectangle.Empty) { why = "gap"; return best; }
        why = "blocked";
        return prev;
    }
    public static string Fmt(Rectangle r) { return r.X + "," + r.Y + "," + r.Width + "x" + r.Height; }
}
