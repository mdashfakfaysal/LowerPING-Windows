namespace LowerPING;

/// <summary>Contract between the v3 window and the tweak engine. The window never writes a setting itself.</summary>
public enum TweakKind { GameLane, ScanBlocker }
public enum TweakPhase { Off, On, Unavailable, NeedsRecovery }

/// <param name="Detail">One plain sentence for the user, including why a tweak is unavailable.</param>
public record TweakStatus(TweakKind Kind, TweakPhase Phase, string Detail, double? MeasuredGainMs = null);

/// <param name="Kind">Null while measuring the original state or checking the final result.</param>
public record TweakProgress(TweakKind? Kind, string Label, int Step, int Steps, double? MedianMs = null);

/// <param name="GainMs">Reduction in slow pings (p95). Null when there was not enough evidence.</param>
public record TweakResult(TweakKind Kind, Outcome Outcome, string Reason, double? GainMs, bool Restored);

public record BoostRequest(IReadOnlyList<TweakKind> Tweaks, string Target, string? GameExecutable, ulong UplinkBitsPerSecond)
{
    public bool AutomaticWifi { get; init; }
}

public interface ITweakEngine
{
    Task<IReadOnlyList<TweakStatus>> StatusAsync(CancellationToken ct);

    /// <summary>Tests each tweak against the original state and always restores it before returning.</summary>
    Task<IReadOnlyList<TweakResult>> TryAsync(BoostRequest request, IProgress<TweakProgress> progress, CancellationToken ct);

    /// <summary>Turns on tweaks that improved in the latest <see cref="TryAsync"/>. Anything else is refused.</summary>
    Task KeepAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct);

    /// <summary>Restores the original state and verifies it by reading it back.</summary>
    Task RestoreAsync(IReadOnlyList<TweakKind> tweaks, CancellationToken ct);
}
