using TMPro;
using UnityEngine;

public class MatchTimer : MonoBehaviour
{
    [SerializeField] private float startTime = 90f;          // seconds
    [SerializeField] private TMP_Text timerText;             // the UI text that shows the time
    [SerializeField] private float lowTimeWarning = 10f;     // turns red below this

    private float timeLeft;
    private bool running;

    private void Start()
    {
        timeLeft = startTime;
        running = true;
        UpdateText();
    }

    private void Update()
    {
        if (!running) return;

        timeLeft -= Time.deltaTime;      // real seconds, whatever the frame rate
        if (timeLeft <= 0f)
        {
            timeLeft = 0f;
            running = false;
            TimeUp();
        }
        UpdateText();
    }

    private void UpdateText()
    {
        int seconds = Mathf.CeilToInt(timeLeft);
        timerText.text = $"{seconds / 60}:{seconds % 60:00}";   // e.g. 1:05
        timerText.color = timeLeft <= lowTimeWarning ? Color.red : Color.white;
    }

    private void TimeUp()
    {
        Debug.Log("TIME!");
        // Put your game's time-up rule here, e.g. whoever has more health wins.
    }

    // Other scripts can call these (e.g. pause during an intro, reset each round).
    public void StopTimer() => running = false;
    public void StartTimer() => running = true;
    public void ResetTimer() { timeLeft = startTime; UpdateText(); }
}
}
