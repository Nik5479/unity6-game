using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 5 M7 (2026-12-04): the virtual joystick implemented
/// IPointerDown/IDrag/IPointerUp but NOT IPointerExitHandler — a finger
/// sliding OFF the disc left Value stuck at its last drag, so Nilesh kept
/// walking after the player let go. This test drives the real joystick
/// (built by MobileControls) with fabricated pointer events and proves:
///   (a) pointer down + drag moves Value off zero and moves the knob;
///   (b) pointer EXIT resets Value to zero and re-centres the knob;
///   (c) pointer UP still resets (the old path is not regressed);
///   (d) disabling the component mid-drag also resets (OnDisable safety).
/// The test assembly cannot reference game classes (CS0246), so the
/// joystick is driven by name + reflection, the same way CameraCollisionTest
/// drives CameraFollow. Real multitouch on a device cannot be injected
/// headless — the exit path is proven here by direct handler invocation,
/// and device behaviour is still open (see NOTES.md).
/// </summary>
public class JoystickStickTest
{
    [UnityTest]
    public IEnumerator PointerExitResetsJoystickAndPointerUpStillWorks()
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
        Debug.Log("[JoystickStickTest] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1f);

        GameObject joyGO = GameObject.Find("Joystick");
        Assert.IsNotNull(joyGO, "Joystick not found — MobileControls did not build the HUD");
        Component joy = joyGO.GetComponent("VirtualJoystick");
        Assert.IsNotNull(joy, "VirtualJoystick not found on the Joystick object");
        // COORDINATOR FIX (2026-12-04): joy is typed Component, which has
        // no .enabled — the enable/disable step below needs the Behaviour.
        Behaviour joyBehaviour = joy as Behaviour;
        Assert.IsNotNull(joyBehaviour, "VirtualJoystick is not a Behaviour");

        System.Type joyType = joy.GetType();
        // M7 fix: the component must now implement IPointerExitHandler.
        Assert.IsNotNull(joyType.GetInterface("IPointerExitHandler"),
            "VirtualJoystick does not implement IPointerExitHandler — the M7 fix is missing");
        PropertyInfo valueProp = joyType.GetProperty("Value");
        Assert.IsNotNull(valueProp, "VirtualJoystick.Value property missing");
        MethodInfo downMethod = joyType.GetMethod("OnPointerDown");
        MethodInfo dragMethod = joyType.GetMethod("OnDrag");
        MethodInfo upMethod = joyType.GetMethod("OnPointerUp");
        MethodInfo exitMethod = joyType.GetMethod("OnPointerExit");
        Assert.IsNotNull(downMethod, "VirtualJoystick.OnPointerDown missing");
        Assert.IsNotNull(dragMethod, "VirtualJoystick.OnDrag missing");
        Assert.IsNotNull(upMethod, "VirtualJoystick.OnPointerUp missing");
        Assert.IsNotNull(exitMethod, "VirtualJoystick.OnPointerExit missing — the M7 fix is missing");
        FieldInfo radiusField = joyType.GetField("radius");
        Assert.IsNotNull(radiusField, "VirtualJoystick.radius field missing");
        float radius = (float)radiusField.GetValue(joy);
        Assert.Greater(radius, 0f, "VirtualJoystick.radius must be positive");

        RectTransform joyRect = joyGO.GetComponent<RectTransform>();
        Assert.IsNotNull(joyRect, "Joystick has no RectTransform");
        // ScreenSpaceOverlay canvas: RectTransform.position is screen px.
        Vector2 centre = joyRect.position;
        // Knob is child 0 by construction (MobileControls.BuildUI).
        Assert.GreaterOrEqual(joyGO.transform.childCount, 1, "Joystick has no knob child");
        RectTransform knobRect = joyGO.transform.GetChild(0).GetComponent<RectTransform>();
        Assert.IsNotNull(knobRect, "Joystick knob (child 0) has no RectTransform");

        Vector2 dragOffset = new Vector2(30f, 20f);
        // FIXUP 3 (2026-12-04): the expectation must be computed in the
        // joystick's LOCAL space, not screen px. VirtualJoystick converts
        // the event through RectTransformUtility.ScreenPointToLocalPoint-
        // InRectangle — at CI's 640x480 the canvas scale factor is < 1,
        // so the local offset is LARGER than the screen offset (30,20)
        // becomes ~47,31 local, magnitude ~56 > radius 55, and the code
        // correctly normalises it to (0.83, 0.55). The first version of
        // this test expected dragOffset / radius = (0.55, 0.36) and
        // failed at line 100 — the CODE was right, the expectation was
        // in the wrong coordinate space. Compute the expectation with
        // the same conversion + the same clamp/dead-zone rules as the
        // code, so the assert holds at any screen size / scale factor.
        Vector2 dragLocal;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            joyRect, centre + dragOffset, null, out dragLocal);
        Vector2 expectedValue = dragLocal / radius;
        if (expectedValue.sqrMagnitude > 1f) expectedValue.Normalize();
        if (expectedValue.magnitude < 0.15f) expectedValue = Vector2.zero;
        Vector2 expectedKnob = expectedValue * radius;

