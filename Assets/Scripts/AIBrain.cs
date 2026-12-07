using System.Collections.Generic;
using UnityEngine;

// Runs after gameplay scripts, so an attack trigger the opponent set this frame
// has not been consumed by the Animator yet when we poll it.
[DefaultExecutionOrder(100)]
public class AIBrain : MonoBehaviour
{
    // Used by AIBrain.BroadcastAttack (optional manual override for attack detection).
    private static readonly List<AIBrain> Registry = new List<AIBrain>();

    // Trigger names used by BaseCharacter's light / heavy attacks.
    private static readonly int Ability1Hash = Animator.StringToHash("AbilityTrigger");
    private static readonly int Ability2Hash = Animator.StringToHash("Ability2Trigger");

    [Header("State References")]
    [SerializeField] private AIState initialState;
    [SerializeField] private AIIdleState idleState;
    [SerializeField] private AIEngageState engageState;
    [SerializeField] private AIAttackState attackState;
    [SerializeField] private AIKnockOutState knockOutState; // Oct 29th

    [Header("Targeting and Character References")]
    [SerializeField] private Transform opponentTarget;
    [SerializeField] private BaseCharacter character;

    [Header("Intelligence")]
    [Tooltip("Off = the original brain behaviour (states run exactly as before).")]
    [SerializeField] private bool enableIntelligence = true;
    [SerializeField] private float perceptionInterval = 0.1f;
    [Tooltip("Roughly the upper edge of AIEngageState's in-position band (its Start Approach Distance).")]
    [SerializeField] private float attackRange = 3.0f;

    [Header("Raycasts: Line of Sight, Hit Check, Pre-Fight")]
    [Tooltip("What blocks sight and attacks (walls, props). The fighters' own colliders are always ignored, so Everything also works.")]
    [SerializeField] private LayerMask obstacleLayers = ~0;
    [Tooltip("What counts as ground for the pre-fight check.")]
    [SerializeField] private LayerMask groundLayers = ~0;
    [Tooltip("Used when a fighter has no collider to take its centre from.")]
    [SerializeField] private float eyeHeight = 1.0f;
    [Tooltip("Line of sight: the AI won't start an attack through a wall or prop.")]
    [SerializeField] private bool requireLineOfSight = true;
    [Tooltip("If sight stays blocked this long the requirement is dropped, so the AI can't stall forever.")]
    [SerializeField] private float lineOfSightTimeout = 2f;
    [Tooltip("Hit check: a sphere cast forward (length = Attack Range) must reach the opponent before the AI commits to an attack.")]
    [SerializeField] private bool requireHitCheck = true;
    [SerializeField] private float attackRadius = 0.35f;
    [Tooltip("Pre-fight check: both fighters on the ground and a clear line between them before Idle hands over to Engage.")]
    [SerializeField] private bool preFightCheck = true;
    [Tooltip("The fight starts anyway after this long, with a warning, so a failed check can never freeze a match.")]
    [SerializeField] private float preFightMaxWait = 3f;
    [SerializeField] private float groundCheckDistance = 0.3f;
    [Tooltip("A lunge stops this far short of any obstacle in its path.")]
    [SerializeField] private float lungeClearance = 0.3f;

    [Header("Personality")]
    [Tooltip("Starting aggression. Adapts during the fight.")]
    [SerializeField, Range(0f, 1f)] private float baseAggression = 0.8f;
    [Tooltip("Random +/- applied per fighter at spawn so two AIs don't play identically.")]
    [SerializeField, Range(0f, 0.5f)] private float personalityVariance = 0.1f;
    [SerializeField, Range(0f, 1f)] private float blockSkill = 0.75f;
    [SerializeField] private Vector2 reactionTime = new Vector2(0.06f, 0.2f);
    [Tooltip("How quickly aggression drifts toward what the situation calls for (per second).")]
    [SerializeField] private float adaptRate = 0.5f;
    [Tooltip("Window (seconds) used to measure how often the opponent attacks.")]
    [SerializeField] private float opponentMemoryWindow = 10f;

    [Header("Aggressive Attacking")]
    [Tooltip("The brain approves or delays the Engage state's request to attack.")]
    [SerializeField] private bool brainDrivenCombat = true;
    [SerializeField] private float decisionCooldown = 0.2f;
    [Tooltip("Attack is never delayed longer than this once off cooldown.")]
    [SerializeField] private float maxAttackDeferral = 0.8f;
    [Tooltip("Keep slightly above BaseCharacter's attack cooldown (1.2 by default).")]
    [SerializeField] private float minAttackInterval = 1.25f;
    [SerializeField] private bool lungeEnabled = true;
    [Tooltip("Only lunge when the opponent is at least this far away.")]
    [SerializeField] private float lungeMinDistance = 1.7f;
    [SerializeField] private float lungeStopDistance = 1.2f;
    [SerializeField] private float lungeSpeed = 11f;
    [SerializeField] private float lungeDuration = 0.16f;

