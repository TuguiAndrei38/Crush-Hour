using UnityEngine;
using UnityEngine.InputSystem;

namespace CrushHour
{
    /// <summary>
    /// The pause menu once the show has started: Esc (with nobody selected) or the MENU button in the top strip pauses
    /// the round and offers RESUME, RESTART LEVEL and MAIN MENU. Before the show, Esc still goes straight to the start menu.
    /// Leaving for the main menu abandons the round (not scored), like "select new level" on the debrief.
    /// </summary>
    public partial class CrushHourGame
    {
        bool pauseMenu;

        void OpenPauseMenu()
        {
            if (phase != Phase.Live) return;
            pauseMenu = true;
            paused = true;
            selectedUnit = -1;
            CancelDrag();
            PlayUi("Sfx/ui_open", 0.4f);
        }

        void ClosePauseMenu()
        {
            pauseMenu = false;
            paused = false;
        }

        void RestartFromPauseMenu()
        {
            pauseMenu = false;
            RetryCurrentLevel();
        }

        void MainMenuFromPauseMenu()
        {
            pauseMenu = false;
            NewGame(playArrivals: false);   // drop the round in progress before the menu's background crowd runs
            OpenMenu();
        }

        /// <summary>From HandleKeyboard while the pause menu is open: Esc / Space resume, R restarts. Returns true (keys taken).</summary>
        bool PauseMenuKeys(Keyboard keyboard)
        {
            if (!pauseMenu) return false;
            if (phase != Phase.Live) { pauseMenu = false; return false; }
            if (keyboard.escapeKey.wasPressedThisFrame || keyboard.spaceKey.wasPressedThisFrame) ClosePauseMenu();
            else if (keyboard.rKey.wasPressedThisFrame) RestartFromPauseMenu();
            else if (keyboard.mKey.wasPressedThisFrame) MainMenuFromPauseMenu();
            return true;
        }

        void DrawPauseMenu()
        {
            var rect = Panel(BriefingCardRect(520f, 400f));
            Tab(rect.x, rect.y, "II — PAUSED", Yellow, Ink, Ink);
            float x = rect.x + 28, w = rect.width - 56, y = rect.y + 44;
            GUI.Label(new Rect(x, y, w, 40), "SHOW ON HOLD", titleStyle);
            y += 44;
            GUI.Label(new Rect(x, y, w, 50), $"{MapTitle} · {DifficultyLabel}. The crowd waits while you're here.", mutedStyle);
            y += 62;
            Fill(new Rect(x, y, w, 1f), MenuRule);
            y += 14;
            if (GUI.Button(new Rect(x, y, w, 48f), "RESUME  [ESC]", goodButtonStyle)) deferred.Add(ClosePauseMenu);
            y += 58;
            if (GUI.Button(new Rect(x, y, w, 44f), "RESTART LEVEL  [R]", navyButtonStyle)) deferred.Add(RestartFromPauseMenu);
            y += 54;
            if (GUI.Button(new Rect(x, y, w, 44f), "MAIN MENU  [M]", navyButtonStyle)) deferred.Add(MainMenuFromPauseMenu);
            y += 54;
            GUI.Label(new Rect(x, y, w, 30), "Restarting or leaving ends this round without a score.", mutedStyle);
        }
    }
}
