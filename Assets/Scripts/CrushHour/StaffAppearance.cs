using UnityEngine;

namespace CrushHour
{
    /// <summary>The uniformed character is a child of the unit so its animations never turn the command arrows.</summary>
    public sealed class StaffAppearance : MonoBehaviour
    {
        [SerializeField] Animator animator;
        [SerializeField] Renderer cap;
        public Renderer Cap => cap;

        static readonly int Idle = Animator.StringToHash("Base Layer.idle");
        static readonly int Walk = Animator.StringToHash("Base Layer.walk");
        static readonly int Run = Animator.StringToHash("Base Layer.run");
        int state;

        public void ShowMotion(Vector2 heading, float walkSpeed, float timeScale)
        {
            if (heading.sqrMagnitude > 0.001f)
                transform.localRotation = Quaternion.LookRotation(new Vector3(heading.x, 0f, heading.y));

            int next = walkSpeed <= 0f ? Idle : walkSpeed > 3.2f ? Run : Walk;
            animator.speed = timeScale;
            if (state == next || !animator.isActiveAndEnabled) return;
            animator.CrossFadeInFixedTime(next, 0.14f);
            state = next;
        }
    }
}
