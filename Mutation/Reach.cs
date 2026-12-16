using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

public sealed partial class Mutation
{
    const float ReachMultiplier = 1.2f;
    readonly Dictionary<int, int> lastContact = new();
    static readonly TraceOptions ReachMask = new()
    {
        InteractsWith = Contents.Solid | Contents.Player | Contents.Window |
            Contents.PhysicsProp | Contents.WorldGeometry | Contents.StaticLevel |
            Contents.CsgoMoveable | Contents.Hitbox
    };
    bool loggedSwing;
    HookResult CheckExtendedReach(EventWeaponFire e, GameEventInfo _)
    {
        if (phase != Phase.Live || e.Userid is not { IsValid: true } source ||
            !infected.TryGetValue(source.Slot, out var mutant) || !Alive(source) ||
            !(e.Weapon.Contains("knife") || e.Weapon.Contains("bayonet")))
            return HookResult.Continue;

        var pawn = source.PlayerPawn.Value!;
        if (pawn.AbsOrigin is not {} pos) return HookResult.Continue;
        var tick = Server.TickCount;
        var slot = source.Slot;
        if (lastContact.GetValueOrDefault(slot) == tick) return HookResult.Continue;
        float normal = (source.Buttons & PlayerButtons.Attack2) != 0 ? 32f : 48f;
        float reach = normal * ReachMultiplier;
        var eye = new Vector(pos.X, pos.Y, pos.Z + pawn.ViewOffset.Z);
        float pitch = pawn.EyeAngles.X * MathF.PI / 180f;
        float yaw = pawn.EyeAngles.Y * MathF.PI / 180f;
        float horizontal = MathF.Cos(pitch) * reach;
        var end = new Vector(eye.X + horizontal * MathF.Cos(yaw),
            eye.Y + horizontal * MathF.Sin(yaw), eye.Z - reach * MathF.Sin(pitch));
        var hit = Trace.TraceEndShape(eye, end, pawn, ReachMask);
        if (!hit.DidHit())
            hit = Trace.TraceHullShape(eye, end, new Vector(-16,-16,-18),
                new Vector(16,16,18), pawn, ReachMask);
        if (!loggedSwing)
        {
            loggedSwing = true;
            Logger.LogInformation("Mutation swing: range {Normal} -> {Reach}, fraction {Fraction}", normal, reach, hit.Fraction);
        }
        if (!hit.DidHit() || hit.IsAllSolid || hit.Fraction * reach <= normal ||
            hit.HitEntity() is not { IsValid: true, DesignerName: "player" } entity ||
            entity.As<CCSPlayerPawn>().Controller.Value is not { IsValid: true } controller)
            return HookResult.Continue;
        var target = controller.As<CCSPlayerController>();
        if (target.Team != CsTeam.CounterTerrorist || !Alive(target) || infected.ContainsKey(target.Slot))
            return HookResult.Continue;
        var targetHandle = entity.EntityHandle.Raw;
        var distance = hit.Fraction * reach;
        // Let the engine finish the normal swing before resolving the extra distance.
        Server.NextFrame(() => {
            if (phase != Phase.Live || infected.GetValueOrDefault(slot) != mutant ||
                lastContact.GetValueOrDefault(slot) >= tick || !Alive(source) || !Alive(target) ||
                target.PlayerPawn.Value!.EntityHandle.Raw != targetHandle || infected.ContainsKey(target.Slot)) return;
            lastContact[slot] = tick;
            Logger.LogInformation("Extended reach infection: {Distance} in ({Normal}, {Reach}]", distance, normal, reach);
            Infect(target, source);
        });
        return HookResult.Continue;
    }
}
