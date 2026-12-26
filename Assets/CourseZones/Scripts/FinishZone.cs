using UnityEngine;
using UnityEngine.Events;
using ParkourTraps.Player;

/// <summary>
/// Finish / goal trigger zone (attach to the blue FinishRing root).
/// Plays optional victory VFX/SFX and invokes EnterVictory (Ymca Dance) on the player.
/// </summary>
[RequireComponent(typeof(Collider))]
public class FinishZone : MonoBehaviour
{
    [Header("Trigger Settings")]
    [Tooltip("If enabled, the finish zone can only be triggered once until ResetFinish() is called.")]
    [SerializeField] private bool triggerOnce = true;

    [Tooltip("If enabled, sends an EnterVictory message to the player root to trigger the Ymca Dance.")]
    [SerializeField] private bool sendEnterVictoryMessage = true;

    [Header("Optional VFX & Audio")]
    [SerializeField] private ParticleSystem idleVfx;
    [SerializeField] private ParticleSystem victoryBurstVfx;
    [SerializeField] private Light zoneLight;
    [SerializeField] private AudioSource victoryAudio;

    [Header("Events")]
    public UnityEvent onFinish;

    private Collider _triggerCollider;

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

        if (idleVfx != null)
        {
            if (idleVfx.gameObject != gameObject && !idleVfx.gameObject.activeSelf)
            {
                idleVfx.gameObject.SetActive(true);
            }
            if (!idleVfx.isPlaying)
            {
                idleVfx.Play(true);
            }
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (triggerOnce && HasTriggered)
        {
            return;
        }

        GameObject playerRoot = ResolvePlayerRoot(other);
        if (playerRoot == null)
        {
            return;
        }

        HasTriggered = true;

        if (idleVfx != null)
        {
            idleVfx.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (idleVfx.gameObject != gameObject)
            {
                idleVfx.gameObject.SetActive(false);
            }
        }

        if (victoryBurstVfx != null)
        {
            victoryBurstVfx.Play();
        }

        if (victoryAudio != null)
        {
            victoryAudio.Play();
        }

        if (zoneLight != null)
        {
            zoneLight.enabled = true;
        }

        if (sendEnterVictoryMessage)
        {
            playerRoot.SendMessage("EnterVictory", SendMessageOptions.DontRequireReceiver);
        }

        onFinish?.Invoke();
    }

    /// <summary>
    /// Resets the finish zone so it can be triggered again.
    /// </summary>
    [ContextMenu("Reset Finish")]
    public void ResetFinish()
    {
        HasTriggered = false;

        if (victoryBurstVfx != null)
        {
            victoryBurstVfx.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (idleVfx != null)
        {
            if (idleVfx.gameObject != gameObject && !idleVfx.gameObject.activeSelf)
            {
                idleVfx.gameObject.SetActive(true);
            }
            idleVfx.Play(true);
        }
    }

    private static GameObject ResolvePlayerRoot(Collider other)
    {
        PlayerRespawnHandler respawnHandler = other.GetComponentInParent<PlayerRespawnHandler>();
        if (respawnHandler != null)
        {
            return respawnHandler.gameObject;
        }

        ThirdPersonParkourController parkourController = other.GetComponentInParent<ThirdPersonParkourController>();
        if (parkourController != null)
        {
            return parkourController.gameObject;
        }

        if (other.CompareTag("Player"))
        {
            return other.transform.root.gameObject;
        }

        return null;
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

    private void OnDrawGizmos()
    {
        Collider col = GetComponent<Collider>();
        if (col == null)
        {
            return;
        }

        Color fillColor = HasTriggered
            ? new Color(0.2f, 0.95f, 1f, 0.3f)
            : new Color(0.15f, 0.55f, 1f, 0.22f);
        Color wireColor = new Color(0.2f, 0.75f, 1f, 0.95f);

        Matrix4x4 prevMatrix = Gizmos.matrix;

        if (col is BoxCollider box)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = fillColor;
            Gizmos.DrawCube(box.center, box.size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(box.center, box.size);
        }
        else if (col is SphereCollider sphere)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = fillColor;
            Gizmos.DrawSphere(sphere.center, sphere.radius);
            Gizmos.color = wireColor;
            Gizmos.DrawWireSphere(sphere.center, sphere.radius);
        }
        else if (col is CapsuleCollider capsule)
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Vector3 size = new Vector3(capsule.radius * 2f, capsule.height, capsule.radius * 2f);
            Gizmos.color = fillColor;
            Gizmos.DrawCube(capsule.center, size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(capsule.center, size);
        }
        else
        {
            Bounds b = col.bounds;
            Gizmos.color = fillColor;
            Gizmos.DrawCube(b.center, b.size);
            Gizmos.color = wireColor;
            Gizmos.DrawWireCube(b.center, b.size);
        }

        Gizmos.matrix = prevMatrix;
    }
}