    [Header("Kinetic Footwork")]
    [Tooltip("Circle-strafe and manage spacing instead of standing still while waiting to attack.")]
    [SerializeField] private bool kineticMovement = true;
    [SerializeField] private float strafeSpeedMultiplier = 0.6f;
    [Tooltip("Footwork only runs between these distances; outside them Engage's own approach/retreat takes over.")]
    [SerializeField] private float strafeMinDistance = 1.3f;
    [SerializeField] private float strafeMaxDistance = 2.7f;
    [SerializeField] private Vector2 strafeFlipTime = new Vector2(0.5f, 1.4f);
    [SerializeField] private float spacingCorrection = 1.2f;
    [Tooltip("Preferred fighting distance: tight when aggressive, wider when cautious.")]
    [SerializeField] private float aggressiveSpacing = 1.6f;
    [SerializeField] private float defensiveSpacing = 2.6f;

    [Header("Blocking")]
    [SerializeField] private bool enableBlocking = true;
    [Tooltip("An incoming attack inside this range can be blocked.")]
    [SerializeField] private float blockRange = 3.0f;
    [SerializeField] private float blockMinHold = 0.25f;
    [SerializeField] private float blockMaxHold = 1.0f;
    [Tooltip("Keeps the guard up this long after the opponent's attack ends.")]
    [SerializeField] private float blockReleaseDelay = 0.15f;
    [SerializeField] private float blockCooldown = 0.2f;
    [Tooltip("Window after a block in which the AI is likely to counter-attack.")]
    [SerializeField] private float counterWindow = 0.6f;

    [Header("Guard Meter (stops blocking being unbeatable)")]
    [SerializeField] private float guardMax = 100f;
    [Tooltip("Guard lost = incoming damage x this.")]
    [SerializeField] private float guardCostScale = 1.5f;
    [SerializeField] private float guardRegenPerSecond = 20f;
    [SerializeField] private float guardBreakDuration = 1.2f;
    [SerializeField, Range(0f, 1f)] private float guardRecoverFraction = 0.5f;

    [Header("Hit Reaction")]
    [Tooltip("Footwork and blocking pause briefly after taking an unblocked hit so knockback reads.")]
    [SerializeField] private float hitStunDuration = 0.2f;

    [Header("Opponent Attack Detection")]
    [Tooltip("How long an opponent attack trigger counts as 'attacking'.")]
    [SerializeField] private float attackSignalDuration = 0.6f;

    [Header("Safety")]
    [SerializeField] private float minStateTime = 0.35f;
    [SerializeField] private float maxAttackStateTime = 4f;
    [SerializeField] private float stuckCheckTime = 2.5f;
    [SerializeField] private float stuckMinProgress = 0.4f;
    [Tooltip("Enter the knock out state when this fighter's health reaches zero (harmless if something else already does it).")]
    [SerializeField] private bool autoKnockOutOnDeath = true;

    // ---------------- Existing public API (unchanged) ----------------
    public AIIdleState IdleState => idleState;
    public AIEngageState EngageState => engageState;
    public AIAttackState AttackState => attackState;

    public AIKnockOutState KnockOutState => knockOutState; // Oct 29th
    public Transform OpponentTarget => opponentTarget;
    public BaseCharacter Character => character;

    // ---------------- Perception API ----------------
    public AIState CurrentState => currentState;
    public float TimeInState => Time.time - stateEnterTime;

    public bool HasValidTarget =>
        opponentTarget != null &&
        opponentTarget.gameObject.activeInHierarchy &&
        !IsOpponentDown &&
        ReadHealthPercent(opponentCharacter) > 0f;

    public float DistanceToOpponent { get; private set; } = float.MaxValue;
    /// <summary>Opponent's own speed toward this fighter (negative = backing away).</summary>
    public float OpponentApproachSpeed { get; private set; }
    public bool OpponentFacingMe { get; private set; }
    public bool OpponentIsAttacking { get; private set; }
    /// <summary>Opponent attacks per second over the memory window.</summary>
    public float OpponentAttackRate { get; private set; }
    /// <summary>Current adaptive aggression 0-1.</summary>
    public float Aggression { get; private set; }
    public float OwnHealthPercent { get; private set; } = 1f;
    public float OpponentHealthPercent { get; private set; } = 1f;

    public bool IsBlocking => character != null && character.IsBlocking;

    /// <summary>False when a wall or prop is between the fighters (see the Raycasts settings).</summary>
    public bool HasLineOfSight { get; private set; } = true;
    public float TimeWithoutLineOfSight => HasLineOfSight ? 0f : Time.time - lastLineOfSightTime;
    public bool IsGuardBroken => guardBroken;
    public float GuardPercent => guardMax > 0f ? Mathf.Clamp01(guard / guardMax) : 1f;

    public bool IsOpponentDown =>
        opponentBrain != null && opponentBrain.knockOutState != null &&
        opponentBrain.currentState == opponentBrain.knockOutState;

    // ---------------- Private ----------------
    private AIState currentState;
    private float stateEnterTime;
    private Rigidbody rb;
    private Collider ownCollider;
    private Collider opponentCollider;
    private readonly RaycastHit[] rayBuffer = new RaycastHit[16];
    private float lastLineOfSightTime;
    private float preFightRequestTime = -1f;

