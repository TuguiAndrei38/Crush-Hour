using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace CrushHour
{
    /// <summary>What the start menu shows about the saved round (read from the file's header only).</summary>
    public sealed class RoundSaveInfo
    {
        public VenueMap map;
        public Difficulty difficulty;
        public int seed, timeOfDay, people, safe;
        public float evacuationTime, showClock;
        public bool incidentStarted, inControlRoom, autosave;
        public string savedAt, gameVersion;
        public int formatVersion;

        /// <summary>"STADIUM  /  HARD  /  SHOW 4:10" or "...  /  EVACUATION 1:12" (fits the menu's CONTINUE row).</summary>
        public string Summary =>
            $"{ShortName(map)}  /  {difficulty.ToString().ToUpperInvariant()}  /  " +
            (incidentStarted ? $"EVACUATION {Clock(evacuationTime)}" : $"SHOW {Clock(showClock)}");

        static string ShortName(VenueMap map) => map switch
        {
            VenueMap.CityStadium => "STADIUM",
            VenueMap.MetroConcourse => "METRO",
            _ => "FESTIVAL",
        };

        static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    }

    /// <summary>
    /// The one saved round (week 10): <c>Application.persistentDataPath/round.sav</c>. A small plain header
    /// (<see cref="RoundSaveInfo"/>, for the menu) and then the game state, gzipped (<see cref="SaveGraph"/>).
    /// Written to a temporary file and then moved, so a crash while saving leaves the previous save.
    /// </summary>
    public static class RoundSave
    {
        const int Magic = 0x56534843; // "CHSV"
        public const int FormatVersion = 1;

        public static string FilePath => Path.Combine(Application.persistentDataPath, "round.sav");
        public static bool Exists => File.Exists(FilePath);

        static RoundSaveInfo cachedInfo;
        static bool peeked; // the menu asks every frame: read the header once, again only after this class changed the file

        public static void Write(RoundSaveInfo info, Action<BinaryWriter> body)
        {
            string path = FilePath, temp = path + ".tmp";
            using (var file = File.Create(temp))
            using (var writer = new BinaryWriter(file))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                WriteInfo(writer, info);
                writer.Flush();
                using var zip = new GZipStream(file, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true);
                using var bodyWriter = new BinaryWriter(zip);
                body(bodyWriter);
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
            peeked = false;
        }

        /// <summary>The header of the saved round, null if there is none or it can't be read.</summary>
        public static RoundSaveInfo Peek()
        {
            if (peeked) return cachedInfo;
            peeked = true;
            cachedInfo = null;
            try
            {
                if (!Exists) return null;
                using var file = File.OpenRead(FilePath);
                using var reader = new BinaryReader(file);
                return cachedInfo = ReadHeader(reader);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Crush Hour: the saved round can't be read ({e.Message}).");
                return null;
            }
        }

        /// <summary>Opens the save: its header and a reader over the game state. Dispose the reader when done.</summary>
        public static bool TryOpen(out RoundSaveInfo info, out BinaryReader body)
        {
            info = null;
            body = null;
            if (!Exists) return false;
            FileStream file = null;
            try
            {
                file = File.OpenRead(FilePath);
                var header = new BinaryReader(file);
                info = ReadHeader(header);
                if (info == null) { file.Dispose(); return false; }
                body = new BinaryReader(new GZipStream(file, System.IO.Compression.CompressionMode.Decompress));
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Crush Hour: the saved round can't be opened ({e.Message}).");
                file?.Dispose();
                return false;
            }
        }

        public static void Delete()
        {
            try
            {
                if (Exists) File.Delete(FilePath);
            }
            catch (Exception e) { Debug.LogWarning($"Crush Hour: couldn't delete the saved round ({e.Message})."); }
            peeked = false;
        }

        /// <summary>A save that failed to load: kept aside as round.sav.bad (for a bug report) so CONTINUE goes away.</summary>
        public static void SetAside()
        {
            try
            {
                if (!Exists) return;
                string bad = FilePath + ".bad";
                if (File.Exists(bad)) File.Delete(bad);
                File.Move(FilePath, bad);
            }
            catch (Exception e) { Debug.LogWarning($"Crush Hour: couldn't move the broken save ({e.Message})."); }
            peeked = false;
        }

        static void WriteInfo(BinaryWriter w, RoundSaveInfo i)
        {
            w.Write((int)i.map);
            w.Write((int)i.difficulty);
            w.Write(i.seed);
            w.Write(i.timeOfDay);
            w.Write(i.people);
            w.Write(i.safe);
            w.Write(i.evacuationTime);
            w.Write(i.showClock);
            w.Write(i.incidentStarted);
            w.Write(i.inControlRoom);
            w.Write(i.autosave);
            w.Write(i.savedAt ?? "");
            w.Write(i.gameVersion ?? "");
        }

        static RoundSaveInfo ReadHeader(BinaryReader r)
        {
            if (r.ReadInt32() != Magic) return null;
            int version = r.ReadInt32();
            if (version != FormatVersion) return null;
            return new RoundSaveInfo
            {
                formatVersion = version,
                map = MapCatalog.Normalize((VenueMap)r.ReadInt32()),
                difficulty = (Difficulty)Mathf.Clamp(r.ReadInt32(), 0, 2),
                seed = r.ReadInt32(),
                timeOfDay = r.ReadInt32(),
                people = r.ReadInt32(),
                safe = r.ReadInt32(),
                evacuationTime = r.ReadSingle(),
                showClock = r.ReadSingle(),
                incidentStarted = r.ReadBoolean(),
                inControlRoom = r.ReadBoolean(),
                autosave = r.ReadBoolean(),
                savedAt = r.ReadString(),
                gameVersion = r.ReadString(),
            };
        }
    }
}
