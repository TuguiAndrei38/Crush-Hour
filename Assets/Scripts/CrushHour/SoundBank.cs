using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Recorded sounds from <c>Assets/Resources/Audio</c> (CC0 / public domain, see <c>Audio/CREDITS.md</c>), loaded by
    /// name and cached, plus the music and sound-effect volumes from Options. Missing files are simply silent.
    /// </summary>
    public static class SoundBank
    {
        public const string MusicVolumePref = "CrushHour.Options.MusicVolume", SfxVolumePref = "CrushHour.Options.SfxVolume";

        /// <summary>0..1, from Options (PlayerPrefs). Multiply every music / sound-effect volume by these.</summary>
        public static float MusicVolume = 0.7f, SfxVolume = 1f;

        static readonly Dictionary<string, AudioClip> clips = new();
        static readonly Dictionary<string, AudioClip[]> variants = new();

        public static void LoadVolumes()
        {
            MusicVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(MusicVolumePref, 0.7f));
            SfxVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(SfxVolumePref, 1f));
        }

        public static void SaveVolumes()
        {
            PlayerPrefs.SetFloat(MusicVolumePref, MusicVolume);
            PlayerPrefs.SetFloat(SfxVolumePref, SfxVolume);
        }

        /// <summary>"Sfx/door" or "Music/menu"; null when the file isn't there.</summary>
        public static AudioClip Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (!clips.TryGetValue(name, out var clip))
            {
                clip = Resources.Load<AudioClip>("Audio/" + name);
                clips[name] = clip;
            }
            return clip;
        }

        /// <summary>One of "Sfx/scream_1", "Sfx/scream_2", ... at random (or "Sfx/scream" itself if there are no numbered ones).</summary>
        public static AudioClip Any(string prefix)
        {
            if (!variants.TryGetValue(prefix, out var list))
            {
                var found = new List<AudioClip>();
                for (int i = 1; i < 20; i++)
                {
                    var clip = Get($"{prefix}_{i}");
                    if (clip == null) break;
                    found.Add(clip);
                }
                var single = found.Count == 0 ? Get(prefix) : null;
                if (single != null) found.Add(single);
                variants[prefix] = list = found.ToArray();
            }
            return list.Length == 0 ? null : list[Random.Range(0, list.Length)];
        }

        /// <summary>
        /// A plain 2D source on <paramref name="host"/>. Loops start silent (their owner fades them in); one-shot sources
        /// start at full volume, because PlayOneShot's volume is multiplied by the source's (at 0 they were all silent).
        /// </summary>
        public static AudioSource NewSource(GameObject host, bool loop = false)
        {
            var source = host.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = loop;
            source.spatialBlend = 0f;
            source.volume = loop ? 0f : 1f;
            return source;
        }

        /// <summary>One-shot at <paramref name="volume"/> × the sound-effect volume.</summary>
        public static void Play(AudioSource source, AudioClip clip, float volume = 1f)
        {
            if (source == null || clip == null || SfxVolume <= 0f) return;
            source.PlayOneShot(clip, volume * SfxVolume);
        }
    }
}