    private AIBrain opponentBrain;
    private BaseCharacter opponentCharacter;
    private Animator opponentAnimator;
    private bool opponentHasAbility1;
    private bool opponentHasAbility2;

    private float personalityAggression;
    private float nextPerception;
    private float lastPerceptionTime;
    private Vector3 lastOpponentPosition;
    private bool hasSample;

    private bool prevOpponentAttacking;
    private float reportedAttackUntil;
    private int opponentAttackId;
    private readonly Queue<float> opponentAttackTimes = new Queue<float>();

    // Attack gating
    private float lastAttackStartTime = -999f;
    private float nextAttackDecisionTime;
    private float attackDeferralStart = -1f;
    private float counterUntil;
    private bool counterApproved;

    // Blocking
    private int reactedAttackId = -1;
    private bool blockPlanned;
    private float blockReactAt;
    private float blockStartTime;
    private float nextBlockTime;
    private float lastThreatTime;
    private int lastBlockRollAttackId = -1;
    private bool lastBlockRollResult;
    private float guard;
    private bool guardBroken;
    private float guardBrokenUntil;

    // Hit reaction
    private float lastOwnHealth;
    private float lastBlockedHitTime = -999f;
    private float hitStunUntil;

    // Kinetic movement (applied in FixedUpdate)
    private Vector3 overlayVelocity;
    private bool overlayAnimating;
    private bool lunging;
    private float lungeEndTime;
    private Vector3 lungeDirection;
    private float strafeDir = 1f;
    private float nextStrafeFlip;

    private Vector3 stuckAnchor;
    private float stuckWindowStart;

    // ------------------------------------------------------------------

    private void Awake()
    {
        if (character == null)
        {
            character = GetComponent<BaseCharacter>();
        }

        rb = GetComponentInParent<Rigidbody>();
        ownCollider = rb != null ? rb.GetComponent<Collider>() : null;
        lastLineOfSightTime = Time.time;

        personalityAggression = Mathf.Clamp01(
            baseAggression + Random.Range(-personalityVariance, personalityVariance));
        Aggression = personalityAggression;

        guard = guardMax;
        if (character != null) lastOwnHealth = character.CurrentHealth;

        RefreshOpponentCache();

        if (idleState != null) idleState.Initialize(this);
        if (engageState != null) engageState.Initialize(this);
        if (attackState != null) attackState.Initialize(this);
        if (knockOutState != null) knockOutState.Initialize(this); // Oct 29th
    }

    private void OnEnable()
    {
        if (!Registry.Contains(this)) Registry.Add(this);
        if (character != null) character.BlockedHit += OnOwnBlockedHit;
    }

    private void OnDisable()
    {
        Registry.Remove(this);
        if (character != null) character.BlockedHit -= OnOwnBlockedHit;
    }

    void Start()
    {
        if (initialState != null)
        {
            TransitionToState(initialState);
        }
        else if (idleState != null)
        {
            TransitionToState(idleState);
        }
        else
        {
            Debug.Log("References to inital state or idle state is null");
        }
    }

    void Update()
    {
        if (currentState != null)
        {
            currentState.UpdateState();
        }

        if (!enableIntelligence) return;

        TrackHitReaction();
        PollOpponentAttackSignals();
        UpdateGuardMeter(Time.deltaTime);
        UpdateBlocking();
        UpdateKineticMotion();

        if (Time.time < nextPerception) return;
        nextPerception = Time.time + perceptionInterval;

        UpdatePerception();
        AdaptAggression(perceptionInterval);
        Arbitrate();
    }

    private void FixedUpdate()
    {
        if (rb == null || overlayVelocity.sqrMagnitude < 0.0001f) return;
        rb.MovePosition(rb.position + overlayVelocity * Time.fixedDeltaTime);
    }

    public void TransitionToState(AIState newState)
    {
        if (newState == null || newState == currentState) return;
        if (enableIntelligence && !IsTransitionAllowed(newState)) return;

        if (currentState != null)
        {
            currentState.ExitState();
        }
        currentState = newState;
        stateEnterTime = Time.time;
        ResetStuckWindow();
        currentState.EnterState();

        if (newState == idleState) preFightRequestTime = -1f;

        if (enableIntelligence && newState == attackState)
        {
            lastAttackStartTime = Time.time;
            TryStartLunge();
        }
    }

    //Assign the opponent target when spawning fighters
    public void SetTarget(Transform target)
    {
        opponentTarget = target;
        RefreshOpponentCache();
        ResetPerception();
    }

    // ================== Transition gate (aggressive attacking) ==================

