using UnityEngine;

namespace CrushHour
{
    public partial class CrushHourGame
    {
        GUIStyle tutorialBody, tutorialCaption;

        void DrawTutorial()
        {
            tutorialBody ??= Txt(fontBody, 19, Ink, wrap: true);
            tutorialCaption ??= Txt(fontBold, 16, Paper, TextAnchor.MiddleCenter);
            if (radioStage != RadioStage.Closed)
            {
                DrawTutorialRadioHint();
                return;
            }

            var (title, hint) = TutorialInstruction();
            int step = (int)tutorialStep - (InControlRoom ? 0 : 1);
            int total = InControlRoom && powerOutagesEnabled ? (int)TutorialStep.Return : (int)TutorialStep.Escort;
            if (!InControlRoom) total--;
            float width = Mathf.Min(410f, vw * 0.46f);
            float body = tutorialBody.CalcHeight(new GUIContent(hint), width - 36f);
            float top = InControlRoom && !controlRoomTopBar ? 18f : TopBarHeight + 16f;
            var rect = Panel(new Rect(vw - width - 18f, top, width, body + 102f));
            Fill(new Rect(rect.x, rect.y, width, 30f), Ink);
            DrawSlab(new Rect(rect.x, rect.y, 177f, 30f), Yellow);
            Label(new Rect(rect.x, rect.y, 165f, 30f), $"TUTORIAL   /   {step:00} OF {total:00}", tutorialCaption, Ink);
            string back = InControlRoom && controlRoom.Focused ? "E   LEAVE SCREEN" : "ESC   EXIT DRILL";
            GUI.Label(new Rect(rect.xMax - 141f, rect.y, 141f, 30f), back, tutorialCaption);
            GUI.Label(new Rect(rect.x + 16f, rect.y + 35f, width - 32f, 40f), title, titleStyle);
            GUI.Label(new Rect(rect.x + 16f, rect.y + 75f, width - 36f, body), hint, tutorialBody);
            float segment = (width - 32f) / total;
            for (int i = 0; i < total; i++)
                Fill(new Rect(rect.x + 16f + i * segment, rect.yMax - 14f, segment - 3f, 5f),
                    i < step - 1 ? Ink : i == step - 1 ? Red : MenuRule);
            if (InControlRoom && !paused) DrawTutorialWaypoint();
        }

        (string title, string hint) TutorialInstruction()
        {
            if (paused) return ("DRILL PAUSED", "Press Space to resume or R to restart the tutorial.");
            if (InControlRoom && controlRoom.OnFoot && tutorialStep < TutorialStep.Breaker)
                return ("RETURN TO THE DESK", "Walk to your chair with WASD and press C to sit down.");
            if (InControlRoom && !TutorialMapFocused && tutorialStep <= TutorialStep.Gate)
                return ("FOCUS THE MAP", controlRoom.Focused
                    ? "Press E to leave this camera. Look down at the colored map in the middle of the desk and press E again."
                    : "Look down with the mouse. Aim the crosshair at the colored map in the middle of the desk and press E.");
            if (InControlRoom && tutorialStep is TutorialStep.Evacuate or TutorialStep.Escort)
            {
                if (controlRoom.Focused)
                    return ("RETURN TO THE RADIO", "Press E to leave the screen. The radio works in free look.");
                if (RadioDocked)
                    return ("PICK UP THE RADIO", "Aim at the charger to the right of the switchboard and press E.");
            }

            switch (tutorialStep)
            {
                case TutorialStep.Barrier:
                    return ("PLACE A BARRIER", tool == Tool.Barrier
                        ? "Click open ground near the center of the map, or drag to place up to four sections. Leave the exits clear."
                        : "Barriers steer people away from hazards. Press 2 to select the barrier tool.");
                case TutorialStep.Gate:
                    if (venue.gates.Exists(g => g.open))
                        return ("GATE OPENING", "Watch the exit turn green. Each open gate uses one of your gate crews.");
                    return ("OPEN AN EXIT", InControlRoom
                        ? "Click the marked gate or any red square along the fence. Each open gate needs one crew."
                        : "Click a closed gate on the fence. Each open gate needs one crew.");
                case TutorialStep.Start:
                    return ("START THE SHOW", $"Gate open. You have {FreeGateCrews} crews left. Press Enter to start the drill. Space pauses the action.");
                case TutorialStep.Investigate:
                    return ("CHECK THE SMOKE", tutorialReport.officer >= 0
                        ? "An officer is investigating. Watch the field report, or press J to check the camera yourself."
                        : "A field report just came in. Press J to inspect the Food Court, or K to send an officer to confirm the smoke.");
                case TutorialStep.Evacuate:
                    return ("EVACUATE A ZONE", InControlRoom
                        ? "Smoke confirmed. Hold V, point at a PATROL and release V. Click an EVACUATE direction to send people to the exit shown."
                        : "Select a patrol from the team list, then press an arrow key to direct its zone to an open exit.");
                case TutorialStep.Escort:
                    Unit escort = units.Find(u => u.escortPhase is EscortPhase.Fetching or EscortPhase.Escorting);
                    if (escort != null)
                        return ("ESCORT IN PROGRESS", $"{escort.Name} is {UnitStatus(escort).ToLowerInvariant()} a fan. Wait for them to reach safety. Tab changes the game speed.");
                    return ("ESCORT A FAN", InControlRoom
                        ? "Drunk fans ignore evacuation orders. Hold V, point at a patrol, release V and click ESCORT DRUNK."
                        : "Drunk fans ignore evacuation orders. Select a patrol and press F to escort one out.");
                case TutorialStep.Breaker:
                    if (!controlRoom.OnFoot)
                        return ("RESTORE POWER", "Your fan is safe. A breaker has tripped. Press C to stand, then turn around and find the service door.");
                    if (!controlRoom.OnBalcony)
                        return ("SERVICE ACCESS", controlRoom.ServiceDoorOpen
                            ? "Walk through the open door with WASD. The electrical panel is straight ahead."
                            : "Use WASD to walk to the door beside the window. Aim at it and press E to open it.");
                    return ("RESET THE BREAKER", "Move close to the MAIN POWER panel. Aim at the switch and hold E until the lights come back on.");
                case TutorialStep.Return:
                    if (controlRoom.OnBalcony && !controlRoom.ServiceDoorOpen)
                        return ("OPEN THE DOOR", "Power restored. Aim at the service door and press E to open it again.");
                    return ("BACK TO THE DESK", "Power restored. Walk back through the door to your chair and press C to sit down.");
                default:
                    return ("MAP IN FOCUS", "You can now use the cursor to control the venue.");
            }
        }

