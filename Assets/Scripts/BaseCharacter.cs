using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// This is the base class for all characters both for human players and AI controlled characters
public abstract class BaseCharacter: MonoBehaviour, ICombatantEntity
{
    [Header("Core Stats")]
    [SerializeField] protected float currentHealth = 100f;
    [SerializeField] protected float maxHealth = 100f;
    [SerializeField] protected float moveSpeed = 8f;
    [SerializeField] protected float attackCooldownDuration = 1.2f;

    [Header("Blocking")]
    [Tooltip("Fraction of damage removed from a blocked hit (1 = full block).")]
    [SerializeField, Range(0f, 1f)] protected float blockDamageReduction = 0.85f;
    [Tooltip("Fraction of knockback kept on a blocked hit.")]
    [SerializeField, Range(0f, 1f)] protected float blockKnockbackScale = 0.25f;
    [Tooltip("Attacks must come from inside this cone in front of the character to be blocked.")]
    [SerializeField, Range(30f, 360f)] protected float blockAngle = 150f;

    [Header("Visual & Animation")]
    [SerializeField] protected Animator animator;
    [SerializeField] protected bool disableRootMotion = true;

    protected Rigidbody characterRigidbody;

    //Shared Animator Parameter Hashes
    protected int speedHash;
    protected int moveXHash;
    protected int moveZHash;
    protected int abilityTriggerHash;
    protected int ability2TriggerHash;
    protected int knockedOutTriggerHash; // Oct 27
    protected int blockingHash;
    private bool animatorHasBlocking;

    // Added for updating animation : OCT 20
    [SerializeField] protected float dampTime = 0.15f;


    //Cooldown & Feature Flags
    protected bool isCooldownActive = false;

    [SerializeField] protected List<Hitbox> hitboxes = new List<Hitbox>();
    private Dictionary<string, Hitbox> hitboxMap = new Dictionary<string, Hitbox>();

    [SerializeField] protected CharacterProfileSO characterProfile;

    public float CurrentHealth => currentHealth;
    public float MaxHealth => maxHealth;
    
    // Updates the Move Speed for the AI Character OCT 20
    public float MoveSpeed => moveSpeed;

    protected virtual void Awake()
    {
        characterRigidbody = GetComponent<Rigidbody>();

        if(animator == null)
        {
            animator = GetComponentInChildren<Animator>();
        }

        // Initialize the Character profile to update the character settings
        InitializeFromProfile();

        if(animator != null)
        {
            if (disableRootMotion) animator.applyRootMotion = false;

            speedHash = Animator.StringToHash("Speed");
            moveXHash = Animator.StringToHash("MoveX");
            moveZHash = Animator.StringToHash("MoveZ");
            abilityTriggerHash = Animator.StringToHash("AbilityTrigger");
            ability2TriggerHash = Animator.StringToHash("Ability2Trigger");
            knockedOutTriggerHash = Animator.StringToHash("KnockedOut"); // Oct 27th
            blockingHash = Animator.StringToHash("Blocking");
            animatorHasBlocking = HasAnimatorParameter("Blocking", AnimatorControllerParameterType.Bool);
        }

        InitializeHitboxMap();
    }


    protected virtual void InitializeFromProfile()
    {
        if(characterProfile != null)
        {
            maxHealth = characterProfile.maxHealth;
            currentHealth = maxHealth;
            moveSpeed = characterProfile.moveSpeed;
            attackCooldownDuration = characterProfile.attackCooldown;

            if(characterRigidbody != null)
            {
                characterRigidbody.mass = characterProfile.characterMass;
            }
        }
    }

    private void InitializeHitboxMap()
    {
        if(hitboxes.Count == 0)
        {
            hitboxes.AddRange(GetComponentsInChildren<Hitbox>(true));
        }
        foreach(Hitbox hb in hitboxes)
        {
            if(hb != null && !hitboxMap.ContainsKey(hb.HitBoxID))
            {
                hitboxMap.Add(hb.HitBoxID, hb);// Adds to the dictionary : String Name "Right Hand" to the hitbox
            }
        }
    }

    // Triggering the Animation Events

    public virtual void AE_EnableHitbox(string id)
    {
        if(hitboxMap.TryGetValue(id, out Hitbox hb))
        {
            hb.EnableHitbox();
        }
        else
        {
            Debug.Log("Hitbox ID is not found on the hitbox dictionary");
        }
    }

    public virtual void AE_DisableHitbox(string id)
    {
        if(hitboxMap.TryGetValue(id, out Hitbox hb))
        {
            hb.DisableHitbox();
        }
    }

    public virtual void AE_DisableAllHitboxes()
    {
        foreach(var hb in hitboxMap.Values)
        {
            hb.DisableHitbox();
        }
    }