    // The states still request their own transitions. The brain only vetoes the ones
    // that would be a bad idea, so the Idle intro and Engage movement work as before.
    private bool IsTransitionAllowed(AIState newState)
    {
        if (currentState == null) return true;                                        // first state is always allowed
        if (knockOutState != null && newState == knockOutState) return true;          // knock out always wins
        if (knockOutState != null && currentState == knockOutState) return false;     // a knocked out fighter stays down

        bool combatState = newState == engageState || newState == attackState;
        if (combatState && !HasValidTarget) return false;                             // nothing to fight

        // Pre-fight check: Idle keeps asking, and is told "not yet" until the arena is ready
        if (preFightCheck && newState == engageState && currentState == idleState && !PreFightCheckPassed())
        {
            return false;
        }

        if (brainDrivenCombat && newState == attackState && currentState == engageState)
        {
            return ApproveAttack();
        }
        return true;
    }

    private bool ApproveAttack()
    {
        float now = Time.time;

        // Character can't attack while on cooldown; a cautious mood stretches the gap
        float interval = minAttackInterval * Mathf.Max(1f, GetAttackCooldownScale());
        if (now - lastAttackStartTime < interval) return DeclineAttack();

        // Guard up or just got hit: not now
        if (IsBlocking || now < hitStunUntil) return DeclineAttack();

        // No attacking through walls or props
        if (LineOfSightRequired && !HasLineOfSight) return DeclineAttack();

        if (attackDeferralStart < 0f) attackDeferralStart = now;
        bool deferralExpired = now - attackDeferralStart >= maxAttackDeferral;
        bool counter = now < counterUntil && counterApproved;

        // A swing that can't reach the opponent is held back, but only until the deferral cap so it never stalls
        if (requireHitCheck && !deferralExpired && !CanHitOpponent()) return DeclineAttack();

        if (counter || deferralExpired) return ApproveAndReset();

        if (now >= nextAttackDecisionTime)
        {
            nextAttackDecisionTime = now + decisionCooldown;
            if (RollAttackChance()) return ApproveAndReset();
        }
        return DeclineAttack();
    }

    private bool ApproveAndReset()
    {
        attackDeferralStart = -1f;
        counterUntil = 0f;
        return true;
    }

    private bool DeclineAttack()
    {
        // Engage returns before updating its animator while "in position", so without
        // this the character would keep running on the spot while waiting. Skipped when
        // the footwork below is animating, so the two don't fight over the same values.
        if (!overlayAnimating && character != null)
        {
            character.UpdateMovementAnimation(Vector2.zero, 0.1f);
        }
        return false;
    }

    // ================== Blocking ==================

    private void UpdateBlocking()
    {
        if (!enableBlocking || character == null) return;

        if (OpponentIsAttacking) lastThreatTime = Time.time;

        if (guardBroken)
        {
            if (character.IsBlocking) character.SetBlocking(false);
            return;
        }

        if (character.IsBlocking)
        {
            float held = Time.time - blockStartTime;
            bool threatOver = !OpponentIsAttacking && Time.time - lastThreatTime >= blockReleaseDelay;

            if (currentState != engageState || !HasValidTarget ||
                held >= blockMaxHold || (held >= blockMinHold && threatOver))
            {
                EndBlock();
            }
            return;
        }

        // New opponent attack seen: schedule a human-like reaction to it
        if (OpponentIsAttacking && opponentAttackId != reactedAttackId)
        {
            reactedAttackId = opponentAttackId;
            blockReactAt = Time.time + GetReactionDelay();
            blockPlanned = true;
        }

        if (!blockPlanned || Time.time < blockReactAt) return;
        blockPlanned = false;
        TryStartBlock();
    }

    private void TryStartBlock()
    {
        if (Time.time < nextBlockTime || Time.time < hitStunUntil) return;
        if (currentState == null || currentState != engageState) return; // committed attacks aren't cancelled
        if (!HasValidTarget || !OpponentIsAttacking) return;             // attack already over: too late
        if (!ShouldBlock()) return;

        character.SetBlocking(true);
        blockStartTime = Time.time;
    }

    private void EndBlock()
    {
        character.SetBlocking(false);
        nextBlockTime = Time.time + blockCooldown;

        // Opening for a counter attack, decided once per block
        counterUntil = Time.time + counterWindow;
        counterApproved = ShouldCounterAttack();
    }

    // Raised by BaseCharacter when a hit lands while we are blocking
    private void OnOwnBlockedHit(float incomingDamage)
    {
        lastBlockedHitTime = Time.time;

        guard -= incomingDamage * guardCostScale;
        if (guard <= 0f) BreakGuard();
    }

    private void BreakGuard()
    {
        guard = 0f;
        guardBroken = true;
        guardBrokenUntil = Time.time + guardBreakDuration;
        hitStunUntil = Mathf.Max(hitStunUntil, Time.time + guardBreakDuration * 0.5f);
        if (character != null) character.SetBlocking(false);
    }

    private void UpdateGuardMeter(float dt)
    {
        if (guardBroken)
        {
            if (Time.time >= guardBrokenUntil)
            {
                guardBroken = false;
                guard = guardMax * guardRecoverFraction;
            }
            return;
        }

        float regen = IsBlocking ? guardRegenPerSecond * 0.25f : guardRegenPerSecond;
        guard = Mathf.Min(guardMax, guard + regen * dt);
    }

