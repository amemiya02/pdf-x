using PdfX.Workspace.Navigation;

namespace PdfX.Workspace.Tests;

internal static class HistoryTests
{
    private readonly record struct Anchor(int Page, float Y);

    public static void Register()
    {
        T.Add("history: browser semantics", () =>
        {
            var h = new NavigationHistory<Anchor>();
            int changed = 0;
            h.Changed += (_, _) => changed++;
            T.True(!h.CanGoBack && !h.CanGoForward);
            T.True(!h.TryGoBack(new Anchor(0, 0), out _));

            // Reading at page 1, jump to 10, then to 20.
            h.Push(new Anchor(1, 0));
            h.Push(new Anchor(10, 5));
            var current = new Anchor(20, 0);

            T.True(h.TryGoBack(current, out var back));
            T.Eq(new Anchor(10, 5), back);
            current = back;
            T.True(h.CanGoForward);
            T.True(h.TryGoBack(current, out back));
            T.Eq(new Anchor(1, 0), back);
            current = back;
            T.True(!h.CanGoBack);
            T.True(h.TryGoForward(current, out var fwd));
            T.Eq(new Anchor(10, 5), fwd);
            current = fwd;
            T.True(h.TryGoForward(current, out fwd));
            T.Eq(new Anchor(20, 0), fwd);
            T.True(!h.CanGoForward);
            T.Eq(2, h.BackCount);

            // Going back then pushing clears forward.
            T.True(h.TryGoBack(fwd, out back));
            h.Push(back);
            T.True(!h.CanGoForward);
            T.Eq(8, changed);
            h.Clear();
            T.True(!h.CanGoBack);
            T.Eq(9, changed);
        });

        T.Add("history: cap 100 drops oldest", () =>
        {
            var h = new NavigationHistory<int>();
            for (int i = 0; i < 150; i++) h.Push(i);
            T.Eq(100, h.BackCount);
            int cur = 999, n = 0, last = -1;
            while (h.TryGoBack(cur, out int t)) { cur = t; last = t; n++; }
            T.Eq(100, n);
            T.Eq(50, last);
            T.Eq(100, h.ForwardCount);
        });
    }
}
