using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: the room's side of the walkie-talkie battery. The game (CrushHourGame.Battery) owns the charge
    /// and sets <see cref="BatteryFraction"/> / <see cref="BatteryDead"/> every frame; the room shows it (the walkie's
    /// little screen, its LED, the charger's display) and handles the two things you do with your hands:
    /// <list type="bullet">
    /// <item>the charger on the desk, right of the board: E (seated, aiming at it) puts the radio on it or takes it back
    /// (<see cref="RadioDocked"/>, <see cref="DockChanged"/>);</item>
    /// <item>the spare batteries on the shelf at the back of the room: on foot (C), E takes one
    /// (<see cref="SparesOnShelf"/>, <see cref="SpareTaken"/>).</item>
    /// </list>
    /// Also the RESOURCES info screen (<see cref="ResourceTitle"/>, <see cref="ResourceText"/>), filled by the game.
    /// </summary>
    public partial class ControlRoom
    {
        [Header("Radio battery")]
        [Tooltip("ChargerDock.obj from Assets/Models/ControlRoom. Without it the charger is built from boxes.")]
        public GameObject chargerModel;

        public TextMesh ResourceTitle { get; private set; }
        public TextMesh ResourceText { get; private set; }

        /// <summary>Set by the game every frame: the radio's charge (0–1) and whether it is flat.</summary>
        [NonSerialized] public float BatteryFraction = 1f;
        [NonSerialized] public bool BatteryDead;
        /// <summary>Spare batteries left on the shelf (the game sets it at the start of a round).</summary>
        [NonSerialized] public int SparesOnShelf;

        public bool RadioDocked { get; private set; }
        /// <summary>E was used by the charger or the shelf this frame (so it doesn't also focus a screen).</summary>
        public bool BatteryInteractionConsumed { get; private set; }
        public event Action<bool> DockChanged;
        public event Action SpareTaken;

        // Room-local places: the charger on the desk right of the board (operator's right is -X), the shelf on the
        // side wall at the back of the room, clear of the service door and the window.
        static readonly Vector3 DockPos = new(-0.80f, 0.75f, 2.93f);
        static readonly Vector3 ShelfPos = new(5.84f, 1.10f, 7.4f);

        Transform dock, shelf, dockedWalkie;
        Material dockLed, dockScreenMaterial;
        TextMesh dockText, walkieScreenText;
        readonly List<GameObject> spareViews = new();
        int sparesShown = -1;

        void SetupBatteryProps()
        {
            if (Root == null) return;

            // ---- the charger
            if (chargerModel != null)
            {
                var go = Spawn(chargerModel, "Radio Charger", DockPos, 0f);
                dock = go != null ? go.transform : null;
            }
            if (dock == null)
            {
                dock = new GameObject("Radio Charger").transform;
                dock.SetParent(Root, false);
                dock.localPosition = DockPos;
                var body = RoomMaterial("M_Charger_Body");
                Prim(dock, PrimitiveType.Cube, body, new Vector3(0f, 0.0225f, 0f), new Vector3(0.13f, 0.045f, 0.10f), Quaternion.identity);
                Prim(dock, PrimitiveType.Cube, body, new Vector3(0f, 0.075f, -0.03f), new Vector3(0.09f, 0.06f, 0.04f), Quaternion.identity);
                Prim(dock, PrimitiveType.Cube, RoomMaterial("M_Charger_Slot"), new Vector3(0f, 0.0455f, 0.005f), new Vector3(0.075f, 0.002f, 0.05f), Quaternion.identity).name = "Charger_Slot";
                Prim(dock, PrimitiveType.Cube, RoomMaterial("M_Charger_LED"), new Vector3(0.042f, 0.024f, 0.0505f), new Vector3(0.01f, 0.01f, 0.002f), Quaternion.identity).name = "Charger_LED";
            }
            // the LED gets its own material (it blinks while charging)
            foreach (var renderer in dock.GetComponentsInChildren<Renderer>(true))
            {
                var shared = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < shared.Length; i++)
                {
                    string name = shared[i] != null ? shared[i].name : "";
                    if (!name.StartsWith("M_Charger_LED")) continue;
                    if (dockLed == null)
                    {
                        dockLed = new Material(shared[i]) { name = "Charger LED" };
                        dockLed.EnableKeyword("_EMISSION");
                        ownedBoardMaterials.Add(dockLed);
                    }
                    shared[i] = dockLed;
                    changed = true;
                }
                if (changed) renderer.sharedMaterials = shared;
            }
            // the charger's little display: "CHARGING 64%"
            dockText = InfoText(dock, "Charger display", new Vector3(-0.018f, 0.024f, 0.0525f), 0.009f, TextAnchor.MiddleCenter);
            dockText.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);   // TextMesh reads from -Z: face the operator (+Z)
            dockText.alignment = TextAlignment.Center;

            // the radio standing in the charger (a second copy of the hand model), shown while docked
            if (walkieModel != null)
            {
                var copy = Instantiate(walkieModel, dock);
                copy.name = "Walkie-talkie (charging)";
                foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
                {
                    var shared = renderer.sharedMaterials;
                    for (int i = 0; i < shared.Length; i++) shared[i] = RoomMaterial(shared[i] != null ? shared[i].name : "");
                    renderer.sharedMaterials = shared;
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                }
                dockedWalkie = copy.transform;
                dockedWalkie.localPosition = new Vector3(0f, 0.05f, 0.0f);   // the radio's base (y -0.004) in the slot (top 0.0455)
                dockedWalkie.localRotation = Quaternion.Euler(-8f, 0f, 0f);   // leaning back a little, screen to the operator
                copy.SetActive(false);
            }
            SetLayer(dock.gameObject, RoomLayer);

            // ---- the shelf with the spare batteries
            shelf = new GameObject("Battery Shelf").transform;
            shelf.SetParent(Root, false);
            shelf.localPosition = ShelfPos;
            var plank = RoomMaterial("M_Room_Panel");
            Prim(shelf, PrimitiveType.Cube, plank, new Vector3(0f, 0f, 0f), new Vector3(0.28f, 0.025f, 0.6f), Quaternion.identity);
            Prim(shelf, PrimitiveType.Cube, plank, new Vector3(0.12f, -0.12f, -0.25f), new Vector3(0.02f, 0.22f, 0.02f), Quaternion.identity);
            Prim(shelf, PrimitiveType.Cube, plank, new Vector3(0.12f, -0.12f, 0.25f), new Vector3(0.02f, 0.22f, 0.02f), Quaternion.identity);
            var sign = InfoText(shelf, "Shelf label", new Vector3(-0.15f, 0.12f, 0f), 0.035f, TextAnchor.MiddleCenter);
            sign.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);   // facing into the room (-X)
            sign.alignment = TextAlignment.Center;
            sign.color = new Color(0.85f, 0.79f, 0.6f);
            sign.text = "SPARE\nRADIO BATTERIES";
            SetLayer(shelf.gameObject, RoomLayer);
            sparesShown = -1;
        }

        /// <summary>A new round: radio back in hand, battery display reset (the game sets the values right after).</summary>
        public void ResetBattery()
        {
            if (RadioDocked) { RadioDocked = false; if (dockedWalkie != null) dockedWalkie.gameObject.SetActive(false); }
            BatteryFraction = 1f;
            BatteryDead = false;
            sparesShown = -1;
        }

        void RefreshSpareViews()
        {
            if (shelf == null || sparesShown == SparesOnShelf) return;
            sparesShown = SparesOnShelf;
            foreach (var view in spareViews) if (view != null) Destroy(view);
            spareViews.Clear();
            var body = RoomMaterial("M_Walkie_Body");
            var accent = RoomMaterial("M_Walkie_Accent");
            for (int i = 0; i < SparesOnShelf; i++)
            {
                var pack = new GameObject($"Spare battery {i + 1}").transform;
                pack.SetParent(shelf, false);
                pack.localPosition = new Vector3(0f, 0.045f, -0.12f + i * 0.12f);
                Prim(pack, PrimitiveType.Cube, body, Vector3.zero, new Vector3(0.05f, 0.065f, 0.035f), Quaternion.identity);
                Prim(pack, PrimitiveType.Cube, accent, new Vector3(-0.026f, 0.005f, 0f), new Vector3(0.002f, 0.025f, 0.03f), Quaternion.identity);
                SetLayer(pack.gameObject, RoomLayer);
                spareViews.Add(pack.gameObject);
            }
        }

        /// <summary>LateUpdate, after the power interaction: aiming at the charger (seated) or the shelf (on foot).</summary>
        void ProcessBatteryInteraction()
        {
            BatteryInteractionConsumed = false;
            RefreshSpareViews();
            UpdateDockDisplay();
            if (dock == null || !lookEnabled || Focused || radioOpen || !Application.isFocused || OperatorCamera == null) return;
            var keyboard = Keyboard.current;
            bool pressed = keyboard != null && keyboard.eKey.wasPressedThisFrame;

            if (!OnFoot && AimingAt(DockPos + new Vector3(0f, 0.05f, 0f), new Vector3(0.16f, 0.14f, 0.13f), 1.6f))
            {
                BatteryInteractionConsumed = true;
                int percent = Mathf.RoundToInt(BatteryFraction * 100f);
                powerPrompt = PowerOut
                    ? $"CHARGER — no power  ({percent}%)" + (RadioDocked ? "   |   E — Take the radio" : "")
                    : RadioDocked ? $"E — Take the radio off the charger  ({percent}%)" : $"E — Put the radio on the charger  ({percent}%, +2%/s, unusable while charging)";
                if (pressed)
                {
                    RadioDocked = !RadioDocked;
                    if (dockedWalkie != null) dockedWalkie.gameObject.SetActive(RadioDocked);
                    if (breakerAudio != null && breakerClick != null) breakerAudio.PlayOneShot(breakerClick, 0.6f);
                    DockChanged?.Invoke(RadioDocked);
                }
                return;
            }

            if (OnFoot && shelf != null && AimingAt(ShelfPos + new Vector3(0f, 0.05f, 0f), new Vector3(0.35f, 0.3f, 0.7f), 1.9f))
            {
                BatteryInteractionConsumed = true;
                if (SparesOnShelf <= 0) { powerPrompt = "SPARE BATTERIES — none left"; return; }
                powerPrompt = $"E — Swap in a spare radio battery (100%)   |   {SparesOnShelf} on the shelf";
                if (pressed)
                {
                    SparesOnShelf--;
                    if (breakerAudio != null && breakerClick != null) breakerAudio.PlayOneShot(breakerClick, 0.6f);
                    SpareTaken?.Invoke();
                }
            }
        }

        Color BatteryColor(float fraction) =>
            fraction <= 0.10f ? new Color(1f, 0.25f, 0.2f) : fraction <= 0.25f ? new Color(1f, 0.8f, 0.2f) : new Color(0.45f, 0.95f, 0.5f);

        /// <summary>The LED on top of the radio: red while talking; else blinking yellow below 25 %, red below 10 %.</summary>
        Color WalkieLedColor()
        {
            if (radioOpen && !BatteryDead) return new Color(1f, 0.1f, 0.05f) * 3f;
            float now = Time.unscaledTime;
            if (BatteryDead) return Color.black;
            if (BatteryFraction <= 0.10f) return Mathf.Repeat(now, 0.5f) < 0.25f ? new Color(1f, 0.1f, 0.05f) * 3f : Color.black;
            if (BatteryFraction <= 0.25f) return Mathf.Repeat(now, 1.2f) < 0.4f ? new Color(1f, 0.7f, 0.05f) * 2.5f : Color.black;
            return Color.black;
        }

        /// <summary>The walkie's screen: "BAT 64%" and a bar, coloured by the charge.</summary>
        void UpdateWalkieScreen()
        {
            if (walkie == null) return;
            if (walkieScreenText == null)
            {
                // Walkie_Screen: 4 × 2.6 cm at y 0.094–0.12, facing +Z, 1.95 cm in front of the body's centre.
                walkieScreenText = InfoText(walkie, "Walkie battery display", new Vector3(0f, 0.107f, 0.0215f), 0.0062f, TextAnchor.MiddleCenter);
                walkieScreenText.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                walkieScreenText.alignment = TextAlignment.Center;
            }
            int percent = Mathf.RoundToInt(BatteryFraction * 100f);
            int cells = Mathf.Clamp(Mathf.RoundToInt(BatteryFraction * 6f), 0, 6);
            string text = BatteryDead ? "NO BATT" : $"BAT {percent}%\n[{new string('|', cells)}{new string('.', 6 - cells)}]";
            if (walkieScreenText.text != text) walkieScreenText.text = text;
            var color = BatteryDead ? new Color(0.5f, 0.15f, 0.12f) : BatteryColor(BatteryFraction);
            if (walkieScreenText.color != color) walkieScreenText.color = color;
        }

        /// <summary>The charger: LED green (full) / pulsing green (charging) / off; display "CHARGING 64%".</summary>
        void UpdateDockDisplay()
        {
            if (dock == null) return;
            bool charging = RadioDocked && !PowerOut && BatteryFraction < 0.999f;
            if (dockLed != null)
            {
                Color led = PowerOut || !RadioDocked ? Color.black
                    : charging ? new Color(0.1f, 1f, 0.3f) * (1f + 2f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f)))
                    : new Color(0.1f, 1f, 0.3f) * 3f;
                dockLed.SetColor("_EmissionColor", led);
            }
            if (dockText != null)
            {
                string text = PowerOut ? "" : !RadioDocked ? "READY" : charging ? $"CHG {Mathf.RoundToInt(BatteryFraction * 100f)}%" : "FULL";
                if (dockText.text != text) dockText.text = text;
                var color = RadioDocked ? BatteryColor(BatteryFraction) : new Color(0.5f, 0.6f, 0.65f);
                if (dockText.color != color) dockText.color = color;
            }
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            // Scenes made before the charger existed pick it up without rerunning the scene tool.
            if (chargerModel == null)
                chargerModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/ControlRoom/ChargerDock.obj");
        }
#endif
    }
}
