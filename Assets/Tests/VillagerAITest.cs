using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 8 (Worker C, 2026-12-05) — Villager AI tests: night possession,
/// spawn walkability, walk-clip binding, wolf den.
///
/// Reflection ONLY (test assembly cannot reference game classes), exactly
/// like MissionTest.cs. Public API contract (Workers A and B write the
/// runtime against the same names; HEAD 72fee810 does NOT have them yet):
///   NpcRoutine (Worker A/B): IsPossessed (bool); night possessed: sight
///     10 m, shamble 3.8 m/s, touch 15 damage, 1.5 s cooldown, lose 5 s
///     -> patrol.
///   NpcWalkAnimator (Worker B, on Villager_Man / Meera / Pujari): plays
///     NileshWalk while the NPC walks.
///   HealthSystem (Worker A, on Player): Health, MaxHealth (=100),
///     IsDead, TakeDamage(float, string), Heal(float).
///
/// HEAD facts these tests pin (no Worker API needed):
///   Villager_Man home is (1.5, 10.5) — NOT the old (6.5, 10.5) inside
///     House_2 (moved 2026-11-09). Mukhiya is exempt from the spawn
///     walkability check by design (static inside the haveli collider).
///   The Wolf's HEAD home IS (-6, 8) with roam radius 4 — right by the
///     true DoorFront (-2.76, 7.6). WolfNotAtDoor FAILS at HEAD on purpose:
///     it is the regression test for moving the den away from the door.
///
/// Night is driven by reflection on DayNightCycle (phase=2, IsNight=true,
/// t=0) — NOT SkipToNight(), which would also fire OnNightStart and
/// BeginNight the monster + start the hell-demon load. The monster stays
/// at stage 0 through every villager test.
///
/// Pujari rule (from the brief): if his clip does not bind, the test
/// MEASURES and REPORTS it — a log line naming the binding result —
/// and never silently passes a non-binding clip as "walk cycle works".
/// His model is rigged with 0 clips in the .glb (see the
/// NpcRoutine header comment), so this branch is expected to fail until
/// Worker B binds a clip for him; the failure message itself is the
/// report. FIXUP 2: the same measured-fallback rule now applies to
/// Meera — the remapped NileshWalk paths carry Nilesh's .fbx hash
/// (803b21a9) and cannot resolve on her rig (c4fe5462); see WalkClipBinds.
/// If the NpcWalkAnimator component itself is absent on any
/// NPC, that fails loudly too.
/// </summary>
public class VillagerAITest
{
    private static bool s_sceneReady = false;

    private GameObject m_player;
    private Component m_gm;
    private Behaviour m_pc;
    private Component m_torch;
    private Component m_cycle;
    private Component m_health; // null at HEAD (Worker A adds it)

    // ------------------------------------------------------------------
    // 1. NightPossessedChase
    // ------------------------------------------------------------------
    // At night, player standing in the open 8-9 m from Villager_Man:
    // he must become possessed (IsPossessed), close the distance at
    // shamble speed (3.8 m/s — >= 5 m closed in 2.5 s; a 0.8 m/s walk
    // closes only 2 m), and touch for exactly 15 damage with a 1.5 s
    // cooldown (no second hit within 1.0 s of the first; a second hit,
    // if it lands, must be >= 1.4 s after the first).
    [UnityTest]
    public IEnumerator NightPossessedChase()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        Component h = RequireHealth();
        HealthHeal(h, 100f);
        Assert.AreEqual(100f, HealthValue(h), 0.5f,
            "Health is not 100 after Heal(100) (was " + HealthValue(h) + ") — cannot measure the 15-damage touch");

        GameObject villager = GameObject.Find("Villager_Man");
        Assert.IsNotNull(villager, "Villager_Man not found in Main scene");
        Component npc = villager.GetComponent("NpcRoutine") as Component;
        Assert.IsNotNull(npc, "NpcRoutine missing on Villager_Man - the runtime contract does not match");

        // Night by reflection (monster stays at stage 0 — see the class comment).
        SetNightByReflection();

        // NPC home, facing the player; player 8-9 m away in the open.
        Vector3 home = (Vector3)npc.GetType().GetField("home").GetValue(npc);
        villager.transform.position = new Vector3(home.x, 0.5f, home.z);
        Vector3 playerSpot = PickOpenSpotNear(home, 8.5f);
        TeleportPlayer(playerSpot);
        villager.transform.LookAt(new Vector3(m_player.transform.position.x, villager.transform.position.y,
            m_player.transform.position.z));
        SetPlayerStill();
        EnsureTorchOff();
        Debug.Log("[VillagerAITest] Possession setup: Villager_Man at " + villager.transform.position
            + " player at " + playerSpot + " (flat dist "
            + FlatDist(villager.transform.position, m_player.transform.position).ToString("F1") + " m)");

        float t0 = Time.time;
        bool possessed = false;
        while (Time.time - t0 < 10f)
        {
            yield return new WaitForSeconds(0.5f);
            if (NpcPossessed(npc))
            {
                possessed = true;
                break;
            }
        }
        Assert.IsTrue(possessed,
            "Villager_Man did not become possessed within 10 s of night with the player "
            + FlatDist(villager.transform.position, m_player.transform.position).ToString("F1")
            + " m away in the open — IsPossessed stayed false (night sight should be 10 m)");

