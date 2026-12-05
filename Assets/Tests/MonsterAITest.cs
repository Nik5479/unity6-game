using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 8 (Worker C, 2026-12-05) — Monster AI tests: chase / attack /
/// stamina / search / hiding / knock regression / pause / pickups.
///
/// Reflection ONLY (test assembly cannot reference game classes), exactly
/// like MissionTest.cs: FindType / FindComponent and property / method /
/// field reads off the live components. Public API contract (Workers A
/// and B write the runtime against the same names; HEAD 72fee810 does
/// NOT have them yet — see the mismatch notes below):
///   HealthSystem (Worker A, on Player): Health, MaxHealth (=100),
///     IsDead, TakeDamage(float, string), Heal(float). Also
///     GameManager.health.
///   PlayerController (Worker A): Stamina, MaxStamina (=100), CanRun.
///     Run drains 14/s, regen 10/s when not running, run locked below
///     30 once exhausted.
///   GameManager (Worker A): IsPaused, SetPaused(bool).
///   MonsterKnock (Worker A): CurrentStage (int), IsChasing (bool),
///     IsPatrolling (bool); chase speed 6.8 m/s; attack 34 damage,
///     1.2 s cooldown; patrol stage 6 after knock resolves; search =
///     last-seen -> patrol; hiding: crouch cuts sight 20->8 m,
///     crouch+torch-off+still -> 4 m. Public API preserved:
///     BeginNight(), SwapMonster(), kLair (-3.5,-10.5), MonsterOutside.
///
/// HEAD FALLBACKS (same-meaning privates, used when the Worker A public
/// name is missing — logged as a mismatch, never silently):
///   CurrentStage -> private int stage; IsChasing -> private bool
///     chaseMode; CanSensePlayer -> private method CanSensePlayer().
///   Patrol has NO HEAD equivalent (HEAD returns to the door, stage 2)
///     — SearchAfterLosingPlayer FAILS LOUDLY naming IsPatrolling /
///     CurrentStage when neither exists.
///   HealthSystem / Stamina / CanRun / SetPaused / IsPaused have NO HEAD
///     equivalent — the tests that need them FAIL LOUDLY naming the
///     missing member (merge mismatch, not a test bug), per the
///     MissionTest convention. Nothing here weakens a threshold to pass.
///
/// Scene discipline: every test starts with EnsureScene(), which loads
/// "Main" once per class run and REUSES it while the game is not over
/// (a GameOver forces a reload — isOver cannot be unset). ResetState()
/// re-arms the scene between tests (player inside the house, monster
/// stage 0 + hidden, door unlocked, torch off, day, timeScale 1).
/// Long waits run at Time.timeScale 2 (sim seconds, measured with
/// Time.time) — the monster / player / stamina all integrate
/// Time.deltaTime, so sim time is the honest clock here.
/// </summary>
public class MonsterAITest
{
    private static bool s_sceneReady = false;

    private GameObject m_player;
    private Component m_gm;
    private Component m_monster;
    private Behaviour m_pc;
    private Component m_torch;
    private Component m_cycle;
    private Component m_health; // null at HEAD (Worker A adds it)

    // FIXUP 2 (HidingWorks): the sight lane picked by PickSightLane()
    // for this run. RepostMonster re-posts to THIS lane, never a
    // hardcoded x — hardcoding x=2 is what failed run 47465575001.
    private float m_hidingLaneX = 2f;