    // A health drop that wasn't a blocked hit pauses footwork / blocking briefly
    private void TrackHitReaction()
    {
        if (character == null) return;

        float health = character.CurrentHealth;
        bool tookDamage = health < lastOwnHealth - 0.01f;
        bool wasBlocked = Time.time - lastBlockedHitTime < 0.1f;

        if (tookDamage && !wasBlocked)
        {
            hitStunUntil = Mathf.Max(hitStunUntil, Time.time + hitStunDuration);
            blockPlanned = false;
        }
        lastOwnHealth = health;
    }

    // ================== Kinetic movement ==================

    private void UpdateKineticMotion()
    {
        overlayVelocity = Vector3.zero;
        overlayAnimating = false;

        if (rb == null || character == null) return;

        // Attack lunge: a short burst toward the opponent as the swing starts
        if (lunging)
        {
            if (Time.time >= lungeEndTime || currentState != attackState)
            {
                lunging = false;
            }
            else
            {
                overlayVelocity = lungeDirection * lungeSpeed;
                return;
            }
        }

        // Footwork while waiting for an opening
        if (!kineticMovement) return;
        if (currentState != engageState || !HasValidTarget) return;
        if (IsBlocking || guardBroken || Time.time < hitStunUntil) return; // planted guard / knockback reads
        if (DistanceToOpponent < strafeMinDistance || DistanceToOpponent > strafeMaxDistance) return;

        if (Time.time >= nextStrafeFlip && HasLineOfSight)
        {
            strafeDir = Random.value > 0.5f ? 1f : -1f;
            // Aggressive fighters change direction more often
            nextStrafeFlip = Time.time + Random.Range(strafeFlipTime.x, strafeFlipTime.y) * Mathf.Lerp(1.3f, 0.7f, Aggression);
        }

        Vector3 toOpponent = opponentTarget.position - transform.position;
        toOpponent.y = 0f;
        float distance = toOpponent.magnitude;
        if (distance < 0.01f) return;
        toOpponent /= distance;

        // Circle the opponent while easing toward the preferred spacing
        Vector3 tangent = Vector3.Cross(Vector3.up, toOpponent) * strafeDir;
        float desired = Mathf.Clamp(GetDesiredSpacing(), strafeMinDistance + 0.1f, strafeMaxDistance - 0.1f);
        Vector3 radial = toOpponent * Mathf.Clamp((distance - desired) * spacingCorrection, -1f, 1f);

        Vector3 direction = Vector3.ClampMagnitude(tangent + radial, 1f);
        overlayVelocity = direction * character.MoveSpeed * strafeSpeedMultiplier;
        overlayAnimating = true;

        Vector3 local = character.transform.InverseTransformDirection(direction.normalized);
        character.UpdateMovementAnimation(new Vector2(local.z, local.x), 0.08f);
    }

    private void TryStartLunge()
    {
        if (!lungeEnabled || rb == null || !HasValidTarget) return;

        Vector3 toOpponent = opponentTarget.position - transform.position;
        toOpponent.y = 0f;
        float distance = toOpponent.magnitude;
        if (distance < lungeMinDistance || distance < 0.01f) return;

        Vector3 direction = toOpponent / distance;
        float travelDistance = Mathf.Min(distance - lungeStopDistance, GetClearLungeDistance(direction, distance));
        float travelTime = Mathf.Min(lungeDuration, travelDistance / lungeSpeed);
        if (travelTime <= 0f) return;

        lungeDirection = direction;
        lunging = true;
        lungeEndTime = Time.time + travelTime;
    }

    // ================== Opponent perception and modelling ==================

    private void RefreshOpponentCache()
    {
        opponentBrain = opponentTarget != null ? opponentTarget.GetComponentInParent<AIBrain>() : null;
        opponentCharacter = opponentTarget != null ? opponentTarget.GetComponentInParent<BaseCharacter>() : null;
        CacheOpponentAnimator();
        CacheOpponentCollider();
    }

    private void CacheOpponentAnimator()
    {
        opponentAnimator = null;
        opponentHasAbility1 = false;
        opponentHasAbility2 = false;
        if (opponentTarget == null) return;

        Animator animator = opponentTarget.GetComponentInChildren<Animator>();
        if (animator == null) animator = opponentTarget.GetComponentInParent<Animator>();
        if (animator == null || animator.runtimeAnimatorController == null) return;

        // Only poll triggers that really exist, otherwise Unity logs a warning every call
        foreach (AnimatorControllerParameter p in animator.parameters)
        {
            if (p.type != AnimatorControllerParameterType.Trigger) continue;
            if (p.nameHash == Ability1Hash) opponentHasAbility1 = true;
            else if (p.nameHash == Ability2Hash) opponentHasAbility2 = true;
        }

        if (opponentHasAbility1 || opponentHasAbility2) opponentAnimator = animator;
    }

    // Player attacks are detected from the attack triggers BaseCharacter sets,
    // so no player code needs to call into the brain.
    private void PollOpponentAttackSignals()
    {
        if (opponentAnimator == null) return;

        if ((opponentHasAbility1 && opponentAnimator.GetBool(Ability1Hash)) ||
            (opponentHasAbility2 && opponentAnimator.GetBool(Ability2Hash)))
        {
            reportedAttackUntil = Time.time + attackSignalDuration;
        }
    }

