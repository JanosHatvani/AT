using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>
/// Blokk-lépések: feltételes végrehajtás és ciklusok a lépéslistában, mindhárom modulban egyformán.
///   • IfVisible / IfNotVisible — a blokk csak akkor fut le, ha az elem látszik / nem látszik
///   • RepeatTimes — a blokk N-szer fut le (az Érték mezőben a szám)
///   • WhileVisible — a blokk addig ismétlődik, amíg az elem látszik
///   • EndBlock — a blokk vége
/// A blokkok egymásba ágyazhatók. A blokk-lépéseket a futtató ciklus maga kezeli (a driver nem látja őket).
/// </summary>
public static class BlockFlow
{
    public const string IfVisible = "IfVisible";
    public const string IfNotVisible = "IfNotVisible";
    public const string RepeatTimes = "RepeatTimes";
    public const string WhileVisible = "WhileVisible";
    public const string EndBlock = "EndBlock";

    /// <summary>Egy WhileVisible ciklus legfeljebb ennyiszer ismétlődhet (végtelen ciklus ellen).</summary>
    public const int MaxLoopIterations = 200;

    public static bool IsBlockAction(string? action)
        => action is IfVisible or IfNotVisible or RepeatTimes or WhileVisible or EndBlock;

    public static bool IsBlockStart(string? action)
        => action is IfVisible or IfNotVisible or RepeatTimes or WhileVisible;

    private static bool IsLoop(string? action) => action is RepeatTimes or WhileVisible;

    /// <summary>A futás alatt a ciklusok számlálóit tartja (blokk-kezdő lépés indexe → eddigi körök).</summary>
    public sealed class State
    {
        public Dictionary<int, int> Iterations { get; } = new();
    }

    public sealed record Decision(int NextIndex, bool Failed, string Message);

    /// <summary>Páros-e a blokkok nyitása és zárása? Hibaüzenetek listája (üres, ha rendben).</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<TestStep> steps)
    {
        var problems = new List<string>();
        var stack = new Stack<int>();
        for (var i = 0; i < steps.Count; i++)
        {
            if (IsBlockStart(steps[i].Action))
                stack.Push(i);
            else if (steps[i].Action == EndBlock)
            {
                if (stack.Count == 0)
                    problems.Add($"A(z) {i + 1}. lépés „Blokk vége”, de nincs hozzá nyitó blokk.");
                else
                    stack.Pop();
            }
        }

        foreach (var open in stack)
            problems.Add($"A(z) {open + 1}. lépésben nyitott blokknak nincs „Blokk vége” lépése.");

        return problems;
    }

    private static bool TryMatch(IReadOnlyList<TestStep> steps, out Dictionary<int, int> endOf, out Dictionary<int, int> startOf)
    {
        endOf = new Dictionary<int, int>();
        startOf = new Dictionary<int, int>();
        var stack = new Stack<int>();
        for (var i = 0; i < steps.Count; i++)
        {
            if (IsBlockStart(steps[i].Action))
                stack.Push(i);
            else if (steps[i].Action == EndBlock && stack.Count > 0)
            {
                var start = stack.Pop();
                endOf[start] = i;
                startOf[i] = start;
            }
        }

        return stack.Count == 0 && steps.Count(s => s.Action == EndBlock) == startOf.Count;
    }

    /// <summary>A lista-nézet behúzásához: minden lépés blokk-mélysége (a blokk-kezdő és a Blokk vége a külső szinten áll).</summary>
    public static int[] ComputeIndents(IReadOnlyList<TestStep> steps)
    {
        var result = new int[steps.Count];
        var depth = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            var action = steps[i].Action;
            if (action == EndBlock)
                depth = Math.Max(0, depth - 1);

            result[i] = depth;

            if (IsBlockStart(action))
                depth++;
        }

        return result;
    }

    /// <summary>
    /// Kiértékeli a blokk-lépést az adott indexen, és megmondja, melyik lépéssel folytatódjon a futás.
    /// <paramref name="resolved"/> a helyőrzőktől megtisztított változata a lépésnek; <paramref name="isVisible"/> a driver
    /// feltétel-vizsgálata (az elem látszik-e a lépés időkorlátján belül).
    /// </summary>
    public static async Task<Decision> EvaluateAsync(
        IReadOnlyList<TestStep> steps, int index, TestStep resolved, State state, Func<TestStep, Task<bool>> isVisible)
    {
        var step = steps[index];
        var action = step.Action;

        if (!TryMatch(steps, out var endOf, out var startOf))
            return new Decision(index + 1, true, "A blokkok nincsenek párban (hiányzó vagy felesleges „Blokk vége” lépés).");

        // EndBlock: ciklusnál visszaugrik a blokk elejére, különben egyszerűen továbblép.
        if (action == EndBlock)
        {
            if (startOf.TryGetValue(index, out var start) && IsLoop(steps[start].Action) && !steps[start].Skip)
                return new Decision(start, false, "Blokk vége — vissza a ciklus elejére");

            return new Decision(index + 1, false, "Blokk vége");
        }

        var afterBlock = endOf[index] + 1;

        if (step.Skip)
            return new Decision(afterBlock, false, "Kihagyva — a blokk nem fut le");

        try
        {
            switch (action)
            {
                case IfVisible:
                case IfNotVisible:
                {
                    var visible = await isVisible(resolved);
                    var met = action == IfVisible ? visible : !visible;
                    return met
                        ? new Decision(index + 1, false, visible ? "Az elem látszik — a blokk lefut" : "Az elem nem látszik — a blokk lefut")
                        : new Decision(afterBlock, false, visible ? "Az elem látszik — a blokk kimarad" : "Az elem nem látszik — a blokk kimarad");
                }

                case RepeatTimes:
                {
                    if (!int.TryParse((resolved.Value ?? "").Trim(), out var count) || count < 0)
                        return new Decision(afterBlock, true, "Az Érték mezőben az ismétlések számát (egész szám) kell megadni.");

                    state.Iterations.TryGetValue(index, out var done);
                    if (done < count)
                    {
                        state.Iterations[index] = done + 1;
                        return new Decision(index + 1, false, $"Ismétlés {done + 1}/{count}");
                    }

                    state.Iterations.Remove(index);
                    return new Decision(afterBlock, false, $"Az ismétlések lefutottak ({count}×)");
                }

                case WhileVisible:
                {
                    var visible = await isVisible(resolved);
                    state.Iterations.TryGetValue(index, out var done);
                    if (!visible)
                    {
                        state.Iterations.Remove(index);
                        return new Decision(afterBlock, false, done == 0
                            ? "Az elem nem látszik — a ciklus nem fut"
                            : $"Az elem eltűnt — a ciklus befejeződött ({done} kör)");
                    }

                    if (done >= MaxLoopIterations)
                    {
                        state.Iterations.Remove(index);
                        return new Decision(afterBlock, true, $"A ciklus {MaxLoopIterations} kör után sem ért véget (az elem még látszik).");
                    }

                    state.Iterations[index] = done + 1;
                    return new Decision(index + 1, false, $"Az elem látszik — {done + 1}. kör");
                }
            }
        }
        catch (Exception ex)
        {
            return new Decision(afterBlock, true, $"A feltétel kiértékelése sikertelen: {ex.Message}");
        }

        return new Decision(index + 1, false, "");
    }
}
