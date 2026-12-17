using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: zone patrols get tired (control room only; top-down scenes are unchanged).
    /// <list type="bullet">
    /// <item><see cref="Unit.stamina"/> (100 %) drops during the show: 2 %/s while walking, escorting or clearing an
    /// exit, 0.5 %/s while someone in their ring is listening to them, and 0.1 %/s all the time.</item>
    /// <item>Below 30 %: 25 % slower and the calming ring shrinks to 4 m. At 0 % (exhausted): they stop where they are
    /// and take no orders except "TAKE A BREAK".</item>
    /// <item>"TAKE A BREAK": the patrol walks to the nearest closed gate or quiet zone (fewer than 30 people), rests
    /// 20 s (no ring: their zone is uncovered meanwhile) and is back to 100 %.</item>
    /// </list>
    /// </summary>
    public partial class CrushHourGame
    {
        const float TiredBelow = 30f, TiredRing = 4f, RestTime = 20f, QuietZone = 30f;
        const float DrainMoving = 2f, DrainCalming = 0.5f, DrainIdle = 0.1f;

        readonly List<Vector2> tiredPatrolPositions = new();
        float listenScanTimer;

        bool StaminaOn => InControlRoom && !TutorialActive;
        bool Tired(Unit u) => StaminaOn && u.role == Role.Patrolman && u.stamina < TiredBelow;
        bool Exhausted(Unit u) => StaminaOn && u.role == Role.Patrolman && u.stamina <= 0f && !u.onBreak;

        /// <summary>The patrol's calming ring right now (4 m when tired, none on a break).</summary>
        float PatrolRing(Unit u) => u.onBreak && u.restTimer > 0f ? 0f : Tired(u) ? TiredRing : crowd.patrolRadius;

        /// <summary>Every simulation step while Live (before MoveUnits uses the speed).</summary>
        void UpdateStamina(float dt)
        {
            if (!StaminaOn) return;
            listenScanTimer -= dt;
            bool scan = listenScanTimer <= 0f;
            if (scan) listenScanTimer = 0.5f;
            foreach (var u in units)
            {
                if (u.role != Role.Patrolman) continue;
                if (u.onBreak)
                {
                    UpdateBreak(u, dt);
                    continue;
                }
                bool working = u.path.Count > 0 || u.escortPhase != EscortPhase.None || u.clearingDoor >= 0;
                if (scan) u.calming = !working && AnyoneListening(u.position, PatrolRing(u));
                float drain = DrainIdle + (working ? DrainMoving : 0f) + (u.calming ? DrainCalming : 0f);
                bool wasTired = u.stamina < TiredBelow;
                u.stamina = Mathf.Max(0f, u.stamina - drain * dt);
                if (!wasTired && u.stamina < TiredBelow)
                    Log($"{RadioName(u)}: I'm getting tired out here ({Mathf.RoundToInt(u.stamina)}%).", Severity.Warning);
                if (u.stamina <= 0f && !u.exhausted)
                {
                    // Spent: stops where they are.
                    u.exhausted = true;
                    u.path.Clear();
                    if (u.escortPhase != EscortPhase.None) { CancelEscort(u); u.escortPhase = EscortPhase.None; }
                    u.treating = -1;
                    Log($"{RadioName(u)}: I'm done in, I need a break.", Severity.Danger);
                    ShowBanner("PATROL EXHAUSTED", $"{u.Name} has stopped. Radio TAKE A BREAK.", Severity.Warning);
                }
            }
        }

        bool AnyoneListening(Vector2 at, float radius)
        {
            if (radius <= 0f) return false;
            float sq = radius * radius;
            for (int i = 0; i < sim.count; i++)
                if (sim.listeningTime[i] > 0f && sim.state[i] == AgentState.Active && (sim.position[i] - at).sqrMagnitude <= sq) return true;
            return false;
        }

        /// <summary>Radio: walk to the nearest closed gate or quiet zone and rest there.</summary>
        void TakeBreak(int unitIndex)
        {
            var u = units[unitIndex];
            if (u.escortPhase != EscortPhase.None) { CancelEscort(u); u.escortPhase = EscortPhase.None; }
            u.treating = -1;
            u.clearingDoor = -1;
            var spot = BreakSpot(u.position);
            var path = venue.FindPath(u.position, spot);
            u.path.Clear();
            if (path != null) u.path.AddRange(path);
            u.onBreak = true;
            u.restTimer = -1f;   // walking there; the 20 s start on arrival
            RadioReply(u, $"taking a breather {venue.DescribeLocation(FestivalVenue.CellAt(spot))}.");
        }

        /// <summary>Closed gates (just inside) and the posts of zones with fewer than 30 people: the nearest one.</summary>
        Vector2 BreakSpot(Vector2 from)
        {
            Vector2 best = from;
            float bestSq = float.PositiveInfinity;
            void Consider(Vector2 p)
            {
                float sq = (p - from).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = p; }
            }
            foreach (var door in venue.doors)
            {
                if (door.gate == null || door.IsOpen || door.blocked) continue;
                foreach (int a in door.approach)
                    if (venue.IsWalkable(a)) { Consider(FestivalVenue.CellCenter(a)); break; }
            }
            for (int r = 0; r < venue.regions.Count; r++)
                if (sim.CountInRegion(r, venue) < QuietZone)
                    Consider(FestivalVenue.CellCenter(FestivalVenue.Index(venue.regions[r].post.x, venue.regions[r].post.y)));
            return best;
        }

        void UpdateBreak(Unit u, float dt)
        {
            if (u.restTimer > 0f && u.path.Count > 0)
            {
                // Sent somewhere mid-break: the break is over, without the rest.
                u.onBreak = false;
                u.restTimer = 0f;
                return;
            }
            if (u.restTimer < 0f)
            {
                if (u.path.Count > 0) return;
                u.restTimer = RestTime;
                Log($"{RadioName(u)}: on a break, back in {RestTime:0} s.", Severity.Info);
                return;
            }
            u.restTimer -= dt;
            if (u.restTimer > 0f) return;
            u.onBreak = false;
            u.exhausted = false;
            u.restTimer = 0f;
            u.stamina = 100f;
            Log($"{RadioName(u)}: rested, back to work (100%).", Severity.Good);
        }

        /// <summary>Radio command wheel (patrols): TAKE A BREAK, always on the wheel; the only order an exhausted patrol takes.</summary>
        void AddStaminaCommands(int unitIndex)
        {
            var u = units[unitIndex];
            if (!StaminaOn || u.role != Role.Patrolman) return;
            if (Exhausted(u))
            {
                // Spent: every other order is greyed out.
                foreach (var item in radioItems)
                {
                    item.enabled = false;
                    item.reason = "exhausted";
                }
            }
            radioItems.Add(new RadioItem
            {
                label = "TAKE A BREAK",
                sub = $"stamina {Mathf.RoundToInt(u.stamina)}%",
                color = new Color(0.75f, 0.7f, 1f),
                enabled = !u.onBreak && phase == Phase.Live,
                reason = u.onBreak ? "already resting" : "show not started",
                action = () =>
                {
                    TakeBreak(unitIndex);
                    CloseRadio();
                },
            });
        }

        /// <summary>A spent patrol takes no orders (map clicks, escorts, clearing) until it has had a break.</summary>
        bool RefuseExhausted(Unit u)
        {
            if (!Exhausted(u)) return false;
            Log($"{RadioName(u)}: I can't, I'm done in. Give me a break first (TAKE A BREAK).", Severity.Warning);
            return true;
        }

        /// <summary>Speed factor for MoveUnits: 75 % when tired, 50 % when spent and walking to the break.</summary>
        float StaminaSpeed(Unit u) => !StaminaOn || u.role != Role.Patrolman ? 1f : u.stamina <= 0f ? 0.5f : u.stamina < TiredBelow ? 0.75f : 1f;

        /// <summary>Keeps the drawn ring in step with the calming ring (6 m, 4 m tired, hidden on a break).</summary>
        void UpdateRingSize(Unit u)
        {
            if (u.role != Role.Patrolman || u.ring == null) return;
            float radius = PatrolRing(u);
            if (Mathf.Approximately(radius, u.ringShown)) return;
            u.ringShown = radius;
            if (radius <= 0f) return;   // hidden via enabled in UpdateViews
            for (int k = 0; k < u.ring.positionCount; k++)
            {
                var p = u.ring.GetPosition(k);
                var flat = new Vector2(p.x, p.z);
                if (flat.sqrMagnitude < 1e-6f) continue;
                flat = flat.normalized * radius;
                u.ring.SetPosition(k, new Vector3(flat.x, p.y, flat.y));
            }
        }

        /// <summary>TEAM screen: "[|||||-----] 54%" after a patrol's line.</summary>
        string StaminaBar(Unit u)
        {
            if (!StaminaOn || u.role != Role.Patrolman) return "";
            int cells = Mathf.Clamp(Mathf.RoundToInt(u.stamina / 20f), 0, 5);
            string color = u.stamina <= 0f ? "ff4a3a" : u.stamina < TiredBelow ? "ffcc40" : "7fe08a";
            string state = u.onBreak ? (u.restTimer > 0f ? $" rest {Mathf.CeilToInt(u.restTimer)}s" : " to break") : u.stamina <= 0f ? " SPENT" : "";
            return $" <color=#{color}>{new string('|', cells)}{new string('.', 5 - cells)} {Mathf.RoundToInt(u.stamina)}%{state}</color>";
        }
    }
}
