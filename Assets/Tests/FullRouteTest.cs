using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 10 (Worker C, 2026-12-05) — full regression sweep for THE
/// FORGOTTEN VILLAGE, on top of the Phase 7 mission chain (MissionTest),
/// Phase 8 monster AI (MonsterAITest) and Phase 9 audio/UI (AudioUITest).
///
/// Reflection ONLY (the test assembly cannot reference game classes),
/// exactly like MissionTest.cs / MonsterAITest.cs: FindType /
/// FindComponent and property / method / field reads off the live
/// components. Every member the route needs is part of the fixed public
/// API contract recorded in those tests and in PHASE9_NOTES.md; a
/// missing member FAILS LOUDLY naming it (a merge mismatch, not a test
/// bug) — except where the test explicitly says LOG-ONLY.
///
///   1. FullRouteDayToDawn — one end-to-end run, day -> night -> dawn,
///      driven through the REAL wiring (DayNightCycle, not direct
///      MissionManager calls): the cycle's dusk fires OnDusk, its night
///      fires OnNightStart -> MonsterKnock.BeginNight + night ambience +
///      missions.OnNightStart, its dawn fires OnDawn -> missions.OnDawn
///      + knock.OnDawn + GameManager.Survived. The Phase 7 mission chain
///      runs to the good ending; the Phase 8 monster is live through the
///      whole night (knock -> patrol -> chase -> attack -> hide/lose ->
///      search -> patrol); pause is toggled on/off mid-route (day AND
///      night); the Phase 9 audio/UI hooks are touched (subtitle FIFO,
///      torch toggle, volume/mute/sensitivity settings). Asserts the
///      route completes with no exception, no GameOver before dawn, and
///      the good ending (6/6, warning heeded).
///   2. SoakSceneRestarts — the Main scene is built 3 times in one run;
///      load time must not grow run-over-run (the audit's import-leak
///      scenario) and no duplicate objects may accumulate (exactly one
///      AudioManager / MobileCanvas / Player / Village per load, stable
///      Village transform count, non-growing runtime-UI-material list).
///   3. SaveLoadAndPauseRegression — probes what save/load actually
///      exists in GameManager (answer, verified by reading the HEAD
///      source: NONE — there is no save system, only Restart() which
///      reloads the scene; this test asserts NOTHING about save and logs
///      the probe). What it DOES assert: Restart() from a PAUSED game
///      reloads unpaused (timeScale 1, IsPaused false, IsOver false),
///      pause freezes/resumes, and SetPaused(true) after GameOver is
///      refused. Settings persistence (PlayerPrefs FV_MasterVolume /
///      FV_Muted) is asserted in test 1, since that is the only
///      persistence the game actually has.
///   4. MultitouchInputPaths — what CAN be tested headless: the
///      simultaneous-input code paths (joystick deflection + RUN held,
///      + CROUCH held, + ACTION while moving) through PlayerController
///      fields and the real VirtualJoystick component (reflection).
///      Real two-finger touch routing, notched-phone SafeArea and
///      real-phone load/FPS CANNOT be tested headless — stated in
///      NOTES.md, never claimed from CI.
///   5. MeeraRetargetProbe — LOGGING ONLY, never fails the suite:
///      whether a humanoid retarget is even possible for Meera's loaded
///      model (Animator + humanoid Avatar present?), plus the evidence
///      for the Phase 9 remap failure (curve-path hash). See NOTES.md
///      for the finding; the idle+bob fallback stays in place.
///
/// Scene discipline: every test starts with EnsureScene() (load "Main"
/// once per class run, reuse while the game is not over). The route
/// test ALWAYS takes a fresh load (a re-run must not inherit a
/// completed mission chain). Long waits run at Time.timeScale 2 (sim
/// seconds, measured with Time.time) — the monster / player / stamina
/// all integrate Time.deltaTime, so sim time is the honest clock here.
/// </summary>
public class FullRouteTest
{
    private static bool s_sceneReady = false;

    private GameObject m_player;
    private Camera m_cam;
    private Component m_gm;
    private Component m_missions;
    private Component m_dialogue;
    private Component m_torch;
    private Component m_monster;
    private Component m_health;
    private Component m_cycle;
    private Behaviour m_pc;
    private Component m_ui;