    // ------------------------------------------------------------------
    // 1. ChaseCatchesRunner
    // ------------------------------------------------------------------
    // The monster starts the night at its lair; the player runs north
    // up the open north lane (x=0) from (0,10). The chase is set up with
    // an EXACT 10 m head start: when the monster reaches stage 2 (or the
    // chase triggers early from stage 1) it is teleported to 10 m south
    // of the player, then the player keeps running with a treadmill
    // (player + monster both shift 10 m south when the player hits
    // z>18, so the lane never ends and the head start is preserved).
    // WHY THIS FAILS AT 3.4 m/s: the player runs 6.5 m/s until stamina
    // empties (~7.1 s at 14/s), then can only jog 4.5 m/s. At 6.8 the
    // monster closes 0.3 m/s while the player runs, then 2.3 m/s once
    // he jogs: 10 m head start -> catch in ~10-11 s sim, inside the
    // 25 s bar with margin. At 3.4 the monster NEVER closes on a
    // running player (gap grows 3.1 m/s) and the treadmill keeps the
    // player out of reach forever — no wall to pin him against, so the
    // 25 s bar cannot be passed by a slow monster. Catch = GameOver
    // (HEAD) or a health drop (Worker A attack) — either counts.
    [UnityTest]
    public IEnumerator ChaseCatchesRunner()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Time.timeScale = 2f;
        try
        {
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            InvokeMonster("BeginNight");
            float t0 = Time.time;
            bool placed = false;
            float placedAt = -1f;
            bool chaseSeen = false;
            bool caught = false;
            float catchSim = -1f;
            // Phase A: run north until the chase is set up (cap 15 s sim).
            while (Time.time - t0 < 15f && !placed)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(true);
                int stage = MonsterStage();
                if (stage == 2 || MonsterChasing())
                {
                    Transform mon = MonsterTransform();
                    Assert.IsNotNull(mon, "MonsterKnock.monster transform is null — cannot place the monster");
                    mon.gameObject.SetActive(true);
                    Vector3 pp = m_player.transform.position;
                    mon.position = new Vector3(pp.x, mon.position.y, pp.z - 10f);
                    placed = true;
                    placedAt = Time.time;
                    Debug.Log("[MonsterAITest] Chase setup: 10 m head start, monster=" + mon.position
                        + " player=" + pp + " (stage=" + stage + ", chase already on=" + MonsterChasing() + ")");
                }
            }
            Assert.IsTrue(placed,
                "Monster never reached stage 2 (or the chase) within 15 s sim after BeginNight — BeginNight did not advance (stage="
                + MonsterStage() + "). The 10 m head start could not be set up.");
            // Phase B: keep running; the monster must catch within 25 s sim of the head start.
            while (Time.time - placedAt < 25f && !caught)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(true);
                if (MonsterChasing() || MonsterStage() == 3) chaseSeen = true;
                if (GmBool("IsOver"))
                {
                    caught = true;
                    catchSim = Time.time - placedAt;
                    break;
                }
                if (m_health != null && HealthValue(m_health) < 99.5f)
                {
                    caught = true;
                    catchSim = Time.time - placedAt;
                    break;
                }
            }
            SetPlayerRunInput(Vector3.zero);
            Assert.IsTrue(chaseSeen,
                "Monster never entered chase mode within 25 s sim of the 10 m head start — it did not sense the running player (hearing: run 6.5 m/s within 14 m)");
            Assert.IsTrue(caught,
                "FAIL: monster did not catch the runner within 25 s sim from a 10 m head start. "
                + "At the specified 6.8 m/s chase + 14/s stamina drain the catch lands in ~10-11 s sim "
                + "(0.3 m/s while the player runs, 2.3 m/s once he drops to a 4.5 m/s jog); "
                + "at the old 3.4 m/s the gap only grows 3.1 m/s and the treadmill lane never ends, "
                + "so a 3.4 m/s monster can never pass this bar. Monster stage=" + MonsterStage()
                + " chasing=" + MonsterChasing());
            Debug.Log("[MonsterAITest] ChaseCatchesRunner PASS: caught at " + catchSim.ToString("F1")
                + " s sim from a 10 m head start (gameOver=" + GmBool("IsOver")
                + (m_health != null ? (" health=" + HealthValue(m_health).ToString("F0")) : " healthSystem=n/a") + ")");
        }
        finally
        {
            Time.timeScale = 1f;
            SetPlayerRunInput(Vector3.zero);
        }
    }

    // ------------------------------------------------------------------
    // 2. AttackDamagesNotInstantKill
    // ------------------------------------------------------------------
    // Monster adjacent to a standing player at night. One attack must
    // take Health 100 -> 66 (34 damage) WITHOUT killing; three attacks
    // (1.2 s cooldown between them) must kill. A HEAD monster GameOvers
    // on contact at full health instead — that fails loudly here with
    // its own message, because it is the old instant-kill behaviour.
    [UnityTest]
    public IEnumerator AttackDamagesNotInstantKill()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Component h = RequireHealth();
        HealthHeal(h, 100f);
        Assert.AreEqual(100f, HealthValue(h), 0.5f,
            "Health is not 100 after Heal(100) (was " + HealthValue(h) + ") — cannot measure the 34-damage attack");
        Time.timeScale = 2f;
        try
        {
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            SetPlayerStill();
            InvokeMonster("BeginNight");
            float t0 = Time.time;
            bool placed = false;
            while (Time.time - t0 < 15f && !placed)
            {
                yield return null;
                if (MonsterStage() == 2 || MonsterChasing())
                {
                    Transform mon = MonsterTransform();
                    Assert.IsNotNull(mon, "MonsterKnock.monster transform is null — cannot place the monster adjacent");
                    mon.gameObject.SetActive(true);
                    Vector3 pp = m_player.transform.position;
                    mon.position = new Vector3(pp.x, mon.position.y, pp.z - 1.2f);
                    placed = true;
                    Debug.Log("[MonsterAITest] Attack setup: monster placed 1.2 m south of the player at " + mon.position);
                }
            }
            Assert.IsTrue(placed,
                "Monster never reached stage 2 (or the chase) within 15 s sim after BeginNight (stage=" + MonsterStage() + ")");

            // First hit (cap 10 s sim).
            float h0 = HealthValue(h);
            float firstDropSim = -1f;
            float hAfterFirst = -1f;
            t0 = Time.time;
            while (Time.time - t0 < 10f && firstDropSim < 0f)
            {
                yield return null;
                float hv = HealthValue(h);
                if (hv < h0 - 0.5f)
                {
                    firstDropSim = Time.time - t0;
                    hAfterFirst = hv;
                    break;
                }
                if (GmBool("IsOver"))
                {
                    Assert.Fail("Monster GameOver'd on contact at full health (Health still "
                        + hv + ") instead of dealing 34 damage — the HEAD instant-kill catch is still wired, Worker A attack is not");
                }
            }
            Assert.IsTrue(firstDropSim >= 0f,
                "No damage within 10 s sim with the monster adjacent (Health stayed " + h0 + ") — the attack never fired");
            Assert.AreEqual(66f, hAfterFirst, 1f,
                "First attack is not 34 damage: Health 100 -> " + hAfterFirst + " (expected 66)");
            Assert.IsFalse(HealthDead(h),
                "Player is DEAD after ONE 34-damage attack — that is an instant kill, not 34 damage");
            Assert.IsFalse(GmBool("IsOver"),
                "GameOver after a single attack — one hit must wound (100->66), not end the game");

            // Cooldown: no second hit within 1.0 s sim of the first (cooldown is 1.2 s).
            float hBefore = HealthValue(h);
            yield return new WaitForSeconds(1.0f);
            Assert.AreEqual(hBefore, HealthValue(h), 0.5f,
                "Second hit landed within 1.0 s sim of the first (Health " + hBefore + " -> " + HealthValue(h)
                + ") — the 1.2 s attack cooldown is not respected");

            // Death by the third hit (cap 10 s sim), counting drops + gaps.
            // All times below are absolute Time.time (sim clock) so gaps
            // between consecutive drops are exact.
            int drops = 1;
            float lastH = hAfterFirst;
            float lastDropAt = t0 + firstDropSim;
            float sim0 = Time.time;
            bool dead = false;
            while (Time.time - sim0 < 10f && !dead)
            {
                yield return null;
                float hv = HealthValue(h);
                if (hv < lastH - 0.5f)
                {
                    float gapSim = Time.time - lastDropAt;
                    Debug.Log("[MonsterAITest] Attack hit #" + (drops + 1) + ": Health " + lastH + " -> " + hv
                        + " (gap since previous hit " + gapSim.ToString("F2") + " s sim)");
                    Assert.GreaterOrEqual(gapSim, 1.0f,
                        "Hit #" + (drops + 1) + " came only " + gapSim.ToString("F2")
                        + " s sim after the previous hit — the 1.2 s attack cooldown is not respected");
                    drops++;
                    lastH = hv;
                    lastDropAt = Time.time;
                }
                if (HealthDead(h) || GmBool("IsOver")) dead = true;
            }
            Assert.IsTrue(dead,
                "Player did not die after the attack sequence (Health=" + HealthValue(h) + ", IsDead=" + HealthDead(h)
                + ", IsOver=" + GmBool("IsOver") + ", hits counted=" + drops + ") — 3 x 34 damage must kill");
            Assert.AreEqual(3, drops,
                "Death took " + drops + " hits, not 3 x 34 damage (100 -> 66 -> 32 -> 0)");
            Debug.Log("[MonsterAITest] AttackDamagesNotInstantKill PASS: 100 -> 66 -> 32 -> dead in " + drops + " hits");
        }
        finally
        {
            Time.timeScale = 1f;
        }
    }

    // ------------------------------------------------------------------
    // 3. StaminaGatesRun
    // ------------------------------------------------------------------
    // Hold run north (treadmill lane): stamina must fall ~14/s to 0 and
    // CanRun must go false; while exhausted, holding run must not exceed
    // jog speed (4.5 m/s, bar 5.0 to allow the decel tail); released to
    // a standstill, stamina must regen ~10/s and CanRun must come back
    // true at >= 30.
    [UnityTest]
    public IEnumerator StaminaGatesRun()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        RequireStamina();
        EnsureFullStamina();
        Assert.AreEqual(100f, StaminaValue(), 1f,
            "Stamina is not 100 at test start (was " + StaminaValue() + ") — cannot measure the 14/s drain");
        Time.timeScale = 2f;
        try
        {
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            float t0 = Time.time;
            bool exhausted = false;
            while (Time.time - t0 < 15f)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(false);
                if (StaminaValue() <= 0.5f)
                {
                    exhausted = true;
                    break;
                }
            }
            Assert.IsTrue(exhausted,
                "Stamina never reached 0 after 15 s sim of held run (stamina=" + StaminaValue()
                + ") — run drain is not ~14/s");
            // FIXUP 1 (test race, NOT a runtime bug — no threshold
            // changed): this loop breaks as soon as stamina reads
            // <= 0.5, but PlayerController sets runLocked only when
            // Stamina actually reaches 0 (Stamina <= 0f) in its own
            // Update — up to ~0.5 stamina (~1 frame at 14/s) BEFORE
            // the lock engages. Asserting CanRun immediately reads the
            // pre-lock frame ("CanRun is still true at 0 stamina").
            // Keep holding run until the lock flips (short timeout),
            // then assert. If the lock never engages, the loop times
            // out with CanRun still true and the assert below fails
            // exactly as before.
            t0 = Time.time;
            while (Time.time - t0 < 3f && CanRunValue())
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(false);
            }
            Assert.IsFalse(CanRunValue(),
                "CanRun is still true at 0 stamina — the run lock on exhaustion is missing");

            // Speed cap while exhausted: let the speed settle 1 s sim, then sample 1 s sim.
            t0 = Time.time;
            while (Time.time - t0 < 1.0f)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(false);
            }
            float maxSpeed = 0f;
            t0 = Time.time;
            while (Time.time - t0 < 1.0f)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(false);
                maxSpeed = Mathf.Max(maxSpeed, CurrentSpeedValue());
            }
            Assert.LessOrEqual(maxSpeed, 5.0f,
                "Exhausted player still runs at " + maxSpeed.ToString("F2")
                + " m/s while holding run (jog cap is 4.5 m/s) — run is not gated by stamina");

            // Release run, stand still: regen ~10/s.
            SetPlayerRunInput(Vector3.zero);
            float s0 = StaminaValue();
            yield return new WaitForSeconds(2.0f);
            float s2 = StaminaValue();
            Assert.GreaterOrEqual(s2 - s0, 12f,
                "Stamina regen too slow: +" + (s2 - s0).ToString("F1") + " in 2 s sim standing (expected ~20 at 10/s)");
            t0 = Time.time;
            bool unlocked = false;
            while (Time.time - t0 < 8f)
            {
                yield return null;
                if (StaminaValue() >= 30f)
                {
                    unlocked = true;
                    break;
                }
            }
            Assert.IsTrue(unlocked,
                "Stamina never reached 30 within 8 s sim of standing (stamina=" + StaminaValue() + ") — regen is not ~10/s");
            Assert.IsTrue(CanRunValue(),
                "CanRun is still false at stamina " + StaminaValue() + " (>= 30) — the run unlock is missing");
            Debug.Log("[MonsterAITest] StaminaGatesRun PASS: drained to 0 in ~7 s sim, capped at jog while exhausted, "
                + "regen to >= 30 and CanRun true again");
        }
        finally
        {
            Time.timeScale = 1f;
            SetPlayerRunInput(Vector3.zero);
        }
    }

    // ------------------------------------------------------------------
    // 4. SearchAfterLosingPlayer
    // ------------------------------------------------------------------
    // Chase the player, then teleport him to the farthest reachable
    // corner behind the houses (longest A* path from the monster, so the
    // monster cannot walk back into sensing range before the lose timer
    // fires). The monster must enter search/patrol (IsPatrolling, or
    // stage 6) — not stand still, and not return to the door (stage 2)
    // while the player is still outside.
    [UnityTest]
    public IEnumerator SearchAfterLosingPlayer()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        AssertPatrolApiPresent();
        Time.timeScale = 2f;
        try
        {
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            InvokeMonster("BeginNight");
            float t0 = Time.time;
            bool placed = false;
            while (Time.time - t0 < 15f && !placed)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(true);
                if (MonsterStage() == 2 || MonsterChasing())
                {
                    Transform mon = MonsterTransform();
                    mon.gameObject.SetActive(true);
                    Vector3 pp = m_player.transform.position;
                    mon.position = new Vector3(pp.x, mon.position.y, pp.z - 10f);
                    placed = true;
                }
            }
            Assert.IsTrue(placed,
                "Chase could not be set up within 15 s sim after BeginNight (stage=" + MonsterStage() + ")");
            // Confirm the chase is actually on before losing the player.
            t0 = Time.time;
            bool chasing = false;
            while (Time.time - t0 < 10f)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(true);
                if (MonsterChasing() || MonsterStage() == 3)
                {
                    chasing = true;
                    break;
                }
            }
            Assert.IsTrue(chasing,
                "Monster never entered chase mode after the 10 m head-start placement — cannot test losing the player");
            SetPlayerRunInput(Vector3.zero);

            Vector3 monsterPos = MonsterTransform().position;
            Vector3 hide = PickHidingSpot(monsterPos);
            TeleportPlayer(new Vector3(hide.x, 0.5f, hide.z));
            // Still, quiet, crouched, torch off — nothing for the monster to sense.
            SetCrouch(true);
            EnsureTorchOff();
            Debug.Log("[MonsterAITest] Search setup: player teleported to hiding spot " + hide
                + " (monster was at " + monsterPos + ", flat dist "
                + FlatDist(monsterPos, hide).ToString("F1") + " m)");

            float wait0 = Time.time;
            bool patrolling = false;
            bool sawDoorReturn = false;
            int lastStage = -1;
            Vector3 firstPos = MonsterTransform().position;
            Vector3 lastPos = firstPos;
            while (Time.time - wait0 < 25f && !patrolling)
            {
                yield return null;
                int st = MonsterStage();
                if (st != lastStage)
                {
                    lastStage = st;
                    Debug.Log("[MonsterAITest] Search: monster stage -> " + st + " at " + (Time.time - wait0).ToString("F1") + " s sim");
                }
                if (st == 2) sawDoorReturn = true;
                lastPos = MonsterTransform().position;
                bool apiOk, pat;
                if (TryMonsterPatrolling(out apiOk, out pat) && pat)
                {
                    patrolling = true;
                    break;
                }
                if (GmBool("IsOver"))
                {
                    Assert.Fail("GameOver during the search test — the monster caught the player at the hiding spot "
                        + hide + " instead of losing him and patrolling");
                }
            }
            float moved = FlatDist(firstPos, lastPos);
            Assert.IsTrue(patrolling,
                "Monster never entered search/patrol within 25 s sim after losing the player (last stage=" + lastStage
                + ", returned to door (stage 2)=" + sawDoorReturn + ", moved " + moved.ToString("F1")
                + " m during the wait) — expected IsPatrolling true / stage 6, not standing still or a door return while the player is outside");
            Debug.Log("[MonsterAITest] SearchAfterLosingPlayer PASS: patrol reached at "
                + (Time.time - wait0).ToString("F1") + " s sim"
                + (sawDoorReturn ? " (transited stage 2 on the way — logged, not a failure)" : "")
                + ", monster moved " + moved.ToString("F1") + " m during the wait");
        }
        finally
        {
            Time.timeScale = 1f;
            SetPlayerRunInput(Vector3.zero);
            SetCrouch(false);
        }
    }

    // ------------------------------------------------------------------
    // 5. HidingWorks
    // ------------------------------------------------------------------
    // Monster posted at (laneX,0) facing north (+z), player at (laneX,12) — 12 m.
    // Crouched + still + torch off: NOT sensed (crouch sight 8 m) — no
    // chase within 10 s. Same player standing: chased (sight 20 m).
    // FIXUP 2: the lane is PICKED, not guessed. Fixup 1 moved the lane
    // x=0 -> x=2 blaming Haystack_1 at (0.5, 12.5) — and the x=2 lane
    // fails IDENTICALLY (run 47465575001, same message, same line 596),
    // so that theory is dead as the sole cause. The handpump at (1.5, 9)
    // sits 0.5 m from the x=2 sightline and is the prime suspect — its
    // FullBounds block only needs a 0.05 m half-width for the 0.45 m
    // probes to graze it — but that is UNVERIFIED from the log, and no
    // more lanes are guessed: PickSightLane() probes every candidate
    // lane (x in {-6,-4,-2,0,2,4,6}, monster (x,0), player (x,12))
    // with the REAL VillagePathfinder.HasLineOfSight (reflection, the
    // same 0.45 m call CanSensePlayer uses) and takes the first clear
    // one, logging every lane's verdict. Hand-computed expectation:
    // x=-2 is the first clear lane (the matka kills x=-4, the player
    // house kills x=-6, Haystack_1 kills x=0, the handpump grazes x=2,
    // House_2 swallows x=4 and x=6) — but the probe, not this comment,
    // decides. If NO lane clears, the test FAILS LOUDLY naming that,
    // instead of passing the crouch half vacuously on a dead sightline
    // (which is what happened twice: x=0, then x=2).
    // 12 m / 20 m sight / 10 s are unchanged — only the lane selection
    // changed. RepostMonster re-posts to the CHOSEN lane.
    // The monster is re-posted every frame while stage 1/2 so the 12 m
    // geometry stays fixed (otherwise it walks to the door and closes
    // the distance, which would sense the player for the wrong reason).
    // Both the direct CanSensePlayer() probe (reflection) and the chase
    // state are asserted.
    [UnityTest]
    public IEnumerator HidingWorks()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        EnsureTorchOff();
        Transform mon = MonsterTransform();
        Assert.IsNotNull(mon, "MonsterKnock.monster transform is null — cannot post the monster");
        mon.gameObject.SetActive(true);
        // FIXUP 2: pick the lane by probing, never hardcode it.
        float laneX = PickSightLane();
        m_hidingLaneX = laneX;
        mon.position = new Vector3(laneX, mon.position.y, 0f);
        mon.rotation = Quaternion.Euler(0f, 0f, 0f); // forward +z, at the player
        TeleportPlayer(new Vector3(laneX, 0.5f, 12f));
        SetPlayerStill();
        SetCrouch(true);
        InvokeMonster("BeginNight");

        float t0 = Time.time;
        bool everSensed = false;
        bool? probe = null;
        while (Time.time - t0 < 10f && !everSensed)
        {
            yield return new WaitForSeconds(0.5f);
            RepostMonster(mon);
            bool? s = MonsterCanSense();
            if (s.HasValue)
            {
                probe = s.Value;
                if (s.Value) everSensed = true;
            }
            if (MonsterChasing() || MonsterStage() == 3) everSensed = true;
        }
        Assert.IsFalse(everSensed,
            "Crouched, still, torch-off player at 12 m WAS sensed within 10 s (crouch sight should be 8 m, standing sight 20 m) — hiding does not work");
        if (probe.HasValue)
        {
            Assert.IsFalse(probe.Value,
                "CanSensePlayer() is true for a crouched still torch-off player at 12 m — expected false (crouch sight 8 m)");
        }
        else
        {
            Debug.LogWarning("[MonsterAITest] HidingWorks: MonsterKnock.CanSensePlayer method missing — crouch verdict rests on chase state only (note the mismatch)");
        }

        // Same geometry, standing up: must be chased.
        SetCrouch(false);
        t0 = Time.time;
        bool chased = false;
        while (Time.time - t0 < 10f && !chased)
        {
            yield return null;
            RepostMonster(mon);
            if (MonsterChasing() || MonsterStage() == 3) chased = true;
        }
        Assert.IsTrue(chased,
            "Standing player at 12 m was NOT chased within 10 s (lane x=" + laneX.ToString("F0")
            + ") — the monster should sense a standing player at 12 m (sight 20 m)");
        Debug.Log("[MonsterAITest] HidingWorks PASS: lane x=" + laneX.ToString("F0")
            + ", crouched at 12 m not sensed in 10 s, standing at 12 m chased"
            + (probe.HasValue ? " (CanSensePlayer probe: crouched=false)" : " (no CanSensePlayer probe)"));
    }

    // ------------------------------------------------------------------
    // 6. KnockStillWorks (regression — mirrors MissionTest's lock-in path)
    // ------------------------------------------------------------------
    // Player inside the house, door locked, night runs: the knock
    // sequence must complete (3 knocks) and resolve to leave/patrol
    // with NO GameOver and NO damage. Runs at timeScale 2 (the full
    // sequence is ~41 s sim: 6 s wait + ~12 s walk + ~13 s knocks +
    // ~10 s walk back).
    [UnityTest]
    public IEnumerator KnockStillWorks()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Time.timeScale = 2f;
        try
        {
            // Lock the door from inside (MissionTest pattern: stand at
            // DoorCenter + 1 m east, ToggleLock, step back inside).
            object door = GetFieldObject(m_gm, "playerDoor", "DoorController");
            Vector3 doorCenter = (Vector3)door.GetType().GetProperty("DoorCenter").GetValue(door, null);
            TeleportPlayer(new Vector3(doorCenter.x + 1.0f, 0.5f, doorCenter.z));
            yield return null;
            yield return null;
            InvokeGm("ToggleLock");
            yield return null;
            bool locked = (bool)door.GetType().GetProperty("IsLocked").GetValue(door, null);
            Assert.IsTrue(locked,
                "Door is not locked after ToggleLock next to the door (player at " + m_player.transform.position
                + ", door centre " + doorCenter + ")");
            TeleportPlayer(new Vector3(-9f, 0.5f, 6f));
            yield return null;

            Component h = m_health; // optional: null at HEAD, present with Worker A
            float health0 = h != null ? HealthValue(h) : -1f;

            InvokeMonster("BeginNight");
            float t0 = Time.time;
            int maxStage = 0;
            int knocks = -1;
            int finalStage = -1;
            while (Time.time - t0 < 120f && finalStage < 0)
            {
                yield return new WaitForSeconds(0.5f);
                int st = MonsterStage();
                maxStage = Mathf.Max(maxStage, st);
                FieldInfo kf = m_monster.GetType().GetField("knocksDone", BindingFlags.NonPublic | BindingFlags.Instance);
                if (kf == null)
                {
                    Assert.Fail("MonsterKnock.knocksDone field missing — cannot verify the 3-knock sequence completed");
                }
                knocks = (int)kf.GetValue(m_monster);
                if ((st == 0 || st == 5 || st == 6) && knocks >= 3) finalStage = st;
                if (GmBool("IsOver"))
                {
                    Assert.Fail("GameOver during the locked-door knock test (stage=" + st + ", knocks=" + knocks
                        + ") — the monster got in through a LOCKED door");
                }
            }
            Assert.IsTrue(finalStage >= 0,
                "Knock sequence did not resolve within 120 s sim (stage=" + MonsterStage() + ", knocks=" + knocks
                + ", max stage seen=" + maxStage + ") — expected stage 0 (left) / 5 (leaving) / 6 (patrol) with 3 knocks");
            Assert.AreEqual(3, knocks,
                "Knock count is not 3 at resolve (knocks=" + knocks + ") — the 3-knock sequence did not complete");
            Assert.IsTrue(maxStage >= 4 || finalStage == 6,
                "Knock resolved without passing the resolve stage (max stage seen=" + maxStage
                + ", final=" + finalStage + ") — it never reached the locked-door resolve");
            Assert.IsFalse(GmBool("IsOver"),
                "GameOver after the knock resolved with a locked door — the locked door must keep the player safe");
            if (h != null)
            {
                Assert.AreEqual(health0, HealthValue(h), 0.01f,
                    "Player took damage during the locked-door knock (health " + health0 + " -> " + HealthValue(h)
                    + ") — no damage should occur while locked inside");
            }
            bool lockedEnd = (bool)door.GetType().GetProperty("IsLocked").GetValue(door, null);
            Assert.IsTrue(lockedEnd,
                "Door is unlocked after the knock resolved — the monster must not unlock it");
            if (finalStage != 6)
            {
                Assert.IsFalse(MonsterOutsideValue(),
                    "MonsterOutside is still true after the knock resolved (stage " + finalStage + ") — the monster should be gone");
            }
            Debug.Log("[MonsterAITest] KnockStillWorks PASS: 3 knocks, resolved to stage " + finalStage
                + " in " + (Time.time - t0).ToString("F1") + " s sim, no GameOver, no damage, door still locked");
        }
        finally
        {
            Time.timeScale = 1f;
        }
    }

    // ------------------------------------------------------------------
    // 7. PauseFreezesMonster
    // ------------------------------------------------------------------
    // Monster walking to the door (stage 2): SetPaused(true) must freeze
    // it (position unchanged over 2 s real) with Time.timeScale == 0;
    // SetPaused(false) must restore timeScale 1 and the monster must
    // move again. WaitForSecondsRealtime is used while paused — plain
    // WaitForSeconds never advances at timeScale 0.
    [UnityTest]
    public IEnumerator PauseFreezesMonster()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        MethodInfo setPaused = m_gm.GetType().GetMethod("SetPaused");
        PropertyInfo isPausedP = m_gm.GetType().GetProperty("IsPaused");
        if (setPaused == null || isPausedP == null)
        {
            Assert.Fail("GameManager.SetPaused/IsPaused missing (Worker A) — pause cannot be tested: "
                + "SetPaused " + (setPaused == null ? "MISSING" : "present")
                + ", IsPaused " + (isPausedP == null ? "MISSING" : "present"));
        }
        TeleportPlayer(new Vector3(-9f, 0.5f, 6f)); // inside, safe
        SetPlayerStill();
        InvokeMonster("BeginNight");
        float t0 = Time.realtimeSinceStartup;
        bool walking = false;
        while (Time.realtimeSinceStartup - t0 < 15f)
        {
            yield return null;
            if (MonsterStage() == 2)
            {
                walking = true;
                break;
            }
        }
        Assert.IsTrue(walking,
            "Monster never reached stage 2 (walking to the door) within 15 s after BeginNight (stage=" + MonsterStage() + ")");
        Transform mon = MonsterTransform();
        Vector3 before = mon.position;
        setPaused.Invoke(m_gm, new object[] { true });
        yield return null;
        Assert.IsTrue((bool)isPausedP.GetValue(m_gm, null),
            "IsPaused is false after SetPaused(true)");
        Assert.AreEqual(0f, Time.timeScale, 0.001f,
            "Time.timeScale is not 0 after SetPaused(true) (was " + Time.timeScale + ") — pause does not freeze time");
        yield return new WaitForSecondsRealtime(2f);
        Vector3 during = mon.position;
        Assert.AreEqual(before.x, during.x, 0.05f,
            "Monster moved while paused (x " + before.x.ToString("F2") + " -> " + during.x.ToString("F2") + ")");
        Assert.AreEqual(before.z, during.z, 0.05f,
            "Monster moved while paused (z " + before.z.ToString("F2") + " -> " + during.z.ToString("F2") + ")");
        setPaused.Invoke(m_gm, new object[] { false });
        yield return null;
        Assert.IsFalse((bool)isPausedP.GetValue(m_gm, null),
            "IsPaused is still true after SetPaused(false)");
        Assert.AreEqual(1f, Time.timeScale, 0.001f,
            "Time.timeScale is not 1 after SetPaused(false) (was " + Time.timeScale + ")");
        yield return new WaitForSeconds(2f);
        Vector3 after = mon.position;
        float moved = FlatDist(before, after);
        Assert.Greater(moved, 0.2f,
            "Monster did not move again after unpause (moved " + moved.ToString("F2") + " m in 2 s) — pause did not release");
        Debug.Log("[MonsterAITest] PauseFreezesMonster PASS: frozen 2 s real at timeScale 0, moved "
            + moved.ToString("F2") + " m in 2 s after unpause");
    }

    // ------------------------------------------------------------------
    // 8. PickupHeals
    // ------------------------------------------------------------------
    // Health 40 (after TakeDamage 60) + Khana -> 65 (+25); Dawai -> 100
    // (+50 clamped); Paani -> Stamina +40. All through the real
    // GameManager.OnPickupCollected(itemName) path.
    [UnityTest]
    public IEnumerator PickupHeals()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Component h = RequireHealth();
        RequireStamina();
        HealthHeal(h, 100f);
        Assert.AreEqual(100f, HealthValue(h), 0.5f,
            "Health is not 100 after Heal(100) (was " + HealthValue(h) + ") — cannot measure the pickup heals");
        HealthDamage(h, 60f);
        Assert.AreEqual(40f, HealthValue(h), 0.5f,
            "TakeDamage(60) did not leave Health at 40 (was " + HealthValue(h) + ")");
        InvokeGm("OnPickupCollected", new object[] { "Khana" });
        yield return null;
        Assert.AreEqual(65f, HealthValue(h), 0.5f,
            "Khana did not heal +25 (Health 40 -> " + HealthValue(h) + ", expected 65)");
        InvokeGm("OnPickupCollected", new object[] { "Dawai" });
        yield return null;
        Assert.AreEqual(100f, HealthValue(h), 0.5f,
            "Dawai did not heal +50 clamped to 100 (Health 65 -> " + HealthValue(h) + ", expected 100)");

        // Paani -> Stamina +40. Set stamina to 30 if a setter exists;
        // otherwise drain it by holding run until <= 35.
        float sBefore;
        if (TrySetStamina(30f))
        {
            sBefore = StaminaValue();
            Assert.AreEqual(30f, sBefore, 1f,
                "Stamina setter did not take (wanted 30, read " + sBefore + ") — cannot measure the +40");
        }
        else
        {
            Debug.Log("[MonsterAITest] PickupHeals: no Stamina setter — draining by holding run instead");
            TeleportPlayer(new Vector3(0f, 0.5f, 10f));
            float t0 = Time.time;
            while (Time.time - t0 < 12f && StaminaValue() > 35f)
            {
                SetPlayerRunInput(Vector3.forward);
                yield return null;
                TreadmillShift(false);
            }
            SetPlayerRunInput(Vector3.zero);
            sBefore = StaminaValue();
            Assert.LessOrEqual(sBefore, 35f,
                "Could not drain stamina to <= 35 by running (stuck at " + sBefore + ") — cannot measure the Paani +40");
        }
        InvokeGm("OnPickupCollected", new object[] { "Paani" });
        yield return null;
        float sAfter = StaminaValue();
        Assert.AreEqual(sBefore + 40f, sAfter, 5f,
            "Paani did not restore +40 stamina (" + sBefore + " -> " + sAfter + ", expected " + (sBefore + 40f) + ")");
        Assert.IsFalse(HealthDead(h),
            "Player died during the pickup test — pickups must heal, not harm");
        Debug.Log("[MonsterAITest] PickupHeals PASS: Khana 40->65, Dawai 65->100 (clamped), Paani stamina "
            + sBefore.ToString("F0") + "->" + sAfter.ToString("F0"));
    }

    // ==================================================================
    // Scene setup / reset (MissionTest conventions)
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
        Debug.Log("[MonsterAITest] Waited " + modelWait + "s for models; loaded=true");
        yield return new WaitForSeconds(1.5f);
        Component cycle = FindComponent("DayNightCycle");
        if (cycle != null)
        {
            FieldInfo dayLen = cycle.GetType().GetField("dayLength");
            if (dayLen != null)
            {
                dayLen.SetValue(cycle, 10000f);
                Debug.Log("[MonsterAITest] DayNightCycle.dayLength pinned to 10000 - tests drive the night themselves");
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
        m_monster = FindComponent("MonsterKnock");
        Assert.IsNotNull(m_monster, "MonsterKnock not found in Main scene");
        m_pc = m_player.GetComponent("PlayerController") as Behaviour;
        Assert.IsNotNull(m_pc, "PlayerController not found on Player");
        m_torch = FindComponent("TorchController");
        m_cycle = FindComponent("DayNightCycle");
        m_health = FindHealth();
        if (m_health == null)
        {
            Debug.LogWarning("[MonsterAITest] HealthSystem NOT present (Worker A API missing at HEAD) — "
                + "health-based asserts will fail loudly where they are required");
        }
    }

    // Re-arm the scene between tests. Lenient by design: a missing
    // private field is logged, never fatal here — the individual tests
    // assert strictly on the members they need.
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
            if (!m_pc.enabled) m_pc.enabled = true;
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
        }
        // Door unlocked (lenient: if it is locked, toggle it via the real path).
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
            Debug.LogWarning("[MonsterAITest] ResetState door unlock skipped: " + e.Message);
        }
        if (m_health != null) HealthHeal(m_health, 100f);
        TrySetStamina(100f);
        // NPCs back home, idle (so a previous test's wandering/possession cannot leak in).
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

    // Run due north in world space (camera-relative input, recomputed
    // from the live camera yaw every call — the camera follows the
    // player, so a fixed (0,1) input would drift off north).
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

    // Endless north lane: when the player runs past z=18, shift him
    // (and the chasing monster, when asked) 10 m south, preserving the
    // gap exactly. Called once per frame after the run input.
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

    // Hold the monster at its (laneX,0) post, facing the player, while the
    // night is in stage 1/2 — the HidingWorks geometry guard. FIXUP 2:
    // re-posts to the CHOSEN lane (m_hidingLaneX, set by PickSightLane),
    // never a hardcoded x.
    private void RepostMonster(Transform mon)
    {
        int st = MonsterStage();
        if (st == 1 || st == 2)
        {
            mon.position = new Vector3(m_hidingLaneX, mon.position.y, 0f);
            mon.rotation = Quaternion.Euler(0f, 0f, 0f);
        }
    }

    // FIXUP 2 — self-validating sight lane for HidingWorks. Probes each
    // candidate lane with the REAL VillagePathfinder.HasLineOfSight
    // (reflection, 0.45 m — the exact call MonsterKnock.CanSensePlayer
    // makes), monster at (x,0), player at (x,12). Returns the first
    // lane whose sightline is clear and logs every lane's verdict, so
    // the CI log shows which lanes are dead and why the test picked the
    // one it did. FAILS LOUDLY when no lane clears: a blocked lane can
    // never again pass the crouch half vacuously.
    private float PickSightLane()
    {
        float[] lanes = new float[] { -6f, -4f, -2f, 0f, 2f, 4f, 6f };
        foreach (float x in lanes)
        {
            bool clear = HasLineOfSight(new Vector3(x, 0.5f, 0f), new Vector3(x, 0.5f, 12f));
            Debug.Log("[MonsterAITest] Hiding lane x=" + x.ToString("F0") + " sight=" + (clear ? "CLEAR" : "BLOCKED"));
            if (clear) return x;
        }
        Assert.Fail("No clear 12 m sight lane for HidingWorks (x in {-6,-4,-2,0,2,4,6} all BLOCKED per "
            + "VillagePathfinder.HasLineOfSight 0.45 m) — the hiding test cannot be set up; see the per-lane log lines above. "
            + "A blocked lane must fail here, never pass the crouch half vacuously.");
        return 2f;
    }

    // Line of sight via VillagePathfinder.HasLineOfSight (reflection,
    // mirror of VillagerAITest.HasClearSight), same 0.45 m probe radius
    // the monster/villager senses use. FAILS LOUDLY when the check
    // itself cannot run — a lane picked on missing data would be a
    // guess, and guessing lanes is what broke this test twice.
    private bool HasLineOfSight(Vector3 from, Vector3 to)
    {
        System.Type pf = FindType("VillagePathfinder");
        Assert.IsNotNull(pf, "VillagePathfinder type not found — the sight-lane probe cannot run");
        MethodInfo m = pf.GetMethod("HasLineOfSight", BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(m, "VillagePathfinder.HasLineOfSight method missing — the sight-lane probe cannot run");
        try
        {
            return (bool)m.Invoke(null, new object[] { from, to, 0.45f });
        }
        catch (System.Exception e)
        {
            Assert.Fail("VillagePathfinder.HasLineOfSight threw: " + e.Message + " — the sight-lane probe cannot run");
            return false;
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

    // Farthest reachable hiding spot for the search test: candidates
    // ranked by A* path length from the monster (longest first), so the
    // monster cannot walk back into sensing range before the 5 s lose
    // timer fires. Every candidate must be walkable and > 15 m away.
    private Vector3 PickHidingSpot(Vector3 monsterPos)
    {
        Vector3[] candidates = new Vector3[]
        {
            new Vector3(-21f, 0f, -21f),
            new Vector3(21f, 0f, -21f),
            new Vector3(-21f, 0f, 21f),
            new Vector3(21f, 0f, 21f),
            new Vector3(-20f, 0f, 0f),
            new Vector3(20f, 0f, -16f),
            new Vector3(-16f, 0f, -20f),
        };
        Vector3 best = Vector3.zero;
        float bestLen = -1f;
        foreach (Vector3 c in candidates)
        {
            if (!CanMoveTo(c, 0.4f)) continue;
            if (FlatDist(monsterPos, c) <= 15f) continue;
            float len = PathLength(monsterPos, c);
            Debug.Log("[MonsterAITest] Hiding candidate " + c + " walkable, flat dist "
                + FlatDist(monsterPos, c).ToString("F1") + " m, A* path length "
                + (len < 0f ? "NO PATH" : len.ToString("F1") + " m"));
            if (len > bestLen)
            {
                bestLen = len;
                best = c;
            }
        }
        Assert.IsTrue(bestLen > 0f,
            "No hiding spot: none of the 7 corner candidates is walkable, > 15 m from the monster at "
            + monsterPos + ", and A*-reachable — the search test cannot be set up");
        if (bestLen < 30f)
        {
            Debug.LogWarning("[MonsterAITest] Hiding spot path is only " + bestLen.ToString("F1")
                + " m (< 30 m) — the monster may walk back into sensing range before the 5 s lose timer fires; "
                + "a failure here may be geometry, not AI");
        }
        return best;
    }

    // A* path length via VillagePathfinder.FindPath (reflection); -1 when no path.
    private float PathLength(Vector3 from, Vector3 to)
    {
        System.Type pf = FindType("VillagePathfinder");
        if (pf == null) return -1f;
        MethodInfo m = pf.GetMethod("FindPath",
            BindingFlags.Public | BindingFlags.Static);
        if (m == null) return -1f;
        var path = new List<Vector3>();
        bool ok = false;
        try
        {
            ok = (bool)m.Invoke(null, new object[] { from, to, 0.45f, path });
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[MonsterAITest] FindPath threw: " + e.Message);
            return -1f;
        }
        if (!ok || path.Count < 2) return -1f;
        float len = 0f;
        for (int i = 1; i < path.Count; i++) len += FlatDist(path[i - 1], path[i]);
        return len;
    }

    // ==================================================================
    // Monster state readers (Worker A public API first, HEAD private fallback)
    // ==================================================================

    private Transform MonsterTransform()
    {
        FieldInfo f = m_monster.GetType().GetField("monster");
        Assert.IsNotNull(f, "MonsterKnock.monster field missing - the runtime contract does not match");
        return f.GetValue(m_monster) as Transform;
    }

    private Transform MonsterTransformLenient()
    {
        if (m_monster == null) return null;
        FieldInfo f = m_monster.GetType().GetField("monster");
        return f != null ? f.GetValue(m_monster) as Transform : null;
    }

    private int MonsterStage()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("CurrentStage");
        if (p != null) return (int)p.GetValue(m_monster, null);
        FieldInfo f = m_monster.GetType().GetField("stage", BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null) return (int)f.GetValue(m_monster);
        Assert.Fail("MonsterKnock has neither CurrentStage (Worker A) nor private stage (HEAD) - cannot read monster stage");
        return -1;
    }

    private bool MonsterChasing()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("IsChasing");
        if (p != null) return (bool)p.GetValue(m_monster, null);
        FieldInfo f = m_monster.GetType().GetField("chaseMode", BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null) return (bool)f.GetValue(m_monster);
        Assert.Fail("MonsterKnock has neither IsChasing (Worker A) nor private chaseMode (HEAD) - cannot read chase state");
        return false;
    }

    // Patrol: IsPatrolling property, else stage == 6 (CurrentStage or
    // private stage). Returns false in apiPresent when NEITHER exists.
    private bool TryMonsterPatrolling(out bool apiPresent, out bool patrolling)
    {
        apiPresent = false;
        patrolling = false;
        PropertyInfo p = m_monster.GetType().GetProperty("IsPatrolling");
        if (p != null)
        {
            apiPresent = true;
            patrolling = (bool)p.GetValue(m_monster, null);
            return true;
        }
        PropertyInfo cs = m_monster.GetType().GetProperty("CurrentStage");
        if (cs != null)
        {
            apiPresent = true;
            patrolling = (int)cs.GetValue(m_monster, null) == 6;
            return true;
        }
        FieldInfo f = m_monster.GetType().GetField("stage", BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null)
        {
            apiPresent = true;
            patrolling = (int)f.GetValue(m_monster) == 6;
            return true;
        }
        return false;
    }

    private void AssertPatrolApiPresent()
    {
        bool api, pat;
        if (!TryMonsterPatrolling(out api, out pat) || !api)
        {
            Assert.Fail("MonsterKnock has no patrol state to test: IsPatrolling (Worker A) is missing and "
                + "CurrentStage / private stage cannot report stage 6 — the search->patrol behaviour cannot be verified");
        }
    }

    private bool? MonsterCanSense()
    {
        MethodInfo m = m_monster.GetType().GetMethod("CanSensePlayer",
            BindingFlags.NonPublic | BindingFlags.Instance);
        if (m == null) return null;
        return (bool)m.Invoke(m_monster, null);
    }

    private bool MonsterOutsideValue()
    {
        PropertyInfo p = m_monster.GetType().GetProperty("MonsterOutside");
        Assert.IsNotNull(p, "MonsterKnock.MonsterOutside property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_monster, null);
    }

    private void InvokeMonster(string method)
    {
        MethodInfo m = m_monster.GetType().GetMethod(method);
        Assert.IsNotNull(m, "MonsterKnock." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_monster, null);
    }

    // ==================================================================
    // Health / stamina (Worker A — no HEAD equivalent; missing = loud fail)
    // ==================================================================

    private Component FindHealth()
    {
        // GameManager.health field first (Worker A wires it there), then
        // a HealthSystem component anywhere, then one on the Player.
        if (m_gm != null)
        {
            FieldInfo hf = m_gm.GetType().GetField("health");
            if (hf != null && hf.GetValue(m_gm) is Component hc) return hc;
        }
        Component found = FindComponent("HealthSystem");
        if (found != null) return found;
        if (m_player != null) return m_player.GetComponent("HealthSystem") as Component;
        return null;
    }

    private Component RequireHealth()
    {
        if (m_health == null) m_health = FindHealth();
        if (m_health == null)
        {
            Assert.Fail("HealthSystem missing (Worker A): no GameManager.health, no HealthSystem component on the Player — "
                + "health / damage / pickup-heal behaviour cannot be tested at HEAD");
        }
        return m_health;
    }

    private float HealthValue(Component h)
    {
        PropertyInfo p = h.GetType().GetProperty("Health");
        Assert.IsNotNull(p, "HealthSystem.Health property missing - the runtime contract does not match");
        return (float)p.GetValue(h, null);
    }

    private bool HealthDead(Component h)
    {
        PropertyInfo p = h.GetType().GetProperty("IsDead");
        Assert.IsNotNull(p, "HealthSystem.IsDead property missing - the runtime contract does not match");
        return (bool)p.GetValue(h, null);
    }

    private void HealthDamage(Component h, float amount)
    {
        MethodInfo two = null, one = null;
        foreach (MethodInfo m in h.GetType().GetMethods())
        {
            if (m.Name != "TakeDamage") continue;
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == 2 && ps[0].ParameterType == typeof(float) && ps[1].ParameterType == typeof(string)) two = m;
            if (ps.Length == 1 && ps[0].ParameterType == typeof(float)) one = m;
        }
        if (two != null) two.Invoke(h, new object[] { amount, "test" });
        else if (one != null) one.Invoke(h, new object[] { amount });
        else Assert.Fail("HealthSystem.TakeDamage(float, string) / TakeDamage(float) missing - the runtime contract does not match");
    }

    private void HealthHeal(Component h, float amount)
    {
        MethodInfo m = h.GetType().GetMethod("Heal");
        Assert.IsNotNull(m, "HealthSystem.Heal(float) method missing - the runtime contract does not match");
        m.Invoke(h, new object[] { amount });
    }

    private void RequireStamina()
    {
        if (m_pc.GetType().GetProperty("Stamina") == null
            || m_pc.GetType().GetProperty("MaxStamina") == null
            || m_pc.GetType().GetProperty("CanRun") == null)
        {
            Assert.Fail("PlayerController.Stamina / MaxStamina / CanRun missing (Worker A) — stamina cannot be tested at HEAD: "
                + "Stamina " + (m_pc.GetType().GetProperty("Stamina") == null ? "MISSING" : "present")
                + ", MaxStamina " + (m_pc.GetType().GetProperty("MaxStamina") == null ? "MISSING" : "present")
                + ", CanRun " + (m_pc.GetType().GetProperty("CanRun") == null ? "MISSING" : "present"));
        }
    }

    private float StaminaValue()
    {
        PropertyInfo p = m_pc.GetType().GetProperty("Stamina");
        Assert.IsNotNull(p, "PlayerController.Stamina property missing - the runtime contract does not match");
        return (float)p.GetValue(m_pc, null);
    }

    private bool CanRunValue()
    {
        PropertyInfo p = m_pc.GetType().GetProperty("CanRun");
        Assert.IsNotNull(p, "PlayerController.CanRun property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_pc, null);
    }

    private float CurrentSpeedValue()
    {
        PropertyInfo p = m_pc.GetType().GetProperty("CurrentSpeed");
        Assert.IsNotNull(p, "PlayerController.CurrentSpeed property missing - the runtime contract does not match");
        return (float)p.GetValue(m_pc, null);
    }

    // Set stamina by any route the runtime offers (property setter,
    // backing field, plain field). False when none exists (caller drains
    // by running instead). Never asserts — it is a setup convenience.
    private bool TrySetStamina(float value)
    {
        if (m_pc == null) return false;
        PropertyInfo p = m_pc.GetType().GetProperty("Stamina");
        if (p != null)
        {
            MethodInfo setter = p.GetSetMethod(true);
            if (setter != null)
            {
                try
                {
                    setter.Invoke(m_pc, new object[] { value });
                    return Mathf.Abs(StaminaValue() - value) < 1f;
                }
                catch (System.Exception) { return false; }
            }
        }
        foreach (string fname in new string[] { "stamina", "<Stamina>k__BackingField" })
        {
            FieldInfo f = m_pc.GetType().GetField(fname, BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null)
            {
                try
                {
                    f.SetValue(m_pc, value);
                    return Mathf.Abs(StaminaValue() - value) < 1f;
                }
                catch (System.Exception) { return false; }
            }
        }
        return false;
    }

    private void EnsureFullStamina()
    {
        if (m_pc == null || m_pc.GetType().GetProperty("Stamina") == null) return;
        if (StaminaValue() >= 99f) return;
        if (TrySetStamina(100f)) return;
        // No setter: regen by standing still is the only route; the
        // caller asserts the 100 bar, so a failure here names it.
        Debug.LogWarning("[MonsterAITest] Stamina below 100 (" + StaminaValue()
            + ") and no setter — standing still to regen (10/s)");
    }

    // ==================================================================
    // GameManager / collision / generic reflection helpers
    // ==================================================================

    private bool GmBool(string prop)
    {
        PropertyInfo p = m_gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "GameManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_gm, null);
    }

    private bool GmBool(Component gm, string prop)
    {
        PropertyInfo p = gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "GameManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(gm, null);
    }

    private void InvokeGm(string method)
    {
        MethodInfo m = m_gm.GetType().GetMethod(method);
        Assert.IsNotNull(m, "GameManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_gm, null);
    }

    private void InvokeGm(string method, object[] args)
    {
        MethodInfo m = m_gm.GetType().GetMethod(method);
        Assert.IsNotNull(m, "GameManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_gm, args);
    }

    private bool CanMoveTo(Vector3 pos, float radius)
    {
        System.Type t = FindType("VillageColliders");
        Assert.IsNotNull(t, "VillageColliders type not found - the runtime contract does not match");
        MethodInfo m = t.GetMethod("CanMoveTo", BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(m, "VillageColliders.CanMoveTo method missing - the runtime contract does not match");
        return (bool)m.Invoke(null, new object[] { pos, radius });
    }

    private static float FlatDist(Vector3 a, Vector3 b)
    {
        return new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }

    private object GetFieldObject(object owner, string fieldName, string typeName)
    {
        FieldInfo f = owner.GetType().GetField(fieldName);
        Assert.IsNotNull(f, owner.GetType().Name + "." + fieldName + " field missing - the wiring did not add it");
        object v = f.GetValue(owner);
        Assert.IsNotNull(v, owner.GetType().Name + "." + fieldName + " is null - the wiring did not assign the " + typeName);
        return v;
    }

    private object GetFieldObjectLenient(object owner, string fieldName)
    {
        if (owner == null) return null;
        FieldInfo f = owner.GetType().GetField(fieldName);
        return f != null ? f.GetValue(owner) : null;
    }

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
            Debug.LogWarning("[MonsterAITest] SetField " + fieldName + " failed: " + e.Message);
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
            Debug.LogWarning("[MonsterAITest] SetProp " + propName + " failed: " + e.Message);
            return false;
        }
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
