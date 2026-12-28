using UnityEngine;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Spike trap supporting both AlwaysActive static obstacles (WoodSpikeBarrierTrap)
    /// and TimedExtendRetract floor spikes (FloorSpikeTrap / OPM0041), with knockback on trigger.
    /// </summary>
    public class SpikeTrap : TrapBase
    {
        public enum SpikeMode
        {
            AlwaysActive,
            TimedExtendRetract
        }

        [Header("Spike Mode")]
        [SerializeField] private SpikeMode spikeMode = SpikeMode.AlwaysActive;

        [Header("Timed Extend / Retract Settings")]
        [Tooltip("Transform of the moving spike array (kept separate from the grounded base plate).")]
        [SerializeField] private Transform movingSpikesRoot;

        [Tooltip("Local Y offset when spikes are fully retracted below the base plate.")]
        [SerializeField] private float retractedLocalY = -0.45f;

        [Tooltip("Local Y offset when spikes are fully extended.")]
        [SerializeField] private float extendedLocalY = 0f;

        [Tooltip("Seconds spent retracted (safe).")]
        [SerializeField] private float retractedDuration = 1.6f;

        [Tooltip("Seconds to rapidly shoot upward.")]
        [SerializeField] private float extendDuration = 0.18f;

        [Tooltip("Seconds spikes stay fully extended (dangerous).")]
        [SerializeField] private float extendedDuration = 1.8f;

        [Tooltip("Seconds to retract back down.")]
        [SerializeField] private float retractDuration = 0.35f;

        [Tooltip("Phase offset in seconds to stagger neighboring spike pads.")]
        [SerializeField] private float phaseOffset = 0f;

        [Tooltip("Trigger collider(s) toggled ON when extended and OFF when retracted.")]
        [SerializeField] private Collider[] hazardTriggerColliders;

        private float _cycleTimer;
        private bool _isHazardActive = true;

        public SpikeMode Mode { get => spikeMode; set => spikeMode = value; }

        public void AssignSpikeSetup(SpikeMode mode, Transform movingSpikes, float retractedY, float extendedY, Collider[] triggerColliders)
        {
            spikeMode = mode;
            movingSpikesRoot = movingSpikes;
            retractedLocalY = retractedY;
            extendedLocalY = extendedY;
            hazardTriggerColliders = triggerColliders;
        }

        private void Awake()
        {
            if (hazardTriggerColliders == null || hazardTriggerColliders.Length == 0)
            {
                hazardTriggerColliders = GetComponentsInChildren<Collider>(true);
            }

            _cycleTimer = Mathf.Max(0f, phaseOffset);

            if (spikeMode == SpikeMode.AlwaysActive)
            {
                SetHazardActive(true);
            }
            else if (movingSpikesRoot != null)
            {
                // Apply initial phase immediately on Play start so staggered pads contrast on frame 0
                EvaluateCyclePose(0f);
            }
        }

        private void Update()
        {
            if (spikeMode != SpikeMode.TimedExtendRetract || movingSpikesRoot == null)
                return;

            EvaluateCyclePose(Time.deltaTime);
        }

        private void EvaluateCyclePose(float dt)
        {
            float total = Mathf.Max(0.1f, retractedDuration + extendDuration + extendedDuration + retractDuration);
            _cycleTimer = (_cycleTimer + dt) % total;

            float t1 = retractedDuration;
            float t2 = t1 + extendDuration;
            float t3 = t2 + extendedDuration;

            float localY;
            bool dangerous;

            if (_cycleTimer < t1)
            {
                // Retracted & safe (slight rumble right before extending)
                float timeLeft = t1 - _cycleTimer;
                if (timeLeft < 0.25f)
                {
                    float hint = 0.05f * Mathf.Sin(Time.time * 55f);
                    localY = retractedLocalY + Mathf.Abs(hint);
                }
                else
                {
                    localY = retractedLocalY;
                }
                dangerous = false;
            }
            else if (_cycleTimer < t2)
            {
                // Extending fast
                float u = (_cycleTimer - t1) / Mathf.Max(0.01f, extendDuration);
                localY = Mathf.Lerp(retractedLocalY, extendedLocalY, u * u);
                dangerous = u > 0.25f;
            }
            else if (_cycleTimer < t3)
            {
                // Fully extended
                localY = extendedLocalY;
                dangerous = true;
            }
            else
            {
                // Retracting
                float u = (_cycleTimer - t3) / Mathf.Max(0.01f, retractDuration);
                localY = Mathf.Lerp(extendedLocalY, retractedLocalY, u);
                dangerous = u < 0.5f;
            }

            Vector3 p = movingSpikesRoot.localPosition;
            movingSpikesRoot.localPosition = new Vector3(p.x, localY, p.z);
            SetHazardActive(dangerous);
        }

        private void SetHazardActive(bool active)
        {
            _isHazardActive = active;
            if (hazardTriggerColliders == null) return;
            for (int i = 0; i < hazardTriggerColliders.Length; i++)
            {
                if (hazardTriggerColliders[i] != null && hazardTriggerColliders[i].isTrigger)
                {
                    hazardTriggerColliders[i].enabled = active;
                }
            }
        }

        protected override bool IsTrapHazardActive() => _isHazardActive;

        protected override Vector3 ComputeKnockbackDirection(GameObject playerObj, Collider hitCollider)
        {
            // 往玩家來向反方向（退後）強力彈飛，避免踩到尖刺反而被往前彈過關
            Vector3 playerBack = -playerObj.transform.forward;
            playerBack.y = 0f;
            if (playerBack.sqrMagnitude > 0.001f) playerBack.Normalize();

            Vector3 away = playerObj.transform.position - transform.position;
            away.y = 0f;
            Vector3 awayNorm = away.sqrMagnitude > 0.001f ? away.normalized : playerBack;

            // 若 away 方向與玩家前進方向同向（代表玩家跨到尖刺後半部才踩到），則完全改以 playerBack 往回彈
            float forwardDot = Vector3.Dot(awayNorm, -playerBack);
            Vector3 dir = forwardDot > 0.15f
                ? playerBack
                : (playerBack * 0.70f + awayNorm * 0.30f);

            return dir.sqrMagnitude > 0.001f ? dir.normalized : -transform.forward;
        }
    }
}
