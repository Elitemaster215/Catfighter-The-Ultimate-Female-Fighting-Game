using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Picks and maintains a fighter's target using evaluation filters, and guards
/// against the things that cause lockups: flip-flopping between targets,
/// unreachable targets, dead targets and agents that stop making progress.
///
/// Every fighter that should take part in targeting (as a chooser or as a
/// candidate) needs one of these. Call Initialize() after adding it.
/// </summary>
[DisallowMultipleComponent]
public class TargetSelector : MonoBehaviour
{
    // Every active selector is both a chooser and a candidate for the others.
    private static readonly List<TargetSelector> Registry = new List<TargetSelector>();

    [Header("Identity")]
    [Tooltip("Fighters on the same team are never targeted.")]
    public int teamId = 0;

    [Header("Evaluation filters")]
    [SerializeField] private float evaluationInterval = 0.25f;
    [SerializeField] private float maxTargetRange = 60f;
    [Tooltip("Reject targets with no complete NavMesh path. Only used when a NavMeshAgent is present.")]
    [SerializeField] private bool validatePath = true;
    [SerializeField] private float maxPathLength = 120f;
    [SerializeField] private float navSampleDistance = 2f;

    [Header("Anti flip-flop")]
    [Tooltip("Minimum time between voluntary target switches.")]
    [SerializeField] private float retargetCooldown = 1.5f;
    [Tooltip("Bonus (0-1 score scale) that the current target gets, so a rival must be clearly better to steal focus.")]
    [SerializeField] private float stickiness = 0.25f;
    [Tooltip("This many switches inside the window triggers a temporary lock on the current target.")]
    [SerializeField] private int maxSwitchesInWindow = 3;
    [SerializeField] private float switchWindow = 6f;
    [SerializeField] private float lockDuration = 4f;

    [Header("Stuck detection")]
    [SerializeField] private float stuckCheckTime = 2.5f;
    [Tooltip("Moving less than this over the check time counts as stuck.")]
    [SerializeField] private float minProgress = 0.4f;
    [Tooltip("Inside this distance the fighter is considered engaged, not stuck.")]
    [SerializeField] private float engagedDistance = 2.5f;
    [SerializeField] private float blacklistDuration = 4f;
    [SerializeField] private bool resetAgentPathOnStuck = true;

    /// <summary>The chosen target, or null if nothing valid exists.</summary>
    public Transform CurrentTarget { get; private set; }
    public TargetSelector CurrentSelector { get; private set; }

    /// <summary>Raised whenever the target changes (null = no valid target).</summary>
    public event Action<Transform> TargetChanged;
    /// <summary>Raised when this fighter stopped making progress toward its target.</summary>
    public event Action TargetStuck;

    private AIBrain brain;
    private NavMeshAgent agent;
    private bool usePathValidation;

    private Func<bool> aliveProvider;
    private bool markedDead;

    private float nextEvaluation;
    private float lastSwitchTime = -999f;
    private float lockUntil;
    private readonly Queue<float> switchTimes = new Queue<float>();
    private readonly Dictionary<TargetSelector, float> blacklist = new Dictionary<TargetSelector, float>();

    private Vector3 stuckAnchor;
    private float stuckTimer;
    private readonly NavMeshPath pathBuffer = new NavMeshPath();

    public bool IsAlive =>
        !markedDead && this != null && isActiveAndEnabled && (aliveProvider == null || aliveProvider());

    // ------------------------------------------------------------------

    private void Awake()
    {
        brain = GetComponent<AIBrain>();
        agent = GetComponent<NavMeshAgent>();
        usePathValidation = validatePath && agent != null;
    }

    private void OnEnable()
    {
        if (!Registry.Contains(this)) Registry.Add(this);
        ResetStuck();
    }

    private void OnDisable()
    {
        Registry.Remove(this);
    }

    /// <summary>Set the team and (optionally) a callback that says whether this fighter is still alive.</summary>
    public void Initialize(int team, Func<bool> aliveCheck = null)
    {
        teamId = team;
        aliveProvider = aliveCheck;
        markedDead = false;
        nextEvaluation = 0f;
    }

    public void MarkDead() { markedDead = true; }

    /// <summary>Drop the current target's cooldown/lock and re-evaluate on the next frame.</summary>
    public void ForceRetarget()
    {
        lockUntil = 0f;
        nextEvaluation = 0f;
        Evaluate(true);
    }

    // ------------------------------------------------------------------

    private void Update()
    {
        if (!IsAlive) return;

        TickStuckDetection(Time.deltaTime);

        if (Time.time < nextEvaluation) return;
        nextEvaluation = Time.time + evaluationInterval;
        Evaluate(false);
    }

