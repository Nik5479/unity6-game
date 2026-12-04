using UnityEngine;

/// <summary>
/// PHASE 7 — sequential subtitle dialogue + one binary choice.
/// Lines show one at a time as subtitles (force-replaced via
/// MobileControls.ShowSubtitleNow, so a dialogue line never queues
/// behind a monster subtitle); ACTION / E advances. A binary choice
/// pauses advancing until the player taps a button or presses 1 / 2.
/// Walking more than 6 m from the speaker cancels the dialogue without
/// firing its completion callback.
/// </summary>
public class DialogueManager : MonoBehaviour
{
    public static DialogueManager Instance;

    public GameManager gameManager;

    // Walk-away cancel distance (metres from the speaker).
    public const float CancelDistance = 6f;
    // A dialogue line stays until advanced (or cancelled); the long
    // duration only bounds it if the player never presses ACTION.
    private const float kLineDuration = 30f;

    private string[] lines;
    private int lineIndex;
    private Transform speaker;
    private System.Action onComplete;
    private System.Action<int> onChoice;
    private bool dialogueActive;
    private bool choiceActive;
    private Transform playerTransform;

    public bool IsDialogueActive { get { return dialogueActive; } }
    public bool IsChoiceActive { get { return choiceActive; } }

    void Awake()
    {
        Instance = this;
    }

    void Update()
    {
        // Walk-away cancel: the player left the speaker mid-dialogue.
        if ((dialogueActive || choiceActive) && speaker != null)
        {
            if (playerTransform == null)
            {
                GameObject player = GameObject.Find("Player");
                if (player != null) playerTransform = player.transform;
            }
            if (playerTransform != null
                && Vector3.Distance(playerTransform.position, speaker.position) > CancelDistance)
            {
                CancelDialogue();
            }
        }
    }

    public void ShowDialogue(string[] lines, Transform speaker, System.Action onComplete)
    {
        if (dialogueActive) return;
        if (lines == null || lines.Length == 0)
        {
            if (onComplete != null) onComplete();
            return;
        }
        this.lines = lines;
        this.lineIndex = 0;
        this.speaker = speaker;
        this.onComplete = onComplete;
        dialogueActive = true;
        ShowCurrentLine();
    }

    public void ShowChoice(string question, string optionA, string optionB, System.Action<int> onChoice)
    {
        if (gameManager == null || gameManager.ui == null) return;
        this.onChoice = onChoice;
        choiceActive = true;
        // The choice is part of the dialogue session: advancing stays
        // blocked (Advance no-ops while a choice shows) and a fresh
        // TalkTo is ignored until the player picks an option.
        dialogueActive = true;
        gameManager.ui.ShowDialogueChoice(optionA, optionB, Choose);
        ShowLineText(question);
    }

    public void Advance()
    {
        // A choice is showing: the player must tap a choice or press
        // 1 / 2 — ACTION does nothing.
        if (!dialogueActive || choiceActive) return;
        lineIndex++;
        if (lineIndex >= lines.Length)
        {
            // Clear state BEFORE firing the callback: the callback may
            // open a choice (ShowChoice) or a follow-up dialogue, and
            // those must not be clobbered by this method's cleanup.
            System.Action cb = onComplete;
            HideLine();
            lines = null;
            onComplete = null;
            // NOTE: the speaker is kept — a choice may follow this
            // dialogue, and walk-away cancel still applies to it.
            dialogueActive = false;
            if (cb != null) cb();
            return;
        }
        ShowCurrentLine();
    }

    public void Choose(int index)
    {
        if (!choiceActive) return;
        System.Action<int> cb = onChoice;
        onChoice = null;
        choiceActive = false;
        dialogueActive = false;
        speaker = null;
        HideChoiceUi();
        HideLine();
        if (cb != null) cb(index);
    }

    public void CancelDialogue()
    {
        if (!dialogueActive && !choiceActive) return;
        // Deliberately does NOT fire onComplete / onChoice.
        onComplete = null;
        onChoice = null;
        dialogueActive = false;
        choiceActive = false;
        speaker = null;
        lines = null;
        HideChoiceUi();
        HideLine();
    }

    private void ShowCurrentLine()
    {
        string text = lines[lineIndex];
        if (lineIndex == 0)
        {
            text = text + " — HAND dabao";
        }
        ShowLineText(text);
    }

    private void ShowLineText(string text)
    {
        if (gameManager != null && gameManager.ui != null)
        {
            gameManager.ui.ShowSubtitleNow(text, kLineDuration);
        }
        else if (gameManager != null)
        {
            // Fallback if the HUD is not wired yet — queued subtitle.
            gameManager.ShowSubtitle(text, kLineDuration);
        }
    }

    private void HideLine()
    {
        if (gameManager != null && gameManager.ui != null)
        {
            gameManager.ui.ShowSubtitleNow("", 0f);
        }
    }

    private void HideChoiceUi()
    {
        if (gameManager != null && gameManager.ui != null)
        {
            gameManager.ui.HideDialogueChoice();
        }
    }
}
