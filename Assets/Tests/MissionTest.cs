using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 7 (2026-12-05) - Mission chain test: day -> dawn through the
/// real MissionManager / DialogueManager / TorchController / GameManager
/// wiring, end to end (Audit Phase 7 exit: "a playable mission chain,
/// day -> night -> dawn").
///
/// The test assembly CANNOT reference game classes directly (CS0246),
/// so everything here is REFLECTION ONLY, exactly like
/// ScreenshotTest.cs (FindType / FindComponent and property / method
/// reads off the live components). The public API contract below is
/// FIXED - the parallel runtime worker writes MissionManager.cs and
/// DialogueManager.cs against the same names, and the coordinator
/// verifies they match at merge. If a name below is missing, the test
/// FAILS LOUDLY naming the member (that is a merge mismatch, not a
/// test bug):
///   MissionManager: Instance, MissionsStarted, CurrentMissionId,
///     CurrentObjectiveText, MissionsCompletedCount, TotalMissions (=6),
///     WarningHeeded, SuppliesCollected, IsMissionComplete(id),
///     StartMissions(), OnDusk(), OnNightStart(), OnDawn().
///     Mission ids: mukhiya, supplies, pujari, meera, lockin, survive.
///   DialogueManager: IsDialogueActive, IsChoiceActive, Advance(),
///     Choose(int).
///   TorchController: BatteryLevel, MaxBattery, AddBattery(float),
///     SetBatteryLevel(float), Toggle(), IsOn.
///   GameManager: fields missions / dialogue / torch / playerDoor,
///     TryInteract(), ToggleLock(), Survived(), IsOver.
///   DoorController: DoorCenter, IsLocked.
///   Pickup: Collect(). Pickups: Pickup_Food / Pickup_Water /
///     Pickup_Medicine / Pickup_Battery (Khana / Paani / Dawai / Battery).
///   MobileControls: private centerText / objectiveText / subtitleText.
///
/// The chain drives dusk / night / dawn itself (OnDusk / OnNightStart
/// / OnDawn invoked by reflection), so it does NOT depend on the
/// DayNightCycle clock - the cycle's dayLength is pinned to 10000 at
/// test start so a natural phase change cannot fire mid-chain.
/// NPC positions are read LIVE at interaction time (Meera wanders;
/// Pujari patrols), never hardcoded. Every wait loop is capped and
/// every step asserts with the actual state in the message.
/// </summary>
public class MissionTest
{
    private GameObject m_player;
    private Camera m_cam;
    private object m_gm;
    private object m_missions;
    private object m_dialogue;
    private object m_torch;
    private Component m_ui;

    [UnityTest]
    public IEnumerator MissionChainDayToDawn()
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
        Assert.IsNotNull(GameObject.Find("ModelsLoaded"),
            "ModelsLoaded never appeared within 150 s - the full build did not complete");
        Debug.Log("[MissionTest] Waited " + modelWait + "s for models; loaded=true");
        yield return new WaitForSeconds(1.5f);

        m_player = GameObject.Find("Player");
        Assert.IsNotNull(m_player, "Player not found in Main scene");
        m_cam = Camera.main;
        Assert.IsNotNull(m_cam, "Main Camera not found in Main scene");

        m_gm = FindComponent("GameManager");
        Assert.IsNotNull(m_gm, "GameManager not found in Main scene");
        m_missions = GetFieldObject(m_gm, "missions", "MissionManager");
        m_dialogue = GetFieldObject(m_gm, "dialogue", "DialogueManager");
        m_torch = GetFieldObject(m_gm, "torch", "TorchController");
        m_ui = FindComponent("MobileControls");
        Assert.IsNotNull(m_ui, "MobileControls not found in Main scene");

