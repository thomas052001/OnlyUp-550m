using UnityEngine;

namespace ParkourTraps.Traps
{
    /// <summary>
    /// Rolling wooden log trap.
    /// Keeps Root Rigidbody kinematic (useGravity = false) by default while smoothly following
    /// slopes and flat ground via ground raycast, spinning the visual log mesh proportionally,
    /// and launching any player it touches.
    /// </summary>
    public class RollingLogTrap : TrapBase
    {
        [Header("Rolling Motion")]
        [Tooltip("Forward rolling speed along ground / slope (m/s).")]
        [SerializeField] private float rollSpeed = 6.5f;

        [Tooltip("Extra acceleration when rolling downhill on a slope.")]
        [SerializeField] private float slopeAcceleration = 4.5f;

        [Tooltip("Maximum rolling speed (m/s).")]
        [SerializeField] private float maxRollSpeed = 12f;

        [Tooltip("Visual radius of the log used to calculate ground offset and spin rate.")]
        [SerializeField] private float logRadius = 0.36f;

        [Tooltip("Baseline axial width (meters) of the RollingLog prefab (used to scale visual width proportionally).")]
        [SerializeField] private float baseLogWidth = 4.75f;

        [Tooltip("Child transform rotated for the rolling spin animation.")]
        [SerializeField] private Transform visualSpinRoot;

        [Tooltip("Local axis around which visualSpinRoot spins when rolling forward (+Z).")]
        [SerializeField] private Vector3 localSpinAxis = Vector3.right;

        [Tooltip("Layers treated as ground/ramp when conforming to slopes.")]
        [SerializeField] private LayerMask groundMask = ~0;

        [Tooltip("Gravity used if the log rolls off a ledge.")]
        [SerializeField] private float fallGravity = 20f;

        [Header("Lifecycle")]
        [Tooltip("Auto-destroy lifetime in seconds (0 = do not auto-destroy).")]
        [SerializeField] private float lifetime = 5.5f;

        [Tooltip("Destroy immediately once the log falls this many meters below its spawn Y (off ramp cleanup).")]
        [Min(1f)]
        [SerializeField] private float maxDropBelowSpawn = 12f;

        private Vector3 _rollDirection;
        private float _currentSpeed;
        private float _verticalVelocity;
        private float _aliveTimer;
        private float _minDestroyY = float.NegativeInfinity;
        private Vector3 _initialVisualSpinScale = Vector3.one;
        private bool _recordedInitialSpinScale;

        public float Lifetime { get => lifetime; set => lifetime = value; }
        public float RollSpeed { get => rollSpeed; set => rollSpeed = value; }
        public float BaseLogWidth => baseLogWidth;

        public void SetVisualSpinRoot(Transform spinRoot, float radius)
        {
            visualSpinRoot = spinRoot;
            logRadius = Mathf.Max(0.05f, radius);
        }

        public void InitializeFromSpawner(
            Vector3 forwardDirection,
            float lifeSeconds,
            float minDestroyY = float.NegativeInfinity,
            float targetLogWidth = -1f)
        {
            _rollDirection = new Vector3(forwardDirection.x, 0f, forwardDirection.z);
            if (_rollDirection.sqrMagnitude < 0.0001f) _rollDirection = transform.forward;
            _rollDirection.Normalize();
            lifetime = lifeSeconds;
            _currentSpeed = rollSpeed;
            _aliveTimer = 0f;
            _verticalVelocity = 0f;
            _minDestroyY = float.IsNegativeInfinity(minDestroyY)
                ? transform.position.y - Mathf.Max(1f, maxDropBelowSpawn)
                : minDestroyY;

            if (targetLogWidth > 0.2f)
            {
                ApplyTargetWidth(targetLogWidth);
            }
        }

