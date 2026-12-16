using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using P = CounterStrikeSharp.API.Core.CCSPlayerController;

public sealed partial class Mutation
{
    const string PackModel = "models/generic/ammo_box_01/ammo_box_01_medium.vmdl";
    readonly List<(float X, float Y, float Z)> ground = new();
    readonly Dictionary<int, uint> placed = new();
    readonly List<CDynamicProp> packs = new();
    float nextPack;
    int ctWins, tWins;

    void SyncScore()
    {
        if (Server.MapName is not ("de_dust2" or "zm_lab07")) return;
        foreach (var team in Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager"))
        {
            if (team.TeamNum != 2 && team.TeamNum != 3) continue;
            int wins = team.TeamNum == 3 ? ctWins : tWins;
            if (team.Score == wins && team.ScoreFirstHalf == wins) continue;
            team.Score = team.ScoreFirstHalf = wins;
            Utilities.SetStateChanged(team, "CTeam", "m_iScore");
            Utilities.SetStateChanged(team, "CCSTeam", "m_scoreFirstHalf");
        }
    }

    sealed class Stock(int capacity, int clip, int reserve)
    {
        public readonly int Capacity = capacity;
        public int PreviousClip = clip;
        public int PreviousReserve = reserve;
        public int Rounds = capacity;
    }
    readonly Dictionary<uint, Stock> ammunition = new();

    // Keep the engine's native reserve units. Reconcile the rounds transferred
    // only when a reload commits, so cancelling the animation costs nothing.
    bool UpdateAmmo(CCSWeaponBase gun, bool refill)
    {
        if (gun.VData is not {} data || data.GearSlot is not
            (gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL) ||
            data.MaxClip1 <= 0 || gun.Clip1 < 0 || gun.ReserveAmmo.IsEmpty) return false;
        int size = data.MaxClip1;
        int unit = data.ReserveAmmoAsClips ? size : 1;
        int clip = gun.Clip1;
        int reserve = gun.ReserveAmmo[0];
        uint key = gun.EntityHandle.Raw;
        if (!ammunition.TryGetValue(key, out var stock))
        {
            stock = new Stock(Math.Max(0, reserve) * unit + size, clip, reserve);
            ammunition[key] = stock;
        }
        bool needed = clip < size || stock.Rounds < stock.Capacity || reserve * unit < stock.Capacity;
        if (refill)
        {
            clip = size;
            stock.Rounds = stock.Capacity;
        }
        else if (clip > stock.PreviousClip)
        {
            int transfer = Math.Min(stock.Rounds, clip - stock.PreviousClip);
            clip = stock.PreviousClip + transfer;
            stock.Rounds -= transfer;
        }
        else if (reserve > stock.PreviousReserve)
        {
            stock.Rounds = Math.Min(stock.Capacity, stock.Rounds + (reserve-stock.PreviousReserve)*unit);
        }
        int shown = (stock.Rounds + unit - 1) / unit;
        if (clip != gun.Clip1)
        {
            gun.Clip1 = clip;
            Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_iClip1");
        }
        if (shown != reserve)
        {
            gun.ReserveAmmo[0] = shown;
            Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_pReserveAmmo");
        }
        stock.PreviousClip = clip;
        stock.PreviousReserve = shown;
        return needed;
    }

    bool Inventory(P player, bool refill)
    {
        if (player.PlayerPawn.Value?.WeaponServices is not {} service) return false;
        bool used = false;
        foreach (var handle in service.MyWeapons)
        {
            if (handle.Value is not { IsValid: true } item) continue;
            var gun = item.As<CCSWeaponBase>();
            // Always process both slots even if the first already consumed a refill.
            if (UpdateAmmo(gun, refill)) used = true;
            if (refill && !player.IsBot && ammunition.TryGetValue(gun.EntityHandle.Raw, out var stock))
                Logger.LogInformation("Pack slot {Player} {Weapon}: clip {Clip}, reserve {Rounds}/{Capacity}",
                    player.Slot, item.DesignerName, gun.Clip1, stock.Rounds, stock.Capacity);
        }
        return used;
    }

    void TrackAmmo()
    {
        if (phase == Phase.Live && packs.Count > 0 && Server.TickCount % 3 == 0)
        {
            var rotation = new QAngle(0, (Server.CurrentTime % 4f) * 90f, 0);
            foreach (var pack in packs)
                if (pack.IsValid) pack.Teleport(null, rotation, null);
        }
        if (phase is not (Phase.Prep or Phase.Live)) return;
        foreach (var player in Players())
        {
            if (infected.ContainsKey(player.Slot) || !Alive(player)) continue;
            if (player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value is { IsValid: true } item)
                UpdateAmmo(item.As<CCSWeaponBase>(), false);
        }
    }

    void ClearPacks()
    {
        foreach (var pack in packs)
            if (pack.IsValid) pack.Remove();
        packs.Clear();
    }

    public override void Unload(bool hotReload) { ClearNumbers(); ClearPacks(); }

    static float Distance(Vector pos, (float X, float Y, float Z) point)
    {
        float x = pos.X-point.X, y = pos.Y-point.Y, z = pos.Z-point.Z;
        return MathF.Sqrt(x*x+y*y+z*z);
    }

    void UpdatePacks(List<P> players, float now)
    {
        packs.RemoveAll(p => !p.IsValid);
        if (now >= nextPack)
        {
            nextPack = now + 30;
            int spawned = 0;
            foreach (var point in ground.OrderBy(_ => Random.Shared.Next()))
            {
                if (packs.Count >= 6 || spawned >= 3) break;
                if (packs.Any(p => p.AbsOrigin is {} pos && Distance(pos, point) < 600)) continue;
                var pack = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
                if (pack is not { IsValid: true }) break;
                pack.SetModel(PackModel);
                pack.Teleport(new Vector(point.X,point.Y,point.Z+5), null, null);
                pack.DispatchSpawn();
                pack.Collision.SolidType = SolidType_t.SOLID_NONE;
                pack.Render = System.Drawing.Color.LightGreen;
                packs.Add(pack);
                spawned++;
            }
            if (spawned > 0) Chat($"新增 {spawned} 个绿色弹药包，人类靠近即可补满弹药。");
        }
        // Resolve overlapping pickup zones in favour of the local player.
        foreach (var p in players.OrderBy(p => p.IsBot))
        {
            if (infected.ContainsKey(p.Slot) || p.PlayerPawn.Value?.AbsOrigin is not {} pos) continue;
            var nearest = packs.FirstOrDefault(pack => pack.AbsOrigin is {} center &&
                Distance(center,(pos.X,pos.Y,pos.Z)) <= 96);
            if (nearest == null || !Inventory(p, true)) continue;
            nearest.Remove();
            packs.Remove(nearest);
            if (!p.IsBot) p.PrintToChat(" [经典变异] 主副武器弹药已补满。");
        }
    }
}