        // Freeze the clock: the chain drives dusk / night / dawn itself
        // (OnDusk / OnNightStart / OnDawn below), so a natural phase
        // change must not fire mid-chain. dayLength is 120 in the
        // Phase 7 build - long, but the model load + chain can still
        // outrun it on a slow CI run.
        Component cycle = FindComponent("DayNightCycle");
        if (cycle != null)
        {
            FieldInfo dayLen = cycle.GetType().GetField("dayLength");
            if (dayLen != null)
            {
                dayLen.SetValue(cycle, 10000f);
                Debug.Log("[MissionTest] DayNightCycle.dayLength pinned to 10000 - the chain drives the clock");
            }
            else
            {
                Debug.LogWarning("[MissionTest] DayNightCycle.dayLength field missing - natural dusk may fire mid-chain");
            }
        }

        // The intro starts missions ~1 s after the core gate.
        float wait = 0f;
        while (!MissionBool("MissionsStarted") && wait < 60f)
        {
            yield return new WaitForSeconds(0.5f);
            wait += 0.5f;
        }
        Assert.IsTrue(MissionBool("MissionsStarted"),
            "Missions never started within 60 s after ModelsLoaded (MissionsStarted stayed false) - the intro did not fire StartMissions");
        Debug.Log("[MissionTest] Missions started after " + wait.ToString("F1")
            + "s; current=" + MissionString("CurrentMissionId"));

        // 1. First mission is the Mukhiya warning.
        Assert.AreEqual("mukhiya", MissionString("CurrentMissionId"),
            "First mission is not mukhiya (current=" + MissionString("CurrentMissionId") + ")");
        string obj0 = MissionString("CurrentObjectiveText");
        Assert.IsTrue(obj0 != null && obj0.ToLowerInvariant().Contains("mukhiya"),
            "First objective does not mention Mukhiya (objective=\"" + obj0 + "\")");

        // 2. Mukhiya: talk, take the warning choice (option 0).
        yield return TalkToNpc("Mukhiya", "mukhiya", true);
        Assert.IsTrue(MissionBool("WarningHeeded"),
            "WarningHeeded is false after choosing option 0 with Mukhiya - the choice did not register");
        Assert.IsTrue(MissionComplete("mukhiya"),
            "mukhiya mission did not complete after the warning choice (current=" + MissionString("CurrentMissionId") + ")");
        Assert.AreEqual("supplies", MissionString("CurrentMissionId"),
            "Current mission after mukhiya is not supplies (current=" + MissionString("CurrentMissionId") + ")");

        // 3. Supplies: collect all four pickups via the real Collect().
        string[] pickupNames = { "Pickup_Food", "Pickup_Water", "Pickup_Medicine", "Pickup_Battery" };
        foreach (string pn in pickupNames)
        {
            GameObject pgo = GameObject.Find(pn);
            Assert.IsNotNull(pgo, "Pickup missing: " + pn + " - the village did not spawn it");
            Component pickup = pgo.GetComponent("Pickup") as Component;
            Assert.IsNotNull(pickup, "Pickup component missing on " + pn);
            MethodInfo collect = pickup.GetType().GetMethod("Collect");
            Assert.IsNotNull(collect, "Pickup.Collect missing on " + pn);
            collect.Invoke(pickup, null);
            yield return null;
            Debug.Log("[MissionTest] Collected " + pn
                + " supplies=" + MissionInt("SuppliesCollected"));
        }
        Assert.AreEqual(4, MissionInt("SuppliesCollected"),
            "SuppliesCollected is not 4 after collecting all four pickups (was " + MissionInt("SuppliesCollected") + ")");
        Assert.IsTrue(MissionComplete("supplies"),
            "supplies mission did not complete after 4 pickups (current=" + MissionString("CurrentMissionId") + ")");
        Assert.AreEqual("pujari", MissionString("CurrentMissionId"),
            "Current mission after supplies is not pujari (current=" + MissionString("CurrentMissionId") + ")");

        // 4. Pujari: talk, run the dialogue to its end.
        yield return TalkToNpc("Pujari", "pujari", false);
        Assert.IsTrue(MissionComplete("pujari"),
            "pujari mission did not complete after the dialogue (current=" + MissionString("CurrentMissionId") + ")");
        Assert.AreEqual("meera", MissionString("CurrentMissionId"),
            "Current mission after pujari is not meera (current=" + MissionString("CurrentMissionId") + ")");

