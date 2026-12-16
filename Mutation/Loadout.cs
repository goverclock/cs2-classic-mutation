using System.Text.Json;
using Microsoft.Extensions.Logging;
using P = CounterStrikeSharp.API.Core.CCSPlayerController;

public sealed partial class Mutation
{
    sealed class Loadout
    {
        public string Primary { get; set; } = "weapon_m4a1";
        public string Secondary { get; set; } = "weapon_hkp2000";
        public List<string> Extras { get; set; } = new();
        public bool Defuser { get; set; }
    }
    readonly Dictionary<int, Loadout> loadouts = new();
    static bool Pistol(string name) => name is "hkp2000" or "usp_silencer" or "elite" or "p250"
        or "fiveseven" or "cz75a" or "deagle" or "revolver" or "tec9" or "glock";
    static bool Extra(string name) => name is "incgrenade" or "molotov" or "smokegrenade"
        or "flashbang" or "hegrenade" or "decoy" or "taser";
    // The local server has one human. Never read or save a bot's inventory.
    string KitPath => Path.Combine(ModuleDirectory, "local-loadout.json");
    Loadout Kit(P p)
    {
        if (loadouts.TryGetValue(p.Slot, out var kit)) return kit;
        try
        {
            if (File.Exists(KitPath) && JsonSerializer.Deserialize<Loadout>(File.ReadAllText(KitPath)) is {} saved &&
                saved.Primary is { } primary && (Primaries.Any(x => x.Item == primary) ||
                    (primary.StartsWith("weapon_") && BuyMenuPrimaries.Contains(primary[7..]))) &&
                saved.Secondary?.StartsWith("weapon_") == true && Pistol(saved.Secondary[7..]) &&
                saved.Extras is { Count: <= 8 } && saved.Extras.All(Extra))
                return loadouts[p.Slot] = saved;
        }
        catch (Exception ex) { Logger.LogWarning(ex, "Cannot read local loadout"); }
        return loadouts[p.Slot] = new Loadout();
    }
    void SaveKit(Loadout kit)
    {
        try
        {
            File.WriteAllText(KitPath + ".tmp", JsonSerializer.Serialize(kit));
            File.Move(KitPath + ".tmp", KitPath, true);
        }
        catch (Exception ex) { Logger.LogWarning(ex, "Loadout saved for this session only"); }
    }
    void RememberPurchase(P p, string item)
    {
        var kit = Kit(p);
        if (BuyMenuPrimaries.Contains(item)) kit.Primary = "weapon_" + item;
        else if (Pistol(item)) kit.Secondary = "weapon_" + item;
        else if (item == "defuser") kit.Defuser = true;
        else if (Extra(item))
        {
            if (item is "molotov" or "incgrenade") kit.Extras.RemoveAll(x => x is "molotov" or "incgrenade");
            if (kit.Extras.Count(x => x == item) < (item == "flashbang" ? 2 : 1)) kit.Extras.Add(item);
        }
        else return;
        SaveKit(kit);
    }
}
