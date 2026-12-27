using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using System.Drawing;
using P = CounterStrikeSharp.API.Core.CCSPlayerController;

public sealed partial class Mutation
{
    sealed record NumberFx(CPointWorldText Text, int Owner, float Start, float X, float Y,
        float Z, float DriftX, float DriftY, Color Tint, float Duration, uint? BurnTarget)
    {
        public int Amount;
    }
    readonly List<NumberFx> numbers = new();
    int numberSerial;
    bool firstFade;

    sealed class DamageMilestones
    {
        public int Remainder;
        public int Pending;
        public bool Busy;
        public void Add(int damage)
        {
            int total = Remainder + damage;
            Pending += total / 1000;
            Remainder = total % 1000;
        }
    }
    readonly Dictionary<int, DamageMilestones> milestones = new();

    void CountDamage(P player, int damage)
    {
        int slot = player.Slot;
        if (!milestones.TryGetValue(slot, out var state))
            milestones[slot] = state = new DamageMilestones();
        state.Add(damage);
        if (state.Pending == 0 || state.Busy) return;

        void ShowNext()
        {
            if (phase != Phase.Live || milestones.GetValueOrDefault(slot) != state ||
                !player.IsValid || player.Slot != slot) return;
            if (state.Pending == 0) { state.Busy = false; return; }
            state.Busy = true;
            state.Pending--;
            // Use CS2's temporary alert channel, separate from the persistent role HUD.
            player.PrintToCenterAlert("重创变异体");
            Logger.LogInformation("Damage alert slot {Slot}, carry {Carry}, queued {Pending}",
                slot, state.Remainder, state.Pending);
            AddTimer(1.5f, ShowNext, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
        }
        ShowNext();
    }

    void FilterNumbers(CCheckTransmitInfoList clients)
    {
        if (numbers.Count == 0) return;
        foreach (var (info, client) in clients)
        {
            if (client is not { IsValid: true }) continue;
            foreach (var fx in numbers)
                if (client.Slot != fx.Owner && fx.Text.IsValid)
                    info.TransmitEntities.Remove(fx.Text);
        }
    }

    void RemoveNumber(int index)
    {
        var text = numbers[index].Text;
        numbers.RemoveAt(index);
        if (text.IsValid) text.Remove();
    }

    void ClearNumbers(int owner = -1)
    {
        for (int i = numbers.Count - 1; i >= 0; i--)
            if (owner == -1 || numbers[i].Owner == owner) RemoveNumber(i);
    }

    // player_hurt is the only emitter, including for HE, bottle impact and burn ticks.
    void ShowHit(P viewer, P victim, EventPlayerHurt e, ThrowableImpact? impact)
    {
        var kind = MutationDamage.Throwable(e.Weapon);
        int damage = impact?.HealthLoss(Server.TickCount, viewer.Slot, e.Health, kind, e.DmgHealth)
            ?? e.DmgHealth;
        if (damage <= 0) return;
        FloatDamage(viewer, victim, damage, e.Hitgroup == 1, e.Health <= 0, kind);
    }

    // Merge ~0.2 s fire ticks into short sums. Don't extend the window on updates:
    // sustained fires still produce distinct, rising numbers. Never mix viewers or pawns.
    bool MergeBurn(int owner, uint target, int damage, float now)
    {
        for (int i = numbers.Count - 1; i >= 0; i--)
        {
            var fx = numbers[i];
            if (now - fx.Start > 0.45f) break;
            if (fx.Owner != owner || fx.BurnTarget != target || !fx.Text.IsValid) continue;
            fx.Amount += damage;
            fx.Text.MessageText = fx.Amount.ToString();
            Utilities.SetStateChanged(fx.Text, "CPointWorldText", "m_messageText");
            return true;
        }
        return false;
    }

    void FloatDamage(P viewer, P victim, int damage, bool head, bool lethal, ThrowableKind kind)
    {
        if (viewer.PlayerPawn.Value?.AbsOrigin is not {} eye ||
            victim.PlayerPawn.Value is not { IsValid: true } pawn || pawn.AbsOrigin is not {} pos) return;
        float now = Server.CurrentTime;
        bool grenade = kind != ThrowableKind.None;
        uint? burnTarget = kind == ThrowableKind.Fire ? pawn.EntityHandle.Raw : null;
        if (burnTarget is uint target && MergeBurn(viewer.Slot, target, damage, now)) return;
        float dx = pos.X-eye.X, dy = pos.Y-eye.Y;
        float distance = MathF.Max(1, MathF.Sqrt(dx*dx + dy*dy));
        float yaw = MathF.Atan2(dy, dx);
        float size = Math.Clamp(distance * 0.019f, 6f, 30f);
        float lane = (numberSerial % 4) switch { 0 => 1f, 1 => -1f, 2 => 1.65f, _ => -1.65f };
        float sideX = -dy / distance * lane * size, sideY = dx / distance * lane * size;
        float forward = Math.Min(20f, distance * 0.25f) / distance;
        float x = pos.X - dx * forward + sideX;
        float y = pos.Y - dy * forward + sideY;
        // Lift area-hit labels above the 1.3x mutant model and the fire effects.
        float z = pos.Z + Math.Clamp(pawn.ViewOffset.Z, 44f, 85f) + (grenade ? 34 : head ? 15 : 3);
        var tint = head ? Color.FromArgb(255, 93, 52) : Color.FromArgb(255, 233, 139);
        if (numbers.Count >= 36) RemoveNumber(0);
        var text = Utilities.CreateEntityByName<CPointWorldText>("point_worldtext");
        if (text is not { IsValid: true }) return;
        text.MessageText = damage.ToString();
        text.FontName = "Arial Black";
        text.FontSize = 64;
        text.WorldUnitsPerPx = 1.4f * size * (grenade || head || lethal ? 1.35f : 1f) / 64f;
        text.Fullbright = true;
        text.Enabled = true;
        text.DrawBackground = false;
        text.Color = tint;
        text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
        text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
        text.ReorientMode = PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_AROUND_UP;
        text.Teleport(new Vector(x, y, z), new QAngle(0, yaw * 180f / MathF.PI + 90f, 90f), null);
        text.DispatchSpawn();
        numbers.Add(new(text, viewer.Slot, now, x, y, z, sideX, sideY, tint,
            grenade ? 1.1f : 0.85f, burnTarget) { Amount = damage });
        if (numberSerial++ == 0)
            Logger.LogInformation("World damage: {Damage} on slot {Target}, label {Label}", damage, victim.Slot, text.MessageText);
    }

    void AnimateNumbers()
    {
        if (numbers.Count == 0 || Server.TickCount % 2 != 0) return;
        float now = Server.CurrentTime;
        for (int i = numbers.Count - 1; i >= 0; i--)
        {
            var fx = numbers[i];
            float t = (now - fx.Start) / fx.Duration;
            if (t >= 1 || !fx.Text.IsValid) { RemoveNumber(i); continue; }
            float rise = t * (2 - t);
            fx.Text.Teleport(new Vector(fx.X + fx.DriftX * t, fx.Y + fx.DriftY * t,
                fx.Z + rise * 30f), null, null);
            if (t < 0.55f) continue;
            fx.Text.Color = Color.FromArgb(Math.Clamp((int)(255 * (1 - t) / 0.45f),0,255), fx.Tint);
            Utilities.SetStateChanged(fx.Text, "CPointWorldText", "m_Color");
            if (!firstFade)
            {
                Logger.LogInformation("World damage fade: vertical offset {Rise}, alpha {Alpha}", fx.Text.AbsOrigin?.Z - fx.Z, fx.Text.Color.A);
                firstFade = true;
            }
        }
    }
}
