using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 10: the career (<see cref="Career"/>, saved as career.json). Every finished round is recorded with its result
    /// (<see cref="RecordCareerRound"/>, from EndGame); rounds left from the pause menu count as abandoned; time in Planning
    /// and Live adds up. The start menu has a CAREER page (totals, best stars and score per map and difficulty, the last
    /// rounds) and the debrief says when a round beats the best score.
    /// </summary>
    public partial class CrushHourGame
    {
        bool careerNewScore, careerNewStars, careerHadScore;
        int careerPreviousBest;
        float careerClock, careerResetArmedUntil = -1f;

        /// <summary>Every frame: time spent playing (Planning and Live, not paused).</summary>
        void TickCareerClock()
        {
            if ((phase == Phase.Planning || phase == Phase.Live) && !paused && !InTutorial) careerClock += Time.unscaledDeltaTime;
        }

        void FlushCareerClock()
        {
            Career.AddPlayTime(careerClock);
            careerClock = 0f;
        }

        /// <summary>EndGame: the finished round goes into the career (record, totals, history).</summary>
        void RecordCareerRound()
        {
            FlushCareerClock();
            var round = new CareerRound
            {
                score = finalScore,
                stars = stars,
                people = sim.count,
                safe = finalSafe,
                injured = finalInjured,
                trapped = finalTrapped,
                drunkLeft = finalDrunkInside,
                panicAttacks = finalAttacks,
                budgetLeft = BudgetOn ? budget : 0,
                time = evacuationTime,
                result = resultTitle,
            };
            (careerNewScore, careerNewStars, careerPreviousBest, careerHadScore) = Career.RecordRound(selectedMap, difficultySettings.difficulty, round);
            RoundSave.Delete(); // the saved round (if any) is over
        }

        /// <summary>Restart / main menu from the pause menu: the round counts as abandoned.</summary>
        void RecordCareerAbandon()
        {
            if (phase != Phase.Live || InTutorial) return;
            FlushCareerClock();
            Career.RecordAbandoned();
        }

        void OnApplicationQuit()
        {
            if (phase == Phase.Live) TrySaveRound(autosave: true); // pick it up again with CONTINUE
            FlushCareerClock();
            Career.Save();
        }

        /// <summary>The debrief line under the stars: the best score so far, or that this round beat it.</summary>
        string CareerResultLine
        {
            get
            {
                string best = $"BEST {MapProgress.GetStars(selectedMap, difficultySettings.difficulty)}/3";
                if (careerNewScore && careerHadScore) return $"{MapTitle.ToUpperInvariant()}  |  {stars}/3 STARS  |  NEW BEST SCORE (was {careerPreviousBest:N0})";
                if (careerNewScore) return $"{MapTitle.ToUpperInvariant()}  |  {stars}/3 STARS  |  FIRST RESULT ON {DifficultyShort(difficultySettings.difficulty)}";
                return $"{MapTitle.ToUpperInvariant()}  |  {stars}/3 STARS  |  {best}  |  BEST SCORE {MapProgress.GetBestScore(selectedMap, difficultySettings.difficulty):N0}";
            }
        }

        static string DifficultyShort(Difficulty d) => d.ToString().ToUpperInvariant();

        // ================================================================ Start menu: CAREER page

        void DrawCareerMenu()
        {
            var c = Career.Data;
            GUI.Label(new Rect(48, 100, 1450, 84), "SERVICE RECORD", menuTitleStyle);
            GUI.Label(new Rect(51, 184, 1450, 35), "Your career on this computer: every finished round, your best stars and scores.", menuBodyStyle);

            // Totals.
            var left = new Rect(48, 236, 480, 576);
            DrawMenuDossier(left, false);
            GUI.Label(new Rect(left.x + 24, left.y + 18, 430, 32), "TOTALS", menuEyebrowStyle);
            float y = left.y + 64;
            int people = Mathf.Max(1, c.totalPeople);
            CareerRow(left, ref y, "Rounds finished", c.roundsFinished.ToString("N0"));
            CareerRow(left, ref y, "Venues fully evacuated", c.fullEvacuations.ToString("N0"));
            CareerRow(left, ref y, "Rounds abandoned", c.roundsAbandoned.ToString("N0"));
            CareerRow(left, ref y, "Stars", $"{Career.TotalStars} / {Career.MaxStars}");
            CareerRow(left, ref y, "People brought out", c.totalPeople == 0 ? "0" : $"{c.totalSafe:N0}  ({c.totalSafe * 100f / people:0}%)");
            CareerRow(left, ref y, "Injured", c.totalInjured.ToString("N0"));
            CareerRow(left, ref y, "Panic attacks", c.totalPanicAttacks.ToString("N0"));
            CareerRow(left, ref y, "Best score", c.roundsFinished == 0 ? "-" : Career.BestScoreOverall.ToString("N0"));
            float played = c.secondsPlayed + careerClock;
            CareerRow(left, ref y, "Time on duty", $"{(int)(played / 3600f)} h {(int)(played / 60f) % 60:00} min");

            // Records per venue and difficulty.
            var middle = new Rect(560, 236, 480, 576);
            DrawMenuDossier(middle, false);
            GUI.Label(new Rect(middle.x + 24, middle.y + 18, 430, 32), "RECORDS", menuEyebrowStyle);
            for (int m = 0; m < MapCatalog.Maps.Count; m++)
            {
                var map = MapCatalog.Maps[m];
                float y0 = middle.y + 62 + m * 170;
                GUI.Label(new Rect(middle.x + 24, y0, 430, 30), map.Title.ToUpperInvariant(), menuEyebrowStyle);
                for (int d = 0; d < 3; d++)
                {
                    var record = Career.Record(map.Id, (Difficulty)d);
                    float dx = middle.x + 20 + d * 148;
                    GUI.Label(new Rect(dx, y0 + 34, 142, 24), ((Difficulty)d).ToString().ToUpperInvariant(), menuCenteredStyle);
                    DrawMenuStars(new Rect(dx, y0 + 58, 142, 28), record?.stars ?? 0, 22);
                    GUI.Label(new Rect(dx, y0 + 90, 142, 24), record is { hasScore: true } ? $"BEST {record.bestScore:N0}" : "-", menuCenteredStyle);
                    GUI.Label(new Rect(dx, y0 + 114, 142, 24), record == null ? "not played" : record.bestTime >= 0f ? $"{record.rounds} played / {FormatTime(record.bestTime)}" : $"{record.rounds} played", menuCenteredStyle);
                }
                if (m < MapCatalog.Maps.Count - 1) MenuFill(new Rect(middle.x + 24, y0 + 152, 432, 1), MenuRule);
            }

            // The last rounds.
            var right = new Rect(1072, 236, 480, 576);
            DrawMenuDossier(right, false);
            GUI.Label(new Rect(right.x + 24, right.y + 18, 430, 32), "LAST ROUNDS", menuEyebrowStyle);
            if (c.history.Count == 0)
                GUI.Label(new Rect(right.x + 24, right.y + 70, 430, 80), "No rounds yet. Finish a round and it shows up here.", menuSmallStyle);
            for (int i = 0; i < Mathf.Min(9, c.history.Count); i++)
            {
                var h = c.history[i];
                float ry = right.y + 62 + i * 56;
                string venue = MapCatalog.Get((VenueMap)h.map).Title.ToUpperInvariant();
                GUI.Label(new Rect(right.x + 24, ry, 330, 28), $"{venue}  /  {((Difficulty)h.difficulty).ToString().ToUpperInvariant()}", menuSmallStyle);
                GUI.Label(new Rect(right.x + 24, ry + 24, 330, 26), $"{h.date}  /  {h.result}  /  {h.safe}/{h.people} safe", menuSmallStyle);
                GUI.Label(new Rect(right.x + 330, ry, 126, 28), h.score.ToString("N0") + (h.newBest ? "  NEW" : ""), menuCenteredStyle);
                DrawMenuStars(new Rect(right.x + 340, ry + 26, 106, 22), h.stars, 18);
                if (i < Mathf.Min(9, c.history.Count) - 1) MenuFill(new Rect(right.x + 24, ry + 52, 432, 1), new Color(MenuRule.r, MenuRule.g, MenuRule.b, 0.3f));
            }

            DrawMenuBackButton();
            GUI.Label(new Rect(315, 843, 900, 40), "Saved automatically after every round (career.json in the game's data folder).", menuSmallStyle);
            bool armed = Time.unscaledTime < careerResetArmedUntil;
            if (OperationsButton(new Rect(1252, 837, 300, 44), armed ? "CLICK AGAIN TO RESET" : "RESET CAREER", armed, MenuBackSound))
            {
                if (armed)
                {
                    careerResetArmedUntil = -1f;
                    deferred.Add(Career.Reset);
                }
                else careerResetArmedUntil = Time.unscaledTime + 3f;
            }
        }

        void CareerRow(Rect card, ref float y, string label, string value)
        {
            GUI.Label(new Rect(card.x + 24, y + 6, 250, 30), label, menuSmallStyle);
            GUI.Label(new Rect(card.x + 250, y, 206, 36), value, menuEyebrowStyle);
            MenuFill(new Rect(card.x + 24, y + 42, 432, 1), new Color(MenuRule.r, MenuRule.g, MenuRule.b, 0.3f));
            y += 52f;
        }
    }
}
