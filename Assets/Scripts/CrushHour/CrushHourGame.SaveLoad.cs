using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrushHour
{
    /// <summary>
    /// Week 10: save the round in progress and pick it up later (one slot, <see cref="RoundSave"/>).
    /// <list type="bullet">
    /// <item>Saving: pause menu (SAVE ROUND [S], SAVE &amp; QUIT TO MENU), and on its own when the game is closed during a
    /// round. Only while the show is Live (in Planning nothing has happened yet that a fresh round wouldn't give back).</item>
    /// <item>What is saved: the game state listed in <see cref="SavedFields"/> (venue, crowd, incidents, units, resources,
    /// the evening, camera tasks, investigations, the feed, the random generator...), written by <see cref="SaveGraph"/>,
    /// plus the control room's own bits (<see cref="ControlRoom.RoomSnapshot"/>).</item>
    /// <item>Loading (CONTINUE on the start menu): the round is rebuilt with the saved map, difficulty, seed and time of day
    /// (so the venue, the people's looks and the units are the same), the saved state is read over it, then the views
    /// that follow from the state are rebuilt (<see cref="RestoreViewsAfterLoad"/>). It opens paused.</item>
    /// <item>Not kept: radio orders still on their way (low battery delay), smoke puffs, the operator's position (back in
    /// the chair) and a half-turned breaker.</item>
    /// </list>
    /// A finished round deletes the save; a save that fails to load is moved aside (round.sav.bad).
    /// </summary>
    public partial class CrushHourGame
    {
        /// <summary>Set by CONTINUE before the control room scene loads; Start then loads the round instead of a new one.</summary>
        static bool pendingRoundLoad;
        int forcedSeed = -1;
        TimeOfDay? forcedTimeOfDay;
        string saveNotice;
        float saveNoticeUntil;

        /// <summary>The game's fields that make up a round. Anything not listed comes from the freshly built round.</summary>
        static readonly string[] SavedFields =
        {
            // The venue and the crowd first: incidents, units and reports point into them.
            "venue", "sim", "rng", "seed", "schedule", "turningPoint",
            "incidentStarted", "speedIndex", "barriersUsed", "lastInjured", "lastSmokeInjured", "lastAttacks", "gatesOpened",
            "simAccumulator", "warningTimer", "attackWarningTime", "evacuationTime", "evacuationProgress",
            "exitSnapshots", "exitRate", "exitSampleTimer", "warnedIncidents", "warningMarkers", "incidentAnnouncement",
            "towerFallTime", "gasVisible", "units", "smokeBudget", "lastSpotFireLog", "lastSpotFires", "patrolPositions",
            "regionOrderCooldown", "log", "lastWarning", "feedClock", "timeOfDay",
            // Radio battery, budget, police, medical, stamina (week 9).
            "radioBattery", "ordersLost", "ordersDelayed", "sparesUsed",
            "budget", "budgetStart", "extraBarriers", "purchases", "incidentCosts", "extraCrewTimers",
            "policeCallsLeft", "policeCallsUsed", "policeBackups", "policeWasted", "policePenalty", "policeCallsBought",
            "care", "injuredAt", "medKitsLeft", "ambulancesLeft", "treatedCount", "criticalCount", "carriedCount", "medicalClock", "ambulances",
            "tiredPatrolPositions",
            // Investigations, power cuts, camera tasks, the evening.
            "fieldReports", "earlyOrderRegions", "gasReportScan", "warningPuffTimer",
            "powerCycle",
            "cameraTasks", "taskClock",
            "evening", "moments", "eveningPhase", "showClock", "momentClock", "heat", "chatterTimer", "timelineTimer", "fireworkTimer",
            "streak", "bestStreak", "momentScore", "initialDrunks", "onFire", "calmExodus", "homeAnchor", "arrivalWave",
            "stageRect", "stageRegion", "phaseInjured", "phaseMoments", "phaseSolved", "phaseHeat", "phaseTime", "phaseReached",
            "injuredAtPhaseStart", "rainUntil",
        };

        bool CanSaveRound => phase == Phase.Live && sim != null && venue != null && !InTutorial;

        // ================================================================ Saving

        bool TrySaveRound(bool autosave = false)
        {
            if (!CanSaveRound) return false;
            try
            {
                var info = new RoundSaveInfo
                {
                    map = selectedMap,
                    difficulty = difficultySettings.difficulty,
                    seed = seed,
                    timeOfDay = (int)timeOfDay,
                    people = sim.count,
                    safe = sim.SafeCount,
                    evacuationTime = evacuationTime,
                    showClock = showClock,
                    incidentStarted = incidentStarted,
                    inControlRoom = InControlRoom,
                    autosave = autosave,
                    savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    gameVersion = Application.version,
                };
                RoundSave.Write(info, writer =>
                {
                    var graph = new SaveGraph(writer);
                    graph.WriteRoot(this, SavedFields);
                    graph.WriteValue(InControlRoom ? controlRoom.CaptureState() : null);
                });
                if (!autosave)
                {
                    Log("Round saved. CONTINUE on the start menu picks it up again.", Severity.Good);
                    ShowSaveNotice("ROUND SAVED");
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"Crush Hour: saving the round failed.\n{e}");
                if (!autosave)
                {
                    Log("The round couldn't be saved (see the console).", Severity.Warning);
                    ShowSaveNotice("SAVE FAILED");
                }
                return false;
            }
        }

        void ShowSaveNotice(string text)
        {
            saveNotice = text;
            saveNoticeUntil = Time.unscaledTime + 2.5f;
        }

        void SaveFromPauseMenu() => TrySaveRound();

        void SaveAndQuitFromPauseMenu()
        {
            if (!TrySaveRound()) return; // stay in the round if it couldn't be saved
            pauseMenu = false;
            FlushCareerClock();
            Career.Save();
            NewGame(playArrivals: false);
            OpenMenu();
        }

        // ================================================================ Loading

        /// <summary>CONTINUE on the start menu.</summary>
        void ContinueFromMenu()
        {
            var info = RoundSave.Peek();
            if (info == null) return;
            if (info.inControlRoom && !InControlRoom && Application.CanStreamedLevelBeLoaded(ControlRoomScene))
            {
                // The round lives in the control room: load that scene, its Start loads the round.
                pendingRoundLoad = true;
                skipMenuOnce = launchedFromMenu = true;
                SceneManager.LoadScene(ControlRoomScene);
                return;
            }
            menuLaunchedGame = true;
            if (!LoadRound())
            {
                NewGame(playArrivals: false);
                OpenMenu();
            }
        }

        /// <summary>Rebuilds the saved round. False (and the save set aside) if it couldn't be read.</summary>
        bool LoadRound()
        {
            if (!RoundSave.TryOpen(out var info, out var reader)) return false;
            try
            {
                using (reader)
                {
                    selectedMap = info.map;
                    difficulty = info.difficulty;
                    forcedSeed = info.seed;
                    forcedTimeOfDay = (TimeOfDay)Mathf.Clamp(info.timeOfDay, 0, 1);
                    speedIndex = 0;
                    welcomeDismissed = true;
                    NewGame(playArrivals: false);

                    // The fresh round's unit models: those the save doesn't need any more go afterwards.
                    var freshRoots = new List<Transform>();
                    foreach (var u in units) if (u.root != null) freshRoots.Add(u.root);

                    var graph = new SaveGraph(reader);
                    graph.ReadRoot(this);
                    var room = graph.ReadValue<ControlRoom.RoomSnapshot>(null);

                    phase = Phase.Live;
                    welcomeDismissed = true;
                    tool = Tool.Command;
                    selectedUnit = -1;
                    dragging = false;
                    pendingOrders.Clear();
                    difficultySettings = DifficultySettings.For(difficulty);
                    RestoreViewsAfterLoad(freshRoots);
                    if (InControlRoom) controlRoom.RestoreState(room, powerCycle != null && powerCycle.State == PowerSupplyState.Offline);
                }
                // Opens paused, so the player can look around first.
                paused = true;
                pauseMenu = true;
                Log($"Saved round restored ({info.savedAt}). Esc to carry on.", Severity.Good);
                ShowSaveNotice("ROUND RESTORED");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"Crush Hour: the saved round couldn't be loaded; it was moved to round.sav.bad.\n{e}");
                RoundSave.SetAside();
                forcedSeed = -1;
                forcedTimeOfDay = null;
                return false;
            }
        }

        /// <summary>Everything drawn from the state that a fresh round doesn't have: units, barriers, fire, blocked exits, towers, ambulances, task rings.</summary>
        void RestoreViewsAfterLoad(List<Transform> freshRoots)
        {
            // Units: models for those the fresh round didn't have (patrols bought in the shop), none for those it had extra.
            var kept = new HashSet<Transform>();
            foreach (var u in units)
            {
                if (u.root == null) AttachUnitViews(u);
                if (u.root != null)
                {
                    kept.Add(u.root);
                    u.root.position = new Vector3(u.position.x, 0f, u.position.y);
                    if (!string.IsNullOrEmpty(u.label)) u.root.name = u.label;
                }
                if (u.role == Role.Patrolman && u.facing.sqrMagnitude > 1e-4f) SetFacing(u, u.facing);
            }
            foreach (var root in freshRoots)
                if (root != null && !kept.Contains(root)) Destroy(root.gameObject);

            // Barriers, then fire (which also drops barriers that burnt).
            for (int c = 0; c < venue.cells.Length; c++)
                if (venue.cells[c] == CellType.Barrier && !barrierViews.ContainsKey(c))
                    barrierViews[c] = CreateBlock("Barrier", new RectInt(c % W, c / W, 1, 1), 1f, BarrierColor, 0.1f);
            SyncFireViews();

            foreach (var incident in schedule.incidents)
            {
                if (incident is BlockDoorIncident block && block.Started && block.door.blocked) CreateBlockerView(block);
                if (incident is TowerCollapseIncident tower && tower.Started)
                {
                    HingeTower(tower);
                    if (tower.Collapsed)
                    {
                        towerFallTime[tower] = 10f; // already down
                        BuildTowerWreck(tower);
                    }
                }
            }

            foreach (var a in ambulances)
                if (a.arrived && a.view == null) a.view = BuildAmbulanceView(a);

            foreach (var t in cameraTasks) RestoreTaskMarker(t);

            if (EveningOn) FindSun();
            groundTimer = 0f; // redraw the ground (pressure, smoke, gas) on the next frame
        }

        /// <summary>A unit the fresh round didn't have: build its model like SpawnUnit and take the scene parts over.</summary>
        void AttachUnitViews(Unit u)
        {
            var fresh = SpawnUnit(u.role, Mathf.Max(0, u.number - 1), u.position, u.role == Role.Patrolman ? u.homeRegion : -1);
            units.Remove(fresh);
            foreach (var f in typeof(Unit).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType)) f.SetValue(u, f.GetValue(fresh));
        }

        /// <summary>The ring a camera task shows (on the task layer while it is still to be found on camera).</summary>
        void RestoreTaskMarker(CameraTask t)
        {
            if (t.Done || t.state == CameraTaskState.Waiting || t.marker != null) return;
            bool hidden = t.state == CameraTaskState.Open;
            Vector2 at;
            float radius, width;
            Color color;
            switch (t.kind)
            {
                case CameraTaskKind.LostChild:
                    if (hidden || t.people.Count == 0) return; // the child has no ring until found
                    at = sim.position[t.people[0]];
                    radius = 0.8f; width = 0.18f; color = ChildFoundColor;
                    break;
                case CameraTaskKind.Fight:
                    at = t.center; radius = 2.2f; width = 0.3f; color = FightMarkerColor;
                    break;
                case CameraTaskKind.MoshPit:
                    at = t.center; radius = t.radius; width = t.growing ? 0.35f : 0.3f; color = MoshMarkerColor;
                    hidden &= !t.growing;
                    break;
                default: // surfer
                    if (t.people.Count == 0) return;
                    at = sim.position[t.people[0]];
                    radius = 1.2f; width = 0.2f; color = SurferMarkerColor;
                    break;
            }
            t.marker = new GameObject($"{t.kind} marker (restored)");
            t.marker.transform.SetParent(world, false);
            t.marker.transform.localPosition = new Vector3(at.x, 0f, at.y);
            AddCircle(t.marker, radius, color).widthMultiplier = width;
            t.marker.layer = hidden ? ControlRoom.TaskMarkerLayer : 0;
        }

        /// <summary>The "ROUND SAVED" stamp in the top right corner for a moment.</summary>
        void DrawSaveNotice()
        {
            if (string.IsNullOrEmpty(saveNotice) || Time.unscaledTime > saveNoticeUntil) return;
            var rect = new Rect(vw - 350f, 70f, 320f, 44f);
            Fill(rect, Yellow);
            Fill(new Rect(rect.x, rect.y, 6f, rect.height), Ink);
            GUI.Label(new Rect(rect.x + 18f, rect.y, rect.width - 24f, rect.height), saveNotice, titleStyle);
        }
    }
}