    private void Evaluate(bool force)
    {
        PruneBlacklist();

        TargetSelector best = null;
        float bestScore = float.MinValue;
        bool currentStillValid = false;

        for (int i = 0; i < Registry.Count; i++)
        {
            TargetSelector candidate = Registry[i];
            if (!PassesFilters(candidate, out float distance)) continue;

            float score = Mathf.Clamp01(1f - distance / maxTargetRange);

            if (candidate == CurrentSelector)
            {
                currentStillValid = true;
                score += stickiness; // hysteresis
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        Transform chosen = best != null ? best.transform : null;
        if (chosen == CurrentTarget) return;

        // A still-valid target can only be swapped after the cooldown / lock.
        // An invalid one (dead, unreachable, blacklisted) is replaced immediately.
        if (!force && currentStillValid)
        {
            if (Time.time < lastSwitchTime + retargetCooldown) return;
            if (Time.time < lockUntil) return;
        }

        ApplyTarget(best);
    }

    // ---------------- Filters ----------------

    private bool PassesFilters(TargetSelector candidate, out float distance)
    {
        distance = 0f;

        if (candidate == null || candidate == this) return false;           // self / destroyed
        if (candidate.teamId == teamId) return false;                       // friendly
        if (!candidate.IsAlive) return false;                               // dead / inactive
        if (blacklist.TryGetValue(candidate, out float until) && Time.time < until) return false; // recently stuck on

        Vector3 delta = candidate.transform.position - transform.position;
        delta.y = 0f;
        distance = delta.magnitude;
        if (distance > maxTargetRange) return false;                        // out of range

        if (usePathValidation)
        {
            if (!TryGetPathLength(candidate.transform.position, out float pathLength)) return false; // unreachable
            if (pathLength > maxPathLength) return false;
            distance = pathLength; // score by walking distance, not straight line
        }

        return true;
    }

    private bool TryGetPathLength(Vector3 destination, out float length)
    {
        length = 0f;
        int areaMask = agent != null ? agent.areaMask : NavMesh.AllAreas;

        if (!NavMesh.SamplePosition(transform.position, out NavMeshHit from, navSampleDistance, areaMask)) return false;
        if (!NavMesh.SamplePosition(destination, out NavMeshHit to, navSampleDistance, areaMask)) return false;
        if (!NavMesh.CalculatePath(from.position, to.position, areaMask, pathBuffer)) return false;
        if (pathBuffer.status != NavMeshPathStatus.PathComplete) return false; // partial = would run forever

        Vector3[] corners = pathBuffer.corners;
        for (int i = 1; i < corners.Length; i++)
            length += Vector3.Distance(corners[i - 1], corners[i]);
        return true;
    }

    // ---------------- Applying a target ----------------

    private void ApplyTarget(TargetSelector newTarget)
    {
        Transform newTransform = newTarget != null ? newTarget.transform : null;

        // Count switches between two real targets to detect ping-ponging
        if (newTransform != null && CurrentTarget != null)
        {
            switchTimes.Enqueue(Time.time);
            while (switchTimes.Count > 0 && Time.time - switchTimes.Peek() > switchWindow)
                switchTimes.Dequeue();

            if (switchTimes.Count >= maxSwitchesInWindow)
            {
                lockUntil = Time.time + lockDuration;
                switchTimes.Clear();
            }
        }

        CurrentTarget = newTransform;
        CurrentSelector = newTarget;
        lastSwitchTime = Time.time;
        ResetStuck();

        // Never hand the brain a null: keep whatever it had until a real target exists.
        if (newTransform != null && brain != null)
            brain.SetTarget(newTransform);

        TargetChanged?.Invoke(newTransform);
    }

    // ---------------- Stuck handling ----------------

    private void TickStuckDetection(float deltaTime)
    {
        if (CurrentTarget == null || CurrentSelector == null || !CurrentSelector.IsAlive)
        {
            ResetStuck();
            return;
        }

        Vector3 toTarget = CurrentTarget.position - transform.position;
        toTarget.y = 0f;
        if (toTarget.magnitude <= engagedDistance)
        {
            ResetStuck(); // in fighting range, standing still is fine
            return;
        }

        stuckTimer += deltaTime;
        if (stuckTimer < stuckCheckTime) return;

        float moved = Vector3.Distance(transform.position, stuckAnchor);
        bool stuck = moved < minProgress;
        ResetStuck();

        if (stuck) HandleStuck();
    }

    private void HandleStuck()
    {
        TargetStuck?.Invoke();

        // Nudge the agent so the brain requests a fresh path
        if (resetAgentPathOnStuck && agent != null && agent.enabled && agent.isOnNavMesh)
            agent.ResetPath();

        TargetSelector stuckOn = CurrentSelector;
        if (stuckOn == null) return;

        // Only blacklist when there is somewhere else to go. With a single opponent
        // we keep the target (a blacklist would leave the AI with nothing to do).
        if (!HasAlternativeTo(stuckOn)) return;

        blacklist[stuckOn] = Time.time + blacklistDuration;
        Evaluate(true);
    }

    private bool HasAlternativeTo(TargetSelector excluded)
    {
        for (int i = 0; i < Registry.Count; i++)
        {
            TargetSelector candidate = Registry[i];
            if (candidate == excluded) continue;
            if (PassesFilters(candidate, out _)) return true;
        }
        return false;
    }

    private void ResetStuck()
    {
        stuckTimer = 0f;
        stuckAnchor = transform.position;
    }

    private void PruneBlacklist()
    {
        if (blacklist.Count == 0) return;

        List<TargetSelector> expired = null;
        foreach (KeyValuePair<TargetSelector, float> entry in blacklist)
        {
            if (entry.Key == null || Time.time >= entry.Value)
            {
                if (expired == null) expired = new List<TargetSelector>();
                expired.Add(entry.Key);
            }
        }
        if (expired == null) return;
        for (int i = 0; i < expired.Count; i++) blacklist.Remove(expired[i]);
    }
}