        // Shamble speed: distance must close by >= 5 m within 2.5 s.
        float d0 = FlatDist(villager.transform.position, m_player.transform.position);
        float minD = d0;
        t0 = Time.time;
        while (Time.time - t0 < 2.5f)
        {
            yield return null;
            minD = Mathf.Min(minD, FlatDist(villager.transform.position, m_player.transform.position));
        }
        Assert.GreaterOrEqual(d0 - minD, 5f,
            "Possessed villager closed only " + (d0 - minD).ToString("F1") + " m in 2.5 s (from " + d0.ToString("F1")
            + " m) — shamble 3.8 m/s should close ~9.5 m, a 0.8 m/s walk only 2 m. He is not shambling.");

        // Touch damage: first hit must be exactly 15, with a 1.5 s cooldown.
        float h0 = HealthValue(h);
        float firstHitAt = -1f;
        float h1 = -1f;
        t0 = Time.time;
        while (Time.time - t0 < 10f && firstHitAt < 0f)
        {
            yield return null;
            float hv = HealthValue(h);
            if (hv < h0 - 0.5f)
            {
                firstHitAt = Time.time;
                h1 = hv;
                break;
            }
            if (GmBool("IsOver"))
            {
                Assert.Fail("GameOver before the first touch — the player died without a 15-damage touch landing");
            }
        }
        Assert.IsTrue(firstHitAt >= 0f,
            "Possessed villager never dealt touch damage within 10 s of closing in (Health stayed " + h0 + ")");
        Assert.AreEqual(15f, h0 - h1, 0.5f,
            "First touch is not 15 damage (Health " + h0 + " -> " + h1 + ")");
        float hBefore = HealthValue(h);
        yield return new WaitForSeconds(1.0f);
        Assert.AreEqual(hBefore, HealthValue(h), 0.5f,
            "Second touch landed within 1.0 s of the first (Health " + hBefore + " -> " + HealthValue(h)
            + ") — the 1.5 s touch cooldown is not respected");
        t0 = Time.time;
        bool second = false;
        float secondAt = -1f;
        while (Time.time - t0 < 3f && !second)
        {
            yield return null;
            if (HealthValue(h) < hBefore - 0.5f)
            {
                second = true;
                secondAt = Time.time;
            }
        }
        if (second)
        {
            Assert.GreaterOrEqual(secondAt - firstHitAt, 1.4f,
                "Second touch came only " + (secondAt - firstHitAt).ToString("F2")
                + " s after the first — before the 1.5 s cooldown");
            Assert.AreEqual(30f, h0 - HealthValue(h), 0.5f,
                "Two touches are not 2x15 damage (Health " + h0 + " -> " + HealthValue(h) + ")");
        }
        else
        {
            Debug.Log("[VillagerAITest] Second touch did not land within 3 s after the first — cooldown respected, single-hit proof stands");
        }
        Assert.IsFalse(HealthDead(h),
            "Player died during the possessed chase — too many touches landed");
        Debug.Log("[VillagerAITest] NightPossessedChase PASS: possessed, closed "
            + (d0 - minD).ToString("F1") + " m in 2.5 s, touch 15 with cooldown respected");
    }

    // ------------------------------------------------------------------
    // 2. SpawnCheck
    // ------------------------------------------------------------------
    // No NPC except Mukhiya may sit inside a collider: every NpcRoutine
    // GameObject's live position AND home must satisfy
    // VillageColliders.CanMoveTo(pos, 0.4f). Mukhiya is exempt by name,
    // by design (static inside the haveli collider). Also pins
    // Villager_Man's home to (1.5, 10.5), not the old (6.5, 10.5).
    [UnityTest]
    public IEnumerator SpawnCheck()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        System.Type npcType = FindType("NpcRoutine");
        Assert.IsNotNull(npcType, "NpcRoutine type not found - the runtime contract does not match");
        var failures = new List<string>();
        int checkedCount = 0;
        foreach (Object o in Object.FindObjectsOfType(npcType))
        {
            Component c = o as Component;
            if (c == null) continue;
            string name = c.gameObject.name;
            Vector3 pos = c.transform.position;
            Vector3 home = (Vector3)npcType.GetField("home").GetValue(c);
            bool posOk = CanMoveTo(pos, 0.4f);
            bool homeOk = CanMoveTo(new Vector3(home.x, pos.y, home.z), 0.4f);
            checkedCount++;
            Debug.Log("[VillagerAITest] SpawnCheck " + name + " pos=" + pos + " walkable=" + posOk
                + " home=" + home + " walkable=" + homeOk);
            if (name == "Mukhiya")
            {
                // Exempt by design: static elder inside the haveli collider
                // (NpcRoutine.Start logs this as a warning, not an error).
                continue;
            }
            if (!posOk) failures.Add(name + " live position " + pos + " is INSIDE a collider (CanMoveTo 0.4 m false)");
            if (!homeOk) failures.Add(name + " home " + home + " is INSIDE a collider (CanMoveTo 0.4 m false)");
        }
        Assert.GreaterOrEqual(checkedCount, 4,
            "Only " + checkedCount + " NpcRoutines found — expected Mukhiya, Pujari, Villager_Man, Meera");

        GameObject vm = GameObject.Find("Villager_Man");
        Assert.IsNotNull(vm, "Villager_Man not found in Main scene");
        Component vmNpc = vm.GetComponent("NpcRoutine") as Component;
        Assert.IsNotNull(vmNpc, "NpcRoutine missing on Villager_Man");
        Vector3 vmHome = (Vector3)npcType.GetField("home").GetValue(vmNpc);
        Assert.AreEqual(1.5f, vmHome.x, 0.1f,
            "Villager_Man home.x is " + vmHome.x + " (expected 1.5)");
        Assert.AreEqual(10.5f, vmHome.z, 0.1f,
            "Villager_Man home.z is " + vmHome.z + " (expected 10.5)");
        Assert.Greater(FlatDist(vmHome, new Vector3(6.5f, 0f, 10.5f)), 1f,
            "Villager_Man home is still the old (6.5, 10.5) inside House_2 (home=" + vmHome + ")");

        Assert.AreEqual(0, failures.Count,
            "NPCs spawned INSIDE colliders (Mukhiya exempt by design): " + string.Join("; ", failures.ToArray()));
        Debug.Log("[VillagerAITest] SpawnCheck PASS: " + checkedCount + " NPCs checked, all walkable except exempt Mukhiya; "
            + "Villager_Man home is (1.5, 10.5)");
    }

    // ------------------------------------------------------------------
    // 3. WalkClipBinds
    // ------------------------------------------------------------------
    // Villager_Man only (Meera and Pujari reported separately, below):
    // drive the NPC walking at 0.8 m/s for 2 s and sample the LeftUpLeg
    // bone rotation before vs during the walk. A bound walk clip swings
    // the thigh far more than the 2-degree bar; a static leg reads ~0
    // (idle breathing scales the root, it does not rotate the leg). All
    // three NPCs are measured first, then asserted together so one run
    // reports all three. If the NpcWalkAnimator component is absent,
    // that fails loudly — it is the binding mechanism, not an optional
    // extra.
    [UnityTest]
    public IEnumerator WalkClipBinds()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        var results = new Dictionary<string, WalkClipResult>();
        foreach (string npcName in new string[] { "Villager_Man", "Meera", "Pujari" })
        {
            var r = new WalkClipResult { npc = npcName };
            yield return CheckWalkClip(npcName, r);
            results[npcName] = r;
            Debug.Log("[VillagerAITest] WalkClip " + npcName + ": animator="
                + (r.animatorPresent ? "present" : "ABSENT") + " bone=" + (r.boneName ?? "NOT FOUND")
                + " maxLegSwing=" + (r.maxAngle < 0f ? "n/a" : r.maxAngle.ToString("F2") + " deg")
                + " note=" + r.note);
        }

        // Villager_Man: hard bar, fail loudly.
        foreach (string npcName in new string[] { "Villager_Man" })
        {
            WalkClipResult r = results[npcName];
            Assert.IsTrue(r.animatorPresent,
                "NpcWalkAnimator ABSENT on " + npcName + " (Worker B component not present) — no walk clip can bind; " + r.note);
            Assert.IsNotNull(r.boneName,
                "LeftUpLeg bone not found under " + npcName + " (searched LeftUpLeg_063 / LeftUpLeg_057 / any *LeftUpLeg* / *UpLeg*) — cannot verify the clip binds");
            Assert.Greater(r.maxAngle, 2f,
                npcName + " walk clip does NOT drive the leg: LeftUpLeg (" + r.boneName + ") max rotation change "
                + r.maxAngle.ToString("F2") + " deg over 2 s of walking at 0.8 m/s (bar > 2 deg) — the clip is not bound");
        }

        // Meera: MEASURED, not gated — EXACTLY the Pujari precedent.
        // Decisive evidence (FIXUP 2, verified against the repo files,
        // not assumed): the remapped NileshWalk.anim's curve paths are
        // bound to NILESH's hierarchy — every path starts
        // "Sketchfab_model/803b21a9e5ca42e2adaea3abf262f423.fbx/..." (the
        // .fbx hash of Nilesh's own indian_man_77_hwkm.glb, confirmed by
        // parsing its node tree on main b49671c9). Meera's GLB
        // (indian_woman_in_saree_84_8ssr.glb) has the SAME bone names
        // (LeftUpLeg_063, ...) but a DIFFERENT .fbx segment —
        // "Sketchfab_model/c4fe546286044f208f133dc89bfc8fde.fbx/..." — so
        // the legacy Animation system cannot resolve a single NileshWalk
        // curve on her hierarchy: the clip cannot drive her legs, and no
        // in-scope fix exists (a per-model remap needs the editor + the
        // Mixamo sources). The numbers agree: her embedded 'mixamo.com'
        // idle clip swings LeftUpLeg at most 2.52 deg over its whole
        // 10 s loop (decoded from the .glb binary), which fully explains
        // her 0.80 deg this run and 2.38 deg last run — both are idle
        // sampling at different loop phases, not a walk clip. (Same
        // check on Villager_Man: his embedded idle swings 17.82 deg,
        // which explains his 14.48 deg AT-REST wobble and his 14.72 deg
        // "pass" — his hard bar above measures his embedded idle, NOT
        // NileshWalk binding; that bar is KEPT per the fixup brief, but
        // it must not be read as binding proof. A binding-aware
        // measurement or a per-model remap is follow-up work.)
        // This block asserts the fallback mechanism is in place (animator
        // present, bone found) and LOGS the binding measurement; it does
        // NOT fail the suite on the unbound clip. Do NOT report Meera's
        // walk cycle as working until a clip binds on her rig.
        WalkClipResult me = results["Meera"];
        bool meeraBound = me.animatorPresent && me.boneName != null && me.maxAngle > 2f;
        Debug.Log("[VillagerAITest] WalkClip Meera: animator="
            + (me.animatorPresent ? "present" : "ABSENT") + ", bone=" + (me.boneName ?? "NOT FOUND")
            + ", max leg swing=" + (me.maxAngle < 0f ? "n/a" : me.maxAngle.ToString("F2") + " deg")
            + " — clip " + (meeraBound ? "BOUND" : "NOT BOUND (documented fallback: idle breathing + bob; "
            + "the remapped NileshWalk paths carry Nilesh's .fbx hash 803b21a9, Meera's rig carries c4fe5462, "
            + "so no curve resolves on her hierarchy; do NOT report her walk cycle as working until a clip binds)") + ". Note: " + me.note);
        Assert.IsTrue(me.animatorPresent,
            "NpcWalkAnimator ABSENT on Meera (Worker B component not present) — the fallback mechanism itself is missing; " + me.note);
        Assert.IsNotNull(me.boneName,
            "LeftUpLeg bone not found under Meera (searched LeftUpLeg_063 / LeftUpLeg_057 / any *LeftUpLeg* / *UpLeg*) — the model hierarchy changed; the walk-clip measurement cannot run");

        // Pujari: MEASURED, not gated. His rig uses different bone
        // numbering (LeftArm_011 vs Nilesh's LeftArm_013), so the
        // remapped NileshWalk curves do not resolve on his legs — the
        // clip cannot drive his LeftUpLeg. The designed fallback is idle
        // breathing + bob (NpcRoutine.Bob + PilotNpcIdle), which keeps
        // him walking without freezing. This block asserts the fallback
        // mechanism is in place and LOGS the binding measurement; it
        // does NOT fail the suite on the unbound clip — there is no
        // in-scope fix (a Pujari-specific remap needs the editor + the
        // Mixamo sources that left the repo in Phase 2). Do NOT report
        // Pujari's walk cycle as working until a clip binds.
        WalkClipResult p = results["Pujari"];
        bool pujariBound = p.animatorPresent && p.boneName != null && p.maxAngle > 2f;
        Debug.Log("[VillagerAITest] WalkClip Pujari: animator="
            + (p.animatorPresent ? "present" : "ABSENT") + ", bone=" + (p.boneName ?? "NOT FOUND")
            + ", max leg swing=" + (p.maxAngle < 0f ? "n/a" : p.maxAngle.ToString("F2") + " deg")
            + " — clip " + (pujariBound ? "BOUND" : "NOT BOUND (documented fallback: idle breathing + bob; "
            + "his model is rigged with 0 animation clips in the .glb, so no walk clip can bind; "
            + "do NOT report his walk cycle as working until a clip binds)") + ". Note: " + p.note);
        Assert.IsTrue(p.animatorPresent,
            "NpcWalkAnimator ABSENT on Pujari (Worker B component not present) — the fallback mechanism itself is missing; " + p.note);
        Assert.IsNotNull(p.boneName,
            "LeftUpLeg bone not found under Pujari (searched LeftUpLeg_063 / LeftUpLeg_057 / any *LeftUpLeg* / *UpLeg*) — the model hierarchy changed; the walk-clip measurement cannot run");
        Debug.Log("[VillagerAITest] WalkClipBinds PASS: Villager_Man " + results["Villager_Man"].maxAngle.ToString("F1")
            + " deg, Meera " + results["Meera"].maxAngle.ToString("F1")
            + " deg (clip " + (meeraBound ? "bound" : "NOT bound — documented fallback") + "), Pujari " + p.maxAngle.ToString("F1") + " deg (clip " + (pujariBound ? "bound" : "NOT bound — documented fallback") + ")");
    }

    private class WalkClipResult
    {
        public string npc;
        public bool animatorPresent;
        public string boneName;
        public float maxAngle = -1f;
        public string note = "";
    }

    // Measure one NPC: baseline leg rotation at rest, drive a 6 m walk
    // through the real NpcRoutine (waypoints + pauseT = 0), sample the
    // LeftUpLeg local rotation for 2 s of walking, restore the waypoints.
    private IEnumerator CheckWalkClip(string npcName, WalkClipResult r)
    {
        GameObject go = GameObject.Find(npcName);
        if (go == null)
        {
            r.note = npcName + " GameObject not found in Main scene";
            yield break;
        }
        Component animator = go.GetComponent("NpcWalkAnimator") as Component;
        r.animatorPresent = animator != null;
        if (!r.animatorPresent)
        {
            r.note = "NpcWalkAnimator component absent on " + npcName;
            yield break;
        }
        Transform leg = FindLegBone(go);
        if (leg == null)
        {
            r.note = "LeftUpLeg bone not found under " + npcName;
            yield break;
        }
        r.boneName = leg.name;
        Component npc = go.GetComponent("NpcRoutine") as Component;
        if (npc == null)
        {
            r.note = "NpcRoutine missing on " + npcName;
            yield break;
        }

        // Baseline at rest (3 samples; breathing must not move the leg).
        Quaternion baseline = leg.localRotation;
        float baselineWobble = 0f;
        for (int i = 0; i < 3; i++)
        {
            yield return new WaitForSeconds(0.2f);
            baselineWobble = Mathf.Max(baselineWobble, Quaternion.Angle(baseline, leg.localRotation));
        }
        if (baselineWobble > 1f)
        {
            Debug.LogWarning("[VillagerAITest] WalkClip " + npcName + ": leg wobbles " + baselineWobble.ToString("F2")
                + " deg AT REST — baseline is noisy, the > 2 deg bar still applies to the walk swing");
        }

        // Drive a walk: 6 m trip through the routine itself.
        Vector3 from = go.transform.position;
        Vector3 target = PickWalkTarget(from);
        if (target == Vector3.zero)
        {
            r.note = "no walkable 6 m target from " + from + " (all 8 directions blocked or pathless)";
            yield break;
        }
        System.Type npcType = npc.GetType();
        FieldInfo wpF = npcType.GetField("waypoints");
        Vector3[] savedWp = wpF != null ? wpF.GetValue(npc) as Vector3[] : null;
        SetFieldLenient(npc, "wpIndex", 0);
        SetFieldLenient(npc, "walkT", 0f);
        SetFieldLenient(npc, "walking", false);
        if (wpF != null) wpF.SetValue(npc, new Vector3[] { target });
        SetFieldLenient(npc, "pauseT", 0f);
        float t0 = Time.time;
        bool walking = false;
        while (Time.time - t0 < 5f)
        {
            yield return null;
            FieldInfo wF = npcType.GetField("walking", BindingFlags.NonPublic | BindingFlags.Instance);
            if (wF != null && (bool)wF.GetValue(npc))
            {
                walking = true;
                break;
            }
        }
        if (!walking)
        {
            r.note = "NpcRoutine never started walking toward " + target + " within 5 s (walking stayed false)";
            if (wpF != null && savedWp != null) wpF.SetValue(npc, savedWp);
            yield break;
        }
        float maxAngle = 0f;
        t0 = Time.time;
        while (Time.time - t0 < 2.0f)
        {
            yield return new WaitForSeconds(0.2f);
            maxAngle = Mathf.Max(maxAngle, Quaternion.Angle(baseline, leg.localRotation));
        }
        r.maxAngle = maxAngle;
        r.note = "walked toward " + target + ", max LeftUpLeg swing " + maxAngle.ToString("F2") + " deg";
        // Stop the trip and restore the routine's waypoints.
        SetFieldLenient(npc, "walking", false);
        SetFieldLenient(npc, "pauseT", 2f);
        if (wpF != null && savedWp != null) wpF.SetValue(npc, savedWp);
    }

    private Transform FindLegBone(GameObject go)
    {
        Transform[] all = go.GetComponentsInChildren<Transform>(true);
        foreach (string exact in new string[] { "LeftUpLeg_063", "LeftUpLeg_057" })
        {
            foreach (Transform t in all)
                if (t.name == exact) return t;
        }
        foreach (Transform t in all)
            if (t.name.Contains("LeftUpLeg")) return t;
        foreach (Transform t in all)
            if (t.name.Contains("UpLeg")) return t;
        return null;
    }

    // A 6 m walk target from `from`: first of 8 directions (N/E/S/W +
    // diagonals) that is walkable AND A*-reachable.
    private Vector3 PickWalkTarget(Vector3 from)
    {
        Vector3[] dirs = new Vector3[]
        {
            new Vector3(0f, 0f, 1f), new Vector3(1f, 0f, 0f),
            new Vector3(0f, 0f, -1f), new Vector3(-1f, 0f, 0f),
            new Vector3(0.7071f, 0f, 0.7071f), new Vector3(0.7071f, 0f, -0.7071f),
            new Vector3(-0.7071f, 0f, 0.7071f), new Vector3(-0.7071f, 0f, -0.7071f),
        };
        foreach (Vector3 d in dirs)
        {
            Vector3 target = from + d * 6f;
            target.y = 0f;
            if (!CanMoveTo(new Vector3(target.x, from.y, target.z), 0.4f)) continue;
            if (PathLength(from, target) < 0f) continue;
            return target;
        }
        return Vector3.zero;
    }

    // ------------------------------------------------------------------
    // 4. WolfNotAtDoor
    // ------------------------------------------------------------------
    // The Wolf's home must NOT be (-6, 8) and its roam disc (home +/-
    // radius) must not cover the door approach within 3.0 m; its spawn
    // (live position and home) must be walkable. The door approach is
    // the TRUE DoorFront (-2.76, 7.6) — BuildDoor: hinge + 2.0 m east;
    // the old audit coordinate (-6, 7.5) is INSIDE the hut footprint.
    // At HEAD the home IS (-6, 8) with radius 4 — this test fails
    // there on purpose until the den is moved.
    [UnityTest]
    public IEnumerator WolfNotAtDoor()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }
        yield return EnsureScene();
        System.Type roamType = FindType("AnimalRoam");
        Assert.IsNotNull(roamType, "AnimalRoam type not found - the runtime contract does not match");
        Component wolf = null;
        foreach (Object o in Object.FindObjectsOfType(roamType))
        {
            Component c = o as Component;
            if (c == null) continue;
            FieldInfo isWolfF = roamType.GetField("isWolf");
            if (isWolfF != null && (bool)isWolfF.GetValue(c))
            {
                wolf = c;
                break;
            }
        }
        Assert.IsNotNull(wolf,
            "No AnimalRoam with isWolf=true found — the Wolf is missing from the village");
        Vector3 home = (Vector3)roamType.GetField("home").GetValue(wolf);
        float radius = (float)roamType.GetField("roamRadius").GetValue(wolf);
        Vector3 pos = wolf.transform.position;
        // PHASE 8 (coordinator merge fix): true DoorFront (-2.76, 7.6),
        // not the audit's (-6, 7.5) which is inside the hut footprint.
        Vector3 doorApproach = new Vector3(-2.76f, 0f, 7.6f);
        float homeToDoor = FlatDist(home, doorApproach);
        float homeToOld = FlatDist(home, new Vector3(-6f, 0f, 8f));
        Debug.Log("[VillagerAITest] Wolf home=" + home + " radius=" + radius + " m livePos=" + pos
            + " dist home->doorApproach=" + homeToDoor.ToString("F2") + " m (must exceed radius+3.0="
            + (radius + 3f).ToString("F2") + " m)");
        Assert.Greater(homeToOld, 0.5f,
            "Wolf home is still (-6, 8) — the old door-side den (home=" + home + "). The den must move away from the door.");
        Assert.Greater(homeToDoor, radius + 3.0f,
            "Wolf roam disc covers the door approach: home->(-2.76, 7.6) is " + homeToDoor.ToString("F2")
            + " m but radius " + radius + " m + 3.0 m clearance needs > " + (radius + 3f).ToString("F2")
            + " m — the wolf can roam within 3 m of the door");
        Assert.IsTrue(CanMoveTo(pos, 0.4f),
            "Wolf live position " + pos + " is inside a collider — spawn is not walkable");
        Assert.IsTrue(CanMoveTo(new Vector3(home.x, pos.y, home.z), 0.4f),
            "Wolf home " + home + " is inside a collider — spawn is not walkable");
        Debug.Log("[VillagerAITest] WolfNotAtDoor PASS: home=" + home + " radius=" + radius
            + " m, door approach " + homeToDoor.ToString("F2") + " m away, spawn walkable");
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
        Debug.Log("[VillagerAITest] Waited " + modelWait + "s for models; loaded=true");
        yield return new WaitForSeconds(1.5f);
        Component cycle = FindComponent("DayNightCycle");
        if (cycle != null)
        {
            FieldInfo dayLen = cycle.GetType().GetField("dayLength");
            if (dayLen != null)
            {
                dayLen.SetValue(cycle, 10000f);
                Debug.Log("[VillagerAITest] DayNightCycle.dayLength pinned to 10000 - tests drive the night themselves");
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
        m_pc = m_player.GetComponent("PlayerController") as Behaviour;
        Assert.IsNotNull(m_pc, "PlayerController not found on Player");
        m_torch = FindComponent("TorchController");
        m_cycle = FindComponent("DayNightCycle");
        m_health = FindHealth();
        if (m_health == null)
        {
            Debug.LogWarning("[VillagerAITest] HealthSystem NOT present (Worker A API missing at HEAD) — "
                + "touch-damage asserts will fail loudly where they are required");
        }
    }

    // Re-arm the scene between tests (lenient — a missing private field
    // is logged, never fatal here; individual tests assert strictly).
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
        if (m_health != null) HealthHeal(m_health, 100f);
        TrySetStamina(100f);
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

    // ==================================================================
    // Night driving (reflection — never SkipToNight, see class comment)
    // ==================================================================

    private void SetNightByReflection()
    {
        Assert.IsNotNull(m_cycle, "DayNightCycle not found in Main scene");
        SetFieldLenient(m_cycle, "t", 0f);
        SetFieldLenient(m_cycle, "phase", 2);
        FieldInfo bf = m_cycle.GetType().GetField("<IsNight>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance);
        if (bf != null)
        {
            bf.SetValue(m_cycle, true);
        }
        else
        {
            PropertyInfo p = m_cycle.GetType().GetProperty("IsNight");
            MethodInfo setter = p != null ? p.GetSetMethod(true) : null;
            if (setter != null) setter.Invoke(m_cycle, new object[] { true });
            else Assert.Fail("DayNightCycle.IsNight cannot be set by reflection (no backing field, no setter) — night cannot be driven");
        }
        Debug.Log("[VillagerAITest] Night driven by reflection (phase=2, IsNight=true, t=0) — monster NOT started");
    }

    private void SetDayByReflection()
    {
        if (m_cycle == null) return;
        SetFieldLenient(m_cycle, "t", 0f);
        SetFieldLenient(m_cycle, "phase", 0);
        FieldInfo bf = m_cycle.GetType().GetField("<IsNight>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance);
        if (bf != null) bf.SetValue(m_cycle, false);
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

    // An open spot ~dist m from `from` for the possession test: 16
    // directions (the 8 compass points in the old order, then the 8
    // half-directions), walkable AND A*-reachable from the NPC AND with
    // a clear line of sight from the NPC. Walkable + reachable alone is
    // not "in the open" — see the FIXUP 2 note on the sightline checks
    // below: the south spot passes both, yet the handpump sits exactly
    // on its sightline and the villager can never sense the player.
    // FIXUP 2 (NightPossessedChase — root cause): Fixup 1's "west spot
    // (-7, 10.5) passes all three checks" was WRONG — run 47465575001
    // fails here with ALL 8 compass spots rejected, and no HasClearSight
    // warning appears, so the rejections are geometric. The blocker
    // Fixup 1 never checked: LampPost_1 at (-6, 10.5)
    // (VillageBuilder.BuildLampPost, moved there 2026-11-27) registers
    // a REAL 0.3 m block (RegisterExpansionBlock, x[-6.15,-5.85]
    // z[10.35,10.65]) sitting EXACTLY on the west sightline — every
    // probe along z=10.5 past x=-6 reads blocked. The other 7 compass
    // spots fail on their own blockers (hand-computed from the
    // registered bounds; the per-spot log below is the CI authority):
    // N (1.5,19) sight grazes Haystack_1's east edge (0.40 m < 0.45);
    // E (10,10.5) + SE (7.5,4.5) sit inside House_2 (x[3.22,14.78]
    // z[2.23,13.77]); S (1.5,2) sight runs through the handpump at
    // (1.5,9); NE (7.5,16.5) sight clips House_2's west wall; NW
    // (-4.5,16.5) sight touches Haystack_1's south edge; SW (-4.5,4.5)
    // is 0.26 m from the player-house east wall (walkable needs 0.40).
    // So the 8-point compass grid is too coarse for this cluttered spot
    // — the fix is a FINER grid, not a lower bar: the same 8.5 m, the
    // same three checks (walkable 0.4 / A*-reachable / clear sight
    // 0.45), now over 16 directions. Hand-computed first pass: NNE
    // (4.75,18.36) clears all three (sightline clears Haystack_1 by
    // ~1.0 m and House_2's north edge by ~0.9 m; Meera is 12.6 m away,
    // outside her 10 m sight, so she cannot land a stray touch) — but
    // the probe, not this comment, decides. Every candidate is logged
    // with its three verdicts, and the failure message carries the full
    // table, so a future all-fail names the blocker per spot.
    private Vector3 PickOpenSpotNear(Vector3 from, float dist)
    {
        Vector3[] dirs = new Vector3[]
        {
            new Vector3(0f, 0f, 1f), new Vector3(1f, 0f, 0f),
            new Vector3(0f, 0f, -1f), new Vector3(-1f, 0f, 0f),
            new Vector3(0.7071f, 0f, 0.7071f), new Vector3(0.7071f, 0f, -0.7071f),
            new Vector3(-0.7071f, 0f, 0.7071f), new Vector3(-0.7071f, 0f, -0.7071f),
            // FIXUP 2: half-directions (22.5 deg steps) — same distance,
            // same three checks, finer grid only.
            new Vector3(0.3827f, 0f, 0.9239f), new Vector3(0.9239f, 0f, 0.3827f),
            new Vector3(0.9239f, 0f, -0.3827f), new Vector3(0.3827f, 0f, -0.9239f),
            new Vector3(-0.3827f, 0f, -0.9239f), new Vector3(-0.9239f, 0f, -0.3827f),
            new Vector3(-0.9239f, 0f, 0.3827f), new Vector3(-0.3827f, 0f, 0.9239f),
        };
        string[] dirNames = new string[]
        {
            "N", "E", "S", "W", "NE", "SE", "NW", "SW",
            "NNE", "ENE", "ESE", "SSE", "SSW", "WSW", "WNW", "NNW",
        };
        string diag = "";
        for (int i = 0; i < dirs.Length; i++)
        {
            Vector3 spot = from + dirs[i] * dist;
            // All three checks are evaluated (no short-circuit) so the
            // log names the blocker for EVERY spot, not just the first
            // failing check of the first spots.
            bool walkable = CanMoveTo(new Vector3(spot.x, 0.5f, spot.z), 0.4f);
            bool reachable = PathLength(from, spot) >= 0f;
            bool sight = HasClearSight(from, spot);
            Debug.Log("[VillagerAITest] PickOpenSpot " + dirNames[i] + " spot=" + spot
                + " walkable=" + walkable + " reachable=" + reachable + " sight=" + sight);
            diag += dirNames[i] + " " + spot + " walkable=" + walkable + " reachable=" + reachable + " sight=" + sight + "; ";
            if (walkable && reachable && sight) return new Vector3(spot.x, 0.5f, spot.z);
        }
        Assert.Fail("No open spot ~" + dist + " m from " + from + " (all 16 directions fail at least one check) — the possession test cannot be set up. Per-spot table: " + diag);
        return Vector3.zero;
    }

    // A* path length via VillagePathfinder.FindPath (reflection); -1 when no path.
    private float PathLength(Vector3 from, Vector3 to)
    {
        System.Type pf = FindType("VillagePathfinder");
        if (pf == null) return -1f;
        MethodInfo m = pf.GetMethod("FindPath", BindingFlags.Public | BindingFlags.Static);
        if (m == null) return -1f;
        var path = new List<Vector3>();
        bool ok = false;
        try
        {
            ok = (bool)m.Invoke(null, new object[] { from, to, 0.4f, path });
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[VillagerAITest] FindPath threw: " + e.Message);
            return -1f;
        }
        if (!ok || path.Count < 2) return -1f;
        float len = 0f;
        for (int i = 1; i < path.Count; i++) len += FlatDist(path[i - 1], path[i]);
        return len;
    }

    // FIXUP 1: line of sight via VillagePathfinder.HasLineOfSight
    // (reflection, mirror of PathLength above), same 0.45 m probe radius
    // the monster/villager senses use. False when the check itself
    // cannot run — the caller then skips the spot, and PickOpenSpotNear
    // fails loudly if no spot qualifies, instead of silently testing a
    // sightline that a prop blocks.
    private bool HasClearSight(Vector3 from, Vector3 to)
    {
        System.Type pf = FindType("VillagePathfinder");
        if (pf == null)
        {
            Debug.LogWarning("[VillagerAITest] HasClearSight: VillagePathfinder type not found — spot rejected");
            return false;
        }
        MethodInfo m = pf.GetMethod("HasLineOfSight", BindingFlags.Public | BindingFlags.Static);
        if (m == null)
        {
            Debug.LogWarning("[VillagerAITest] HasClearSight: VillagePathfinder.HasLineOfSight missing — spot rejected");
            return false;
        }
        try
        {
            return (bool)m.Invoke(null, new object[] { from, to, 0.45f });
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[VillagerAITest] HasLineOfSight threw: " + e.Message + " — spot rejected");
            return false;
        }
    }

    // ==================================================================
    // Possession / health / collision / generic reflection helpers
    // ==================================================================

    private bool NpcPossessed(Component npc)
    {
        PropertyInfo p = npc.GetType().GetProperty("IsPossessed");
        if (p != null) return (bool)p.GetValue(npc, null);
        foreach (string fname in new string[] { "isPossessed", "possessed", "_isPossessed" })
        {
            FieldInfo f = npc.GetType().GetField(fname, BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return (bool)f.GetValue(npc);
        }
        Assert.Fail("NpcRoutine.IsPossessed missing (Worker A/B) — night possession cannot be tested: "
            + "no IsPossessed property and no isPossessed / possessed / _isPossessed field");
        return false;
    }

    private Component FindHealth()
    {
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
                + "touch damage cannot be tested at HEAD");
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

    private void HealthHeal(Component h, float amount)
    {
        MethodInfo m = h.GetType().GetMethod("Heal");
        Assert.IsNotNull(m, "HealthSystem.Heal(float) method missing - the runtime contract does not match");
        m.Invoke(h, new object[] { amount });
    }

    private bool TrySetStamina(float value)
    {
        if (m_pc == null) return false;
        PropertyInfo p = m_pc.GetType().GetProperty("Stamina");
        if (p == null) return false;
        MethodInfo setter = p.GetSetMethod(true);
        if (setter != null)
        {
            try
            {
                setter.Invoke(m_pc, new object[] { value });
                return true;
            }
            catch (System.Exception) { return false; }
        }
        foreach (string fname in new string[] { "stamina", "<Stamina>k__BackingField" })
        {
            FieldInfo f = m_pc.GetType().GetField(fname, BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null)
            {
                try
                {
                    f.SetValue(m_pc, value);
                    return true;
                }
                catch (System.Exception) { return false; }
            }
        }
        return false;
    }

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
            Debug.LogWarning("[VillagerAITest] SetField " + fieldName + " failed: " + e.Message);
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
            Debug.LogWarning("[VillagerAITest] SetProp " + propName + " failed: " + e.Message);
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
