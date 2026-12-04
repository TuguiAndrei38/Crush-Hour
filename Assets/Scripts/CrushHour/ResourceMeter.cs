using System;
using UnityEngine;

namespace CrushHour
{
    public enum ResourceLevel { Ok, Low, Critical, Empty }

    /// <summary>
    /// Week 9, resources: one limited thing the player has to manage (the radio battery first). A value between 0 and
    /// <see cref="max"/>, with a "low" and a "critical" threshold (fractions of the maximum). Crossing a threshold on the
    /// way down raises <see cref="OnLow"/>, <see cref="OnCritical"/> or <see cref="OnEmpty"/> once; going back above it
    /// re-arms it. <see cref="Tick"/> counts the seconds spent at or below "critical" (for the debrief). Pure: only
    /// Mathf from Unity, so it runs headless.
    /// </summary>
    public sealed class ResourceMeter
    {
        public readonly string name;
        public readonly float max, low, critical;
        public float Value { get; private set; }
        /// <summary>Seconds spent at or below the critical threshold (only counted by <see cref="Tick"/>).</summary>
        public float CriticalTime { get; private set; }
        public event Action OnLow, OnCritical, OnEmpty;

        ResourceLevel lastLevel;

        public ResourceMeter(string name, float max, float start, float low, float critical)
        {
            this.name = name;
            this.max = Mathf.Max(0.0001f, max);
            this.low = low;
            this.critical = critical;
            Value = Mathf.Clamp(start, 0f, this.max);
            lastLevel = Level;
        }

        public float Fraction => Value / max;
        public int Percent => Mathf.RoundToInt(Fraction * 100f);

        public ResourceLevel Level => Value <= 0f ? ResourceLevel.Empty
            : Fraction <= critical ? ResourceLevel.Critical
            : Fraction <= low ? ResourceLevel.Low
            : ResourceLevel.Ok;

        public bool IsLow => Level != ResourceLevel.Ok;
        public bool IsCritical => Level == ResourceLevel.Critical || Level == ResourceLevel.Empty;
        public bool IsEmpty => Value <= 0f;

        /// <summary>Changes the value by <paramref name="amount"/> (negative = use), clamped to 0..max. Returns the change made.</summary>
        public float Add(float amount)
        {
            float before = Value;
            Value = Mathf.Clamp(Value + amount, 0f, max);
            Notify();
            return Value - before;
        }

        public void Set(float value)
        {
            Value = Mathf.Clamp(value, 0f, max);
            Notify();
        }

        /// <summary>Time passing (game time, not in pause): counts the seconds in critical.</summary>
        public void Tick(float dt)
        {
            if (dt > 0f && IsCritical) CriticalTime += dt;
        }

        void Notify()
        {
            var level = Level;
            if (level > lastLevel)
            {
                if (level >= ResourceLevel.Low && lastLevel < ResourceLevel.Low) OnLow?.Invoke();
                if (level >= ResourceLevel.Critical && lastLevel < ResourceLevel.Critical) OnCritical?.Invoke();
                if (level == ResourceLevel.Empty) OnEmpty?.Invoke();
            }
            lastLevel = level;
        }

        /// <summary>"[#######---]" for the info screen (rich text not included).</summary>
        public string Bar(int cells = 10)
        {
            int full = Mathf.Clamp(Mathf.RoundToInt(Fraction * cells), 0, cells);
            return "[" + new string('#', full) + new string('-', cells - full) + "]";
        }

        /// <summary>Green, yellow below "low", red at "critical" (blinking is up to the screen).</summary>
        public Color LevelColor => Level switch
        {
            ResourceLevel.Ok => new Color(0.45f, 0.95f, 0.5f),
            ResourceLevel.Low => new Color(1f, 0.8f, 0.2f),
            _ => new Color(1f, 0.3f, 0.25f),
        };
    }
}