        void DrawTutorialRadioHint()
        {
            string text = radioStage switch
            {
                RadioStage.Target => "Point at a PATROL and release V",
                RadioStage.Command when tutorialStep == TutorialStep.Evacuate && SelectedPatrol() != null =>
                    "Click an EVACUATE direction. The exit is listed below it.",
                RadioStage.Command when tutorialStep == TutorialStep.Escort => "Click ESCORT DRUNK to send this unit",
                _ => "Right-click to close the radio and return to the drill"
            };
            float width = Mathf.Min(vw - 24f, TextWidth(text, tutorialCaption) + 52f);
            var rect = new Rect((vw - width) * 0.5f, 10f, width, 32f);
            DrawSlab(rect, Yellow);
            Label(rect, text, tutorialCaption, Ink);
        }

        void DrawTutorialWaypoint()
        {
            if (controlRoom.Focused)
            {
                if (TutorialMapFocused && tutorialStep == TutorialStep.Gate && !venue.gates.Exists(g => g.open))
                {
                    // Follow the picture during the focus movement and at any screen aspect ratio.
                    var screen = controlRoom.FocusedScreen;
                    var gate = venue.gates[0];
                    var center = gate.rect.center;
                    var uv = screen.source.WorldToViewportPoint(new Vector3(center.x, 0f, center.y));
                    var point = screen.center + screen.right * ((uv.x - 0.5f) * screen.width)
                                              + screen.up * ((uv.y - 0.5f) * screen.height);
                    TutorialTarget(point, "OPEN GATE");
                }
                return;
            }
            if (controlRoom.OnFoot && tutorialStep != TutorialStep.Breaker)
                TutorialTarget(controlRoom.OnBalcony ? controlRoom.ServiceDoorPosition : controlRoom.SeatPosition,
                    controlRoom.OnBalcony ? "SERVICE DOOR" : "CHAIR");
            else if (tutorialStep == TutorialStep.Breaker)
                TutorialTarget(controlRoom.OnBalcony ? controlRoom.BreakerPosition : controlRoom.ServiceDoorPosition,
                    controlRoom.OnBalcony ? "MAIN POWER" : "SERVICE DOOR");
            else if (tutorialStep <= TutorialStep.Gate && controlRoom.MinimapSurface is { } map)
                TutorialTarget(map.center, "VENUE MAP");
        }

        void TutorialTarget(Vector3 target, string name)
        {
            bool ahead = ScreenPoint(target, out Vector2 p);
            if (!ahead)
            {
                bool right = cam.transform.InverseTransformPoint(target).x > 0f;
                p = new Vector2(right ? vw : 0f, vh * 0.5f);
            }
            if (p.x < 70f) name = "<  " + name;
            else if (p.x > vw - 70f) name += "  >";
            else if (p.y > vh - 84f) name = "LOOK DOWN";
            else if (p.y < 30f) name = "LOOK UP";
            float width = TextWidth(name, tutorialCaption) + 36f;
            float x = Mathf.Clamp(p.x, width * 0.5f + 12f, vw - width * 0.5f - 12f);
            float y = Mathf.Clamp(p.y - 52f, 12f, vh - 124f);
            var tag = new Rect(x - width * 0.5f, y, width, 28f);
            Frame(tag, Yellow, Ink);
            Label(tag, name, tutorialCaption, Ink);
            if (ahead && Mathf.Abs(y + 52f - p.y) < 1f && Mathf.Abs(p.x - x) < 1f)
            {
                Frame(new Rect(p.x - 12f, p.y - 12f, 24f, 24f), Color.clear, Ink);
                Frame(new Rect(p.x - 10f, p.y - 10f, 20f, 20f), Color.clear, Yellow);
            }
        }

        void DrawTutorialComplete()
        {
            EnsureMenuStyles();
            Fill(new Rect(0f, 0f, vw, vh), new Color(0.03f, 0.05f, 0.09f, 0.65f));
            float width = Mathf.Min(620f, vw - 32f);
            var rect = Panel(new Rect((vw - width) * 0.5f, (vh - 286f) * 0.5f, width, 286f));
            Tab(rect.x, rect.y, "TUTORIAL COMPLETE", Yellow, Ink, Ink);
            GUI.Label(new Rect(rect.x + 28f, rect.y + 44f, width - 56f, 52f), "ALL VENUES UNLOCKED", menuCardTitleStyle);
            GUI.Label(new Rect(rect.x + 28f, rect.y + 104f, width - 56f, 78f),
                "Choose a venue and difficulty for your next shift. Each difficulty has three stars to earn.", menuBodyStyle);
            if (OperationsButton(new Rect(rect.x + 28f, rect.yMax - 88f, width - 56f, 58f), "SELECT A SCENARIO  >", true))
                deferred.Add(LeaveTutorial);
        }
    }
}