    private void ResetPerception()
    {
        DistanceToOpponent = float.MaxValue;
        OpponentApproachSpeed = 0f;
        OpponentFacingMe = false;
        OpponentIsAttacking = false;
        OpponentAttackRate = 0f;
        prevOpponentAttacking = false;
        hasSample = false;
        opponentAttackTimes.Clear();
        HasLineOfSight = true;
        lastLineOfSightTime = Time.time;
        lastBlockRollAttackId = -1;
        blockPlanned = false;
    }

    private void UpdatePerception()
    {
        if (!HasValidTarget)
        {
            ResetPerception();
            return;
        }

        float now = Time.time;
        float dt = Mathf.Max(now - lastPerceptionTime, 0.0001f);

        Vector3 toOpponent = opponentTarget.position - transform.position;
        toOpponent.y = 0f;
        DistanceToOpponent = toOpponent.magnitude;
        Vector3 opponentToMe = DistanceToOpponent > 0.001f ? -toOpponent / DistanceToOpponent : Vector3.zero;

        if (hasSample)
        {
            Vector3 opponentVelocity = (opponentTarget.position - lastOpponentPosition) / dt;
            opponentVelocity.y = 0f;
            float raw = Vector3.Dot(opponentVelocity, opponentToMe);
            OpponentApproachSpeed = Mathf.Lerp(OpponentApproachSpeed, raw, 0.4f);
        }
        lastOpponentPosition = opponentTarget.position;
        lastPerceptionTime = now;

        HasLineOfSight = CheckLineOfSight();
        if (HasLineOfSight) lastLineOfSightTime = now;
        hasSample = true;

        Vector3 opponentForward = opponentTarget.forward;
        opponentForward.y = 0f;
        OpponentFacingMe = opponentForward.sqrMagnitude > 0.001f &&
                           Vector3.Dot(opponentForward.normalized, opponentToMe) > 0.6f;

        // Attack trigger seen (player or AI), or an AI opponent sitting in its attack state
        bool attacking = now < reportedAttackUntil;
        if (opponentBrain != null && opponentBrain.attackState != null)
        {
            attacking |= opponentBrain.currentState == opponentBrain.attackState;
        }

        if (attacking && !prevOpponentAttacking)
        {
            opponentAttackTimes.Enqueue(now);
            opponentAttackId++;
        }
        prevOpponentAttacking = attacking;
        OpponentIsAttacking = attacking;

        while (opponentAttackTimes.Count > 0 && now - opponentAttackTimes.Peek() > opponentMemoryWindow)
        {
            opponentAttackTimes.Dequeue();
        }
        OpponentAttackRate = opponentAttackTimes.Count / Mathf.Max(opponentMemoryWindow, 0.01f);

        OwnHealthPercent = ReadHealthPercent(character);
        OpponentHealthPercent = ReadHealthPercent(opponentCharacter);
    }

    private void AdaptAggression(float dt)
    {
        if (!HasValidTarget) return;

        float target = personalityAggression;

        // Opponent style
        if (OpponentAttackRate > 0.6f) target -= 0.15f;        // fierce opponent: be patient, block and counter
        else if (OpponentAttackRate < 0.15f) target += 0.15f;  // passive opponent: press them

        // Opponent backing away: chase them down
        if (OpponentApproachSpeed < -0.5f) target += 0.1f;

        // Health situation
        if (OwnHealthPercent < 0.25f) target -= 0.2f;
        if (OpponentHealthPercent < 0.25f) target += 0.2f;

        Aggression = Mathf.MoveTowards(Aggression, Mathf.Clamp01(target), adaptRate * dt);
    }

    /// <summary>0-1 health fraction from BaseCharacter. A missing character counts as full health.</summary>
    private static float ReadHealthPercent(BaseCharacter c)
    {
        if (c == null || c.MaxHealth <= 0f) return 1f;
        return Mathf.Clamp01(c.CurrentHealth / c.MaxHealth);
    }

    // ================== Decision API ==================

    private bool RollAttackChance()
    {
        float chance = Aggression;
        if (OpponentIsAttacking) chance *= 0.6f;                       // don't trade blindly into a swing
        if (!OpponentFacingMe) chance = Mathf.Min(1f, chance + 0.25f); // opponent is open
        return Random.value <= chance;
    }

    /// <summary>Public query: in range and the roll succeeds. Rate limited by decisionCooldown.</summary>
    public bool ShouldAttackNow()
    {
        if (!HasValidTarget || DistanceToOpponent > attackRange) return false;
        if (Time.time < nextAttackDecisionTime) return false;
        nextAttackDecisionTime = Time.time + decisionCooldown;
        return RollAttackChance();
    }

