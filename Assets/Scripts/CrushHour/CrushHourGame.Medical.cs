using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: the injured need care (control room only; top-down scenes are unchanged).
    /// <list type="bullet">
    /// <item>Every injured person lies where they fell with a cross above them that gets worse: green, yellow after
    /// 30 s, red after 60 s; untreated for <see cref="CriticalAfter"/> s they become <b>critical</b> (blinking red;
    /// −100 × the multiplier on top of the usual injury penalty).</item>
    /// <item>Medical kits: <see cref="DifficultySettings.medKits"/> per round (8 / 6 / 4). Radio → a unit → "TREAT
    /// INJURED": it walks to the nearest untreated injured person nobody is treating, stays 6 s and stops the clock
    /// (one kit; the cross turns white).</item>
    /// <item>Ambulances: <see cref="DifficultySettings.ambulances"/> per round (2). Radio → "AMBULANCE" → an open exit:
    /// it pulls up outside 15 s later, takes up to 3 treated injured (nearest that exit first, +150 × the multiplier
    /// each) and blocks that exit for 20 s while it loads.</item>
    /// </list>
    /// </summary>
    public partial class CrushHourGame
    {
        enum Care : byte { None, Untreated, Treated, Critical, Carried }

        const float CriticalAfter = 90f, TreatTime = 6f, TreatReach = 2f, AmbulanceDelay = 15f, AmbulanceStay = 20f;
        const int AmbulanceCapacity = 3, CarriedPoints = 150, CriticalPenalty = 100;

        class Ambulance
        {
            public Door door;
            public float arriveIn, leaveIn;
            public bool arrived;
            public int carried;
            public GameObject view;
            public Material beacon;
        }

        Care[] care;
        float[] injuredAt;
        int medKitsLeft, ambulancesLeft, treatedCount, criticalCount, carriedCount;
        float medicalClock;
        readonly List<Ambulance> ambulances = new();
        readonly Dictionary<int, GameObject> injuryMarkers = new();
        Material[] careMaterials;

        bool MedicalOn => InControlRoom && care != null;

        /// <summary>NewGame (control room): kits and ambulances for the difficulty; markers went with the old world.</summary>
        void SetupMedical()
        {
            injuryMarkers.Clear();
            ambulances.Clear();
            treatedCount = criticalCount = carriedCount = 0;
            medicalClock = 0f;
            if (!InControlRoom) { care = null; return; }
            care = new Care[sim.count];
            injuredAt = new float[sim.count];
            medKitsLeft = difficultySettings.medKits;
            ambulancesLeft = difficultySettings.ambulances;
        }

        /// <summary>Every simulation step while Live: new injuries, worsening, treatment, ambulances.</summary>
        void UpdateMedical(float dt)
        {
            if (!MedicalOn) return;
            medicalClock += dt;
            for (int i = 0; i < sim.count; i++)
            {
                if (sim.state[i] == AgentState.Injured && care[i] == Care.None)
                {
                    care[i] = Care.Untreated;
                    injuredAt[i] = medicalClock;
                }
                if (care[i] == Care.Untreated && medicalClock - injuredAt[i] >= CriticalAfter)
                {
                    care[i] = Care.Critical;
                    criticalCount++;
                    Log($"Medical: someone hurt {venue.DescribeLocation(FestivalVenue.CellAt(sim.position[i]))} has gone critical without care.", Severity.Danger);
                }
            }
            UpdateTreatment(dt);
            UpdateAmbulances(dt);
        }

        // ---------------------------------------------------------------- Treatment

        int UntreatedCount
        {
            get
            {
                if (care == null) return 0;
                int n = 0;
                for (int i = 0; i < care.Length; i++) if (care[i] == Care.Untreated || care[i] == Care.Critical) n++;
                return n;
            }
        }

        bool BeingTreated(int person)
        {
            foreach (var u in units) if (u.treating == person) return true;
            return false;
        }

        /// <summary>The nearest injured person still waiting for care (critical ones too) that no unit is on, or -1.</summary>
        int NearestUntreated(Vector2 from)
        {
            int best = -1;
            float bestSq = float.PositiveInfinity;
            for (int i = 0; i < care.Length; i++)
            {
                if (care[i] != Care.Untreated && care[i] != Care.Critical) continue;
                if (BeingTreated(i)) continue;
                float sq = (sim.position[i] - from).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = i; }
            }
            return best;
        }

        void AssignTreatment(int unitIndex)
        {
            var u = units[unitIndex];
            int person = NearestUntreated(u.position);
            if (person < 0) { Log("Medical: nobody left waiting for care.", Severity.Info); return; }
            if (u.escortPhase != EscortPhase.None) { CancelEscort(u); u.escortPhase = EscortPhase.None; }
            u.clearingDoor = -1;
            var path = venue.FindPath(u.position, sim.position[person]);
            if (path == null) { Log($"{u.Name} can't reach the injured person.", Severity.Warning); return; }
            u.path.Clear();
            u.path.AddRange(path);
            u.treating = person;
            u.treatTimer = 0f;
            u.treatGoal = path.Count > 0 ? path[path.Count - 1] : sim.position[person];
            RadioReply(u, $"going to help someone hurt {venue.DescribeLocation(FestivalVenue.CellAt(sim.position[person]))}.");
        }

        void UpdateTreatment(float dt)
        {
            foreach (var u in units)
            {
                if (u.treating < 0) continue;
                int person = u.treating;
                // Another order replaced it, or the person is gone (treated by someone else, carried away).
                bool redirected = u.escortPhase != EscortPhase.None || u.clearingDoor >= 0
                                  || (u.path.Count > 0 && (u.path[u.path.Count - 1] - u.treatGoal).sqrMagnitude > 1f);
                if (redirected || (care[person] != Care.Untreated && care[person] != Care.Critical))
                {
                    u.treating = -1;
                    continue;
                }
                if (u.path.Count > 0 || (u.position - sim.position[person]).sqrMagnitude > TreatReach * TreatReach) continue;
                u.treatTimer += dt;
                if (u.treatTimer < TreatTime) continue;
                if (medKitsLeft <= 0)
                {
                    Log($"{RadioName(u)}: no kits left, I can't do more for them.", Severity.Warning);
                    u.treating = -1;
                    continue;
                }
                medKitsLeft--;
                treatedCount++;
                bool wasCritical = care[person] == Care.Critical;
                care[person] = Care.Treated;
                u.treating = -1;
                Log($"{RadioName(u)}: patched them up{(wasCritical ? ", still in a bad way" : "")}. Needs an ambulance. ({medKitsLeft} kits left)", Severity.Good);
            }
        }

        // ---------------------------------------------------------------- Ambulances

        void CallAmbulance(int doorIndex)
        {
            if (ambulancesLeft <= 0 || doorIndex < 0 || doorIndex >= venue.doors.Count) return;
            if (!Spend(AmbulancePrice, "ambulance")) return;
            ambulancesLeft--;
            var door = venue.doors[doorIndex];
            ambulances.Add(new Ambulance { door = door, arriveIn = AmbulanceDelay });
            Log($"Control: ambulance on its way to {door.name}, {AmbulanceDelay:0} s. It will block that exit for {AmbulanceStay:0} s while it loads.", Severity.Info);
        }

        bool AmbulanceAt(Door door)
        {
            foreach (var a in ambulances) if (a.arrived && a.door == door) return true;
            return false;
        }

        void UpdateAmbulances(float dt)
        {
            for (int k = ambulances.Count - 1; k >= 0; k--)
            {
                var a = ambulances[k];
                if (a.beacon != null)
                    a.beacon.SetColor("_EmissionColor", (Mathf.Repeat(Time.time, 0.5f) < 0.25f ? new Color(0.2f, 0.4f, 1f) : new Color(1f, 0.15f, 0.1f)) * 4f);
                if (!a.arrived)
                {
                    a.arriveIn -= dt;
                    if (a.arriveIn > 0f) continue;
                    a.arrived = true;
                    a.leaveIn = AmbulanceStay;
                    a.view = BuildAmbulanceView(a);
                    venue.SetDoorBlocked(a.door, true, "Ambulance");
                    PlaySfx("Sfx/police_siren", 0.3f, 0f, 0.92f);
                    int loaded = LoadTreated(a);
                    int points = Mathf.RoundToInt(loaded * CarriedPoints * difficultySettings.scoreMultiplier);
                    Log(loaded > 0
                        ? $"Ambulance at {a.door.name}: taking {loaded} injured to hospital (+{points}). The exit is blocked for {AmbulanceStay:0} s."
                        : $"Ambulance at {a.door.name}: nobody treated yet. It waits {AmbulanceStay:0} s: anyone patched up meanwhile goes too (TREAT INJURED).",
                        loaded > 0 ? Severity.Good : Severity.Warning);
                    continue;
                }
                // Parked: whoever gets patched up while it waits goes too, until it's full.
                if (a.carried < AmbulanceCapacity)
                {
                    int more = LoadTreated(a);
                    if (more > 0)
                        Log($"Ambulance at {a.door.name}: {more} more injured on board (+{Mathf.RoundToInt(more * CarriedPoints * difficultySettings.scoreMultiplier)}), {a.carried}/{AmbulanceCapacity}.", Severity.Good);
                }
                a.leaveIn -= dt;
                if (a.leaveIn > 0f) continue;
                venue.SetDoorBlocked(a.door, false);
                if (a.view != null) Destroy(a.view);
                ambulances.RemoveAt(k);
                Log(a.carried > 0 ? $"The ambulance has left {a.door.name} with {a.carried} injured: the exit is open again."
                                  : $"The ambulance has left {a.door.name} empty: the exit is open again.", Severity.Info);
            }
        }

        /// <summary>Puts treated injured on board (nearest this exit first) until it's full. Returns how many got on.</summary>
        int LoadTreated(Ambulance a)
        {
            var treated = new List<int>();
            for (int i = 0; i < care.Length; i++) if (care[i] == Care.Treated) treated.Add(i);
            if (treated.Count == 0) return 0;
            treated.Sort((x, y) => (sim.position[x] - a.door.Center).sqrMagnitude.CompareTo((sim.position[y] - a.door.Center).sqrMagnitude));
            int loaded = 0;
            for (int n = 0; n < treated.Count && a.carried < AmbulanceCapacity; n++)
            {
                int person = treated[n];
                care[person] = Care.Carried;
                sim.position[person] = new Vector2(-1000f, -1000f);   // off the map (still counted as injured)
                a.carried++;
                carriedCount++;
                loaded++;
            }
            return loaded;
        }

        /// <summary>A white van with a red stripe and a blinking light, parked outside the exit.</summary>
        GameObject BuildAmbulanceView(Ambulance a)
        {
            var root = new GameObject($"Ambulance at {a.door.name}").transform;
            root.SetParent(world, false);
            Vector2 outward = Vector2.zero;
            foreach (int c in a.door.beyond) outward += FestivalVenue.CellCenter(c) - a.door.Center;
            outward = outward.sqrMagnitude > 1e-4f ? outward.normalized : Vector2.down;
            var spot = a.door.Center + outward * 3.2f;
            root.localPosition = new Vector3(spot.x, 0f, spot.y);
            root.localRotation = Quaternion.LookRotation(new Vector3(-outward.y, 0f, outward.x)); // parked along the fence
            AddPart(root, new Vector3(0f, 1.15f, 0f), new Vector3(2f, 1.9f, 4.6f), new Color(0.95f, 0.95f, 0.93f));
            AddPart(root, new Vector3(0f, 1.3f, 0f), new Vector3(2.02f, 0.3f, 4.62f), new Color(0.85f, 0.1f, 0.08f));
            AddPart(root, new Vector3(0f, 0.35f, 1.6f), new Vector3(2.04f, 0.5f, 0.5f), new Color(0.15f, 0.15f, 0.16f));
            AddPart(root, new Vector3(0f, 0.35f, -1.6f), new Vector3(2.04f, 0.5f, 0.5f), new Color(0.15f, 0.15f, 0.16f));
            var light = AddPart(root, new Vector3(0f, 2.2f, 1.6f), new Vector3(1.2f, 0.18f, 0.3f), new Color(0.2f, 0.4f, 1f));
            var renderer = light.GetComponent<Renderer>();
            a.beacon = new Material(renderer.sharedMaterial) { name = "Ambulance beacon" };
            a.beacon.EnableKeyword("_EMISSION");
            renderer.sharedMaterial = a.beacon;
            return root.gameObject;
        }

        // ---------------------------------------------------------------- Markers

        /// <summary>Every frame (control room): a cross over each injured person in the colour of their state.</summary>
        void UpdateInjuryMarkers()
        {
            if (!MedicalOn) return;
            // [0] red (dim, blink-off / 60–90 s), [1] green (< 30 s), [2] white (treated), [3] bright red (critical), [4] yellow (30–60 s)
            careMaterials ??= new[]
            {
                Unlit(new Color(0.85f, 0.2f, 0.1f)), Unlit(new Color(0.3f, 0.9f, 0.35f)), Unlit(new Color(0.92f, 0.95f, 1f)),
                Unlit(new Color(1f, 0.1f, 0.08f)), Unlit(new Color(1f, 0.8f, 0.2f)),
            };
            bool blink = Mathf.Repeat(Time.time, 0.6f) < 0.35f;
            for (int i = 0; i < care.Length; i++)
            {
                var c = care[i];
                bool show = c is Care.Untreated or Care.Treated or Care.Critical;
                injuryMarkers.TryGetValue(i, out var marker);
                if (!show)
                {
                    if (marker != null) { Destroy(marker); injuryMarkers.Remove(i); }
                    continue;
                }
                if (marker == null)
                {
                    marker = new GameObject($"Injured {i}");
                    marker.transform.SetParent(world, false);
                    AddPart(marker.transform, Vector3.zero, new Vector3(0.7f, 0.08f, 0.22f), Color.white);
                    AddPart(marker.transform, Vector3.zero, new Vector3(0.22f, 0.08f, 0.7f), Color.white);
                    injuryMarkers[i] = marker;
                }
                marker.transform.localPosition = new Vector3(sim.position[i].x, 0.7f, sim.position[i].y);
                Material material;
                if (c == Care.Treated) material = careMaterials[2];
                else if (c == Care.Critical) material = blink ? careMaterials[3] : careMaterials[2];   // critical: red / white flashing
                else
                {
                    float age = medicalClock - injuredAt[i];
                    material = age < 30f ? careMaterials[1] : age < 60f ? careMaterials[4] : careMaterials[0];
                }
                foreach (var r in marker.GetComponentsInChildren<Renderer>())
                    if (r.sharedMaterial != material) r.sharedMaterial = material;
            }
        }

        // ---------------------------------------------------------------- Radio, screens, score

        /// <summary>Radio command wheel (any unit): TREAT INJURED.</summary>
        void AddMedicalCommands(int unitIndex)
        {
            if (!MedicalOn) return;
            var u = units[unitIndex];
            int waiting = UntreatedCount;
            string why = phase != Phase.Live ? "show not started" : medKitsLeft <= 0 ? "no kits left" : waiting == 0 ? "nobody hurt" : u.treating >= 0 ? "already treating" : null;
            radioItems.Add(new RadioItem
            {
                label = "TREAT INJURED",
                sub = $"{medKitsLeft} kits, {waiting} waiting",
                color = new Color(0.4f, 0.95f, 0.5f),
                enabled = why == null,
                reason = why,
                action = () =>
                {
                    AssignTreatment(unitIndex);
                    CloseRadio();
                },
            });
        }

        /// <summary>Radio target wheel: AMBULANCE → an open exit.</summary>
        void AddAmbulanceItem()
        {
            if (!MedicalOn) return;
            int treatedWaiting = 0;
            foreach (var c in care) if (c == Care.Treated) treatedWaiting++;
            string why = phase != Phase.Live ? "show not started" : ambulancesLeft <= 0 ? "none left" : !CanAfford(AmbulancePrice) ? "no budget" : null;
            radioItems.Add(new RadioItem
            {
                label = "AMBULANCE",
                sub = $"{ambulancesLeft} left, {treatedWaiting} ready" + (BudgetOn ? $", {AmbulancePrice} €" : ""),
                color = new Color(1f, 0.35f, 0.3f),
                enabled = why == null,
                reason = why,
                submenu = true,
                action = OpenPickAmbulanceDoor,
            });
        }

        void OpenPickAmbulanceDoor()
        {
            radioStage = RadioStage.Pick;
            radioTitle = "AMBULANCE\nto which exit?";
            radioItems.Clear();
            for (int d = 0; d < venue.doors.Count; d++)
            {
                var door = venue.doors[d];
                if (!door.IsOpen) continue;
                int index = d;
                radioItems.Add(new RadioItem
                {
                    label = door.name.ToUpperInvariant(),
                    sub = $"blocked {AmbulanceStay:0} s while loading",
                    color = new Color(1f, 0.35f, 0.3f),
                    action = () =>
                    {
                        CallAmbulance(index);
                        CloseRadio();
                    },
                });
            }
            if (radioItems.Count == 0) { Log("No open exit for the ambulance.", Severity.Warning); CloseRadio(); }
        }

        string MedicalResourceLines()
        {
            if (!MedicalOn) return "";
            int waiting = 0, critical = 0, treated = 0;
            foreach (var c in care)
            {
                if (c == Care.Untreated) waiting++;
                else if (c == Care.Critical) { waiting++; critical++; }
                else if (c == Care.Treated) treated++;
            }
            string kitColor = medKitsLeft > 0 ? "c8d0dc" : "ff6a5a";
            return $"KITS <color=#{kitColor}>{medKitsLeft}/{difficultySettings.medKits}</color>  AMB {ambulancesLeft}/{difficultySettings.ambulances}\n" +
                   $"HURT <color=#{(waiting > 0 ? "ffcc40" : "c8d0dc")}>{waiting} untreated</color>" +
                   (critical > 0 ? $" <color=#ff4a3a>{critical} crit</color>" : "") + $"  {treated} ready";
        }

        /// <summary>EndGame: +150 × multiplier per person taken by ambulance, −100 × multiplier per critical one.</summary>
        int MedicalScore => !MedicalOn ? 0
            : Mathf.RoundToInt((carriedCount * CarriedPoints - criticalCount * CriticalPenalty) * difficultySettings.scoreMultiplier);

        string MedicalSummary
        {
            get
            {
                if (!MedicalOn) return null;
                int untreated = 0;
                foreach (var c in care) if (c == Care.Untreated || c == Care.Critical) untreated++;
                return $"{treatedCount} treated, {untreated} untreated, {criticalCount} critical, {carriedCount} by ambulance" +
                       (MedicalScore != 0 ? $"  ({(MedicalScore > 0 ? "+" : "")}{MedicalScore})" : "");
            }
        }
    }
}
