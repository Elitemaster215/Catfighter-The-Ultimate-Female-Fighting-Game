using UnityEngine;
using System.Collections;
using UnityEngine.SceneManagement;

public class AIKnockOutState : AIState
{
    [Header("UI Scene Reset Settings")]
    [SerializeField] private GameObject knockOutPanel;
    [SerializeField] private float showUIPanelDelay = 1.0f;
    [SerializeField] private float sceneResetDelay = 3.0f;

    [SerializeField] private bool isFighter1 = false;

    [Header("Ground Settle (Physics Raycast)")]
    [Tooltip("After the knockout, wait for the body to land and stop, then freeze it so it doesn't slide or jitter.")]
    [SerializeField] private bool settleOnGround = true;
    [SerializeField] private LayerMask groundLayers = ~0;
    [Tooltip("The ray starts this far above the bottom of the character's collider.")]
    [SerializeField] private float groundRayOriginOffset = 0.1f;
    [Tooltip("How far below the bottom of the collider still counts as ground.")]
    [SerializeField] private float groundCheckDistance = 0.15f;
    [Tooltip("Below this speed (m/s) the body counts as stopped.")]
    [SerializeField] private float settleSpeed = 0.1f;
    [Tooltip("The body must be grounded and stopped for this long before it is frozen.")]
    [SerializeField] private float settleTime = 0.15f;
    [Tooltip("Give up waiting after this long (the body is left as it is).")]
    [SerializeField] private float maxSettleWait = 3f;

    private Transform bodyRoot;
    private Rigidbody bodyRb;
    private Collider bodyCollider;
    private readonly RaycastHit[] hitBuffer = new RaycastHit[8];

    public override void EnterState()
    {
        if (brain.Character != null)
        {
            //Zero out the locomotion parameters
            brain.Character.UpdateMovementAnimation(Vector2.zero);

            //Trigger the knockedOut animation
            brain.Character.ExecuteKnockOut();

            bodyRoot = brain.Character.transform;
            bodyRb = brain.Character.GetComponentInParent<Rigidbody>();
            bodyCollider = bodyRb != null ? bodyRb.GetComponent<Collider>() : null;

            if (settleOnGround && bodyRb != null)
            {
                StartCoroutine(SettleOnGroundRoutine());
            }
        }
        StartCoroutine(KnockOutSequenceRoutine());
    }
    // start the coroutine to reset the scene

    private IEnumerator KnockOutSequenceRoutine()
    {
        // if fighter 1 was knocked out
       if(isFighter1)
        {
            MatchData.Fighter2Wins++; // Fighter 2 wins the round
        }
        else
        {
            MatchData.Fighter1Wins++;
        }

            yield return new WaitForSeconds(showUIPanelDelay);

        if (knockOutPanel != null)
        {
            knockOutPanel.SetActive(true);
        }

        yield return new WaitForSeconds(sceneResetDelay);

        // Evaluate Match Winner vs Next Round
        if (MatchData.HasFighter1WonMatch())
        {
            Debug.Log($"MATCH OVER: Fighter 1 Wins the Match! ({MatchData.Fighter1Wins} - {MatchData.Fighter2Wins})");
            MatchData.ResetMatch();
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }
        else
        {
            Debug.Log($"ROUND OVER: Fighter 1 leads ({MatchData.Fighter1Wins} - {MatchData.Fighter2Wins})");
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }
    }

    // Runs alongside the UI sequence above. The killing blow can launch the fighter, so
    // wait until a raycast says it is on the ground AND it has stopped moving, then freeze it.
    private IEnumerator SettleOnGroundRoutine()
    {
        WaitForFixedUpdate wait = new WaitForFixedUpdate();
        Vector3 lastPosition = bodyRb.position;
        float stillTime = 0f;
        float elapsed = 0f;

        while (elapsed < maxSettleWait)
        {
            yield return wait;
            elapsed += Time.fixedDeltaTime;

            float speed = (bodyRb.position - lastPosition).magnitude / Time.fixedDeltaTime;
            lastPosition = bodyRb.position;

            if (IsGrounded() && speed <= settleSpeed) stillTime += Time.fixedDeltaTime;
            else stillTime = 0f;

            if (stillTime >= settleTime)
            {
                bodyRb.constraints = RigidbodyConstraints.FreezeAll;
                yield break;
            }
        }

        Debug.LogWarning($"[{name}] Knocked out body did not settle on the ground within {maxSettleWait}s. " +
                         "Check Ground Layers and Ground Check Distance.");
    }

    // Downward raycast from just above the bottom of the character's collider.
    // The character's own colliders (body and hitboxes) are ignored.
    private bool IsGrounded()
    {
        if (bodyRoot == null) return false;

        Vector3 origin = GetRayOrigin();
        float length = groundRayOriginOffset + groundCheckDistance;

        int count = Physics.RaycastNonAlloc(origin, Vector3.down, hitBuffer, length,
            groundLayers, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            if (hitBuffer[i].transform.IsChildOf(bodyRoot)) continue; // our own collider
            return true;
        }
        return false;
    }

    // Uses the collider's bottom so it works whether the pivot is at the feet or the centre
    private Vector3 GetRayOrigin()
    {
        if (bodyCollider != null)
        {
            Bounds b = bodyCollider.bounds;
            return new Vector3(b.center.x, b.min.y + groundRayOriginOffset, b.center.z);
        }
        return bodyRoot.position + Vector3.up * groundRayOriginOffset;
    }

    public override void UpdateState()
    {
    }

    public override void ExitState()
    {
    }

    public void SetIsFigher1(bool fighter1)
    {
        isFighter1 = fighter1;
    }

    private void OnDrawGizmosSelected()
    {
        if (bodyRoot == null) return;

        Vector3 origin = GetRayOrigin();
        Gizmos.color = IsGrounded() ? Color.green : Color.red;
        Gizmos.DrawLine(origin, origin + Vector3.down * (groundRayOriginOffset + groundCheckDistance));
    }

}