    /// <summary>Whether to block the opponent's current attack. Rolled once per attack so it doesn't flicker.</summary>
    public bool ShouldBlock()
    {
        if (!OpponentIsAttacking || DistanceToOpponent > blockRange) return false;

        if (lastBlockRollAttackId != opponentAttackId)
        {
            lastBlockRollAttackId = opponentAttackId;
            // Aggressive fighters block a little less, guarded ones a little more
            float chance = Mathf.Clamp01(blockSkill * Mathf.Lerp(1.15f, 0.8f, Aggression));
            lastBlockRollResult = Random.value <= chance;
        }
        return lastBlockRollResult;
    }

    /// <summary>Whether to hit back right after a block.</summary>
    public bool ShouldCounterAttack()
    {
        float chance = Mathf.Clamp01(0.45f + Aggression * 0.4f + OpponentAttackRate * 0.2f);
        return Random.value <= chance;
    }

    /// <summary>Preferred fighting distance: tight when aggressive, wider when cautious.</summary>
    public float GetDesiredSpacing()
    {
        return Mathf.Lerp(defensiveSpacing, aggressiveSpacing, Aggression);
    }

    /// <summary>Human-like delay before reacting. Aggressive fighters react faster.</summary>
    public float GetReactionDelay()
    {
        return Random.Range(reactionTime.x, reactionTime.y) * Mathf.Lerp(1.2f, 0.8f, Aggression);
    }

    /// <summary>Multiplier for attack gaps: below 1 when aggressive, above 1 when cautious.</summary>
    public float GetAttackCooldownScale()
    {
        return Mathf.Lerp(1.4f, 0.7f, Aggression);
    }

    // ================== Player attack announcements (optional override) ==================

    /// <summary>
    /// Attacks are normally detected automatically from the opponent's animator triggers.
    /// If a fighter attacks without those triggers, call this when the attack starts:
    ///     AIBrain.BroadcastAttack(transform);
    /// </summary>
    public static void BroadcastAttack(Transform attacker, float duration = 0.6f)
    {
        if (attacker == null) return;
        for (int i = 0; i < Registry.Count; i++)
        {
            AIBrain brain = Registry[i];
            if (brain.opponentTarget == null) continue;
            if (brain.opponentTarget == attacker || attacker.IsChildOf(brain.opponentTarget))
            {
                brain.reportedAttackUntil = Time.time + duration;
            }
        }
    }

    // ================== Raycasts: line of sight, hit check, pre-fight ==================

    private Transform OpponentRoot => opponentCharacter != null ? opponentCharacter.transform : opponentTarget;

    // Sight is only required while it hasn't been blocked for too long, so a bad obstacle layer can't stall a fight
    private bool LineOfSightRequired => requireLineOfSight && TimeWithoutLineOfSight < lineOfSightTimeout;

    private void CacheOpponentCollider()
    {
        opponentCollider = null;
        if (opponentTarget == null) return;

        Rigidbody opponentRb = opponentTarget.GetComponentInParent<Rigidbody>();
        opponentCollider = opponentRb != null
            ? opponentRb.GetComponent<Collider>()
            : opponentTarget.GetComponentInChildren<Collider>();
    }

    private Vector3 GetBodyCenter(Transform root, Collider col)
    {
        // Collider centre works whether the pivot is at the feet or the middle of the body
        if (col != null) return col.bounds.center;
        return root.position + Vector3.up * eyeHeight;
    }

    private bool IsOwn(Transform t)
    {
        return t.IsChildOf(transform);
    }

    private bool IsOpponent(Transform t)
    {
        Transform root = OpponentRoot;
        return root != null && t.IsChildOf(root);
    }

    /// <summary>Line of sight: true if nothing except the two fighters is between them.</summary>
    public bool CheckLineOfSight()
    {
        if (opponentTarget == null) return false;

        Vector3 from = GetBodyCenter(transform, ownCollider);
        Vector3 to = GetBodyCenter(opponentTarget, opponentCollider);
        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.01f) return true;

