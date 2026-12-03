using UnityEngine;

public class FighterFacing : MonoBehaviour
{
    [Header("Target")]
    public Transform opponent;

    [Header("Rotation Settings")]
    [Tooltip("Higher values result in snappier turns.")]
    public float rotationSpeed = 15f;

    [Tooltip("Set to false during attacks so the opponent can sidestep linear moves.")]
    public bool canAutoFace = true;

    void Update()
    {
        if (opponent == null || !canAutoFace) return;

        FaceOpponent();
    }

    public void FaceOpponent()
    {
        // 1. Get the direction vector from this character to the opponent
        Vector3 direction = opponent.position - transform.position;

        // 2. Zero out the Y-axis so the character stays upright when someone jumps
        direction.y = 0f;

        // 3. Avoid errors if both characters are on the exact same X/Z spot
        if (direction.sqrMagnitude > 0.001f)
        {
            // 4. Calculate target rotation and smoothly turn toward it
            Quaternion targetRotation = Quaternion.LookRotation(direction);
            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                rotationSpeed * Time.deltaTime
            );
        }
    }
}