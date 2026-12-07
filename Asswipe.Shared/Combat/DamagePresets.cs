namespace Asswipe.Shared.Combat;

/// <summary>
/// Stock melee and thrown hits (effective striking mass in kg, speed in m/s, base damage, sharpness) used by the Armor
/// Editor's test hit and the <c>strike</c> console command until weapons supply their own numbers.
/// </summary>
public static class DamagePresets
{
    public static readonly (string Name, DamageInput Input)[] Melee =
    {
        ("Sword", DamageInput.Melee(DamageType.Blade, 1.5f, 12f, 40f, 0.9f)),
        ("Axe", DamageInput.Melee(DamageType.Blade, 2.5f, 11f, 55f, 0.7f)),
        ("Mace", DamageInput.Melee(DamageType.Blunt, 2.5f, 10f, 35f)),
        ("Sledgehammer", DamageInput.Melee(DamageType.Blunt, 6f, 9f, 60f)),
        ("Punch", DamageInput.Melee(DamageType.Unarmed, 3f, 8f, 10f)),
        ("Kick", DamageInput.Melee(DamageType.Unarmed, 6f, 9f, 18f)),
        ("ThrownKnife", DamageInput.Melee(DamageType.Throwable, 0.25f, 15f, 25f, 0.9f)),
        ("ThrownRock", DamageInput.Melee(DamageType.Throwable, 1f, 15f, 15f))
    };

    public static bool TryGet(string name, out DamageInput input)
    {
        foreach (var (n, i) in Melee)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) { input = i; return true; }
        input = default;
        return false;
    }
}
