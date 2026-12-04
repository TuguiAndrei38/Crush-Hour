using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: the event budget (control room only; top-down scenes are unchanged).
    /// <list type="bullet">
    /// <item><see cref="DifficultySettings.budget"/> € (6000 / 5000 / 4000). In Planning, the briefing card has a shop:
    /// +10 barriers (100 €), an extra patrol (1000 €, at the busiest zone without one), a medical kit (150 €), a police
    /// call (400 €), a spare radio battery (200 €).</item>
    /// <item>During the show some actions cost money: an ambulance (500 €), police backup beyond the calls (800 €, in place
    /// of the old score penalty), an extra gate crew for 60 s (300 €, radio target wheel).</item>
    /// <item>What is left at the end is added to the score: 1 point per 10 €. Live spending is booked to the incident
    /// running at the time, and the debrief lists purchases and what each incident cost.</item>
    /// </list>
    /// </summary>
    public partial class CrushHourGame
    {
        const int BarrierPackPrice = 100, BarrierPack = 10, PatrolPrice = 1000, KitPrice = 150, PoliceCallPrice = 400, SparePrice = 200;
        const int AmbulancePrice = 500, BackupPrice = 800, CrewPrice = 300;
        const float ExtraCrewTime = 60f;

        int budget, budgetStart, extraBarriers;
        readonly Dictionary<string, int> purchases = new();
        readonly Dictionary<string, int> incidentCosts = new();
        readonly List<float> extraCrewTimers = new();
        int shopZone = -1;

        bool BudgetOn => InControlRoom && budgetStart > 0;
        int BarrierBudget => barrierBudget + extraBarriers;
        int TotalGateCrews => difficultySettings.gateCrews + extraCrewTimers.Count;

        /// <summary>NewGame: a fresh budget (control room only).</summary>
        void SetupBudget()
        {
            purchases.Clear();
            incidentCosts.Clear();
            extraCrewTimers.Clear();
            extraBarriers = 0;
            budgetStart = budget = InControlRoom ? difficultySettings.budget : 0;
        }

        bool CanAfford(int price) => !BudgetOn || budget >= price;

        /// <summary>Takes <paramref name="price"/> € (false if it can't be paid). Live spending is booked to the incident running now.</summary>
        bool Spend(int price, string what)
        {
            if (!BudgetOn) return true;
            if (budget < price)
            {
                Log($"Not enough budget for {what}: {price} € needed, {budget} € left.", Severity.Warning);
                return false;
            }
            budget -= price;
            purchases.TryGetValue(what, out int count);
            purchases[what] = count + 1;
            if (phase == Phase.Live)
            {
                string incident = CurrentIncidentName();
                incidentCosts.TryGetValue(incident, out int sum);
                incidentCosts[incident] = sum + price;
            }
            return true;
        }

        /// <summary>The most recently started incident still going on (or the last one), for the debrief's cost list.</summary>
        string CurrentIncidentName()
        {
            Incident latest = null;
            foreach (var incident in schedule.incidents)
                if (incident.Started && (latest == null || incident.Age < latest.Age)) latest = incident;
            return latest != null ? latest.name : "before any incident";
        }

        // ---------------------------------------------------------------- Planning shop

        void BuyBarriers()
        {
            if (!Spend(BarrierPackPrice, "+10 barriers")) return;
            extraBarriers += BarrierPack;
            Log($"Bought 10 more barrier sections ({BarrierBudget - barriersUsed} left).", Severity.Good);
        }

        void BuyPatrol()
        {
            int zone = BusiestUncoveredZone();
            if (zone < 0) { Log("Every zone already has a patrol.", Severity.Info); return; }
            if (!Spend(PatrolPrice, "extra patrol")) return;
            int n = 0;
            foreach (var u in units) if (u.role == Role.Patrolman) n++;
            var region = venue.regions[zone];
            var post = new Vector2(region.post.x + 0.5f, region.post.y + 0.5f);
            var unit = SpawnUnit(Role.Patrolman, n, post, zone);
            unit.homeRegion = zone;
            unit.label = $"{region.Code} Patrol";
            unit.root.name = unit.label;
            Vector2 look = region.Center - post;
            if (look.sqrMagnitude < 1f) look = new Vector2(W * 0.5f, H * 0.5f) - post;
            SetFacing(unit, look);
            Log($"Hired an extra patrol for {region.Label}.", Severity.Good);
        }

        int BusiestUncoveredZone()
        {
            var covered = new HashSet<int>();
            foreach (var u in units) if (u.role == Role.Patrolman) covered.Add(u.homeRegion);
            int best = -1, bestPeople = -1;
            for (int r = 0; r < venue.regions.Count; r++)
            {
                if (covered.Contains(r)) continue;
                int people = sim.CountInRegion(r, venue);
                if (people > bestPeople) { bestPeople = people; best = r; }
            }
            return best;
        }

        void BuyKit()
        {
            if (care == null || !Spend(KitPrice, "medical kit")) return;
            medKitsLeft++;
            Log($"Bought a medical kit ({medKitsLeft} now).", Severity.Good);
        }

        void BuyPoliceCall()
        {
            if (!Spend(PoliceCallPrice, "police call")) return;
            policeCallsLeft++;
            policeCallsBought++;
            Log($"Bought an extra police call ({policeCallsLeft} now).", Severity.Good);
        }

        void BuySpare()
        {
            if (radioBattery == null || !Spend(SparePrice, "spare battery")) return;
            controlRoom.SparesOnShelf++;
            Log($"Bought a spare radio battery ({controlRoom.SparesOnShelf} on the shelf).", Severity.Good);
        }

        /// <summary>The briefing card's shop (Planning, control room). Buttons queue the purchase (no layout change mid-GUI).</summary>
        void DrawShop()
        {
            if (!BudgetOn || phase != Phase.Planning) return;
            GUILayout.Space(6);
            GUILayout.Label($"BUDGET  {budget} €", stepTitleStyle);
            GUILayout.Label("What's left at the end of the round: 1 point per 10 €.", mutedStyle);
            GUILayout.Space(4);
            ShopRow("+10 BARRIERS", BarrierPackPrice, $"{BarrierBudget} sections", BuyBarriers);
            if (Event.current.type == EventType.Layout) shopZone = BusiestUncoveredZone();   // once per GUI pass (it counts the crowd)
            ShopRow("EXTRA PATROL", PatrolPrice, shopZone >= 0 ? $"to {venue.regions[shopZone].Code}" : "all zones covered", BuyPatrol, shopZone >= 0);
            ShopRow("MEDICAL KIT", KitPrice, $"{medKitsLeft} kits", BuyKit, care != null);
            ShopRow("POLICE CALL", PoliceCallPrice, $"{policeCallsLeft} calls", BuyPoliceCall);
            ShopRow("SPARE BATTERY", SparePrice, $"{controlRoom.SparesOnShelf} on the shelf", BuySpare, radioBattery != null);
            GUILayout.Label($"During the show: ambulance {AmbulancePrice} €, police backup {BackupPrice} €, extra gate crew for {ExtraCrewTime:0} s {CrewPrice} € (radio).", mutedStyle);
            GUILayout.Space(8);
        }

        void ShopRow(string label, int price, string now, System.Action buy, bool available = true)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, labelStyle, GUILayout.Width(150));
            GUILayout.Label(now, mutedStyle, GUILayout.Width(150));
            GUI.enabled = available && budget >= price;
            if (GUILayout.Button($"BUY  {price} €", navyButtonStyle, GUILayout.Width(150), GUILayout.Height(30))) deferred.Add(buy);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        // ---------------------------------------------------------------- Live

        /// <summary>Every simulation step while Live: temporary gate crews going home.</summary>
        void UpdateBudget(float dt)
        {
            for (int k = extraCrewTimers.Count - 1; k >= 0; k--)
            {
                extraCrewTimers[k] -= dt;
                if (extraCrewTimers[k] > 0f) continue;
                extraCrewTimers.RemoveAt(k);
                Log("The extra gate crew has gone. Gates already open stay open.", Severity.Info);
            }
        }

        /// <summary>Radio target wheel: EXTRA GATE CREW (300 €, 60 s).</summary>
        void AddCrewItem()
        {
            if (!BudgetOn) return;
            string why = phase != Phase.Live ? "show not started" : budget < CrewPrice ? "no budget" : null;
            radioItems.Add(new RadioItem
            {
                label = "EXTRA GATE CREW",
                sub = $"{CrewPrice} €, {ExtraCrewTime:0} s",
                color = new Color(0.45f, 0.95f, 0.55f),
                enabled = why == null,
                reason = why,
                action = () =>
                {
                    if (Spend(CrewPrice, "extra gate crew"))
                    {
                        extraCrewTimers.Add(ExtraCrewTime);
                        Log($"Control: an extra gate crew for {ExtraCrewTime:0} s ({FreeGateCrews} free now).", Severity.Good);
                    }
                    CloseRadio();
                },
            });
        }

        string BudgetResourceLine()
        {
            if (!BudgetOn) return "";
            string color = budget >= 500 ? "7fe08a" : budget > 0 ? "ffcc40" : "ff6a5a";
            return $"BUDGET <color=#{color}>{budget} €</color>" + (extraCrewTimers.Count > 0 ? $"  +{extraCrewTimers.Count} crew" : "");
        }

        /// <summary>EndGame: 1 point per 10 € left.</summary>
        int BudgetScore => BudgetOn ? budget / 10 : 0;

        string BudgetSummary
        {
            get
            {
                if (!BudgetOn) return null;
                var sb = new System.Text.StringBuilder();
                sb.Append($"{budget} € of {budgetStart} € left (+{BudgetScore})");
                if (purchases.Count > 0)
                {
                    sb.Append("\nBought: ");
                    bool first = true;
                    foreach (var kv in purchases)
                    {
                        if (!first) sb.Append(", ");
                        sb.Append(kv.Value > 1 ? $"{kv.Value}× {kv.Key}" : kv.Key);
                        first = false;
                    }
                }
                if (incidentCosts.Count > 0)
                {
                    sb.Append("\nIncidents cost: ");
                    bool first = true;
                    foreach (var kv in incidentCosts)
                    {
                        if (!first) sb.Append(", ");
                        sb.Append($"{kv.Key} {kv.Value} €");
                        first = false;
                    }
                }
                return sb.ToString();
            }
        }
    }
}
