using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 9 (Worker C, 2026-12-05) — Audio + UI tests: positional whispers,
/// monster-approach throttle, footstep surfaces, subtitle queue, pause
/// menu, volume persistence, torch battery bar, day ambience.
///
/// Reflection ONLY (test assembly cannot reference game classes), exactly
/// like MissionTest.cs / VillagerAITest.cs. Public API contract (Workers
/// A and B write the runtime against the same names; HEAD 34c0a096 does
/// NOT have them yet — every test below FAILS LOUDLY naming the missing
/// member until the runtime lands, never silently passes):
///   AudioManager (Worker A/B):
///     PlayWhisperLine(int index, Vector3 doorPosition) — 3D whisper AT
///       the door (the HEAD overload PlayWhisperLine(int) plays at the
///       camera and does NOT satisfy this test).
///     PlayMonsterApproach(Vector3 position) — low-volume roar, throttled
///       to at most one play per 6 s.
///     PlayFootstep(Vector3 position, FootstepSurface surface) +
///       SurfaceAt(Vector3 pos) returning FootstepSurface { Mud, Lane,
///       Wood }.
///     SetMasterVolume(float) / MasterVolume / SetMuted(bool) / Muted
///       (PlayerPrefs "FV_MasterVolume" / "FV_Muted").
///     StartDayAmbience().
///     Test hooks: LastPlayedFile (string), LastPlayedPosition (Vector3),
///       LastPlayedIs3D (bool), IsClipLoaded(string file) (bool).
///       (Static or instance — the helpers below accept either.)
///   MobileControls (Worker A/B):
///     SubtitleQueueCount (int, queued lines waiting, NOT counting the
///       line currently showing), IsPauseMenuOpen (bool),
///       TorchBatteryFrac (float, BatteryLevel / MaxBattery).
///     TogglePause() — the single pause path (P key + pause button).
///
/// HEAD facts these tests pin (no Worker API needed):
///   Whisper files whisper_1/2/3.ogg ARE on disk in
///     StreamingAssets/Audio (Aria AI voice, user-selected 2026-11-07).
///     Nik's OWN recording is still pending (user-only) — no whisper
///     audio is generated or faked anywhere in this file; the tests use
///     the existing files only. IsClipLoaded("whisper_1.ogg") must be
///     true once loading finishes; a false there FAILS with the exact
///     message "whisper_1.ogg failed to load from StreamingAssets".
///   TorchController.SetBatteryLevel(float) / IsOn / Toggle() exist at
///     HEAD and are used as-is (battery drain is 1/s while ON, so every
///     battery read below is taken with the torch OFF).
///   GameManager.SetPaused(bool) refuses to pause once the game is over
///     (IsOver guard) — the pause test drives a real GameOver to prove
///     the menu never opens then; the scene is reloaded afterwards.
///   Layout facts (VillageLayoutData, SAT-verified): Lane A (the NS lane)
///     runs x=0, z -12..20.5 — the Lane probe is (0, 0, -6). The player
///     house centre is (-9, 6) — the Wood probe. The Mud probe
///     (-18, 0, -8) is open field: north of the School, west of the
///     Clinic, clear of Lane D and of every house footprint. The true
///     DoorFront is (-2.76, 7.6) — the door position itself is read live
///     off DoorController.DoorCenter, never hardcoded.
///
/// Determinism: no test depends on wall-clock timing beyond the suite's
/// existing patterns (WaitForSeconds / bounded polls, same as
/// VillagerAITest). The 6 s monster throttle is proven by calling twice
/// back-to-back (the second call is inside the window by construction),
/// never by sleeping 6 s. Volume / mute state is always restored in a
/// finally block — no test may leave the suite muted.
/// </summary>
public class AudioUITest
{
    private static bool s_sceneReady = false;

    private GameObject m_player;
    private Component m_gm;
    private Component m_ui;
    private Component m_torch;
    private Component m_cycle;