        // 5. Meera: talk (she wanders - her position is read live).
        yield return TalkToNpc("Meera", "meera", false);
        Assert.IsTrue(MissionComplete("meera"),
            "meera mission did not complete after the dialogue (current=" + MissionString("CurrentMissionId") + ")");
        Debug.Log("[MissionTest] After Meera: current=" + MissionString("CurrentMissionId")
            + " completed=" + MissionInt("MissionsCompletedCount") + "/" + MissionInt("TotalMissions"));

        // 9. Screenshot right after step 5: the chain so far, in frame.
        // NOTE: Camera.Render to a RenderTexture captures the 3D view
        // only - the ScreenSpaceOverlay HUD (objective + subtitle) is
        // NOT in the PNG (same limit as every existing test shot). The
        // objective + subtitle text are logged here instead, and the
        // objective is asserted at every step above.
        yield return null;
        yield return null;
        string shot = RenderScreenshot(m_cam, "mission-chain.png", 960, 540);
        Assert.IsNotNull(shot, "mission-chain.png failed to render");
        Assert.IsTrue(File.Exists(shot), "mission-chain.png missing: " + shot);
        Debug.Log("[MissionTest] mission-chain.png objective=\"" + MissionString("CurrentObjectiveText")
            + "\" subtitle=\"" + ReadUiText("subtitleText") + "\"");

        // 6. Torch battery: fresh 100, refused at 0, works after charge.
        float batt0 = TorchFloat("BatteryLevel");
        Debug.Log("[MissionTest] Torch battery fresh: " + batt0.ToString("F1")
            + " (max " + TorchFloat("MaxBattery").ToString("F1") + ")");
        Assert.AreEqual(100f, batt0, 0.01f,
            "Torch battery is not 100 on a fresh load (was " + batt0.ToString("F1") + ") - something drained it before the test");
        InvokeTorch("SetBatteryLevel", 0f);
        InvokeTorch("Toggle");
        yield return null;
        Assert.IsFalse(TorchBool("IsOn"),
            "Torch turned ON at 0 battery - the empty-battery refusal is missing");
        InvokeTorch("AddBattery", 100f);
        float batt1 = TorchFloat("BatteryLevel");
        Debug.Log("[MissionTest] Torch battery after AddBattery(100): " + batt1.ToString("F1"));
        InvokeTorch("Toggle");
        yield return null;
        Assert.IsTrue(TorchBool("IsOn"),
            "Torch did not turn ON after AddBattery(100) (battery=" + batt1.ToString("F1") + ")");

        // 7. Dusk / lock-in: drive dusk, go inside, lock the door, night.
        InvokeMission("OnDusk");
        yield return null;
        Assert.AreEqual("lockin", MissionString("CurrentMissionId"),
            "OnDusk did not advance to lockin (current=" + MissionString("CurrentMissionId") + ")");
        m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
        yield return null;
        object door = GetFieldObject(m_gm, "playerDoor", "DoorController");
        Vector3 doorCenter = (Vector3)door.GetType().GetProperty("DoorCenter").GetValue(door, null);
        m_player.transform.position = new Vector3(doorCenter.x + 1.0f, 0.5f, doorCenter.z);
        yield return null;
        yield return null;
        InvokeGm("ToggleLock");
        yield return null;
        bool locked = (bool)door.GetType().GetProperty("IsLocked").GetValue(door, null);
        Assert.IsTrue(locked,
            "Door is not locked after ToggleLock next to the door (player at " + m_player.transform.position
            + ", door centre " + doorCenter + ")");
        // COORDINATOR FIX: the lock-in mission completes only when the
        // player is INSIDE the house with the door locked
        // (MissionManager.CheckLockin). DoorCenter + 1 m east is OUTSIDE
        // the east wall by construction (DoorCenter.x is the hut's east
        // face, so +1 m is half-extents + 1 m from the centre), so
        // OnNightStart here would leave lockin incomplete and fail the
        // chain. Step back inside first — that is also the real play:
        // lock the door from inside, then night falls.
        m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
        yield return null;
        InvokeMission("OnNightStart");
        yield return null;
        Assert.IsTrue(MissionComplete("lockin"),
            "lockin mission did not complete after OnNightStart with the door locked (current="
            + MissionString("CurrentMissionId") + ")");

