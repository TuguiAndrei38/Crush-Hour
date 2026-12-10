using System.Collections;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Music and sound effects, all recorded (CC0 / public domain, see Assets/Resources/Audio/CREDITS.md), through
    /// <see cref="SoundBank"/>. A track per phase (menu, planning, each evening phase, results; top-down: the headliner
    /// until the band stops), crossfaded, with the stage tracks chosen per map (<see cref="MapAudioPrefix"/>); crowd,
    /// fire, rain and fireworks loops that follow the simulation, plus the map's own ambience (stadium chants, metro
    /// trains); one-shots for events. Venue sounds play on a child object that is muffled inside the control room
    /// (<see cref="venueFilter"/>); interface sounds on another that never is. The room's own sounds (alarm, board,
    /// breaker, door, steps, chair, PTZ motor, screens) are in ControlRoom (<c>PlayRoomSound</c>).
    /// </summary>
    public partial class CrushHourGame
    {
        AudioSource musicNow, musicOld, crowdLoop, fireLoop, rainLoop, fireworksLoop, chantLoop;
        readonly AudioSource[] sfxPool = new AudioSource[4], uiPool = new AudioSource[3];
        int sfxNext, uiNext;
        string musicTrack;
        bool audioReady, musicHeld, heardHeatAlarm;
        float crowdPanic, crowdShare = 1f, audioScanTimer, screamTimer, coughTimer, bannerSoundTime = -10f, trainTimer = 20f;
        int heardInjured, heardAttacks, heardRadioSlice = -1;
        GameObject venueAudio, uiAudio;
        AudioLowPassFilter venueFilter;

        // Beat tracking: kicks in the playing track's bass drive the dancers (CrowdRenderer.beatTime).
        readonly float[] spectrum = new float[256];
        float bassAverage, lastKick = -10f, beatInterval = 0.476f;

        void SetupAudio()
        {
            if (audioReady && venueAudio != null) return;   // (also rebuilt if a script reload in Play mode lost the objects)
            audioReady = true;
            // Filters act on every source of their object: the venue (stage, crowd, fire, screams...) and the
            // interface (clicks, banners) get their own objects so only the venue is muffled in the control room.
            venueAudio = new GameObject("Audio (venue)");
            venueAudio.transform.SetParent(transform, false);
            uiAudio = new GameObject("Audio (interface)");
            uiAudio.transform.SetParent(transform, false);
            musicNow = SoundBank.NewSource(venueAudio, loop: true);
            musicOld = SoundBank.NewSource(venueAudio, loop: true);
            musicNow.priority = musicOld.priority = 0;
            for (int i = 0; i < sfxPool.Length; i++) sfxPool[i] = SoundBank.NewSource(venueAudio);
            for (int i = 0; i < uiPool.Length; i++) uiPool[i] = SoundBank.NewSource(uiAudio);
            crowdLoop = LoopSource("Sfx/crowd_loop");
            fireLoop = LoopSource("Sfx/fire_loop");
            rainLoop = LoopSource("Sfx/rain_loop");
            fireworksLoop = LoopSource("Sfx/fireworks_loop");
            chantLoop = LoopSource("Sfx/stadium_chant_loop");
            // Unity only adds an audio filter to an object that already has an AudioSource (or the listener): last.
            venueFilter = venueAudio.AddComponent<AudioLowPassFilter>();
            if (venueFilter != null) venueFilter.cutoffFrequency = 22000f;
        }

        AudioSource LoopSource(string name)
        {
            var source = SoundBank.NewSource(venueAudio, loop: true);
            source.clip = SoundBank.Get(name);
            source.priority = 64;
            return source;
        }

        /// <summary>Every frame, from <c>Update</c> (also in the menu and the arrival intro).</summary>
        void UpdateAudio()
        {
            SetupAudio();
            float dt = Time.unscaledDeltaTime;
            // The menu and the briefing are "in the office": the stage and crowd behind them are muffled. In the control
            // room the box's walls muffle the venue unless the operator is out on the balcony or the door is open.
            bool muffled = phase == Phase.Menu || (InControlRoom && controlRoom != null && !controlRoom.HearsOutside);
            if (venueFilter != null)
                venueFilter.cutoffFrequency = Mathf.MoveTowards(venueFilter.cutoffFrequency, muffled ? 6500f : 22000f, dt * 30000f);
            UpdateMusicTrack(dt);

            if (sim == null) return;
            audioScanTimer -= dt;
            if (audioScanTimer <= 0f)
            {
                audioScanTimer = 0.25f;
                ListenToCrowd();
            }

            bool live = phase == Phase.Live;
            var map = MapCatalog.Normalize(selectedMap);
            float crowd = phase switch
            {
                Phase.Menu => 0f,   // no crowd behind the main menu
                Phase.Arrivals or Phase.Planning => 0.35f,
                Phase.Live => Mathf.Max(0.06f, (0.35f + 0.45f * crowdPanic) * crowdShare),
                _ => 0.1f,
            };
            // The metro concourse is indoors and the commuters are lower and closer; the stadium bowl is bigger and brighter.
            float crowdPitch = map switch { VenueMap.MetroConcourse => 0.9f, VenueMap.CityStadium => 1.04f, _ => 1f };
            FadeLoop(crowdLoop, crowd, dt, crowdPitch + 0.08f * crowdPanic);
            // Stadium: the terraces chant until something goes wrong.
            bool chanting = map == VenueMap.CityStadium && phase is Phase.Planning or Phase.Live && !incidentStarted;
            FadeLoop(chantLoop, chanting ? 0.22f * (1f - crowdPanic) * crowdShare : 0f, dt);
            // Metro: a train comes in every 35–65 s (chime, then the doors), until the station is being evacuated.
            if (map == VenueMap.MetroConcourse && phase is Phase.Planning or Phase.Live && !incidentStarted && !paused)
            {
                trainTimer -= dt;
                if (trainTimer <= 0f)
                {
                    trainTimer = UnityEngine.Random.Range(35f, 65f);
                    PlayTrainArrival();
                }
            }
            int burning = venue != null ? venue.fireCells.Count : 0;
            FadeLoop(fireLoop, phase is Phase.Live or Phase.Results && burning > 0 ? Mathf.Lerp(0.25f, 0.75f, burning / 150f) * (live ? 1f : 0.4f) : 0f, dt);
            FadeLoop(rainLoop, live && rain != null && rain.isEmitting ? 0.55f : 0f, dt);
            FadeLoop(fireworksLoop, live && EveningOn && eveningPhase == RoundGenerator.Encore ? 0.5f : 0f, dt);

            if (live && !paused && gasVisible && sim.CoughingCount > 0)
            {
                coughTimer -= dt;
                if (coughTimer <= 0f)
                {
                    coughTimer = UnityEngine.Random.Range(2f, 5f) / Mathf.Clamp(sim.CoughingCount / 10f, 1f, 2.5f);
                    PlaySfx("Sfx/cough", 0.3f, 0.12f);
                }
            }
            screamTimer -= dt;

            if (InControlRoom && controlRoom != null)
            {
                // A tick each time the radio pointer moves onto another slice.
                int slice = radioStage != RadioStage.Closed ? RadioSelection() : -1;
                if (slice != heardRadioSlice && slice >= 0) PlayUi("Sfx/radio_tick", 0.3f);
                heardRadioSlice = slice;
                // HEAT above 90 %: a warning tone when the yellow beacon comes on.
                if (controlRoom.heatAlarm && !heardHeatAlarm) controlRoom.PlayRoomSound("Sfx/heat_warning", 0.5f);
                heardHeatAlarm = controlRoom.heatAlarm;
            }
        }

        void PlayTrainArrival()
        {
            if (isActiveAndEnabled) StartCoroutine(TrainArrival());
        }

        IEnumerator TrainArrival()
        {
            PlaySfx("Sfx/metro_chime", 0.35f, 0f);
            yield return new WaitForSecondsRealtime(4f);
            PlaySfx("Sfx/metro_doors", 0.4f, 0.04f);
        }

        /// <summary>The played map's prefix for its own stage tracks and sounds ("stadium_", "metro_"; the festival has none).</summary>
        string MapAudioPrefix => MapCatalog.Normalize(selectedMap) switch
        {
            VenueMap.CityStadium => "stadium_",
            VenueMap.MetroConcourse => "metro_",
            _ => "",
        };

        /// <summary>A stage track for this map ("Music/stadium_headliner"), else the festival's.</summary>
        AudioClip TrackClip(string track)
        {
            if (track == null) return null;
            if (StageTrack(track))
            {
                var own = SoundBank.Get("Music/" + MapAudioPrefix + track);
                if (own != null) return own;
            }
            return SoundBank.Get("Music/" + track);
        }

        /// <summary>A new act on stage: the festival applauds, the stadium referee whistles and the stands cheer, the metro chimes.</summary>
        void PhaseStartSound()
        {
            switch (MapCatalog.Normalize(selectedMap))
            {
                case VenueMap.CityStadium:
                    PlaySfx("Sfx/whistle", 0.4f, 0f);
                    PlaySfx("Sfx/applause", 0.55f, 0f, 1.05f);
                    break;
                case VenueMap.MetroConcourse:
                    PlaySfx("Sfx/metro_chime", 0.35f, 0f);
                    PlaySfx("Sfx/applause", 0.35f, 0f, 0.95f);
                    break;
                default:
                    PlaySfx("Sfx/applause", 0.5f, 0f);
                    break;
            }
        }

        // ---------------------------------------------------------------- Music

        /// <summary>The track for the current phase, or null for silence (the show has stopped).</summary>
        string WantedTrack()
        {
            switch (phase)
            {
                case Phase.Menu: return "menu";
                case Phase.Arrivals:
                case Phase.Planning: return "planning";
                case Phase.Results: return "results";
                case Phase.Live:
                    if (EveningOn)
                        return eveningPhase switch
                        {
                            RoundGenerator.WarmUp => "warmup",
                            RoundGenerator.Headliner => "headliner",
                            RoundGenerator.Encore => "encore",
                            RoundGenerator.Exodus => null,
                            _ => "doors",
                        };
                    return sim != null && sim.ShowStopped ? null : "headliner"; // top-down: until the band stops
                default: return null;
            }
        }

        static float TrackVolume(string track) => track switch
        {
            "menu" or "planning" or "results" => 0.5f,
            "doors" => 0.6f,
            _ => 0.85f,
        };

        static bool StageTrack(string track) => track is "doors" or "warmup" or "headliner" or "encore";

        void UpdateMusicTrack(float dt)
        {
            string want = WantedTrack();
            // The key includes the map, so moving to another map (same phase) changes the stage track too.
            string key = want == null ? null : StageTrack(want) ? MapAudioPrefix + want : want;
            if (key != musicTrack)
            {
                (musicNow, musicOld) = (musicOld, musicNow);
                musicTrack = key;
                musicNow.Stop();
                musicNow.clip = TrackClip(want);
                musicNow.volume = 0f;
                musicHeld = false;
                if (musicNow.clip != null) musicNow.Play();
                beatInterval = 60f / Mathf.Max(60f, musicBpm);
                bassAverage = 0f;
            }
            float target = musicNow.clip == null ? 0f : TrackVolume(want) * SoundBank.MusicVolume;
            musicNow.volume = Mathf.MoveTowards(musicNow.volume, target, dt / 1.5f);
            // The band stopping is abrupt; a change of track is a slow crossfade.
            musicOld.volume = Mathf.MoveTowards(musicOld.volume, 0f, dt / (want == null ? 0.5f : 1.5f));
            if (musicOld.isPlaying && musicOld.volume <= 0f) musicOld.Stop();

            // Paused during the show: the music pauses with it.
            bool hold = paused && phase == Phase.Live;
            if (hold && !musicHeld && musicNow.isPlaying) { musicNow.Pause(); musicHeld = true; }
            else if (!hold && musicHeld) { musicNow.UnPause(); musicHeld = false; }

            if (StageTrack(want) && musicNow.isPlaying) TrackBeat(dt);
        }

        /// <summary>Kicks = jumps of the bass energy over its running average; the beat clock runs at the measured kick interval and is pulled onto each kick.</summary>
        void TrackBeat(float dt)
        {
            musicNow.GetSpectrumData(spectrum, 0, FFTWindow.BlackmanHarris);
            float bass = spectrum[0] + spectrum[1] + spectrum[2];
            float now = Time.unscaledTime;
            bool kick = bass > bassAverage * 1.6f && bass > 1e-6f && now - lastKick > 0.28f;
            bassAverage = Mathf.Lerp(bassAverage, bass, Mathf.Min(1f, dt * 4f));
            if (kick)
            {
                float gap = now - lastKick;
                if (gap > 0.8f && gap < 1.6f) gap *= 0.5f;   // one kick missed
                if (gap > 0.3f && gap < 0.8f) beatInterval = Mathf.Lerp(beatInterval, gap, 0.2f);
                lastKick = now;
                beatClock -= (beatClock - Mathf.Round(beatClock)) * 0.35f;
            }
            beatClock += dt / beatInterval;
        }

        // ---------------------------------------------------------------- Loops and one-shots

        void FadeLoop(AudioSource source, float target, float dt, float pitch = 1f)
        {
            if (source == null || source.clip == null) return;
            target *= SoundBank.SfxVolume;
            source.volume = Mathf.MoveTowards(source.volume, target, dt * 0.8f);
            source.pitch = pitch;
            if (source.volume > 0.001f && !source.isPlaying)
            {
                source.time = UnityEngine.Random.Range(0f, source.clip.length * 0.8f);
                source.Play();
            }
            else if (target <= 0f && source.volume <= 0.001f && source.isPlaying) source.Stop();
        }

        /// <summary>A venue sound (muffled in the box): "Sfx/whistle", or a prefix with numbered variants ("Sfx/scream").</summary>
        void PlaySfx(string name, float volume, float pitchJitter = 0.05f, float pitch = 1f)
        {
            SetupAudio();
            PlayOn(sfxPool[sfxNext], name, volume, pitchJitter, pitch);
            sfxNext = (sfxNext + 1) % sfxPool.Length;
        }

        /// <summary>An interface sound (clicks, banners, radio ticks): never muffled.</summary>
        void PlayUi(string name, float volume, float pitchJitter = 0f)
        {
            SetupAudio();
            PlayOn(uiPool[uiNext], name, volume, pitchJitter, 1f);
            uiNext = (uiNext + 1) % uiPool.Length;
        }

        static void PlayOn(AudioSource source, string name, float volume, float pitchJitter, float pitch)
        {
            var clip = SoundBank.Get(name);
            if (clip == null) clip = SoundBank.Any(name);
            if (clip == null) return;
            source.pitch = pitch + UnityEngine.Random.Range(-pitchJitter, pitchJitter);
            SoundBank.Play(source, clip, volume);
        }

        /// <summary>4× a second: how panicked the crowd is, how many are still inside, and screams for new injuries and panic attacks.</summary>
        void ListenToCrowd()
        {
            float panic = 0f;
            int active = 0;
            for (int i = 0; i < sim.count; i++)
                if (sim.state[i] == AgentState.Active) { panic += sim.panic[i]; active++; }
            crowdPanic = active > 0 ? Mathf.Clamp01(panic / active * 1.5f) : 0f;
            crowdShare = sim.count > 0 ? Mathf.Clamp01(active / (float)sim.count) : 0f;

            if (sim.InjuredCount < heardInjured || sim.PanicAttackCount < heardAttacks || phase != Phase.Live)
            {
                heardInjured = sim.InjuredCount;   // a new round, or not live: just catch up
                heardAttacks = sim.PanicAttackCount;
                return;
            }
            bool hurt = sim.InjuredCount > heardInjured, attack = sim.PanicAttackCount > heardAttacks;
            heardInjured = sim.InjuredCount;
            heardAttacks = sim.PanicAttackCount;
            if ((hurt || attack) && screamTimer <= 0f)
            {
                screamTimer = UnityEngine.Random.Range(1.5f, 3.5f);
                PlaySfx("Sfx/scream", hurt ? 0.35f : 0.2f, 0.12f);
            }
        }

        // ---------------------------------------------------------------- Event sounds (called from the game)

        void BannerSound(Severity severity)
        {
            if (Time.unscaledTime - bannerSoundTime < 0.6f) return;
            bannerSoundTime = Time.unscaledTime;
            switch (severity)
            {
                case Severity.Danger: PlayUi("Sfx/ui_error", 0.45f); break;
                case Severity.Warning: PlayUi("Sfx/ui_open", 0.4f); break;
                case Severity.Good: PlayUi("Sfx/ui_confirm", 0.35f); break;
            }
        }

        void PlayCollapseSound()
        {
            if (isActiveAndEnabled) StartCoroutine(CollapseSound());
        }

        IEnumerator CollapseSound()
        {
            PlaySfx("Sfx/collapse", 0.9f, 0.05f, 0.7f);
            yield return new WaitForSecondsRealtime(0.18f);
            PlaySfx("Sfx/collapse", 0.8f, 0.05f, 0.62f);
            yield return new WaitForSecondsRealtime(0.25f);
            PlaySfx("Sfx/collapse", 0.6f, 0.05f, 0.8f);
            yield return new WaitForSecondsRealtime(0.35f);
            PlaySfx("Sfx/scream", 0.4f, 0.1f);
            screamTimer = 2f;
        }

        // ---------------------------------------------------------------- GUI clicks

        const string MenuSelectSound = "Sfx/menu_select", MenuBackSound = "Sfx/menu_back", MenuToggleSound = "Sfx/menu_toggle",
                     MenuStartSound = "Sfx/menu_start", MenuHoverSound = "Sfx/menu_hover";

        // Start menu: the button under the pointer this repaint, and the one last repaint (a soft tick when it changes).
        Rect menuHoverNow, menuHoverLast;
        bool menuHoverSeen;

        /// <summary>The start menu's buttons: records hovering (for the tick) and plays the button's own sound when clicked.</summary>
        bool MenuButtonSound(Rect rect, bool hovered, bool clicked, string sound)
        {
            if (hovered && Event.current.type == EventType.Repaint) { menuHoverNow = rect; menuHoverSeen = true; }
            if (clicked) PlayUi(sound ?? MenuSelectSound, sound == MenuStartSound ? 0.7f : 0.55f);
            return clicked;
        }

        /// <summary>
        /// IMGUI entry point: draws the GUI (<see cref="DrawGui"/>). In the start menu each button plays its own sound
        /// (<see cref="MenuButtonSound"/>) and moving onto a button ticks; elsewhere any control that takes a mouse press clicks.
        /// </summary>
        void OnGUI()
        {
            bool press = Event.current.type == EventType.MouseDown, repaint = Event.current.type == EventType.Repaint;
            bool inMenu = phase == Phase.Menu;
            DrawGui();
            if (inMenu)
            {
                if (!repaint) return;
                if (menuHoverSeen && menuHoverNow != menuHoverLast) PlayUi(MenuHoverSound, 0.22f, 0.03f);
                menuHoverLast = menuHoverSeen ? menuHoverNow : default;
                menuHoverSeen = false;
                return;
            }
            menuHoverLast = default;
            if (press && Event.current.type == EventType.Used) PlayUi("Sfx/ui_click", 0.5f, 0.04f);
        }
    }
}
