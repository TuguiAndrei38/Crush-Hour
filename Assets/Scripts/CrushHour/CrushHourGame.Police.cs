using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: the police as a limited resource (control room only; top-down scenes keep both officers on
    /// the field from the start).
    /// <list type="bullet">
    /// <item>The two megaphone officers wait off-site (hidden, <see cref="PoliceDuty.Standby"/>) and only come when called:
    /// radio → "CALL POLICE" → a zone. <see cref="DifficultySettings.policeCalls"/> calls per round (4 / 3 / 2).</item>
    /// <item>A call sends a free officer: they arrive in 15–25 s (time off-site, then a real walk in from the main
    /// entrance), stay <see cref="PoliceOnScene"/> s in the zone making announcements (and take the usual orders:
    /// escort, clear an exit, go to zone), then walk back to the entrance and leave.</item>
    /// <item>With no calls left, "REQUEST BACKUP" still works: −300 points × the difficulty multiplier, arrives in 45 s.</item>
    /// <item>A call is "wasted" if the officer arrives in a zone with fewer than 20 people and no incident within 20 m.</item>
    /// </list>
    /// </summary>
    public partial class CrushHourGame
    {
        public enum PoliceDuty { OnField, Standby, EnRoute, Walking, OnScene, Leaving }

        const float PoliceOnScene = 60f, BackupArrival = 45f, WastedRadius = 20f;
        const int WastedCrowd = 20, BackupPoints = 300;
        /// <summary>Where an off-duty officer "is": far outside the map, so no distance check ever finds them.</summary>
        static readonly Vector2 OffSite = new(-1000f, -1000f);

        int policeCallsLeft, policeCallsUsed, policeBackups, policeWasted, policePenalty, policeCallsBought;
        int PoliceCallsTotal => difficultySettings.policeCalls + policeCallsBought;

        bool PoliceLimited => InControlRoom;

        /// <summary>Can be seen, ordered and counted (everyone in top-down scenes; called officers in the control room).</summary>
        bool OnDuty(Unit u) => u.duty is PoliceDuty.OnField or PoliceDuty.Walking or PoliceDuty.OnScene or PoliceDuty.Leaving;

        /// <summary>NewGame, after the units exist: in the control room the police start off-site.</summary>
        void SetupPolice()
        {
            policeCallsUsed = policeBackups = policeWasted = policePenalty = policeCallsBought = 0;
            policeCallsLeft = difficultySettings.policeCalls;
            foreach (var u in units)
            {
                if (u.role != Role.Megaphone) continue;
                if (!PoliceLimited) { u.duty = PoliceDuty.OnField; continue; }
                SendOffSite(u);
            }
        }

        void SendOffSite(Unit u)
        {
            u.duty = PoliceDuty.Standby;
            u.dutyRegion = -1;
            u.dutyTimer = 0f;
            u.path.Clear();
            u.position = OffSite;
            u.home = PoliceEntry();
            if (u.root != null) u.root.gameObject.SetActive(false);
            int index = units.IndexOf(u);
            if (selectedUnit == index) selectedUnit = -1;
        }

        /// <summary>Just inside the main entrance (the first entrance with "Main" in its name, else any entrance).</summary>
        Vector2 PoliceEntry()
        {
            Door entrance = null;
            foreach (var door in venue.doors)
            {
                if (door.gate != null) continue;
                if (entrance == null || door.name.Contains("Main")) entrance = door;
                if (door.name.Contains("Main")) break;
            }
            if (entrance == null) return venue.regions.Count > 0 ? venue.regions[0].Center : new Vector2(W * 0.5f, H * 0.5f);
            foreach (int a in entrance.approach)
                if (venue.IsWalkable(a)) return FestivalVenue.CellCenter(a);
            return entrance.Center;
        }

        Unit FreeOfficer()
        {
            foreach (var u in units)
                if (u.role == Role.Megaphone && u.duty == PoliceDuty.Standby) return u;
            return null;
        }

        /// <summary>Radio: send a free officer to <paramref name="region"/> (a normal call, or backup beyond the limit).</summary>
        void CallPolice(int region, bool backup)
        {
            var u = FreeOfficer();
            if (u == null || region < 0 || region >= venue.regions.Count) return;
            var post = FestivalVenue.CellCenter(FestivalVenue.Index(venue.regions[region].post.x, venue.regions[region].post.y));
            var entry = PoliceEntry();
            var path = venue.FindPath(entry, post);
            float walk = 0f;
            if (path != null)
            {
                var from = entry;
                foreach (var step in path) { walk += Vector2.Distance(from, step); from = step; }
            }
            walk /= Mathf.Max(0.5f, policeSpeed);
            float arrive = backup ? BackupArrival : 15f + (float)rng.NextDouble() * 10f;
            if (backup)
            {
                // Paid from the event budget (week 9); outside the control room (no budget) it costs points as before.
                if (BudgetOn)
                {
                    if (!Spend(BackupPrice, "police backup")) return;
                    Log($"Control: backup requested for {venue.regions[region].Label} ({BackupPrice} €).", Severity.Warning);
                }
                else
                {
                    int cost = Mathf.RoundToInt(BackupPoints * difficultySettings.scoreMultiplier);
                    policePenalty += cost;
                    Log($"Control: backup requested for {venue.regions[region].Label} (-{cost} points).", Severity.Warning);
                }
                policeBackups++;
            }
            else
            {
                policeCallsLeft--;
                policeCallsUsed++;
            }
            u.duty = PoliceDuty.EnRoute;
            u.dutyRegion = region;
            u.dutyTimer = Mathf.Max(0f, arrive - walk);   // off-site part of the trip
            u.dutyEta = arrive;
            Log($"{Callsign(u)}: Copy, on our way to {venue.regions[region].Label}, about {Mathf.RoundToInt(arrive)} s.", Severity.Info);
        }

        /// <summary>Every simulation step while Live: the officers' trips and their time on scene.</summary>
        void UpdatePolice(float dt)
        {
            if (!PoliceLimited) return;
            foreach (var u in units)
            {
                if (u.role != Role.Megaphone) continue;
                if (u.duty != PoliceDuty.Standby) u.dutyEta = Mathf.Max(0f, u.dutyEta - dt);
                switch (u.duty)
                {
                    case PoliceDuty.EnRoute:
                        u.dutyTimer -= dt;
                        if (u.dutyTimer > 0f) break;
                        // Through the main entrance, then a real walk to the zone's post.
                        var region = venue.regions[u.dutyRegion];
                        var post = FestivalVenue.CellCenter(FestivalVenue.Index(region.post.x, region.post.y));
                        u.position = PoliceEntry();
                        u.home = post;
                        u.path.Clear();
                        var path = venue.FindPath(u.position, post);
                        if (path != null) u.path.AddRange(path);
                        if (u.root != null)
                        {
                            u.root.position = new Vector3(u.position.x, 0f, u.position.y);
                            u.root.gameObject.SetActive(true);
                        }
                        u.duty = PoliceDuty.Walking;
                        u.announceTimer = 0f;
                        PlaySfx("Sfx/police_siren", 0.3f, 0f);
                        Log($"{Callsign(u)} is in through the main entrance, heading for {region.Code}.", Severity.Info);
                        break;
                    case PoliceDuty.Walking:
                        // Arrived (or the player sent them somewhere else and they got there): the clock starts.
                        if (u.path.Count > 0 || u.escortPhase != EscortPhase.None) break;
                        u.duty = PoliceDuty.OnScene;
                        u.dutyTimer = PoliceOnScene;
                        if (CallWasted(u))
                        {
                            policeWasted++;
                            Log($"{Callsign(u)}: on scene at {venue.regions[u.dutyRegion].Code}. Quiet here, not much for us to do.", Severity.Warning);
                        }
                        else Log($"{Callsign(u)}: on scene at {venue.regions[u.dutyRegion].Label}, {PoliceOnScene:0} s.", Severity.Good);
                        break;
                    case PoliceDuty.OnScene:
                        u.dutyTimer -= dt;
                        if (u.dutyTimer > 0f || u.escortPhase is EscortPhase.Fetching or EscortPhase.Escorting || u.clearingDoor >= 0) break;
                        u.duty = PoliceDuty.Leaving;
                        u.home = PoliceEntry();
                        if (u.escortPhase != EscortPhase.None) { CancelEscort(u); u.escortPhase = EscortPhase.None; }
                        RoutePolice(u, u.home);
                        Log($"{Callsign(u)}: time's up, we're heading out.", Severity.Info);
                        break;
                    case PoliceDuty.Leaving:
                        if (u.path.Count > 0) break;
                        if ((u.position - u.home).sqrMagnitude > 4f) { RoutePolice(u, u.home); if (u.path.Count > 0) break; }
                        SendOffSite(u);
                        break;
                }
            }
        }

        void RoutePolice(Unit u, Vector2 to)
        {
            var path = venue.FindPath(u.position, to);
            u.path.Clear();
            if (path != null) u.path.AddRange(path);
        }

        /// <summary>Fewer than 20 people in the zone and no started, active incident within 20 m of the officer.</summary>
        bool CallWasted(Unit u)
        {
            if (sim.CountInRegion(u.dutyRegion, venue) >= WastedCrowd) return false;
            foreach (var incident in schedule.incidents)
            {
                if (!incident.Started || !incident.Active) continue;
                var cell = incident.FocusCell;
                if ((new Vector2(cell.x + 0.5f, cell.y + 0.5f) - u.position).sqrMagnitude <= WastedRadius * WastedRadius) return false;
            }
            return true;
        }

        /// <summary>Radio, target wheel: the "CALL POLICE" / "REQUEST BACKUP" slice.</summary>
        void AddPoliceCallItem()
        {
            if (!PoliceLimited) return;
            bool free = FreeOfficer() != null;
            bool backup = policeCallsLeft <= 0;
            int cost = Mathf.RoundToInt(BackupPoints * difficultySettings.scoreMultiplier);
            string why = phase != Phase.Live ? "show not started" : !free ? "no officer free" : backup && !CanAfford(BackupPrice) ? "no budget" : null;
            radioItems.Add(new RadioItem
            {
                label = backup ? "REQUEST BACKUP" : "CALL POLICE",
                sub = backup ? (BudgetOn ? $"{BackupPrice} €, {BackupArrival:0} s" : $"-{cost} pts, {BackupArrival:0} s") : $"{policeCallsLeft}/{PoliceCallsTotal} calls",
                color = backup ? new Color(1f, 0.45f, 0.35f) : RadioPolice,
                enabled = why == null,
                reason = why,
                submenu = true,
                action = () => OpenPickPoliceZone(backup),
            });
        }

        void OpenPickPoliceZone(bool backup)
        {
            radioStage = RadioStage.Pick;
            radioTitle = backup ? "BACKUP\nto which zone?" : "POLICE\nto which zone?";
            radioItems.Clear();
            for (int r = 0; r < venue.regions.Count; r++)
            {
                var region = venue.regions[r];
                int zone = r;
                radioItems.Add(new RadioItem
                {
                    label = $"{region.Code} {region.name.ToUpperInvariant()}",
                    sub = $"{sim.CountInRegion(r, venue)} people",
                    color = region.color,
                    action = () =>
                    {
                        CallPolice(zone, backup);
                        CloseRadio();
                    },
                });
            }
        }

        /// <summary>Team screen / radio: what an officer is doing ("standby", "en route Z3 12s", "Z3 0:42", "leaving").</summary>
        string PoliceStatus(Unit u) => u.duty switch
        {
            PoliceDuty.Standby => "standby",
            PoliceDuty.EnRoute => $"en route {RegionCode(u.dutyRegion)} {Mathf.CeilToInt(u.dutyEta)}s",
            PoliceDuty.Walking => $"en route {RegionCode(u.dutyRegion)} {Mathf.CeilToInt(u.dutyEta)}s",
            PoliceDuty.OnScene => $"{RegionCode(u.dutyRegion)} {FormatTime(Mathf.Max(0f, u.dutyTimer))}",
            PoliceDuty.Leaving => "leaving",
            _ => "",
        };

        string RegionCode(int r) => r >= 0 && r < venue.regions.Count ? venue.regions[r].Code : "?";

        /// <summary>The RESOURCES screen's police lines.</summary>
        string PoliceResourceLines()
        {
            if (!PoliceLimited) return "";
            var sb = new System.Text.StringBuilder();
            string color = policeCallsLeft > 0 ? "c8d0dc" : "ff6a5a";
            sb.Append($"POLICE CALLS <color=#{color}>{policeCallsLeft}/{PoliceCallsTotal}</color>");
            foreach (var u in units)
            {
                if (u.role != Role.Megaphone || u.duty is PoliceDuty.Standby or PoliceDuty.OnField) continue;
                sb.Append($"\n <color=#{ColorUtility.ToHtmlStringRGB(RadioPolice)}>{Callsign(u)}</color> {PoliceStatus(u)}");
            }
            return sb.ToString();
        }

        /// <summary>Debrief row, or null outside the control room.</summary>
        string PoliceSummary => !PoliceLimited ? null
            : $"{policeCallsUsed}/{PoliceCallsTotal} calls used" +
              (policeBackups > 0 ? $", {policeBackups} backup" + (policePenalty > 0 ? $" (-{policePenalty})" : "") : "") +
              $", {policeWasted} wasted";
    }
}
