namespace MagPlaySid;

/// <summary>The ways the sound's spectrum can be shown. The settings keep the chosen one by its number, so a new
/// one goes last; <see cref="Meters.Order"/> says in which order they are shown.</summary>
internal enum MeterKind
{
    Spectrum,
    Landscape,
    Neon,
    LastNinja,
    DireGuys,
    Outrun,
    Aurora,
    Pixels,
    Particles,
    Fluid,
    Molten,
    Face,
    Fireworks,
    Christmas,
}

internal static class Meters
{
    /// <summary>The meters in the order the menu lists them and a click on the meter goes through them.</summary>
    public static readonly MeterKind[] Order =
    [
        MeterKind.Spectrum, MeterKind.Landscape, MeterKind.Neon, MeterKind.LastNinja, MeterKind.DireGuys, MeterKind.Outrun,
        MeterKind.Aurora, MeterKind.Pixels, MeterKind.Particles, MeterKind.Fluid, MeterKind.Molten, MeterKind.Face,
        MeterKind.Christmas, MeterKind.Fireworks,
    ];

    /// <summary>The meter <paramref name="steps"/> on from <paramref name="kind"/>, round from the last to the first.</summary>
    public static MeterKind After(MeterKind kind, int steps)
    {
        int count = Order.Length;
        return Order[(((Array.IndexOf(Order, kind) + steps) % count) + count) % count];
    }
}