        // 8. Dawn: back inside, dawn breaks, Survived() ends the night.
        m_player.transform.position = new Vector3(-9f, 0.5f, 6f);
        yield return null;
        InvokeMission("OnDawn");
        yield return null;
        Assert.IsTrue(MissionComplete("survive"),
            "survive mission did not complete after OnDawn (current=" + MissionString("CurrentMissionId") + ")");
        InvokeGm("Survived");
        yield return null;
        yield return null;
        string centre = ReadUiText("centerText");
        Debug.Log("[MissionTest] Centre text after Survived: \"" + centre + "\"");
        Assert.IsTrue(centre != null && centre.Contains("SUBAH HO GAYI"),
            "Centre text after Survived does not contain SUBAH HO GAYI (was \"" + centre + "\")");
        string objEnd = MissionString("CurrentObjectiveText");
        int done = MissionInt("MissionsCompletedCount");
        int total = MissionInt("TotalMissions");
        Debug.Log("[MissionTest] Ending: objective=\"" + objEnd + "\" completed=" + done + "/" + total
            + " warningHeeded=" + MissionBool("WarningHeeded") + " endingKind=" + MissionString("GetEndingKind"));
        Assert.AreEqual(6, total,
            "TotalMissions is not 6 (was " + total + ") - the mission contract changed");
        Assert.AreEqual(6, done,
            "Not all missions completed at dawn (completed " + done + "/" + total + ")");
        Assert.IsTrue(MissionBool("WarningHeeded"),
            "WarningHeeded is false at dawn - the good ending requires the Mukhiya warning heeded");
        Assert.AreEqual("good", MissionString("GetEndingKind"),
            "Ending kind is not good after all missions + warning heeded (was \"" + MissionString("GetEndingKind") + "\")");
        Assert.IsTrue(IsGoodEndingText(objEnd),
            "Final objective does not read as the good ending (was \"" + objEnd + "\")");
        Assert.IsTrue(GmBool("IsOver"),
            "GameManager.IsOver is false after Survived - the game did not end at dawn");

