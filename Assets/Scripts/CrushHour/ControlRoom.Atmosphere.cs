using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CrushHour
{
    /// <summary>
    /// Step 8: atmosphere and performance. A CCTV look on every screen (scanlines + vignette overlay, flickering
    /// noise), a red alarm beacon and light that pulse during an incident, the recorded room alarm (Audio/Sfx/room_alarm) and the room's own sounds (<see cref="PlayRoomSound"/>),
    /// and an automatic quality step-down when frames get slow.
    /// </summary>
    public partial class ControlRoom
    {
        [Header("Atmosphere")]
        [Range(0f, 1f)] public float screenScanlines = 0.22f;
        [Range(0f, 1f)] public float screenNoise = 0.05f;
        [Range(0f, 1f)] public float alarmVolume = 0.18f;

        [Header("Performance")]
        [Tooltip("Lower the CCTV refresh rates when the frame time stays above this (s; 1/40 = 40 fps).")]
        public float slowFrameTime = 1f / 40f;
        public bool adaptiveQuality = true;

        /// <summary>Set by the game every frame: an incident is on (the alarm beacon and siren run).</summary>
        [System.NonSerialized] public bool alarm;

        Transform overlayRoot;
        Material scanlineMaterial, noiseMaterial;
        Texture2D scanlineTexture, noiseTexture;
        Light alarmLight;
        Material alarmMaterial;
        AudioSource alarmSource, roomSfx, chairSource, ptzMotor;
        float chairStopAt = -1f, ptzSpeed;
        float smoothedFrame = 1f / 60f, slowFor, fastFor;
        int qualityLevel;   // 0 full, 1 reduced, 2 low
        static readonly float[] FeedFpsLevels = { 8f, 6f, 4f }, WallFpsLevels = { 30f, 20f, 15f }, MinimapFpsLevels = { 5f, 4f, 3f };

        readonly Dictionary<Light, bool> poweredLights = new();
        readonly Dictionary<Material, Color> poweredEmission = new();

        /// <summary>Blank every display and stop mains-powered equipment immediately; battery guidance stays usable.</summary>
        internal void ApplyElectricalPowerState(bool powered)
        {
            if (!powered)
            {
                ExitFocus();
                focusBlend = 0f;
                groundCacheValid = false;
                PointerOnWall = false;
                boardHover = null;
                SuspendCctv();
                foreach (var feed in feeds)
                {
                    ClearScreenTexture(feed.texture);
                    if (feed.frameMaterial != null) feed.frameMaterial.SetColor("_EmissionColor", Color.black);
                }
                ClearScreenTexture(wallTexture);
                ClearScreenTexture(minimapTexture);
                if (Root != null)
                {
                    foreach (var light in Root.GetComponentsInChildren<Light>(true))
                    {
                        if (light.name.StartsWith("Battery ")) continue;
                        if (!poweredLights.ContainsKey(light)) poweredLights.Add(light, light.enabled);
                        light.enabled = false;
                    }
                    foreach (var renderer in Root.GetComponentsInChildren<Renderer>(true))
                        foreach (var material in renderer.sharedMaterials)
                        {
                            if (material == null || !material.HasProperty("_EmissionColor") ||
                                material.name.StartsWith("Battery ") || material.name.StartsWith("M_Room_ExitSign")) continue;
                            if (!poweredEmission.ContainsKey(material)) poweredEmission.Add(material, material.GetColor("_EmissionColor"));
                            material.SetColor("_EmissionColor", Color.black);
                        }
                }
                if (alarmSource != null) { alarmSource.volume = 0f; alarmSource.Stop(); }
                if (alarmLight != null) alarmLight.intensity = 0f;
                if (alarmMaterial != null) alarmMaterial.SetColor("_EmissionColor", Color.black);
            }
            else
            {
                foreach (var light in poweredLights) if (light.Key != null) light.Key.enabled = light.Value;
                foreach (var material in poweredEmission) if (material.Key != null) material.Key.SetColor("_EmissionColor", material.Value);
                poweredLights.Clear();
                poweredEmission.Clear();
                foreach (var feed in feeds) { feed.nextRender = 0f; feed.captionTick = -1; }
                nextWallRender = nextMinimapRender = 0f;
                wallCaptionTick = -1;
            }
            if (overlayRoot != null) overlayRoot.gameObject.SetActive(powered);
            SetInfoPower(powered);
        }

        static void ClearScreenTexture(RenderTexture texture)
        {
            if (texture == null) return;
            var previous = RenderTexture.active;
            try
            {
                if (!texture.IsCreated()) texture.Create();
                RenderTexture.active = texture;
                GL.Clear(true, true, Color.black);
            }
            finally { RenderTexture.active = previous; }
        }

        /// <summary>Overlay quads in front of every screen (after BuildScreenSurfaces).</summary>
        void BuildScreenOverlays()
        {
            if (overlayRoot != null) Destroy(overlayRoot.gameObject);
            overlayRoot = new GameObject("Screen Overlays").transform;
            overlayRoot.SetParent(Root, true);
            EnsureOverlayMaterials();
            foreach (var s in screens)
            {
                if (s.kind == ScreenKind.Window) continue;   // a window, not a CCTV picture
                var rot = Quaternion.LookRotation(-s.normal, s.up);
                OverlayQuad(s, scanlineMaterial, 0.0012f, rot);
                OverlayQuad(s, noiseMaterial, 0.0018f, rot);
            }
        }

        void OverlayQuad(ScreenSurface s, Material material, float lift, Quaternion rot)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(go.GetComponent<Collider>());
            go.name = $"{s.kind} overlay";
            go.transform.SetParent(overlayRoot, true);
            go.transform.SetPositionAndRotation(s.center + s.normal * lift, rot);
            go.transform.localScale = new Vector3(s.width, s.height, 1f);
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.layer = RoomLayer;
        }

        void EnsureOverlayMaterials()
        {
            if (scanlineMaterial != null) return;
            // Scanlines (every other row darker) and a soft vignette, as alpha over black.
            const int w = 64, h = 256;
            scanlineTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "CCTV scanlines" };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = x / (w - 1f) * 2f - 1f, v = y / (h - 1f) * 2f - 1f;
                    float vignette = Mathf.Clamp01((u * u * 0.6f + v * v * 0.8f) - 0.15f) * 0.9f;
                    float line = (y % 2 == 0) ? screenScanlines : 0f;
                    px[y * w + x] = new Color(0f, 0f, 0f, Mathf.Clamp01(line + vignette));
                }
            scanlineTexture.SetPixels(px);
            scanlineTexture.Apply();
            scanlineMaterial = OverlayMaterial("CCTV scanlines", scanlineTexture, Color.black, false);

            // Noise: white speckles, the texture offset jumps every frame.
            const int n = 128;
            noiseTexture = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point, name = "CCTV noise" };
            var noise = new Color[n * n];
            var rng = new System.Random(11);
            for (int i = 0; i < noise.Length; i++)
            {
                float a = (float)rng.NextDouble();
                noise[i] = new Color(1f, 1f, 1f, a * a * screenNoise);
            }
            noiseTexture.SetPixels(noise);
            noiseTexture.Apply();
            noiseMaterial = OverlayMaterial("CCTV noise", noiseTexture, Color.black, true);
            noiseMaterial.SetTextureScale("_BaseMap", new Vector2(4f, 3f));
        }

        Material OverlayMaterial(string name, Texture texture, Color color, bool glow)
        {
            var m = new Material(litMaterial != null ? litMaterial : new Material(Shader.Find("Universal Render Pipeline/Lit"))) { name = name };
            m.SetTexture("_BaseMap", texture);
            m.SetColor("_BaseColor", color);
            m.SetFloat("_Smoothness", 0f);
            Matte(m);
            if (glow)
            {
                // Black base (the room lamps must not light the speckles up), a faint glow of its own.
                m.EnableKeyword("_EMISSION");
                m.SetTexture("_EmissionMap", texture);
                m.SetColor("_EmissionColor", new Color(0.35f, 0.35f, 0.35f));
            }
            MakeTransparent(m);
            ownedBoardMaterials.Add(m);
            return m;
        }

        /// <summary>No specular highlights or reflections: the ceiling lamps don't glare on it.</summary>
        internal static void Matte(Material m)
        {
            m.SetFloat("_Smoothness", 0f);
            m.SetFloat("_SpecularHighlights", 0f);
            m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            m.SetFloat("_EnvironmentReflections", 0f);
            m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        }

        /// <summary>The red beacon on the front wall, a red light that sweeps the room, and the looping sounds. Once, after Build.</summary>
        void SetupAtmosphere()
        {
            if (roomShell != null)
                foreach (var r in roomShell.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = r.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                        if (mats[i] != null && mats[i].name.StartsWith("M_Room_Alarm"))
                        {
                            alarmMaterial ??= new Material(mats[i]) { name = "Alarm beacon" };
                            alarmMaterial.EnableKeyword("_EMISSION");
                            mats[i] = alarmMaterial;
                            r.sharedMaterials = mats;
                            if (alarmLight == null)
                            {
                                alarmLight = new GameObject("Alarm Light").AddComponent<Light>();
                                alarmLight.transform.SetParent(Root, false);
                                alarmLight.transform.position = r.bounds.center + Root.forward * 0.3f;
                                alarmLight.type = LightType.Spot;
                                alarmLight.spotAngle = 70f;
                                alarmLight.range = 16f;
                                alarmLight.color = new Color(1f, 0.08f, 0.04f);
                                alarmLight.intensity = 0f;
                                alarmLight.shadows = LightShadows.None;
                                alarmLight.cullingMask = 1 << RoomLayer;
                                alarmLight.gameObject.layer = RoomLayer;
                            }
                        }
                }
            if (alarmMaterial != null) ownedBoardMaterials.Add(alarmMaterial);

            // No room tone: the old generated 50 Hz monitor hum was the buzz heard from the start of every game.
            alarmSource = SoundBank.NewSource(gameObject, loop: true);
            alarmSource.clip = SoundBank.Get("Sfx/room_alarm");
        }

        void AnimateAtmosphere()
        {
            UpdateRoomAudio();
            if (PowerOut)
            {
                if (alarmLight != null) alarmLight.intensity = 0f;
                if (alarmMaterial != null) alarmMaterial.SetColor("_EmissionColor", Color.black);
                if (alarmSource != null) alarmSource.volume = 0f;
                return;
            }
            float now = Time.unscaledTime;
            if (noiseMaterial != null)
                noiseMaterial.SetTextureOffset("_BaseMap", new Vector2(Random.value, Random.value));

            // Beacon: a rotating red sweep and a pulsing glow while the incident is on.
            // Red while an incident is on; yellow (slower, softer, no siren) when the evening's HEAT is above 90 %.
            bool yellow = !alarm && heatAlarm, beacon = alarm || yellow;
            var beaconColor = yellow ? new Color(1f, 0.75f, 0.05f) : new Color(1f, 0.08f, 0.04f);
            float pulse = beacon ? 0.5f + 0.5f * Mathf.Sin(now * Mathf.PI * 2f * (yellow ? 0.8f : 1.2f)) : 0f;
            if (alarmLight != null)
            {
                alarmLight.color = beaconColor;
                alarmLight.intensity = beacon ? (yellow ? 3f + 6f * pulse : 6f + 10f * pulse) : 0f;
                alarmLight.transform.rotation = Root.rotation * Quaternion.Euler(25f, now * (yellow ? 160f : 220f), 0f);
            }
            if (alarmMaterial != null) alarmMaterial.SetColor("_EmissionColor", beaconColor * (beacon ? 1f + 5f * pulse : 0f));

            if (alarmSource != null)
            {
                float target = alarm ? alarmVolume * SoundBank.SfxVolume : 0f;
                alarmSource.volume = Mathf.MoveTowards(alarmSource.volume, target, Time.unscaledDeltaTime * 0.5f);
                if (alarmSource.volume > 0f && !alarmSource.isPlaying) alarmSource.Play();
                if (alarmSource.volume <= 0f && alarmSource.isPlaying) alarmSource.Stop();
            }

            AdaptQuality();
        }

        /// <summary>When frames stay slow for 2 s, step the CCTV/wall/minimap refresh down; back up after 8 s of fast frames.</summary>
        void AdaptQuality()
        {
            if (!adaptiveQuality) return;
            smoothedFrame = Mathf.Lerp(smoothedFrame, Time.unscaledDeltaTime, 0.05f);
            if (smoothedFrame > slowFrameTime) { slowFor += Time.unscaledDeltaTime; fastFor = 0f; }
            else if (smoothedFrame < slowFrameTime * 0.7f) { fastFor += Time.unscaledDeltaTime; slowFor = 0f; }
            int level = qualityLevel;
            if (slowFor > 2f && level < 2) { level++; slowFor = 0f; fastFor = -20f; }   // stay down at least ~20 s
            if (fastFor > 8f && level > 0) { level--; fastFor = 0f; }
            if (level == qualityLevel) return;
            qualityLevel = level;
            deskFps = FeedFpsLevels[level];
            wallRefresh = WallFpsLevels[level];
            minimapRefresh = MinimapFpsLevels[level];
            rendersPerFrame = level == 2 ? 1 : 2;
            Debug.Log($"Crush Hour: control room quality {(level == 0 ? "full" : level == 1 ? "reduced" : "low")} " +
                      $"(desk feeds {deskFps} fps, wall {wallRefresh} fps, minimap {minimapRefresh} fps).");
        }

        /// <summary>The operator's own camera: no shadow pass (nothing in the room casts shadows).</summary>
        static void NoShadows(Camera cam)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            if (data != null) data.renderShadows = false;
        }

        /// <summary>CCTV cameras skip shadows, post-processing and anti-aliasing (cheaper).</summary>
        void CheapCamera(Camera cam)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null) return;
            data.renderShadows = false;
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
            LeanRenderer(cam);
        }

        [Tooltip("Renderer (index in the URP asset's renderer list) for the CCTV, video wall and minimap cameras: PC_Renderer_CCTV, without SSAO. -1 = the default renderer.")]
        public int cctvRendererIndex = 1;

        /// <summary>
        /// Off-screen cameras: the renderer without SSAO (no depth-normals prepass and AO pass per CCTV render) and no
        /// copies of the depth and colour buffers (nothing they draw reads them).
        /// </summary>
        void LeanRenderer(Camera cam)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null) return;
            var asset = UniversalRenderPipeline.asset;
            if (cctvRendererIndex >= 0 && asset != null && cctvRendererIndex < asset.rendererDataList.Length)
                data.SetRenderer(cctvRendererIndex);
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.requiresColorOption = CameraOverrideOption.Off;
        }

        // ---------------------------------------------------------------- Sounds

        /// <summary>Chair creaks fade out at the end of their slice; the PTZ motor runs while the focused camera turns or zooms.</summary>
        void UpdateRoomAudio()
        {
            float dt = Time.unscaledDeltaTime;
            if (chairSource != null && chairSource.isPlaying && chairStopAt >= 0f)
            {
                float left = chairStopAt - Time.unscaledTime;
                if (left <= 0f) { chairSource.Stop(); chairStopAt = -1f; }
                else if (left < 0.15f) chairSource.volume *= left / 0.15f;
            }
            var motorClip = SoundBank.Get("Sfx/ptz_motor_loop");
            if (motorClip == null) return;
            if (ptzMotor == null)
            {
                ptzMotor = SoundBank.NewSource(gameObject, loop: true);
                ptzMotor.clip = motorClip;
            }
            bool turning = ptzSpeed > 1.5f && !PowerOut;
            float target = turning ? 0.22f * SoundBank.SfxVolume : 0f;
            ptzMotor.volume = Mathf.MoveTowards(ptzMotor.volume, target, dt * (turning ? 3f : 1.5f));
            ptzMotor.pitch = Mathf.Lerp(ptzMotor.pitch <= 0f ? 1f : ptzMotor.pitch, 0.85f + Mathf.Min(ptzSpeed / 90f, 0.4f), dt * 6f);
            if (ptzMotor.volume > 0.001f && !ptzMotor.isPlaying)
            {
                ptzMotor.time = Random.Range(0f, motorClip.length * 0.7f);
                ptzMotor.Play();
            }
            else if (ptzMotor.volume <= 0.001f && ptzMotor.isPlaying) ptzMotor.Stop();
        }

        /// <summary>A short random slice of the office-chair creaks recording (sit, stand, rolling).</summary>
        internal void PlayChairCreak(float volume)
        {
            var clip = SoundBank.Get("Sfx/chair_creaks");
            if (clip == null || SoundBank.SfxVolume <= 0f) return;
            if (chairSource == null) chairSource = SoundBank.NewSource(gameObject);
            chairSource.clip = clip;
            chairSource.volume = volume * SoundBank.SfxVolume;
            chairSource.pitch = Random.Range(0.92f, 1.08f);
            chairSource.time = Random.Range(0f, Mathf.Max(0f, clip.length - 1f));
            chairSource.Play();
            chairStopAt = Time.unscaledTime + Random.Range(0.45f, 0.8f);
        }

        /// <summary>A room sound (board, breaker, door, footsteps): "Sfx/door", or a prefix with numbered variants ("Sfx/step").</summary>
        internal void PlayRoomSound(string name, float volume = 1f, float pitchJitter = 0f)
        {
            var clip = SoundBank.Get(name);
            if (clip == null) clip = SoundBank.Any(name);
            if (clip == null) return;
            if (roomSfx == null) roomSfx = SoundBank.NewSource(gameObject);
            roomSfx.pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
            SoundBank.Play(roomSfx, clip, volume);
        }
    }
}