    // ------------------------------------------------------------------
    // 1. FullRouteDayToDawn
    // ------------------------------------------------------------------
    [UnityTest]
    public IEnumerator FullRouteDayToDawn()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        // Fresh load: a re-run must never inherit a completed chain.
        s_sceneReady = false;
        yield return LoadFreshScene();
        Time.timeScale = 2f;
        try
        {
            // ---- DAY: missions ---------------------------------------
            yield return WaitMissionsStarted();
            Assert.IsFalse(GmBool("IsOver"), "[FullRouteTest] GameOver already true before the first mission — the route cannot start clean");
            Debug.Log("[FullRouteTest] Route start: day, missions started, current=" + MissionString("CurrentMissionId"));

            // Mukhiya (choice 0 = heed the warning), supplies, Pujari, Meera.
            yield return TalkToNpc("Mukhiya", "mukhiya", true);
            Assert.IsTrue(MissionBool("WarningHeeded"),
                "[FullRouteTest] WarningHeeded false after the Mukhiya choice — the good ending is already lost");
            Assert.IsTrue(MissionComplete("mukhiya"), "[FullRouteTest] mukhiya mission did not complete");
            foreach (string pn in new string[] { "Pickup_Food", "Pickup_Water", "Pickup_Medicine", "Pickup_Battery" })
            {
                GameObject pgo = GameObject.Find(pn);
                Assert.IsNotNull(pgo, "[FullRouteTest] Pickup missing: " + pn);
                Component pickup = pgo.GetComponent("Pickup") as Component;
                Assert.IsNotNull(pickup, "[FullRouteTest] Pickup component missing on " + pn);
                MethodInfo collect = pickup.GetType().GetMethod("Collect");
                Assert.IsNotNull(collect, "[FullRouteTest] Pickup.Collect missing on " + pn);
                collect.Invoke(pickup, null);
                yield return null;
            }
            Assert.AreEqual(4, MissionInt("SuppliesCollected"),
                "[FullRouteTest] SuppliesCollected is not 4 after all four pickups (was " + MissionInt("SuppliesCollected") + ")");
            Assert.IsTrue(MissionComplete("supplies"), "[FullRouteTest] supplies mission did not complete");
            yield return TalkToNpc("Pujari", "pujari", false);
            Assert.IsTrue(MissionComplete("pujari"), "[FullRouteTest] pujari mission did not complete");
            yield return TalkToNpc("Meera", "meera", false);
            Assert.IsTrue(MissionComplete("meera"), "[FullRouteTest] meera mission did not complete");
            Debug.Log("[FullRouteTest] Day missions done: completed=" + MissionInt("MissionsCompletedCount")
                + "/" + MissionInt("TotalMissions") + " current=" + MissionString("CurrentMissionId"));
            CheckNotOver("after day missions");

            // ---- DAY: Phase 9 audio/UI hooks -------------------------
            yield return SubtitleQueueCheck();
            yield return TorchToggleCheck();
            yield return SettingsCheck();
            CheckNotOver("after audio/UI hooks");

            // ---- DAY: pause on/off -----------------------------------
            yield return PauseToggleCheck("day");
            CheckNotOver("after day pause");

            // ---- DUSK, through the real cycle ------------------------
            // Pin the cycle, then let it drive: dayLength 0.1 fires dusk
            // almost at once; duskLength 30 leaves time to lock the door
            // before night falls on its own. (MissionTest drives OnDusk /
            // OnNightStart directly; this route drives them through the
            // cycle, which is what the shipped game does.)
            Component cycle = m_cycle;
            Assert.IsNotNull(cycle, "[FullRouteTest] DayNightCycle not found — cannot drive the route through the cycle");
            SetCycleField("dayLength", 0.1f);
            SetCycleField("duskLength", 30f);
            SetCycleField("nightLength", 600f);
            float t0 = Time.time;
            while (MissionString("CurrentMissionId") != "lockin" && Time.time - t0 < 15f)
            {
                yield return null;
            }
            Assert.AreEqual("lockin", MissionString("CurrentMissionId"),
                "[FullRouteTest] The cycle's dusk did not advance to lockin within 15 s sim (current="
                + MissionString("CurrentMissionId") + ") — OnDusk did not fire through the cycle");
            Debug.Log("[FullRouteTest] Dusk reached through the cycle at " + (Time.time - t0).ToString("F1") + " s sim");
            CheckNotOver("at dusk");

            // Lock the door from inside (MissionTest pattern).
            object door = GetFieldObject(m_gm, "playerDoor", "DoorController");
            Vector3 doorCenter = (Vector3)door.GetType().GetProperty("DoorCenter").GetValue(door, null);
            TeleportPlayer(new Vector3(doorCenter.x + 1.0f, 0.5f, doorCenter.z));
            yield return null;
            yield return null;
            InvokeGm("ToggleLock");
            yield return null;
            bool locked = (bool)door.GetType().GetProperty("IsLocked").GetValue(door, null);
            Assert.IsTrue(locked,
                "[FullRouteTest] Door is not locked after ToggleLock (player at " + m_player.transform.position
                + ", door centre " + doorCenter + ")");
            TeleportPlayer(new Vector3(-9f, 0.5f, 6f));
            yield return null;

            // ---- NIGHT, through the real cycle -----------------------
            // Shorten dusk: the cycle fires OnNightStart within 0.1 s sim
            // -> BeginNight + night ambience + missions.OnNightStart.
            SetCycleField("duskLength", 0.01f);
            t0 = Time.time;
            while (!CycleBool("IsNight") && Time.time - t0 < 15f)
            {
                yield return null;
            }
            Assert.IsTrue(CycleBool("IsNight"),
                "[FullRouteTest] The cycle never reached night within 15 s sim after dusk — OnNightStart did not fire");
            Assert.IsTrue(MissionComplete("lockin"),
                "[FullRouteTest] lockin did not complete at nightfall with the door locked and the player inside (current="
                + MissionString("CurrentMissionId") + ")");
            int monsterStage = MonsterStage();
            Assert.GreaterOrEqual(monsterStage, 1,
                "[FullRouteTest] MonsterKnock did not start at nightfall (stage=" + monsterStage
                + ") — BeginNight did not fire through the cycle's OnNightStart");
            Debug.Log("[FullRouteTest] Night reached through the cycle: monster stage=" + monsterStage
                + " current=" + MissionString("CurrentMissionId"));
            CheckNotOver("at nightfall");

            // Possession: at least one walking villager possessed, and
            // Mukhiya (idleOnly) never is.
            yield return PossessionCheck();

            // Pause on/off mid-night: the monster must freeze.
            yield return PauseFreezesMonsterCheck();
            CheckNotOver("after night pause");

            // Knock: 3 knocks, resolve to leave/patrol, no GameOver, no
            // damage, door still locked. (MonsterAITest.KnockStillWorks
            // covers the same sequence standalone; here it runs mid-route
            // with the mission chain live.)
            yield return KnockResolveCheck(door);
            CheckNotOver("after the knock");

            // Chase + combat + stamina, live: the patrolling monster
            // must sense the running player, chase, and land one 34-damage
            // hit (100 -> 66). Stamina must have drained on the run.
            yield return ChaseAndHitCheck();
            CheckNotOver("after the chase hit");

            // Hiding: crouched + still + torch off, far away — the
            // monster must lose the trail (stage 7 search) and resume
            // patrol (stage 6) without another hit.
            yield return HideAndLoseCheck();
            CheckNotOver("after hiding");

            // ---- DAWN, through the real cycle ------------------------
            TeleportPlayer(new Vector3(-9f, 0.5f, 6f));
            SetPlayerStill();
            yield return null;
            // Shorten the night: the cycle fires OnDawn within 0.1 s sim
            // -> missions.OnDawn + knock.OnDawn + GameManager.Survived.
            SetCycleField("nightLength", 0.1f);
            t0 = Time.time;
            while (!GmBool("IsOver") && Time.time - t0 < 15f)
            {
                yield return null;
            }
            Assert.IsTrue(GmBool("IsOver"),
                "[FullRouteTest] The game did not end within 15 s sim after dawn — the cycle's OnDawn chain (Survived) did not fire");
            Assert.IsTrue(MissionComplete("survive"),
                "[FullRouteTest] survive mission did not complete at dawn (current=" + MissionString("CurrentMissionId") + ")");
            Assert.IsFalse(CycleBool("IsNight"),
                "[FullRouteTest] DayNightCycle.IsNight is still true after dawn");
            string centre = ReadUiText("centerText");
            Debug.Log("[FullRouteTest] Centre text at dawn: \"" + centre + "\"");
            Assert.IsTrue(centre != null && centre.Contains("SUBAH HO GAYI"),
                "[FullRouteTest] Centre text after dawn does not contain SUBAH HO GAYI (was \"" + centre + "\")");
            int done = MissionInt("MissionsCompletedCount");
            int total = MissionInt("TotalMissions");
            Assert.AreEqual(6, total, "[FullRouteTest] TotalMissions is not 6 (was " + total + ")");
            Assert.AreEqual(6, done, "[FullRouteTest] Not all missions completed at dawn (completed " + done + "/" + total + ")");
            Assert.AreEqual("good", MissionString("GetEndingKind"),
                "[FullRouteTest] Ending kind is not good after all missions + warning heeded (was \"" + MissionString("GetEndingKind") + "\")");
            Debug.Log("[FullRouteTest] PASS - full route day to dawn complete (6/6, warning heeded, good ending, "
                + "knock + chase + hit + hide + possession exercised, no GameOver before dawn)");
        }
        finally
        {
            Time.timeScale = 1f;
            SetPlayerRunInput(Vector3.zero);
            SetCrouch(false);
        }
    }

    private void CheckNotOver(string phase)
    {
        Assert.IsFalse(GmBool("IsOver"),
            "[FullRouteTest] GameOver fired BEFORE dawn (" + phase + ") — the route must reach dawn alive");
    }

    private IEnumerator WaitMissionsStarted()
    {
        float wait = 0f;
        while (!MissionBool("MissionsStarted") && wait < 60f)
        {
            yield return new WaitForSeconds(0.5f);
            wait += 0.5f;
        }
        Assert.IsTrue(MissionBool("MissionsStarted"),
            "[FullRouteTest] Missions never started within 60 s after ModelsLoaded (MissionsStarted stayed false)");
        Debug.Log("[FullRouteTest] Missions started after " + wait.ToString("F1") + "s; current=" + MissionString("CurrentMissionId"));
    }

    // ---- Phase 9 audio/UI hooks (day) -------------------------------

    // Subtitle FIFO: two rapid lines — the first shows at once, the
    // second queues behind it (Phase 9 queue), then drains in order.
    // Player sits inside the house, >3.5 m from the door, so the door
    // prompt cannot inject its own subtitle mid-check.
    private IEnumerator SubtitleQueueCheck()
    {
        TeleportPlayer(new Vector3(-9f, 0.5f, 6f));
        SetPlayerStill();
        yield return null;
        Assert.IsNotNull(m_ui, "[FullRouteTest] MobileControls not found — cannot check the subtitle queue");
        // FIXUP 3 (2026-12-05): wait out the intro subtitle sequence
        // before starting ROUTE-A. VillageBuilder.IntroSequence plays
        // four 4 s lines back-to-back (0.8 s + 3x4.2 s + 4 s = 17.4 s
        // from the core gate; MissionsStarted fires at +0.8 s, so up to
        // 16.6 s of intro can remain when this check starts) and every
        // line goes through the SAME FIFO queue — CI run 47484470229
        // failed here because the intro's third line ("Shaam hote hi
        // gaon darwaze band kar leta hai.") landed in the queue behind
        // ROUTE-B and showed instead of the expected clear. The queue
        // worked correctly (nothing dropped); the test just raced the
        // intro. 20 s of scaled time covers the whole intro with margin
        // (timeScale is 2 here, so ~10 s real). Then guard: the line
        // must actually be empty before ROUTE-A goes in.
        yield return new WaitForSeconds(20f);
        string preLine = ReadUiText("subtitleText");
        Assert.AreEqual("", preLine,
            "[FullRouteTest] Subtitle line is not empty before the FIFO check (still \"" + preLine
            + "\") — the intro sequence (or another game subtitle) is still feeding the queue; the check cannot start clean");
        InvokeGmShowSubtitle("ROUTE-A", 2f);
        InvokeGmShowSubtitle("ROUTE-B", 2f);
        yield return null;
        string now = ReadUiText("subtitleText");
        Assert.AreEqual("ROUTE-A", now,
            "[FullRouteTest] Subtitle after two rapid lines is not the first line (was \"" + now
            + "\") — the FIFO queue did not hold the second line back");
        int queued = ReadSubtitleQueueCount();
        Debug.Log("[FullRouteTest] Subtitle FIFO: showing ROUTE-A, queued count=" + queued);
        Assert.GreaterOrEqual(queued, 0,
            "[FullRouteTest] MobileControls.SubtitleQueueCount property missing (read -1) — the Phase 9 FIFO queue hook is not wired");
        Assert.GreaterOrEqual(queued, 1,
            "[FullRouteTest] SubtitleQueueCount is " + queued + " after queueing ROUTE-B — the Phase 9 FIFO queue is not holding the second line");
        yield return new WaitForSeconds(2.5f);
        string second = ReadUiText("subtitleText");
        Assert.AreEqual("ROUTE-B", second,
            "[FullRouteTest] Subtitle after the first line expired is not the queued second line (was \"" + second
            + "\") — the queue did not drain in order");
        yield return new WaitForSeconds(2.5f);
        string empty = ReadUiText("subtitleText");
        Assert.AreEqual("", empty,
            "[FullRouteTest] Subtitle did not clear after the queue drained (still \"" + empty + "\")");
        Assert.AreEqual(0, ReadSubtitleQueueCount(),
            "[FullRouteTest] SubtitleQueueCount is not 0 after the queue drained");
        Debug.Log("[FullRouteTest] Subtitle FIFO PASS: A -> B -> clear, in order, nothing dropped");
    }

    // Torch toggle: on/off flips IsOn, and the battery bar hook tracks
    // BatteryLevel / MaxBattery.
    private IEnumerator TorchToggleCheck()
    {
        Assert.IsNotNull(m_torch, "[FullRouteTest] TorchController not found — cannot check the torch toggle");
        EnsureTorchOff();
        Assert.IsFalse(TorchBool("IsOn"), "[FullRouteTest] Torch is ON at route start — expected off");
        InvokeTorch("Toggle");
        yield return null;
        Assert.IsTrue(TorchBool("IsOn"), "[FullRouteTest] Torch did not turn ON after Toggle");
        float batt = TorchFloat("BatteryLevel");
        Assert.Greater(batt, 90f,
            "[FullRouteTest] Torch battery is not near-full after the day missions (was " + batt.ToString("F1")
            + ") — something drained it before the route");
        float frac = ReadTorchBatteryFrac();
        if (frac >= 0f)
        {
            Assert.AreEqual(batt / TorchFloat("MaxBattery"), frac, 0.05f,
                "[FullRouteTest] TorchBatteryFrac (" + frac.ToString("F2") + ") does not track BatteryLevel/MaxBattery ("
                + (batt / TorchFloat("MaxBattery")).ToString("F2") + ") — the Phase 9 battery bar is not wired to the torch");
        }
        else
        {
            Debug.LogWarning("[FullRouteTest] MobileControls.TorchBatteryFrac missing — battery-bar hook not verified (note the mismatch)");
        }
        InvokeTorch("Toggle");
        yield return null;
        Assert.IsFalse(TorchBool("IsOn"), "[FullRouteTest] Torch did not turn OFF after the second Toggle");
        Debug.Log("[FullRouteTest] Torch toggle PASS: off -> on (battery " + batt.ToString("F1") + ") -> off");
    }

    // Settings: master volume + mute persist to PlayerPrefs (the only
    // persistence the game has), camera sensitivity round-trips, and the
    // shipped defaults are Medium quality (level 1) + renderScale 0.8
    // (Phase 9 settings contract). Restores every value it touches.
    private IEnumerator SettingsCheck()
    {
        System.Type audioType = FindType("AudioManager");
        Assert.IsNotNull(audioType, "[FullRouteTest] AudioManager type not found — cannot check the Phase 9 volume/mute settings");
        MethodInfo setVol = audioType.GetMethod("SetMasterVolume", BindingFlags.Public | BindingFlags.Static);
        MethodInfo setMuted = audioType.GetMethod("SetMuted", BindingFlags.Public | BindingFlags.Static);
        PropertyInfo volP = audioType.GetProperty("MasterVolume", BindingFlags.Public | BindingFlags.Static);
        PropertyInfo mutedP = audioType.GetProperty("Muted", BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(setVol, "[FullRouteTest] AudioManager.SetMasterVolume missing — the Phase 9 volume setting is not wired");
        Assert.IsNotNull(setMuted, "[FullRouteTest] AudioManager.SetMuted missing — the Phase 9 mute setting is not wired");
        Assert.IsNotNull(volP, "[FullRouteTest] AudioManager.MasterVolume missing");
        Assert.IsNotNull(mutedP, "[FullRouteTest] AudioManager.Muted missing");
        float vol0 = (float)volP.GetValue(null, null);
        bool muted0 = (bool)mutedP.GetValue(null, null);
        setVol.Invoke(null, new object[] { 0.5f });
        yield return null;
        Assert.AreEqual(0.5f, (float)volP.GetValue(null, null), 0.01f,
            "[FullRouteTest] MasterVolume is not 0.5 after SetMasterVolume(0.5)");
        Assert.AreEqual(0.5f, PlayerPrefs.GetFloat("FV_MasterVolume", -1f), 0.01f,
            "[FullRouteTest] PlayerPrefs FV_MasterVolume is not 0.5 after SetMasterVolume(0.5) — the volume setting does not persist");
        setMuted.Invoke(null, new object[] { true });
        yield return null;
        Assert.IsTrue((bool)mutedP.GetValue(null, null), "[FullRouteTest] Muted is not true after SetMuted(true)");
        Assert.AreEqual(1, PlayerPrefs.GetInt("FV_Muted", -1),
            "[FullRouteTest] PlayerPrefs FV_Muted is not 1 after SetMuted(true) — the mute setting does not persist");
        setVol.Invoke(null, new object[] { vol0 });
        setMuted.Invoke(null, new object[] { muted0 });
        yield return null;
        Assert.AreEqual(vol0, (float)volP.GetValue(null, null), 0.01f,
            "[FullRouteTest] MasterVolume did not restore to " + vol0.ToString("F2") + " after the settings check");
        Assert.IsFalse((bool)mutedP.GetValue(null, null) && !muted0,
            "[FullRouteTest] Muted did not restore after the settings check");

        Component camFollow = FindComponent("CameraFollow");
        Assert.IsNotNull(camFollow, "[FullRouteTest] CameraFollow not found — cannot check the Phase 9 sensitivity setting");
        // FIXUP 5 (2026-12-05): SensitivityMultiplier is a public STATIC
        // FIELD on CameraFollow (line 120), not a property — GetProperty
        // can never find it, which is why this check failed on CI run
        // 47488662227 attempt 2 the first time it ever executed (earlier
        // runs died in the subtitle check before reaching SettingsCheck).
        // The setting itself is wired (MobileControls.ApplySensitivity
        // writes the field; CameraFollow multiplies both drag axes by
        // it). Read/write it as a static field.
        FieldInfo sensF = camFollow.GetType().GetField("SensitivityMultiplier", BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(sensF, "[FullRouteTest] CameraFollow.SensitivityMultiplier missing — the Phase 9 sensitivity setting is not wired");
        float sens0 = (float)sensF.GetValue(null);
        sensF.SetValue(null, 1.5f);
        Assert.AreEqual(1.5f, (float)sensF.GetValue(null), 0.01f,
            "[FullRouteTest] SensitivityMultiplier did not take 1.5 (read " + sensF.GetValue(null) + ")");
        sensF.SetValue(null, sens0);
        Assert.AreEqual(sens0, (float)sensF.GetValue(null), 0.01f,
            "[FullRouteTest] SensitivityMultiplier did not restore to " + sens0.ToString("F2"));

        int quality = QualitySettings.GetQualityLevel();
        float renderScale = ReadRenderScale();
        Debug.Log("[FullRouteTest] Settings: quality level=" + quality + " renderScale=" + renderScale.ToString("F2")
            + " volume restored=" + vol0.ToString("F2") + " muted restored=" + muted0 + " sensitivity restored=" + sens0.ToString("F2"));
        Assert.AreEqual(1, quality,
            "[FullRouteTest] Quality level is not 1 (Medium) at route start (was " + quality
            + ") — the shipped default must be Medium");
        Assert.AreEqual(0.8f, renderScale, 0.01f,
            "[FullRouteTest] URP renderScale is not 0.8 at route start (was " + renderScale.ToString("F2")
            + ") — the Phase 9 Medium default is renderScale 0.8");
        Debug.Log("[FullRouteTest] Settings PASS: volume/mute persist, sensitivity round-trips, Medium + renderScale 0.8");
        yield return null;
    }

    // Pause through the REAL pause-button path (MobileControls.TogglePause,
    // private — the pause button and the P key both go through it), not
    // GameManager.SetPaused directly: the pause MENU must open and close
    // with it. Time.timeScale 0 while paused, 1 after.
    private IEnumerator PauseToggleCheck(string phase)
    {
        MethodInfo togglePause = m_ui.GetType().GetMethod("TogglePause", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(togglePause,
            "[FullRouteTest] MobileControls.TogglePause missing — the pause-button path cannot be tested");
        togglePause.Invoke(m_ui, null);
        yield return null;
        Assert.IsTrue(GmBool("IsPaused"), "[FullRouteTest] IsPaused false after TogglePause (" + phase + ")");
        Assert.AreEqual(0f, Time.timeScale, 0.001f,
            "[FullRouteTest] Time.timeScale is not 0 while paused (" + phase + ", was " + Time.timeScale + ")");
        bool? menuOpen = ReadPauseMenuOpenOpt();
        if (menuOpen.HasValue)
        {
            Assert.IsTrue(menuOpen.Value,
                "[FullRouteTest] IsPauseMenuOpen is false while paused (" + phase
                + ") — the Phase 9 pause menu did not open on the pause-button path");
            Debug.Log("[FullRouteTest] Pause menu open while paused (" + phase + ")");
        }
        else
        {
            Debug.LogWarning("[FullRouteTest] MobileControls.IsPauseMenuOpen property missing (" + phase
                + ") — the Phase 9 pause-menu hook is not wired (note the mismatch)");
        }
        yield return new WaitForSecondsRealtime(1f);
        togglePause.Invoke(m_ui, null);
        yield return null;
        Assert.IsFalse(GmBool("IsPaused"), "[FullRouteTest] IsPaused still true after the second TogglePause (" + phase + ")");
        Assert.AreEqual(1f, Time.timeScale, 0.001f,
            "[FullRouteTest] Time.timeScale is not 1 after unpause (" + phase + ", was " + Time.timeScale + ")");
        bool? menuClosed = ReadPauseMenuOpenOpt();
        if (menuClosed.HasValue)
        {
            Assert.IsFalse(menuClosed.Value,
                "[FullRouteTest] IsPauseMenuOpen is still true after unpausing (" + phase + ") — the pause menu did not close");
        }
        Debug.Log("[FullRouteTest] Pause toggle PASS (" + phase + "): paused at timeScale 0, resumed at 1");
    }

    // Possession: at night the walking villagers become possessed
    // (NpcRoutine.IsPossessed flips on the first night Update) and
    // Mukhiya (idleOnly) never does.
    private IEnumerator PossessionCheck()
    {
        System.Type npcType = FindType("NpcRoutine");
        Assert.IsNotNull(npcType, "[FullRouteTest] NpcRoutine type not found — cannot check possession");
        float t0 = Time.time;
        List<string> possessed = new List<string>();
        bool mukhiyaPossessed = false;
        while (Time.time - t0 < 10f && possessed.Count == 0)
        {
            yield return null;
            possessed.Clear();
            mukhiyaPossessed = false;
            foreach (Object o in Object.FindObjectsOfType(npcType))
            {
                Component c = o as Component;
                if (c == null) continue;
                PropertyInfo p = npcType.GetProperty("IsPossessed");
                if (p == null) continue;
                bool isPoss = (bool)p.GetValue(c, null);
                if (isPoss)
                {
                    if (c.gameObject.name == "Mukhiya") mukhiyaPossessed = true;
                    else possessed.Add(c.gameObject.name);
                }
            }
        }
        Assert.IsFalse(mukhiyaPossessed,
            "[FullRouteTest] Mukhiya (idleOnly) is possessed at night — possession must never touch him");
        Assert.Greater(possessed.Count, 0,
            "[FullRouteTest] No walking villager became possessed within 10 s sim of nightfall — "
            + "NpcRoutine night possession did not fire (expected Meera / Pujari / Villager_Man)");
        Debug.Log("[FullRouteTest] Possession PASS: possessed at night: " + string.Join(", ", possessed.ToArray())
            + " (Mukhiya not possessed, as specified)");
    }

    // Pause mid-night: the monster must freeze in place (position
    // unchanged over 2 s real at timeScale 0) and move again after.
    private IEnumerator PauseFreezesMonsterCheck()
    {
        Transform mon = MonsterTransform();
        Assert.IsNotNull(mon, "[FullRouteTest] MonsterKnock.monster transform is null — cannot check the night pause");
        float t0 = Time.time;
        bool walking = false;
        while (Time.time - t0 < 15f)
        {
            yield return null;
            if (MonsterStage() == 2)
            {
                walking = true;
                break;
            }
        }
        Assert.IsTrue(walking,
            "[FullRouteTest] Monster never reached stage 2 (walking to the door) within 15 s sim after nightfall (stage="
            + MonsterStage() + ") — the knock never started");
        // FIXUP 6 (2026-12-05): re-fetch the monster transform here.
        // The HellDemon night load swaps the capsule monster for the
        // real demon ~0.6 s after nightfall (MonsterKnock replaces the
        // Transform) — the `mon` fetched above can be the destroyed
        // capsule by now, and reading .position on it throws
        // MissingReferenceException (CI run 47491942689). Re-fetching
        // reads the live MonsterKnock.monster field each time.
        mon = MonsterTransform();
        Assert.IsNotNull(mon, "[FullRouteTest] MonsterKnock.monster transform is null after the stage-2 wait — cannot check the night pause");
        Vector3 before = mon.position;
        MethodInfo togglePause = m_ui.GetType().GetMethod("TogglePause", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(togglePause, "[FullRouteTest] MobileControls.TogglePause missing — cannot check the night pause");
        togglePause.Invoke(m_ui, null);
        yield return null;
        Assert.IsTrue(GmBool("IsPaused"), "[FullRouteTest] IsPaused false after TogglePause at night");
        Assert.AreEqual(0f, Time.timeScale, 0.001f, "[FullRouteTest] Time.timeScale is not 0 while paused at night");
        yield return new WaitForSecondsRealtime(2f);
        Vector3 during = mon.position;
        Assert.AreEqual(before.x, during.x, 0.05f,
            "[FullRouteTest] Monster moved while paused at night (x " + before.x.ToString("F2") + " -> " + during.x.ToString("F2") + ")");
        Assert.AreEqual(before.z, during.z, 0.05f,
            "[FullRouteTest] Monster moved while paused at night (z " + before.z.ToString("F2") + " -> " + during.z.ToString("F2") + ")");
        togglePause.Invoke(m_ui, null);
        yield return null;
        Assert.AreEqual(1f, Time.timeScale, 0.001f, "[FullRouteTest] Time.timeScale is not 1 after unpausing at night");
        yield return new WaitForSeconds(2f);
        // FIXUP 6: re-fetch again — same HellDemon-swap hazard as above.
        mon = MonsterTransform();
        Assert.IsNotNull(mon, "[FullRouteTest] MonsterKnock.monster transform is null after unpausing — cannot check the monster moved again");
        float moved = FlatDist(before, mon.position);
        Assert.Greater(moved, 0.2f,
            "[FullRouteTest] Monster did not move again after unpausing at night (moved " + moved.ToString("F2")
            + " m in 2 s sim) — the pause did not release");
        Debug.Log("[FullRouteTest] Night pause PASS: frozen 2 s real at timeScale 0, moved "
            + moved.ToString("F2") + " m in 2 s sim after unpause");
    }

    // Knock: 3 knocks, resolve to leave/patrol, no GameOver, no damage,
    // door still locked. (MonsterAITest.KnockStillWorks standalone.)
    private IEnumerator KnockResolveCheck(object door)
    {
        Component h = RequireHealth();
        float health0 = HealthValue(h);
        float t0 = Time.time;
        int maxStage = 0;
        int knocks = -1;
        int finalStage = -1;
        FieldInfo kf = m_monster.GetType().GetField("knocksDone", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(kf, "[FullRouteTest] MonsterKnock.knocksDone field missing — cannot verify the 3-knock sequence");
        while (Time.time - t0 < 150f && finalStage < 0)
        {
            yield return new WaitForSeconds(0.5f);
            int st = MonsterStage();
            maxStage = Mathf.Max(maxStage, st);
            knocks = (int)kf.GetValue(m_monster);
            if ((st == 0 || st == 5 || st == 6) && knocks >= 3) finalStage = st;
            if (GmBool("IsOver"))
            {
                Assert.Fail("[FullRouteTest] GameOver during the locked-door knock (stage=" + st + ", knocks=" + knocks
                    + ") — the monster got in through a LOCKED door mid-route");
            }
        }
        Assert.IsTrue(finalStage >= 0,
            "[FullRouteTest] Knock sequence did not resolve within 150 s sim (stage=" + MonsterStage() + ", knocks=" + knocks
            + ", max stage seen=" + maxStage + ")");
        Assert.AreEqual(3, knocks,
            "[FullRouteTest] Knock count is not 3 at resolve (knocks=" + knocks + ")");
        Assert.IsFalse(GmBool("IsOver"), "[FullRouteTest] GameOver after the knock resolved with a locked door");
        Assert.AreEqual(health0, HealthValue(h), 0.01f,
            "[FullRouteTest] Player took damage during the locked-door knock (health " + health0 + " -> " + HealthValue(h) + ")");
        bool lockedEnd = (bool)door.GetType().GetProperty("IsLocked").GetValue(door, null);
        Assert.IsTrue(lockedEnd, "[FullRouteTest] Door is unlocked after the knock resolved — the monster must not unlock it");
        Debug.Log("[FullRouteTest] Knock PASS: 3 knocks, resolved to stage " + finalStage
            + " in " + (Time.time - t0).ToString("F1") + " s sim, no GameOver, no damage, door still locked");
    }

    // Chase + combat + stamina, live: place the player 8 m from the
    // patrolling monster on walkable ground, run — hearing (run > 5 m/s
    // within 14 m, omnidirectional) must trigger the chase, and the
    // monster (6.8 m/s vs run 6.5, stamina drain 14/s) must land one
    // 34-damage hit (100 -> 66). Stamina must have drained on the run.
    private IEnumerator ChaseAndHitCheck()
    {
        Component h = RequireHealth();
        HealthHeal(h, 100f);
        Assert.AreEqual(100f, HealthValue(h), 0.5f,
            "[FullRouteTest] Health is not 100 before the chase (was " + HealthValue(h) + ") — cannot measure the 34-damage hit");
        float t0 = Time.time;
        bool patrolling = false;
        while (Time.time - t0 < 30f)
        {
            yield return null;
            if (MonsterStage() == 6 || MonsterPatrolling())
            {
                patrolling = true;
                break;
            }
        }
        Assert.IsTrue(patrolling,
            "[FullRouteTest] Monster never reached patrol (stage 6) within 30 s sim after the knock (stage="
            + MonsterStage() + ") — cannot start the chase");
        Transform mon = MonsterTransform();
        Vector3 monPos = mon.position;
        Vector3 spot = PickChaseSpot(monPos);
        TeleportPlayer(new Vector3(spot.x, 0.5f, spot.z));
        SetPlayerStill();
        EnsureTorchOff();
        Debug.Log("[FullRouteTest] Chase setup: monster=" + monPos + " player=" + spot
            + " (flat dist " + FlatDist(monPos, spot).ToString("F1") + " m)");
        t0 = Time.time;
        bool chasing = false;
        while (Time.time - t0 < 25f && !chasing)
        {
            SetPlayerRunInput(Vector3.forward);
            yield return null;
            TreadmillShift(true);
            if (MonsterChasing() || MonsterStage() == 3) chasing = true;
        }
        Assert.IsTrue(chasing,
            "[FullRouteTest] Monster never entered chase mode within 25 s sim of the player running 8 m away — "
            + "it did not sense the running player (hearing: run 6.5 m/s within 14 m)");
        float staminaAtChase = StaminaValue();
        float h0 = HealthValue(h);
        bool hit = false;
        float hitSim = -1f;
        t0 = Time.time;
        while (Time.time - t0 < 25f && !hit)
        {
            SetPlayerRunInput(Vector3.forward);
            yield return null;
            TreadmillShift(true);
            if (HealthValue(h) < h0 - 0.5f)
            {
                hit = true;
                hitSim = Time.time - t0;
                break;
            }
            if (GmBool("IsOver"))
            {
                Assert.Fail("[FullRouteTest] GameOver during the chase before the first hit registered (health="
                    + HealthValue(h) + ") — one 34-damage hit must wound, not kill");
            }
        }
        SetPlayerRunInput(Vector3.zero);
        Assert.IsTrue(hit,
            "[FullRouteTest] Monster did not land a hit within 25 s sim of the chase (health stayed " + h0
            + ", stage=" + MonsterStage() + ", chasing=" + MonsterChasing() + ")");
        Assert.AreEqual(66f, HealthValue(h), 1f,
            "[FullRouteTest] First attack is not 34 damage: Health 100 -> " + HealthValue(h) + " (expected 66)");
        Assert.IsFalse(HealthDead(h), "[FullRouteTest] Player is DEAD after ONE 34-damage attack — that is an instant kill");
        Assert.Less(staminaAtChase, 100f,
            "[FullRouteTest] Stamina did not drain during the chase run (still " + staminaAtChase
            + ") — the run drain (14/s) did not fire");
        string lastPlayed = ReadLastPlayedFile();
        Debug.Log("[FullRouteTest] Chase+hit PASS: chased, hit at " + hitSim.ToString("F1")
            + " s sim, Health 100 -> " + HealthValue(h).ToString("F0")
            + ", stamina at chase " + staminaAtChase.ToString("F0")
            + (lastPlayed != null ? (", last audio played: " + lastPlayed) : " (no LastPlayedFile hook)"));
    }

    // Hiding: crouched + still + torch off, far from the monster and
    // every NPC home — the monster must lose the trail (4 s unsensed +
    // >15 m -> stage 7 search) and resume patrol (stage 6) with no
    // further hit.
    private IEnumerator HideAndLoseCheck()
    {
        Component h = RequireHealth();
        float healthBefore = HealthValue(h);
        Vector3 monPos = MonsterTransform().position;
        Vector3 hide = PickHidingSpot(monPos);
        TeleportPlayer(new Vector3(hide.x, 0.5f, hide.z));
        SetPlayerStill();
        SetCrouch(true);
        EnsureTorchOff();
        Debug.Log("[FullRouteTest] Hide setup: player=" + hide + " monster was at " + monPos
            + " (flat dist " + FlatDist(monPos, hide).ToString("F1") + " m), crouched + still + torch off");
        float t0 = Time.time;
        bool searched = false;
        bool patrolled = false;
        // FIXUP 10 (2026-12-05, CI run 47510405613): the window is
        // 60 s, not 30 s. The hide PASSED in 7.1 s in run 47500869698
        // but the monster never left stage 7 within 30 s in run
        // 47510405613 with identical test code — the search walk runs
        // at patrol speed (1.6 m/s), so if lastSeenPos is far (the
        // monster sensed the player at the hide spot, ~29 m away)
        // the walk alone is ~18 s plus the 3 s scan plus the 4 s
        // lose timer, and a detour around the houses can push it
        // past 30 s. 60 s gives 2x margin; it does not change the
        // game (the monster still searches at 1.6 m/s). Log the
        // stage every 5 s so a future timeout is diagnosable (stage
        // + distance to lastSeenPos) instead of a bare "never
        // resumed patrol".
        float lastLogT = -10f;
        while (Time.time - t0 < 60f && !patrolled)
        {
            yield return null;
            int st = MonsterStage();
            if (st == 7) searched = true;
            if (st == 6 && searched) patrolled = true;
            if (Time.time - lastLogT >= 5f)
            {
                lastLogT = Time.time;
                Debug.Log("[FullRouteTest] Hide wait: stage=" + st + " searched=" + searched
                    + " t=" + (Time.time - t0).ToString("F1") + " s sim");
            }
            if (GmBool("IsOver"))
            {
                Assert.Fail("[FullRouteTest] GameOver while hiding at " + hide
                    + " — the monster caught the player at the hiding spot instead of losing him");
            }
        }
        SetCrouch(false);
        Assert.IsTrue(searched,
            "[FullRouteTest] Monster never entered search (stage 7) within 60 s sim after the player hid (stage="
            + MonsterStage() + ") — it did not lose the trail");
        Assert.IsTrue(patrolled,
            "[FullRouteTest] Monster never resumed patrol (stage 6) after searching (stage=" + MonsterStage()
            + ") — the search did not resolve");
        Assert.AreEqual(healthBefore, HealthValue(h), 0.5f,
            "[FullRouteTest] Player took damage while hiding (health " + healthBefore + " -> " + HealthValue(h)
            + ") — hiding did not protect him");
        Debug.Log("[FullRouteTest] Hide PASS: search (stage 7) -> patrol (stage 6) in "
            + (Time.time - t0).ToString("F1") + " s sim, no further hit");
    }

    // ------------------------------------------------------------------
    // 2. SoakSceneRestarts
    // ------------------------------------------------------------------
    // Build Main 3 times in one run. Load time must not grow
    // run-over-run (the audit's import-leak scenario: a per-load leak
    // makes every rebuild slower), and no duplicate objects may
    // accumulate: exactly one AudioManager (DontDestroyOnLoad singleton
    // guard), one MobileCanvas, one Player, one Village, a stable
    // Village transform count, and a non-growing runtime-UI-material
    // list (MobileControls.s_createdMaterials — Phase 3 fixed the leak
    // by destroying them in OnDestroy; this proves it holds).
    [UnityTest]
    public IEnumerator SoakSceneRestarts()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        float[] loadTimes = new float[3];
        int[] villageCounts = new int[3];
        int[] audioCounts = new int[3];
        int[] canvasCounts = new int[3];
        int[] materialCounts = new int[3];
        for (int run = 0; run < 3; run++)
        {
            float t0 = Time.realtimeSinceStartup;
            yield return SceneManager.LoadSceneAsync("Main");
            yield return new WaitForSeconds(1f);
            float modelWait = 0f;
            while (GameObject.Find("ModelsLoaded") == null && modelWait < 150f)
            {
                yield return new WaitForSeconds(0.5f);
                modelWait += 0.5f;
            }
            Assert.IsNotNull(GameObject.Find("ModelsLoaded"),
                "[FullRouteTest][Soak] ModelsLoaded never appeared within 150 s on load #" + (run + 1));
            yield return new WaitForSeconds(1.5f);
            loadTimes[run] = Time.realtimeSinceStartup - t0;
            GameObject village = GameObject.Find("Village");
            Assert.IsNotNull(village, "[FullRouteTest][Soak] Village root not found on load #" + (run + 1));
            villageCounts[run] = village.GetComponentsInChildren<Transform>(true).Length - 1;
            System.Type audioType = FindType("AudioManager");
            audioCounts[run] = audioType != null ? Object.FindObjectsOfType(audioType).Length : -1;
            canvasCounts[run] = GameObject.Find("MobileCanvas") != null ? 1 : 0;
            materialCounts[run] = CountUiMaterials();
            Debug.Log("[FullRouteTest][Soak] Load #" + (run + 1) + ": " + loadTimes[run].ToString("F1")
                + "s (models " + modelWait.ToString("F1") + "s), Village transforms=" + villageCounts[run]
                + ", AudioManagers=" + audioCounts[run] + ", MobileCanvas=" + canvasCounts[run]
                + ", runtime UI materials=" + materialCounts[run]);
            Assert.AreEqual(1, audioCounts[run],
                "[FullRouteTest][Soak] AudioManager count is " + audioCounts[run] + " after load #" + (run + 1)
                + " — the DontDestroyOnLoad singleton duplicated across the reload");
            Assert.AreEqual(1, canvasCounts[run],
                "[FullRouteTest][Soak] MobileCanvas count is " + canvasCounts[run] + " after load #" + (run + 1)
                + " — the HUD duplicated (or never built) across the reload");
            Assert.IsNotNull(GameObject.Find("Player"),
                "[FullRouteTest][Soak] Player missing after load #" + (run + 1));
            Assert.Greater(villageCounts[run], 50,
                "[FullRouteTest][Soak] Village has too few objects after load #" + (run + 1) + " (" + villageCounts[run] + ")");
        }
        for (int run = 1; run < 3; run++)
        {
            Assert.LessOrEqual(loadTimes[run], loadTimes[run - 1] * 1.5f + 5f,
                "[FullRouteTest][Soak] Load time GREW run-over-run: load #" + run + " " + loadTimes[run - 1].ToString("F1")
                + "s -> load #" + (run + 1) + " " + loadTimes[run].ToString("F1")
                + "s (bar: prev * 1.5 + 5 s) — the import-leak scenario: something accumulates per rebuild");
            Assert.AreEqual(villageCounts[0], villageCounts[run],
                "[FullRouteTest][Soak] Village transform count changed across reloads (" + villageCounts[0]
                + " -> " + villageCounts[run] + ") — objects accumulated (or vanished) per rebuild");
            Assert.LessOrEqual(materialCounts[run], materialCounts[0] + 5,
                "[FullRouteTest][Soak] Runtime UI materials grew across reloads (" + materialCounts[0]
                + " -> " + materialCounts[run] + ") — the MobileControls material leak is back (Phase 3 fix regressed)");
        }
        Debug.Log("[FullRouteTest][Soak] PASS: loads " + loadTimes[0].ToString("F1") + "s / "
            + loadTimes[1].ToString("F1") + "s / " + loadTimes[2].ToString("F1")
            + "s (no growth), Village transforms stable at " + villageCounts[0]
            + ", 1 AudioManager, 1 MobileCanvas, UI materials stable at " + materialCounts[0]);
        s_sceneReady = true;
        RefreshRefs();
        ResetState();
        yield return null;
    }

    private int CountUiMaterials()
    {
        System.Type uiType = FindType("MobileControls");
        if (uiType == null) return -1;
        FieldInfo f = uiType.GetField("s_createdMaterials", BindingFlags.NonPublic | BindingFlags.Static);
        if (f == null) return -1;
        System.Collections.IList list = f.GetValue(null) as System.Collections.IList;
        if (list == null) return -1;
        return list.Count;
    }

    // ------------------------------------------------------------------
    // 3. SaveLoadAndPauseRegression
    // ------------------------------------------------------------------
    // SAVE / LOAD: there is NO save system in GameManager at HEAD
    // e647e9f2 — verified by reading the HEAD source (GameManager.cs has
    // no Save/Load method, no PlayerPrefs game-state key, only
    // Restart() which reloads the scene) and by grepping the whole HEAD
    // Scripts folder for SaveGame/LoadGame/PlayerPrefs (the only
    // PlayerPrefs use is AudioManager's volume/mute settings). This
    // test PROBES for one and logs the result, and asserts NOTHING
    // about save — inventing a save assert would be testing a feature
    // that does not exist. What IS asserted: Restart() from a PAUSED
    // game reloads unpaused, pause freezes/resumes, and pausing after
    // GameOver is refused.
    [UnityTest]
    public IEnumerator SaveLoadAndPauseRegression()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();

        // --- save/load probe (LOG ONLY, no asserts on save) -----------
        System.Type gmType = m_gm.GetType();
        List<string> saveMembers = new List<string>();
        foreach (MethodInfo m in gmType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            string n = m.Name.ToLowerInvariant();
            if ((n.Contains("save") || n.Contains("load")) && !n.Contains("loadscene")) saveMembers.Add("method " + m.Name);
        }
        foreach (PropertyInfo p in gmType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            string n = p.Name.ToLowerInvariant();
            if (n.Contains("save") || n.Contains("load")) saveMembers.Add("property " + p.Name);
        }
        foreach (FieldInfo f in gmType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            string n = f.Name.ToLowerInvariant();
            if (n.Contains("save") || n.Contains("load")) saveMembers.Add("field " + f.Name);
        }
        if (saveMembers.Count == 0)
        {
            Debug.Log("[FullRouteTest][Save] PROBE: GameManager has NO save/load member at HEAD e647e9f2 — "
                + "no SaveGame/LoadGame, no save field/property. The game has no save system; nothing is asserted about save. "
                + "Restart() (scene reload) is the only reset path, tested below.");
        }
        else
        {
            Debug.LogWarning("[FullRouteTest][Save] PROBE: GameManager HAS save/load members: "
                + string.Join(", ", saveMembers.ToArray())
                + " — the no-save-system note above is stale; this test still asserts nothing about them.");
        }
        Debug.Log("[FullRouteTest][Save] PlayerPrefs settings keys present: FV_MasterVolume="
            + PlayerPrefs.GetFloat("FV_MasterVolume", -999f) + " FV_Muted=" + PlayerPrefs.GetInt("FV_Muted", -999)
            + " FV_Quality=" + PlayerPrefs.GetInt("FV_Quality", -999) + " FV_Sensitivity="
            + PlayerPrefs.GetFloat("FV_Sensitivity", -999f) + " (-999 = key absent)");

        // --- Restart() from a PAUSED game must reload unpaused --------
        MethodInfo setPaused = m_gm.GetType().GetMethod("SetPaused");
        PropertyInfo isPausedP = m_gm.GetType().GetProperty("IsPaused");
        Assert.IsNotNull(setPaused, "[FullRouteTest][Save] GameManager.SetPaused missing — pause cannot be tested");
        Assert.IsNotNull(isPausedP, "[FullRouteTest][Save] GameManager.IsPaused missing — pause cannot be tested");
        setPaused.Invoke(m_gm, new object[] { true });
        yield return null;
        Assert.IsTrue((bool)isPausedP.GetValue(m_gm, null), "[FullRouteTest][Save] IsPaused false after SetPaused(true)");
        Assert.AreEqual(0f, Time.timeScale, 0.001f, "[FullRouteTest][Save] Time.timeScale is not 0 while paused");
        float rt0 = Time.realtimeSinceStartup;
        InvokeGm("Restart");
        float wait = 0f;
        while (GameObject.Find("ModelsLoaded") != null && wait < 5f)
        {
            yield return new WaitForSeconds(0.25f);
            wait += 0.25f;
        }
        wait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && wait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            wait += 0.5f;
        }
        Assert.IsNotNull(GameObject.Find("ModelsLoaded"),
            "[FullRouteTest][Save] ModelsLoaded never reappeared within 150 s after Restart() from pause — the restart did not reload");
        yield return new WaitForSeconds(1.5f);
        RefreshRefs();
        Assert.AreEqual(1f, Time.timeScale, 0.001f,
            "[FullRouteTest][Save] Time.timeScale is still " + Time.timeScale + " after Restart() from pause — "
            + "a paused game reloaded PAUSED (Phase 8: Restart must reset timeScale to 1)");
        Assert.IsFalse((bool)isPausedP.GetValue(m_gm, null),
            "[FullRouteTest][Save] IsPaused is still true after Restart() from pause — the reload did not clear the pause");
        Assert.IsFalse(GmBool("IsOver"), "[FullRouteTest][Save] IsOver is true after Restart() — the reload did not reset the game");
        FieldInfo gateField = m_pc.GetType().GetField("inputEnabled");
        Assert.IsNotNull(gateField, "[FullRouteTest][Save] PlayerController.inputEnabled field missing");
        Assert.IsTrue((bool)gateField.GetValue(m_pc),
            "[FullRouteTest][Save] Input gate still CLOSED after Restart() — the reloaded game never starts");
        Debug.Log("[FullRouteTest][Save] Restart-from-pause PASS: reloaded in "
            + (Time.realtimeSinceStartup - rt0).ToString("F1") + "s real, timeScale 1, not paused, not over, input open");

        // --- Pause freezes / resumes ----------------------------------
        setPaused.Invoke(m_gm, new object[] { true });
        yield return null;
        Assert.IsTrue((bool)isPausedP.GetValue(m_gm, null), "[FullRouteTest][Save] IsPaused false after SetPaused(true)");
        Assert.AreEqual(0f, Time.timeScale, 0.001f, "[FullRouteTest][Save] Time.timeScale is not 0 while paused");
        setPaused.Invoke(m_gm, new object[] { false });
        yield return null;
        Assert.IsFalse((bool)isPausedP.GetValue(m_gm, null), "[FullRouteTest][Save] IsPaused still true after SetPaused(false)");
        Assert.AreEqual(1f, Time.timeScale, 0.001f, "[FullRouteTest][Save] Time.timeScale is not 1 after unpause");

        // --- Pausing after GameOver is refused ------------------------
        InvokeGm("GameOver", new object[] { "FullRouteTest pause probe" });
        yield return null;
        Assert.IsTrue(GmBool("IsOver"), "[FullRouteTest][Save] IsOver false after GameOver() — the game did not end");
        setPaused.Invoke(m_gm, new object[] { true });
        yield return null;
        Assert.IsFalse((bool)isPausedP.GetValue(m_gm, null),
            "[FullRouteTest][Save] IsPaused became true after GameOver — SetPaused must refuse to pause once the game is over");
        Assert.AreEqual(1f, Time.timeScale, 0.001f,
            "[FullRouteTest][Save] Time.timeScale changed after GameOver — the end screen must not freeze the clock");
        Debug.Log("[FullRouteTest][Save] Pause PASS: freeze/resume work, pause-after-GameOver refused");

        // Leave a clean scene for the next test (IsOver forces a reload).
        s_sceneReady = false;
        yield return EnsureScene();
        yield return null;
    }

    // ------------------------------------------------------------------
    // 4. MultitouchInputPaths
    // ------------------------------------------------------------------
    // What CAN be tested headless: the simultaneous-input code paths —
    // joystick deflection + RUN held + CROUCH held + ACTION while moving.
    // The joystick is driven through the REAL VirtualJoystick component
    // (reflection) where its API allows it, and through the
    // PlayerController fields the joystick/buttons write (the same
    // fields MonsterAITest drives every frame). What CANNOT be tested
    // headless: real two-finger touch routing through the EventSystem /
    // StandaloneInputModule (pointer-down order, finger lift order),
    // notched-phone SafeArea, real-phone load/FPS — see NOTES.md.
    [UnityTest]
    public IEnumerator MultitouchInputPaths()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Component pc = m_pc;
        Assert.IsNotNull(pc, "[FullRouteTest][Multi] PlayerController not found");
        FieldInfo moveF = pc.GetType().GetField("moveInput");
        FieldInfo runF = pc.GetType().GetField("runHeld");
        FieldInfo crouchF = pc.GetType().GetField("crouchHeld");
        Assert.IsNotNull(moveF, "[FullRouteTest][Multi] PlayerController.moveInput field missing");
        Assert.IsNotNull(runF, "[FullRouteTest][Multi] PlayerController.runHeld field missing");
        Assert.IsNotNull(crouchF, "[FullRouteTest][Multi] PlayerController.crouchHeld field missing");
        PropertyInfo speedP = pc.GetType().GetProperty("CurrentSpeed");
        PropertyInfo staminaP = pc.GetType().GetProperty("Stamina");
        PropertyInfo crouchingP = pc.GetType().GetProperty("IsCrouching");
        Assert.IsNotNull(speedP, "[FullRouteTest][Multi] PlayerController.CurrentSpeed missing");
        Assert.IsNotNull(staminaP, "[FullRouteTest][Multi] PlayerController.Stamina missing");
        Assert.IsNotNull(crouchingP, "[FullRouteTest][Multi] PlayerController.IsCrouching missing");

        // --- Real joystick component (reflection probe) ---------------
        Component joystickComp = null;
        PropertyInfo joyValueP = null;
        GameObject joyGO = GameObject.Find("Joystick");
        System.Type vjType = FindType("VirtualJoystick");
        if (vjType != null && joyGO != null)
        {
            joystickComp = joyGO.GetComponent(vjType) as Component;
            if (joystickComp != null)
            {
                joyValueP = vjType.GetProperty("Value");
                Debug.Log("[FullRouteTest][Multi] VirtualJoystick found on Joystick (Value property "
                    + (joyValueP != null ? "present" : "MISSING") + ")");
            }
            else
            {
                Debug.LogWarning("[FullRouteTest][Multi] VirtualJoystick type exists but no such component on the Joystick GameObject");
            }
        }
        else
        {
            Debug.LogWarning("[FullRouteTest][Multi] VirtualJoystick type " + (vjType == null ? "NOT FOUND" : "found")
                + ", Joystick GameObject " + (joyGO == null ? "NOT FOUND" : "found")
                + " — the joystick-path check below rests on the PlayerController fields only");
        }
        if (joystickComp != null && joyValueP != null && joyValueP.CanWrite)
        {
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            SetPlayerStill();
            joyValueP.SetValue(joystickComp, new Vector2(0f, 1f), null);
            yield return null;
            yield return null;
            Vector2 copied = (Vector2)moveF.GetValue(pc);
            Assert.AreEqual(1f, copied.y, 0.05f,
                "[FullRouteTest][Multi] Joystick Value (0,1) did not reach PlayerController.moveInput (read " + copied
                + ") — MobileControls is not copying the joystick to the player");
            joyValueP.SetValue(joystickComp, Vector2.zero, null);
            yield return null;
            yield return null;
            Vector2 cleared = (Vector2)moveF.GetValue(pc);
            Assert.AreEqual(0f, cleared.magnitude, 0.05f,
                "[FullRouteTest][Multi] Joystick release did not clear PlayerController.moveInput (read " + cleared + ")");
            Debug.Log("[FullRouteTest][Multi] Real joystick path PASS: Value (0,1) -> moveInput (0,1) -> cleared on release");
        }
        else
        {
            Debug.LogWarning("[FullRouteTest][Multi] VirtualJoystick.Value is not settable by reflection — "
                + "the joystick-path check is skipped; the simultaneous-input checks below still run on the PlayerController fields");
        }

        // --- Joystick + RUN held: full run speed, stamina drains -----
        TeleportPlayer(new Vector3(0f, 0.5f, 10f));
        float stamina0 = (float)staminaP.GetValue(pc, null);
        float maxSpeed = 0f;
        float t0 = Time.time;
        while (Time.time - t0 < 1.5f)
        {
            // Re-apply every frame, like MonsterAITest: MobileControls
            // overwrites moveInput from the (zero) joystick each frame.
            moveF.SetValue(pc, new Vector2(0f, 1f));
            runF.SetValue(pc, true);
            yield return null;
            maxSpeed = Mathf.Max(maxSpeed, (float)speedP.GetValue(pc, null));
            TreadmillShift(false);
        }
        float stamina1 = (float)staminaP.GetValue(pc, null);
        Assert.GreaterOrEqual(maxSpeed, 6.0f,
            "[FullRouteTest][Multi] Joystick full-forward + RUN held only reached " + maxSpeed.ToString("F2")
            + " m/s (run is 6.5) — the simultaneous joystick+run path does not produce run speed");
        Assert.Less(stamina1, stamina0,
            "[FullRouteTest][Multi] Stamina did not drain while joystick+RUN held (" + stamina0 + " -> " + stamina1 + ")");
        Debug.Log("[FullRouteTest][Multi] Joystick+RUN PASS: max speed " + maxSpeed.ToString("F2")
            + " m/s, stamina " + stamina0.ToString("F0") + " -> " + stamina1.ToString("F0"));

        // --- + CROUCH held on top: crouch wins, speed collapses ------
        t0 = Time.time;
        float crouchSpeed = 99f;
        bool sawCrouching = false;
        while (Time.time - t0 < 1.0f)
        {
            moveF.SetValue(pc, new Vector2(0f, 1f));
            runF.SetValue(pc, true);
            crouchF.SetValue(pc, true);
            yield return null;
            crouchSpeed = Mathf.Min(crouchSpeed, (float)speedP.GetValue(pc, null));
            if ((bool)crouchingP.GetValue(pc, null)) sawCrouching = true;
            TreadmillShift(false);
        }
        Assert.IsTrue(sawCrouching,
            "[FullRouteTest][Multi] IsCrouching never became true with joystick + RUN + CROUCH all held — the crouch button did not register mid-run");
        Assert.LessOrEqual(crouchSpeed, 1.2f,
            "[FullRouteTest][Multi] Speed with CROUCH held on top of joystick+RUN only fell to " + crouchSpeed.ToString("F2")
            + " m/s (crouch is 0.7) — crouch does not override run");
        // Release crouch, keep joystick+RUN: run speed must come back.
        t0 = Time.time;
        float runAgain = 0f;
        while (Time.time - t0 < 1.0f)
        {
            moveF.SetValue(pc, new Vector2(0f, 1f));
            runF.SetValue(pc, true);
            crouchF.SetValue(pc, false);
            yield return null;
            runAgain = Mathf.Max(runAgain, (float)speedP.GetValue(pc, null));
            TreadmillShift(false);
        }
        Assert.GreaterOrEqual(runAgain, 4.0f,
            "[FullRouteTest][Multi] Run speed did not come back after releasing CROUCH (max " + runAgain.ToString("F2")
            + " m/s) — the crouch release did not restore run");
        Debug.Log("[FullRouteTest][Multi] Joystick+RUN+CROUCH PASS: crouch speed " + crouchSpeed.ToString("F2")
            + " m/s, run restored to " + runAgain.ToString("F2") + " m/s on release");

        // --- ACTION while the joystick is deflected -------------------
        Component pickup = PickUncollectedPickup();
        if (pickup == null)
        {
            // All four pickups were collected by an earlier test in this
            // scene — take a fresh load so the interact path is testable.
            s_sceneReady = false;
            yield return EnsureScene();
            pc = m_pc;
            moveF = pc.GetType().GetField("moveInput");
            runF = pc.GetType().GetField("runHeld");
            crouchF = pc.GetType().GetField("crouchHeld");
            pickup = PickUncollectedPickup();
        }
        Assert.IsNotNull(pickup, "[FullRouteTest][Multi] No uncollected pickup exists even after a fresh load — cannot test ACTION-while-moving");
        Vector3 pickPos = pickup.transform.position;
        Vector3 doorC = DoorCenter();
        Assert.Greater(FlatDist(pickPos, doorC), 4f,
            "[FullRouteTest][Multi] The uncollected pickup sits within 4 m of the door — ACTION would hit the door, not the pickup");
        Vector3 stand = pickPos + new Vector3(1.5f, 0f, 0f);
        TeleportPlayer(new Vector3(stand.x, 0.5f, stand.z));
        moveF.SetValue(pc, new Vector2(0f, 1f));
        runF.SetValue(pc, false);
        crouchF.SetValue(pc, false);
        yield return null;
        MethodInfo interact = pc.GetType().GetMethod("Interact");
        Assert.IsNotNull(interact, "[FullRouteTest][Multi] PlayerController.Interact missing — cannot test ACTION-while-moving");
        interact.Invoke(pc, null);
        yield return null;
        PropertyInfo collectedP = pickup.GetType().GetProperty("Collected");
        Assert.IsNotNull(collectedP, "[FullRouteTest][Multi] Pickup.Collected missing — cannot verify the ACTION-while-moving collect");
        Assert.IsTrue((bool)collectedP.GetValue(pickup, null),
            "[FullRouteTest][Multi] ACTION while the joystick was deflected did NOT collect the pickup at " + pickPos
            + " (player at " + m_player.transform.position + ") — the interact path is dead while moving");
        Debug.Log("[FullRouteTest][Multi] ACTION-while-moving PASS: pickup collected with the joystick deflected");
        moveF.SetValue(pc, Vector2.zero);
        runF.SetValue(pc, false);
        crouchF.SetValue(pc, false);
        if (joystickComp != null && joyValueP != null && joyValueP.CanWrite)
        {
            joyValueP.SetValue(joystickComp, Vector2.zero, null);
        }
        Debug.Log("[FullRouteTest][Multi] PASS - simultaneous joystick+RUN, +CROUCH override, ACTION-while-moving all work headless");
        yield return null;
    }

    private Component PickUncollectedPickup()
    {
        foreach (string pn in new string[] { "Pickup_Food", "Pickup_Water", "Pickup_Medicine", "Pickup_Battery" })
        {
            GameObject pgo = GameObject.Find(pn);
            if (pgo == null) continue;
            Component pickup = pgo.GetComponent("Pickup") as Component;
            if (pickup == null) continue;
            PropertyInfo collectedP = pickup.GetType().GetProperty("Collected");
            if (collectedP == null) continue;
            if (!(bool)collectedP.GetValue(pickup, null)) return pickup;
        }
        return null;
    }

    private Vector3 DoorCenter()
    {
        object door = GetFieldObject(m_gm, "playerDoor", "DoorController");
        return (Vector3)door.GetType().GetProperty("DoorCenter").GetValue(door, null);
    }

    // ------------------------------------------------------------------
    // 5. MeeraRetargetProbe (LOGGING ONLY — never fails the suite)
    // ------------------------------------------------------------------
    // Bounded investigation: is a humanoid retarget even possible for
    // Meera's loaded model? The Phase 9 Meera remap gate failed and was
    // reverted (WalkClipBinds: Meera's LeftUpLeg swing 0.73 deg, BELOW
    // her 2.52 deg embedded-idle ceiling — the remapped NileshWalk
    // curves, bound to Nilesh's FBX hash 803b21a9, resolve nothing on
    // her rig, hash c4fe5462). This probe only LOGS: Animator / Avatar
    // presence, embedded clips, the live leg-swing range while she
    // wanders, and (editor-only) whether the NileshWalk clip carries a
    // curve on Meera's hierarchy path. No asserts at all — a missing
    // Meera, a missing component, or an unexpected value is a log line,
    // never a failure. The finding goes in NOTES.md; the idle+bob
    // fallback stays in place unless a later run PROVES binding.
    [UnityTest]
    public IEnumerator MeeraRetargetProbe()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureSceneLenient();
        if (GameObject.Find("ModelsLoaded") == null)
        {
            Debug.LogWarning("[FullRouteTest][Meera] ModelsLoaded never appeared — probe aborted (no failure)");
            yield break;
        }
        yield return new WaitForSeconds(1.5f);
        try
        {
            LogNpcRig("Meera");
            LogNpcRig("Pujari");
            LogNpcRig("Villager_Man");
        }
        catch (System.Exception e)
        {
            // Logging-only probe: an exception in the probe itself must
            // never fail the suite — it is evidence, not a verdict.
            Debug.LogWarning("[FullRouteTest][Meera] Probe threw (logged, not a failure): " + e.GetType().Name + ": " + e.Message);
        }
        yield return MeeraLegSwingSample();
        try
        {
            LogClipPathEvidence();
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[FullRouteTest][Meera] Probe threw (logged, not a failure): " + e.GetType().Name + ": " + e.Message);
        }
        yield return null;
    }

    private void LogNpcRig(string npcName)
    {
        GameObject npc = GameObject.Find(npcName);
        if (npc == null)
        {
            Debug.LogWarning("[FullRouteTest][Meera] " + npcName + " not found in Main scene — cannot probe its rig");
            return;
        }
        Animator animator = npc.GetComponentInChildren<Animator>();
        Animation legacy = npc.GetComponentInChildren<Animation>();
        System.Type walkAnimType = FindType("NpcWalkAnimator");
        Component walkAnim = walkAnimType != null ? npc.GetComponentInChildren(walkAnimType) as Component : null;
        string line = "[FullRouteTest][Meera] " + npcName + ": Animator=" + (animator != null ? "YES" : "NO");
        if (animator != null)
        {
            Avatar av = animator.avatar;
            line += " avatar=" + (av != null ? ("YES isHuman=" + av.isHuman + " name=" + av.name) : "NULL");
            if (av != null && av.isHuman)
            {
                foreach (HumanBodyBones b in new HumanBodyBones[] { HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg, HumanBodyBones.Head })
                {
                    Transform bone = animator.GetBoneTransform(b);
                    line += " " + b + "=" + (bone != null ? "bound" : "MISSING");
                }
            }
        }
        line += " legacyAnimation=" + (legacy != null ? "YES" : "NO");
        if (legacy != null)
        {
            line += " clip=" + (legacy.clip != null ? ("'" + legacy.clip.name + "' " + legacy.clip.length.ToString("F1") + "s") : "NULL");
            int count = 0;
            foreach (AnimationState st in legacy) { count++; }
            line += " states=" + count;
        }
        line += " NpcWalkAnimator=" + (walkAnim != null ? ("YES enabled=" + (walkAnim as Behaviour).enabled) : "NO");
        if (walkAnim != null)
        {
            FieldInfo curF = walkAnim.GetType().GetField("current", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo walkF = walkAnim.GetType().GetField("hasWalk", BindingFlags.NonPublic | BindingFlags.Instance);
            if (curF != null) line += " currentClip='" + curF.GetValue(walkAnim) + "'";
            if (walkF != null) line += " hasWalk=" + walkF.GetValue(walkAnim);
        }
        // The ground truth for any future remap: Meera's REAL hierarchy
        // path to her Hips bone (what a clip's curve paths must match).
        Transform hips = FindDescendant(npc.transform, "Hips");
        line += " hipsPath=" + (hips != null ? FullPath(hips) : "NOT FOUND");
        Debug.Log(line);
    }

    private IEnumerator MeeraLegSwingSample()
    {
        GameObject meera = GameObject.Find("Meera");
        if (meera == null)
        {
            Debug.LogWarning("[FullRouteTest][Meera] Meera not found — leg-swing sample skipped");
            yield break;
        }
        Transform leg = FindDescendant(meera.transform, "LeftUpLeg");
        if (leg == null)
        {
            Debug.LogWarning("[FullRouteTest][Meera] No LeftUpLeg transform under Meera — leg-swing sample skipped "
                + "(her rig does not expose the bone name the Phase 9 gate measured)");
            yield break;
        }
        // Sample 6 s sim while she wanders (day routine, 0.8 m/s). The
        // Phase 9 gate numbers for comparison: embedded-idle ceiling
        // 2.52 deg, remapped-clip measurement 0.73 deg (NOT bound).
        float lo = float.MaxValue, hi = float.MinValue;
        Vector3 startPos = meera.transform.position;
        float maxMoved = 0f;
        float t0 = Time.time;
        while (Time.time - t0 < 6f)
        {
            yield return null;
            float x = leg.localEulerAngles.x;
            if (x > 180f) x -= 360f;
            lo = Mathf.Min(lo, x);
            hi = Mathf.Max(hi, x);
            maxMoved = Mathf.Max(maxMoved, FlatDist(startPos, meera.transform.position));
        }
        Debug.Log("[FullRouteTest][Meera] Leg-swing sample (6 s sim): LeftUpLeg localEulerAngles.x range "
            + lo.ToString("F2") + " .. " + hi.ToString("F2") + " deg (swing " + (hi - lo).ToString("F2")
            + " deg; Phase 9 gate: idle ceiling 2.52 deg, remapped clip 0.73 deg = NOT bound), "
            + "Meera moved " + maxMoved.ToString("F2") + " m during the sample");
    }

    private void LogClipPathEvidence()
    {
#if UNITY_EDITOR
        // The committed NileshWalk clip's Hips curve is bound to Nilesh's
        // hierarchy (FBX hash 803b21a9...). A Meera remap would need the
        // SAME curve on Meera's hierarchy (hash c4fe5462...). Check both.
        const string nileshHips = "Sketchfab_model/803b21a9e5ca42e2adaea3abf262f423.fbx/Object_2/RootNode/AvatarRoot/Object_5/_rootJoint/Hips_01";
        AnimationClip clip = Resources.Load<AnimationClip>("Animations/NileshWalk");
        if (clip == null)
        {
            Debug.LogWarning("[FullRouteTest][Meera] Resources/Animations/NileshWalk missing — clip-path evidence skipped");
            return;
        }
        AnimationCurve nileshCurve = UnityEditor.AnimationUtility.GetEditorCurve(
            clip, UnityEditor.EditorCurveBinding.FloatCurve(nileshHips, typeof(Transform), "m_LocalPosition.x"));
        Debug.Log("[FullRouteTest][Meera] NileshWalk Hips.x curve on Nilesh path (803b21a9): "
            + (nileshCurve != null ? "PRESENT (" + nileshCurve.keys.Length + " keys)" : "MISSING"));
        string meeraHips = nileshHips.Replace("803b21a9e5ca42e2adaea3abf262f423", "c4fe5462");
        AnimationCurve meeraCurve = UnityEditor.AnimationUtility.GetEditorCurve(
            clip, UnityEditor.EditorCurveBinding.FloatCurve(meeraHips, typeof(Transform), "m_LocalPosition.x"));
        Debug.Log("[FullRouteTest][Meera] NileshWalk Hips.x curve on hash-swapped Meera path (c4fe5462): "
            + (meeraCurve != null ? "PRESENT (unexpected — the Phase 9 gate said no curve resolves)" : "MISSING (expected — no curve resolves on her hierarchy)"));
#else
        Debug.Log("[FullRouteTest][Meera] Clip-path evidence needs the Editor; skipped in player build.");
#endif
    }

    private static Transform FindDescendant(Transform root, string namePart)
    {
        if (root == null) return null;
        if (root.name.Contains(namePart)) return root;
        foreach (Transform child in root)
        {
            Transform found = FindDescendant(child, namePart);
            if (found != null) return found;
        }
        return null;
    }

    private static string FullPath(Transform t)
    {
        string path = t.name;
        Transform p = t.parent;
        while (p != null)
        {
            path = p.name + "/" + path;
            p = p.parent;
        }
        return path;
    }

    // ==================================================================
    // Scene setup / reset (MissionTest + MonsterAITest conventions)
    // ==================================================================

    private IEnumerator LoadFreshScene()
    {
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
            "[FullRouteTest] ModelsLoaded never appeared within 150 s - the full build did not complete");
        Debug.Log("[FullRouteTest] Fresh load: waited " + modelWait + "s for models; loaded=true");
        yield return new WaitForSeconds(1.5f);
        Component cycle = FindComponent("DayNightCycle");
        if (cycle != null)
        {
            FieldInfo dayLen = cycle.GetType().GetField("dayLength");
            if (dayLen != null)
            {
                dayLen.SetValue(cycle, 10000f);
                Debug.Log("[FullRouteTest] DayNightCycle.dayLength pinned to 10000 - the route drives the clock");
            }
        }
        RefreshRefs();
        s_sceneReady = true;
        ResetState();
    }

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
        yield return LoadFreshScene();
    }

    // Lenient loader for the LOGGING-ONLY Meera probe: never asserts.
    private IEnumerator EnsureSceneLenient()
    {
        if (s_sceneReady && GameObject.Find("Player") != null && GameObject.Find("ModelsLoaded") != null)
        {
            RefreshRefsLenient();
            yield break;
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
        Debug.Log("[FullRouteTest][Meera] Lenient load: waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1.5f);
        RefreshRefsLenient();
        s_sceneReady = true;
    }

    private void RefreshRefs()
    {
        m_player = GameObject.Find("Player");
        Assert.IsNotNull(m_player, "[FullRouteTest] Player not found in Main scene");
        m_cam = Camera.main;
        Assert.IsNotNull(m_cam, "[FullRouteTest] Main Camera not found in Main scene");
        m_gm = FindComponent("GameManager");
        Assert.IsNotNull(m_gm, "[FullRouteTest] GameManager not found in Main scene");
        m_missions = (Component)GetFieldObject(m_gm, "missions", "MissionManager");
        m_dialogue = (Component)GetFieldObject(m_gm, "dialogue", "DialogueManager");
        m_torch = (Component)GetFieldObject(m_gm, "torch", "TorchController");
        m_monster = FindComponent("MonsterKnock");
        Assert.IsNotNull(m_monster, "[FullRouteTest] MonsterKnock not found in Main scene");
        m_cycle = FindComponent("DayNightCycle");
        Assert.IsNotNull(m_cycle, "[FullRouteTest] DayNightCycle not found in Main scene");
        m_pc = m_player.GetComponent("PlayerController") as Behaviour;
        Assert.IsNotNull(m_pc, "[FullRouteTest] PlayerController not found on Player");
        m_ui = FindComponent("MobileControls");
        Assert.IsNotNull(m_ui, "[FullRouteTest] MobileControls not found in Main scene");
        m_health = FindHealth();
        Assert.IsNotNull(m_health, "[FullRouteTest] HealthSystem not found — the Phase 8 health API is missing (merge mismatch)");
    }

    private void RefreshRefsLenient()
    {
        m_player = GameObject.Find("Player");
        m_cam = Camera.main;
        m_gm = FindComponent("GameManager");
        if (m_gm != null)
        {
            m_missions = (Component)GetFieldObjectLenient(m_gm, "missions");
            m_dialogue = (Component)GetFieldObjectLenient(m_gm, "dialogue");
            m_torch = (Component)GetFieldObjectLenient(m_gm, "torch");
        }
        m_monster = FindComponent("MonsterKnock");
        m_cycle = FindComponent("DayNightCycle");
        if (m_player != null) m_pc = m_player.GetComponent("PlayerController") as Behaviour;
        m_ui = FindComponent("MobileControls");
        m_health = FindHealth();
    }

    // Re-arm the scene between tests (MonsterAITest.ResetState, adapted).
    // Lenient by design: a missing private field is logged, never fatal.
    private void ResetState()
    {
        Time.timeScale = 1f;
        if (m_player != null)
        {
            m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
            SetFieldLenient(m_pc, "moveInput", Vector2.zero);
            SetFieldLenient(m_pc, "runHeld", false);
            SetFieldLenient(m_pc, "crouchHeld", false);
            SetFieldLenient(m_pc, "inputEnabled", true);
            if (m_pc != null && !m_pc.enabled) m_pc.enabled = true;
        }
        if (m_monster != null)
        {
            SetFieldLenient(m_monster, "stage", 0);
            SetFieldLenient(m_monster, "chaseMode", false);
            SetFieldLenient(m_monster, "t", 0f);
            SetFieldLenient(m_monster, "knocksDone", 0);
            SetFieldLenient(m_monster, "loseSightT", 0f);
            SetFieldLenient(m_monster, "repathT", 0f);
            SetPropLenient(m_monster, "MonsterOutside", false);
            Transform mon = MonsterTransformLenient();
            if (mon != null) mon.gameObject.SetActive(false);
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
        if (m_cycle != null)
        {
            SetFieldLenient(m_cycle, "t", 0f);
            SetFieldLenient(m_cycle, "phase", 0);
            FieldInfo bf = m_cycle.GetType().GetField("<IsNight>k__BackingField",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (bf != null) bf.SetValue(m_cycle, false);
            FieldInfo df = m_cycle.GetType().GetField("dayLength");
            if (df != null) df.SetValue(m_cycle, 10000f);
            SetFieldLenient(m_cycle, "nightFired", false);
            SetFieldLenient(m_cycle, "dawnFired", false);
            SetFieldLenient(m_cycle, "duskFired", false);
        }
        try
        {
            object door = GetFieldObjectLenient(m_gm, "playerDoor");
            if (door != null)
            {
                PropertyInfo lockedP = door.GetType().GetProperty("IsLocked");
                if (lockedP != null && (bool)lockedP.GetValue(door, null))
                {
                    Vector3 dc = (Vector3)door.GetType().GetProperty("DoorCenter").GetValue(door, null);
                    m_player.transform.position = new Vector3(dc.x + 1.0f, 0.5f, dc.z);
                    InvokeGm("ToggleLock");
                    m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[FullRouteTest] ResetState door unlock skipped: " + e.Message);
        }
        if (m_health != null) HealthHeal(m_health, 100f);
        TrySetStamina(100f);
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

    // ==================================================================
    // Driving helpers
    // ==================================================================

    private void TeleportPlayer(Vector3 pos)
    {
        m_player.transform.position = new Vector3(pos.x, 0.5f, pos.z);
    }

    private void SetPlayerStill()
    {
        SetFieldLenient(m_pc, "moveInput", Vector2.zero);
        SetFieldLenient(m_pc, "runHeld", false);
        SetFieldLenient(m_pc, "crouchHeld", false);
    }

    private void SetCrouch(bool on)
    {
        SetFieldLenient(m_pc, "crouchHeld", on);
        if (!on) SetFieldLenient(m_pc, "moveInput", Vector2.zero);
    }

    private void SetPlayerRunInput(Vector3 worldDir)
    {
        if (m_pc == null) return;
        if (worldDir == Vector3.zero)
        {
            SetFieldLenient(m_pc, "moveInput", Vector2.zero);
            SetFieldLenient(m_pc, "runHeld", false);
            return;
        }
        float yaw = 0f;
        FieldInfo camF = m_pc.GetType().GetField("playerCamera");
        if (camF != null && camF.GetValue(m_pc) is Camera cam) yaw = cam.transform.eulerAngles.y * Mathf.Deg2Rad;
        Vector3 fwd = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
        Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
        Vector3 d = worldDir.normalized;
        SetFieldLenient(m_pc, "moveInput", new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, fwd)));
        SetFieldLenient(m_pc, "runHeld", true);
    }

    private void TreadmillShift(bool shiftMonster)
    {
        if (m_player == null || m_player.transform.position.z <= 18f) return;
        Vector3 shift = new Vector3(0f, 0f, -10f);
        m_player.transform.position += shift;
        if (shiftMonster)
        {
            Transform mon = MonsterTransformLenient();
            if (mon != null && mon.gameObject.activeSelf) mon.position += shift;
        }
    }

    private void EnsureTorchOff()
    {
        if (m_torch == null) return;
        PropertyInfo isOn = m_torch.GetType().GetProperty("IsOn");
        if (isOn != null && (bool)isOn.GetValue(m_torch, null))
        {
            MethodInfo toggle = m_torch.GetType().GetMethod("Toggle");
            if (toggle != null) toggle.Invoke(m_torch, null);
        }
    }

    private void SetCycleField(string fieldName, float value)
    {
        FieldInfo f = m_cycle.GetType().GetField(fieldName);
        Assert.IsNotNull(f, "[FullRouteTest] DayNightCycle." + fieldName + " field missing — cannot drive the route clock");
        f.SetValue(m_cycle, value);
        Debug.Log("[FullRouteTest] DayNightCycle." + fieldName + " set to " + value.ToString("F1"));
    }

    private bool CycleBool(string prop)
    {
        PropertyInfo p = m_cycle.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] DayNightCycle." + prop + " property missing");
        return (bool)p.GetValue(m_cycle, null);
    }

    // Chase spot: 8 m from the monster on walkable ground (hearing is
    // omnidirectional — run > 5 m/s within 14 m — so facing does not
    // matter). Candidates in order: north, east, west, south of the
    // monster; walkability via the real VillageColliders.CanMoveTo.
    private Vector3 PickChaseSpot(Vector3 monPos)
    {
        Vector3[] candidates = new Vector3[]
        {
            new Vector3(monPos.x, 0f, monPos.z + 8f),
            new Vector3(monPos.x + 8f, 0f, monPos.z),
            new Vector3(monPos.x - 8f, 0f, monPos.z),
            new Vector3(monPos.x, 0f, monPos.z - 8f),
        };
        System.Type colType = FindType("VillageColliders");
        MethodInfo canMove = colType != null ? colType.GetMethod("CanMoveTo", BindingFlags.Public | BindingFlags.Static) : null;
        foreach (Vector3 c in candidates)
        {
            if (c.x < -21f || c.x > 21f || c.z < -21f || c.z > 21f) continue;
            if (IsInsidePlayerHouseXZ(c)) continue;
            if (canMove != null)
            {
                bool ok = (bool)canMove.Invoke(null, new object[] { c, 0.45f });
                if (!ok) continue;
            }
            return c;
        }
        return candidates[0];
    }

    // Hiding spot: the candidate farthest from the monster AND every
    // walking NPC (possessed villagers sense within 10 m), walkable.
    private Vector3 PickHidingSpot(Vector3 monPos)
    {
        // FIXUP 8 (2026-12-05, CI run 47497444962 attempt 2): the 6
        // fixed corners are all unusable — every far corner sits
        // inside or on the edge of a house (House_5, House_8, the
        // haveli, the school), so CanMoveTo rejects them, and the
        // only corner that passes CanMoveTo ((14, -14)) is 12.5 m
        // from the monster, under the 16 m filter — fixup 7's loud
        // assert fired ("no candidate is >16 m"). So the candidates
        // are now a 3 m grid over the whole village [-18, 18]^2
        // (169 points) PLUS the 6 corners: the grid finds the open
        // ground (lanes, chowk edges, field margins) that the fixed
        // corners miss. Same gates as before: CanMoveTo (0.45 m) AND
        // >16 m from the monster (the 15 m lose-trail gate + outside
        // the 14 m hearing range). Scoring maximises the distance to
        // the nearest threat — NPCs AND the monster's patrol
        // waypoints (chowk (0,0), north lane (0,10), temple approach
        // (-3.5,-8)): hiding on the patrol route would put the
        // monster within 4 m during its post-search patrol.
        System.Type colType = FindType("VillageColliders");
        MethodInfo canMove = colType != null ? colType.GetMethod("CanMoveTo", BindingFlags.Public | BindingFlags.Static) : null;
        System.Type npcType = FindType("NpcRoutine");
        List<Vector3> threatPos = new List<Vector3>();
        if (npcType != null)
        {
            foreach (Object o in Object.FindObjectsOfType(npcType))
            {
                Component c = o as Component;
                if (c != null) threatPos.Add(c.transform.position);
            }
        }
        threatPos.Add(new Vector3(0f, 0f, 0f));
        threatPos.Add(new Vector3(0f, 0f, 10f));
        threatPos.Add(new Vector3(-3.5f, 0f, -8f));
        List<Vector3> candidates = new List<Vector3>();
        for (int gx = -18; gx <= 18; gx += 3)
            for (int gz = -18; gz <= 18; gz += 3)
                candidates.Add(new Vector3(gx, 0f, gz));
        candidates.Add(new Vector3(14f, 0f, -14f));
        candidates.Add(new Vector3(-14f, 0f, -14f));
        candidates.Add(new Vector3(14f, 0f, 14f));
        candidates.Add(new Vector3(-14f, 0f, 14f));
        candidates.Add(new Vector3(-18f, 0f, 0f));
        candidates.Add(new Vector3(18f, 0f, 0f));
        Vector3 best = candidates[0];
        float bestScore = -1f;
        int tested = 0;
        foreach (Vector3 c in candidates)
        {
            if (canMove != null && !(bool)canMove.Invoke(null, new object[] { c, 0.45f })) continue;
            // FIXUP 7 (2026-12-05): the hide spot MUST be >16 m from
            // the monster (the 15 m lose-trail gate + outside the
            // 14 m hearing range). Candidates under 16 m are skipped,
            // not scored.
            float monDist = FlatDist(c, monPos);
            if (monDist <= 16f) continue;
            tested++;
            float score = monDist;
            foreach (Vector3 np in threatPos) score = Mathf.Min(score, FlatDist(c, np));
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        // FIXUP 7: no candidate is >16 m from the monster AND walkable
        // — the hide cannot be verified from this chase end state.
        // Fail loudly: hiding is untestable here, not passed.
        Assert.IsTrue(bestScore > 0f,
            "[FullRouteTest] PickHidingSpot: no grid candidate is >16 m from the monster (monster at " + monPos
            + ", " + tested + " walkable-and-far candidates tested) — the lose-trail gate (>15 m) cannot be met from this chase end state, so hiding cannot be verified");
        Debug.Log("[FullRouteTest] Hiding spot " + best + " (nearest threat " + bestScore.ToString("F1")
            + " m away, monster " + FlatDist(best, monPos).ToString("F1") + " m away, " + tested + " candidates passed the gates)");
        return best;
    }

    // Player-house test, by reflection (the test assembly cannot
    // reference GameManager directly). Falls back to a conservative
    // +/-5 m box around the house centre if the fields are missing.
    private static bool IsInsidePlayerHouseXZ(Vector3 c)
    {
        System.Type gmType = FindType("GameManager");
        if (gmType != null)
        {
            FieldInfo centerF = gmType.GetField("PlayerHouseCenter", BindingFlags.Public | BindingFlags.Static);
            FieldInfo halfF = gmType.GetField("PlayerHouseHalfExtents", BindingFlags.Public | BindingFlags.Static);
            if (centerF != null && halfF != null)
            {
                Vector3 center = (Vector3)centerF.GetValue(null);
                Vector3 half = (Vector3)halfF.GetValue(null);
                return Mathf.Abs(c.x - center.x) <= half.x && Mathf.Abs(c.z - center.z) <= half.z;
            }
        }
        return Mathf.Abs(c.x - (-9f)) <= 5f && Mathf.Abs(c.z - 6f) <= 5f;
    }

    private static float FlatDist(Vector3 a, Vector3 b)
    {
        return new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }

    // Teleport next to the NPC's LIVE position, press ACTION through
    // the real TryInteract path, and run the dialogue to its end.
    // (MissionTest.TalkToNpc, copied — the route needs the same path.)
    private IEnumerator TalkToNpc(string npcName, string missionId, bool expectChoice)
    {
        GameObject npc = GameObject.Find(npcName);
        Assert.IsNotNull(npc, "[FullRouteTest] NPC not found: " + npcName + " - cannot run the " + missionId + " mission");
        Vector3 npcPos = npc.transform.position;
        TeleportNearNpc(npcName, npcPos);
        yield return null;
        InvokeGm("TryInteract");
        yield return null;
        Assert.IsTrue(DialogueBool("IsDialogueActive"),
            "[FullRouteTest] No dialogue started with " + npcName + " (player at " + m_player.transform.position
            + ", npc at " + npcPos + ") - TryInteract did not reach the " + missionId + " dialogue");
        int advances = 0;
        if (expectChoice)
        {
            while (!DialogueBool("IsChoiceActive") && advances < 12)
            {
                InvokeDialogue("Advance");
                advances++;
                yield return null;
            }
            Assert.IsTrue(DialogueBool("IsChoiceActive"),
                "[FullRouteTest] Mukhiya dialogue never offered a choice after " + advances + " Advance calls");
            InvokeDialogueChoice(0);
            yield return null;
            int replyAdvances = 0;
            while (DialogueBool("IsDialogueActive") && replyAdvances < 12)
            {
                InvokeDialogue("Advance");
                replyAdvances++;
                yield return null;
            }
            Assert.IsFalse(DialogueBool("IsDialogueActive"),
                "[FullRouteTest] Mukhiya reply dialogue still active after " + replyAdvances + " Advance calls");
        }
        else
        {
            while (DialogueBool("IsDialogueActive") && advances < 12)
            {
                if (DialogueBool("IsChoiceActive"))
                {
                    InvokeDialogueChoice(0);
                }
                else
                {
                    InvokeDialogue("Advance");
                }
                advances++;
                yield return null;
            }
            Assert.IsFalse(DialogueBool("IsDialogueActive"),
                "[FullRouteTest] " + npcName + " dialogue still active after " + advances + " Advance calls - it never closed");
        }
        Debug.Log("[FullRouteTest] " + npcName + ": dialogue closed after " + advances + " advances");
    }

    private void TeleportNearNpc(string npcName, Vector3 npcPos)
    {
        Vector3 staticSpot = Vector3.zero;
        bool hasStatic = false;
        string spotField = npcName == "Mukhiya" ? "npcMukhiyaPos"
            : npcName == "Meera" ? "npcMeeraPos" : "npcPujariPos";
        FieldInfo spotF = m_gm.GetType().GetField(spotField);
        if (spotF != null)
        {
            staticSpot = (Vector3)spotF.GetValue(m_gm);
            hasStatic = staticSpot.sqrMagnitude > 0.01f;
        }
        Vector3 toCentre = new Vector3(-npcPos.x, 0f, -npcPos.z);
        if (toCentre.sqrMagnitude < 0.01f) toCentre = Vector3.forward;
        toCentre.Normalize();
        List<Vector3> candidates = new List<Vector3>();
        if (hasStatic)
        {
            Vector3 toStatic = new Vector3(staticSpot.x - npcPos.x, 0f, staticSpot.z - npcPos.z);
            if (toStatic.sqrMagnitude > 0.01f)
            {
                toStatic.Normalize();
                candidates.Add(npcPos + toStatic * 1.2f);
            }
        }
        candidates.Add(npcPos + toCentre * 1.5f);
        candidates.Add(npcPos + new Vector3(1.5f, 0f, 0f));
        candidates.Add(npcPos + new Vector3(-1.5f, 0f, 0f));
        candidates.Add(npcPos + new Vector3(0f, 0f, 1.5f));
        candidates.Add(npcPos + new Vector3(0f, 0f, -1.5f));

        Vector3 doorCenter = Vector3.zero;
        bool hasDoor = false;
        try
        {
            object doorObj = GetFieldObjectLenient(m_gm, "playerDoor");
            if (doorObj != null)
            {
                doorCenter = (Vector3)doorObj.GetType().GetProperty("DoorCenter").GetValue(doorObj, null);
                hasDoor = true;
            }
        }
        catch (System.Exception) { hasDoor = false; }
        List<Vector3> pickupPos = new List<Vector3>();
        foreach (string pn in new string[] { "Pickup_Food", "Pickup_Water", "Pickup_Medicine", "Pickup_Battery" })
        {
            GameObject pgo = GameObject.Find(pn);
            if (pgo != null) pickupPos.Add(pgo.transform.position);
        }

        Vector3 chosen = candidates[0];
        foreach (Vector3 c in candidates)
        {
            bool clear = true;
            if (hasDoor && FlatDist(c, doorCenter) < 2.0f) clear = false;
            foreach (Vector3 pp in pickupPos)
                if (FlatDist(c, pp) < 3.0f) clear = false;
            if (clear) { chosen = c; break; }
            chosen = c;
        }
        m_player.transform.position = new Vector3(chosen.x, 0.5f, chosen.z);
    }

    // ==================================================================
    // Reflection accessors (fail loudly, naming the member)
    // ==================================================================

    private bool MissionBool(string prop)
    {
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] MissionManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_missions, null);
    }

    private string MissionString(string prop)
    {
        if (prop == "GetEndingKind")
        {
            MethodInfo m = m_missions.GetType().GetMethod("GetEndingKind");
            Assert.IsNotNull(m, "[FullRouteTest] MissionManager.GetEndingKind method missing - the runtime contract does not match");
            object r = m.Invoke(m_missions, null);
            return r != null ? r.ToString() : null;
        }
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] MissionManager." + prop + " property missing - the runtime contract does not match");
        object v = p.GetValue(m_missions, null);
        return v != null ? v.ToString() : null;
    }

    private int MissionInt(string prop)
    {
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] MissionManager." + prop + " property missing - the runtime contract does not match");
        return (int)p.GetValue(m_missions, null);
    }

    private bool MissionComplete(string id)
    {
        MethodInfo m = m_missions.GetType().GetMethod("IsMissionComplete");
        Assert.IsNotNull(m, "[FullRouteTest] MissionManager.IsMissionComplete method missing - the runtime contract does not match");
        return (bool)m.Invoke(m_missions, new object[] { id });
    }

    private void InvokeMission(string method)
    {
        MethodInfo m = m_missions.GetType().GetMethod(method);
        Assert.IsNotNull(m, "[FullRouteTest] MissionManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_missions, null);
    }

    private bool DialogueBool(string prop)
    {
        PropertyInfo p = m_dialogue.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] DialogueManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_dialogue, null);
    }

    private void InvokeDialogue(string method)
    {
        MethodInfo m = m_dialogue.GetType().GetMethod(method);
        Assert.IsNotNull(m, "[FullRouteTest] DialogueManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_dialogue, null);
    }

    private void InvokeDialogueChoice(int index)
    {
        MethodInfo m = m_dialogue.GetType().GetMethod("Choose");
        Assert.IsNotNull(m, "[FullRouteTest] DialogueManager.Choose method missing - the runtime contract does not match");
        m.Invoke(m_dialogue, new object[] { index });
    }

    private float TorchFloat(string prop)
    {
        PropertyInfo p = m_torch.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] TorchController." + prop + " property missing - the runtime contract does not match");
        return (float)p.GetValue(m_torch, null);
    }

    private bool TorchBool(string prop)
    {
        PropertyInfo p = m_torch.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] TorchController." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_torch, null);
    }

    private void InvokeTorch(string method)
    {
        MethodInfo m = m_torch.GetType().GetMethod(method);
        Assert.IsNotNull(m, "[FullRouteTest] TorchController." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_torch, null);
    }

    private void InvokeGm(string method)
    {
        MethodInfo m = m_gm.GetType().GetMethod(method, new System.Type[0]);
        Assert.IsNotNull(m, "[FullRouteTest] GameManager." + method + "() method missing - the runtime contract does not match");
        m.Invoke(m_gm, null);
    }

    private void InvokeGm(string method, object[] args)
    {
        MethodInfo m = null;
        foreach (MethodInfo cand in m_gm.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (cand.Name == method && cand.GetParameters().Length == args.Length)
            {
                m = cand;
                break;
            }
        }
        Assert.IsNotNull(m, "[FullRouteTest] GameManager." + method + "(" + args.Length + " args) method missing - the runtime contract does not match");
        m.Invoke(m_gm, args);
    }

    private void InvokeGmShowSubtitle(string text, float duration)
    {
        MethodInfo m = m_gm.GetType().GetMethod("ShowSubtitle");
        Assert.IsNotNull(m, "[FullRouteTest] GameManager.ShowSubtitle method missing - the runtime contract does not match");
        m.Invoke(m_gm, new object[] { text, duration });
    }

    private bool GmBool(string prop)
    {
        PropertyInfo p = m_gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "[FullRouteTest] GameManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_gm, null);
    }

    private static bool GmBool(Component gm, string prop)
    {
        if (gm == null) return false;
        PropertyInfo p = gm.GetType().GetProperty(prop);
        if (p == null) return false;
        return (bool)p.GetValue(gm, null);
    }

    private int MonsterStage()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("CurrentStage");
        Assert.IsNotNull(p, "[FullRouteTest] MonsterKnock.CurrentStage property missing - the runtime contract does not match");
        return (int)p.GetValue(m_monster, null);
    }

    private bool MonsterChasing()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("IsChasing");
        Assert.IsNotNull(p, "[FullRouteTest] MonsterKnock.IsChasing property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_monster, null);
    }

    private bool MonsterPatrolling()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("IsPatrolling");
        if (p == null) return false;
        return (bool)p.GetValue(m_monster, null);
    }

    private Transform MonsterTransform()
    {
        FieldInfo f = m_monster.GetType().GetField("monster");
        Assert.IsNotNull(f, "[FullRouteTest] MonsterKnock.monster field missing - the runtime contract does not match");
        return f.GetValue(m_monster) as Transform;
    }

    private Transform MonsterTransformLenient()
    {
        if (m_monster == null) return null;
        FieldInfo f = m_monster.GetType().GetField("monster");
        if (f == null) return null;
        return f.GetValue(m_monster) as Transform;
    }

    private Component RequireHealth()
    {
        if (m_health == null) m_health = FindHealth();
        Assert.IsNotNull(m_health, "[FullRouteTest] HealthSystem not found — the Phase 8 health API is missing (merge mismatch)");
        return m_health;
    }

    private Component FindHealth()
    {
        Component h = FindComponent("HealthSystem");
        if (h != null) return h;
        if (m_player != null) return m_player.GetComponent("HealthSystem") as Component;
        return null;
    }

    private float HealthValue(Component h)
    {
        PropertyInfo p = h.GetType().GetProperty("Health");
        Assert.IsNotNull(p, "[FullRouteTest] HealthSystem.Health property missing");
        return (float)p.GetValue(h, null);
    }

    private bool HealthDead(Component h)
    {
        PropertyInfo p = h.GetType().GetProperty("IsDead");
        Assert.IsNotNull(p, "[FullRouteTest] HealthSystem.IsDead property missing");
        return (bool)p.GetValue(h, null);
    }

    private void HealthHeal(Component h, float amount)
    {
        MethodInfo m = h.GetType().GetMethod("Heal");
        Assert.IsNotNull(m, "[FullRouteTest] HealthSystem.Heal method missing");
        m.Invoke(h, new object[] { amount });
    }

    private float StaminaValue()
    {
        PropertyInfo p = m_pc.GetType().GetProperty("Stamina");
        Assert.IsNotNull(p, "[FullRouteTest] PlayerController.Stamina property missing");
        return (float)p.GetValue(m_pc, null);
    }

    private bool TrySetStamina(float value)
    {
        if (m_pc == null) return false;
        // Stamina has a private setter; set the backing field directly.
        FieldInfo bf = m_pc.GetType().GetField("<Stamina>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
        if (bf != null)
        {
            bf.SetValue(m_pc, value);
            return true;
        }
        MethodInfo add = m_pc.GetType().GetMethod("AddStamina");
        if (add != null)
        {
            float cur = StaminaValue();
            if (value > cur) add.Invoke(m_pc, new object[] { value - cur });
            return true;
        }
        return false;
    }

    // Lenient Phase 9 hook readers: -1 / null means "hook missing" and
    // the CALLER decides whether that fails (contract) or only logs.
    private int ReadSubtitleQueueCount()
    {
        if (m_ui == null) return -1;
        PropertyInfo p = m_ui.GetType().GetProperty("SubtitleQueueCount");
        if (p == null) return -1;
        return (int)p.GetValue(m_ui, null);
    }

    private float ReadTorchBatteryFrac()
    {
        if (m_ui == null) return -1f;
        PropertyInfo p = m_ui.GetType().GetProperty("TorchBatteryFrac");
        if (p == null) return -1f;
        return (float)p.GetValue(m_ui, null);
    }

    private bool? ReadPauseMenuOpenOpt()
    {
        if (m_ui == null) return null;
        PropertyInfo p = m_ui.GetType().GetProperty("IsPauseMenuOpen");
        if (p == null) return null;
        return (bool)p.GetValue(m_ui, null);
    }

    private bool ReadPauseMenuOpen()
    {
        bool? v = ReadPauseMenuOpenOpt();
        return v.HasValue && v.Value;
    }

    private float ReadRenderScale()
    {
        RenderPipelineAsset rp = QualitySettings.renderPipeline;
        if (rp == null) return -1f;
        PropertyInfo p = rp.GetType().GetProperty("renderScale");
        if (p == null) return -1f;
        return (float)p.GetValue(rp, null);
    }

    private string ReadLastPlayedFile()
    {
        System.Type audioType = FindType("AudioManager");
        if (audioType == null) return null;
        PropertyInfo p = audioType.GetProperty("LastPlayedFile", BindingFlags.Public | BindingFlags.Static);
        if (p == null) return null;
        return p.GetValue(null, null) as string;
    }

    // Private MobileControls Text field (centerText / objectiveText /
    // subtitleText). Lenient: returns "" when the field is absent.
    private string ReadUiText(string fieldName)
    {
        FieldInfo f = m_ui.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null)
        {
            Debug.LogWarning("[FullRouteTest] MobileControls." + fieldName + " field missing - cannot read the text");
            return "";
        }
        UnityEngine.UI.Text t = f.GetValue(m_ui) as UnityEngine.UI.Text;
        if (t == null) return "";
        return t.text != null ? t.text : "";
    }

    private object GetFieldObject(object owner, string fieldName, string typeName)
    {
        FieldInfo f = owner.GetType().GetField(fieldName);
        Assert.IsNotNull(f, "[FullRouteTest] " + owner.GetType().Name + "." + fieldName + " field missing - the Phase 7 wiring did not add it");
        object v = f.GetValue(owner);
        Assert.IsNotNull(v, "[FullRouteTest] " + owner.GetType().Name + "." + fieldName + " is null - the Phase 7 wiring did not assign the " + typeName);
        return v;
    }

    private object GetFieldObjectLenient(object owner, string fieldName)
    {
        if (owner == null) return null;
        FieldInfo f = owner.GetType().GetField(fieldName);
        if (f == null) return null;
        return f.GetValue(owner);
    }

    private static void SetFieldLenient(object target, string fieldName, object value)
    {
        if (target == null) return;
        FieldInfo f = target.GetType().GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null)
        {
            try { f.SetValue(target, value); } catch (System.Exception) { }
        }
    }

    private static void SetPropLenient(object target, string propName, object value)
    {
        if (target == null) return;
        PropertyInfo p = target.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (p != null && p.CanWrite)
        {
            try { p.SetValue(target, value, null); } catch (System.Exception) { }
        }
    }

    // Reflection helpers (test assembly cannot reference game classes).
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