        Debug.Log("[MissionTest] PASS - mission chain day to dawn complete (6/6, warning heeded, good ending)");
        yield return null;
    }

    // Teleport next to the NPC's LIVE position, press ACTION through
    // the real TryInteract path, and run the dialogue to its end.
    // expectChoice (Mukhiya only): Advance until the choice appears,
    // then Choose(0). Otherwise: Advance until the dialogue closes
    // (a choice appearing mid-way is taken with Choose(0) so the
    // chain never stalls on an unexpected prompt).
    private IEnumerator TalkToNpc(string npcName, string missionId, bool expectChoice)
    {
        GameObject npc = GameObject.Find(npcName);
        Assert.IsNotNull(npc, "NPC not found: " + npcName + " - cannot run the " + missionId + " mission");
        Vector3 npcPos = npc.transform.position;
        TeleportNearNpc(npcName, npcPos);
        yield return null;
        InvokeGm("TryInteract");
        yield return null;
        Assert.IsTrue(DialogueBool("IsDialogueActive"),
            "No dialogue started with " + npcName + " (player at " + m_player.transform.position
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
                "Mukhiya dialogue never offered a choice after " + advances
                + " Advance calls - the warning choice never appeared");
            InvokeDialogueChoice(0);
            yield return null;
            Debug.Log("[MissionTest] " + npcName + ": choice 0 taken after " + advances + " advances");
            // COORDINATOR FIX: choosing opens a one-line REPLY dialogue
            // whose onComplete fires the mission ("lines -> choice ->
            // reply -> complete"). Run it to its end here, or the
            // mukhiya mission never completes and the chain fails on
            // the very next assert. (The non-choice branch below
            // already loops until the dialogue closes, so it needs
            // no change.)
            int replyAdvances = 0;
            while (DialogueBool("IsDialogueActive") && replyAdvances < 12)
            {
                InvokeDialogue("Advance");
                replyAdvances++;
                yield return null;
            }
            Assert.IsFalse(DialogueBool("IsDialogueActive"),
                "Mukhiya reply dialogue still active after " + replyAdvances
                + " Advance calls - the warning reply never closed");
        }
        else
        {
            while (DialogueBool("IsDialogueActive") && advances < 12)
            {
                if (DialogueBool("IsChoiceActive"))
                {
                    InvokeDialogueChoice(0);
                    Debug.Log("[MissionTest] " + npcName + ": unexpected choice taken with option 0");
                }
                else
                {
                    InvokeDialogue("Advance");
                }
                advances++;
                yield return null;
            }
            Assert.IsFalse(DialogueBool("IsDialogueActive"),
                npcName + " dialogue still active after " + advances
                + " Advance calls - it never closed");
            Debug.Log("[MissionTest] " + npcName + ": dialogue closed after " + advances + " advances");
        }
    }

    // Stand 1.2-1.5 m from the NPC's live position. Candidates, in
    // order: toward the builder's static NPC spot first (the head
    // GameManager.TryInteract measured to npcMukhiyaPos /
    // npcMeeraPos / npcPujariPos, so the player must be close to BOTH
    // the live NPC and its static spot), then toward the village
    // centre, then the four compass offsets. A candidate must clear
    // the door (2 m) and every live pickup (3 m) so neither steals
    // the ACTION press (door wins < 1.5 m, pickups < 2.8 m).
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
        System.Collections.Generic.List<Vector3> candidates = new System.Collections.Generic.List<Vector3>();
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
        object doorObj = null;
        try
        {
            FieldInfo doorF = m_gm.GetType().GetField("playerDoor");
            doorObj = doorF != null ? doorF.GetValue(m_gm) : null;
            if (doorObj != null)
            {
                doorCenter = (Vector3)doorObj.GetType().GetProperty("DoorCenter").GetValue(doorObj, null);
                hasDoor = true;
            }
        }
        catch (System.Exception) { hasDoor = false; }
        System.Collections.Generic.List<Vector3> pickupPos = new System.Collections.Generic.List<Vector3>();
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
        Debug.Log("[MissionTest] Teleported next to " + npcName + ": npc=" + npcPos
            + " player=" + m_player.transform.position
            + (hasStatic ? (" staticSpot=" + staticSpot) : " (no static spot)"));
    }

    private static float FlatDist(Vector3 a, Vector3 b)
    {
        return new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }

    // The good-ending objective line is the runtime worker's wording -
    // the contract fixes the MEANING (all missions done + warning
    // heeded), not the exact string. Check for the dawn / survival
    // markers; the counts + WarningHeeded + GetEndingKind asserts
    // above carry the exact proof.
    private static bool IsGoodEndingText(string objective)
    {
        if (string.IsNullOrEmpty(objective)) return false;
        string lower = objective.ToLowerInvariant();
        return lower.Contains("subah") || lower.Contains("bach") || lower.Contains("surviv") || lower.Contains("jeet");
    }

    // ---- Reflection accessors (fail loudly, naming the member) ----

    private bool MissionBool(string prop)
    {
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "MissionManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_missions, null);
    }

    private string MissionString(string prop)
    {
        // GetEndingKind is a METHOD, the rest are properties.
        if (prop == "GetEndingKind")
        {
            MethodInfo m = m_missions.GetType().GetMethod("GetEndingKind");
            Assert.IsNotNull(m, "MissionManager.GetEndingKind method missing - the runtime contract does not match");
            object r = m.Invoke(m_missions, null);
            return r != null ? r.ToString() : null;
        }
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "MissionManager." + prop + " property missing - the runtime contract does not match");
        object v = p.GetValue(m_missions, null);
        return v != null ? v.ToString() : null;
    }

    private int MissionInt(string prop)
    {
        PropertyInfo p = m_missions.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "MissionManager." + prop + " property missing - the runtime contract does not match");
        return (int)p.GetValue(m_missions, null);
    }

    private bool MissionComplete(string id)
    {
        MethodInfo m = m_missions.GetType().GetMethod("IsMissionComplete");
        Assert.IsNotNull(m, "MissionManager.IsMissionComplete method missing - the runtime contract does not match");
        return (bool)m.Invoke(m_missions, new object[] { id });
    }

    private void InvokeMission(string method)
    {
        MethodInfo m = m_missions.GetType().GetMethod(method);
        Assert.IsNotNull(m, "MissionManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_missions, null);
    }

    private bool DialogueBool(string prop)
    {
        PropertyInfo p = m_dialogue.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "DialogueManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_dialogue, null);
    }

    private void InvokeDialogue(string method)
    {
        MethodInfo m = m_dialogue.GetType().GetMethod(method);
        Assert.IsNotNull(m, "DialogueManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_dialogue, null);
    }

    private void InvokeDialogueChoice(int index)
    {
        MethodInfo m = m_dialogue.GetType().GetMethod("Choose");
        Assert.IsNotNull(m, "DialogueManager.Choose method missing - the runtime contract does not match");
        m.Invoke(m_dialogue, new object[] { index });
    }

    private float TorchFloat(string prop)
    {
        PropertyInfo p = m_torch.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "TorchController." + prop + " property missing - the runtime contract does not match");
        return (float)p.GetValue(m_torch, null);
    }

    private bool TorchBool(string prop)
    {
        PropertyInfo p = m_torch.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "TorchController." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_torch, null);
    }

    private void InvokeTorch(string method)
    {
        MethodInfo m = m_torch.GetType().GetMethod(method);
        Assert.IsNotNull(m, "TorchController." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_torch, null);
    }

    private void InvokeTorch(string method, float arg)
    {
        MethodInfo m = m_torch.GetType().GetMethod(method);
        Assert.IsNotNull(m, "TorchController." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_torch, new object[] { arg });
    }

    private void InvokeGm(string method)
    {
        MethodInfo m = m_gm.GetType().GetMethod(method);
        Assert.IsNotNull(m, "GameManager." + method + " method missing - the runtime contract does not match");
        m.Invoke(m_gm, null);
    }

    private bool GmBool(string prop)
    {
        PropertyInfo p = m_gm.GetType().GetProperty(prop);
        Assert.IsNotNull(p, "GameManager." + prop + " property missing - the runtime contract does not match");
        return (bool)p.GetValue(m_gm, null);
    }

    // Private MobileControls Text field (centerText / objectiveText /
    // subtitleText). Lenient: returns "" when the field is absent, so
    // the CALLER's assert reports the actual (empty) text.
    private string ReadUiText(string fieldName)
    {
        FieldInfo f = m_ui.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null)
        {
            Debug.LogWarning("[MissionTest] MobileControls." + fieldName + " field missing - cannot read the text");
            return "";
        }
        UnityEngine.UI.Text t = f.GetValue(m_ui) as UnityEngine.UI.Text;
        if (t == null) return "";
        return t.text != null ? t.text : "";
    }

    private object GetFieldObject(object owner, string fieldName, string typeName)
    {
        FieldInfo f = owner.GetType().GetField(fieldName);
        Assert.IsNotNull(f, owner.GetType().Name + "." + fieldName + " field missing - the Phase 7 wiring did not add it");
        object v = f.GetValue(owner);
        Assert.IsNotNull(v, owner.GetType().Name + "." + fieldName + " is null - the Phase 7 wiring did not assign the " + typeName);
        return v;
    }

    // Same synchronous render as SizeCheckTest (Camera.Render to a
    // RenderTexture) - works in the headless CI editor.
    private string RenderScreenshot(Camera cam, string fileName, int width, int height)
    {
        try
        {
            RenderTexture rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            RenderTexture prev = cam.targetTexture;
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = prev;
            RenderTexture.active = rt;
            Texture2D tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            rt.Release();
            Object.Destroy(rt);
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestScreenshots");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log("[MissionTest] Screenshot saved: " + path);
            return path;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("Mission screenshot render failed: " + e.Message);
            return null;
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
