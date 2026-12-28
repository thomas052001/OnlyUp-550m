using UnityEngine;
using ParkourTraps.Player;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Sci-Fi Laser Barrier trap.
    /// Default hit behavior triggers Ragdoll mode on PlayerRagdollController.
    /// Supports timed ON/OFF cycles, pre-activation warning blink, optional rotation axis toggle,
    /// and synchronized toggling of laser beam visuals and hazard Trigger Collider.
    /// </summary>
    public class LaserBarrierTrap : TrapBase
    {
        public enum LaserRotationAxis
        {
            None,
            YAxis,
            XAxis,
            ZAxis
        }

        [Header("Ragdoll Trigger")]
        [Tooltip("When true (default), touching the active laser enters Ragdoll mode instead of standard knockback.")]
        [SerializeField] private bool triggerRagdollOnHit = true;

        [Tooltip("Push force passed to PlayerRagdollController.EnterRagdoll (strong sweep impulse).")]
        [SerializeField] private float ragdollPushForce = 14.5f;

        [Header("Timed Cycle & Warning Blink")]
        [Tooltip("Toggle laser beams ON/OFF automatically on a timer.")]
        [SerializeField] private bool useTimedCycle = true;

        [Tooltip("Seconds the laser stays active (deadly).")]
        [SerializeField] private float activeDuration = 2.6f;

        [Tooltip("Seconds the laser stays completely OFF (safe to cross).")]
        [SerializeField] private float inactiveDuration = 1.6f;

        [Tooltip("Seconds of rapid blinking warning right before turning ON (still safe during blink).")]
        [SerializeField] private float warningBlinkDuration = 0.8f;

        [Tooltip("Blink frequency (Hz) during warning phase.")]
        [SerializeField] private float blinkFrequency = 12f;

        [Tooltip("Cycle phase offset in seconds.")]
        [SerializeField] private float phaseOffset = 0f;

        [Header("Optional Rotation")]
        [Tooltip("Optional rotation axis for sweeping laser barriers (None = stationary).")]
        [SerializeField] private LaserRotationAxis rotationAxisOption = LaserRotationAxis.None;

        [Tooltip("Rotation speed in degrees/sec when rotationAxisOption != None.")]
        [SerializeField] private float rotationSpeed = 45f;

        [Tooltip("Transform to rotate when rotation is enabled (defaults to this transform).")]
        [SerializeField] private Transform rotatingPivot;

        [Header("Laser Visuals & Hazard Colliders")]
        [Tooltip("Renderers belonging ONLY to the laser beams (kept separate from the emitter frame).")]
        [SerializeField] private Renderer[] laserBeamRenderers;

        [Tooltip("Trigger colliders for the laser beams (enabled ONLY when laser is active).")]
        [SerializeField] private Collider[] hazardColliders;

        private bool _isBeamActive = true;
        private float _cycleTimer;
        private Quaternion _initialPivotRot;

        public bool IsBeamActive => _isBeamActive;
        public float RagdollPushForce { get => ragdollPushForce; set => ragdollPushForce = value; }

        public void AssignLaserParts(Renderer[] beamRenderers, Collider[] colliders, Transform pivot = null)
        {
            laserBeamRenderers = beamRenderers;
            hazardColliders = colliders;
            rotatingPivot = pivot != null ? pivot : transform;
        }

        private void Awake()
        {
            if (rotatingPivot == null) rotatingPivot = transform;
            _initialPivotRot = rotatingPivot.localRotation;

            if (hazardColliders == null || hazardColliders.Length == 0)
            {
                hazardColliders = GetComponentsInChildren<Collider>(true);
            }

            _cycleTimer = Mathf.Max(0f, phaseOffset);
            ApplyLaserState(true, true);
        }

        private void Update()
        {
            UpdateRotation(Time.deltaTime);
            UpdateTimedCycle(Time.deltaTime);
        }

        private void UpdateRotation(float dt)
        {
            if (rotationAxisOption == LaserRotationAxis.None || rotatingPivot == null)
                return;

            Vector3 axis = rotationAxisOption switch
            {
                LaserRotationAxis.XAxis => Vector3.right,
                LaserRotationAxis.YAxis => Vector3.up,
                LaserRotationAxis.ZAxis => Vector3.forward,
                _ => Vector3.up
            };

            rotatingPivot.Rotate(axis, rotationSpeed * dt, Space.Self);
        }

        private void UpdateTimedCycle(float dt)
        {
            if (!useTimedCycle)
            {
                if (!_isBeamActive) ApplyLaserState(true, true);
                return;
            }

            float totalCycle = Mathf.Max(0.1f, activeDuration + inactiveDuration + warningBlinkDuration);
            _cycleTimer = (_cycleTimer + dt) % totalCycle;

            if (_cycleTimer < activeDuration)
            {
                // ACTIVE: beams visible + collider active
                ApplyLaserState(true, true);
            }
            else if (_cycleTimer < activeDuration + inactiveDuration)
            {
                // OFF: beams hidden + collider disabled
                ApplyLaserState(false, false);
            }
            else
            {
                // WARNING BLINK: beams flash rapidly, collider stays OFF so player has fair reaction time
                float blinkPhase = (_cycleTimer - (activeDuration + inactiveDuration)) * blinkFrequency;
                bool visible = Mathf.FloorToInt(blinkPhase * 2f) % 2 == 0;
                ApplyLaserState(false, visible);
            }
        }

        private void ApplyLaserState(bool colliderActive, bool beamVisible)
        {
            _isBeamActive = colliderActive;

            if (hazardColliders != null)
            {
                for (int i = 0; i < hazardColliders.Length; i++)
                {
                    if (hazardColliders[i] != null && hazardColliders[i].isTrigger)
                    {
                        hazardColliders[i].enabled = colliderActive;
                    }
                }
            }

            if (laserBeamRenderers != null)
            {
                for (int i = 0; i < laserBeamRenderers.Length; i++)
                {
                    if (laserBeamRenderers[i] != null)
                    {
                        laserBeamRenderers[i].enabled = beamVisible;
                    }
                }
            }
        }

        protected override bool IsTrapHazardActive() => _isBeamActive;

        protected override void OnPlayerHit(GameObject playerObj, Collider hitCollider)
        {
            Vector3 hitDir = ComputeKnockbackDirection(playerObj, hitCollider);

            if (triggerRagdollOnHit)
            {
                PlayerRagdollController ragdoll = playerObj.GetComponentInParent<PlayerRagdollController>();
                if (ragdoll != null)
                {
                    // Ignore duplicate hits while already ragdolled or during post-recovery immunity
                    if (ragdoll.IsKnockbackImmune)
                    {
                        return;
                    }

                    if (enableDebugLog)
                    {
                        Debug.Log($"[LaserBarrierTrap] '{name}' triggered DIRECT RAGDOLL on '{playerObj.name}' (pushForce={ragdollPushForce:F1}).", this);
                    }
                    onPlayerTriggered?.Invoke(playerObj);
                    ragdoll.EnterRagdoll(hitDir, ragdollPushForce);
                    return;
                }
                else
                {
                    Debug.LogWarning($"[LaserBarrierTrap] Player '{playerObj.name}' has no PlayerRagdollController; falling back to knockback.", this);
                }
            }

            ApplyStandardHitResponse(playerObj, hitDir, horizontalKnockbackForce, upwardKnockbackForce);
        }

        protected override Vector3 ComputeKnockbackDirection(GameObject playerObj, Collider hitCollider)
        {
            // 沿雷射牆法線將玩家狠狠掃回原本那一側；若玩家剛好貼在光束中心面上則強制往玩家反方向掃退
            Vector3 localPlayer = transform.InverseTransformPoint(playerObj.transform.position);
            Vector3 playerBack = -playerObj.transform.forward;
            playerBack.y = 0f;
            if (playerBack.sqrMagnitude > 0.001f) playerBack.Normalize();

            Vector3 dir;
            if (Mathf.Abs(localPlayer.z) < 0.12f && playerBack.sqrMagnitude > 0.001f)
            {
                dir = playerBack;
            }
            else
            {
                float zSign = localPlayer.z >= 0f ? 1f : -1f;
                dir = transform.forward * zSign;
                dir.y = 0f;
                if (playerBack.sqrMagnitude > 0.001f)
                {
                    dir = dir.normalized * 0.75f + playerBack * 0.25f;
                }
            }
            return dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.forward;
        }
    }
}
