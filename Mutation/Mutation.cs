using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging;
using P = CounterStrikeSharp.API.Core.CCSPlayerController;

public sealed partial class Mutation : BasePlugin
{
    public override string ModuleName => "Dust II Classic Mutation";
    public override string ModuleVersion => "0.3.25";
    const string CtModel = "agents/models/ctm_sas/ctm_sas.vmdl";
    const string TModel = "agents/models/tm_phoenix/tm_phoenix.vmdl";
    const int PrepBots = 11;
    float nextFill;
    int lastBotCount = -1;
    readonly HashSet<int> equippedBots = new();
    const float RespawnDelay = 3f;
    int conversions;
    int BonusPercent => Math.Min(conversions * 10, 100);
    static readonly (string Label, string Item)[] Primaries =
    [
        ("M4A4", "weapon_m4a1"), ("AK-47", "weapon_ak47"),
        ("M4A1-S", "weapon_m4a1_silencer"), ("P90", "weapon_p90"),
        ("M249", "weapon_m249"), ("Negev", "weapon_negev"),
        ("XM1014", "weapon_xm1014"), ("AWP", "weapon_awp")
    ];
    static readonly HashSet<string> BuyMenuPrimaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "m4a1", "m4a1_silencer", "aug", "famas", "awp", "ssg08", "scar20",
        "mp9", "mp7", "mp5sd", "ump45", "p90", "bizon", "nova", "xm1014",
        "mag7", "m249", "negev"
    };
    enum Phase { Waiting, Prep, Live, Over }
    Phase phase;
    float deadline, nextHud;
    int round;
    sealed class Mutant(bool mother)
    {
        public int Level = mother ? 1 : 0;
        public float HealAt = Server.CurrentTime + 5;
        public float RespawnAt;
        public Pursuit? Chase;
        public ThrowableImpact? Impact;
        public int Max => 1800 + Level * 1200;
    }
    readonly Dictionary<int, Mutant> infected = new();
    static List<P> Players() => Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV &&
        p.Team is CsTeam.CounterTerrorist or CsTeam.Terrorist).ToList();
    static bool Alive(P p) => p.IsValid && p.PawnIsAlive && p.PlayerPawn.Value is { IsValid: true };
    static void Chat(string s)
    {
        Server.PrintToConsole("[Mutation] " + s);
        Server.PrintToChatAll(" [经典变异] " + s);
    }
    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest => {
            manifest.AddResource(CtModel);
            manifest.AddResource(TModel);
            manifest.AddResource(PackModel);
            manifest.AddResource("sounds/ui/killcard_1.vsnd");
        });
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(BeforeDamage);
        RegisterEventHandler<EventWeaponFire>(CheckExtendedReach);
        RegisterEventHandler<EventItemPurchase>((e, _) => {
            if (e.Userid is not { IsValid: true, IsBot: false } player || !CanChoose(player))
                return HookResult.Continue;
            var item = e.Weapon.Replace("weapon_", "").Replace("item_", "").ToLowerInvariant();
            Logger.LogInformation("item_purchase: {Item}", item);
            RememberPurchase(player, item);
            if (BuyMenuPrimaries.Contains(item))
            {
                var token = round;
                Server.NextFrame(() => {
                    if (token != round || !CanChoose(player)) return;
                    player.ExecuteClientCommand("slot1");
                    player.PrintToChat($" [经典变异] 已购买 {item.ToUpperInvariant()}。");
                });
            }
            return HookResult.Continue;
        });
        AddCommandListener("buy", (player, cmd) => {
            if (player == null) return HookResult.Continue;
            if (player.IsBot) return HookResult.Handled;
            if (!CanChoose(player))
            {
                player.PrintToChat(" [经典变异] 只有人类能在母体出现前选枪。");
                return HookResult.Handled;
            }
            SetBudget(player, 16000);
            Logger.LogInformation("buy: {Arguments}", cmd.ArgString);
            // CS2 resolves "buy unused <slot>" against the client loadout. Use item_purchase for the actual item.
            return HookResult.Continue;
        });
        foreach (var command in new[] { "autobuy", "rebuy" })
            AddCommandListener(command, (p, _) =>
                p == null || (!p.IsBot && CanChoose(p)) ? HookResult.Continue : HookResult.Handled);
        AddCommand("css_cleargear", "清空下回合自动补发的道具", (player, _) => {
            if (player is not { IsValid: true, IsBot: false }) return;
            var kit = Kit(player);
            kit.Extras.Clear();
            kit.Defuser = false;
            SaveKit(kit);
            player.PrintToChat(" [经典变异] 已清空道具记忆，保留主副武器。");
        });
        AddCommand("css_guns", "准备期选择主武器", (player, _) => {
            if (player is { IsValid: true, IsBot: false }) OpenGuns(player);
        });
        RegisterListener<Listeners.OnMapStart>(map => {
            ctWins = tWins = 0;
            packs.Clear();
            ground.Clear();
            Reset();
            if (map is "de_dust2" or "zm_lab07") AddTimer(1f, () => Server.ExecuteCommand("exec mutation.cfg"));
        });
        RegisterEventHandler<EventRoundStart>((e,i) => {
            Reset();
            if (Server.MapName is "de_dust2" or "zm_lab07") PurchaseWindow(true);
            Server.NextFrame(SyncScore);
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnTick>(TrackAmmo);
        RegisterEventHandler<EventPlayerHurt>(Hurt);
        RegisterListener<Listeners.OnTick>(AnimateNumbers);
        RegisterListener<Listeners.CheckTransmit>(FilterNumbers);
        RegisterListener<Listeners.OnMapEnd>(() => numbers.Clear());
        RegisterEventHandler<EventPlayerDeath>((e, _) => {
            if (phase == Phase.Live && e.Userid is { IsValid: true } p &&
                infected.TryGetValue(p.Slot, out var mutant) && mutant.RespawnAt == 0)
            {
                mutant.RespawnAt = Server.CurrentTime + RespawnDelay;
                Logger.LogInformation("Death feed {From} -> {To}, assister {Assist}",
                    e.Attacker?.Slot, p.Slot, e.Get<int>("assister"));
                if (e.Attacker is { IsValid: true, IsBot: false } killer && killer.Team == CsTeam.CounterTerrorist)
                    AwardCard(killer, false);
                if (p.PlayerPawn.Value is { IsValid: true } dead)
                {
                    var handle = dead.EntityHandle.Raw;
                    var slot = p.Slot;
                    var deathTime = Server.CurrentTime;
                    var respawn = mutant.RespawnAt;
                    AddTimer(RespawnDelay - 0.2f, () => {
                        if (infected.GetValueOrDefault(slot) != mutant || mutant.RespawnAt != respawn ||
                            !p.IsValid || p.PawnIsAlive || p.PlayerPawn.Value is not { IsValid: true } body ||
                            body.EntityHandle.Raw != handle) return;
                        body.ClientSideRagdoll = false;
                        Utilities.SetStateChanged(body, "CBaseEntity", "m_bClientSideRagdoll");
                        body.Render = System.Drawing.Color.FromArgb(0, 255, 255, 255);
                        Utilities.SetStateChanged(body, "CBaseModelEntity", "m_clrRender");
                        Logger.LogInformation("Hidden infected body: slot {Slot} after {Age}s", slot, Server.CurrentTime - deathTime);
                    }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
                }
                if (!p.IsBot) p.PrintToCenter("感染者将在 3 秒后复活");
            }
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnClientDisconnect>(slot => {
            placed.Remove(slot);
            cards.Remove(slot);
            milestones.Remove(slot);
            ClearNumbers(slot);
            equippedBots.Remove(slot);
            infected.Remove(slot);
            loadouts.Remove(slot);
        });
        AddTimer(0.25f, Tick, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
        if (hotReload && Server.MapName == "de_dust2")
            Server.NextFrame(() => Server.ExecuteCommand("exec mutation.cfg; mp_restartgame 1"));
    }
    void Reset()
    {
        if (Server.MapName == "de_dust2") Server.ExecuteCommand($"bot_quota {PrepBots}");
        round++;
        lastContact.Clear();
        cards.Clear();
        milestones.Clear();
        ClearNumbers();
        ClearPacks();
        ammunition.Clear();
        placed.Clear();
        ground.Clear();
        conversions = 0;
        infected.Clear();
        equippedBots.Clear();
        phase = Phase.Waiting;
        deadline = Server.CurrentTime + 2;
        nextFill = deadline;
        lastBotCount = -1;
    }
    bool CanChoose(P p) => (phase == Phase.Prep ||
        (phase == Phase.Waiting && Server.MapName is ("de_dust2" or "zm_lab07"))) && Alive(p) &&
        p.Team == CsTeam.CounterTerrorist && !infected.ContainsKey(p.Slot);

    void OpenGuns(P player)
    {
        if (!CanChoose(player))
        {
            player.PrintToChat(" [经典变异] 只有存活的人类能在准备期选枪。");
            return;
        }
        var menu = new ChatMenu("选择主武器 · 按提示输入编号，例如 !1");
        var token = round;
        for (int i = 0; i < Primaries.Length; i++)
        {
            int index = i;
            menu.AddMenuOption(Primaries[index].Label, (p, _) => {
                if (round != token || !CanChoose(p)) return;
                SelectPrimary(p, Primaries[index].Item);
            });
        }
        MenuManager.OpenChatMenu(player, menu);
    }

    void SelectPrimary(P player, string item)
    {
        int token = round;
        Server.NextFrame(() => {
            if (token != round || !CanChoose(player)) return;
            var kit = Kit(player);
            var previous = kit.Primary;
            kit.Primary = item;
            if (!Equip(player))
            {
                kit.Primary = previous;
                Equip(player);
                player.PrintToChat(" [经典变异] 换枪失败，请用 !guns 重新选择。");
                return;
            }
            SaveKit(kit);
            player.PrintToChat($" [经典变异] 已装备 {item[7..].ToUpperInvariant()}，下回合自动沿用。");
        });
    }

    bool Equip(P p)
    {
        p.RemoveWeapons();
        var kit = p.IsBot ? new Loadout() : Kit(p);
        var primary = p.GiveNamedItem(kit.Primary);
        p.GiveNamedItem("weapon_knife");
        if (p.GiveNamedItem(kit.Secondary) == IntPtr.Zero && kit.Secondary != "weapon_hkp2000")
            p.GiveNamedItem("weapon_hkp2000");
        foreach (var extra in kit.Extras) p.GiveNamedItem("weapon_" + extra);
        if (kit.Defuser && p.PlayerPawn.Value?.ItemServices is {} services)
            services.As<CCSPlayer_ItemServices>().HasDefuser = true;
        GiveProtection(p.PlayerPawn.Value!);
        if (!p.IsBot) Server.NextFrame(() => {
            if (CanChoose(p)) p.ExecuteClientCommand("slot1");
            if (CanChoose(p) && p.PlayerPawn.Value?.WeaponServices is {} ws)
                Logger.LogInformation("Restored kit: {Items}", string.Join(",", ws.MyWeapons.Select(w => w.Value?.DesignerName)));
        });
        return primary != IntPtr.Zero;
    }

    static void GiveProtection(CCSPlayerPawn pawn)
    {
        pawn.ArmorValue = 100;
        if (pawn.ItemServices is {} items) items.As<CCSPlayer_ItemServices>().HasHelmet = true;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
    }

    void PurchaseWindow(bool open)
    {
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not {} rules) return;
        Logger.LogInformation("Purchase window {Open}, round age {Age}, ended {Ended}, CT blocked {Blocked}",
            open, Server.CurrentTime - rules.RoundStartTime, rules.BuyTimeEnded, rules.CTCantBuy);
        rules.CTCantBuy = !open;
        rules.BuyTimeEnded = !open;
        if (open)
        {
            var scale = CounterStrikeSharp.API.Modules.Cvars.ConVar<float>.Find("mp_flinch_punch_scale");
            if (scale != null)
            {
                scale.Value = 0f;
                Logger.LogInformation("Flinch scale {Scale}", scale.Value);
            }
        }
        if (open) rules.RoundStartTime = Server.CurrentTime;
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
    }

    static void SetBudget(P player, int amount)
    {
        if (player.IsBot || player.InGameMoneyServices is not { } money || money.Account == amount)
            return;
        money.Account = amount;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    readonly HashSet<string> loggedDamage = new();
    HookResult BeforeDamage(CCSPlayerPawn victim, CTakeDamageInfo info)
    {
        if (phase != Phase.Live || info.Damage <= 0 ||
            victim.Controller.Value is not { IsValid: true } target ||
            info.Attacker.Value is not { IsValid: true, DesignerName: "player" } entity)
            return HookResult.Continue;
        var attacker = entity.As<CCSPlayerPawn>();
        if (attacker.Controller.Value is not { IsValid: true } source) return HookResult.Continue;
        var from = source.As<P>();
        var to = target.As<P>();
        if (from.Slot == to.Slot || !Alive(to)) return HookResult.Continue;
        bool targetInfected = infected.ContainsKey(to.Slot);
        if (infected.ContainsKey(from.Slot))
        {
            lastContact[from.Slot] = Server.TickCount;
            if (targetInfected) return HookResult.Handled;
            var item = attacker.WeaponServices?.ActiveWeapon.Value?.DesignerName;
            if (Alive(from) && item != null && (item.Contains("knife") || item.Contains("bayonet")))
            {
                Infect(to, from);
                return HookResult.Handled;
            }
        }
        else if (targetInfected && from.Team == CsTeam.CounterTerrorist)
        {
            // Use the projectile or fire entity even after the thrower switches items.
            var cause = info.Inflictor.Value?.DesignerName;
            if (cause is null or "player") cause = info.Ability.Value?.DesignerName ?? "player";
            // Match this pre-hit HP sample to the same victim's player_hurt, not the
            // thrower's current weapon. A newer hit always invalidates an old sample.
            var kind = MutationDamage.Throwable(cause);
            infected[to.Slot].Impact = kind == ThrowableKind.None ? null :
                new ThrowableImpact(Server.TickCount, from.Slot, victim.Health, kind);
            float before = info.Damage;
            bool penetrated = cause == "weapon_awp" && info.NumObjectsPenetrated > 0;
            info.Damage = MutationDamage.Apply(cause, before, BonusPercent, penetrated);
            if (loggedDamage.Add(cause))
                Logger.LogInformation("Human damage {Cause}: {Before} (team +{Bonus}%, penetration={Penetrated}) -> {After}",
                    cause, before, BonusPercent, penetrated, info.Damage);
        }
        return HookResult.Continue;
    }

    static void SyncBotModel(P p, bool isInfected)
    {
        if (!p.IsBot || !Alive(p)) return;
        var pawn = p.PlayerPawn.Value!;
        var expected = isInfected ? TModel : CtModel;
        var model = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName;
        if (string.Equals(model, expected, StringComparison.OrdinalIgnoreCase)) return;
        pawn.SetModel(expected);
    }

    void Human(P p)
    {
        if (p.Team != CsTeam.CounterTerrorist) p.SwitchTeam(CsTeam.CounterTerrorist);
        if (!Alive(p)) p.Respawn();
        if (!Alive(p)) return;
        SyncBotModel(p, false);
        Equip(p);
        if (p.IsBot) equippedBots.Add(p.Slot);
        var pawn = p.PlayerPawn.Value!;
        RestoreVisibility(pawn);
        pawn.AcceptInput("SetScale", value: "1.0");
        pawn.MaxHealth = pawn.Health = 100;
        pawn.VelocityModifier = 1;
        Utilities.SetStateChanged(pawn,"CBaseEntity","m_iHealth");
    }
    readonly Dictionary<int,int> cards = new();
    void AwardCard(P player, bool infection)
    {
        if (player.IsBot) return;
        var token = round;
        var slot = player.Slot;
        int count = cards[slot] = cards.GetValueOrDefault(slot) + 1;
        player.PrintToCenter(infection ? "感染成功" : "击杀变异体");
        Server.NextFrame(() => {
            if (token != round || !player.IsValid || player.Slot != slot) return;
            var stats = player.ActionTrackingServices;
            if (stats != null && stats.NumRoundKills < count)
            {
                stats.NumRoundKills = count;
                Utilities.SetStateChanged(player, "CCSPlayerController", "m_pActionTrackingServices");
            }
            player.ExecuteClientCommand("play ui/killcard_1");
            Logger.LogInformation("Round cards slot {Slot}: {Count}", slot, count);
        });
    }
    void NotifyInfection(P source, P victim)
    {
        // Only send the HUD event. A server-side death would trigger respawn logic.
        var notice = new EventPlayerDeath(true);
        try
        {
            notice.Attacker = source;
            notice.Userid = victim;
            // Slot zero belongs to the local player. A conversion has no assister.
            notice.Set<int>("assister", ushort.MaxValue);
            notice.Set<bool>("assistedflash", false);
            notice.Weapon = "knife";
            foreach (var client in Utilities.GetPlayers().Where(p => p.IsValid && !p.IsBot && !p.IsHLTV))
                notice.FireEventToClient(client);
            Logger.LogInformation("Infection feed {From} -> {To}, assister {Assist}",
                source.Slot, victim.Slot, notice.Get<int>("assister"));
        }
        finally { notice.Free(); }
        AwardCard(source, true);
    }
    void Infect(P p,P? source)
    {
        var infection = new Mutant(source == null);
        if (!Alive(p) || !infected.TryAdd(p.Slot, infection)) return;
        ClearNumbers(p.Slot);
        milestones.Remove(p.Slot);
        if (source != null) conversions++;
        if (source != null && infected.TryGetValue(source.Slot,out var parent) && Alive(source))
        {
            parent.Level = Math.Min(2, parent.Level + 1);
            var pawn = source.PlayerPawn.Value!;
            pawn.MaxHealth = pawn.Health = parent.Max;
            Utilities.SetStateChanged(pawn,"CBaseEntity","m_iHealth");
        }
        var victim = p.PlayerPawn.Value!;
        victim.MaxHealth = victim.Health = infection.Max;
        victim.VelocityModifier = 1f;
        Utilities.SetStateChanged(victim,"CBaseEntity","m_iHealth");
        Chat(source == null ? $"母体出现！{p.PlayerName}" : $"{source.PlayerName} 感染了 {p.PlayerName}，人类伤害 +{BonusPercent}%");
        var token = round;
        Server.NextFrame(() => {
            if (token != round || !Alive(p) || infected.GetValueOrDefault(p.Slot) != infection) return;
            if (p.Team != CsTeam.Terrorist) p.SwitchTeam(CsTeam.Terrorist);
            SyncBotModel(p, true);
            p.PlayerPawn.Value!.AcceptInput("SetScale", value: "1.3");
            p.RemoveWeapons();
            p.GiveNamedItem("weapon_knife");
            GiveProtection(p.PlayerPawn.Value!);
            if (source is { IsValid: true }) NotifyInfection(source, p);
        });
    }
    HookResult Hurt(EventPlayerHurt e, GameEventInfo info)
    {
        if (phase != Phase.Live || e.Userid is not { IsValid:true } p ||
            e.Attacker is not { IsValid:true } a || a == p) return HookResult.Continue;
        if (infected.TryGetValue(p.Slot,out var z))
        {
            z.HealAt = Server.CurrentTime + 5;
            var impact = z.Impact;
            z.Impact = null;
            if (!a.IsBot && a.Team == CsTeam.CounterTerrorist && !infected.ContainsKey(a.Slot))
            {
                if (e.DmgHealth > 0) CountDamage(a, e.DmgHealth);
                ShowHit(a, p, e, impact);
            }
            if (!infected.ContainsKey(a.Slot) && Alive(p))
            {
                p.PlayerPawn.Value!.VelocityModifier = 1f;
                Server.NextFrame(() => {
                    if (Alive(p) && infected.GetValueOrDefault(p.Slot) == z)
                        p.PlayerPawn.Value!.VelocityModifier = 1f;
                });
            }
        }
        return HookResult.Continue;
    }
    static void RestoreVisibility(CCSPlayerPawn pawn)
    {
        pawn.Render = System.Drawing.Color.White;
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
    }

    void ReviveMutant(P player, Mutant mutant, float now)
    {
        if (now < mutant.RespawnAt) return;
        if (!Alive(player))
        {
            if (mutant.RespawnAt == 0) mutant.RespawnAt = now + RespawnDelay;
            if (now < mutant.RespawnAt) return;
            player.Respawn();
            if (!Alive(player))
            {
                mutant.RespawnAt = now + 0.5f;
                return;
            }
        }
        if (mutant.RespawnAt == 0) return;
        mutant.RespawnAt = 0;
        mutant.Chase = null;
        mutant.HealAt = now + 5;
        var pawn = player.PlayerPawn.Value!;
        RestoreVisibility(pawn);
        pawn.MaxHealth = pawn.Health = mutant.Max;
        pawn.VelocityModifier = 1f;
        pawn.GunGameImmunity = false;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        SyncBotModel(player, true);
        pawn.AcceptInput("SetScale", value: "1.3");
        player.RemoveWeapons();
        player.GiveNamedItem("weapon_knife");
        GiveProtection(pawn);
        Logger.LogInformation("Revived infected slot {Slot}, HP {Health}", player.Slot, pawn.Health);
    }

    void Finish(bool human)
    {
        if (phase != Phase.Live) return;
        phase = Phase.Over;
        if (human) ctWins++; else tWins++;
        Server.ExecuteCommand($"bot_quota {PrepBots}");
        deadline=Server.CurrentTime+8;
        Chat((human ? "人类胜利！" : "感染者胜利！") + $"  人类 {ctWins} : {tWins} 感染者");
        Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()
            ?.GameRules?.TerminateRound(4f,human ? RoundEndReason.CTsWin : RoundEndReason.TerroristsWin);
        Server.NextFrame(SyncScore);
    }
    void MaintainRoster(List<P> players, float now)
    {
        int bots = players.Count(p => p.IsBot);
        if (bots != lastBotCount)
        {
            Server.PrintToConsole($"[Mutation] Round {round}: {bots} bots in {phase}");
            lastBotCount = bots;
            nextFill = now + 2;
        }
        if (bots >= PrepBots || now < nextFill) return;
        nextFill = now + 1;
        // Allow pending team assignments to settle before adding a replacement.
        int connected = Utilities.GetPlayers().Count(p => p.IsValid && p.IsBot && !p.IsHLTV);
        if (connected >= PrepBots) return;
        Server.ExecuteCommand("bot_add_ct");
        // bot_add_ct can itself raise the quota.
        Server.ExecuteCommand($"bot_quota {PrepBots}");
    }
    int clearedTargets;
    float nextGuardLog;
    void ClearFriendlyTarget(P player)
    {
        if (!player.IsBot || !Alive(player) || player.PlayerPawn.Value?.Bot is not { } bot ||
            bot.Handle == IntPtr.Zero) return;
        if (bot.Attacker.Value is { IsValid: true } attacker && attacker.TeamNum == player.TeamNum)
            bot.Attacker.Raw = uint.MaxValue;
        if (bot.Enemy.Value is not { IsValid: true } enemy || enemy.TeamNum != player.TeamNum) return;
        clearedTargets++;
        bot.IsAttacking = false;
        bot.IsAimingAtEnemy = false;
        bot.IsEnemyVisible = false;
        bot.LookAtSpotAttack = false;
        bot.IsLastEnemyDead = true;
        bot.EnemyQueueCount = 0;
        bot.EnemyQueueIndex = 0;
        bot.EnemyQueueAttendIndex = 0;
        bot.Enemy.Raw = uint.MaxValue;
    }

    void Scatter(List<P> players)
    {
        if (ground.Count == 0)
        {
            foreach (var spawn in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("info_deathmatch_spawn"))
                if (spawn.AbsOrigin is {} spot) ground.Add((spot.X,spot.Y,spot.Z));
            var areas = CCSNavArea.GetAllNavAreas();
            Logger.LogInformation("Dust2 spawn points: {Count}, nav areas: {Areas}", ground.Count, areas.Count);
            foreach (var area in areas)
            {
                if (area.Width < 72 || area.Height < 72 || area.Max.Z-area.Min.Z > 16) continue;
                var center = area.Center;
                ground.Add((center.X, center.Y, center.Z));
            }
            if (ground.Count == 0)
            {
                foreach (var player in players)
                    if (player.PlayerPawn.Value?.AbsOrigin is {} pos) ground.Add((pos.X,pos.Y,pos.Z));
                Logger.LogInformation("Native random spawn: {Count} locations, span {X} by {Y}",
                    ground.Count, ground.Max(p=>p.X)-ground.Min(p=>p.X), ground.Max(p=>p.Y)-ground.Min(p=>p.Y));
                foreach (var p in players) placed[p.Slot] = p.PlayerPawn.Value!.EntityHandle.Raw;
                return;
            }
        }
        var candidates = ground.OrderBy(_ => Random.Shared.Next()).ToList();
        var used = new List<(float X, float Y, float Z)>();
        foreach (var p in players.Where(Alive))
        {
            var pawn = p.PlayerPawn.Value!;
            if (placed.GetValueOrDefault(p.Slot) == pawn.EntityHandle.Raw && pawn.AbsOrigin is {} pos)
                used.Add((pos.X,pos.Y,pos.Z));
        }
        foreach (var player in players.Where(Alive).OrderBy(_ => Random.Shared.Next()))
        {
            var handle = player.PlayerPawn.Value!.EntityHandle.Raw;
            if (placed.GetValueOrDefault(player.Slot) == handle) continue;
            foreach (float spacing in new[] { 780f, 480f, 240f, 100f })
            {
                var index = candidates.FindIndex(point => used.All(other =>
                    MathF.Pow(point.X-other.X, 2) + MathF.Pow(point.Y-other.Y, 2) >= spacing*spacing));
                if (index < 0) continue;
                var position = candidates[index];
                candidates.RemoveAt(index);
                used.Add(position);
                placed[player.Slot] = handle;
                player.PlayerPawn.Value!.Teleport(new Vector(position.X, position.Y, position.Z + 5),
                    new QAngle(0, Random.Shared.Next(360), 0), new Vector(0,0,0));
                break;
            }
        }
        Logger.LogInformation("Scatter: {Placed}/{Total} players", used.Count, players.Count);
    }

    void Tick()
    {
        if (Server.MapName is not ("de_dust2" or "zm_lab07")) return;
        float now=Server.CurrentTime;
        var players=Players();
        if (!players.Any(p=>!p.IsBot)) { if (phase != Phase.Waiting) Reset(); return; }
        if (phase == Phase.Over)
        {
            if (now >= deadline) {deadline=now+8; Server.ExecuteCommand("mp_restartgame 1");}
            return;
        }
        if (phase is Phase.Waiting or Phase.Prep) MaintainRoster(players, now);
        // Keep late arrivals and players carried over from the last round on their role's team.
        foreach (var player in players)
        {
            var team = infected.ContainsKey(player.Slot) ? CsTeam.Terrorist : CsTeam.CounterTerrorist;
            if (player.Team != team)
            {
                player.SwitchTeam(team);
            }
            SyncBotModel(player, team == CsTeam.Terrorist);
            ClearFriendlyTarget(player);
            if ((phase == Phase.Prep || phase == Phase.Live) && player.IsBot &&
                team == CsTeam.CounterTerrorist && !equippedBots.Contains(player.Slot))
                Human(player);
        }
        if (phase == Phase.Waiting)
        {
            if (now<deadline) return;
            if (players.Count(p => p.IsBot) < PrepBots && now < deadline + 18) return;
            if (players.Count < 2) return;
            foreach (var p in players) Human(p);
            phase=Phase.Prep;
            PurchaseWindow(true);
            deadline=now+20;
            Chat("20 秒后随机产生母体！");
            Chat("准备期按购买键 B 随处选枪，或输入 !guns 选择额外主武器。");
        }
        var alive=players.Where(Alive).ToList();
        foreach (var player in alive)
            if (!infected.ContainsKey(player.Slot)) Inventory(player, false);
        if (phase == Phase.Prep && alive.Any(p =>
            placed.GetValueOrDefault(p.Slot) != p.PlayerPawn.Value!.EntityHandle.Raw))
            Scatter(alive);
        if (phase == Phase.Prep && alive.Count < 2)
        {
            deadline = now + 20;
            return;
        }
        if (phase==Phase.Prep && now>=deadline)
        {
            if (alive.Count<2) {Reset();return;}
            phase=Phase.Live;
            PurchaseWindow(false);
            nextPack = now + 30;
            foreach (var p in players.Where(p => !p.IsBot))
            {
                MenuManager.CloseActiveMenu(p);
                SetBudget(p, 0);
            }
            deadline=now+180;
            foreach (var p in alive.OrderBy(_=>Random.Shared.Next()).Take(Math.Min(2,alive.Count-1))) Infect(p,null);
        }
        int humans=alive.Count(p=>!infected.ContainsKey(p.Slot));
        if (phase == Phase.Prep)
            foreach (var p in alive.Where(CanChoose)) SetBudget(p, 16000);
        if (phase==Phase.Live)
        {
            if (humans==0 || now>=deadline) {Finish(humans>0);return;}
            if (clearedTargets > 0 && now >= nextGuardLog)
            {
                Logger.LogInformation("BOT guard: cleared {Count} friendly targets", clearedTargets);
                nextGuardLog = now + 10;
                clearedTargets = 0;
            }
            UpdatePacks(alive, now);
            foreach (var p in players)
                if (infected.TryGetValue(p.Slot, out var mutant) && (!Alive(p) || mutant.RespawnAt > 0))
                    ReviveMutant(p, mutant, now);
            foreach (var p in alive)
            {
                if (!infected.TryGetValue(p.Slot,out var z)) continue;
                var pawn=p.PlayerPawn.Value!;
                if (pawn.VelocityModifier < 1f) pawn.VelocityModifier = 1f;
                if (p.IsBot && z.RespawnAt == 0) RecoverPursuit(p, z, alive, now);
                if (pawn.WeaponServices?.ActiveWeapon.Value is {} item &&
                    !item.DesignerName.Contains("knife") && !item.DesignerName.Contains("bayonet"))
                {
                    p.RemoveWeapons();
                    p.GiveNamedItem("weapon_knife");
                }
                if (now>=z.HealAt && pawn.Health<z.Max)
                {
                    pawn.Health=Math.Min(z.Max,pawn.Health+100);
                    Utilities.SetStateChanged(pawn,"CBaseEntity","m_iHealth");
                    z.HealAt=now+1;
                }
            }
        }
        if (now < nextHud) return;
        nextHud=now+1;
        int left=(int)Math.Ceiling(deadline-now);
        foreach (var p in players.Where(p=>!p.IsBot))
        {
            if (!Alive(p) && infected.TryGetValue(p.Slot, out var waiting) && waiting.RespawnAt > now)
            {
                p.PrintToCenter($"感染者复活倒计时 {Math.Ceiling(waiting.RespawnAt-now)} 秒");
                continue;
            }
            string role=!Alive(p) ? "观战" : infected.TryGetValue(p.Slot,out var z) ?
                new[]{"普通感染者","精英感染者","变异领主"}[z.Level] : "人类";
            p.PrintToCenter(phase==Phase.Prep ? $"人类　B 选枪　母体出现 {left} 秒" :
                $"{role}　人类伤害 +{BonusPercent}%");
        }
    }
}
