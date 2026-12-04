using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 5 (2026-12-04): RUN / CROUCH are hold buttons — MobileControls
/// .AddHold wires PointerDown / PointerUp / PointerExit on an EventTrigger
/// to set PlayerController.runHeld / crouchHeld. This test proves the
/// wiring end-to-end on the real HUD: firing the trigger's PointerDown
/// sets the flag, PointerExit clears it (finger slides off the button),
/// and PointerUp clears it (finger lifts). No code change was needed —
/// all three entries were already wired; the test exists so a future
/// refactor cannot silently drop one.
/// NOT verified here (cannot be, headless): a real multitouch
/// touch-cancel on a device. Unity's StandaloneInputModule processes
/// TouchPhase.Canceled in the same release branch as TouchPhase.Ended,
/// which sends PointerUp through the EventSystem, so a cancel also
/// clears the flag — but that is engine behaviour, not something this
/// test injects. A real-phone check (hold RUN, take an incoming call,
/// confirm Nilesh stops) is still open. PlayerController also clears
/// both flags when input is disabled, as defence in depth.
/// The test assembly cannot reference game classes (CS0246), so the
/// PlayerController flags are read by name + reflection.
/// </summary>
public class HoldButtonTest
{
    [UnityTest]
    public IEnumerator RunAndCrouchHoldClearOnExitAndUp()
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
        Debug.Log("[HoldButtonTest] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1f);

        GameObject player = GameObject.Find("Player");
        Assert.IsNotNull(player, "Player not found in Main scene");
        Component pc = player.GetComponent("PlayerController");
        Assert.IsNotNull(pc, "PlayerController not found");
        FieldInfo runField = pc.GetType().GetField("runHeld");
        FieldInfo crouchField = pc.GetType().GetField("crouchHeld");
        Assert.IsNotNull(runField, "PlayerController.runHeld field missing");
        Assert.IsNotNull(crouchField, "PlayerController.crouchHeld field missing");

        CheckHoldButton("RunBtn", pc, runField, "runHeld");
        yield return null;
        CheckHoldButton("CrouchBtn", pc, crouchField, "crouchHeld");

        Debug.Log("[HoldButtonTest] PASS — RUN + CROUCH hold, exit and up all set/clear their flags");
        yield return null;
    }

    private static void CheckHoldButton(string buttonName, Component pc, FieldInfo flagField, string flagName)
    {
        GameObject btnGO = GameObject.Find(buttonName);
        Assert.IsNotNull(btnGO, buttonName + " not found — MobileControls did not build the HUD");
        EventTrigger trigger = btnGO.GetComponent<EventTrigger>();
        Assert.IsNotNull(trigger, buttonName + " has no EventTrigger — AddHold was not applied");
        Assert.IsNotNull(FindEntry(trigger, EventTriggerType.PointerDown),
            buttonName + " EventTrigger has no PointerDown entry");
        Assert.IsNotNull(FindEntry(trigger, EventTriggerType.PointerUp),
            buttonName + " EventTrigger has no PointerUp entry");
        Assert.IsNotNull(FindEntry(trigger, EventTriggerType.PointerExit),
            buttonName + " EventTrigger has no PointerExit entry — a finger sliding off would stick " + flagName);

        // Starts clear.
        Assert.IsFalse((bool)flagField.GetValue(pc),
            flagName + " is already true before any press");

        // Down sets it.
        Fire(trigger, EventTriggerType.PointerDown);
        Assert.IsTrue((bool)flagField.GetValue(pc),
            "PointerDown on " + buttonName + " did not set " + flagName
            + " — MobileControls.player may not be wired to the PlayerController");

        // Exit (finger slides off) clears it.
        Fire(trigger, EventTriggerType.PointerExit);
        Assert.IsFalse((bool)flagField.GetValue(pc),
            "PointerExit on " + buttonName + " did NOT clear " + flagName + " — the hold would stick");

        // Down again, then Up (finger lifts) clears it.
        Fire(trigger, EventTriggerType.PointerDown);
        Assert.IsTrue((bool)flagField.GetValue(pc),
            "Second PointerDown on " + buttonName + " did not set " + flagName);
        Fire(trigger, EventTriggerType.PointerUp);
        Assert.IsFalse((bool)flagField.GetValue(pc),
            "PointerUp on " + buttonName + " did NOT clear " + flagName);
    }

    private static EventTrigger.Entry FindEntry(EventTrigger trigger, EventTriggerType type)
    {
        foreach (EventTrigger.Entry e in trigger.triggers)
        {
            if (e.eventID == type) return e;
        }
        return null;
    }

    private static void Fire(EventTrigger trigger, EventTriggerType type)
    {
        EventTrigger.Entry entry = FindEntry(trigger, type);
        Assert.IsNotNull(entry, "Cannot fire " + type + " — entry missing");
        entry.callback.Invoke(new PointerEventData(EventSystem.current));
    }
}