        int count = Physics.RaycastNonAlloc(from, delta / distance, rayBuffer, distance,
            obstacleLayers, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            Transform t = rayBuffer[i].transform;
            if (IsOwn(t) || IsOpponent(t)) continue;
            return false; // a wall or prop is in the way
        }
        return true;
    }

    /// <summary>
    /// Hit check: a sphere cast straight ahead (length = Attack Range). True only if the first
    /// thing it reaches is the opponent, i.e. a swing now would have something to hit.
    /// </summary>
    public bool CanHitOpponent()
    {
        if (!HasValidTarget) return false;

        Vector3 forward = character != null ? character.transform.forward : transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f) return false;
        forward.Normalize();

        Vector3 origin = GetBodyCenter(transform, ownCollider);
        int count = Physics.SphereCastNonAlloc(origin, attackRadius, forward, rayBuffer, attackRange,
            obstacleLayers, QueryTriggerInteraction.Ignore);

        float nearest = float.MaxValue;
        bool opponentFirst = false;
        for (int i = 0; i < count; i++)
        {
            Transform t = rayBuffer[i].transform;
            if (IsOwn(t)) continue;

            if (rayBuffer[i].distance < nearest)
            {
                nearest = rayBuffer[i].distance;
                opponentFirst = IsOpponent(t);
            }
        }
        return opponentFirst;
    }

    // How far a lunge can travel before an obstacle, minus a small clearance
    private float GetClearLungeDistance(Vector3 direction, float maxDistance)
    {
        Vector3 origin = GetBodyCenter(transform, ownCollider);
        int count = Physics.RaycastNonAlloc(origin, direction, rayBuffer, maxDistance,
            obstacleLayers, QueryTriggerInteraction.Ignore);

        float clear = maxDistance;
        for (int i = 0; i < count; i++)
        {
            Transform t = rayBuffer[i].transform;
            if (IsOwn(t) || IsOpponent(t)) continue;
            clear = Mathf.Min(clear, rayBuffer[i].distance - lungeClearance);
        }
        return Mathf.Max(0f, clear);
    }

    // Pre-fight check, asked for every frame once Idle's timer finishes. Passes when both
    // fighters are on the ground and there is a clear line between them. After preFightMaxWait
    // the fight starts anyway, so this can never freeze a match.
    private bool PreFightCheckPassed()
    {
        if (preFightRequestTime < 0f) preFightRequestTime = Time.time;

        string reason = null;
        if (!HasGroundBelow(ownCollider, transform)) reason = "this fighter is not on the ground";
        else if (!HasGroundBelow(opponentCollider, OpponentRoot)) reason = "the opponent is not on the ground";
        else if (!CheckLineOfSight()) reason = "line of sight to the opponent is blocked";

        if (reason == null)
        {
            preFightRequestTime = -1f;
            return true;
        }

        if (Time.time - preFightRequestTime >= preFightMaxWait)
        {
            Debug.LogWarning($"[{name}] Pre-fight check timed out ({reason}). Starting the fight anyway.");
            preFightRequestTime = -1f;
            return true;
        }
        return false;
    }

    private bool HasGroundBelow(Collider col, Transform root)
    {
        if (root == null) return false;

        const float originOffset = 0.1f;
        Vector3 origin = col != null
            ? new Vector3(col.bounds.center.x, col.bounds.min.y + originOffset, col.bounds.center.z)
            : root.position + Vector3.up * originOffset;

        int count = Physics.RaycastNonAlloc(origin, Vector3.down, rayBuffer, originOffset + groundCheckDistance,
            groundLayers, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            if (rayBuffer[i].transform.IsChildOf(root)) continue; // the fighter's own colliders
            return true;
        }
        return false;
    }

    // ================== Safety ==================

    private void Arbitrate()
    {
        if (currentState == null) return;
        if (knockOutState != null && currentState == knockOutState) return; // knockout always wins

        if (autoKnockOutOnDeath && knockOutState != null && character != null && !character.IsAlive())
        {
            TransitionToState(knockOutState);
            return;
        }

        if (TimeInState < minStateTime) return;

        bool inCombat = currentState == engageState || currentState == attackState;

        // Opponent defeated, downed or gone: stand down
        if (inCombat && !HasValidTarget)
        {
            if (idleState != null) TransitionToState(idleState);
            return;
        }

        // An attack that never ends
        if (attackState != null && currentState == attackState &&
            TimeInState > maxAttackStateTime && engageState != null)
        {
            TransitionToState(engageState);
            return;
        }

        // Stuck trying to reach the opponent: restart Engage in place (no trip back through Idle)
        if (engageState != null && currentState == engageState && IsStuck())
        {
            RestartCurrentState();
        }
    }

    private void RestartCurrentState()
    {
        currentState.ExitState();
        stateEnterTime = Time.time;
        ResetStuckWindow();
        currentState.EnterState();
    }

    private bool IsStuck()
    {
        // Close enough to fight (footwork keeps us moving, but standing still is fine too)
        if (DistanceToOpponent <= attackRange * 1.2f)
        {
            ResetStuckWindow();
            return false;
        }

        if (Time.time - stuckWindowStart < stuckCheckTime) return false;

        bool stuck = Vector3.Distance(transform.position, stuckAnchor) < stuckMinProgress;
        ResetStuckWindow();
        return stuck;
    }

    private void ResetStuckWindow()
    {
        stuckWindowStart = Time.time;
        stuckAnchor = transform.position;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRange);
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(transform.position, blockRange);
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(transform.position, strafeMinDistance);
        Gizmos.DrawWireSphere(transform.position, strafeMaxDistance);

        if (Application.isPlaying && opponentTarget != null)
        {
            // Green = clear line of sight, red = blocked
            Gizmos.color = HasLineOfSight ? Color.green : Color.red;
            Gizmos.DrawLine(GetBodyCenter(transform, ownCollider), GetBodyCenter(opponentTarget, opponentCollider));

            // Hit check reach
            Gizmos.color = Color.magenta;
            Vector3 origin = GetBodyCenter(transform, ownCollider);
            Gizmos.DrawLine(origin, origin + transform.forward * attackRange);
            Gizmos.DrawWireSphere(origin + transform.forward * attackRange, attackRadius);
        }
    }
}
