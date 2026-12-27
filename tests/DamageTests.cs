// Dependency-free: dotnet run --project tests/DamageTests.csproj -c Release
int checks = 0;

void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    checks++;
}

float Scale(float input, float multiplier, int bonus) => input * multiplier * (1f + bonus / 100f);

string?[] standard = [null, "player", "weapon_m4a1", "weapon_ssg08", "weapon_scar20", "weapon_knife"];
string[] grenades = ["inferno", "molotov_projectile", "incgrenade_projectile", "hegrenade_projectile",
    "weapon_molotov", "weapon_incgrenade", "weapon_hegrenade"];
foreach (int bonus in Enumerable.Range(0, 11).Select(i => 10 * i))
foreach (float input in new[] { .125f, 2f, 80f, 112.942955f, 115f })
{
    foreach (var source in standard)
        Check(MutationDamage.Apply(source, input, bonus, false) == Scale(input, 1.3f, bonus), $"normal: {source}");
    foreach (var source in grenades)
        Check(MutationDamage.Apply(source, input, bonus, false) == Scale(input, 4f, bonus), $"grenade: {source}");
    float oldAwp = Scale(input, 1.3f, bonus);
    Check(MutationDamage.Apply("weapon_awp", input, bonus, true) == oldAwp, "penetration");
    Check(MutationDamage.Apply("weapon_awp", input, bonus, false) == Math.Max(oldAwp, 210f), "direct hit");
}
Check(MutationDamage.Apply("weapon_awp", 0f, 10, false) == 0f, "zero damage");

// Lower-bound per-shot model: floor even fractional HP, no benefit from armor depletion.
foreach (int bonus in new[] { 0, 10, 20, 30, 40 })
foreach (float armor in new[] { .975f, 1f })
foreach (string order in new[] { "HHC", "HCH", "CHH", "HHS", "HSH", "SHH" })
{
    int health = 1800;
    foreach (char hit in order)
    {
        Check(health > 0, $"early kill: {order}, +{bonus}%");
        float scaled = MutationDamage.Apply("weapon_awp", 115f, bonus, false);
        float hitMultiplier = hit switch { 'H' => 4f, 'S' => 1.25f, _ => 1f };
        health -= (int)(scaled * hitMultiplier * armor);
    }
    Check(health <= 0 && health + 1200 > 0, $"ordinary vs. elite: {order}, +{bonus}%");
}

foreach (var source in new[] { "hegrenade", "weapon_hegrenade", "hegrenade_projectile" })
    Check(MutationDamage.Throwable(source) == ThrowableKind.HighExplosive, source);
foreach (var source in new[] { "molotov", "incgrenade", "inferno", "molotov_projectile", "incgrenade_projectile",
    "weapon_molotov", "weapon_incgrenade" })
    Check(MutationDamage.Throwable(source) == ThrowableKind.Fire, source);
Check(MutationDamage.Throwable("weapon_awp") == ThrowableKind.None, "firearm classification");
var burn = new ThrowableImpact(42, 1, 1792, ThrowableKind.Fire);
Check(burn.HealthLoss(42, 1, 1788, ThrowableKind.Fire, 3) == 4, "fractional carry");
Check(burn.HealthLoss(42, 1, 1792, ThrowableKind.Fire, 1) == 0, "no phantom number");
Check(burn.HealthLoss(43, 1, 1700, ThrowableKind.Fire, 3) == 3, "stale sample");
Check(burn.HealthLoss(42, 2, 1700, ThrowableKind.Fire, 3) == 3, "different player");
Check(burn.HealthLoss(42, 1, 1700, ThrowableKind.HighExplosive, 3) == 3, "different cause");
var blast = new ThrowableImpact(42, 1, 35, ThrowableKind.HighExplosive);
Check(blast.HealthLoss(42, 1, -34, ThrowableKind.HighExplosive, 69) == 35, "overkill");
Console.WriteLine($"PASS: {checks} damage checks.");