        // (0) Starts centred.
        Assert.AreEqual(Vector2.zero, (Vector2)valueProp.GetValue(joy, null),
            "Joystick Value is not zero before any touch");

        // (a) Down + drag moves Value and the knob.
        PointerEventData downEvent = MakeEvent(centre + dragOffset);
        downMethod.Invoke(joy, new object[] { downEvent });
        Vector2 value = (Vector2)valueProp.GetValue(joy, null);
        Debug.Log("[JoystickStickTest] Value after down+drag: " + value
            + " (expected ~" + expectedValue + ")");
        Assert.Greater(value.magnitude, 0.3f,
            "Drag did not move the joystick Value (got " + value + ")");
        Assert.AreEqual(expectedValue.x, value.x, 0.05f,
            "Joystick Value.x wrong after drag (got " + value.x.ToString("F2")
            + ", expected ~" + expectedValue.x.ToString("F2") + ")");
        Assert.AreEqual(expectedValue.y, value.y, 0.05f,
            "Joystick Value.y wrong after drag (got " + value.y.ToString("F2")
            + ", expected ~" + expectedValue.y.ToString("F2") + ")");
        // Knob sits at Value * radius (local space) — compare against
        // the same local-space expectation, not the screen drag offset.
        Assert.AreEqual(expectedKnob.x, knobRect.anchoredPosition.x, 1f,
            "Knob did not follow the drag (x " + knobRect.anchoredPosition.x.ToString("F1") + ")");
        Assert.AreEqual(expectedKnob.y, knobRect.anchoredPosition.y, 1f,
            "Knob did not follow the drag (y " + knobRect.anchoredPosition.y.ToString("F1") + ")");

        // (b) M7: pointer EXIT (finger slides off the disc) resets.
        exitMethod.Invoke(joy, new object[] { MakeEvent(centre + new Vector2(200f, 0f)) });
        Assert.AreEqual(Vector2.zero, (Vector2)valueProp.GetValue(joy, null),
            "PointerExit did NOT reset the joystick Value — the M7 stick bug is still live");
        Assert.AreEqual(Vector2.zero, knobRect.anchoredPosition,
            "PointerExit did NOT re-centre the knob");

        // (c) Pointer UP still resets (old path, must not regress).
        downMethod.Invoke(joy, new object[] { MakeEvent(centre + dragOffset) });
        Assert.Greater(((Vector2)valueProp.GetValue(joy, null)).magnitude, 0.3f,
            "Second drag did not move the joystick Value");
        upMethod.Invoke(joy, new object[] { MakeEvent(centre + dragOffset) });
        Assert.AreEqual(Vector2.zero, (Vector2)valueProp.GetValue(joy, null),
            "PointerUp did NOT reset the joystick Value");
        Assert.AreEqual(Vector2.zero, knobRect.anchoredPosition,
            "PointerUp did NOT re-centre the knob");

        // (d) OnDisable safety: disabling mid-drag resets.
        downMethod.Invoke(joy, new object[] { MakeEvent(centre + dragOffset) });
        Assert.Greater(((Vector2)valueProp.GetValue(joy, null)).magnitude, 0.3f,
            "Third drag did not move the joystick Value");
        joyBehaviour.enabled = false;
        Assert.AreEqual(Vector2.zero, (Vector2)valueProp.GetValue(joy, null),
            "Disabling the joystick mid-drag did NOT reset the Value (OnDisable safety missing)");
        Assert.AreEqual(Vector2.zero, knobRect.anchoredPosition,
            "Disabling the joystick mid-drag did NOT re-centre the knob");
        joyBehaviour.enabled = true;
        Assert.AreEqual(Vector2.zero, (Vector2)valueProp.GetValue(joy, null),
            "Joystick Value is not zero after re-enable");

        Debug.Log("[JoystickStickTest] PASS — pointer exit, pointer up and disable all reset the stick");
        yield return null;
    }

    private static PointerEventData MakeEvent(Vector2 position)
    {
        // Overlay canvas: pressEventCamera is null; VirtualJoystick only
        // reads position + pressEventCamera.
        PointerEventData e = new PointerEventData(EventSystem.current);
        e.position = position;
        return e;
    }
}
