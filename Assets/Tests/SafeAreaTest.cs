using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 5 (2026-12-04): SafeAreaFitter was ALREADY wired on the HUD root
/// in MobileControls.BuildUI (the audit's "not wired" is stale at this
/// HEAD) — so this test verifies the wiring instead of re-implementing
/// it, and guards it against a future refactor dropping it:
///   (a) the "SafeArea" HUD root has a SafeAreaFitter component;
///   (b) its anchors match Screen.safeArea mapped to 0..1 (the fitter
///       actually ran — not just a component sitting idle);
///   (c) every HUD control (joystick + all buttons) lives under the
///       SafeArea root, so notches / rounded corners / gesture bars
///       cannot cover them.
/// The test asserts the MAPPING, not hardcoded anchors: on a device with
/// a notch the anchors are inset, on a notch-less CI screen they are
/// (0,0)-(1,1) — either way the fitter must have applied the live
/// safe area. Orientation-change re-fit (SafeAreaFitter.Update) cannot
/// be driven headless — no way to change Screen size in a test — so
/// that path is still open for a real device.
/// The test assembly cannot reference game classes (CS0246), so the
/// fitter is found by name.
/// </summary>
public class SafeAreaTest
{
    [UnityTest]
    public IEnumerator HudRootHasSafeAreaFitterAndAppliesSafeArea()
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
        Debug.Log("[SafeAreaTest] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1f);

        GameObject safeGO = GameObject.Find("SafeArea");
        Assert.IsNotNull(safeGO, "SafeArea HUD root not found — MobileControls did not build the HUD");
        Component fitter = safeGO.GetComponent("SafeAreaFitter");
        Assert.IsNotNull(fitter, "SafeArea HUD root has NO SafeAreaFitter — the audit M5 wiring is missing");
        RectTransform safeRect = safeGO.GetComponent<RectTransform>();
        Assert.IsNotNull(safeRect, "SafeArea has no RectTransform");

        // The HUD root must sit directly under the overlay canvas.
        Assert.IsNotNull(safeRect.parent, "SafeArea has no parent");
        Assert.AreEqual("MobileCanvas", safeRect.parent.name,
            "SafeArea is not a direct child of MobileCanvas (found parent '" + safeRect.parent.name + "')");

        // Anchors must equal the live safe area mapped to 0..1.
        Assert.Greater(Screen.width, 0, "Screen.width is 0 — no real screen in this run");
        Assert.Greater(Screen.height, 0, "Screen.height is 0 — no real screen in this run");
        Rect safe = Screen.safeArea;
        Vector2 expectMin = new Vector2(safe.position.x / Screen.width, safe.position.y / Screen.height);
        Vector2 expectMax = new Vector2(
            (safe.position.x + safe.size.x) / Screen.width,
            (safe.position.y + safe.size.y) / Screen.height);
        Debug.Log("[SafeAreaTest] Screen " + Screen.width + "x" + Screen.height
            + ", safeArea " + safe + ", anchors min " + safeRect.anchorMin + " max " + safeRect.anchorMax);
        Assert.AreEqual(expectMin.x, safeRect.anchorMin.x, 0.002f,
            "SafeArea anchorMin.x " + safeRect.anchorMin.x.ToString("F3")
            + " does not match safe area " + expectMin.x.ToString("F3") + " — the fitter did not apply");
        Assert.AreEqual(expectMin.y, safeRect.anchorMin.y, 0.002f,
            "SafeArea anchorMin.y " + safeRect.anchorMin.y.ToString("F3")
            + " does not match safe area " + expectMin.y.ToString("F3") + " — the fitter did not apply");
        Assert.AreEqual(expectMax.x, safeRect.anchorMax.x, 0.002f,
            "SafeArea anchorMax.x " + safeRect.anchorMax.x.ToString("F3")
            + " does not match safe area " + expectMax.x.ToString("F3") + " — the fitter did not apply");
        Assert.AreEqual(expectMax.y, safeRect.anchorMax.y, 0.002f,
            "SafeArea anchorMax.y " + safeRect.anchorMax.y.ToString("F3")
            + " does not match safe area " + expectMax.y.ToString("F3") + " — the fitter did not apply");

        // Every HUD control must live under the SafeArea root.
        string[] hudObjects = { "Joystick", "ActionBtn", "JumpBtn", "RunBtn",
            "CrouchBtn", "TorchBtn", "LockBtn", "Objective", "Subtitle" };
        foreach (string name in hudObjects)
        {
            GameObject go = GameObject.Find(name);
            Assert.IsNotNull(go, "HUD object '" + name + "' not found");
            Assert.IsTrue(go.transform.IsChildOf(safeRect),
                "HUD object '" + name + "' is NOT under the SafeArea root — a notch could cover it");
        }

        Debug.Log("[SafeAreaTest] PASS — SafeAreaFitter is wired, anchors match Screen.safeArea, "
            + hudObjects.Length + " HUD objects live under the safe area");
        yield return null;
    }
}
