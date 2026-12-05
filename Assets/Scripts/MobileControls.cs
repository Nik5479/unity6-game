using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Mobile controls + HUD, built entirely at runtime (no hand-written
/// UI scene YAML). Creates:
///  - Canvas (ScreenSpaceOverlay + SafeArea panel) + EventSystem
///  - virtual joystick (bottom-left), buttons RUN / JUMP / ACTION /
///    TORCH / LOCK (bottom-right + top-right)
///  - subtitle line (monster's mimicked voice), objective (top-left),
///    centre announcement + restart button
/// All text is Roman Hinglish (ASCII) so the built-in font renders it.
/// </summary>
public class MobileControls : MonoBehaviour
{
    public PlayerController player;
    public TorchController torch;
    public GameManager gameManager;

    private VirtualJoystick joystick;
    private Text subtitleText;
    private CanvasGroup subtitleGroup;
    private Text objectiveText;
    private Text centerText;
    private Button restartButton;
    private Button torchButton;
    private Button lockButton;
    private Button actionButton;
    private float subtitleUntil;
    // PHASE 9 (Worker B): real FIFO subtitle queue — the old single
    // slot (subtitleQueued) silently DROPPED a third line arriving
    // while one showed + one queued (e.g. the 4 back-to-back intro
    // lines in VillageBuilder, of which only 2 ever showed). Every
    // ShowSubtitle line is now enqueued and drained in order; nothing
    // is ever dropped. ShowSubtitleNow still clears the whole queue.
    private struct SubtitleLine
    {
        public string text;
        public float duration;
    }
    private readonly Queue<SubtitleLine> subtitleQueue = new Queue<SubtitleLine>();
    // Lines waiting to show, NOT counting the one currently showing.
    public int SubtitleQueueCount { get { return subtitleQueue.Count; } }
    // ROUND 4 DOOR: proximity prompt for the house door (there was NO
    // prompt at all — the player never learned the hand button opens
    // the door). DoorPromptActive is the test-visible state.
    private bool doorPromptShown;
    private SpriteRenderer doorPromptIcon;
    public bool DoorPromptActive { get; private set; }
    // SMOOTHNESS (2026-11-27): cached per-frame lookups. Camera.main is
    // a tag search and GetComponent<Image> is a native call; both ran
    // every frame in UpdateDoorPrompt / SetActionPrompt. The action
    // button's Image is cached at build time; the camera is cached
    // lazily (it exists by the time the prompt can show).
    private Image actionButtonImage;
    private Camera mainCam;
    private bool lastActionPromptState;
    // PHASE 3 (2026-12-04): cached per-call lookups. SetTorchState /
    // SetLockState ran GetComponent<Image> on every call — the images
    // are now cached at build time (see BuildUI).
    private Image torchButtonImage;
    private Image lockButtonImage;
    // PHASE 7: dialogue choice buttons (built in BuildUI, hidden until
    // a binary choice is showing).
    private Button choiceButtonA;
    private Button choiceButtonB;
    private Text choiceLabelA;
    private Text choiceLabelB;
    private System.Action<int> choiceCallback;
    public bool IsDialogueChoiceActive { get; private set; }
    // PHASE 8 (Worker A): health/stamina bars (top-left, under the
    // objective) + pause button. Bars are code-drawn Images, no assets.
    private Button pauseButton;
    private Image healthFill;
    private Image staminaFill;
    private float lastHealthFrac = 1f;
    private float lastStaminaFrac = 1f;
    private const float kBarWidth = 220f;
    // PHASE 9 (Worker B): torch battery bar (amber, under stamina) +
    // pause menu + settings panel. All children of the SafeArea
    // hudRoot; code-drawn only, same pattern as the existing HUD.
    private Image torchFill;
    private float lastTorchFrac = 1f;
    private bool torchPulsing;
    private float lastTorchPulseStep = -1f;
    private static readonly Color kTorchColor = new Color(1f, 0.65f, 0.15f, 0.95f);
    private static readonly Color kTorchLowColor = new Color(0.9f, 0.45f, 0.05f, 0.95f);
    private static readonly Color kTorchBrightColor = new Color(1f, 0.85f, 0.3f, 1f);
    // Torch battery fraction (0..1); 1 when no torch is wired.
    public float TorchBatteryFrac
    {
        get
        {
            if (torch == null || torch.MaxBattery <= 0f) return 1f;
            return Mathf.Clamp01(torch.BatteryLevel / torch.MaxBattery);
        }
    }
    private GameObject pauseMenuPanel;
    private Button settingsButton;
    private Text settingsButtonLabel;
    private GameObject settingsPanel;
    private Button mediumQualityButton;
    private Button highQualityButton;
    private Text volumeValueText;
    private Text sensitivityValueText;
    private bool pauseMenuOpen;
    // True while the pause menu panel is visible.
    public bool IsPauseMenuOpen { get { return pauseMenuOpen; } }
    // True while the settings panel inside the pause menu is open.
    public bool IsSettingsOpen { get; private set; }
    // Saved quality: 0 = Medium (default, exactly today's build),
    // 1 = High. PlayerPrefs key "FV_Quality".
    private int qualityHigh;
    public int QualityLevel { get { return qualityHigh; } }
    private const string kQualityPref = "FV_Quality";
    private const string kSensitivityPref = "FV_Sensitivity";

    private static readonly Color kBtnColor = new Color(0.12f, 0.12f, 0.16f, 0.62f);
    private static readonly Color kBtnOnColor = new Color(0.85f, 0.55f, 0.15f, 0.85f);

    // ------------------------------------------------------------------
    // UI shader/material fix (magenta buttons on device).
    // Root cause: the scene has no Canvas, so the UI/Default shader was
    // stripped from the Android build and every runtime-built Image/Text
    // rendered with the magenta error material. The fix is two layers:
    //  (1) ProjectSettings/GraphicsSettings AlwaysIncludedShaders now
    //      lists the UI shaders, and (2) every Graphic created here gets
    //      an EXPLICIT material from Shader.Find + a real white sprite,
    //      so nothing depends on Unity's default UI material. If the
    //      shader is still missing, the error is logged (never silent).
    // ------------------------------------------------------------------
    private static Shader s_uiShader;
    private static Shader s_uiFontShader;
    private static Sprite s_whiteSprite;
    // PHASE 3 (2026-12-04): ApplyUiMaterial creates one runtime Material
    // per Graphic (~30 across the HUD + the VillageBuilder boot text).
    // They were never destroyed — a leak on every scene load / restart.
    // Every material created here is tracked and destroyed in OnDestroy.
    private static readonly List<Material> s_createdMaterials = new List<Material>();

    public static Shader UiDefaultShader()
    {
        if (s_uiShader == null)
        {
            try { s_uiShader = Shader.Find("UI/Default"); } catch (System.Exception) { s_uiShader = null; }
            if (s_uiShader == null)
            {
                Debug.LogWarning("[MobileControls] UI/Default shader NOT found — UI will render magenta!");
            }
        }
        return s_uiShader;
    }

    public static Shader UiDefaultFontShader()
    {
        if (s_uiFontShader == null)
        {
            try { s_uiFontShader = Shader.Find("UI/Default Font"); } catch (System.Exception) { s_uiFontShader = null; }
            if (s_uiFontShader == null)
            {
                // Fallback: UI/Default samples the font texture the same way.
                s_uiFontShader = UiDefaultShader();
            }
        }
        return s_uiFontShader;
    }

    // White 1x1 sprite shared by all runtime-built Images (an Image with a
    // null sprite is undefined behaviour on some drivers).
    public static Sprite WhiteSprite()
    {
        if (s_whiteSprite == null)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, Color.white);
            t.Apply();
            s_whiteSprite = Sprite.Create(t, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 100f);
        }
        return s_whiteSprite;
    }

    // Give a runtime-built Graphic a real material + (for Images) a real
    // sprite. Safe to call from other builders (VillageBuilder boot text).
    public static void ApplyUiMaterial(Graphic g, bool isText)
    {
        if (g == null) return;
        try
        {
            Shader s = isText ? UiDefaultFontShader() : UiDefaultShader();
            if (s != null)
            {
                // PHASE 3: track the runtime material so OnDestroy can
                // destroy it (was leaked — one per Graphic, ~30 total).
                Material m = new Material(s);
                g.material = m;
                s_createdMaterials.Add(m);
            }
            if (!isText)
            {
                Image img = g as Image;
                if (img != null && img.sprite == null)
                {
                    img.sprite = WhiteSprite();
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[MobileControls] ApplyUiMaterial failed: " + e.Message);
        }
    }

    void Awake()
    {
        BuildUI();
    }

    // PHASE 3 (2026-12-04): destroy the runtime materials ApplyUiMaterial
    // created (HUD + boot text). Safe because this component lives as long
    // as its scene: the boot text is destroyed at FinishBuild, and the HUD
    // canvas is a child of this GameObject, so by the time OnDestroy runs
    // no live Graphic still references these materials. The shared white
    // 1x1 texture is destroyed too — WhiteSprite() recreates it on demand
    // if a later scene rebuilds the UI.
    void OnDestroy()
    {
        try
        {
            foreach (Material m in s_createdMaterials)
            {
                if (m != null) Destroy(m);
            }
            s_createdMaterials.Clear();
            if (s_whiteSprite != null)
            {
                Texture tex = s_whiteSprite.texture;
                if (tex != null) Destroy(tex);
                s_whiteSprite = null;
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[MobileControls] OnDestroy cleanup failed: " + e.Message);
        }
    }

    void Update()
    {
        if (player != null && joystick != null)
        {
            player.moveInput = joystick.Value;
        }
        if (subtitleText != null)
        {
            if (Time.time > subtitleUntil)
            {
                // PHASE 9: drain the FIFO in order — each queued line
                // shows for its own duration, then the next. Never drop.
                if (subtitleQueue.Count > 0)
                {
                    SubtitleLine next = subtitleQueue.Dequeue();
                    subtitleText.text = next.text;
                    subtitleUntil = Time.time + next.duration;
                    if (subtitleGroup != null) subtitleGroup.alpha = 1f;
                }
                else
                {
                    subtitleText.text = "";
                    if (subtitleGroup != null) subtitleGroup.alpha = 0f;
                }
            }
            else if (subtitleGroup != null)
            {
                // Phase 1 (2026-11-08): fade the subtitle out over its
                // last 0.8 s instead of snapping it off — and it always
                // fades, never lingers on screen after the line ends.
                subtitleGroup.alpha = Mathf.Clamp01((subtitleUntil - Time.time) / 0.8f);
            }
        }
        // E = interact on keyboard.
        if (Input.GetKeyDown(KeyCode.E) && player != null)
        {
            player.Interact();
        }
        // L = lock on keyboard.
        if (Input.GetKeyDown(KeyCode.L) && gameManager != null)
        {
            gameManager.ToggleLock();
        }
        // PHASE 8: P = pause (same path as the pause button).
        if (Input.GetKeyDown(KeyCode.P))
        {
            TogglePause();
        }
        // PHASE 8: health/stamina bars follow the live values.
        UpdateBars();
        // PHASE 9: a game-over / survived banner must never sit under
        // the pause menu — if the game ended while paused, hide the
        // menu (GameOver/Survived show the centre banner themselves).
        // Unreachable in practice (time is frozen while paused, so no
        // death path can fire), but cheap insurance.
        if (gameManager != null && gameManager.IsOver && pauseMenuOpen)
        {
            HidePauseMenu();
        }
        // PHASE 7: dialogue choice keys — 1 = first option, 2 = second.
        if (IsDialogueChoiceActive)
        {
            if (Input.GetKeyDown(KeyCode.Alpha1)) ChoicePicked(0);
            else if (Input.GetKeyDown(KeyCode.Alpha2)) ChoicePicked(1);
        }
        // ROUND 4 DOOR: proximity prompt for the house door.
        UpdateDoorPrompt();
    }

    // ROUND 4 DOOR: when the player is near his closed, unlocked door,
    // the ACTION (hand) button pulses amber + grows, a floating hand
    // icon appears above the door, and (once) a subtitle tells him what
    // to press. Icon-first, per the icon-only controls rule — no words
    // on the button itself.
    private void UpdateDoorPrompt()
    {
        if (gameManager == null || gameManager.playerDoor == null || player == null)
        {
            SetActionPrompt(false);
            if (doorPromptIcon != null) doorPromptIcon.gameObject.SetActive(false);
            DoorPromptActive = false;
            return;
        }
        DoorController dc = gameManager.playerDoor;
        Vector3 dp = dc.DoorCenter;
        Vector3 pp = player.transform.position;
        float dx = pp.x - dp.x;
        float dz = pp.z - dp.z;
        float distXZ = Mathf.Sqrt(dx * dx + dz * dz);
        bool inRange = distXZ < 3.5f;
        bool prompt = inRange && !dc.IsOpen && !dc.IsLocked;
        DoorPromptActive = prompt;
        SetActionPrompt(prompt);
        if (prompt)
        {
            EnsureDoorPromptIcon(dp);
            if (doorPromptIcon != null)
            {
                doorPromptIcon.gameObject.SetActive(true);
                if (mainCam == null) mainCam = Camera.main;
                if (mainCam != null)
                {
                    doorPromptIcon.transform.LookAt(mainCam.transform.position);
                }
            }
            if (!doorPromptShown)
            {
                doorPromptShown = true;
                gameManager.ShowSubtitle("HAND dabao — darwaza kholo", 3f);
            }
        }
        else if (doorPromptIcon != null)
        {
            doorPromptIcon.gameObject.SetActive(false);
        }
    }

    private void EnsureDoorPromptIcon(Vector3 doorCenter)
    {
        if (doorPromptIcon != null) return;
        GameObject go = new GameObject("DoorPromptIcon");
        doorPromptIcon = go.AddComponent<SpriteRenderer>();
        doorPromptIcon.sprite = ControlIcons.IconSprite(ControlIcons.IconKind.Hand);
        doorPromptIcon.color = new Color(1f, 0.7f, 0.2f, 0.95f);
        // Above the door, just outside the wall face, so it reads while
        // approaching and never hides behind the panel. Sprite is 256 px
        // at 100 ppu (2.56 m native) — 0.35 scale reads ~0.9 m.
        doorPromptIcon.transform.position = doorCenter + new Vector3(0.8f, 1.8f, 0f);
        doorPromptIcon.transform.localScale = Vector3.one * 0.35f;
        go.SetActive(false);
    }

    private void SetActionPrompt(bool on)
    {
        if (actionButton == null || actionButtonImage == null) return;
        if (on)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
            actionButtonImage.color = Color.Lerp(kBtnColor, kBtnOnColor, 0.6f + 0.4f * pulse);
            actionButton.transform.localScale = Vector3.one * (1f + 0.15f * pulse);
            lastActionPromptState = true;
        }
        else if (lastActionPromptState)
        {
            // Off state: apply ONCE when leaving the prompt. The old code
            // re-set colour + RectTransform scale every frame while off,
            // which dirties the HUD canvas and forces a full UI rebuild
            // every frame even when nothing on screen is changing.
            actionButtonImage.color = kBtnColor;
            actionButton.transform.localScale = Vector3.one;
            lastActionPromptState = false;
        }
    }

    // PHASE 9: enqueue the line — it shows after the current line
    // (and any lines already waiting) finishes, in call order. The
    // queue check keeps FIFO strict even if Update has not run yet
    // this frame: a line must never jump ahead of a waiting line.
    public void ShowSubtitle(string text, float duration)
    {
        if (subtitleText == null) return;
        if (Time.time < subtitleUntil || subtitleQueue.Count > 0)
        {
            subtitleQueue.Enqueue(new SubtitleLine { text = text, duration = duration });
            return;
        }
        subtitleText.text = text;
        subtitleUntil = Time.time + duration;
        if (subtitleGroup != null) subtitleGroup.alpha = 1f;
    }

    // PHASE 7: force-replace the subtitle immediately and clear any
    // queued line — dialogue lines must never wait behind a monster
    // subtitle. Used by DialogueManager (and to hide a line at once).
    // PHASE 9: clears the whole FIFO queue (was: one slot).
    public void ShowSubtitleNow(string text, float duration)
    {
        if (subtitleText == null) return;
        subtitleQueue.Clear();
        subtitleText.text = text;
        subtitleUntil = Time.time + duration;
        if (subtitleGroup != null) subtitleGroup.alpha = 1f;
    }

    // PHASE 7: dialogue choice UI. Shows the two option buttons with
    // the given labels; tapping one (or pressing 1 / 2) hides the UI
    // and fires the callback with 0 / 1.
    public void ShowDialogueChoice(string a, string b, System.Action<int> onChoice)
    {
        choiceCallback = onChoice;
        if (choiceLabelA != null) choiceLabelA.text = a;
        if (choiceLabelB != null) choiceLabelB.text = b;
        if (choiceButtonA != null) choiceButtonA.gameObject.SetActive(true);
        if (choiceButtonB != null) choiceButtonB.gameObject.SetActive(true);
        IsDialogueChoiceActive = true;
    }

    public void HideDialogueChoice()
    {
        if (choiceButtonA != null) choiceButtonA.gameObject.SetActive(false);
        if (choiceButtonB != null) choiceButtonB.gameObject.SetActive(false);
        choiceCallback = null;
        IsDialogueChoiceActive = false;
    }

    private void ChoicePicked(int index)
    {
        // Capture the callback BEFORE hiding (HideDialogueChoice clears it).
        System.Action<int> cb = choiceCallback;
        AudioManager.PlayUIClick();
        HideDialogueChoice();
        if (cb != null) cb(index);
    }

    public void SetObjective(string text)
    {
        if (objectiveText != null)
        {
            objectiveText.text = text;
        }
    }

    public void ShowCenter(string text, bool isBad)
    {
        if (centerText != null)
        {
            centerText.text = text;
            centerText.color = isBad ? new Color(1f, 0.25f, 0.2f) : new Color(0.5f, 1f, 0.55f);
            centerText.gameObject.SetActive(true);
        }
    }

    // PHASE 8 (Worker A): hide the centre announcement (used when
    // unpausing — the "RUKA HUA" text must go away; never called while
    // the game is over, so it cannot hide a GAME OVER / survived banner).
    public void HideCenter()
    {
        if (centerText != null)
        {
            centerText.gameObject.SetActive(false);
        }
    }

    // PHASE 8 (Worker A): pause toggle — the single path for the pause
    // button and the P key. SetPaused refuses to pause once the game is
    // over; unpausing never hides an end-of-game banner (guarded by
    // IsOver above — if pausing was refused, IsPaused is false AND
    // IsOver is true, so HidePauseMenu is skipped and no menu shows).
    // PHASE 9 (Worker B): pausing now shows the pause menu instead of
    // the old centre "RUKA HUA — dobara dabao" text (that ShowCenter
    // call is removed; ShowCenter/HideCenter themselves are untouched
    // — GameOver/Survived banners still use them).
    private void TogglePause()
    {
        if (gameManager == null) return;
        gameManager.SetPaused(!gameManager.IsPaused);
        if (gameManager.IsPaused)
        {
            ShowPauseMenu();
        }
        else if (!gameManager.IsOver)
        {
            HidePauseMenu();
        }
    }

    // PHASE 9: show the pause menu (dim panel + title + buttons).
    // Settings always starts closed when the menu opens.
    private void ShowPauseMenu()
    {
        pauseMenuOpen = true;
        if (pauseMenuPanel != null) pauseMenuPanel.SetActive(true);
        SetSettingsOpen(false);
    }

    // PHASE 9: hide the pause menu and the settings panel inside it.
    private void HidePauseMenu()
    {
        pauseMenuOpen = false;
        if (pauseMenuPanel != null) pauseMenuPanel.SetActive(false);
        SetSettingsOpen(false);
    }

    // PHASE 9: open/close the settings panel inside the pause menu.
    // The SETTINGS button label toggles to "WAPAS" while it is open.
    private void SetSettingsOpen(bool open)
    {
        IsSettingsOpen = open;
        if (settingsPanel != null) settingsPanel.SetActive(open);
        if (settingsButtonLabel != null)
        {
            settingsButtonLabel.text = open ? "WAPAS" : "SETTINGS";
        }
    }

    // PHASE 9: apply a quality level and persist it. 0 = Medium:
    // quality level 1 + URP renderScale 0.8 — exactly today's build.
    // 1 = High: quality level 2 + renderScale 1.0. Never below Medium.
    // (QualitySettings.asset: Low 0 / Medium 1 / High 2, Android
    // default 1; URP.asset m_RenderScale is 0.8 today.)
    private void ApplyQuality(int level)
    {
        level = Mathf.Clamp(level, 0, 1);
        qualityHigh = level;
        PlayerPrefs.SetInt(kQualityPref, level);
        PlayerPrefs.Save();
        QualitySettings.SetQualityLevel(level == 1 ? 2 : 1);
        try
        {
            UniversalRenderPipelineAsset urp =
                QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            if (urp != null) urp.renderScale = level == 1 ? 1.0f : 0.8f;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[MobileControls] Could not set URP renderScale: " + e.Message);
        }
        UpdateQualityButtons();
    }

    // PHASE 9: the active quality button reads amber, the other dark.
    private void UpdateQualityButtons()
    {
        if (mediumQualityButton != null)
        {
            Image img = mediumQualityButton.GetComponent<Image>();
            if (img != null) img.color = qualityHigh == 0 ? kBtnOnColor : kBtnColor;
        }
        if (highQualityButton != null)
        {
            Image img = highQualityButton.GetComponent<Image>();
            if (img != null) img.color = qualityHigh == 1 ? kBtnOnColor : kBtnColor;
        }
    }

    // PHASE 9: apply a camera sensitivity multiplier (0.5..2.0) to
    // CameraFollow.SensitivityMultiplier and persist it. When save is
    // false (boot), the value is applied but not re-written.
    private void ApplySensitivity(float value, bool save)
    {
        value = Mathf.Clamp(value, 0.5f, 2.0f);
        CameraFollow.SensitivityMultiplier = value;
        if (save)
        {
            PlayerPrefs.SetFloat(kSensitivityPref, value);
            PlayerPrefs.Save();
        }
        if (sensitivityValueText != null)
        {
            sensitivityValueText.text = value.ToString("0.0") + "x";
        }
    }

    // PHASE 8 (Worker A): health (red) + stamina (yellow) bars. The
    // fill width follows the live fraction; writes are change-gated
    // (> 0.005) so a steady bar never dirties the HUD canvas.
    // PHASE 9 (Worker B): same for the torch battery bar (amber, under
    // stamina). Below 25% the fill pulses amber — the pulse colour is
    // quantised to 20 steps and only written when the step changes, so
    // the canvas is dirtied by the pulse ONLY while the battery is low.
    private void UpdateBars()
    {
        float hf = 1f;
        if (gameManager != null && gameManager.health != null)
        {
            hf = Mathf.Clamp01(gameManager.health.Health / gameManager.health.MaxHealth);
        }
        float sf = 1f;
        if (player != null)
        {
            sf = Mathf.Clamp01(player.Stamina / player.MaxStamina);
        }
        if (healthFill != null && Mathf.Abs(hf - lastHealthFrac) > 0.005f)
        {
            lastHealthFrac = hf;
            healthFill.rectTransform.sizeDelta = new Vector2(hf * kBarWidth, 0f);
        }
        if (staminaFill != null && Mathf.Abs(sf - lastStaminaFrac) > 0.005f)
        {
            lastStaminaFrac = sf;
            staminaFill.rectTransform.sizeDelta = new Vector2(sf * kBarWidth, 0f);
        }
        float tf = TorchBatteryFrac;
        if (torchFill != null && Mathf.Abs(tf - lastTorchFrac) > 0.005f)
        {
            lastTorchFrac = tf;
            torchFill.rectTransform.sizeDelta = new Vector2(tf * kBarWidth, 0f);
        }
        if (torchFill != null)
        {
            if (tf < 0.25f)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
                float step = Mathf.Round(pulse * 20f) / 20f;
                if (Mathf.Abs(step - lastTorchPulseStep) > 0.001f)
                {
                    lastTorchPulseStep = step;
                    torchFill.color = Color.Lerp(kTorchLowColor, kTorchBrightColor, step);
                }
                torchPulsing = true;
            }
            else if (torchPulsing)
            {
                // Recovered above 25%: steady amber again, one write.
                torchPulsing = false;
                lastTorchPulseStep = -1f;
                torchFill.color = kTorchColor;
            }
        }
    }

    public void ShowRestartButton(bool show)
    {
        if (restartButton != null)
        {
            restartButton.gameObject.SetActive(show);
        }
    }

    public void SetTorchState(bool on)
    {
        // PHASE 3: cached Image (was GetComponent<Image> per call).
        if (torchButtonImage != null)
        {
            torchButtonImage.color = on ? kBtnOnColor : kBtnColor;
        }
        else if (torchButton != null)
        {
            torchButton.GetComponent<Image>().color = on ? kBtnOnColor : kBtnColor;
        }
    }

    public void SetLockState(bool locked)
    {
        // PHASE 3: cached Image (was GetComponent<Image> per call).
        if (lockButtonImage != null)
        {
            lockButtonImage.color = locked ? kBtnOnColor : kBtnColor;
        }
        else if (lockButton != null)
        {
            lockButton.GetComponent<Image>().color = locked ? kBtnOnColor : kBtnColor;
        }
    }

    // ------------------------------------------------------------------
    // UI construction
    // ------------------------------------------------------------------
    private Font uiFont;

    private Font GetFont()
    {
        if (uiFont == null)
        {
            uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
        if (uiFont == null)
        {
            uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        }
        return uiFont;
    }

    private void BuildUI()
    {
        // Canvas — Screen Space - OVERLAY (audit H1): the HUD used to sit on
        // a ScreenSpaceCamera canvas, so URP post-processing (tonemapping,
        // bloom, vignette) and MSAA ran over the controls and a wall closer
        // than 1 m could cover them. Overlay draws after the camera stack.
        // CI screenshots use adb screencap, which captures overlay UI too.
        GameObject canvasGO = new GameObject("MobileCanvas");
        Canvas canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        CanvasScaler scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280f, 720f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGO.AddComponent<GraphicRaycaster>();

        // Safe area (audit M5): every HUD element lives under a panel that
        // is fitted to Screen.safeArea, so notches / rounded corners never
        // cover the TORCH/LOCK buttons or the objective text.
        GameObject safeGO = new GameObject("SafeArea", typeof(RectTransform));
        RectTransform safeRect = safeGO.GetComponent<RectTransform>();
        safeRect.SetParent(canvasGO.transform, false);
        safeRect.anchorMin = Vector2.zero;
        safeRect.anchorMax = Vector2.one;
        safeRect.offsetMin = Vector2.zero;
        safeRect.offsetMax = Vector2.zero;
        safeGO.AddComponent<SafeAreaFitter>();
        Transform hudRoot = safeRect;

        // EventSystem (needed for touch buttons / joystick).
        GameObject esGO = new GameObject("EventSystem");
        esGO.AddComponent<EventSystem>();
        esGO.AddComponent<StandaloneInputModule>();

        // Objective (top-left). Phase 1 (2026-11-08): the old 900x44 box
        // at font 24 clipped long hints to one line on 20:9 phones —
        // 820x64 at font 22 gives the hint room for a second line.
        // Pivot fix (2026-11-08, emulator final shot): MakeText leaves
        // the default CENTRE pivot, so a top-left-anchored rect's top
        // half sat above the screen and the objective rendered half
        // cut off at the top edge. Pin the pivot to the top-left corner
        // so (16,-16) is the rect's top-left and the text sits fully
        // inside the safe area.
        objectiveText = MakeText(hudRoot, "Objective", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(16f, -16f), new Vector2(820f, 64f), 22, TextAnchor.UpperLeft,
            "Bhairavpur — Nilesh");
        objectiveText.rectTransform.pivot = new Vector2(0f, 1f);
        Shadow objSh = objectiveText.gameObject.AddComponent<Shadow>();
        objSh.effectColor = new Color(0f, 0f, 0f, 0.9f);
        objSh.effectDistance = new Vector2(2f, -2f);

        // PHASE 8 (Worker A): health (red) + stamina (yellow) bars,
        // top-left under the objective (objective bottom is at -80 in
        // the 720 reference space). Code-drawn Images, no assets.
        healthFill = MakeBar(hudRoot, "HealthBar", new Vector2(16f, -92f),
            new Color(0.85f, 0.15f, 0.12f, 0.95f));
        staminaFill = MakeBar(hudRoot, "StaminaBar", new Vector2(16f, -110f),
            new Color(0.95f, 0.8f, 0.15f, 0.95f));
        // PHASE 9 (Worker B): torch battery bar (warm amber), same
        // 220 px width and MakeBar pattern, directly under stamina
        // (health -92, stamina -110, torch -128, each 12 tall).
        torchFill = MakeBar(hudRoot, "TorchBar", new Vector2(16f, -128f), kTorchColor);

        // Subtitle (bottom-centre, ABOVE the button row: y=210 clears the
        // joystick top (182) and RUN button top (165) — controls redesign
        // shrank the controls, so the subtitle moved down from y=300).
        subtitleText = MakeText(hudRoot, "Subtitle", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 210f), new Vector2(900f, 70f), 26, TextAnchor.MiddleCenter, "");
        Shadow sh = subtitleText.gameObject.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.9f);
        sh.effectDistance = new Vector2(2f, -2f);
        // Phase 1: CanvasGroup drives the fade-out (see Update).
        subtitleGroup = subtitleText.gameObject.AddComponent<CanvasGroup>();
        subtitleGroup.alpha = 0f;

        // Centre announcement (hidden).
        centerText = MakeText(hudRoot, "CenterText", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0f, 60f), new Vector2(1000f, 160f), 44, TextAnchor.MiddleCenter, "");
        Shadow ctrSh = centerText.gameObject.AddComponent<Shadow>();
        ctrSh.effectColor = new Color(0f, 0f, 0f, 0.9f);
        ctrSh.effectDistance = new Vector2(3f, -3f);
        centerText.gameObject.SetActive(false);

        // Restart button (hidden).
        restartButton = MakeButton(hudRoot, "Restart", "DOBARA KHELO",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -90f), new Vector2(260f, 80f), 28);
        restartButton.onClick.AddListener(delegate
        {
            AudioManager.PlayUIClick();
            if (gameManager != null) gameManager.Restart();
        });
        restartButton.gameObject.SetActive(false);

        // Joystick (bottom-left) — controls redesign 2026-11-07: the old
        // 210 px flat-grey disc read as a plain grey blob. Now 140 px
        // (~2/3), darker defined base + light rim + 4 directional
        // triangles (like the reference image) + brighter knob.
        // CHILD ORDER MATTERS: VirtualJoystick takes GetChild(0) as the
        // knob, so the knob is added FIRST; ring + triangles come after.
        GameObject joyBG = new GameObject("Joystick");
        RectTransform joyRect = joyBG.AddComponent<RectTransform>();
        joyRect.SetParent(hudRoot, false);
        joyRect.anchorMin = new Vector2(0f, 0f);
        joyRect.anchorMax = new Vector2(0f, 0f);
        joyRect.anchoredPosition = new Vector2(112f, 112f);
        joyRect.sizeDelta = new Vector2(140f, 140f);
        Image joyImg = joyBG.AddComponent<Image>();
        joyImg.color = new Color(0.08f, 0.08f, 0.12f, 0.38f);
        ApplyUiMaterial(joyImg, false);
        joyImg.sprite = ControlIcons.CircleSprite();
        GameObject knob = new GameObject("Knob");
        RectTransform knobRect = knob.AddComponent<RectTransform>();
        knobRect.SetParent(joyRect, false);
        knobRect.anchoredPosition = Vector2.zero;
        knobRect.sizeDelta = new Vector2(64f, 64f);
        Image knobImg = knob.AddComponent<Image>();
        knobImg.color = new Color(1f, 1f, 1f, 0.5f);
        ApplyUiMaterial(knobImg, false);
        knobImg.sprite = ControlIcons.CircleSprite();
        joystick = joyBG.AddComponent<VirtualJoystick>();
        // ROUND 4 WALK: radius 55 px (was 40 on a 140 px base — full
        // deflection at ~29% of the base radius, very twitchy).
        joystick.radius = 55f;
        // Rim ring (decorative — must not eat touches).
        GameObject joyRing = new GameObject("Ring");
        RectTransform ringRect = joyRing.AddComponent<RectTransform>();
        ringRect.SetParent(joyRect, false);
        ringRect.anchorMin = Vector2.zero;
        ringRect.anchorMax = Vector2.one;
        ringRect.offsetMin = Vector2.zero;
        ringRect.offsetMax = Vector2.zero;
        Image ringImg = joyRing.AddComponent<Image>();
        ringImg.color = new Color(1f, 1f, 1f, 0.35f);
        ringImg.raycastTarget = false;
        ApplyUiMaterial(ringImg, false);
        ringImg.sprite = ControlIcons.RingSprite();
        // Directional triangles at N/E/S/W (decorative, no raycast).
        AddJoyDirection(joyRect, new Vector2(0f, 48f), 0f);
        AddJoyDirection(joyRect, new Vector2(48f, 0f), -90f);
        AddJoyDirection(joyRect, new Vector2(0f, -48f), 180f);
        AddJoyDirection(joyRect, new Vector2(-48f, 0f), 90f);

        // Buttons (right side) — ROUND with symbols, no text labels.
        // Controls redesign 2026-11-07: ~2/3 size (Action 130->86,
        // Jump/Run 100->66, Torch/Lock 90->60), tighter cluster, icons
        // bigger relative to the button (72%, was 62%) + a light rim so
        // the symbols read clearly. Same anchors/functions as before.
        Button actionBtn = MakeIconButton(hudRoot, "ActionBtn", ControlIcons.IconKind.Hand,
            new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-62f, 62f), new Vector2(86f, 86f));
        actionButton = actionBtn;
        actionButtonImage = actionBtn.GetComponent<Image>();
        actionBtn.onClick.AddListener(delegate { AudioManager.PlayUIClick(); if (player != null) player.Interact(); });

        Button jumpBtn = MakeIconButton(hudRoot, "JumpBtn", ControlIcons.IconKind.Jump,
            new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-158f, 56f), new Vector2(66f, 66f));
        jumpBtn.onClick.AddListener(delegate { AudioManager.PlayUIClick(); if (player != null) player.Jump(); });

        Button runBtn = MakeIconButton(hudRoot, "RunBtn", ControlIcons.IconKind.Run,
            new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-158f, 132f), new Vector2(66f, 66f));
        AddHold(runBtn, delegate(bool held) { if (player != null) player.runHeld = held; });

        // OVERNIGHT R3: CROUCH button (hold) — left of the Run/Jump pair.
        Button crouchBtn = MakeIconButton(hudRoot, "CrouchBtn", ControlIcons.IconKind.Crouch,
            new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-238f, 94f), new Vector2(66f, 66f));
        AddHold(crouchBtn, delegate(bool held) { if (player != null) player.crouchHeld = held; });

        torchButton = MakeIconButton(hudRoot, "TorchBtn", ControlIcons.IconKind.Flame,
            new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-54f, -32f), new Vector2(60f, 60f));
        torchButtonImage = torchButton.GetComponent<Image>(); // PHASE 3: cached for SetTorchState
        torchButton.onClick.AddListener(delegate { AudioManager.PlayUIClick(); if (torch != null) torch.Toggle(); });

        lockButton = MakeIconButton(hudRoot, "LockBtn", ControlIcons.IconKind.Lock,
            new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-154f, -32f), new Vector2(60f, 60f));
        lockButtonImage = lockButton.GetComponent<Image>(); // PHASE 3: cached for SetLockState
        lockButton.onClick.AddListener(delegate { AudioManager.PlayUIClick(); if (gameManager != null) gameManager.ToggleLock(); });

        // PHASE 8 (Worker A): pause button, top-right next to LOCK
        // (same 60x60 round button). Symbol-only: two code-drawn bars
        // (ControlIcons has no Pause kind, and the ⏸ glyph is not in
        // the LegacyRuntime font — drawn bars render on every device).
        pauseButton = MakePauseButton(hudRoot, "PauseBtn",
            new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-254f, -32f), new Vector2(60f, 60f));
        pauseButton.onClick.AddListener(delegate { AudioManager.PlayUIClick(); TogglePause(); });

        // PHASE 7: dialogue choice buttons (hidden until a binary choice).
        // Bottom-centre above the subtitle: the subtitle top sits at
        // y=210+70=280 in the 720 reference space, so the buttons sit at
        // y=300 — two 280x64 buttons side by side, Roman Hinglish
        // labels, font 24. Labels are set by ShowDialogueChoice.
        choiceButtonA = MakeButton(hudRoot, "ChoiceA", "",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-150f, 300f), new Vector2(280f, 64f), 24);
        choiceLabelA = choiceButtonA.transform.Find("Label").GetComponent<Text>();
        choiceButtonA.onClick.AddListener(delegate { ChoicePicked(0); });
        choiceButtonA.gameObject.SetActive(false);

        choiceButtonB = MakeButton(hudRoot, "ChoiceB", "",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(150f, 300f), new Vector2(280f, 64f), 24);
        choiceLabelB = choiceButtonB.transform.Find("Label").GetComponent<Text>();
        choiceButtonB.onClick.AddListener(delegate { ChoicePicked(1); });
        choiceButtonB.gameObject.SetActive(false);

        // PHASE 9 (Worker B): pause menu — built LAST so it renders on
        // top of the rest of the HUD. Full-screen dim panel (blocks
        // touches to the controls underneath while paused) + title +
        // three buttons + the settings panel inside it. All children of
        // the SafeArea hudRoot (notch-safe). Hidden until paused.
        BuildPauseMenu(hudRoot);
    }

    // PHASE 9: pause menu + settings panel construction. Layout is in
    // the 1280x720 reference space: title y +240, buttons +140 / +60 /
    // -20 (320x64), settings panel centred (0, -205), 660x190.
    private void BuildPauseMenu(Transform hudRoot)
    {
        GameObject dimGO = new GameObject("PauseMenu");
        RectTransform dimRt = dimGO.AddComponent<RectTransform>();
        dimRt.SetParent(hudRoot, false);
        dimRt.anchorMin = Vector2.zero;
        dimRt.anchorMax = Vector2.one;
        dimRt.offsetMin = Vector2.zero;
        dimRt.offsetMax = Vector2.zero;
        Image dim = dimGO.AddComponent<Image>();
        dim.color = new Color(0f, 0f, 0f, 0.6f);
        ApplyUiMaterial(dim, false);
        pauseMenuPanel = dimGO;
        Transform menuRoot = dimRt;

        Text title = MakeText(menuRoot, "PauseTitle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0f, 240f), new Vector2(600f, 80f), 44, TextAnchor.MiddleCenter, "RUKA HUA");
        Shadow titleSh = title.gameObject.AddComponent<Shadow>();
        titleSh.effectColor = new Color(0f, 0f, 0f, 0.9f);
        titleSh.effectDistance = new Vector2(3f, -3f);

        Button resumeBtn = MakeButton(menuRoot, "ResumeBtn", "JAARI RAKHO",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 140f), new Vector2(320f, 64f), 26);
        resumeBtn.onClick.AddListener(delegate { AudioManager.PlayUIClick(); TogglePause(); });

        Button restartMenuBtn = MakeButton(menuRoot, "PauseRestartBtn", "DOBARA KHELO",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 60f), new Vector2(320f, 64f), 26);
        restartMenuBtn.onClick.AddListener(delegate
        {
            AudioManager.PlayUIClick();
            if (gameManager != null) gameManager.Restart();
        });

        settingsButton = MakeButton(menuRoot, "SettingsBtn", "SETTINGS",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -20f), new Vector2(320f, 64f), 26);
        settingsButtonLabel = settingsButton.transform.Find("Label").GetComponent<Text>();
        settingsButton.onClick.AddListener(delegate
        {
            AudioManager.PlayUIClick();
            SetSettingsOpen(!IsSettingsOpen);
        });

        // Settings panel (660x190, centred at (0, -205) inside the
        // menu). Children are anchored top-left of the panel; rows at
        // y -36 (AWAAZ), -96 (QUALITY), -156 (SENSITIVITY).
        GameObject setGO = new GameObject("SettingsPanel");
        RectTransform setRt = setGO.AddComponent<RectTransform>();
        setRt.SetParent(menuRoot, false);
        setRt.anchorMin = new Vector2(0.5f, 0.5f);
        setRt.anchorMax = new Vector2(0.5f, 0.5f);
        setRt.anchoredPosition = new Vector2(0f, -205f);
        setRt.sizeDelta = new Vector2(660f, 190f);
        Image setBg = setGO.AddComponent<Image>();
        setBg.color = new Color(0.05f, 0.05f, 0.08f, 0.85f);
        ApplyUiMaterial(setBg, false);
        settingsPanel = setGO;
        Transform setRoot = setRt;

        // (a) Volume: label + slider (0..1) + percent. Initial value =
        // AudioManager.MasterVolume (Worker A owns it); moving the
        // slider calls AudioManager.SetMasterVolume live. No separate
        // PlayerPrefs key — volume persists via AudioManager's
        // "FV_MasterVolume".
        MakeText(setRoot, "AwaazLabel", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(99f, -36f), new Vector2(150f, 40f), 20, TextAnchor.MiddleLeft, "AWAAZ");
        float startVolume = 1f;
        try { startVolume = AudioManager.MasterVolume; } catch (System.Exception) { startVolume = 1f; }
        Slider volumeSlider = MakeSlider(setRoot, "VolumeSlider", new Vector2(330f, -36f),
            new Vector2(300f, 28f), 0f, 1f, Mathf.Clamp01(startVolume));
        volumeValueText = MakeText(setRoot, "VolumeValue", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(570f, -36f), new Vector2(120f, 40f), 20, TextAnchor.MiddleCenter,
            Mathf.RoundToInt(Mathf.Clamp01(startVolume) * 100f) + "%");
        volumeSlider.onValueChanged.AddListener(delegate(float v)
        {
            AudioManager.SetMasterVolume(v);
            if (volumeValueText != null) volumeValueText.text = Mathf.RoundToInt(v * 100f) + "%";
        });

        // (b) Quality: MEDIUM / HIGH toggle buttons, one active at a
        // time. Persists PlayerPrefs "FV_Quality" (0 = Medium default,
        // 1 = High). Applies via QualitySettings.SetQualityLevel AND
        // the URP renderScale (see ApplyQuality).
        MakeText(setRoot, "QualityLabel", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(99f, -96f), new Vector2(150f, 40f), 20, TextAnchor.MiddleLeft, "QUALITY");
        mediumQualityButton = MakeButton(setRoot, "QualityMedium", "MEDIUM",
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(250f, -96f), new Vector2(140f, 48f), 20);
        mediumQualityButton.onClick.AddListener(delegate { AudioManager.PlayUIClick(); ApplyQuality(0); });
        highQualityButton = MakeButton(setRoot, "QualityHigh", "HIGH",
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(410f, -96f), new Vector2(140f, 48f), 20);
        highQualityButton.onClick.AddListener(delegate { AudioManager.PlayUIClick(); ApplyQuality(1); });

        // (c) Sensitivity: slider 0.5..2.0, default 1.0, persists
        // PlayerPrefs "FV_Sensitivity"; applies as a multiplier on
        // CameraFollow drag sensitivity (see ApplySensitivity).
        MakeText(setRoot, "SensitivityLabel", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(99f, -156f), new Vector2(150f, 40f), 18, TextAnchor.MiddleLeft, "SENSITIVITY");
        float startSens = Mathf.Clamp(PlayerPrefs.GetFloat(kSensitivityPref, 1f), 0.5f, 2.0f);
        Slider sensSlider = MakeSlider(setRoot, "SensitivitySlider", new Vector2(330f, -156f),
            new Vector2(300f, 28f), 0.5f, 2.0f, startSens);
        sensitivityValueText = MakeText(setRoot, "SensitivityValue", new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(570f, -156f), new Vector2(120f, 40f), 20, TextAnchor.MiddleCenter,
            startSens.ToString("0.0") + "x");
        sensSlider.onValueChanged.AddListener(delegate(float v) { ApplySensitivity(v, true); });

        // Apply the saved settings now (slider values above were set
        // BEFORE their listeners were added, so nothing is double-saved).
        ApplySensitivity(startSens, false);
        ApplyQuality(PlayerPrefs.GetInt(kQualityPref, 0));

        settingsPanel.SetActive(false);
        pauseMenuPanel.SetActive(false);
    }

    // One joystick direction triangle (decorative — never eats touches).
    private void AddJoyDirection(RectTransform parent, Vector2 pos, float rotZ)
    {
        GameObject tri = new GameObject("Dir");
        RectTransform rt = tri.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(22f, 22f);
        rt.localRotation = Quaternion.Euler(0f, 0f, rotZ);
        Image img = tri.AddComponent<Image>();
        img.color = new Color(1f, 1f, 1f, 0.5f);
        img.raycastTarget = false;
        ApplyUiMaterial(img, false);
        img.sprite = ControlIcons.TriangleSprite();
    }

    private Text MakeText(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax,
        Vector2 anchoredPos, Vector2 size, int fontSize, TextAnchor align, string content)
    {
        GameObject go = new GameObject(name);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        Text t = go.AddComponent<Text>();
        t.font = GetFont();
        t.fontSize = fontSize;
        t.fontStyle = FontStyle.Bold;
        t.alignment = align;
        t.color = Color.white;
        t.text = content;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        ApplyUiMaterial(t, true);
        if (t.font == null)
        {
            Debug.LogWarning("[MobileControls] UI font is NULL for text '" + name + "' — labels will be invisible!");
        }
        return t;
    }

    private Button MakeButton(Transform parent, string name, string label,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, Vector2 size, int fontSize)
    {
        GameObject go = new GameObject(name);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        Image img = go.AddComponent<Image>();
        img.color = kBtnColor;
        ApplyUiMaterial(img, false);
        Button b = go.AddComponent<Button>();
        b.targetGraphic = img;

        GameObject labelGO = new GameObject("Label");
        RectTransform lrt = labelGO.AddComponent<RectTransform>();
        lrt.SetParent(rt, false);
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = Vector2.zero;
        lrt.offsetMax = Vector2.zero;
        Text t = labelGO.AddComponent<Text>();
        t.font = GetFont();
        t.fontSize = fontSize;
        t.fontStyle = FontStyle.Bold;
        t.alignment = TextAnchor.MiddleCenter;
        t.color = Color.white;
        t.text = label;
        ApplyUiMaterial(t, true);
        Shadow ls = labelGO.AddComponent<Shadow>();
        ls.effectColor = new Color(0f, 0f, 0f, 0.9f);
        ls.effectDistance = new Vector2(2f, -2f);
        return b;
    }

    // Round control button with a symbol icon — no text label.
    // Background is the procedural circle sprite (dark, semi-transparent);
    // the icon is a white symbol child, centred at ~72% of the button
    // (controls redesign: was 62% — symbols must read clearly at the
    // smaller ~2/3 size). A thin light rim outlines the button.
    private Button MakeIconButton(Transform parent, string name, ControlIcons.IconKind icon,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, Vector2 size)
    {
        GameObject go = new GameObject(name);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        Image img = go.AddComponent<Image>();
        img.color = kBtnColor;
        ApplyUiMaterial(img, false);
        img.sprite = ControlIcons.CircleSprite();
        Button b = go.AddComponent<Button>();
        b.targetGraphic = img;

        GameObject rimGO = new GameObject("Rim");
        RectTransform rimRt = rimGO.AddComponent<RectTransform>();
        rimRt.SetParent(rt, false);
        rimRt.anchorMin = Vector2.zero;
        rimRt.anchorMax = Vector2.one;
        rimRt.offsetMin = Vector2.zero;
        rimRt.offsetMax = Vector2.zero;
        Image rimImg = rimGO.AddComponent<Image>();
        rimImg.color = new Color(1f, 1f, 1f, 0.22f);
        rimImg.raycastTarget = false;
        ApplyUiMaterial(rimImg, false);
        rimImg.sprite = ControlIcons.RingSprite();

        GameObject iconGO = new GameObject("Icon");
        RectTransform irt = iconGO.AddComponent<RectTransform>();
        irt.SetParent(rt, false);
        irt.anchorMin = new Vector2(0.14f, 0.14f);
        irt.anchorMax = new Vector2(0.86f, 0.86f);
        irt.offsetMin = Vector2.zero;
        irt.offsetMax = Vector2.zero;
        Image iconImg = iconGO.AddComponent<Image>();
        iconImg.color = Color.white;
        ApplyUiMaterial(iconImg, false);
        iconImg.sprite = ControlIcons.IconSprite(icon);
        return b;
    }

    // PHASE 8 (Worker A): one thin status bar (dark background + fill).
    // Anchored top-left; the fill is left-anchored and its width is the
    // live fraction of kBarWidth (see UpdateBars). Returns the fill
    // Image so UpdateBars can resize it.
    private Image MakeBar(Transform parent, string name, Vector2 anchoredPos, Color fillColor)
    {
        GameObject bgGO = new GameObject(name);
        RectTransform bgRt = bgGO.AddComponent<RectTransform>();
        bgRt.SetParent(parent, false);
        bgRt.anchorMin = new Vector2(0f, 1f);
        bgRt.anchorMax = new Vector2(0f, 1f);
        bgRt.pivot = new Vector2(0f, 1f);
        bgRt.anchoredPosition = anchoredPos;
        bgRt.sizeDelta = new Vector2(kBarWidth, 12f);
        Image bg = bgGO.AddComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.55f);
        ApplyUiMaterial(bg, false);

        GameObject fillGO = new GameObject("Fill");
        RectTransform fillRt = fillGO.AddComponent<RectTransform>();
        fillRt.SetParent(bgRt, false);
        fillRt.anchorMin = new Vector2(0f, 0f);
        fillRt.anchorMax = new Vector2(0f, 1f);
        fillRt.pivot = new Vector2(0f, 0.5f);
        fillRt.anchoredPosition = Vector2.zero;
        fillRt.sizeDelta = new Vector2(kBarWidth, 0f);
        Image fill = fillGO.AddComponent<Image>();
        fill.color = fillColor;
        ApplyUiMaterial(fill, false);
        return fill;
    }

    // PHASE 9 (Worker B): runtime-built Unity UI Slider (dark track +
    // amber fill + white circle handle). Same ApplyUiMaterial /
    // WhiteSprite pattern as the rest of the HUD. The caller sets the
    // initial value BEFORE adding its onValueChanged listener, so
    // building the slider never fires the callback.
    private Slider MakeSlider(Transform parent, string name, Vector2 anchoredPos, Vector2 size,
        float minValue, float maxValue, float value)
    {
        GameObject go = new GameObject(name);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        Image bg = go.AddComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.55f);
        ApplyUiMaterial(bg, false);
        Slider s = go.AddComponent<Slider>();
        s.targetGraphic = bg;
        s.minValue = minValue;
        s.maxValue = maxValue;
        s.value = value;

        GameObject fillAreaGO = new GameObject("Fill Area");
        RectTransform fillAreaRt = fillAreaGO.AddComponent<RectTransform>();
        fillAreaRt.SetParent(rt, false);
        fillAreaRt.anchorMin = Vector2.zero;
        fillAreaRt.anchorMax = Vector2.one;
        fillAreaRt.offsetMin = Vector2.zero;
        fillAreaRt.offsetMax = Vector2.zero;
        GameObject fillGO = new GameObject("Fill");
        RectTransform fillRt = fillGO.AddComponent<RectTransform>();
        fillRt.SetParent(fillAreaRt, false);
        fillRt.anchorMin = new Vector2(0f, 0f);
        fillRt.anchorMax = new Vector2(0f, 1f);
        fillRt.offsetMin = Vector2.zero;
        fillRt.offsetMax = Vector2.zero;
        Image fillImg = fillGO.AddComponent<Image>();
        fillImg.color = new Color(0.95f, 0.7f, 0.2f, 0.95f);
        ApplyUiMaterial(fillImg, false);
        s.fillRect = fillRt;

        GameObject handleAreaGO = new GameObject("Handle Slide Area");
        RectTransform handleAreaRt = handleAreaGO.AddComponent<RectTransform>();
        handleAreaRt.SetParent(rt, false);
        handleAreaRt.anchorMin = Vector2.zero;
        handleAreaRt.anchorMax = Vector2.one;
        handleAreaRt.offsetMin = Vector2.zero;
        handleAreaRt.offsetMax = Vector2.zero;
        GameObject handleGO = new GameObject("Handle");
        RectTransform handleRt = handleGO.AddComponent<RectTransform>();
        handleRt.SetParent(handleAreaRt, false);
        handleRt.sizeDelta = new Vector2(28f, 28f);
        Image handleImg = handleGO.AddComponent<Image>();
        handleImg.color = Color.white;
        ApplyUiMaterial(handleImg, false);
        handleImg.sprite = ControlIcons.CircleSprite();
        s.handleRect = handleRt;
        return s;
    }

    // PHASE 8 (Worker A): round pause button with two code-drawn white
    // bars (no IconKind, no font glyph — see the BuildUI comment).
    // Same circle background + light rim as MakeIconButton.
    private Button MakePauseButton(Transform parent, string name,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, Vector2 size)
    {
        GameObject go = new GameObject(name);
        RectTransform rt = go.AddComponent<RectTransform>();
        rt.SetParent(parent, false);
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        Image img = go.AddComponent<Image>();
        img.color = kBtnColor;
        ApplyUiMaterial(img, false);
        img.sprite = ControlIcons.CircleSprite();
        Button b = go.AddComponent<Button>();
        b.targetGraphic = img;

        GameObject rimGO = new GameObject("Rim");
        RectTransform rimRt = rimGO.AddComponent<RectTransform>();
        rimRt.SetParent(rt, false);
        rimRt.anchorMin = Vector2.zero;
        rimRt.anchorMax = Vector2.one;
        rimRt.offsetMin = Vector2.zero;
        rimRt.offsetMax = Vector2.zero;
        Image rimImg = rimGO.AddComponent<Image>();
        rimImg.color = new Color(1f, 1f, 1f, 0.22f);
        rimImg.raycastTarget = false;
        ApplyUiMaterial(rimImg, false);
        rimImg.sprite = ControlIcons.RingSprite();

        AddPauseBar(rt, -7f);
        AddPauseBar(rt, 7f);
        return b;
    }

    // One vertical white bar of the pause symbol (decorative, no raycast).
    private void AddPauseBar(RectTransform parent, float xOffset)
    {
        GameObject bar = new GameObject("Bar");
        RectTransform brt = bar.AddComponent<RectTransform>();
        brt.SetParent(parent, false);
        brt.anchorMin = new Vector2(0.5f, 0.5f);
        brt.anchorMax = new Vector2(0.5f, 0.5f);
        brt.anchoredPosition = new Vector2(xOffset, 0f);
        brt.sizeDelta = new Vector2(8f, 28f);
        Image bi = bar.AddComponent<Image>();
        bi.color = Color.white;
        bi.raycastTarget = false;
        ApplyUiMaterial(bi, false);
    }

    // Hold-to-run: pointer down/up sets the flag.
    private void AddHold(Button button, System.Action<bool> onHold)
    {
        EventTrigger trigger = button.gameObject.AddComponent<EventTrigger>();
        EventTrigger.Entry down = new EventTrigger.Entry();
        down.eventID = EventTriggerType.PointerDown;
        down.callback.AddListener(delegate(BaseEventData e) { onHold(true); });
        trigger.triggers.Add(down);
        EventTrigger.Entry up = new EventTrigger.Entry();
        up.eventID = EventTriggerType.PointerUp;
        up.callback.AddListener(delegate(BaseEventData e) { onHold(false); });
        trigger.triggers.Add(up);
        EventTrigger.Entry exit = new EventTrigger.Entry();
        exit.eventID = EventTriggerType.PointerExit;
        exit.callback.AddListener(delegate(BaseEventData e) { onHold(false); });
        trigger.triggers.Add(exit);
    }
}
