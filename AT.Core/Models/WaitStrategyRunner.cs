namespace AT.Core.Models;

/// <summary>
/// Egy elem pillanatnyi állapota a várakozási stratégiához — a drivereknek (Selenium / Appium /
/// FlaUI) kell kiolvasniuk, a közös logika (WaitStrategyRunner) ebből dönti el, készen áll-e az elem.
/// </summary>
public readonly record struct ElementProbe(bool Visible, bool Enabled, int X, int Y, int Width, int Height);

/// <summary>
/// Közös "okos várakozás": egy interakció (kattintás, beírás…) előtt megvárja, hogy az elem a
/// lépésnél beállított állapotba kerüljön (látható / kattintható / stabil), és ha a művelet
/// átmeneti hibával (pl. egy felugró réteg takarja, az elem újrarajzolódott) elhasal, a lépés
/// időkorlátján belül újra megpróbálja. Modul-független: az elemtípust és az állapot-kiolvasást
/// a hívó driver adja.
/// </summary>
public static class WaitStrategyRunner
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan StableFor = TimeSpan.FromMilliseconds(300);

    public static string Label(WaitStrategy strategy) => strategy switch
    {
        WaitStrategy.Present => "megjelenés",
        WaitStrategy.Visible => "látható",
        WaitStrategy.Clickable => "kattintható",
        WaitStrategy.Stable => "stabil",
        _ => strategy.ToString()
    };

    /// <summary>
    /// Megkeresi az elemet (find), és a stratégia szerinti állapotig vár. Present esetén csak a
    /// megtalálásig (a régi viselkedés). A teljes várakozás a budget-en belül marad; ha letelik,
    /// a timeoutError által gyártott kivételt dobja, amelyben ott a konkrét ok is.
    /// </summary>
    /// <param name="probe">Az elem állapota; null, ha az elem közben elavult (újra kell keresni).</param>
    public static T WaitUntilReady<T>(
        Func<T> find,
        Func<T, ElementProbe?> probe,
        WaitStrategy strategy,
        TimeSpan budget,
        Func<string, Exception> timeoutError)
    {
        var deadline = DateTime.UtcNow + budget;
        var element = find();

        if (strategy == WaitStrategy.Present)
            return element;

        ElementProbe? last = null;
        var stableSince = DateTime.UtcNow;
        var problem = "az elem állapota nem olvasható";

        while (true)
        {
            var state = probe(element);

            if (state is null)
            {
                // Elavult elem (újrarajzolódott a felület): új keresés, a stabilitás-mérés újraindul.
                element = find();
                last = null;
                problem = "az elem újratöltődött";
            }
            else
            {
                var s = state.Value;

                if (!s.Visible)
                {
                    problem = "az elem nem látható";
                }
                else if (strategy >= WaitStrategy.Clickable && !s.Enabled)
                {
                    problem = "az elem le van tiltva";
                }
                else if (strategy == WaitStrategy.Stable)
                {
                    var moved = last is null
                        || last.Value.X != s.X || last.Value.Y != s.Y
                        || last.Value.Width != s.Width || last.Value.Height != s.Height;

                    if (moved)
                    {
                        last = s;
                        stableSince = DateTime.UtcNow;
                    }

                    if (DateTime.UtcNow - stableSince >= StableFor)
                        return element;

                    problem = "az elem még mozog vagy animálódik";
                }
                else
                {
                    return element;
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw timeoutError(
                    $"Az elem nem lett \"{Label(strategy)}\" állapotú {budget.TotalSeconds:0.#} mp alatt ({problem}).");
            }

            Thread.Sleep(PollInterval);
        }
    }

    /// <summary>
    /// Elem-interakció várakozással és újrapróbálással: megvárja a készenlétet, végrehajtja a
    /// műveletet, és ha az átmeneti hibával (isRetryable) elhasal, a budget lejártáig újra próbálja.
    /// Present stratégiánál nincs újrapróbálás — pontosan a régi viselkedés.
    /// </summary>
    public static void Interact<T>(
        Func<T> find,
        Func<T, ElementProbe?> probe,
        Action<T> action,
        Func<Exception, bool> isRetryable,
        WaitStrategy strategy,
        TimeSpan budget,
        Func<string, Exception> timeoutError)
    {
        var deadline = DateTime.UtcNow + budget;

        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining < TimeSpan.FromMilliseconds(250))
                remaining = TimeSpan.FromMilliseconds(250);

            var element = WaitUntilReady(find, probe, strategy, remaining, timeoutError);

            try
            {
                action(element);
                return;
            }
            catch (Exception ex) when (strategy != WaitStrategy.Present
                                       && isRetryable(ex)
                                       && DateTime.UtcNow < deadline)
            {
                // Pl. egy másik elem takarja (felugró réteg, betöltő-kör) — egy pillanat múlva újra.
                Thread.Sleep(RetryInterval);
            }
        }
    }
}
