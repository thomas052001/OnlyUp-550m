using UnityEngine;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Reusable ping-pong mover for modular traps (e.g., LaserBarrierTrap_Moving).
    /// Root remains stationary while targetMover (carrying a Kinematic Rigidbody) is driven via
    /// Rigidbody.MovePosition in FixedUpdate along Root's local moveDirection so rotating Root
    /// automatically rotates the patrol track.
    /// </summary>
    public class MovingTrap : MonoBehaviour
    {
        [Header("Mover Reference")]
        [Tooltip("Child transform that moves back and forth (should have a Kinematic Rigidbody).")]
        [SerializeField] private Transform targetMover;

        [Header("Movement Path (Root Local Space)")]
        [Tooltip("Local movement axis relative to Root. (1,0,0)=Left/Right, (0,0,1)=Forward/Back, (0,1,0)=Up/Down.")]
        [SerializeField] private Vector3 moveDirection = Vector3.right;

        [Tooltip("Total travel distance (meters) from one end of the path to the other.")]
        [Min(0.05f)]
        [SerializeField] private float moveDistance = 6.0f;

        [Tooltip("If true, moves symmetrically (-half..+half) centered on Root. If false, moves from Root (0..+distance).")]
        [SerializeField] private bool centerOnRoot = true;

        [Header("Timing & Easing")]
        [Tooltip("Travel speed in meters per second.")]
        [Min(0.05f)]
        [SerializeField] private float moveSpeed = 2.5f;

        [Tooltip("Pause duration (seconds) at each endpoint for fair parkour timing.")]
        [Min(0f)]
        [SerializeField] private float endPauseDuration = 0.3f;

        [Tooltip("Use SmoothStep ease-in/ease-out at endpoints (uncheck for constant linear speed).")]
        [SerializeField] private bool useSmoothEase = true;

        [Tooltip("Starting progress offset across the full round-trip cycle (0..1) to stagger multiple moving traps.")]
        [Range(0f, 1f)]
        [SerializeField] private float phaseOffset = 0f;

        [Header("Scene Gizmo Preview")]
        [SerializeField] private float gizmoHeightOffset = 0.78f;

        private Rigidbody _moverRb;
        private float _elapsedTime;

        public Transform TargetMover => targetMover;
        public Vector3 MoveDirection { get => moveDirection; set => moveDirection = value; }
        public float MoveDistance { get => moveDistance; set => moveDistance = Mathf.Max(0.05f, value); }
        public bool CenterOnRoot { get => centerOnRoot; set => centerOnRoot = value; }
        public float MoveSpeed { get => moveSpeed; set => moveSpeed = Mathf.Max(0.05f, value); }
        public float EndPauseDuration { get => endPauseDuration; set => endPauseDuration = Mathf.Max(0f, value); }
        public bool UseSmoothEase { get => useSmoothEase; set => useSmoothEase = value; }
        public float PhaseOffset { get => phaseOffset; set => phaseOffset = Mathf.Repeat(value, 1f); }

        public void SetTargetMover(Transform mover)
        {
            targetMover = mover;
        }

        private void Awake()
        {
            if (targetMover == null && transform.childCount > 0)
            {
                targetMover = transform.GetChild(0);
            }

            if (targetMover != null)
            {
                _moverRb = targetMover.GetComponent<Rigidbody>();
                if (_moverRb != null && _moverRb.isKinematic)
                {
                    _moverRb.interpolation = RigidbodyInterpolation.Interpolate;
                }
            }
        }

        private void Start()
        {
            float totalCycle = GetTotalCycleDuration();
            _elapsedTime = Mathf.Repeat(phaseOffset, 1f) * totalCycle;

            if (targetMover != null)
            {
                Vector3 initialWorldPos = EvaluateWorldPosition(_elapsedTime);
                if (_moverRb != null && _moverRb.isKinematic)
                {
                    _moverRb.position = initialWorldPos;
                }
                targetMover.position = initialWorldPos;
            }
        }

        private void FixedUpdate()
        {
            if (targetMover == null)
                return;

            _elapsedTime += Time.fixedDeltaTime;
            Vector3 targetWorldPos = EvaluateWorldPosition(_elapsedTime);

            if (_moverRb != null && _moverRb.isKinematic)
            {
                _moverRb.MovePosition(targetWorldPos);
            }
            else
            {
                targetMover.position = targetWorldPos;
            }
        }

        private float GetTotalCycleDuration()
        {
            float travelTime = moveDistance / Mathf.Max(0.05f, moveSpeed);
            return Mathf.Max(0.05f, 2f * (travelTime + endPauseDuration));
        }

        private void GetLocalEndpoints(out Vector3 localStart, out Vector3 localEnd)
        {
            Vector3 dir = moveDirection.sqrMagnitude > 0.0001f ? moveDirection.normalized : Vector3.right;
            if (centerOnRoot)
            {
                float half = moveDistance * 0.5f;
                localStart = -dir * half;
                localEnd = dir * half;
            }
            else
            {
                localStart = Vector3.zero;
                localEnd = dir * moveDistance;
            }
        }

        private Vector3 EvaluateWorldPosition(float elapsed)
        {
            float travelTime = moveDistance / Mathf.Max(0.05f, moveSpeed);
            float halfCycle = travelTime + endPauseDuration;
            float totalCycle = Mathf.Max(0.05f, 2f * halfCycle);
            float t = Mathf.Repeat(elapsed, totalCycle);

            float u;
            if (t < travelTime)
            {
                u = t / travelTime;
            }
            else if (t < halfCycle)
            {
                u = 1f;
            }
            else if (t < halfCycle + travelTime)
            {
                u = 1f - ((t - halfCycle) / travelTime);
            }
            else
            {
                u = 0f;
            }

            float eased = useSmoothEase ? Mathf.SmoothStep(0f, 1f, u) : u;
            GetLocalEndpoints(out Vector3 localStart, out Vector3 localEnd);
            Vector3 localPos = Vector3.Lerp(localStart, localEnd, eased);
            return transform.TransformPoint(localPos);
        }

        private void OnDrawGizmos()
        {
            GetLocalEndpoints(out Vector3 localStart, out Vector3 localEnd);

            Vector3 lift = Vector3.up * gizmoHeightOffset;
            Vector3 worldStart = transform.TransformPoint(localStart + lift);
            Vector3 worldEnd = transform.TransformPoint(localEnd + lift);
            Vector3 worldCenter = transform.TransformPoint(lift);

            // Elevated patrol line at beam height
            Gizmos.color = new Color(1.0f, 0.85f, 0.15f, 0.95f);
            Gizmos.DrawLine(worldStart, worldEnd);

            // Start & End endpoint spheres
            Gizmos.color = new Color(0.15f, 0.85f, 1.0f, 0.95f);
            Gizmos.DrawSphere(worldStart, 0.18f);

            Gizmos.color = new Color(1.0f, 0.25f, 0.45f, 0.95f);
            Gizmos.DrawSphere(worldEnd, 0.18f);

            // Subtle Root reference tick + ground footprint line
            Gizmos.color = new Color(1f, 1f, 1f, 0.5f);
            Gizmos.DrawWireSphere(worldCenter, 0.10f);
            Gizmos.DrawLine(transform.TransformPoint(localStart + Vector3.up * 0.04f), transform.TransformPoint(localEnd + Vector3.up * 0.04f));
        }
    }
}
