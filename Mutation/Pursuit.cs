using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using P = CounterStrikeSharp.API.Core.CCSPlayerController;

public sealed partial class Mutation
{
    sealed class Pursuit(float x, float y, float z, float now)
    {
        public float X = x, Y = y, Z = z, Since = now, Retry;
        public int Attempts;
        public float FollowUntil;
        public bool Stalled(float x, float y, float z, float now)
        {
            float dx=x-X, dy=y-Y;
            if (dx*dx+dy*dy > 28*28 || Math.Abs(z-Z)>22)
            {
                X=x; Y=y; Z=z; Since=now; Attempts=0;
            }
            return now >= Retry && (now-Since >= 0.85f || now < FollowUntil);
        }
    }

    // Check the map and props without treating non-solid teammates as walls.
    static readonly TraceOptions RouteMask = new()
    {
        InteractsWith = Contents.Solid | Contents.Window | Contents.WorldGeometry |
            Contents.StaticLevel | Contents.PlayerClip | Contents.PhysicsProp | Contents.CsgoMoveable
    };
    float nextRouteLog;

    void RecoverPursuit(P bot, Mutant mutant, List<P> alive, float now)
    {
        var pawn = bot.PlayerPawn.Value!;
        if (pawn.AbsOrigin is not {} pos || (pawn.Flags & 1u) == 0) return;
        var chase = mutant.Chase ??= new Pursuit(pos.X,pos.Y,pos.Z,now);
        if (pawn.AbsVelocity.X*pawn.AbsVelocity.X + pawn.AbsVelocity.Y*pawn.AbsVelocity.Y > 140*140)
        {
            chase.Since=now;
            return;
        }
        if (!chase.Stalled(pos.X,pos.Y,pos.Z,now)) return;
        chase.Retry = now + 0.45f;
        Vector? target = null;
        float best = 850;
        var eye = new Vector(pos.X,pos.Y,pos.Z+pawn.ViewOffset.Z);
        foreach (var human in alive)
        {
            if (infected.ContainsKey(human.Slot) || human.Team != CsTeam.CounterTerrorist ||
                human.PlayerPawn.Value is not {} other || other.AbsOrigin is not {} point) continue;
            float distance = Distance(pos,(point.X,point.Y,point.Z));
            if (distance >= best) continue;
            var end = new Vector(point.X,point.Y,point.Z+other.ViewOffset.Z);
            var sight = Trace.TraceEndShape(eye,end,pawn,RouteMask);
            if (sight.IsAllSolid || (sight.DidHit() && sight.HitEntity()?.Index != other.Index))
            {
                // From inside the Dust II window the south jamb blocks the boards.
                // Accept this detour only if the outside corner can see the human.
                if (!WindowExit(pos,point) || Trace.TraceEndShape(new Vector(-1240,2680,172),end,pawn,RouteMask).DidHit())
                    continue;
            }
            target=point; best=distance;
        }
        if (target == null || best < 55) return;
        bool detour = false;
        if (WindowExit(pos,target)) { target=new Vector(-1200,2680,80); detour=true; }
        else if (OnBoards(target) && pos.X is > -1360 and < -960 && pos.Y is > 2050 and < 2600 && pos.Z < 40)
        {
            // The eastern ground falls away. Approach the low western crate first.
            if (pos.Y > 2210 || pos.X > -1120) target=new Vector(-1190,2190,4);
            else target=new Vector(-1150,2100,41);
            detour=true;
        }
        float dx=target.X-pos.X, dy=target.Y-pos.Y, dz=target.Z-pos.Z;
        float flat=MathF.Sqrt(dx*dx+dy*dy);
        if (flat < 1 || (!detour && flat < 55 && dz < 32)) return;
        float heading=MathF.Atan2(dy,dx);
        int side=(bot.Slot%2==0 ? 1 : -1);
        var lo = new Vector(-16,-16,0);
        var hi = new Vector(16,16,72);
        bool Open(Vector start, Vector end)
        {
            var hit=Trace.TraceHullShape(start,end,lo,hi,pawn,RouteMask);
            return !hit.IsAllSolid && !hit.DidHit();
        }
        // Prefer a direct approach. Alternate shoulders on repeated failures.
        foreach (float angle in new[] {0f,side*0.65f,-side*0.65f,side*1.2f,-side*1.2f})
        {
            if (angle==0 && chase.Attempts%3==2) continue;
            float ux=MathF.Cos(heading+angle), uy=MathF.Sin(heading+angle);
            Vector At(float d,float h) => new(pos.X+d*ux,pos.Y+d*uy,pos.Z+h);
            float step=Math.Min(flat,68);
            var floor=Trace.TraceEndShape(At(step,19),At(step,-76),pawn,RouteMask);
            bool walk = floor.DidHit() && !floor.IsAllSolid && floor.Normal.Z > 0.65f &&
                Open(At(0,19),At(step,19));
            bool jump = false;
            bool climb = false;
            float speed=215;
            if (!walk || (angle==0 && dz>24 && flat<155))
            {
                // At the lip the standing hull touches the next riser. Rise first
                // and let collision slide the bot forward once its feet clear it.
                if (angle == 0 && flat < 110 && dz is > 18 and <= 54 &&
                    Open(At(0,2),At(0,62)) && Open(At(0,62),At(flat,62)))
                {
                    var ledge=Trace.TraceEndShape(At(flat,62),At(flat,0),pawn,RouteMask);
                    if (ledge.DidHit() && !ledge.IsAllSolid && ledge.Normal.Z > 0.65f)
                    {
                        jump=climb=true;
                        speed=Math.Min(205,flat*2.2f);
                    }
                }
                foreach(float d in new[]{Math.Min(flat,146), Math.Min(flat,92), Math.Min(flat,48)})
                {
                    if (jump) break;
                    var ground=Trace.TraceEndShape(At(d,63),At(d,-52),pawn,RouteMask);
                    if (!ground.DidHit() || ground.IsAllSolid || ground.Normal.Z < 0.65f) continue;
                    float height=ground.EndPos.Z-pos.Z;
                    if (height>56 || (walk && height<19)) continue;
                    // Sample the flight with a standing hull. The engine resolves actual motion.
                    float flight=(310f+MathF.Sqrt(310f*310f-1600*height))/800f;
                    if (d/flight>255) continue;
                    bool clear=true;
                    var previous=At(0,3);
                    for (int i=1;i<=5;i++)
                    {
                        float t=flight*i/5;
                        var next=At(d*i/5,3+310*t-400*t*t);
                        if (!Open(previous,next)) {clear=false;break;}
                        previous=next;
                    }
                    if (!clear) continue;
                    jump=true; speed=d/flight; break;
                }
            }
            if (!walk && !jump) continue;
            chase.Attempts++;
            if (now >= chase.FollowUntil) chase.FollowUntil=now+3f;
            chase.Retry=now+(jump ? 0.8f : 0.2f);
            pawn.Teleport(null,null,new Vector(ux*speed,uy*speed,jump ? 310 : pawn.AbsVelocity.Z));
            if (climb)
            {
                int slot=bot.Slot;
                float startZ=pos.Z;
                AddTimer(0.24f, () => {
                    if (phase != Phase.Live || infected.GetValueOrDefault(slot) != mutant ||
                        mutant.Chase != chase || !Alive(bot) || bot.PlayerPawn.Value is not {} current ||
                        current.AbsOrigin is not {} here || here.Z < startZ + dz ||
                        (current.Flags & 1u) != 0) return;
                    var ahead=new Vector(here.X+ux*24,here.Y+uy*24,here.Z);
                    if (!Open(here,ahead)) return;
                    current.Teleport(null,null,new Vector(ux*speed,uy*speed,current.AbsVelocity.Z));
                }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            }
            if (now>=nextRouteLog)
            {
                nextRouteLog=now+3;
                Logger.LogInformation("Stalled BOT {Slot} at {X},{Y},{Z}, target delta {DX},{DY},{DZ}, jump {Jump}, angle {Angle}",
                    bot.Slot,(int)pos.X,(int)pos.Y,(int)pos.Z,(int)dx,(int)dy,(int)dz,jump,angle);
            }
            return;
        }
    }

    static bool OnBoards(Vector target) => Server.MapName == "de_dust2" &&
        target.X is > -1210 and < -1030 && target.Y is > 2030 and < 2160 && target.Z > 30;
    static bool WindowExit(Vector pos, Vector target) => OnBoards(target) &&
        pos.X is > -1420 and < -1260 && pos.Y is > 2645 and < 2730 && pos.Z is > 95 and < 150;
}