    // ------------------------------------------------------------------
    // (a) WhisperAtDoor
    // ------------------------------------------------------------------
    // PlayWhisperLine(0, doorPos) must play whisper_1.ogg as a 3D sound
    // AT the door: LastPlayedPosition within 0.5 m of the door, and NOT
    // at the camera (more than 1 m from it). The Aria file must load —
    // a missing clip FAILS with the exact message, it is never skipped.
    [UnityTest]
    public IEnumerator WhisperAtDoor()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        yield return WaitForAudioReady();
        Assert.IsTrue(ClipLoaded("whisper_1.ogg"), "whisper_1.ogg failed to load from StreamingAssets");
        Vector3 doorPos = DoorCenter();
        Camera cam = Camera.main;
        Assert.IsNotNull(cam, "Main Camera not found in Main scene");
        // Let the follow camera settle on the player at spawn first —
        // the door must be far from the camera for the NOT-at-camera
        // assert below to mean anything.
        yield return new WaitForSeconds(1f);
        Vector3 camPos = cam.transform.position;
        Assert.Greater(Vector3.Distance(camPos, doorPos), 1f,
            "Test setup: camera is within 1 m of the door (cam=" + camPos + " door=" + doorPos
            + ") — the whisper cannot be proven to play at the door rather than at the listener");
        MethodInfo play = RequireAudioMethod("PlayWhisperLine",
            new System.Type[] { typeof(int), typeof(Vector3) });
        play.Invoke(null, new object[] { 0, doorPos });
        yield return null;
        string file = HookString("LastPlayedFile");
        Assert.AreEqual("whisper_1.ogg", file,
            "PlayWhisperLine(0, doorPos) did not play whisper_1.ogg (LastPlayedFile=" + file + ")");
        Assert.IsTrue(HookBool("LastPlayedIs3D"),
            "Whisper did not play as 3D (LastPlayedIs3D=false) — it must be positional AT the door, not 2D at the listener");
        Vector3 playedPos = HookVector3("LastPlayedPosition");
        Assert.LessOrEqual(Vector3.Distance(playedPos, doorPos), 0.5f,
            "Whisper played at " + playedPos + ", not at the door " + doorPos
            + " (distance " + Vector3.Distance(playedPos, doorPos).ToString("F2") + " m > 0.5 m)");
        Assert.Greater(Vector3.Distance(playedPos, cam.transform.position), 1f,
            "Whisper played at the CAMERA position " + playedPos + " (camera "
            + cam.transform.position + ") — it must play AT the door " + doorPos);
        Debug.Log("[AudioUITest] WhisperAtDoor PASS: whisper_1.ogg 3D at " + playedPos
            + " (door " + doorPos + ", camera " + cam.transform.position + ")");
    }

    // ------------------------------------------------------------------
    // (b) MonsterApproachThrottled
    // ------------------------------------------------------------------
    // Two PlayMonsterApproach calls back-to-back: only the first plays.
    // The second call (different position, inside the 6 s window) must
    // not change LastPlayedFile or LastPlayedPosition — that IS the
    // low-volume approach proof via the call path (no listening by ear).
    [UnityTest]
    public IEnumerator MonsterApproachThrottled()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        yield return WaitForAudioReady();
        Assert.IsTrue(ClipLoaded("monster_roar.ogg"), "monster_roar.ogg failed to load from StreamingAssets");
        Vector3 posA = new Vector3(5f, 0f, -10f);
        Vector3 posB = new Vector3(-12f, 0f, 12f);
        MethodInfo approach = RequireAudioMethod("PlayMonsterApproach",
            new System.Type[] { typeof(Vector3) });
        approach.Invoke(null, new object[] { posA });
        yield return null;
        string file1 = HookString("LastPlayedFile");
        Vector3 p1 = HookVector3("LastPlayedPosition");
        Assert.AreEqual("monster_roar.ogg", file1,
            "PlayMonsterApproach did not play the roar (LastPlayedFile=" + file1 + ")");
        Assert.LessOrEqual(Vector3.Distance(p1, posA), 0.5f,
            "Monster approach played at " + p1 + ", not at the given position " + posA);
        approach.Invoke(null, new object[] { posB });
        yield return null;
        string file2 = HookString("LastPlayedFile");
        Vector3 p2 = HookVector3("LastPlayedPosition");
        Assert.AreEqual(file1, file2,
            "Second PlayMonsterApproach within 6 s changed LastPlayedFile (" + file1 + " -> " + file2
            + ") — the >= 6 s approach throttle is not respected");
        Assert.LessOrEqual(Vector3.Distance(p2, p1), 0.001f,
            "Second PlayMonsterApproach within 6 s moved the play from " + p1 + " to " + p2
            + " — the >= 6 s approach throttle is not respected");
        Debug.Log("[AudioUITest] MonsterApproachThrottled PASS: first approach played at " + p1
            + ", second call inside 6 s made no play");
    }

    // ------------------------------------------------------------------
    // (c) FootstepSurface
    // ------------------------------------------------------------------
    // SurfaceAt: inside the player-house bounds -> Wood; on the NS lane
    // (Lane A, x=0) -> Lane; in open field -> Mud. PlayFootstep with a
    // Wood surface must play a footstep clip.
    [UnityTest]
    public IEnumerator FootstepSurface()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        yield return WaitForAudioReady();
        System.Type surfaceType = FindType("FootstepSurface");
        Assert.IsNotNull(surfaceType,
            "FootstepSurface enum missing (Phase 9 Worker A/B contract) — AudioManager.SurfaceAt has no return type");
        Assert.IsTrue(surfaceType.IsEnum,
            "FootstepSurface is not an enum (found " + surfaceType.FullName + ") — the contract type is wrong");
        MethodInfo surfaceAt = RequireAudioMethod("SurfaceAt",
            new System.Type[] { typeof(Vector3) });
        // Wood: player-house centre (-9, 6) — inside the wall box
        // (centre (-9.06, 6.05), 8.61 x 7.58) and inside
        // GameManager.IsInsidePlayerHouse.
        Assert.AreEqual("Wood", SurfaceName(surfaceAt, new Vector3(-9f, 0f, 6f)),
            "SurfaceAt inside the player house did not return Wood (see the value in the log line above)");
        // Lane: NS lane (Lane A, x=0) at z=-6 — clear of the Nandi
        // (2, -8.8) and the BellTower block (2.15, -10.55).
        Assert.AreEqual("Lane", SurfaceName(surfaceAt, new Vector3(0f, 0f, -6f)),
            "SurfaceAt on the NS lane (0, -6) did not return Lane (see the value in the log line above)");
        // Mud: open field (-18, -8) — north of the School, west of the
        // Clinic, clear of Lane D and of every house footprint.
        Assert.AreEqual("Mud", SurfaceName(surfaceAt, new Vector3(-18f, 0f, -8f)),
            "SurfaceAt in open field (-18, -8) did not return Mud (see the value in the log line above)");
        object wood = null;
        try
        {
            wood = System.Enum.Parse(surfaceType, "Wood");
        }
        catch (System.Exception e)
        {
            Assert.Fail("FootstepSurface has no Wood value (Phase 9 Worker A/B contract) — Enum.Parse failed: " + e.Message);
        }
        MethodInfo step = RequireAudioMethod("PlayFootstep",
            new System.Type[] { typeof(Vector3), surfaceType });
        step.Invoke(null, new object[] { new Vector3(-9f, 0f, 6f), wood });
        yield return null;
        string file = HookString("LastPlayedFile");
        Assert.IsTrue(file == "footstep_1.ogg" || file == "footstep_2.ogg",
            "PlayFootstep(pos, Wood) did not play a footstep clip (LastPlayedFile=" + file + ")");
        Debug.Log("[AudioUITest] FootstepSurface PASS: Wood/Lane/Mud probes correct, Wood footstep played " + file);
    }

    // ------------------------------------------------------------------
    // (d) SubtitleQueueNoDrop
    // ------------------------------------------------------------------
    // Three ShowSubtitle calls in one frame with distinct texts: the
    // queue must hold 2 (2 waiting + 1 showing) and no line may be lost
    // — each text must appear on screen in order as the durations run
    // out. (HEAD keeps a single-slot queue and OVERWRITES the second
    // line: this test fails there on the count, by design.)
    [UnityTest]
    public IEnumerator SubtitleQueueNoDrop()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");
        // Chowk centre: far from the door (no HAND prompt subtitle),
        // day, torch off, monster at stage 0 — nothing else writes a
        // subtitle while this test runs.
        m_player.transform.position = new Vector3(0f, 0.5f, 0f);
        yield return null;
        yield return null;
        // Clean slate (fixup 2, 2026-12-05): the player spawns near the
        // door, so the one-shot HAND prompt ("HAND dabao — darwaza
        // kholo", 3 s) can already be showing when this test starts — on
        // CI run 47474759105 it swallowed LINE_A into the queue, so
        // SubtitleQueueCount read 3 instead of 2. ShowSubtitleNow
        // clears the stale line AND the queue; the FIFO assertions
        // below are unchanged (test isolation, not a loosened bar).
        // The latch (doorPromptShown) means the prompt cannot refire
        // after this, and the player sits at the chowk, far from the
        // door, so nothing else writes a subtitle during the test.
        MethodInfo showNow = RequireUiMethod("ShowSubtitleNow",
            new System.Type[] { typeof(string), typeof(float) });
        showNow.Invoke(m_ui, new object[] { "", 0f });
        yield return null;
        // FIXUP 5 (2026-12-05): wait out the intro subtitle sequence
        // before starting LINE_A. VillageBuilder.IntroSequence plays
        // four 4 s lines through the SAME FIFO queue (17.4 s from the
        // core gate) — CI run 47488662227 attempt 2 failed here because
        // the intro's third line ("Shaam hote hi gaon darwaze band kar
        // leta hai.") landed behind LINE_C and showed instead of the
        // expected clear. The clean slate above only clears what is
        // showing now; the intro keeps feeding lines on its own 4.2 s
        // schedule. Poll until the line has been empty for 5 s straight
        // (intro lines are 4 s long with 0.2 s gaps, so 5 s of quiet
        // proves the intro is done); fail loudly if the line never stays
        // quiet — something would be writing subtitles continuously.
        float quietFor = 0f;
        float quietWait = 0f;
        while (quietFor < 5f && quietWait < 30f)
        {
            yield return new WaitForSeconds(0.5f);
            quietWait += 0.5f;
            if (SubtitleText() == "") quietFor += 0.5f;
            else quietFor = 0f;
        }
        Assert.AreEqual("", SubtitleText(),
            "[AudioUITest] Subtitle line never stayed quiet for 5 s within 30 s (still '" + SubtitleText()
            + "') — the intro sequence (or another writer) is still feeding the queue; the FIFO check cannot start clean");
        MethodInfo show = RequireUiMethod("ShowSubtitle",
            new System.Type[] { typeof(string), typeof(float) });
        show.Invoke(m_ui, new object[] { "LINE_A", 0.5f });
        show.Invoke(m_ui, new object[] { "LINE_B", 0.5f });
        show.Invoke(m_ui, new object[] { "LINE_C", 0.5f });
        int queued = UiPropInt("SubtitleQueueCount");
        Assert.AreEqual(2, queued,
            "After 3 rapid ShowSubtitle calls, SubtitleQueueCount is " + queued
            + " (expected 2 waiting + 1 showing) — a line was dropped instead of queued");
        Assert.AreEqual("LINE_A", SubtitleText(),
            "First subtitle is not LINE_A (showing '" + SubtitleText() + "')");
        yield return new WaitForSeconds(0.7f);
        Assert.AreEqual("LINE_B", SubtitleText(),
            "Second subtitle LINE_B never appeared (showing '" + SubtitleText()
            + "' 0.7 s after the calls) — the queued line was lost");
        yield return new WaitForSeconds(0.6f);
        Assert.AreEqual("LINE_C", SubtitleText(),
            "Third subtitle LINE_C never appeared (showing '" + SubtitleText()
            + "' 1.3 s after the calls) — the queued line was lost");
        yield return new WaitForSeconds(0.7f);
        Assert.AreEqual("", SubtitleText(),
            "Subtitle did not clear after the last line (still showing '" + SubtitleText() + "')");
        Debug.Log("[AudioUITest] SubtitleQueueNoDrop PASS: LINE_A -> LINE_B -> LINE_C in order, nothing dropped");
    }

    // ------------------------------------------------------------------
    // (e) PauseMenu
    // ------------------------------------------------------------------
    // TogglePause opens the menu + pauses (IsPauseMenuOpen true,
    // GameManager.IsPaused true); a second toggle resumes both. After a
    // real GameOver the menu must NEVER open — neither via TogglePause
    // nor via SetPaused(true) directly (the IsOver guard). The scene is
    // reloaded by the next test (s_sceneReady is cleared here).
    [UnityTest]
    public IEnumerator PauseMenu()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        SetPausedDirect(false);
        Assert.IsFalse(GmBool("IsPaused"), "Test setup: game is already paused before TogglePause");
        Assert.IsFalse(GmBool("IsOver"), "Test setup: game is already over before TogglePause");
        MethodInfo toggle = RequireUiMethod("TogglePause", new System.Type[0]);
        toggle.Invoke(m_ui, null);
        Assert.IsTrue(UiPropBool("IsPauseMenuOpen"),
            "TogglePause did not open the pause menu (MobileControls.IsPauseMenuOpen stayed false)");
        Assert.IsTrue(GmBool("IsPaused"),
            "TogglePause did not pause the game (GameManager.IsPaused stayed false)");
        toggle.Invoke(m_ui, null);
        Assert.IsFalse(UiPropBool("IsPauseMenuOpen"),
            "Resume did not close the pause menu (MobileControls.IsPauseMenuOpen stayed true)");
        Assert.IsFalse(GmBool("IsPaused"),
            "Resume did not unpause the game (GameManager.IsPaused stayed true)");
        // Game-over guard: drive a REAL GameOver, then try to pause.
        MethodInfo gameOver = RequireGmMethod("GameOver", new System.Type[] { typeof(string) });
        gameOver.Invoke(m_gm, new object[] { "AudioUITest pause-guard probe" });
        Assert.IsTrue(GmBool("IsOver"), "GameOver did not set IsOver — the guard setup failed");
        toggle.Invoke(m_ui, null);
        Assert.IsFalse(UiPropBool("IsPauseMenuOpen"),
            "Pause menu OPENED after GameOver — it must never open when the game is over");
        Assert.IsFalse(GmBool("IsPaused"),
            "Game paused after GameOver — TogglePause must refuse once the game is over");
        MethodInfo setPaused = RequireGmMethod("SetPaused", new System.Type[] { typeof(bool) });
        setPaused.Invoke(m_gm, new object[] { true });
        Assert.IsFalse(GmBool("IsPaused"),
            "GameManager.SetPaused(true) paused the game AFTER GameOver — the IsOver guard is missing");
        // The scene is over — force the next test to reload it.
        s_sceneReady = false;
        Debug.Log("[AudioUITest] PauseMenu PASS: pause/resume work, menu never opens after GameOver");
    }

    // ------------------------------------------------------------------
    // (f) VolumePersistence
    // ------------------------------------------------------------------
    // SetMasterVolume(0.5) persists PlayerPrefs "FV_MasterVolume" == 0.5
    // and sets AudioListener.volume == 0.5; SetMuted(true) silences the
    // listener (volume 0); unmuting restores 0.5. The suite is NEVER left
    // muted: the original volume + unmuted state are restored in finally.
    [UnityTest]
    public IEnumerator VolumePersistence()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        yield return WaitForAudioReady();
        MethodInfo setVol = RequireAudioMethod("SetMasterVolume",
            new System.Type[] { typeof(float) });
        MethodInfo setMuted = RequireAudioMethod("SetMuted",
            new System.Type[] { typeof(bool) });
        float origVol = AudioListener.volume;
        try
        {
            setVol.Invoke(null, new object[] { 0.5f });
            Assert.AreEqual(0.5f, PlayerPrefs.GetFloat("FV_MasterVolume", -1f), 0.001f,
                "SetMasterVolume(0.5) did not persist PlayerPrefs FV_MasterVolume (got "
                + PlayerPrefs.GetFloat("FV_MasterVolume", -1f) + ")");
            Assert.AreEqual(0.5f, AudioListener.volume, 0.001f,
                "SetMasterVolume(0.5) did not set AudioListener.volume (got " + AudioListener.volume + ")");
            Assert.AreEqual(0.5f, HookFloat("MasterVolume"), 0.001f,
                "AudioManager.MasterVolume is not 0.5 after SetMasterVolume(0.5) (got " + HookFloat("MasterVolume") + ")");
            setMuted.Invoke(null, new object[] { true });
            Assert.AreEqual(0f, AudioListener.volume, 0.001f,
                "SetMuted(true) did not silence AudioListener.volume (got " + AudioListener.volume + ")");
            Assert.IsTrue(HookBool("Muted"),
                "AudioManager.Muted is not true after SetMuted(true)");
            setMuted.Invoke(null, new object[] { false });
            Assert.AreEqual(0.5f, AudioListener.volume, 0.001f,
                "SetMuted(false) did not restore AudioListener.volume to 0.5 (got " + AudioListener.volume + ")");
        }
        finally
        {
            // NEVER leave the suite muted or quiet: restore through the
            // real API, then save so the next run starts from it.
            try { setMuted.Invoke(null, new object[] { false }); } catch (System.Exception) { }
            try { setVol.Invoke(null, new object[] { origVol }); } catch (System.Exception) { }
            PlayerPrefs.Save();
        }
        Debug.Log("[AudioUITest] VolumePersistence PASS: 0.5 persisted + applied, mute silences and restores, suite restored to " + origVol);
    }

    // ------------------------------------------------------------------
    // (g) TorchBatteryBar
    // ------------------------------------------------------------------
    // SetBatteryLevel(50) on the torch must read back as
    // TorchBatteryFrac ~= 0.5 (within 0.01). The torch is OFF throughout
    // (its 1/s drain while ON would move the fraction mid-test).
    // Battery is restored to full in finally.
    [UnityTest]
    public IEnumerator TorchBatteryBar()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Assert.IsNotNull(m_torch, "TorchController not found in Main scene");
        PropertyInfo isOn = m_torch.GetType().GetProperty("IsOn");
        Assert.IsNotNull(isOn, "TorchController.IsOn property missing — the torch state cannot be checked");
        if ((bool)isOn.GetValue(m_torch, null))
        {
            MethodInfo toggle = m_torch.GetType().GetMethod("Toggle");
            Assert.IsNotNull(toggle, "TorchController.Toggle() missing — a live torch cannot be switched off for the battery read");
            toggle.Invoke(m_torch, null);
        }
        MethodInfo setBattery = m_torch.GetType().GetMethod("SetBatteryLevel");
        Assert.IsNotNull(setBattery,
            "TorchController.SetBatteryLevel(float) missing — the battery level cannot be set for the bar test");
        try
        {
            setBattery.Invoke(m_torch, new object[] { 50f });
            float frac = TorchFrac();
            Assert.AreEqual(0.5f, frac, 0.01f,
                "TorchBatteryFrac is " + frac + " after SetBatteryLevel(50) — expected 0.5 (BatteryLevel/MaxBattery)");
        }
        finally
        {
            try { setBattery.Invoke(m_torch, new object[] { 100f }); } catch (System.Exception) { }
        }
        Debug.Log("[AudioUITest] TorchBatteryBar PASS: SetBatteryLevel(50) reads back as TorchBatteryFrac 0.5");
    }

    // ------------------------------------------------------------------
    // (h) DayAmbience
    // ------------------------------------------------------------------
    // StartDayAmbience() must not throw, and the day wind loop must come
    // up: if the ambience volumes are exposed (m_ambienceWind, the same
    // source the night fade drives), the wind volume must clear 0.05
    // within 6 s. If they are not exposed, no-exception + log only.
    [UnityTest]
    public IEnumerator DayAmbience()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        yield return WaitForAudioReady();
        MethodInfo startDay = RequireAudioMethod("StartDayAmbience", new System.Type[0]);
        try
        {
            startDay.Invoke(null, null);
        }
        catch (TargetInvocationException e)
        {
            Assert.Fail("AudioManager.StartDayAmbience() threw: "
                + (e.InnerException != null ? e.InnerException.Message : e.Message));
        }
        Component inst = FindComponent("AudioManager");
        Assert.IsNotNull(inst, "AudioManager instance not found in Main scene");
        FieldInfo windF = inst.GetType().GetField("m_ambienceWind",
            BindingFlags.NonPublic | BindingFlags.Instance);
        if (windF == null)
        {
            Debug.Log("[AudioUITest] DayAmbience: ambience volumes not exposed (no m_ambienceWind field) — no-exception + log only, per the brief");
        }
        else
        {
            float windVol = -1f;
            float t0 = Time.time;
            while (Time.time - t0 < 6f)
            {
                AudioSource wind = windF.GetValue(inst) as AudioSource;
                if (wind != null)
                {
                    windVol = wind.volume;
                    if (windVol > 0.05f) break;
                }
                yield return new WaitForSeconds(0.5f);
            }
            Debug.Log("[AudioUITest] DayAmbience: wind volume " + windVol.ToString("F3") + " after StartDayAmbience()");
            Assert.Greater(windVol, 0.05f,
                "StartDayAmbience() did not raise the day wind loop (m_ambienceWind.volume stayed "
                + windVol.ToString("F3") + " after 6 s) — the day ambience is silent");
        }
        Debug.Log("[AudioUITest] DayAmbience PASS: StartDayAmbience() did not throw");
    }

    // ==================================================================
    // Scene setup / reset (MissionTest / VillagerAITest conventions)
    // ==================================================================

    private IEnumerator EnsureScene()
    {
        if (s_sceneReady)
        {
            Component gm = FindComponent("GameManager");
            GameObject pl = GameObject.Find("Player");
            if (gm != null && pl != null && !GmBool(gm, "IsOver") && pl.GetComponent("PlayerController") != null)
            {
                Behaviour pc = pl.GetComponent("PlayerController") as Behaviour;
                if (pc != null && pc.enabled)
                {
                    RefreshRefs();
                    ResetState();
                    yield break;
                }
            }
            s_sceneReady = false;
        }
        Time.timeScale = 1f;
        yield return SceneManager.LoadSceneAsync("Main");
        yield return new WaitForSeconds(1f);
        float modelWait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && modelWait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            modelWait += 0.5f;
        }
        Assert.IsNotNull(GameObject.Find("ModelsLoaded"),
            "ModelsLoaded never appeared within 150 s - the full build did not complete");
        Debug.Log("[AudioUITest] Waited " + modelWait + "s for models; loaded=true");
        yield return new WaitForSeconds(1.5f);
        Component cycle = FindComponent("DayNightCycle");
        if (cycle != null)
        {
            FieldInfo dayLen = cycle.GetType().GetField("dayLength");
            if (dayLen != null)
            {
                dayLen.SetValue(cycle, 10000f);
                Debug.Log("[AudioUITest] DayNightCycle.dayLength pinned to 10000 - tests drive the time themselves");
            }
        }
        RefreshRefs();
        s_sceneReady = true;
        ResetState();
    }

    private void RefreshRefs()
    {
        m_player = GameObject.Find("Player");
        Assert.IsNotNull(m_player, "Player not found in Main scene");
        m_gm = FindComponent("GameManager");
        Assert.IsNotNull(m_gm, "GameManager not found in Main scene");
        m_ui = FindComponent("MobileControls");
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");
        m_torch = FindComponent("TorchController");
        m_cycle = FindComponent("DayNightCycle");
        if (m_torch == null)
        {
            Debug.LogWarning("[AudioUITest] TorchController NOT present — the battery-bar test will fail loudly where it is required");
        }
    }

    // Re-arm the scene between tests (lenient — a missing private field
    // is logged, never fatal here; individual tests assert strictly).
    private void ResetState()
    {
        Time.timeScale = 1f;
        SetPausedDirect(false);
        if (m_player != null)
        {
            m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
            Behaviour pc = m_player.GetComponent("PlayerController") as Behaviour;
            SetFieldLenient(pc, "moveInput", Vector2.zero);
            SetFieldLenient(pc, "runHeld", false);
            SetFieldLenient(pc, "crouchHeld", false);
            SetFieldLenient(pc, "inputEnabled", true);
            if (pc != null && !pc.enabled) pc.enabled = true;
            TrySetStamina(100f);
        }
        if (m_torch != null)
        {
            PropertyInfo isOn = m_torch.GetType().GetProperty("IsOn");
            if (isOn != null && (bool)isOn.GetValue(m_torch, null))
            {
                MethodInfo toggle = m_torch.GetType().GetMethod("Toggle");
                if (toggle != null) toggle.Invoke(m_torch, null);
            }
        }
        SetDayByReflection();
        // Monster stays at stage 0 (no test here ever calls BeginNight).
        Component monster = FindComponent("MonsterKnock");
        if (monster != null)
        {
            SetFieldLenient(monster, "stage", 0);
            SetFieldLenient(monster, "chaseMode", false);
            SetPropLenient(monster, "MonsterOutside", false);
            FieldInfo mf = monster.GetType().GetField("monster");
            Transform mon = mf != null ? mf.GetValue(monster) as Transform : null;
            if (mon != null) mon.gameObject.SetActive(false);
        }
        // Clear any centre banner / restart button a previous test left.
        if (m_ui != null)
        {
            MethodInfo hideCenter = m_ui.GetType().GetMethod("HideCenter");
            if (hideCenter != null)
            {
                try { hideCenter.Invoke(m_ui, null); } catch (System.Exception) { }
            }
            MethodInfo showRestart = m_ui.GetType().GetMethod("ShowRestartButton");
            if (showRestart != null)
            {
                try { showRestart.Invoke(m_ui, new object[] { false }); } catch (System.Exception) { }
            }
        }
        // NPCs back home, idle, unpossessed.
        System.Type npcType = FindType("NpcRoutine");
        if (npcType != null)
        {
            foreach (Object o in Object.FindObjectsOfType(npcType))
            {
                Component c = o as Component;
                if (c == null) continue;
                FieldInfo homeF = npcType.GetField("home");
                if (homeF != null)
                {
                    Vector3 home = (Vector3)homeF.GetValue(c);
                    c.transform.position = new Vector3(home.x, 0.5f, home.z);
                }
                SetFieldLenient(c, "walking", false);
                SetFieldLenient(c, "pauseT", 2f);
                SetFieldLenient(c, "walkT", 0f);
                SetPropLenient(c, "IsPossessed", false);
                SetFieldLenient(c, "isPossessed", false);
            }
        }
    }

    // Day by reflection (phase=0, IsNight=false) — never SkipToNight,
    // which would also fire OnNightStart and start the monster.
    private void SetDayByReflection()
    {
        if (m_cycle == null) return;
        SetFieldLenient(m_cycle, "t", 0f);
        SetFieldLenient(m_cycle, "phase", 0);
        FieldInfo bf = m_cycle.GetType().GetField("<IsNight>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance);
        if (bf != null) bf.SetValue(m_cycle, false);
    }

    private void SetPausedDirect(bool paused)
    {
        if (m_gm == null) return;
        MethodInfo m = m_gm.GetType().GetMethod("SetPaused");
        if (m == null) return;
        try { m.Invoke(m_gm, new object[] { paused }); } catch (System.Exception) { }
    }

    // ==================================================================
    // Audio readiness + contract resolution (fail loudly, name the member)
    // ==================================================================

    // Clips load async (LoadAllClips) — wait until the always-present
    // knock clip reports loaded before any Play* assert runs, so a play
    // is observed, never queued-and-drained later. The hook itself must
    // exist first: a missing IsClipLoaded fails naming it.
    private IEnumerator WaitForAudioReady()
    {
        float t0 = Time.time;
        while (Time.time - t0 < 15f)
        {
            if (ClipLoaded("knock.ogg"))
            {
                Debug.Log("[AudioUITest] Audio ready after " + (Time.time - t0).ToString("F1") + " s");
                yield break;
            }
            yield return new WaitForSeconds(0.5f);
        }
        Assert.Fail("Audio clips never finished loading: IsClipLoaded(\"knock.ogg\") stayed false for 15 s after ModelsLoaded — LoadAllClips did not complete");
    }

    private bool ClipLoaded(string file)
    {
        System.Type t = FindType("AudioManager");
        Assert.IsNotNull(t, "AudioManager type not found — the runtime contract does not match");
        MethodInfo m = t.GetMethod("IsClipLoaded", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            null, new System.Type[] { typeof(string) }, null);
        if (m != null) return (bool)m.Invoke(null, new object[] { file });
        Component inst = FindComponent("AudioManager");
        if (inst != null)
        {
            MethodInfo im = t.GetMethod("IsClipLoaded", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, new System.Type[] { typeof(string) }, null);
            if (im != null) return (bool)im.Invoke(inst, new object[] { file });
        }
        Assert.Fail("AudioManager.IsClipLoaded(string) test hook missing (Phase 9 Worker A/B contract) — clip loading cannot be verified");
        return false;
    }

    private MethodInfo RequireAudioMethod(string name, System.Type[] paramTypes)
    {
        System.Type t = FindType("AudioManager");
        Assert.IsNotNull(t, "AudioManager type not found — the runtime contract does not match");
        MethodInfo m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Static,
            null, paramTypes, null);
        if (m == null)
        {
            Assert.Fail("AudioManager." + name + "(" + ParamList(paramTypes) + ") missing (Phase 9 Worker A/B contract) — the audio/UI test cannot run against HEAD; see TESTS_NOTES.md");
        }
        return m;
    }

    // Test hooks: static property, then static field, then instance
    // property, then instance field. A missing hook FAILS naming it —
    // playback that cannot be observed is not a pass.
    private object RequireHook(string name)
    {
        System.Type t = FindType("AudioManager");
        Assert.IsNotNull(t, "AudioManager type not found — the runtime contract does not match");
        PropertyInfo sp = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (sp != null) return sp.GetValue(null, null);
        FieldInfo sf = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (sf != null) return sf.GetValue(null);
        Component inst = FindComponent("AudioManager");
        if (inst != null)
        {
            PropertyInfo ip = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (ip != null) return ip.GetValue(inst, null);
            FieldInfo inf = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (inf != null) return inf.GetValue(inst);
        }
        Assert.Fail("AudioManager." + name + " test hook missing (Phase 9 Worker A/B contract) — no static/instance property or field with that name; playback cannot be observed");
        return null;
    }

    private string HookString(string name)
    {
        object v = RequireHook(name);
        Assert.IsNotNull(v, "AudioManager." + name + " hook is null — nothing has played yet");
        Assert.IsInstanceOf(typeof(string), v,
            "AudioManager." + name + " hook is not a string (got " + v.GetType().Name + ") — the contract type is wrong");
        return (string)v;
    }

    private bool HookBool(string name)
    {
        object v = RequireHook(name);
        Assert.IsNotNull(v, "AudioManager." + name + " hook is null");
        Assert.IsInstanceOf(typeof(bool), v,
            "AudioManager." + name + " hook is not a bool (got " + v.GetType().Name + ") — the contract type is wrong");
        return (bool)v;
    }

    private float HookFloat(string name)
    {
        object v = RequireHook(name);
        Assert.IsNotNull(v, "AudioManager." + name + " hook is null");
        Assert.IsInstanceOf(typeof(float), v,
            "AudioManager." + name + " hook is not a float (got " + v.GetType().Name + ") — the contract type is wrong");
        return (float)v;
    }

    private Vector3 HookVector3(string name)
    {
        object v = RequireHook(name);
        Assert.IsNotNull(v, "AudioManager." + name + " hook is null");
        Assert.IsInstanceOf(typeof(Vector3), v,
            "AudioManager." + name + " hook is not a Vector3 (got " + v.GetType().Name + ") — the contract type is wrong");
        return (Vector3)v;
    }

    private string SurfaceName(MethodInfo surfaceAt, Vector3 pos)
    {
        object v = surfaceAt.Invoke(null, new object[] { pos });
        Assert.IsNotNull(v, "AudioManager.SurfaceAt(" + pos + ") returned null — the surface is unknown there");
        string name = v.ToString();
        Debug.Log("[AudioUITest] SurfaceAt(" + pos + ") = " + name);
        return name;
    }

    // ==================================================================
    // UI / GameManager resolution (fail loudly, name the member)
    // ==================================================================

    private MethodInfo RequireUiMethod(string name, System.Type[] paramTypes)
    {
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");
        MethodInfo m = m_ui.GetType().GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, paramTypes, null);
        if (m == null)
        {
            Assert.Fail("MobileControls." + name + "(" + ParamList(paramTypes) + ") missing (Phase 9 Worker A/B contract) — the UI test cannot drive the pause/subtitle path");
        }
        return m;
    }

    private object RequireUiMember(string name)
    {
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");
        System.Type t = m_ui.GetType();
        PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (p != null) return p.GetValue(m_ui, null);
        FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null) return f.GetValue(m_ui);
        Assert.Fail("MobileControls." + name + " missing (Phase 9 Worker A/B contract) — no property or field with that name");
        return null;
    }

    private int UiPropInt(string name)
    {
        object v = RequireUiMember(name);
        Assert.IsNotNull(v, "MobileControls." + name + " is null");
        Assert.IsInstanceOf(typeof(int), v,
            "MobileControls." + name + " is not an int (got " + v.GetType().Name + ") — the contract type is wrong");
        return (int)v;
    }

    private bool UiPropBool(string name)
    {
        object v = RequireUiMember(name);
        Assert.IsNotNull(v, "MobileControls." + name + " is null");
        Assert.IsInstanceOf(typeof(bool), v,
            "MobileControls." + name + " is not a bool (got " + v.GetType().Name + ") — the contract type is wrong");
        return (bool)v;
    }

    private float TorchFrac()
    {
        // Contract home is MobileControls; accept the same property on
        // TorchController too (same value, BatteryLevel / MaxBattery).
        // Missing on both FAILS naming MobileControls.TorchBatteryFrac.
        if (m_ui != null)
        {
            PropertyInfo p = m_ui.GetType().GetProperty("TorchBatteryFrac",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null) return (float)p.GetValue(m_ui, null);
        }
        if (m_torch != null)
        {
            PropertyInfo p = m_torch.GetType().GetProperty("TorchBatteryFrac",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null) return (float)p.GetValue(m_torch, null);
        }
        Assert.Fail("MobileControls.TorchBatteryFrac missing (Phase 9 Worker A/B contract) — the torch battery bar cannot be read");
        return -1f;
    }

    private string SubtitleText()
    {
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");
        FieldInfo f = m_ui.GetType().GetField("subtitleText", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(f,
            "MobileControls.subtitleText private field missing — the subtitle text cannot be observed (the HUD field was renamed)");
        UnityEngine.UI.Text t = f.GetValue(m_ui) as UnityEngine.UI.Text;
        Assert.IsNotNull(t, "MobileControls.subtitleText is null — the subtitle Text was not built");
        return t.text ?? "";
    }

    private MethodInfo RequireGmMethod(string name, System.Type[] paramTypes)
    {
        Assert.IsNotNull(m_gm, "GameManager not found in Main scene");
        MethodInfo m = m_gm.GetType().GetMethod(name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, paramTypes, null);
        if (m == null)
        {
            Assert.Fail("GameManager." + name + "(" + ParamList(paramTypes) + ") missing — the runtime contract does not match");
        }
        return m;
    }

    private bool GmBool(string prop)
    {
        PropertyInfo p = m_gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "GameManager." + prop + " property missing — the runtime contract does not match");
        return (bool)p.GetValue(m_gm, null);
    }

    private bool GmBool(Component gm, string prop)
    {
        PropertyInfo p = gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "GameManager." + prop + " property missing — the runtime contract does not match");
        return (bool)p.GetValue(gm, null);
    }

    private Vector3 DoorCenter()
    {
        GameObject doorObj = GameObject.Find("Door_Player");
        Assert.IsNotNull(doorObj, "Door_Player not found in Main scene");
        Component dc = doorObj.GetComponent("DoorController") as Component;
        Assert.IsNotNull(dc, "DoorController missing on Door_Player — the door position cannot be read");
        PropertyInfo p = dc.GetType().GetProperty("DoorCenter");
        Assert.IsNotNull(p, "DoorController.DoorCenter property missing — the door position cannot be read");
        return (Vector3)p.GetValue(dc, null);
    }

    private bool TrySetStamina(float value)
    {
        if (m_player == null) return false;
        Behaviour pc = m_player.GetComponent("PlayerController") as Behaviour;
        if (pc == null) return false;
        PropertyInfo p = pc.GetType().GetProperty("Stamina");
        if (p == null) return false;
        MethodInfo setter = p.GetSetMethod(true);
        if (setter != null)
        {
            try
            {
                setter.Invoke(pc, new object[] { value });
                return true;
            }
            catch (System.Exception) { return false; }
        }
        return false;
    }

    // ==================================================================
    // Generic reflection helpers (VillagerAITest conventions)
    // ==================================================================

    private bool SetFieldLenient(object owner, string fieldName, object value)
    {
        if (owner == null) return false;
        FieldInfo f = owner.GetType().GetField(fieldName,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) return false;
        try
        {
            f.SetValue(owner, value);
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[AudioUITest] SetField " + fieldName + " failed: " + e.Message);
            return false;
        }
    }

    private bool SetPropLenient(object owner, string propName, object value)
    {
        if (owner == null) return false;
        PropertyInfo p = owner.GetType().GetProperty(propName);
        if (p == null) return false;
        MethodInfo setter = p.GetSetMethod(true);
        if (setter == null) return false;
        try
        {
            setter.Invoke(owner, new object[] { value });
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[AudioUITest] SetProp " + propName + " failed: " + e.Message);
            return false;
        }
    }

    private static string ParamList(System.Type[] paramTypes)
    {
        if (paramTypes == null || paramTypes.Length == 0) return "";
        string[] names = new string[paramTypes.Length];
        for (int i = 0; i < paramTypes.Length; i++) names[i] = paramTypes[i].Name;
        return string.Join(", ", names);
    }

    private static System.Type FindType(string name)
    {
        foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType(name);
            if (t != null) return t;
        }
        return null;
    }

    private static Component FindComponent(string typeName)
    {
        System.Type t = FindType(typeName);
        if (t == null) return null;
        Object[] found = Object.FindObjectsOfType(t);
        if (found == null || found.Length == 0) return null;
        return found[0] as Component;
    }
}
