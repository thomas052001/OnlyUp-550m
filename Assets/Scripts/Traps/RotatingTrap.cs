using UnityEngine;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Reusable rotation / PingPong swing driver with phase offset and optional knockback-on-trigger
    /// (used by CrossWoodTrap and reusable on any rotating hazard).
    /// </summary>
    public class RotatingTrap : TrapBase
    {
        public enum MotionMode
        {
            Continuous,
            PingPongSwing
        }

        [Header("Rotation Settings")]
        [SerializeField] private MotionMode motionMode = MotionMode.Continuous;

        [Tooltip("Target transform to rotate (defaults to this transform if left empty).")]
        [SerializeField] private Transform rotatingTarget;

        [Tooltip("Rotation axis in local (or world) space. Default Y = horizontal spinner.")]
        [SerializeField] private Vector3 rotationAxis = Vector3.up;

        [Tooltip("Rotation speed in degrees/sec (Continuous) or cycle speed (PingPong).")]
        [SerializeField] private float rotationSpeed = 75f;

        [Tooltip("Max swing angle in degrees (+/-) for PingPongSwing mode.")]
        [SerializeField] private float swingMaxAngle = 70f;

        [Tooltip("Phase offset in seconds to stagger multiple rotating traps.")]
        [SerializeField] private float phaseOffset = 0f;

        [Tooltip("If true, knocks back players touching trigger colliders on this object.")]
        [SerializeField] private bool enableKnockbackOnTrigger = true;

        private Quaternion _initialLocalRotation;
        private float _elapsed;

        public Vector3 RotationAxis { get => rotationAxis; set => rotationAxis = value; }
        public float RotationSpeed { get => rotationSpeed; set => rotationSpeed = value; }
        public float PhaseOffset { get => phaseOffset; set => phaseOffset = value; }
        public MotionMode Mode { get => motionMode; set => motionMode = value; }

        public void SetRotatingTarget(Transform target)
        {
            rotatingTarget = target;
        }

        private void Awake()
        {
            if (rotatingTarget == null)
            {
                rotatingTarget = transform;
            }
            _initialLocalRotation = rotatingTarget.localRotation;
        }

        private void Update()
        {
            if (rotatingTarget == null)
                return;

            Vector3 axis = rotationAxis.sqrMagnitude > 0.0001f ? rotationAxis.normalized : Vector3.up;
            _elapsed += Time.deltaTime;
            float t = _elapsed + phaseOffset;

            if (motionMode == MotionMode.Continuous)
            {
                float angle = t * rotationSpeed;
                rotatingTarget.localRotation = _initialLocalRotation * Quaternion.AngleAxis(angle, axis);
            }
            else
            {
                float radPerSec = (rotationSpeed * Mathf.Deg2Rad);
                float angle = Mathf.Sin(t * radPerSec) * swingMaxAngle;
                rotatingTarget.localRotation = _initialLocalRotation * Quaternion.AngleAxis(angle, axis);
            }
        }

        protected override bool IsTrapHazardActive()
        {
            return enableKnockbackOnTrigger;
        }

        protected override Vector3 ComputeKnockbackDirection(GameObject playerObj, Collider hitCollider)
        {
            // Combine tangential sweep direction with outward radial direction for satisfying spin knockback.
            Transform pivot = rotatingTarget != null ? rotatingTarget : transform;
            Vector3 radial = playerObj.transform.position - pivot.position;
            radial.y = 0f;
            if (radial.sqrMagnitude < 0.001f) radial = Vector3.forward;
            radial.Normalize();

            Vector3 worldAxis = pivot.TransformDirection(rotationAxis.sqrMagnitude > 0.001f ? rotationAxis.normalized : Vector3.up);
            float sign = rotationSpeed >= 0f ? 1f : -1f;
            Vector3 tangent = Vector3.Cross(worldAxis * sign, radial);
            tangent.y = 0f;
            if (tangent.sqrMagnitude > 0.001f) tangent.Normalize();

            Vector3 combined = (tangent * 0.65f + radial * 0.35f);
            combined.y = 0f;
            return combined.sqrMagnitude > 0.001f ? combined.normalized : radial;
        }
    }
}
