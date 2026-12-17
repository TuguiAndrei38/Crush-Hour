using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Week 9, resources: the walkie-talkie battery (control room only; top-down scenes are unchanged).
    /// <list type="bullet">
    /// <item>Starts at <see cref="DifficultySettings.radioBattery"/> (100 / 80 / 65 %). Every order sent costs 3 %, every
    /// time the wheel is opened 0.5 %; only during the show (Live), nothing in Planning or in pause. An open wheel costs
    /// nothing while it stays open.</item>
    /// <item>Below 25 %: an order arrives 1–2 s late with more static, and 1 in 10 is lost ("…say again, you're breaking
    /// up"). Below 10 %: half the non-evacuation orders are greyed out ("weak signal") and static hisses while the
    /// wheel is open. At 0 %: the radio is dead; the board, the cameras and clicks through the screens still work.</item>
    /// <item>Charging: the charger right of the board (E, seated) takes the radio and charges it at 2 %/s of show time;
    /// it can't be used meanwhile, and a power cut stops the charging. Or a spare battery from the shelf at the back of
    /// the room (on foot, E): 100 % at once, <see cref="DifficultySettings.spareBatteries"/> per round (1 / 1 / 0).</item>
    /// </list>
    /// The RESOURCES desk screen shows it; the debrief has a "Radio battery" row (orders lost, seconds below 10 %).
    /// </summary>
    public partial class CrushHourGame
    {
        const float OrderDrain = 3f, WheelDrain = 0.5f, ChargePerSecond = 2f, LostOrderChance = 0.1f;

        struct PendingOrder
        {
            public float at;
            public Action action;
            public int unit;
        }

        ResourceMeter radioBattery;
        readonly List<PendingOrder> pendingOrders = new();
        int ordersLost, ordersDelayed, sparesUsed;
        bool batteryHooked, runningDelayedOrder;
        float resourceScreenTimer;
        AudioSource staticLoop;
        AudioClip staticClip, longStaticClip;

        bool BatteryOn => InControlRoom && radioBattery != null;
        bool RadioDocked => InControlRoom && controlRoom.RadioDocked;

        /// <summary>NewGame (control room): a fresh battery for the difficulty, spares back on the shelf.</summary>
        void SetupBattery()
        {
            pendingOrders.Clear();
            ordersLost = ordersDelayed = sparesUsed = 0;
            if (!InControlRoom) { radioBattery = null; return; }
            radioBattery = new ResourceMeter("Radio battery", 100f, difficultySettings.radioBattery, 0.25f, 0.10f);
            radioBattery.OnLow += () =>
            {
                Log("Radio battery low (25%): orders may come through late or get lost. Charge it on the dock right of the board.", Severity.Warning);
                controlRoom.WallBanner("RADIO BATTERY LOW", new Color(1f, 0.8f, 0.2f), 2.5f);
            };
            radioBattery.OnCritical += () => Log("Radio battery critical (10%): weak signal, only half the orders get through.", Severity.Danger);
            radioBattery.OnEmpty += () =>
            {
                ShowBanner("RADIO DEAD", "Put it on the charger right of the board (E), or swap in a spare battery from the shelf at the back (C to stand up).", Severity.Danger);
                Log("The radio is dead.", Severity.Danger);
            };
            controlRoom.ResetBattery();
            controlRoom.SparesOnShelf = difficultySettings.spareBatteries;
            if (!batteryHooked)
            {
                batteryHooked = true;
                controlRoom.DockChanged += OnRadioDocked;
                controlRoom.SpareTaken += OnSpareTaken;
            }
            PushBatteryToRoom();
        }

        void OnRadioDocked(bool docked)
        {
            if (radioBattery == null) return;
            if (docked)
            {
                if (radioStage != RadioStage.Closed) CloseRadio();
                Log($"Radio on the charger ({radioBattery.Percent}%). No radio orders until you take it back.", Severity.Info);
            }
            else Log($"Radio back in hand ({radioBattery.Percent}%).", Severity.Info);
        }

        void OnSpareTaken()
        {
            if (radioBattery == null) return;
            sparesUsed++;
            radioBattery.Set(radioBattery.max);
            Log("Fresh battery in the radio: 100%.", Severity.Good);
        }

        /// <summary>V pressed: can the wheel open? (Not on the charger, not flat.)</summary>
        bool RadioUsable()
        {
            if (!BatteryOn) return true;
            if (RadioDocked) { Log("The radio is on the charger: take it back first (E on the charger).", Severity.Info); return false; }
            if (radioBattery.IsEmpty) { Log("The radio is dead: charge it or swap the battery.", Severity.Warning); PlayLongStatic(0.5f); return false; }
            return true;
        }

        void DrainRadio(float percent)
        {
            if (!BatteryOn || phase != Phase.Live || TutorialActive) return;
            radioBattery.Add(-percent);
        }

        /// <summary>A choice on the wheel. Sub-wheels open as before; an order costs battery and, when low, comes late or not at all.</summary>
        void RunRadioItem(RadioItem item)
        {
            bool order = radioStage != RadioStage.Target && !item.submenu;
            if (!order || !BatteryOn) { item.action?.Invoke(); return; }
            DrainRadio(OrderDrain);
            if (phase == Phase.Live && radioBattery.Fraction <= radioBattery.low)
            {
                pendingOrders.Add(new PendingOrder { at = Time.unscaledTime + 1f + (float)rng.NextDouble(), action = item.action, unit = radioUnit });
                ordersDelayed++;
                CloseRadio();
                PlayLongStatic(0.35f);
                return;
            }
            item.action?.Invoke();
        }

        /// <summary>Below 10 %: every second order that isn't an evacuation is greyed out.</summary>
        void ApplyWeakSignal()
        {
            if (!BatteryOn || radioBattery.Fraction > radioBattery.critical) return;
            int n = 0;
            foreach (var item in radioItems)
            {
                if (item.label.StartsWith("EVACUATE") || !item.enabled) continue;
                if (n++ % 2 == 1)
                {
                    item.enabled = false;
                    item.reason = "weak signal";
                }
            }
        }

        /// <summary>Every frame in the control room: charging, late orders, static, what the room shows.</summary>
        void UpdateBattery()
        {
            if (!BatteryOn) return;
            float dt = phase == Phase.Live && !paused && !TutorialActive ? Time.deltaTime * Speeds[speedIndex] : 0f;
            if (dt > 0f)
            {
                if (controlRoom.RadioDocked && !controlRoom.PowerOut) radioBattery.Add(ChargePerSecond * dt);
                radioBattery.Tick(dt);
            }

            for (int k = pendingOrders.Count - 1; k >= 0; k--)
            {
                var pending = pendingOrders[k];
                if (Time.unscaledTime < pending.at || paused) continue;
                pendingOrders.RemoveAt(k);
                if (phase != Phase.Live) continue;
                if (rng.NextDouble() < LostOrderChance)
                {
                    ordersLost++;
                    string who = pending.unit >= 0 && pending.unit < units.Count ? RadioName(units[pending.unit]) : "Radio";
                    Log($"{who}: …say again, you're breaking up.", Severity.Warning);
                    PlayLongStatic(0.6f);
                    continue;
                }
                PlayRadioClick();
                runningDelayedOrder = true;
                try { pending.action?.Invoke(); }
                finally { runningDelayedOrder = false; }
            }

            // Hiss while the wheel is open on a nearly flat battery.
            bool hiss = radioStage != RadioStage.Closed && !radioBattery.IsEmpty && radioBattery.Fraction <= radioBattery.critical;
            if (hiss || (staticLoop != null && staticLoop.isPlaying))
            {
                EnsureStaticLoop();
                if (hiss && !staticLoop.isPlaying) staticLoop.Play();
                else if (!hiss && staticLoop.isPlaying) staticLoop.Stop();
            }

            PushBatteryToRoom();
            resourceScreenTimer -= Time.unscaledDeltaTime;
            if (resourceScreenTimer <= 0f)
            {
                resourceScreenTimer = 0.5f;
                UpdateResourceScreen();
            }
        }

        void PushBatteryToRoom()
        {
            controlRoom.BatteryFraction = radioBattery.Fraction;
            controlRoom.BatteryDead = radioBattery.IsEmpty;
        }

        /// <summary>The RESOURCES screen on the desk: the battery bar, where the radio is, spares, orders lost.</summary>
        void UpdateResourceScreen()
        {
            var text = controlRoom.ResourceText;
            if (text == null) return;
            var b = radioBattery;
            bool blink = b.IsCritical && Mathf.Repeat(Time.unscaledTime, 1f) < 0.5f;
            string color = ColorUtility.ToHtmlStringRGB(blink ? new Color(0.5f, 0.15f, 0.12f) : b.LevelColor);
            string where = controlRoom.RadioDocked ? (controlRoom.PowerOut ? "ON DOCK (no power)" : "CHARGING") : b.IsEmpty ? "DEAD" : "IN HAND";
            string body =
                BudgetResourceLine() + "\n" +
                $"RADIO  <color=#{color}>{b.Bar()} {b.Percent}%</color>\n" +
                $"<color=#c8d0dc>{where}</color>\n" +
                $"SPARES {controlRoom.SparesOnShelf}   LOST {ordersLost}\n" +
                PoliceResourceLines() + "\n" +
                MedicalResourceLines();
            if (text.text != body) text.text = body;
        }

        /// <summary>Debrief row, or null outside the control room.</summary>
        string BatterySummary => !BatteryOn ? null
            : $"{radioBattery.Percent}% left, {ordersLost} order{(ordersLost == 1 ? "" : "s")} lost, {ordersDelayed} delayed, {Mathf.RoundToInt(radioBattery.CriticalTime)} s below 10%" +
              (sparesUsed > 0 ? $", {sparesUsed} spare used" : "");

        // ---------------------------------------------------------------- Static

        void EnsureStaticLoop()
        {
            if (staticLoop != null) return;
            staticLoop = cam.gameObject.AddComponent<AudioSource>();
            staticLoop.playOnAwake = false;
            staticLoop.loop = true;
            staticLoop.spatialBlend = 0f;
            staticLoop.volume = 0.12f;
            const int rate = 22050;
            var data = new float[rate];
            var r = new System.Random(11);
            float smooth = 0f;
            for (int i = 0; i < data.Length; i++)
            {
                smooth = Mathf.Lerp(smooth, (float)r.NextDouble() * 2f - 1f, 0.6f);
                float crackle = r.NextDouble() < 0.002 ? 0.9f : 0f;
                data[i] = smooth * 0.6f + crackle;
            }
            staticClip = AudioClip.Create("Radio hiss", data.Length, 1, rate, false);
            staticClip.SetData(data, 0);
            staticLoop.clip = staticClip;
        }

        /// <summary>A longer burst of static (late or lost orders, a dead radio).</summary>
        void PlayLongStatic(float volume)
        {
            if (longStaticClip == null)
            {
                const int rate = 22050;
                int length = rate * 6 / 10;
                var data = new float[length];
                var r = new System.Random(5);
                for (int i = 0; i < length; i++)
                {
                    float t = i / (float)length;
                    float envelope = Mathf.Min(1f, t * 12f) * (1f - t);
                    data[i] = ((float)r.NextDouble() * 2f - 1f) * envelope * 0.8f;
                }
                longStaticClip = AudioClip.Create("Radio static (long)", length, 1, rate, false);
                longStaticClip.SetData(data, 0);
            }
            PlayRadioClick();   // makes sure the radio's AudioSource exists
            radioAudio.PlayOneShot(longStaticClip, volume);
        }
    }
}
