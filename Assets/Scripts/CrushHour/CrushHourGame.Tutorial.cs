using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CrushHour
{
    /// <summary>
    /// Week 11: the TUTORIAL. The start menu lists short practice scenarios, one per feature; each runs the real game in
    /// the control room (Summer Festival, Easy, a small crowd, no evening, no random disasters or power cuts) with just
    /// that situation set up, and an instructor bubble (bottom left) that says what is happening and what to do. Each
    /// step waits until the player has actually done it (checked from the game state), or for Enter on the explaining
    /// steps; Backspace skips a step if it doesn't register. A scenario that goes wrong (the fight got out of hand...)
    /// says so and Enter starts it again. Finished scenarios are ticked on the list (PlayerPrefs). Nothing here is scored,
    /// saved or counted in the career.
    /// </summary>
    public partial class CrushHourGame
    {
        enum TutorialId { Basics, Exits, Fire, BlockedExit, Drunk, LostChild, Fight, Injured, Police, Battery, Stamina, Power, Reports }

        sealed class TutorialInfo
        {
            public TutorialId id;
            public string title, summary;
        }

        /// <summary>The menu list, in the order a new player should take them.</summary>
        static readonly TutorialInfo[] TutorialList =
        {
            new() { id = TutorialId.Basics, title = "THE CONTROL ROOM", summary = "Look around, use the cameras and the radio." },
            new() { id = TutorialId.Exits, title = "EXITS BOARD", summary = "Open the venue's exits from the desk." },
            new() { id = TutorialId.Fire, title = "FIRE!", summary = "Open exits and evacuate the burning zone." },
            new() { id = TutorialId.BlockedExit, title = "BLOCKED EXIT", summary = "A truck blocks an exit: send a patrol." },
            new() { id = TutorialId.Drunk, title = "DRUNK FANS", summary = "Walk a drunk fan out of the venue." },
            new() { id = TutorialId.LostChild, title = "LOST CHILD", summary = "Find the child on camera and report it." },
            new() { id = TutorialId.Fight, title = "FIGHT", summary = "Spot the fight and send a patrol." },
            new() { id = TutorialId.Injured, title = "INJURED & AMBULANCE", summary = "Treat the injured, then call an ambulance." },
            new() { id = TutorialId.Police, title = "POLICE", summary = "Call the police to a zone." },
            new() { id = TutorialId.Battery, title = "RADIO BATTERY", summary = "Charge the walkie-talkie on the desk." },
            new() { id = TutorialId.Stamina, title = "TIRED PATROLS", summary = "Give an exhausted patrol a break." },
            new() { id = TutorialId.Power, title = "POWER CUT", summary = "Reset the breaker behind the room." },
            new() { id = TutorialId.Reports, title = "FIELD REPORTS", summary = "Check a report on camera and send a patrol." },
        };

        sealed class TutorialStep
        {
            public string text;
            /// <summary>The step is over when this is true (null = an explaining step: Enter goes on).</summary>
            public Func<bool> done;
            public Action onEnter;
        }

        sealed class TutorialRun
        {
            public TutorialId id;
            public string title;
            public readonly List<TutorialStep> steps = new();
            public int step;
            public bool complete;
            public string failure;
            /// <summary>The scenario's own state (a task, a door, a unit, a number to compare with).</summary>
            public CameraTask task;
            public Door door;
            public Unit unit;
            public int region = -1, startCount;
            public Vector3 ptzStart;
            public bool flag;
        }

        static TutorialId? pendingTutorial;
        TutorialRun tutorial;
        bool tutorialBooting, tutorialPower;
        int radioOrdersSent;
        const int TutorialCrowd = 650;

        bool InTutorial => tutorial != null;
        static string TutorialPref(TutorialId id) => $"CrushHour.Tutorial.{id}.Done";

        // ================================================================ Starting and leaving

        /// <summary>A scenario card on the menu's TUTORIAL page.</summary>
        void StartTutorialFromMenu(TutorialId id)
        {
            if (!InControlRoom)
            {
                if (!Application.CanStreamedLevelBeLoaded(ControlRoomScene))
                {
                    Debug.LogWarning("Crush Hour: the tutorial needs the control room scene in Build Settings.");
                    return;
                }
                pendingTutorial = id;
                skipMenuOnce = launchedFromMenu = true;
                UnityEngine.SceneManagement.SceneManager.LoadScene(ControlRoomScene);
                return;
            }
            BeginTutorial(id);
        }

        void BeginTutorial(TutorialId id)
        {
            tutorial = new TutorialRun { id = id, title = Array.Find(TutorialList, t => t.id == id)?.title ?? id.ToString() };
            selectedMap = VenueMap.SummerFestival;
            difficulty = Difficulty.Easy;
            tutorialPower = false;
            tutorialBooting = true;
            NewGame(playArrivals: false);   // small crowd, no evening (see NewGame)
            tutorialBooting = false;
            powerCycle?.Cancel();
            phase = Phase.Live;             // no planning: the show is on
            welcomeDismissed = true;
            paused = pauseMenu = false;
            speedIndex = 0;
            radioOrdersSent = 0;
            log.Clear();
            BuildTutorial(tutorial);
            EnterTutorialStep(0);
        }

        void RestartTutorial()
        {
            if (tutorial != null) BeginTutorial(tutorial.id);
        }

        void LeaveTutorial(bool toList)
        {
            tutorial = null;
            tutorialPower = false;
            NewGame(playArrivals: false);
            OpenMenu();
            if (toList) menuPage = MenuPage.Tutorial;
        }

        void EnterTutorialStep(int index)
        {
            tutorial.step = index;
            if (index >= tutorial.steps.Count)
            {
                tutorial.complete = true;
                PlayerPrefs.SetInt(TutorialPref(tutorial.id), 1);
                PlayerPrefs.Save();
                ShowBanner("SCENARIO COMPLETE", $"{tutorial.title}: well done.", Severity.Good);
                PlayUi(MenuStartSound, 0.6f);
                return;
            }
            tutorial.steps[index].onEnter?.Invoke();
            PlayRadioClick();
        }

        /// <summary>Every frame (Update): checks the current step, Enter / Backspace.</summary>
        void UpdateTutorial()
        {
            if (tutorial == null || phase != Phase.Live || paused) return;
            var keyboard = Keyboard.current;
            bool enter = keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame);
            bool skip = keyboard != null && keyboard.backspaceKey.wasPressedThisFrame;

            if (tutorial.complete || tutorial.failure != null)
            {
                if (!enter) return;
                if (tutorial.failure != null) RestartTutorial();
                else LeaveTutorial(true);
                return;
            }
            string failure = TutorialFailure(tutorial);
            if (failure != null)
            {
                tutorial.failure = failure;
                ShowBanner("TRY AGAIN", failure, Severity.Warning);
                return;
            }
            var step = tutorial.steps[tutorial.step];
            bool done = step.done == null ? enter : SafeCheck(step.done);
            if (done || skip) EnterTutorialStep(tutorial.step + 1);
        }

        static bool SafeCheck(Func<bool> check)
        {
            try { return check(); }
            catch (Exception e) { Debug.LogWarning($"Crush Hour tutorial: a step check failed ({e.Message}); Backspace skips it."); return false; }
        }

        /// <summary>What went wrong in the scenario (the player has to start again), or null.</summary>
        string TutorialFailure(TutorialRun t)
        {
            if (t.task != null && t.task.state == CameraTaskState.Failed)
                return t.task.kind == CameraTaskKind.Fight ? "Nobody got there in time and the fight got out of hand." : "The child was lost.";
            if (t.id == TutorialId.Battery && radioBattery != null && radioBattery.IsEmpty && !RadioDocked)
                return "The radio ran flat. Put it on the charger before that happens.";
            return null;
        }

        // ================================================================ The scenarios

        TutorialStep Explain(string text, Action onEnter = null) => new() { text = text, onEnter = onEnter };
        TutorialStep Do(string text, Func<bool> done, Action onEnter = null) => new() { text = text, done = done, onEnter = onEnter };

        void BuildTutorial(TutorialRun t)
        {
            var s = t.steps;
            int busiest = BusiestRegion();
            string zone = busiest >= 0 ? venue.regions[busiest].Label : "a zone";
            string code = busiest >= 0 ? venue.regions[busiest].Code : "Z1";
            t.region = busiest;
            switch (t.id)
            {
                case TutorialId.Basics:
                    s.Add(Explain("Welcome to the control room. You watch the venue through the cameras and give orders over the radio. Move the mouse to look around.\n\nEnter: next"));
                    s.Add(Do("Each desk monitor shows one zone. Look at a monitor and press E to take over its camera.", () => controlRoom.Focused));
                    s.Add(Do("This camera can turn: hold the RIGHT mouse button and drag. Scroll to zoom in.", () => PtzMoved(t),
                        () => t.ptzStart = PtzPose()));
                    s.Add(Do("Press E (or a plain right click) to leave the camera.", () => !controlRoom.Focused));
                    s.Add(Do("Now the radio. Hold V, point at a patrol and let go of V. Then click BACK TO POST.", () => radioOrdersSent > 0));
                    s.Add(Explain("That's the radio: hold V to open it, point, click. Orders use the battery, so don't spam them.\n\nEsc pauses the game; Backspace skips a step.\n\nEnter: finish"));
                    break;

                case TutorialId.Exits:
                    s.Add(Explain("The board on the desk controls the exits. A green lamp means open, red means shut. Exits stay shut until there's a reason to open them.\n\nEnter: next"));
                    s.Add(Do("Open an exit: click the red cover of a switch on the board to lift it, then click the switch.", () => gatesOpened > 0));
                    s.Add(Explain("Open. In an emergency, open the exits away from the danger first, then the rest. A gate crew has to be free to open one.\n\nEnter: finish"));
                    break;

                case TutorialId.Fire:
                {
                    int site = FireSiteIn(busiest);
                    var fire = new FireIncident(rng, site) { startTime = 6f };
                    if (site >= 0) { fire.siteName = venue.fireSites[site].name; fire.region = venue.fireSites[site].region; }
                    schedule.Add(fire);
                    s.Add(Do("Something's smouldering in the crowd. Watch the video wall: it switches to the zone that needs you.", () => incidentStarted));
                    s.Add(Do("FIRE! First get the exits open: on the board, lift the covers and open at least two switches.", () => gatesOpened >= 2));
                    s.Add(Do($"Now tell the zone to leave. Hold V, pick the patrol of the burning zone, then EVACUATE in the direction away from the fire.",
                        () => units.Exists(u => u.orderDoor >= 0)));
                    s.Add(Do("People are heading for the exits. Watch them go: get 60 people out.", () => sim.SafeCount >= Mathf.Min(60, sim.count / 4)));
                    s.Add(Explain("That's an evacuation: exits open, zone orders, then keep the queues moving. Patrols near the crowd calm people down.\n\nEnter: finish"));
                    break;
                }

                case TutorialId.BlockedExit:
                {
                    t.door = OpenDoorNear(busiest);
                    if (t.door != null) schedule.Add(new BlockDoorIncident(venue, t.door, "Delivery truck") { startTime = 3f });
                    string name = t.door?.name ?? "an exit";
                    s.Add(Do($"Watch {name}...", () => t.door == null || t.door.blocked));
                    s.Add(Do($"A delivery truck is parked across {name}. Nobody can use it. Hold V, pick a patrol, then CLEAR EXIT and choose {name}.",
                        () => t.door == null || units.Exists(u => u.clearingDoor >= 0) || !t.door.blocked));
                    s.Add(Do("The patrol walks there and moves the truck (8 s, faster with two). Wait until the exit is clear.", () => t.door == null || !t.door.blocked));
                    s.Add(Explain("Cleared. Blocked exits show on the board and on the minimap; any patrol or officer can clear them.\n\nEnter: finish"));
                    break;
                }

                case TutorialId.Drunk:
                    MakeDrunks(3);
                    s.Add(Explain("A few fans have had too much. Drunk people don't leave on their own, even in an evacuation: someone has to walk them out.\n\nEnter: next"));
                    s.Add(Do("Hold V, pick a patrol, then ESCORT DRUNK. It goes to the nearest one.", () => units.Exists(u => u.escortPhase != EscortPhase.None),
                        () => t.startCount = sim.DrunkInsideCount));   // counted by now (the simulation has run a few steps)
                    s.Add(Do("The patrol takes the fan to an exit. Wait until they're out.", () => sim.DrunkInsideCount < t.startCount));
                    s.Add(Explain("Out. Every drunk fan left inside at the end costs you, so send patrols while it's calm.\n\nEnter: finish"));
                    break;

                case TutorialId.LostChild:
                    t.task = AddTutorialTask(CameraTaskKind.LostChild, busiest);
                    s.Add(Do($"A parent reports a lost child in {zone}...", () => t.task.state != CameraTaskState.Waiting));
                    s.Add(Do($"The child is small and wears a red shirt. Look at the {code} monitor, press E, find them (drag with the right button, scroll to zoom) and click on them.",
                        () => t.task.state != CameraTaskState.Open));
                    s.Add(Do("Found: green ring. Leave the camera (E), hold V and choose CHILD FOUND to report them to the info point.", () => t.task.state == CameraTaskState.Solved));
                    s.Add(Explain("Done. You can also send a patrol with PICK UP CHILD to walk them over. Find the child within 90 s for a bonus.\n\nEnter: finish"));
                    break;

                case TutorialId.Fight:
                    t.task = AddTutorialTask(CameraTaskKind.Fight, busiest);
                    s.Add(Do($"Reports of a fight in {zone}...", () => t.task.state != CameraTaskState.Waiting));
                    s.Add(Do($"Take the {code} camera (E) and zoom in (scroll): an orange ring shows where. Click on it.",
                        () => t.task.state != CameraTaskState.Open));
                    s.Add(Do("Spotted. Leave the camera (E), hold V, pick a patrol and choose BREAK UP FIGHT. You have 60 s.",
                        () => t.task.state is CameraTaskState.Assigned or CameraTaskState.Solved));
                    s.Add(Do("The patrol is on the way. It calms them down when it gets there.", () => t.task.state == CameraTaskState.Solved));
                    s.Add(Explain("Broken up. A fight left alone spreads panic. Mosh pits and crowd surfers in the evening work the same way.\n\nEnter: finish"));
                    break;

                case TutorialId.Injured:
                    InjureSome(busiest, 3);
                    s.Add(Explain("Three people got hurt in the crush. Crosses mark the injured: green (just hurt), then yellow, red, and flashing red when critical after 90 s.\n\nEnter: next"));
                    s.Add(Do("Hold V, pick a patrol, then TREAT INJURED. It goes to the worst one and uses a kit.", () => treatedCount > 0));
                    s.Add(Do("Treated people turn white: they need a hospital. Hold V, choose AMBULANCE and an open exit.", () => ambulances.Count > 0 || carriedCount > 0));
                    s.Add(Do("The ambulance arrives in 15 s and blocks that exit while it loads. Wait until it takes someone.", () => carriedCount > 0));
                    s.Add(Explain("On its way to hospital. Treat more people while it waits there: it takes up to 3. You only have a few kits and two ambulances.\n\nEnter: finish"));
                    break;

                case TutorialId.Police:
                    s.Add(Explain("The police wait outside the venue until you call them. Officers calm a whole area with their megaphones.\n\nEnter: next"));
                    s.Add(Do($"Hold V, choose CALL POLICE and send them to {code}.", () => policeCallsUsed > 0 || policeBackups > 0));
                    s.Add(Do("They come in through the main entrance (15-25 s) and stay 60 s.", () => units.Exists(u => u.duty == PoliceDuty.OnScene)));
                    s.Add(Explain("On scene. Calls are limited: don't send them to an empty zone (that's a wasted call). Extra backup costs budget.\n\nEnter: finish"));
                    break;

                case TutorialId.Battery:
                    radioBattery?.Set(radioBattery.max * 0.12f);
                    s.Add(Explain("Your walkie-talkie runs on a battery: every order costs a bit. Below 25 % orders come late or get lost; flat, the radio is dead.\n\nEnter: next"));
                    s.Add(Do("Yours is almost flat. Look at the charger on the desk and press E to put the radio on it.", () => RadioDocked));
                    s.Add(Do("Charging (2 % a second; not during a power cut). Wait until it's over 50 %.", () => radioBattery == null || radioBattery.Fraction >= 0.5f));
                    s.Add(Do("Take it back: look at the charger and press E.", () => !RadioDocked));
                    s.Add(Explain("Ready again. There are also spare batteries on the shelf at the back of the room (stand up with C, E on the shelf).\n\nEnter: finish"));
                    break;

                case TutorialId.Stamina:
                    t.unit = units.Find(u => u.role == Role.Patrolman);
                    if (t.unit != null) t.unit.stamina = 18f;
                    string who = t.unit != null ? Callsign(t.unit) : "a patrol";
                    s.Add(Explain($"Patrols get tired. {who} is worn out: it walks slower, calms a smaller area and blinks on the minimap. At 0 % it stops taking orders.\n\nEnter: next"));
                    s.Add(Do($"Hold V, pick {who} and choose TAKE A BREAK.", () => t.unit == null || t.unit.onBreak));
                    s.Add(Do("It walks to a quiet spot and rests for 20 s. Wait until it's back on duty.", () => t.unit == null || (!t.unit.onBreak && t.unit.stamina >= 99f)));
                    s.Add(Explain("Fresh again. Send tired patrols on breaks while things are calm, not in the middle of an evacuation.\n\nEnter: finish"));
                    break;

                case TutorialId.Power:
                    tutorialPower = true;
                    powerCycle?.ScheduleIn(5f);
                    s.Add(Do("During emergencies the room's breaker can trip. Watch the lights...", () => controlRoom.PowerOut));
                    s.Add(Do("POWER OUT: the cameras are dead (the radio still works). Press C to get up from the chair.", () => controlRoom.OnFoot));
                    s.Add(Do("Walk (WASD) to the door at the back, press E to open it, then hold E at the breaker panel outside.", () => !controlRoom.PowerOut));
                    s.Add(Do("Power's back. Walk back to the desk and press C to sit down.", () => !controlRoom.OnFoot));
                    s.Add(Explain("Back in business. Out of the chair you can't see the cameras, so be quick.\n\nEnter: finish", () => tutorialPower = false));
                    break;

                case TutorialId.Reports:
                {
                    int site = FireSiteIn(busiest);
                    if (site >= 0)
                        schedule.Add(new FireIncident(rng, site) { startTime = 22f, siteName = venue.fireSites[site].name, region = venue.fireSites[site].region });
                    s.Add(Do("Before things go wrong, staff often radio in what they've seen. Wait for a report...", () => fieldReports.Count > 0 || site < 0));
                    s.Add(Do("A FIELD RADIO card (top left). Press J to see the spot on camera.", () => fieldReports.Count == 0 || fieldReports[0].observed));
                    s.Add(Do("Press K to send the nearest patrol to check it.", () => fieldReports.Count == 0 || fieldReports[0].officer >= 0 || fieldReports[0].resolved));
                    s.Add(Explain("The patrol confirms it on the spot, and you can order the zone out before the fire spreads. N switches between reports.\n\nEnter: finish"));
                    break;
                }
            }
        }

        // ---------------------------------------------------------------- Helpers for the set-ups

        int BusiestRegion()
        {
            if (venue.regions.Count == 0) return -1;
            var counts = new int[venue.regions.Count];
            for (int i = 0; i < sim.count; i++)
            {
                if (sim.state[i] != AgentState.Active) continue;
                int r = venue.regionOf[FestivalVenue.CellAt(sim.position[i])];
                if (r >= 0) counts[r]++;
            }
            int best = 0;
            for (int r = 1; r < counts.Length; r++) if (counts[r] > counts[best]) best = r;
            return best;
        }

        int FireSiteIn(int region)
        {
            if (venue.fireSites.Count == 0) return -1;
            int index = venue.fireSites.FindIndex(f => f.region == region);
            return index >= 0 ? index : 0;
        }

        Door OpenDoorNear(int region)
        {
            Door best = null;
            float bestSq = float.MaxValue;
            var centre = region >= 0 ? venue.regions[region].Center : new Vector2(W * 0.5f, H * 0.5f);
            foreach (var d in venue.doors)
            {
                if (!d.IsOpen) continue;
                float sq = (d.Center - centre).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; best = d; }
            }
            return best ?? (venue.doors.Count > 0 ? venue.doors[0] : null);
        }

        void MakeDrunks(int atLeast)
        {
            int have = 0;
            for (int i = 0; i < sim.count; i++) if (sim.drunk[i] && sim.state[i] == AgentState.Active) have++;
            for (int i = 0; i < sim.count && have < atLeast; i++)
            {
                if (sim.drunk[i] || sim.child[i] || sim.state[i] != AgentState.Active) continue;
                sim.drunk[i] = true;
                have++;
            }
        }

        void InjureSome(int region, int n)
        {
            for (int i = 0; i < sim.count && n > 0; i++)
            {
                if (sim.state[i] != AgentState.Active || sim.drunk[i] || sim.child[i]) continue;
                if (region >= 0 && venue.regionOf[FestivalVenue.CellAt(sim.position[i])] != region) continue;
                sim.InjureByCrush(i);
                n--;
            }
        }

        CameraTask AddTutorialTask(CameraTaskKind kind, int region)
        {
            var task = new CameraTask { kind = kind, region = Mathf.Max(0, region), startAt = taskClock + 3f };
            cameraTasks.Add(task);
            return task;
        }

        Vector3 PtzPose()
        {
            var feed = controlRoom.FocusedFeed();
            return feed == null ? Vector3.zero : new Vector3(feed.pan, feed.pitch, feed.fov);
        }

        bool PtzMoved(TutorialRun t)
        {
            if (!controlRoom.Focused) return false;
            var now = PtzPose();
            if (t.ptzStart == Vector3.zero) { t.ptzStart = now; return false; }
            return Mathf.Abs(now.x - t.ptzStart.x) + Mathf.Abs(now.y - t.ptzStart.y) + Mathf.Abs(now.z - t.ptzStart.z) > 4f;
        }

        // ================================================================ The instructor bubble

        void DrawTutorialBubble()
        {
            if (tutorial == null || phase != Phase.Live || pauseMenu) return;
            string text;
            string footer;
            if (tutorial.failure != null)
            {
                text = tutorial.failure + "\n\nLet's try that again.";
                footer = "Enter: start again   ·   Esc: pause / leave";
            }
            else if (tutorial.complete)
            {
                text = $"Scenario complete: {tutorial.title}.\n\nYou're ready for this in a real show.";
                footer = "Enter: back to the tutorials";
            }
            else
            {
                var step = tutorial.steps[tutorial.step];
                text = step.text;
                footer = step.done == null ? "Enter: next   ·   Esc: pause / leave" : "Backspace: skip step   ·   Esc: pause / leave";
            }

            float width = Mathf.Min(460f, vw - 24f);
            float avatar = 58f;
            float textWidth = width - avatar - 40f;
            float textHeight = labelStyle.CalcHeight(new GUIContent(text), textWidth);
            float height = Mathf.Max(avatar + 20f, 30f + textHeight + 34f);
            var rect = new Rect(12f, vh - height - 18f, width, height);

            // Shadow, paper, ink outline; a yellow "CONTROL" badge as the instructor's face, with a tail towards the text.
            Fill(new Rect(rect.x + 4f, rect.y + 5f, rect.width, rect.height), new Color(0f, 0f, 0f, 0.25f));
            Frame(rect, PaperLight, Ink);
            var face = new Rect(rect.x + 12f, rect.y + 12f, avatar, avatar);
            Frame(face, Yellow, Ink);
            Label(new Rect(face.x, face.y + 8f, face.width, 22f), "CTRL", orderTitleStyle, Ink);
            Label(new Rect(face.x, face.y + 30f, face.width, 18f), "coach", orderSubStyle, Ink);
            Fill(new Rect(face.xMax, face.y + 22f, 10f, 12f), Yellow);

            float x = face.xMax + 18f;
            int total = tutorial.steps.Count;
            int shown = Mathf.Min(tutorial.step + 1, total);
            GUI.Label(new Rect(x, rect.y + 8f, textWidth, 20f), $"TUTORIAL  /  {tutorial.title}  /  {(tutorial.complete ? "DONE" : $"STEP {shown} OF {total}")}", headerStyle);
            for (int i = 0; i < total; i++)
                Fill(new Rect(x + i * 14f, rect.y + 30f, 10f, 4f), i < tutorial.step || tutorial.complete ? ExitGreen : i == tutorial.step ? Yellow : new Color(Ink.r, Ink.g, Ink.b, 0.25f));
            GUI.Label(new Rect(x, rect.y + 40f, textWidth, textHeight), text, labelStyle);
            GUI.Label(new Rect(x, rect.yMax - 24f, textWidth, 20f), footer, mutedStyle);
        }

        // ================================================================ Start menu: TUTORIAL page

        void DrawTutorialMenu()
        {
            GUI.Label(new Rect(48, 100, 1450, 84), "TUTORIAL", menuTitleStyle);
            GUI.Label(new Rect(51, 184, 1450, 35), "Short practice runs in the control room, one situation each. A coach tells you what to do.", menuBodyStyle);
            for (int i = 0; i < TutorialList.Length; i++)
            {
                var info = TutorialList[i];
                int column = i % 4, row = i / 4;
                var card = new Rect(48 + column * 376, 236 + row * 142, 356, 128);
                bool hovered = card.Contains(Event.current.mousePosition);
                bool done = PlayerPrefs.GetInt(TutorialPref(info.id), 0) == 1;
                DrawMenuDossier(card, hovered);
                GUI.Label(new Rect(card.x + 18, card.y + 14, 80, 30), $"{i + 1:00}", menuEyebrowStyle);
                if (done)
                {
                    MenuFill(new Rect(card.xMax - 92, card.y + 14, 76, 26), MenuInk);
                    GUI.Label(new Rect(card.xMax - 92, card.y + 14, 76, 26), "DONE", menuWhiteButtonStyle);
                }
                GUI.Label(new Rect(card.x + 18, card.y + 44, 320, 32), info.title, menuEyebrowStyle);
                GUI.Label(new Rect(card.x + 18, card.y + 78, 320, 46), info.summary, menuSmallStyle);
                var id = info.id;
                if (MenuButtonSound(card, hovered, GUI.Button(card, GUIContent.none, GUIStyle.none), MenuStartSound))
                    deferred.Add(() => StartTutorialFromMenu(id));
            }
            DrawMenuBackButton();
            GUI.Label(new Rect(315, 843, 1100, 40), "In a scenario: Enter goes on, Backspace skips a step, Esc pauses (restart or leave).", menuSmallStyle);
        }
    }
}
