using UnityEngine;
using ParkourTraps.Player;

namespace OnlyUp
{
    /// <summary>
    /// 終點觸發區（掛載於 FinishGoal_550m）：
    /// 1. 具備顯眼的旋轉發光光環與光柱動畫，引導玩家辨識 550m 登頂目標。
    /// 2. 偵測到 Player_RagdollTest 踏入 Trigger 時，立即呼叫 GameFlowManager.TriggerFinish() 彈出通關結算 UI。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Collider))]
    public class FinishGoalTrigger : MonoBehaviour
    {
        [Header("觸發設定")]
        [Tooltip("避免重複觸發，直至呼叫 ResetGoal() 重新開始。")]
        [SerializeField] private bool triggerOnce = true;

        [Tooltip("抵達終點時同步通知角色播放勝利慶祝動作（EnterVictory）。")]
        [SerializeField] private bool triggerPlayerVictoryAnimation = true;

        [Header("終點視覺動畫（可選）")]
        [SerializeField] private Transform rotatingOuterRing;
        [SerializeField] private Transform rotatingInnerRing;
        [SerializeField] private Light beaconLight;
        [SerializeField] private float outerRingSpeed = 38f;
        [SerializeField] private float innerRingSpeed = -62f;

        private Collider _triggerCollider;
        private float _baseLightIntensity = 3.5f;

        public bool HasTriggered { get; private set; }

        private void Reset()
        {
            EnsureTriggerCollider();
        }

        private void OnValidate()
        {
            EnsureTriggerCollider();
        }

        private void Awake()
        {
            EnsureTriggerCollider();
            if (beaconLight != null)
            {
                _baseLightIntensity = Mathf.Max(1.0f, beaconLight.intensity);
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (rotatingOuterRing != null)
            {
                rotatingOuterRing.Rotate(Vector3.up, outerRingSpeed * dt, Space.Self);
            }
            if (rotatingInnerRing != null)
            {
                rotatingInnerRing.Rotate(Vector3.up, innerRingSpeed * dt, Space.Self);
            }
            if (beaconLight != null)
            {
                float pulse = 0.85f + 0.30f * Mathf.Sin(Time.time * 3.0f);
                beaconLight.intensity = _baseLightIntensity * pulse;
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (triggerOnce && HasTriggered) return;
            if (GameFlowManager.Instance != null && GameFlowManager.Instance.CurrentState != GameFlowState.Playing)
            {
                return;
            }

            GameObject playerRoot = ResolvePlayerRoot(other);
            if (playerRoot == null) return;

            HasTriggered = true;
            Debug.Log($"[FinishGoal_550m] 玩家 '{playerRoot.name}' 抵達終點 {name} @ {transform.position}！觸發通關結算 UI。", this);

            if (triggerPlayerVictoryAnimation)
            {
                playerRoot.SendMessage("EnterVictory", SendMessageOptions.DontRequireReceiver);
            }

            GameFlowManager flow = GameFlowManager.Instance != null
                ? GameFlowManager.Instance
                : FindFirstObjectByType<GameFlowManager>();

            if (flow != null)
            {
                flow.TriggerFinish();
            }
            else
            {
                Debug.LogWarning("[FinishGoal_550m] 場景內找不到 GameFlowManager，無法彈出通關結算 UI。", this);
            }
        }

        public void ResetGoal()
        {
            HasTriggered = false;
        }

        private void EnsureTriggerCollider()
        {
            if (_triggerCollider == null)
            {
                _triggerCollider = GetComponent<Collider>();
            }
            if (_triggerCollider != null && !_triggerCollider.isTrigger)
            {
                _triggerCollider.isTrigger = true;
            }
        }

        private static GameObject ResolvePlayerRoot(Collider other)
        {
            if (other == null) return null;

            PlayerRespawnHandler respawn = other.GetComponentInParent<PlayerRespawnHandler>();
            if (respawn != null) return respawn.gameObject;

            ThirdPersonParkourController parkour = other.GetComponentInParent<ThirdPersonParkourController>();
            if (parkour != null) return parkour.gameObject;

            if (other.CompareTag("Player")) return other.transform.root.gameObject;
            return null;
        }
    }
}
