internal enum ThrowableKind { None, HighExplosive, Fire }

// player_hurt reports rounded damage. The integer HP delta includes fractional carry,
// excludes armor, and cannot exceed remaining health on a lethal hit.
internal readonly record struct ThrowableImpact(int Tick, int Attacker, int HealthBefore, ThrowableKind Kind)
{
    internal int HealthLoss(int tick, int attacker, int healthAfter, ThrowableKind kind, int reported) =>
        Tick == tick && Attacker == attacker && Kind == kind && kind != ThrowableKind.None
            ? Math.Max(0, HealthBefore - Math.Max(healthAfter, 0))
            : reported;
}

// Inputs and output are pre-hitgroup, pre-armor values from OnPlayerTakeDamagePre.
// Native CS2 still handles hit locations, armor, scoring, death and damage events.
internal static class MutationDamage
{
    // A normal infected has 1800 HP and starts with helmet + armor. Baseline AWP:
    // 2 × 4 × 210 × .975 = 1638; one chest hit adds ~205 (1843 total).
    internal const float DirectAwpMinimum = 210f;

    // Inflictor names in the pre-hook and weapon names in player_hurt differ.
    internal static ThrowableKind Throwable(string? source) => source switch
    {
        "hegrenade" or "hegrenade_projectile" or "weapon_hegrenade" => ThrowableKind.HighExplosive,
        "inferno" or "molotov" or "incgrenade" or "molotov_projectile" or "incgrenade_projectile"
            or "weapon_molotov" or "weapon_incgrenade" => ThrowableKind.Fire,
        _ => ThrowableKind.None
    };

    internal static float Apply(string? source, float damage, int bonusPercent, bool penetrated)
    {
        if (damage <= 0) return damage;
        float scale = source switch
        {
            "inferno" or "molotov_projectile" or "incgrenade_projectile" or "hegrenade_projectile"
                or "weapon_molotov" or "weapon_incgrenade" or "weapon_hegrenade" => 4f,
            _ => 1.3f
        };
        float scaled = damage * scale * (1f + bonusPercent / 100f);
        // The floor never stacks with the team bonus or reverses penetration falloff.
        return source == "weapon_awp" && !penetrated ? MathF.Max(scaled, DirectAwpMinimum) : scaled;
    }
}
