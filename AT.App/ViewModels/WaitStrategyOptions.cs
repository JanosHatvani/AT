using AT.Core.Models;

namespace AT.App.ViewModels;

/// <summary>A várakozási stratégia legördülő listájának elemei (érték + magyar felirat).</summary>
public sealed record WaitStrategyOption(WaitStrategy Strategy, string Label);

public static class WaitStrategyOptions
{
    public static IReadOnlyList<WaitStrategyOption> All { get; } = new[]
    {
        new WaitStrategyOption(WaitStrategy.Present, "Megjelenik (alap, régi viselkedés)"),
        new WaitStrategyOption(WaitStrategy.Visible, "Látható"),
        new WaitStrategyOption(WaitStrategy.Clickable, "Kattintható (ajánlott)"),
        new WaitStrategyOption(WaitStrategy.Stable, "Stabil (nem mozog, animáció után)")
    };
}
