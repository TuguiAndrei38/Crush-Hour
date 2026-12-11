using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 10, round save: what the room itself has to remember (the game keeps the rest). The radio on the charger,
    /// the spare batteries on the shelf, the zone on the video wall (and AUTO), and where each PTZ camera points.
    /// The power cut comes back from the game's <see cref="PowerOutageCycle"/>; the operator is always back in the chair.
    /// </summary>
    public partial class ControlRoom
    {
        public sealed class RoomSnapshot
        {
            public bool docked, wallAuto = true;
            public int spares, wallRegion;
            public float[] pan, pitch, fov;
        }

        public RoomSnapshot CaptureState()
        {
            var s = new RoomSnapshot
            {
                docked = RadioDocked,
                spares = SparesOnShelf,
                wallRegion = WallRegion,
                wallAuto = WallAuto,
                pan = new float[feeds.Count],
                pitch = new float[feeds.Count],
                fov = new float[feeds.Count],
            };
            for (int i = 0; i < feeds.Count; i++)
            {
                s.pan[i] = feeds[i].pan;
                s.pitch[i] = feeds[i].pitch;
                s.fov[i] = feeds[i].fovTarget > 0f ? feeds[i].fovTarget : feeds[i].fov;
            }
            return s;
        }

        /// <summary>After a load (the round was rebuilt with the same venue, so the feeds are the same zones).</summary>
        public void RestoreState(RoomSnapshot s, bool powerOut)
        {
            ResetPowerTraversal();             // in the chair, rear door shut
            if (powerOut) SetPowerOut(true);
            if (s == null) return;
            SparesOnShelf = Mathf.Max(0, s.spares);
            sparesShown = -1;                  // redraw the shelf
            if (RadioDocked != s.docked)
            {
                RadioDocked = s.docked;
                if (dockedWalkie != null) dockedWalkie.gameObject.SetActive(RadioDocked);
            }
            if (feeds.Count > 0)
            {
                WallRegion = Mathf.Clamp(s.wallRegion, 0, feeds.Count - 1);
                WallAuto = s.wallAuto;
            }
            if (s.pan == null || s.pitch == null || s.fov == null) return;
            for (int i = 0; i < feeds.Count && i < s.pan.Length && i < s.pitch.Length && i < s.fov.Length; i++)
            {
                var feed = feeds[i];
                feed.pan = s.pan[i];
                feed.pitch = s.pitch[i];
                feed.fov = feed.fovTarget = s.fov[i] > 1f ? s.fov[i] : feed.baseFov;
                feed.resetting = false;
                ApplyPtz(feed);
            }
        }
    }
}
