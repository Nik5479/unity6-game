using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 5 NavMesh EVALUATION ONLY (2026-12-04, audit §8 Phase 5).
/// AI Navigation 2.0.16 is installed but UNUSED; monster/NPC movement
/// runs on the custom A* grid (VillagePathfinder, 0.5 m, 105x105).
/// This test measures whether a runtime NavMesh bake from the built
/// village is feasible — it does NOT change runtime movement, does NOT
/// remove A*, and adds NO NavMeshAgents to the game. It:
///   (a) inventories every MeshFilter under Village (mesh count, tri
///       count, how many meshes are readable — mesh-shape NavMesh
///       sources REQUIRE readable meshes);
///   (b) attempts ONE NavMeshBuilder bake from those meshes and times
///       it, then (if the bake succeeded) SamplePositions the monster
///       lair, the door front and every NPC/animal waypoint, and
///       CalculatePaths the lair->door route;
///   (c) logs a verdict line the coordinator copies into
///       NAV_MESH_EVAL.md.
/// The test PASSES when the evaluation ran to a conclusion and logged
/// it — a failed/infeasible bake is a FINDING (keep A*), not a
/// regression, so it must not fail the suite. The bake itself is the
/// risk: it is synchronous and its cost is unmeasured until this test
/// runs in CI — see NAV_MESH_EVAL.md for the cost/risk analysis.
/// </summary>
public class NavMeshEvalTest
{
    [UnityTest]
    public IEnumerator NavMeshBakeEvaluation()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }

        yield return SceneManager.LoadSceneAsync("Main");
        yield return new WaitForSeconds(1f);
        float modelWait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && modelWait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            modelWait += 0.5f;
        }
        Debug.Log("[NavMeshEval] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1.5f);

        GameObject village = GameObject.Find("Village");
        Assert.IsNotNull(village, "Village root not found in Main scene");

        // ---- (a) inventory: every MeshFilter under Village ----
        MeshFilter[] filters = village.GetComponentsInChildren<MeshFilter>(true);
        int meshCount = 0, readableCount = 0, unreadableCount = 0;
        long totalTris = 0;
        var byTris = new List<KeyValuePair<string, int>>();
        foreach (MeshFilter mf in filters)
        {
            Mesh m = mf.sharedMesh;
            if (m == null) continue;
            meshCount++;
            bool readable = false;
            int tris = 0;
            try
            {
                readable = m.isReadable;
                // Index counts are metadata (no vertex-array alloc),
                // so this probe is cheap even on the 213k-tri shivling.
                // GetIndexCount returns uint in Unity 6 — cast to int
                // (single-mesh tri counts are far below int.MaxValue).
                for (int s = 0; s < m.subMeshCount; s++) tris += (int)(m.GetIndexCount(s) / 3);
            }
            catch (System.Exception e)
            {
                Debug.Log("[NavMeshEval] Mesh probe failed for " + mf.name + ": " + e.Message);
            }
            if (readable) readableCount++; else unreadableCount++;
            totalTris += tris;
            byTris.Add(new KeyValuePair<string, int>(mf.gameObject.name + "/" + m.name, tris));
        }
        byTris.Sort((a, b) => b.Value.CompareTo(a.Value));
        Debug.Log("[NavMeshEval] Inventory: MeshFilters=" + meshCount
            + " readable=" + readableCount + " unreadable=" + unreadableCount
            + " totalTris=" + totalTris);
        for (int i = 0; i < Mathf.Min(10, byTris.Count); i++)
            Debug.Log("[NavMeshEval] Biggest[" + i + "]: " + byTris[i].Key + " tris=" + byTris[i].Value);
        // The eval is meaningless if the village did not build — these
        // are the only hard asserts in this test (they guard the eval
        // itself, not the bake).
        Assert.Greater(meshCount, 50, "Village has too few meshes (" + meshCount + ") — did it build?");
        Assert.Greater(totalTris, 100000, "Village has too few triangles (" + totalTris + ") — did the models load?");

        // ---- (b) bake attempt ----
        // Bake bounds: the village proper (x/z ±26, y -1..16). The 30 m
        // second ring and the hidden far templates at (0,0,-80) fall
        // outside and are skipped by the renderer-bounds pre-filter
        // below — they are horizon dressing, not walkable village.
        // FIXUP 5 (2026-12-04): the floor is y=-1, NOT y=0. The Ground
        // plane sits at y=-0.05 (Main.unity fileID 301) — 5 cm BELOW a
        // y=0 floor, so run 47404093788 clipped it out of the bake even
        // after fixup 4 added it as a source, and the probes read 0/12
        // a third time. A 1 m margin below the ground puts it inside.
        Bounds bakeBounds = new Bounds(new Vector3(0f, 7.5f, 0f), new Vector3(52f, 17f, 52f));
        var sources = new List<NavMeshBuildSource>();
        int skippedOutOfBounds = 0, skippedNoMesh = 0;
        foreach (MeshFilter mf in filters)
        {
            Mesh m = mf.sharedMesh;
            if (m == null) { skippedNoMesh++; continue; }
            Renderer r = mf.GetComponent<Renderer>();
            if (r != null && !r.bounds.Intersects(bakeBounds)) { skippedOutOfBounds++; continue; }
            // Mesh-shape sources REQUIRE a readable mesh: a
            // non-readable source throws inside BuildNavMeshData and
            // fails the WHOLE bake, so they are excluded here and
            // counted — if the count is large, the bake is missing
            // most of the village and the verdict says so.
            if (!m.isReadable) continue;
            sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Mesh,
                sourceObject = m,
                transform = mf.transform.localToWorldMatrix,
                area = 0, // walkable — the naive bake; see the
                // rooftop/canopy contamination probes below.
            });
        }
        // FIXUP 4 (2026-12-04): the GROUND is not under Village — it is a
        // scene ROOT object (Main.unity fileID 300, a Unity Plane primitive),
        // so the Village-only inventory above never sees it. Runs 47395882220
        // and 47399949959 baked 842 prop sources and NO ground, so the baked
        // mesh had (near-)zero walkable area and every probe read off-mesh
        // (0/12) — a test-coverage gap, not a bake finding. Add the ground's
        // MeshFilter as a source so the bake is actually measured.
        GameObject groundGO = GameObject.Find("Ground");
        if (groundGO != null)
        {
            MeshFilter groundMF = groundGO.GetComponent<MeshFilter>();
            if (groundMF != null && groundMF.sharedMesh != null && groundMF.sharedMesh.isReadable)
            {
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Mesh,
                    sourceObject = groundMF.sharedMesh,
                    transform = groundMF.transform.localToWorldMatrix,
                    area = 0,
                });
                Debug.Log("[NavMeshEval] Ground added as bake source: " + groundMF.sharedMesh.name);
            }
            else
            {
                Debug.LogWarning("[NavMeshEval] Ground found but has no readable mesh — bake will have no ground");
            }
        }
        else
        {
            Debug.LogWarning("[NavMeshEval] Ground object not found — bake will have no ground");
        }
        Debug.Log("[NavMeshEval] Bake sources: " + sources.Count + " meshes"
            + " (skipped out-of-bounds=" + skippedOutOfBounds
            + " no-mesh=" + skippedNoMesh
            + " unreadable=" + unreadableCount + ")");
        if (sources.Count == 0)
        {
            Debug.Log("[NavMeshEval] VERDICT: NO BAKE — zero readable in-bounds mesh sources ("
                + unreadableCount + "/" + meshCount + " meshes unreadable). NavMesh cannot be baked from this village as built; keep A*.");
            yield break;
        }

        NavMeshBuildSettings settings = NavMesh.CreateSettings();
        // FIXUP 2 (2026-12-04): CreateSettings() returns a NEW, positive,
        // unique agentTypeID (Unity 6000.5 docs) — NOT 0. SamplePosition /
        // CalculatePath with no agent-type argument query the DEFAULT
        // agent type (0), so the first run baked the mesh under a fresh
        // ID and every probe read "off mesh" (0/12) even though the bake
        // succeeded. Bake for agent type 0 so the default queries see it.
        settings.agentTypeID = 0;
        settings.agentRadius = 0.45f; // matches the A* probe radius
        settings.agentHeight = 1.8f;
        settings.agentClimb = 0.45f; // matches PlayerController.StepUp
        settings.agentSlope = 45f;
        Debug.Log("[NavMeshEval] Starting synchronous bake: " + sources.Count
            + " sources, ~" + totalTris + " tris, agentRadius=" + settings.agentRadius
            + " — this call cannot be cancelled; if CI hangs here, the bake cost is the cause.");
        NavMeshData data = null;
        bool bakeOk = false;
        string bakeError = "";
        System.Diagnostics.Stopwatch sw = new System.Diagnostics.Stopwatch();
        try
        {
            sw.Start();
            data = NavMeshBuilder.BuildNavMeshData(settings, sources, bakeBounds, Vector3.zero, Quaternion.identity);
            sw.Stop();
            bakeOk = data != null;
            Debug.Log("[NavMeshEval] Bake " + (bakeOk ? "SUCCEEDED" : "returned null")
                + " in " + sw.Elapsed.TotalSeconds.ToString("F1") + " s");
        }
        catch (System.Exception e)
        {
            sw.Stop();
            bakeOk = false;
            bakeError = e.GetType().Name + ": " + e.Message;
            Debug.Log("[NavMeshEval] Bake THREW after " + sw.Elapsed.TotalSeconds.ToString("F1")
                + " s: " + bakeError);
        }
        if (!bakeOk)
        {
            Debug.Log("[NavMeshEval] VERDICT: BAKE FAILED (" + bakeError
                + ") after " + sw.Elapsed.TotalSeconds.ToString("F1")
                + " s — a runtime NavMesh bake is NOT feasible from the built village as attempted; keep A*.");
            yield break;
        }

        // ---- (c) probes on the baked mesh ----
        NavMeshDataInstance instance = NavMesh.AddNavMeshData(data);
        int groundFound = 0, groundTotal = 0;
        bool pathOk = false;
        float pathLen = 0f;
        bool roofWalkable = false, canopyWalkable = false;
        try
        {
            List<Vector3> probes = CollectProbePoints();
            Vector3 lair = MonsterLair();
            Vector3 doorFront = DoorFrontPosition();
            Debug.Log("[NavMeshEval] Probes: lair=" + lair + " doorFront=" + doorFront
                + " waypoints=" + probes.Count);
            foreach (Vector3 p in probes)
            {
                groundTotal++;
                NavMeshHit hit;
                Vector3 from = new Vector3(p.x, 1.0f, p.z);
                if (NavMesh.SamplePosition(from, out hit, 2.0f, NavMesh.AllAreas))
                {
                    groundFound++;
                    Debug.Log("[NavMeshEval] Probe ON mesh: " + p + " -> " + hit.position);
                }
                else
                {
                    Debug.Log("[NavMeshEval] Probe OFF mesh: " + p + " (no navmesh within 2 m)");
                }
            }
            // Lair -> door route (the monster's real trip).
            NavMeshHit lairHit, doorHit;
            if (NavMesh.SamplePosition(new Vector3(lair.x, 1.0f, lair.z), out lairHit, 2.0f, NavMesh.AllAreas)
                && NavMesh.SamplePosition(new Vector3(doorFront.x, 1.0f, doorFront.z), out doorHit, 2.0f, NavMesh.AllAreas))
            {
                NavMeshPath path = new NavMeshPath();
                if (NavMesh.CalculatePath(lairHit.position, doorHit.position, NavMesh.AllAreas, path)
                    && path.status == NavMeshPathStatus.PathComplete)
                {
                    pathOk = true;
                    for (int i = 1; i < path.corners.Length; i++)
                        pathLen += Vector3.Distance(path.corners[i - 1], path.corners[i]);
                    Debug.Log("[NavMeshEval] Lair->door path COMPLETE, corners=" + path.corners.Length
                        + " length=" + pathLen.ToString("F1") + " m");
                }
                else
                {
                    Debug.Log("[NavMeshEval] Lair->door path status=" + path.status
                        + " (corners=" + path.corners.Length + ") — route does not complete on the mesh");
                }
            }
            else
            {
                Debug.Log("[NavMeshEval] Lair->door path NOT ATTEMPTED — lair or door front is off the mesh");
            }
            // PHASE 8 (Worker C) — footprint-carving probe: the naive
            // bake treats house footprints as walkable ground (no
            // carving), so a NavMesh route can cut straight through a
            // house. Two more routes (lair->north lane, chowk->temple
            // approach) prove it: EVERY corner of a complete path must
            // be walkable by the A* rules (VillageColliders.CanMoveTo,
            // 0.45 m). A corner inside a footprint fails CanMoveTo —
            // that is the carving finding. This probe FAILS LOUDLY when
            // corners cut footprints (the coordinator needs a decisive
            // answer, not a silent log); it only runs when the bake
            // itself succeeded (above), so a bake failure still yields
            // the existing VERDICT, not this probe. An incomplete route
            // is logged, not counted — the main verdict already covers
            // route gaps.
            int fpCorners = 0, fpInside = 0;
            var fpBad = new System.Collections.Generic.List<string>();
            CheckRouteCorners(MonsterLair(), new Vector3(0f, 0f, 10f), "lair->northLane(0,10)",
                ref fpCorners, ref fpInside, fpBad);
            CheckRouteCorners(new Vector3(0f, 0f, 0f), new Vector3(-3.5f, 0f, -8f), "chowk(0,0)->templeApproach(-3.5,-8)",
                ref fpCorners, ref fpInside, fpBad);
            Debug.Log("[NavMeshEval] FOOTPRINT PROBE: " + (fpInside == 0 ? "pass" : "fail")
                + " — " + fpCorners + " corners checked, " + fpInside + " inside footprints");
            if (fpInside > 0)
            {
                Assert.Fail("FOOTPRINT PROBE fail: " + fpInside + "/" + fpCorners
                    + " NavMesh path corners sit inside house footprints (carving needed): "
                    + string.Join("; ", fpBad.ToArray())
                    + " — the naive bake routes through walls; keep A* until footprints are carved.");
            }
            // Contamination probes: a naive all-mesh bake marks ROOFS
            // and CANOPIES walkable too. Sample ABOVE House_7's roof
            // (~4 m) and INSIDE the banyan canopy (~8 m) — if either
            // snaps to the mesh, the bake is not shippable as-is.
            NavMeshHit roofHit;
            if (NavMesh.SamplePosition(new Vector3(-17.25f, 5f, 7.75f), out roofHit, 2.0f, NavMesh.AllAreas))
            {
                roofWalkable = true;
                Debug.Log("[NavMeshEval] CONTAMINATION: House_7 roof is walkable (sampled "
                    + new Vector3(-17.25f, 5f, 7.75f) + " -> " + roofHit.position + ")");
            }
            else
            {
                Debug.Log("[NavMeshEval] Roof clean: no navmesh above House_7");
            }
            NavMeshHit canopyHit;
            if (NavMesh.SamplePosition(new Vector3(19f, 8f, 5f), out canopyHit, 2.0f, NavMesh.AllAreas))
            {
                canopyWalkable = true;
                Debug.Log("[NavMeshEval] CONTAMINATION: banyan canopy is walkable (sampled "
                    + new Vector3(19f, 8f, 5f) + " -> " + canopyHit.position + ")");
            }
            else
            {
                Debug.Log("[NavMeshEval] Canopy clean: no navmesh inside the banyan canopy");
            }
        }
        finally
        {
            // Never leak the baked data into later tests.
            if (instance.valid) instance.Remove();
        }

        string verdict;
        if (!pathOk || groundFound < groundTotal)
            verdict = "BAKE OK (" + sw.Elapsed.TotalSeconds.ToString("F1") + " s) but ROUTE GAPS — "
                + groundFound + "/" + groundTotal + " ground probes on mesh, lair->door path "
                + (pathOk ? "complete" : "INCOMPLETE") + ". The baked mesh does not cover the routes A* covers; keep A*.";
        else if (roofWalkable || canopyWalkable)
            verdict = "BAKE OK (" + sw.Elapsed.TotalSeconds.ToString("F1") + " s), routes complete ("
                + groundFound + "/" + groundTotal + " probes, lair->door " + pathLen.ToString("F1")
                + " m) but ROOFTOP/CANOPY CONTAMINATION (roof=" + roofWalkable + " canopy=" + canopyWalkable
                + "). A naive bake is not shippable — it needs per-mesh area marking (ground walkable, buildings/trees not). Keep A* until that work is scoped (Phase 8 decision).";
        else
            verdict = "BAKE OK (" + sw.Elapsed.TotalSeconds.ToString("F1") + " s), routes complete ("
                + groundFound + "/" + groundTotal + " probes, lair->door " + pathLen.ToString("F1")
                + " m), no rooftop/canopy contamination. NavMesh is feasible in principle — switch decision is Phase 8 (still needs area-marking, perf on device, and agent wiring). Keep A* for now.";
        Debug.Log("[NavMeshEval] VERDICT: " + verdict);
        yield return null;
    }

    // Ground probe points: every NPC routine's home + waypoints and
    // every animal's home, read live by reflection (test assembly
    // cannot reference game classes), plus the monster lair and the
    // door front. Capped at 12 — the point is coverage of the real
    // routes, not an exhaustive census.
    private List<Vector3> CollectProbePoints()
    {
        var points = new List<Vector3>();
        System.Type npcType = FindType("NpcRoutine");
        if (npcType != null)
        {
            foreach (Object o in Object.FindObjectsByType(npcType, FindObjectsSortMode.None))
            {
                Component c = o as Component;
                if (c == null) continue;
                System.Reflection.FieldInfo homeF = npcType.GetField("home");
                System.Reflection.FieldInfo wpF = npcType.GetField("waypoints");
                if (homeF != null) AddProbe(points, (Vector3)homeF.GetValue(c), c.gameObject.name + ".home");
                if (wpF != null)
                {
                    Vector3[] wps = wpF.GetValue(c) as Vector3[];
                    if (wps != null)
                        foreach (Vector3 w in wps) AddProbe(points, w, c.gameObject.name + ".wp");
                }
            }
        }
        System.Type roamType = FindType("AnimalRoam");
        if (roamType != null)
        {
            foreach (Object o in Object.FindObjectsByType(roamType, FindObjectsSortMode.None))
            {
                Component c = o as Component;
                if (c == null) continue;
                System.Reflection.FieldInfo homeF = roamType.GetField("home");
                if (homeF != null) AddProbe(points, (Vector3)homeF.GetValue(c), c.gameObject.name + ".home");
            }
        }
        Vector3 lair = MonsterLair();
        AddProbe(points, lair, "lair");
        AddProbe(points, DoorFrontPosition(), "doorFront");
        return points;
    }

    private void AddProbe(List<Vector3> points, Vector3 p, string tag)
    {
        if (points.Count >= 12) return;
        foreach (Vector3 q in points)
            if (Vector3.Distance(new Vector3(q.x, 0f, q.z), new Vector3(p.x, 0f, p.z)) < 0.5f) return;
        points.Add(new Vector3(p.x, 0f, p.z));
        Debug.Log("[NavMeshEval] Probe point " + tag + ": " + p);
    }

    // MonsterKnock.kLair (public static readonly), with the documented
    // fallback from the class comment if reflection fails.
    private Vector3 MonsterLair()
    {
        System.Type t = FindType("MonsterKnock");
        if (t != null)
        {
            System.Reflection.FieldInfo f = t.GetField("kLair",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (f != null) return (Vector3)f.GetValue(null);
        }
        return new Vector3(-3.5f, 0f, -10.5f);
    }

    // DoorFront object if present, else the DoorController's DoorCenter.
    private Vector3 DoorFrontPosition()
    {
        GameObject df = GameObject.Find("DoorFront");
        if (df != null) return df.transform.position;
        GameObject door = GameObject.Find("Door_Player");
        if (door != null)
        {
            Component dc = door.GetComponent("DoorController") as Component;
            if (dc != null)
            {
                System.Reflection.PropertyInfo p = dc.GetType().GetProperty("DoorCenter");
                if (p != null) return (Vector3)p.GetValue(dc, null);
            }
        }
        return new Vector3(-6f, 0f, 7.5f);
    }

    // PHASE 8 (Worker C) — one footprint-probe route: SamplePosition
    // both ends (2 m), CalculatePath, and check EVERY corner of a
    // COMPLETE path against VillageColliders.CanMoveTo(corner, 0.45f)
    // (reflection — the test assembly cannot reference game classes).
    // Corners inside a footprint are recorded in `bad` as
    // "<label> corner <i> <pos>". An incomplete route logs and counts
    // nothing (route gaps belong to the main verdict, not this probe).
    private void CheckRouteCorners(Vector3 from, Vector3 to, string label,
        ref int cornersChecked, ref int insideCount, System.Collections.Generic.List<string> bad)
    {
        NavMeshHit fromHit, toHit;
        if (!NavMesh.SamplePosition(new Vector3(from.x, 1.0f, from.z), out fromHit, 2.0f, NavMesh.AllAreas)
            || !NavMesh.SamplePosition(new Vector3(to.x, 1.0f, to.z), out toHit, 2.0f, NavMesh.AllAreas))
        {
            Debug.Log("[NavMeshEval] FOOTPRINT PROBE route " + label + " NOT ATTEMPTED — an endpoint is off the mesh");
            return;
        }
        NavMeshPath path = new NavMeshPath();
        if (!NavMesh.CalculatePath(fromHit.position, toHit.position, NavMesh.AllAreas, path)
            || path.status != NavMeshPathStatus.PathComplete)
        {
            Debug.Log("[NavMeshEval] FOOTPRINT PROBE route " + label + " INCOMPLETE (status=" + path.status
                + ", corners=" + path.corners.Length + ") — no corners to check (route gap, see VERDICT)");
            return;
        }
        System.Type colliders = FindType("VillageColliders");
        System.Reflection.MethodInfo canMoveTo = colliders != null
            ? colliders.GetMethod("CanMoveTo", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            : null;
        if (canMoveTo == null)
        {
            Assert.Fail("FOOTPRINT PROBE cannot run: VillageColliders.CanMoveTo missing - the runtime contract does not match");
        }
        for (int i = 0; i < path.corners.Length; i++)
        {
            cornersChecked++;
            bool walkable = (bool)canMoveTo.Invoke(null, new object[] { path.corners[i], 0.45f });
            if (!walkable)
            {
                insideCount++;
                string entry = label + " corner " + i + " " + path.corners[i];
                bad.Add(entry);
                Debug.Log("[NavMeshEval] FOOTPRINT PROBE: " + entry + " is inside a footprint (CanMoveTo 0.45 m false)");
            }
        }
        Debug.Log("[NavMeshEval] FOOTPRINT PROBE route " + label + ": path COMPLETE, corners="
            + path.corners.Length + ", inside footprints=" + (bad.Count) + " (running total)");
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
}
