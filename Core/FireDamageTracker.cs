namespace UmbrellaRanked.Core;

/// <summary>
/// Remembers who hurt whom only with fire since the victim's last death, because the death
/// event says who assisted but not with what. Keyed by player slot. Game thread only.
/// </summary>
public sealed class FireDamageTracker
{
    // true while every hit of that attacker on that victim was fire.
    private readonly Dictionary<(int Victim, int Attacker), bool> _onlyFire = new();

    /// <summary>Burning ground plus the direct hit of the grenade that starts it.</summary>
    public static bool IsFire(string? rawWeapon)
    {
        var weapon = rawWeapon ?? string.Empty;
        if (weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
        {
            weapon = weapon[7..];
        }

        return weapon.Equals("inferno", StringComparison.OrdinalIgnoreCase) ||
            weapon.Equals("molotov", StringComparison.OrdinalIgnoreCase) ||
            weapon.Equals("incgrenade", StringComparison.OrdinalIgnoreCase);
    }

    public void Record(int victimSlot, int attackerSlot, string? weapon)
    {
        var key = (victimSlot, attackerSlot);
        _onlyFire[key] = IsFire(weapon) && _onlyFire.GetValueOrDefault(key, true);
    }

    /// <returns><c>false</c> too when no damage is known, such as a flash assist.</returns>
    public bool HurtOnlyWithFire(int victimSlot, int attackerSlot)
    {
        return _onlyFire.GetValueOrDefault((victimSlot, attackerSlot), false);
    }

    public void ClearVictim(int slot)
    {
        Remove(key => key.Victim == slot);
    }

    public void ClearPlayer(int slot)
    {
        Remove(key => key.Victim == slot || key.Attacker == slot);
    }

    public void Clear()
    {
        _onlyFire.Clear();
    }

    private void Remove(Func<(int Victim, int Attacker), bool> match)
    {
        if (_onlyFire.Count == 0)
        {
            return;
        }

        foreach (var key in _onlyFire.Keys.Where(match).ToArray())
        {
            _onlyFire.Remove(key);
        }
    }
}