    public virtual void ExecuteLightAttack()
    {
        if (isCooldownActive) return;

        if(animator != null)
        {
            animator.SetTrigger(abilityTriggerHash);
        }
        StartCoroutine(LightAttackCooldownRoutine());
    }

    public virtual void ExecuteHeavyAttack()
    {
        if (isCooldownActive) return;

        if (animator != null)
        {
            animator.SetTrigger(ability2TriggerHash);
        }
        StartCoroutine(LightAttackCooldownRoutine());
    }


    public virtual IEnumerator LightAttackCooldownRoutine()
    {
        isCooldownActive = true;
        yield return new WaitForSeconds(attackCooldownDuration);
        isCooldownActive = false;
    }


    public virtual void TakeDamage(DamagePayload payload)
    {
        bool blocked = IsBlocking && IsAttackBlocked(payload);
        float damage = blocked ? payload.damageAmount * (1f - blockDamageReduction) : payload.damageAmount;
        string blockTag = blocked ? " (BLOCKED)" : "";
        currentHealth = Mathf.Max(currentHealth - damage, 0f);
        if (blocked) BlockedHit?.Invoke(payload.damageAmount);
        string attackerName = payload.attacker != null ? payload.attacker.name : "Unknown Source";

        Debug.Log($"<color=#FF4500>[{gameObject.name}] HIT REGISTERED:</color> " +
            $"Took {damage} HP from {attackerName}{blockTag}. " + $"Remaining HP: {currentHealth} / {maxHealth}");

        
        if (!IsAlive())
        {
            {
                OnDeath();
            }
        }
        ApplyKnockback(payload.knockbackDirection, blocked ? payload.knockbackForce * blockKnockbackScale : payload.knockbackForce);
        
    }

    protected virtual void ApplyKnockback(Vector3 direction, float force)
    {
      if(characterRigidbody != null && force > 0f)
        {
            Vector3 finalForce = direction.normalized * (force / characterRigidbody.mass);
            characterRigidbody.AddForce(finalForce, ForceMode.Impulse);
        }
    }

    public bool IsAlive() => currentHealth > 0f;

    // ---------------- Blocking ----------------
    // Driven by AI (AIBrain) or by player input: call SetBlocking(true/false).

    public bool IsBlocking { get; private set; }

    /// <summary>Raised when a hit is blocked. Passes the damage the hit would have dealt unblocked.</summary>
    public event System.Action<float> BlockedHit;

    public virtual void SetBlocking(bool blocking)
    {
        if (blocking && !IsAlive()) return;
        if (IsBlocking == blocking) return;
        IsBlocking = blocking;

        // Optional: add a bool parameter named "Blocking" to the Animator to drive a guard pose
        if (animator != null && animatorHasBlocking)
        {
            animator.SetBool(blockingHash, blocking);
        }
    }

    // A hit is blocked only if it comes from the front. The attacker's push direction is
    // used (it points from the attacker toward this character), so no attacker type is needed.
    protected virtual bool IsAttackBlocked(DamagePayload payload)
    {
        Vector3 pushDirection = payload.knockbackDirection;
        pushDirection.y = 0f;
        if (pushDirection.sqrMagnitude < 0.0001f) return true; // no direction info: treat as frontal

        Vector3 toAttacker = -pushDirection.normalized;
        return Vector3.Angle(transform.forward, toAttacker) <= blockAngle * 0.5f;
    }

    private bool HasAnimatorParameter(string parameterName, AnimatorControllerParameterType type)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return false;

        foreach (AnimatorControllerParameter p in animator.parameters)
        {
            if (p.name == parameterName && p.type == type) return true;
        }
        return false;
    }

    protected virtual void OnDeath()
    {
        Debug.Log($"[{gameObject.name}] Has been defeated.");
        SetBlocking(false);
    }

    // Updated the Damp Time : OCT 20
    public virtual void UpdateMovementAnimation(Vector2 moveInput, float dampTimeOverride = -1f)
    {
        if (animator == null) return;

        float activeDampTime = dampTimeOverride >= 0f ? dampTimeOverride : dampTime;

        animator.SetFloat(moveXHash, moveInput.x, activeDampTime, Time.deltaTime);
        animator.SetFloat(moveZHash, moveInput.y, activeDampTime, Time.deltaTime);
        animator.SetFloat(speedHash, moveInput.magnitude, activeDampTime, Time.deltaTime);
    }

    public virtual void ExecuteKnockOut()
    {
        if(animator != null)
        {
            animator.SetTrigger(knockedOutTriggerHash); // Sets the knockedOut trigger in the animator
        }
    }

}
