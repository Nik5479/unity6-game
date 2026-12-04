using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 6 (2026-12-05) — STREAMING-ORDER GUARD. LoadingGateTest proves
/// the input gate holds until CoreReady and the count is stable after
/// ModelsLoaded, but it cannot tell ring clones from core objects — the
/// streaming window (CoreReady -> ModelsLoaded) itself was unproven.
/// This test proves the order with STATIC TIMESTAMPS, not polling
/// timing (racy): VillageBuilder records CoreReadyTime at OpenCoreGate
/// and StreamStartTime/StreamEndTime around the STREAM group, all as
/// Time.realtimeSinceStartup on the main thread. It asserts:
///   (a) StreamStartTime >= CoreReadyTime — streaming never starts
///       before the gate opens;
///   (b) CoreReadyTime < StreamEndTime — the gate opened while
///       streaming was still in progress (the player was moving while
///       the ring + landmarks streamed in);
///   (c) ring-clone count (GameObjects named "*_Ring") is > 40 at
///       ModelsLoaded — the ring actually arrived. Exact count is 64:
///       72 CloneRingTree calls minus 8 keep-out skips ((0,21) gate,
///       (21,9) + (21,14) temple, (-21,9) + (-21,4) + (-21,-1) + (-21,14)
///       House_7/8 west clearing, Phase 6; (-21,-6) hero-mango crown
///       overlap, Phase 7). The > 40 bar leaves margin for a
///       failed far-variant fallback (hero trees still clone);
///   (d) Temple exists at ModelsLoaded — a STREAM-group landmark
///       (BuildNewModelsAsync) is present at full build.
/// The test assembly cannot reference game classes (CS0246), so the
/// VillageBuilder statics are read by reflection off the component on
/// the "GameManager" GameObject, the same way LoadingGateTest drives
/// PlayerController. LoadingGateTest is UNTOUCHED — none of its
/// assertions is weakened or duplicated here.
/// </summary>
public class StreamingTest
{
    [UnityTest]
    public IEnumerator StreamStartsAfterGateAndFinishesAfterIt()
    {
        if (!Application.isPlaying)
        {
            yield break;
        }

        yield return SceneManager.LoadSceneAsync("Main");

        // Wait for the FULL build (same 150 s cap as LoadingGateTest —
        // not loosened). The timestamps are read only after ModelsLoaded,
        // so no polling timing is involved in the proof.
        float wait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && wait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            wait += 0.5f;
        }
        Assert.IsNotNull(GameObject.Find("ModelsLoaded"),
            "ModelsLoaded never appeared within 150 s — the full build did not complete");
        Debug.Log("[StreamingTest] Full build took ~" + wait.ToString("F1") + "s");

        // VillageBuilder statics via reflection (see header).
        GameObject gm = GameObject.Find("GameManager");
        Assert.IsNotNull(gm, "GameManager GameObject not found in Main scene");
        Component vb = gm.GetComponent("VillageBuilder") as Component;
        Assert.IsNotNull(vb, "VillageBuilder component not found on GameManager");
        System.Type t = vb.GetType();
        float coreReadyTime = ReadStaticFloat(t, "CoreReadyTime");
        float streamStartTime = ReadStaticFloat(t, "StreamStartTime");
        float streamEndTime = ReadStaticFloat(t, "StreamEndTime");
        Debug.Log("[StreamingTest] CoreReadyTime=" + coreReadyTime.ToString("F2")
            + "s StreamStartTime=" + streamStartTime.ToString("F2")
            + "s StreamEndTime=" + streamEndTime.ToString("F2") + "s");

        // The milestones must all have been reached (a -1 means the
        // watchdog cut the build short before that milestone — the
        // streaming order cannot be proven for a cut-short build).
        Assert.Greater(coreReadyTime, 0f,
            "CoreReadyTime was never set (stuck at -1) — the core gate never opened");
        Assert.Greater(streamStartTime, 0f,
            "StreamStartTime was never set (stuck at -1) — the STREAM group never started");
        Assert.Greater(streamEndTime, 0f,
            "StreamEndTime was never set (stuck at -1) — the STREAM group never finished");

        // (a) Streaming never starts before the gate opens.
        Assert.GreaterOrEqual(streamStartTime, coreReadyTime,
            "STREAM group started (" + streamStartTime.ToString("F2") + "s) BEFORE the core gate opened ("
            + coreReadyTime.ToString("F2") + "s) — streaming ran before the player could move");
        // (b) The gate opened while streaming was still in progress.
        Assert.Greater(streamEndTime, streamStartTime,
            "STREAM group ended (" + streamEndTime.ToString("F2") + "s) before it started ("
            + streamStartTime.ToString("F2") + "s) — timestamps are inconsistent");
        Assert.Greater(streamEndTime, coreReadyTime,
            "STREAM group finished (" + streamEndTime.ToString("F2") + "s) before the core gate opened ("
            + coreReadyTime.ToString("F2") + "s) — the gate did NOT open while streaming was in progress");

        // (c) The ring actually arrived: count "*_Ring" clones under the
        // village root (names are src.name + "_Ring", CloneRingTree).
        var village = GameObject.Find("Village");
        Assert.IsNotNull(village, "Village root not found in Main scene");
        int ringClones = 0;
        foreach (Transform tr in village.GetComponentsInChildren<Transform>(true))
        {
            if (tr.name.EndsWith("_Ring")) ringClones++;
        }
        Debug.Log("[StreamingTest] Ring clones at ModelsLoaded: " + ringClones + " (expected 64)");
        Assert.Greater(ringClones, 40,
            "Too few ring clones at full build (" + ringClones + ", expected 64) — the jungle ring did not stream in");

        // (d) A STREAM-group landmark is present at full build.
        Assert.IsNotNull(GameObject.Find("Temple"),
            "Temple missing at ModelsLoaded — the STREAM group (NewModels) did not complete");

        Debug.Log("[StreamingTest] PASS — stream started at/after the gate, gate opened mid-stream, ring ("
            + ringClones + ") + Temple present at ModelsLoaded");
        yield return null;
    }

    private static float ReadStaticFloat(System.Type type, string fieldName)
    {
        FieldInfo f = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(f, "VillageBuilder." + fieldName + " field missing — Phase 6 timestamps not present");
        return (float)f.GetValue(null);
    }
}