        /// <summary>
        /// 同步縮放滾木視覺網格與 CapsuleCollider / BoxCollider 的軸向寬度（沿局部 X 軸，不影響滾動半徑與旋轉）。
        /// </summary>
        public void ApplyTargetWidth(float targetWidth)
        {
            float clampedWidth = Mathf.Clamp(targetWidth, 1.5f, 12.0f);

            if (visualSpinRoot == null && transform.childCount > 0)
            {
                visualSpinRoot = transform.GetChild(0);
            }

            if (visualSpinRoot != null)
            {
                if (!_recordedInitialSpinScale)
                {
                    _initialVisualSpinScale = visualSpinRoot.localScale;
                    _recordedInitialSpinScale = true;
                }
                float ratio = clampedWidth / Mathf.Max(0.5f, baseLogWidth);
                visualSpinRoot.localScale = new Vector3(
                    _initialVisualSpinScale.x * ratio,
                    _initialVisualSpinScale.y,
                    _initialVisualSpinScale.z);
            }

            CapsuleCollider capsule = GetComponent<CapsuleCollider>();
            if (capsule != null)
            {
                capsule.direction = 0; // X 軸向
                capsule.height = clampedWidth;
            }

            BoxCollider box = GetComponent<BoxCollider>();
            if (box != null)
            {
                box.size = new Vector3(clampedWidth, box.size.y, box.size.z);
            }
        }

        private void Awake()
        {
            _rollDirection = new Vector3(transform.forward.x, 0f, transform.forward.z);
            if (_rollDirection.sqrMagnitude < 0.0001f) _rollDirection = Vector3.forward;
            _rollDirection.Normalize();
            _currentSpeed = rollSpeed;
            _minDestroyY = transform.position.y - Mathf.Max(1f, maxDropBelowSpawn);

            if (visualSpinRoot == null && transform.childCount > 0)
            {
                visualSpinRoot = transform.GetChild(0);
            }
            if (visualSpinRoot != null && !_recordedInitialSpinScale)
            {
                _initialVisualSpinScale = visualSpinRoot.localScale;
                _recordedInitialSpinScale = true;
            }
        }

        private void Update()
        {
            // 滾離斜坡（低於生成器下方 12m）立刻銷毀，避免剛體繼續下墜消耗物理效能
            if (transform.position.y < _minDestroyY)
            {
                Destroy(gameObject);
                return;
            }

            float dt = Time.deltaTime;
            if (lifetime > 0f)
            {
                _aliveTimer += dt;
                if (_aliveTimer >= lifetime)
                {
                    Destroy(gameObject);
                    return;
                }
            }

            Vector3 moveDir = _rollDirection;
            Vector3 probeOrigin = transform.position + Vector3.up * (logRadius + 0.6f);
            float probeDist = logRadius * 2f + 1.2f;

            if (Physics.Raycast(probeOrigin, Vector3.down, out RaycastHit hit, probeDist, groundMask, QueryTriggerInteraction.Ignore))
            {
                // Project horizontal travel direction onto slope plane
                Vector3 slopeDir = Vector3.ProjectOnPlane(_rollDirection, hit.normal).normalized;
                if (slopeDir.y < -0.05f)
                {
                    _currentSpeed = Mathf.Min(maxRollSpeed, _currentSpeed + slopeAcceleration * (-slopeDir.y) * dt);
                }
                else
                {
                    _currentSpeed = Mathf.MoveTowards(_currentSpeed, rollSpeed, 2.5f * dt);
                }

                moveDir = slopeDir;
                _verticalVelocity = 0f;

                Vector3 nextPos = transform.position + moveDir * (_currentSpeed * dt);
                // Re-sample ground height at nextPos to smoothly hug ramp & transition onto flat floor
                if (Physics.Raycast(nextPos + Vector3.up * (logRadius + 0.6f), Vector3.down, out RaycastHit nextHit, probeDist, groundMask, QueryTriggerInteraction.Ignore))
                {
                    nextPos.y = nextHit.point.y + logRadius;
                }
                transform.position = nextPos;
            }
            else
            {
                _verticalVelocity -= fallGravity * dt;
                transform.position += (moveDir * _currentSpeed + Vector3.up * _verticalVelocity) * dt;
            }

            // Spin visual log mesh proportionally to distance rolled
            if (visualSpinRoot != null && logRadius > 0.01f)
            {
                float distance = _currentSpeed * dt;
                float degrees = (distance / logRadius) * Mathf.Rad2Deg;
                visualSpinRoot.Rotate(localSpinAxis, degrees, Space.Self);
            }
        }

        protected override Vector3 ComputeKnockbackDirection(GameObject playerObj, Collider hitCollider)
        {
            Vector3 away = playerObj.transform.position - transform.position;
            away.y = 0f;
            Vector3 dir = _rollDirection * 0.75f + (away.sqrMagnitude > 0.001f ? away.normalized * 0.25f : Vector3.zero);
            dir.y = 0f;
            return dir.sqrMagnitude > 0.001f ? dir.normalized : transform.forward;
        }
    }
}
