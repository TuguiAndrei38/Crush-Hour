using UnityEngine;
using UnityEngine.InputSystem;

namespace CrushHour
{
    public partial class CrushHourGame
    {
        enum TutorialStep { None, Focus, Barrier, Gate, Start, Investigate, Evacuate, Escort, Breaker, Return, Complete }
        const int TutorialSeed = 317, TutorialCrowdSize = 240, TutorialBarrierLimit = 4;
        TutorialStep tutorialStep;
        bool TutorialActive => tutorialStep != TutorialStep.None;
        (VenueMap map, Difficulty difficulty, int timeOfDay) beforeTutorial;
        FieldReport tutorialReport;
        bool TutorialMapFocused => InControlRoom && controlRoom.FocusedScreen?.kind == ControlRoom.ScreenKind.Minimap;
        bool TutorialGateOpen => venue.gates.Exists(g => g.open && g.Passable);

        void BeginTutorial()
        {
            if (!TutorialActive) beforeTutorial = (selectedMap, difficulty, timeOfDayChoice);
            selectedMap = VenueMap.SummerFestival;
            difficulty = Difficulty.Easy;
            timeOfDayChoice = 1;
            tutorialStep = InControlRoom ? TutorialStep.Focus : TutorialStep.Barrier;
            tutorialReport = null;
            welcomeDismissed = true;
            speedIndex = 0;
            CloseRadio();
            NewGame(playArrivals: false);
        }

        void LeaveTutorial()
        {
            if (!TutorialActive) return;
            tutorialStep = TutorialStep.None;
            tutorialReport = null;
            (selectedMap, difficulty, timeOfDayChoice) = beforeTutorial;
            CloseRadio();
            StartSession(Launch.Menu);
            menuPage = MenuPage.Maps;
        }

        bool HandleTutorialKeys(Keyboard keyboard)
        {
            bool focused = InControlRoom && controlRoom.Focused;
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                // Esc backs out of a screen or radio wheel first.
                if (!focused && !radioTookEscape) LeaveTutorial();
                return true;
            }
            if (tutorialStep == TutorialStep.Complete)
            {
                if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
                    LeaveTutorial();
                return true;
            }
            if (!focused && keyboard.rKey.wasPressedThisFrame)
            {
                BeginTutorial();
                return true;
            }
            return false;
        }

        void StartTutorialShow()
        {
            if (tutorialStep != TutorialStep.Start || paused || !TutorialGateOpen) return;
            phase = Phase.Live;
            tutorialStep = TutorialStep.Investigate;
            if (InControlRoom) controlRoom.ExitFocus();

            // Unscheduled smoke lets the player investigate at their own pace. It can't ignite
            // and auto-confirm the report while the player is learning the controls.
            var site = venue.fireSites[0];
            var smoke = new FireIncident(site.cell, site.name, site.region);
            warningMarkers.Add((smoke, site.cell));
            tutorialReport = OpenReport(smoke, site.cell, $"Smoke spotted at {site.name}. Can you confirm?");
        }

        void BeginTutorialEvacuation()
        {
            tutorialStep = TutorialStep.Escort;
            incidentStarted = true;
            incidentAnnouncement = "Evacuation drill! Follow the patrols to an open exit.";
            evacuationTime = 0f;
            Log("Drill in progress. Drunk fans need a personal escort.", Severity.Warning);
        }

        void UpdateTutorial()
        {
            switch (tutorialStep)
            {
                case TutorialStep.Focus when TutorialMapFocused:
                    tutorialStep = TutorialStep.Barrier;
                    break;
                case TutorialStep.Barrier when barriersUsed > 0:
                    SetTool(Tool.Command);
                    tutorialStep = TutorialStep.Gate;
                    break;
                case TutorialStep.Gate when TutorialGateOpen:
                    tutorialStep = TutorialStep.Start;
                    break;
                case TutorialStep.Start when !TutorialGateOpen:
                    tutorialStep = TutorialStep.Gate;
                    break;
                case TutorialStep.Investigate when tutorialReport.resolved:
                    tutorialStep = TutorialStep.Evacuate;
                    break;
                case TutorialStep.Escort:
                    // Fetching can be cancelled or rerouted. Count the rescue at the exit.
                    for (int i = 0; i < sim.count; i++)
                    {
                        if (!sim.drunk[i] || sim.state[i] != AgentState.Safe) continue;
                        if (!InControlRoom || !powerOutagesEnabled) { CompleteTutorial(); return; }
                        tutorialStep = TutorialStep.Breaker;
                        speedIndex = 0;
                        CloseRadio();
                        CancelDrag();
                        controlRoom.ExitFocus();
                        controlRoom.SetPowerOut(true);
                        Log("Fan safe. Simulated power failure at the desk.", Severity.Warning);
                        break;
                    }
                    break;
                case TutorialStep.Return when !controlRoom.OnFoot:
                    CompleteTutorial();
                    break;
            }
        }

        void CompleteTutorial()
        {
            tutorialStep = TutorialStep.Complete;
            phase = Phase.Results;
            CloseRadio();
            CancelDrag();
            FinishControlRoomPower();
            MapProgress.CompleteTutorial();
        }
    }
}
