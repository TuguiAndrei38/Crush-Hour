using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace CrushHour
{
    /// <summary>Best result on one map at one difficulty.</summary>
    [Serializable]
    public class CareerRecord
    {
        public int map, difficulty;
        public int stars, bestScore, rounds, evacuated;
        public bool hasScore;
        /// <summary>Fastest full evacuation (everyone out), -1 = none yet.</summary>
        public float bestTime = -1f;
    }

    /// <summary>One finished round, newest first in <see cref="CareerData.history"/>.</summary>
    [Serializable]
    public class CareerRound
    {
        public string date;
        public int map, difficulty, score, stars;
        public int people, safe, injured, trapped, drunkLeft, panicAttacks, budgetLeft;
        public float time;
        public string result;
        public bool newBest;
    }

    [Serializable]
    public class CareerData
    {
        public int version = 1;
        public string created, lastPlayed;
        public int roundsFinished, roundsAbandoned, fullEvacuations;
        public int totalPeople, totalSafe, totalInjured, totalTrapped, totalPanicAttacks, totalDrunkLeft;
        public float secondsPlayed;
        public List<CareerRecord> records = new();
        public List<CareerRound> history = new();
    }

    /// <summary>
    /// The player's career: best stars and score per map and difficulty, totals and the last rounds. Saved as JSON in
    /// <c>Application.persistentDataPath/career.json</c> (written to a temporary file first, the previous version kept as
    /// <c>career.json.bak</c>), so it survives updates of the game and can be read or reset by hand. The first time it
    /// runs it takes over the stars and best scores the game used to keep in PlayerPrefs.
    /// </summary>
    public static class Career
    {
        public const int HistoryLimit = 50;
        static CareerData data;

        public static string FilePath => Path.Combine(Application.persistentDataPath, "career.json");
        public static CareerData Data
        {
            get
            {
                if (data == null) Load();
                return data;
            }
        }

        public static void Load()
        {
            data = TryRead(FilePath) ?? TryRead(FilePath + ".bak");
            if (data != null)
            {
                data.records ??= new List<CareerRecord>();
                data.history ??= new List<CareerRound>();
                return;
            }
            data = new CareerData { created = Now() };
            ImportPlayerPrefs();
            Save();
        }

        static CareerData TryRead(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var loaded = JsonUtility.FromJson<CareerData>(File.ReadAllText(path));
                return loaded != null && loaded.version > 0 ? loaded : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Crush Hour: couldn't read the career file {path}: {e.Message}");
                return null;
            }
        }

        public static void Save()
        {
            if (data == null) return;
            try
            {
                string path = FilePath, temp = path + ".tmp";
                File.WriteAllText(temp, JsonUtility.ToJson(data, true));
                if (File.Exists(path))
                {
                    File.Copy(path, path + ".bak", true);
                    File.Delete(path);
                }
                File.Move(temp, path);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Crush Hour: couldn't save the career: {e.Message}");
            }
        }

        static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        public static CareerRecord Record(VenueMap map, Difficulty difficulty, bool create = false)
        {
            foreach (var r in Data.records)
                if (r.map == (int)map && r.difficulty == (int)difficulty) return r;
            if (!create) return null;
            var record = new CareerRecord { map = (int)map, difficulty = (int)difficulty };
            data.records.Add(record);
            return record;
        }

        public static int Stars(VenueMap map, Difficulty difficulty) => Record(map, difficulty)?.stars ?? 0;
        public static int BestScore(VenueMap map, Difficulty difficulty) => Record(map, difficulty) is { hasScore: true } r ? r.bestScore : 0;

        public static int TotalStars
        {
            get
            {
                int n = 0;
                foreach (var r in Data.records) n += r.stars;
                return n;
            }
        }

        public static int MaxStars => MapCatalog.Maps.Count * 3 * 3;

        public static int BestScoreOverall
        {
            get
            {
                int best = 0;
                bool any = false;
                foreach (var r in Data.records)
                    if (r.hasScore && (!any || r.bestScore > best)) { best = r.bestScore; any = true; }
                return best;
            }
        }

        /// <summary>A finished round: updates the record, totals and history and saves. Returns what it beat.</summary>
        public static (bool newScore, bool newStars, int previousBest, bool hadScore) RecordRound(VenueMap map, Difficulty difficulty, CareerRound round)
        {
            var record = Record(map, difficulty, true);
            int previous = record.bestScore;
            bool hadScore = record.hasScore;
            bool newScore = !record.hasScore || round.score > record.bestScore;
            bool newStars = round.stars > record.stars;
            record.rounds++;
            if (newScore) { record.bestScore = round.score; record.hasScore = true; }
            record.stars = Mathf.Max(record.stars, Mathf.Clamp(round.stars, 0, 3));
            if (round.trapped == 0 && round.drunkLeft == 0)
            {
                record.evacuated++;
                if (record.bestTime < 0f || round.time < record.bestTime) record.bestTime = round.time;
            }

            round.map = (int)map;
            round.difficulty = (int)difficulty;
            round.date = Now();
            round.newBest = newScore && hadScore;
            data.history.Insert(0, round);
            if (data.history.Count > HistoryLimit) data.history.RemoveRange(HistoryLimit, data.history.Count - HistoryLimit);

            data.roundsFinished++;
            if (round.trapped == 0) data.fullEvacuations++;
            data.totalPeople += round.people;
            data.totalSafe += round.safe;
            data.totalInjured += round.injured;
            data.totalTrapped += round.trapped;
            data.totalPanicAttacks += round.panicAttacks;
            data.totalDrunkLeft += round.drunkLeft;
            data.lastPlayed = round.date;
            Save();
            return (newScore, newStars, previous, hadScore);
        }

        /// <summary>A round left from the pause menu (restart or main menu): counted, not scored.</summary>
        public static void RecordAbandoned()
        {
            Data.roundsAbandoned++;
            data.lastPlayed = Now();
            Save();
        }

        /// <summary>Time spent in rounds (Planning and Live); saved with the next round or abandon, or on quit.</summary>
        public static void AddPlayTime(float seconds)
        {
            if (seconds > 0f) Data.secondsPlayed += seconds;
        }

        /// <summary>Starts over (keeps nothing, not even the stars). The old file stays as career.json.bak.</summary>
        public static void Reset()
        {
            data = new CareerData { created = Now() };
            Save();
        }

        // ================================================================ Earlier versions

        /// <summary>Stars and best scores the game kept in PlayerPrefs before the career file existed.</summary>
        static void ImportPlayerPrefs()
        {
            foreach (var map in MapCatalog.Maps)
                for (int d = 0; d < 3; d++)
                {
                    var difficulty = (Difficulty)d;
                    string starsKey = OldKey(map.Id, difficulty, "Stars"), scoreKey = OldKey(map.Id, difficulty, "Score");
                    bool hasStars = PlayerPrefs.HasKey(starsKey), hasScore = PlayerPrefs.HasKey(scoreKey);
                    if (!hasStars && !hasScore) continue;
                    var record = Record(map.Id, difficulty, true);
                    record.stars = Mathf.Clamp(PlayerPrefs.GetInt(starsKey, 0), 0, 3);
                    if (hasScore)
                    {
                        record.bestScore = PlayerPrefs.GetInt(scoreKey);
                        record.hasScore = true;
                    }
                }
        }

        static string OldKey(VenueMap map, Difficulty difficulty, string result)
        {
            string mapId = MapCatalog.Normalize(map) switch
            {
                VenueMap.CityStadium => "CityStadium",
                VenueMap.MetroConcourse => "MetroConcourse",
                _ => "SummerFestival",
            };
            string difficultyId = (Difficulty)Mathf.Clamp((int)difficulty, 0, 2) switch
            {
                Difficulty.Easy => "Easy",
                Difficulty.Hard => "Hard",
                _ => "Medium",
            };
            return $"CrushHour.Progress.{mapId}.{difficultyId}.{result}";
        }
    }
}
