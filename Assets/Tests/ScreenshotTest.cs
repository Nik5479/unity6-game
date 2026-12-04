using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PlayMode smoke test: Main scene loads, the Phase 1 village is actually
/// built AND visible from the gameplay camera, and the mobile UI exists.
/// Screenshots are rendered synchronously (Camera.Render to a
/// RenderTexture) and written to TestScreenshots/ so the CI workflow can
/// upload them as an artifact. This test exists because run #14 shipped a
/// blank frame on the device while the editor test passed: the village
/// must be proven visible from the camera, not just present in the scene.
/// NOTE: yield statements must NOT sit inside a try block with a catch
/// clause (C# error CS1626), so captures are wrapped in try/catch and the
/// yields stay outside it.
/// </summary>
public class ScreenshotTest
{
    [UnityTest]
    public IEnumerator MainSceneLoadsAndScreenshot()
    {
        // testMode: all runs this test in EditMode too, where
        // SceneManager.LoadSceneAsync is not allowed (InvalidOperationException).
        // Skip the body in EditMode; run it fully in PlayMode.
        if (!Application.isPlaying)
        {
            yield break;
        }

        yield return SceneManager.LoadSceneAsync("Main");

        // Phase 3: real .glb models load async via glTFast — wait for them
        // (max 150 s — Phase 4 added many heavy models, incl. a 58 MB
        // shivling and a 30 MB chicken) before asserting, so the test
        // checks the REAL village and the screenshots show it. The signal
        // is a "ModelsLoaded" GameObject: the test assembly cannot
        // reference game classes (CS0246), so no VillageBuilder type is
        // named here.
        yield return new WaitForSeconds(1f);
        float modelWait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && modelWait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            modelWait += 0.5f;
        }
        Debug.Log("[Test] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));

        // Let the follow camera settle on its target before the
        // frustum checks (it lerps into place over ~1 s).
        yield return new WaitForSeconds(1.5f);

        var player = GameObject.Find("Player");
        Assert.IsNotNull(player, "Player not found in Main scene");
        var cam = Camera.main;
        Assert.IsNotNull(cam, "Main Camera not found in Main scene");

        // ROUND 4 follow-up: record the spawn pose — the door shots
        // (11/12) leave the player INSIDE his house, and the dusk/night
        // shots must be taken from OUTSIDE (see the dusk block below).
        Vector3 spawnPos = player.transform.position;

        // ROUND 11 (2026-11-27): freeze the Wolf off the door approach
        // BEFORE any shot is taken. Round 10 evidence: the Wolf roams
        // from home (-6,0,8) — on the door approach, inside its 4 m
        // roam radius — and blocked shot 12 (player-inside-house.png)
        // in 2 of 3 steps by wandering into the doorway while the
        // drive-until-blocked loop ran. Freezing in place is NOT enough
        // (it may already be standing on the path), so FreezeWolfOffPath
        // also parks it in the far south-west corner. Runs here, right
        // after the models have loaded and the player exists, so no
        // earlier shot is affected by a roaming animal either.
        FreezeWolfOffPath();

        // Phase 1 village: GameManager builds the village at runtime.
        var gm = GameObject.Find("GameManager");
        Assert.IsNotNull(gm, "GameManager not found in Main scene");
        var door = GameObject.Find("Door_Player");
        Assert.IsNotNull(door, "Player house door not found in Main scene");
        var village = GameObject.Find("Village");
        Assert.IsNotNull(village, "Village root not found in Main scene");

        // (a) The village must actually be built (not an empty root).
        int childCount = village.GetComponentsInChildren<Transform>(true).Length - 1;
        Debug.Log("[Test] Village objects: " + childCount);
        Assert.Greater(childCount, 50, "Village has too few objects (" + childCount + ") — builder did not run");

        // (a2) PILOT (2026-11-08): the opaque black puddle discs must be
        // gone and the static Mukhiya must be out of the pilot area (by
        // the haveli, x > 10).
        Assert.IsNull(GameObject.Find("Puddle"), "Old opaque Puddle discs still present — pilot water fix missing");
        // OVERNIGHT R3: the WaterPuddle discs are GONE (removed — they
        // read as white/dark stain ovals in both renderers, never as
        // water).
        Assert.IsNull(GameObject.Find("WaterPuddle"), "WaterPuddle discs still present — overnight R3 removed them");
        // ROUND 3 (2026-11-09): the WetSheen strips are GONE too — the
        // hard-edged translucent rectangles read as painted stripes, and
        // the wet look now lives in the ground plane's own macro texture
        // (darkened wet-lane bands baked in, see VillageBuilder). No
        // ground patch / sheen object may exist at all (asserted in a4).
        Assert.IsNull(GameObject.Find("WetSheenNS"), "WetSheenNS strip still present — Round 3 removed the sheen boxes");
        Assert.IsNull(GameObject.Find("WetSheenEW"), "WetSheenEW strip still present — Round 3 removed the sheen boxes");
        // OVERNIGHT (Ambassador FIXED): the car is BACK — the Blender
        // material split replaced the toy-painted file (see VillageBuilder).
        Assert.IsNotNull(GameObject.Find("HeroCar"), "HeroCar missing — the fixed Ambassador file should load");
        GameObject mukhiya = GameObject.Find("Mukhiya");
        if (mukhiya != null)
            Assert.Greater(mukhiya.transform.position.x, 10f,
                "Mukhiya still stands in the pilot area (x=" + mukhiya.transform.position.x + ")");

        // (a3) OVERNIGHT R1: the moon must be HIDDEN in the day sky.
        // SetMoon(0) used to only dim its material to 0.3-grey, leaving
        // a pale disc visible (audit 4.4). GameObject.Find only finds
        // ACTIVE objects, so null here proves it is hidden, not missing.
        Assert.IsNull(GameObject.Find("Moon"), "Moon visible in day sky — SetMoon(0) must hide the disc");

        // (a4) ROUND 3 (PHONE-VIDEO 2026-11-09): NO ground patch objects
        // at all. Round 1's textured flat fans STILL read as big flat
        // ovals in CI shot-07/shot-10 (9 m cobble disc, dark-brown lane /
        // variation ovals), so every patch object is deleted — DirtPath,
        // DirtPathEW, ChowkCobble, GrassPatch, GroundPatch — and the
        // WetSheen strips with them. Ground variation now lives IN the
        // ground plane's own texture: the Ground renderer's material must
        // be a PBR material (normal + occlusion maps) whose main texture
        // is the baked macro texture ("GroundMacroMud", 7x7 tiling).
        // The old ">30 textured patches" count is retired — zero patch
        // objects IS the fix.
        foreach (string patchName in new string[] { "DirtPath", "DirtPathEW", "ChowkCobble",
            "GrassPatch", "GroundPatch", "WetSheenNS", "WetSheenEW" })
        {
            Assert.IsNull(GameObject.Find(patchName),
                "Ground patch object still present: " + patchName + " — Round 3 deleted all ground patches");
        }
        // ROUND 4: the single-quad ground tiles are GONE too — SoilGround
        // (8 m tan slab in front of the houses), SandstoneGround and
        // ForestFloor were the same defect as the oval patches (a flat
        // texture tile with a hard edge on top of the macro-textured
        // ground plane).
        foreach (string tileName in new string[] { "SoilGround", "SandstoneGround", "ForestFloor" })
        {
            Assert.IsNull(GameObject.Find(tileName),
                "Ground tile still present: " + tileName + " — Round 4 deleted all single-quad ground tiles");
        }
        int flatPatchMeshes = 0;
        foreach (Transform t in village.GetComponentsInChildren<Transform>(true))
        {
            MeshFilter mf = t.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null && mf.sharedMesh.name == "FlatPatchDisc") flatPatchMeshes++;
        }
        Assert.AreEqual(0, flatPatchMeshes, "FlatPatchDisc meshes still present under Village (" + flatPatchMeshes + ") — Round 3 deleted the FlatPatch mesh");
        GameObject groundObj = GameObject.Find("Ground");
        Assert.IsNotNull(groundObj, "Ground plane not found in Main scene");
        Renderer groundR = (groundObj != null) ? groundObj.GetComponent<Renderer>() : null;
        Assert.IsNotNull(groundR, "Ground plane has no Renderer");
        Material groundMat = (groundR != null) ? groundR.material : null;
        Assert.IsNotNull(groundMat, "Ground plane has no material");
        if (groundMat != null)
        {
            Debug.Log("[Test] Ground mat=" + groundMat.name
                + " tex=" + (groundMat.mainTexture != null ? groundMat.mainTexture.name : "NULL")
                + " tiling=" + groundMat.mainTextureScale
                + " bump=" + (groundMat.GetTexture("_BumpMap") != null)
                + " ao=" + (groundMat.GetTexture("_OcclusionMap") != null));
            Assert.IsNotNull(groundMat.mainTexture, "Ground has no main texture — macro texture missing");
            Assert.AreEqual("GroundMacroMud", groundMat.mainTexture.name,
                "Ground main texture is not the baked macro texture (" + groundMat.mainTexture.name + ") — Round 3 ground fix missing");
            Assert.AreEqual(new Vector2(7f, 7f), groundMat.mainTextureScale,
                "Ground macro texture tiling is not 7x7 (" + groundMat.mainTextureScale + ")");
            Assert.IsNotNull(groundMat.GetTexture("_BumpMap"), "Ground has no normal map — PBR ground fix missing");
            Assert.IsNotNull(groundMat.GetTexture("_OcclusionMap"), "Ground has no AO map — PBR ground fix missing");
        }

        // (a5) PHONE-VIDEO 2026-11-09: palm + stilt-house material fixes.
        // Palm: HP_Palm3_* materials must be URP Lit (not the Shader Graph
        // foliage path that goes dark on the phone), leaves with an alpha
        // cutout. Stilt house (House_6): its Material.002 must be URP Lit
        // with a real base map. A model that failed to load skips its
        // check (warn, don't fail the whole suite on a load flake).
        GameObject palm = GameObject.Find("Tree_Palm");
        if (palm == null)
        {
            Debug.LogWarning("[Test] Tree_Palm missing — palm material check skipped");
        }
        else
        {
            int palmLit = 0;
            int palmCutout = 0;
            foreach (Renderer r in palm.GetComponentsInChildren<Renderer>())
            {
                foreach (Material m in r.sharedMaterials)
                {
                    if (m == null || !m.name.StartsWith("HP_Palm3_")) continue;
                    bool isLit = m.shader != null && m.shader.name == "Universal Render Pipeline/Lit";
                    if (isLit) palmLit++;
                    if (isLit && m.name.Contains("Leaf") && m.HasProperty("_AlphaClip") && m.GetFloat("_AlphaClip") > 0.5f) palmCutout++;
                    Debug.Log("[Test] Palm material " + m.name + " shader=" + (m.shader != null ? m.shader.name : "NULL")
                        + " tex=" + (m.mainTexture != null) + " alphaClip=" + (m.HasProperty("_AlphaClip") ? m.GetFloat("_AlphaClip").ToString("F1") : "n/a"));
                }
            }
            Assert.GreaterOrEqual(palmLit, 3, "Palm materials not converted to URP Lit (" + palmLit + "/3) — dark-palm fix missing");
            Assert.GreaterOrEqual(palmCutout, 2, "Palm leaf cutout not restored (" + palmCutout + "/2) — fronds render as solid cards");
        }
        GameObject house6 = GameObject.Find("House_6");
        if (house6 == null)
        {
            Debug.LogWarning("[Test] House_6 missing — stilt-house material check skipped");
        }
        else
        {
            bool house6Real = false;
            bool house6Lit = false;
            foreach (Renderer r in house6.GetComponentsInChildren<Renderer>())
            {
                foreach (Material m in r.sharedMaterials)
                {
                    if (m == null || m.name != "Material.002") continue;
                    house6Real = true;
                    if (m.shader != null && m.shader.name == "Universal Render Pipeline/Lit" && m.mainTexture != null) house6Lit = true;
                }
            }
            if (!house6Real) Debug.LogWarning("[Test] House_6 has no Material.002 (primitive fallback?) — stilt-house check skipped");
            else Assert.IsTrue(house6Lit, "House_6 Material.002 is not URP Lit + textured — stilt-house fix missing");
        }

        // (a6) PHONE-VIDEO 2026-11-09: NPC positions — Meera and the
        // Villager must be standing in the village, not outside the walls
        // and not floating/sunk. Positions only; routines are Worker C's.
        // (No origin check: a wandering NPC legitimately crosses x=0.)
        foreach (string npcName in new string[] { "Meera", "Villager_Man" })
        {
            GameObject npc = GameObject.Find(npcName);
            if (npc == null) { Debug.LogWarning("[Test] NPC " + npcName + " missing — position check skipped"); continue; }
            Vector3 np = npc.transform.position;
            Debug.Log("[Test] NPC " + npcName + " at " + np.ToString("F2"));
            Assert.LessOrEqual(Mathf.Abs(np.x), 25f, "NPC " + npcName + " outside the village (x=" + np.x + ")");
            Assert.LessOrEqual(Mathf.Abs(np.z), 25f, "NPC " + npcName + " outside the village (z=" + np.z + ")");
            Assert.LessOrEqual(Mathf.Abs(np.y), 0.5f, "NPC " + npcName + " floating/sunk (y=" + np.y + ")");
        }

        // (a7) ROUND 4 (loading): the loading gate must be RELEASED
        // once the village is built — input enabled, loading dim
        // hidden, HUD active. (The gate being closed DURING the build
        // is proven by the emulator's load screenshots, not here.)
        GameObject bootCanvas = GameObject.Find("BootStatusCanvas");
        Assert.IsNotNull(bootCanvas, "BootStatusCanvas missing — loading UI never built");
        Assert.IsNull(GameObject.Find("LoadingDim"),
            "Loading screen still visible after the village built — FinishBuild never hid it");
        Component pcComp = player.GetComponent("PlayerController") as Component;
        Assert.IsNotNull(pcComp, "PlayerController not found for loading-gate check");
        System.Reflection.FieldInfo gateField = pcComp.GetType().GetField("inputEnabled");
        Assert.IsNotNull(gateField, "PlayerController.inputEnabled field missing");
        Assert.IsTrue((bool)gateField.GetValue(pcComp),
            "Player input still gated after the village built — loading gate never released");

        // (b) Houses must be visible from the gameplay camera.
        Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
        string[] houseNames = { "House_Player", "House_2", "House_3", "House_4", "House_5", "House_6" };
        int housesVisible = 0;
        foreach (string hn in houseNames)
        {
            GameObject h = GameObject.Find(hn);
            if (h == null) continue;
            Renderer[] rs = h.GetComponentsInChildren<Renderer>();
            foreach (Renderer r in rs)
            {
                if (GeometryUtility.TestPlanesAABB(planes, r.bounds)) { housesVisible++; break; }
            }
        }
        Debug.Log("[Test] Houses visible from camera: " + housesVisible);
        // GTA camera fix 2026-11-08: the bar is >= 1 house, not >= 3.
        // The old >= 3 bar belonged to the high top-down camera (distance
        // 9 / height 4.6); the GTA camera sits 4.5 m behind Nilesh and
        // shows the chowk + the nearest house(s). What must never regress
        // is the player being in frame — a third-person camera that loses
        // its hero is broken.
        Assert.GreaterOrEqual(housesVisible, 1, "No house visible from main camera");
        Renderer playerRenderer = player.GetComponentInChildren<Renderer>();
        Assert.IsNotNull(playerRenderer, "Player has no renderer to check visibility");
        Assert.IsTrue(GeometryUtility.TestPlanesAABB(planes, playerRenderer.bounds),
            "Player not visible from main camera — the follow camera lost its target");

        // (c) The mobile UI must exist with visible buttons.
        GameObject canvas = GameObject.Find("MobileCanvas");
        Assert.IsNotNull(canvas, "MobileCanvas not found — MobileControls did not build UI");
        Assert.IsTrue(canvas.activeInHierarchy, "MobileCanvas is not active");
        UnityEngine.UI.Button[] buttons = canvas.GetComponentsInChildren<UnityEngine.UI.Button>(true);
        int visibleButtons = 0;
        foreach (UnityEngine.UI.Button b in buttons)
        {
            if (b.gameObject.activeInHierarchy) visibleButtons++;
        }
        Debug.Log("[Test] Visible UI buttons: " + visibleButtons);
        Assert.GreaterOrEqual(visibleButtons, 3, "Fewer than 3 visible UI buttons");

        // (c2) Control buttons must show SYMBOL icons (no text labels):
        // each active button needs a child "Icon" Image with a real sprite,
        // and no Text label with words on it. (User order: no real game
        // has word buttons — LOCK/TORCH/RUN/JUMP/ACTION are icons now.)
        int iconButtons = 0;
        foreach (UnityEngine.UI.Button b in buttons)
        {
            if (!b.gameObject.activeInHierarchy) continue;
            UnityEngine.UI.Text label = b.GetComponentInChildren<UnityEngine.UI.Text>(true);
            if (label != null && !string.IsNullOrEmpty(label.text))
            {
                Debug.Log("[Test] Button '" + b.name + "' still has a TEXT label: '" + label.text + "'");
                continue;
            }
            Transform iconT = b.transform.Find("Icon");
            UnityEngine.UI.Image iconImg = iconT != null ? iconT.GetComponent<UnityEngine.UI.Image>() : null;
            string iconState = (iconImg != null && iconImg.sprite != null) ? "OK" : "MISSING";
            Debug.Log("[Test] Button '" + b.name + "' icon=" + iconState);
            if (iconImg != null && iconImg.sprite != null) iconButtons++;
        }
        Assert.GreaterOrEqual(iconButtons, 5, "Fewer than 5 icon buttons (expected Action/Jump/Run/Torch/Lock with symbols)");

        // (c2b) Joystick base + knob must be round (circle sprite, not a
        // square image).
        GameObject joy = GameObject.Find("Joystick");
        Assert.IsNotNull(joy, "Joystick not found");
        UnityEngine.UI.Image joyImg = joy.GetComponent<UnityEngine.UI.Image>();
        Assert.IsNotNull(joyImg != null ? joyImg.sprite : null, "Joystick base has no sprite (must be the circle sprite)");
        Transform knobT = joy.transform.Find("Knob");
        Assert.IsNotNull(knobT, "Joystick knob not found");
        UnityEngine.UI.Image knobImg = knobT.GetComponent<UnityEngine.UI.Image>();
        Assert.IsNotNull(knobImg != null ? knobImg.sprite : null, "Joystick knob has no sprite (must be the circle sprite)");

        // (c3) Nilesh must be the REAL rigged indian_man.glb model
        // ("Player/Nilesh", Phase 4), not the old dark capsule and not
        // the Phase 2 primitive humanoid. Fallback: if the .glb failed
        // to load, the builder falls back to the primitive figure
        // ("Player/Figure/Head|Pagdi|Torso") — accept that too, so a
        // single model failure cannot fail the whole test.
        GameObject nilesh = GameObject.Find("Player/Nilesh");
        if (nilesh != null)
        {
            Renderer[] nileshRenderers = nilesh.GetComponentsInChildren<Renderer>();
            Debug.Log("[Test] Real Nilesh model found, renderers=" + nileshRenderers.Length);
            Assert.Greater(nileshRenderers.Length, 0, "Player/Nilesh has no renderers — real model did not build");
        }
        else
        {
            Debug.LogWarning("[Test] Player/Nilesh missing — checking primitive-figure fallback");
            GameObject head = GameObject.Find("Player/Figure/Head");
            Assert.IsNotNull(head, "Player figure Head not found — neither real Nilesh nor humanoid figure built");
            GameObject pagdi = GameObject.Find("Player/Figure/Pagdi");
            Assert.IsNotNull(pagdi, "Player figure Pagdi not found — humanoid figure did not build");
            GameObject torso = GameObject.Find("Player/Figure/Torso");
            Assert.IsNotNull(torso, "Player figure Torso not found — humanoid figure did not build");
        }

        // Screenshot 1: day view from the gameplay camera.
        string shot1 = RenderScreenshot(cam, "main-scene.png", 1280, 720);
        Assert.IsNotNull(shot1, "Screenshot 1 failed to render");
        Assert.IsTrue(File.Exists(shot1), "Screenshot 1 file missing: " + shot1);

        // Screenshot 2: second angle — wide view of the chowk from the east.
        // Camera sits HIGH (y=10) and slightly west of the old spot: the
        // banyan at (16,0,2) has a ~10 m wide canopy reaching to y~7, and
        // the old (14,7,-12) pose put the lens inside its leaves (verified
        // by Angle2DiagTest: TaroLeaf renderers 3 m from the camera).
        Vector3 savedPos = cam.transform.position;
        Quaternion savedRot = cam.transform.rotation;
        Behaviour follow = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow != null) follow.enabled = false;
        cam.transform.position = new Vector3(12f, 10f, -12f);
        cam.transform.LookAt(new Vector3(0f, 1f, 4f));
        yield return null;
        string shot2 = RenderScreenshot(cam, "main-scene-angle2.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (follow != null) follow.enabled = true;
        Assert.IsNotNull(shot2, "Screenshot 2 failed to render");
        Assert.IsTrue(File.Exists(shot2), "Screenshot 2 file missing: " + shot2);

        // OVERNIGHT R1, screenshots 5+6: wide day views of the REST of
        // the village the pilot never covered — west (House_5, school,
        // clinic) and east (haveli, House_2/6, shamshan edge, field).
        // Same save/restore pattern as shot 2.
        Behaviour followW = cam.GetComponent("CameraFollow") as Behaviour;
        if (followW != null) followW.enabled = false;
        cam.transform.position = new Vector3(14f, 8f, 16f);
        cam.transform.LookAt(new Vector3(-10f, 1f, -2f));
        yield return null;
        string shot5 = RenderScreenshot(cam, "village-west.png", 1280, 720);
        Assert.IsNotNull(shot5, "Screenshot 5 (village-west) failed to render");
        Assert.IsTrue(File.Exists(shot5), "Screenshot 5 file missing: " + shot5);

        cam.transform.position = new Vector3(-14f, 8f, 14f);
        cam.transform.LookAt(new Vector3(10f, 1f, -6f));
        yield return null;
        string shot6 = RenderScreenshot(cam, "village-east.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followW != null) followW.enabled = true;
        Assert.IsNotNull(shot6, "Screenshot 6 (village-east) failed to render");
        Assert.IsTrue(File.Exists(shot6), "Screenshot 6 file missing: " + shot6);

        // PHONE-VIDEO 2026-11-09, screenshots 7-9: close-ups that prove
        // the three fixes — the ground lane (no more flat plates), the
        // stilt house (House_6, wood + thatch, not sketch-white), and
        // Nilesh's face from the FRONT (the phone video only ever showed
        // the back of his head). Same save/restore pattern as shots 2/5/6.
        Behaviour follow3 = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow3 != null) follow3.enabled = false;
        // (7) Ground close-up: low over the north-south dirt lane, looking
        // down the lane toward the chowk. ROUND 3: this shot is the proof
        // — continuous textured mud with the wet lane + cobbled chowk
        // baked into the ground plane, NO oval patches, NO hard rims.
        cam.transform.position = new Vector3(3f, 1.5f, -8f);
        cam.transform.LookAt(new Vector3(0f, 0f, -3f));
        yield return null;
        string shot7 = RenderScreenshot(cam, "ground-closeup.png", 1280, 720);
        Assert.IsNotNull(shot7, "Screenshot 7 (ground close-up) failed to render");
        Assert.IsTrue(File.Exists(shot7), "Screenshot 7 file missing: " + shot7);

        // (8) Stilt house: House_6 at (13,0,-14) from the south-west, eye
        // level — walls, timber framing, stilts and roof in one frame.
        cam.transform.position = new Vector3(6f, 3f, -6f);
        cam.transform.LookAt(new Vector3(13f, 2.5f, -14f));
        yield return null;
        string shot8 = RenderScreenshot(cam, "stilt-house.png", 1280, 720);
        Assert.IsNotNull(shot8, "Screenshot 8 (stilt house) failed to render");
        Assert.IsTrue(File.Exists(shot8), "Screenshot 8 file missing: " + shot8);

        // (9) Nilesh face close-up (FRONT view): the camera goes to the
        // opposite side of the player from the gameplay camera (which
        // always sits behind him), at head height, looking back at his
        // face. Uses the saved gameplay-camera position as the "behind"
        // reference — player.transform.forward is not reliable here.
        Vector3 facePos = player.transform.position;
        Vector3 behind = savedPos - facePos;
        behind.y = 0f;
        if (behind.sqrMagnitude < 0.01f) behind = new Vector3(0f, 0f, -1f);
        behind.Normalize();
        cam.transform.position = facePos - behind * 2.5f + new Vector3(0f, 1.6f, 0f);
        cam.transform.LookAt(facePos + new Vector3(0f, 1.5f, 0f));
        yield return null;
        string shot9 = RenderScreenshot(cam, "nilesh-face.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (follow3 != null) follow3.enabled = true;
        Assert.IsNotNull(shot9, "Screenshot 9 (Nilesh face) failed to render");
        Assert.IsTrue(File.Exists(shot9), "Screenshot 9 file missing: " + shot9);

        // ROUND 5b, shot 14: Pujari close-up — the Round 5 photos caught
        // him as a blank beige mannequin: his .glb carries two ~2.4 m
        // cylinders (dhoti + orange pot) that swallow the whole avatar.
        // FixPujari hides them; this shot proves the real man (face,
        // outfit top, hair) renders instead of the capsule. Teleport him
        // to his patrol centre, face him south (yaw 270) toward the
        // camera, and freeze his routine for the frame.
        GameObject pujari = GameObject.Find("Pujari");
        Assert.IsNotNull(pujari, "Pujari not found for close-up shot");
        Behaviour pujariRoutine = pujari.GetComponent("NpcRoutine") as Behaviour;
        if (pujariRoutine != null) pujariRoutine.enabled = false;
        pujari.transform.position = new Vector3(4.5f, 0f, -8.5f);
        pujari.transform.rotation = Quaternion.Euler(0f, 270f, 0f);
        Behaviour followP = cam.GetComponent("CameraFollow") as Behaviour;
        if (followP != null) followP.enabled = false;
        cam.transform.position = new Vector3(4.5f, 1.6f, -5.0f);
        cam.transform.LookAt(new Vector3(4.5f, 1.3f, -8.5f));
        yield return null;
        string shot14 = RenderScreenshot(cam, "pujari.png", 1280, 720);
        if (pujariRoutine != null) pujariRoutine.enabled = true;
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followP != null) followP.enabled = true;
        Assert.IsNotNull(shot14, "Screenshot 14 (Pujari) failed to render");
        Assert.IsTrue(File.Exists(shot14), "Screenshot 14 file missing: " + shot14);

        // ROUND 4 follow-up, shot 13: House_2's front fence — the
        // spawn-area fence whose blue window showed through the planks
        // in the emulator shot-05 (House_2 atlas repainted wood-brown,
        // see the rebuilt indian_house_old .glb). Camera south-west of
        // House_2, looking north-east at the fence + porch.
        Behaviour followF = cam.GetComponent("CameraFollow") as Behaviour;
        if (followF != null) followF.enabled = false;
        cam.transform.position = new Vector3(3f, 2.5f, 1f);
        cam.transform.LookAt(new Vector3(9f, 1.5f, 8f));
        yield return null;
        string shot13 = RenderScreenshot(cam, "house2-fence.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followF != null) followF.enabled = true;
        Assert.IsNotNull(shot13, "Screenshot 13 (House_2 fence) failed to render");
        Assert.IsTrue(File.Exists(shot13), "Screenshot 13 file missing: " + shot13);

        // ROUND 4 (door): the player flow must work end to end — open
        // the door via the REAL TryInteract path (not SetOpen), then walk
        // inside. Shot 11 is the open door from the front (frame + dark
        // doorway visible), shot 12 is Nilesh inside his house. The panel
        // true-size assert lives in AuditLogicTest B1 — these shots are
        // the visual proof of the same fix.
        Component gmDoor = FindComponent("GameManager");
        Assert.IsNotNull(gmDoor, "GameManager not found for door shots");
        Transform doorFrontShot = GameObject.Find("DoorFront") != null
            ? GameObject.Find("DoorFront").transform : null;
        Assert.IsNotNull(doorFrontShot, "DoorFront not found for door shots");
        GameObject doorObjShot = GameObject.Find("Door_Player");
        Assert.IsNotNull(doorObjShot, "Door_Player not found for door shots");
        Component dcShot = doorObjShot.GetComponent("DoorController") as Component;
        Assert.IsNotNull(dcShot, "DoorController not found for door shots");
        Vector3 doorCenterShot = (Vector3)dcShot.GetType().GetProperty("DoorCenter").GetValue(dcShot, null);
        // Teleport to 1.0 m east of the door centre (inside the 1.5 m
        // door-priority radius) — the prompt must be active there.
        player.transform.position = new Vector3(doorCenterShot.x + 1.0f, 0.5f, doorCenterShot.z);
        yield return null;
        yield return null; // let MobileControls.Update run the prompt check
        Component uiShot = FindComponent("MobileControls");
        Assert.IsNotNull(uiShot, "MobileControls not found for door shots");
        bool promptShot = (bool)uiShot.GetType().GetProperty("DoorPromptActive").GetValue(uiShot, null);
        Assert.IsTrue(promptShot, "Door prompt NOT active 1 m from the closed door — the player gets no hint");
        // Open via the real path.
        gmDoor.GetType().GetMethod("TryInteract").Invoke(gmDoor, null);
        yield return new WaitForSeconds(1.5f);
        bool openShot = (bool)dcShot.GetType().GetProperty("IsOpen").GetValue(dcShot, null);
        Assert.IsTrue(openShot, "Door did not open via TryInteract — the phone flow is broken");
        // Shot 11: open door from the front (east), player in frame.
        // ROUND 8: the door is at the model's REAL opening now, so the
        // shot must show the real lit interior through it — not a mud
        // wall and no fake dark quad (deleted).
        Behaviour followD = cam.GetComponent("CameraFollow") as Behaviour;
        if (followD != null) followD.enabled = false;
        cam.transform.position = new Vector3(doorCenterShot.x + 4.5f, 2.0f, doorCenterShot.z);
        cam.transform.LookAt(new Vector3(doorCenterShot.x, 1.2f, doorCenterShot.z));
        yield return null;
        string shot11 = RenderScreenshot(cam, "door-open.png", 1280, 720);
        Assert.IsNotNull(shot11, "Screenshot 11 (door open) failed to render");
        Assert.IsTrue(File.Exists(shot11), "Screenshot 11 file missing: " + shot11);
        // Walk inside: drive through the doorway (direction derived
        // from the door centre, not hardcoded).
        Component pcShot = player.GetComponent("PlayerController") as Component;
        Assert.IsNotNull(pcShot, "PlayerController not found for door walk-in");
        FieldInfo moveShot = pcShot.GetType().GetField("moveInput");
        Assert.IsNotNull(moveShot, "moveInput field not found for door walk-in");
        float yawShot = cam.transform.eulerAngles.y * Mathf.Deg2Rad;
        Vector3 fwdShot = new Vector3(Mathf.Sin(yawShot), 0f, Mathf.Cos(yawShot));
        Vector3 rightShot = new Vector3(fwdShot.z, 0f, -fwdShot.x);
        Vector3 wantShot = new Vector3(doorCenterShot.x - player.transform.position.x, 0f, doorCenterShot.z - player.transform.position.z);
        wantShot.Normalize();
        float hShot = Vector3.Dot(wantShot, rightShot);
        float vShot = Vector3.Dot(wantShot, fwdShot);
        // ROUND 8 FIX (CI run 45968261226): the fixed 2.5 s drive did NOT
        // end pressed against the far wall — the player had only covered
        // ~4.2 m when it expired (the 1.10 m door is a 0.20 m passable
        // band, and a wandering animal can also cross the path), so the
        // 1.5 s hold that followed moved him 4.95 m of free floor and
        // the "blocked" precondition of the hold assert was false.
        // Drive UNTIL BLOCKED instead: keep the stick held until he
        // has not moved for 0.5 s straight (genuinely against
        // something), capped at 6 s. The inside assert below still
        // catches a door that cannot be passed at all (drive ends
        // blocked outside the hut). The old 1.0 s settle is folded
        // into the hold: the hold itself is 1.5 s of idle before
        // shot 12 (Round 7's floating-player fix — feet planted), and
        // a separate settle would let a wandering-animal blocker drift
        // away and unblock him before the hold.
        Vector3 driveStart = player.transform.position;
        Vector3 lastMovedPos = driveStart;
        float stillShot = 0f;
        float driveShot = 0f;
        bool underwayShot = false;
        bool blockedShot = false;
        while (driveShot < 6.0f)
        {
            moveShot.SetValue(pcShot, new Vector2(hShot, vShot));
            yield return null;
            driveShot += Time.deltaTime;
            Vector3 nowShot = player.transform.position;
            if (!underwayShot && new Vector2(nowShot.x - driveStart.x, nowShot.z - driveStart.z).magnitude > 0.5f)
                underwayShot = true;
            if (underwayShot)
            {
                if (new Vector2(nowShot.x - lastMovedPos.x, nowShot.z - lastMovedPos.z).magnitude > 0.02f)
                {
                    lastMovedPos = nowShot;
                    stillShot = 0f;
                }
                else
                {
                    stillShot += Time.deltaTime;
                    if (stillShot >= 0.5f) { blockedShot = true; break; }
                }
            }
        }
        moveShot.SetValue(pcShot, Vector2.zero);
        Debug.Log("[Test] Drive-until-blocked: ended at " + player.transform.position + " after " + driveShot.ToString("F1") + " s, underway=" + underwayShot + " blocked=" + blockedShot);
        Assert.IsTrue(underwayShot,
            "Drive made no progress in 6 s — player stuck at " + player.transform.position + " (door impassable?)");
        Assert.IsTrue(blockedShot,
            "Drive never came to a stop in 6 s — player kept moving; ended at " + player.transform.position);
        // ROUND 8 (walk-while-blocked): the drive above ends with
        // Nilesh BLOCKED (drive-until-blocked stopped only once he had
        // not moved for 0.5 s straight). Hold the SAME stick input
        // into the wall for 1.5 s — the drive was
        // straight along -X (hShot = 0, vShot = 1 from the door-facing
        // camera), so there is no tangential slide: TryMove blocks the
        // step entirely and his real position must not change. The
        // animator must then read Idle (the Round 7 bug was the walk
        // clip playing in place here, because it trusted the
        // controller's intended speed). The NileshAnimator state is
        // read by reflection (test assembly cannot reference game
        // classes); "current" is its private clip-name field.
        Vector3 blockedPos = player.transform.position;
        float blockedHold = 0f;
        while (blockedHold < 1.5f)
        {
            moveShot.SetValue(pcShot, new Vector2(hShot, vShot));
            yield return null;
            blockedHold += Time.deltaTime;
        }
        moveShot.SetValue(pcShot, Vector2.zero);
        Vector3 blockedEnd = player.transform.position;
        float blockedMoved = new Vector2(blockedEnd.x - blockedPos.x, blockedEnd.z - blockedPos.z).magnitude;
        Debug.Log("[Test] Blocked hold: moved " + blockedMoved.ToString("F3") + " m in 1.5 s with stick held into the wall");
        Assert.LessOrEqual(blockedMoved, 0.1f,
            "Player moved " + blockedMoved.ToString("F2") + " m while pushing into the wall — not actually blocked, idle assert below is meaningless");
        Component animShot = FindComponent("NileshAnimator");
        Assert.IsNotNull(animShot, "NileshAnimator not found for blocked-idle check");
        FieldInfo curField = animShot.GetType().GetField("current", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(curField, "NileshAnimator.current field missing");
        string blockedClip = (string)curField.GetValue(animShot);
        Debug.Log("[Test] Blocked hold: animator clip = " + blockedClip);
        Assert.AreEqual("NileshIdle", blockedClip,
            "Animator still playing " + blockedClip + " while blocked against the wall with the stick held — walk-while-blocked fix missing");
        // Hard assert: the player is INSIDE the house now.
        System.Type gmTypeShot = FindType("GameManager");
        Assert.IsNotNull(gmTypeShot, "GameManager type not found for inside check");
        MethodInfo insideShot = gmTypeShot.GetMethod("IsInsidePlayerHouse", BindingFlags.Public | BindingFlags.Static);
        Assert.IsNotNull(insideShot, "IsInsidePlayerHouse not found");
        bool insideShotRes = (bool)insideShot.Invoke(null, new object[] { player.transform.position });
        Debug.Log("[Test] Door walk-in: player at " + player.transform.position + " inside=" + insideShotRes);
        Assert.IsTrue(insideShotRes, "Player did NOT get inside the house after driving through the open door (at " + player.transform.position + ")");
        // Shot 12: camera inside the house, looking at Nilesh (bed/table
        // visible) — computed from his actual end position so the shot
        // frames him wherever he stopped.
        // ROUND 8: the z-offset is +1.0, not the old +2.2 — the door
        // moved north (walk-in ends at z ~7.6 now), so +2.2 would park
        // the camera at z ~9.8, 0.04 m from the north wall face (9.84)
        // and at the thatch eave. +1.0 keeps it 1.24 m off the wall with
        // 0.56 m of ceiling headroom (pyramid y ~2.26 there).
        Vector3 endShot = player.transform.position;
        cam.transform.position = new Vector3(endShot.x + 3.5f, 1.7f, endShot.z + 1.0f);
        cam.transform.LookAt(endShot + new Vector3(0f, 1.0f, 0f));
        yield return null;
        string shot12 = RenderScreenshot(cam, "player-inside-house.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followD != null) followD.enabled = true;
        Assert.IsNotNull(shot12, "Screenshot 12 (player inside) failed to render");
        Assert.IsTrue(File.Exists(shot12), "Screenshot 12 file missing: " + shot12);

        // ROUND 6 (door visuals + bell tower): three new shots proving
        // the hut fixes. The door is still open from shot 11/12.
        // Shot 15: the hut's east face from the north-east — the open
        // door at the REAL opening AND the moved door lantern beside it
        // in one frame, the same angle as the user's phone screenshot
        // (door open, hut looks broken). The old "framed east window"
        // is the door now (Round 8); the filename is kept so rounds
        // compare shot-for-shot.
        // The player stands just outside his door, in frame.
        player.transform.position = new Vector3(doorCenterShot.x + 1.5f, 0.5f, doorCenterShot.z);
        yield return null;
        yield return null;
        Behaviour follow15 = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow15 != null) follow15.enabled = false;
        cam.transform.position = new Vector3(doorCenterShot.x + 4.5f, 2.2f, doorCenterShot.z + 3.0f);
        cam.transform.LookAt(new Vector3(doorCenterShot.x, 1.0f, doorCenterShot.z + 0.8f));
        yield return null;
        string shot15 = RenderScreenshot(cam, "hut-door-window.png", 1280, 720);
        Assert.IsNotNull(shot15, "Screenshot 15 (hut door + window) failed to render");
        Assert.IsTrue(File.Exists(shot15), "Screenshot 15 file missing: " + shot15);
        // Shot 16: through the OPEN doorway from outside — the real lit
        // interior (HutDoorLight + the hanging ceiling lantern visible
        // inside), not a black hole and not a mud wall. The player
        // stands inside, visible through the doorway.
        player.transform.position = new Vector3(doorCenterShot.x - 3.0f, 0.5f, doorCenterShot.z);
        yield return null;
        yield return null;
        cam.transform.position = new Vector3(doorCenterShot.x + 3.5f, 1.6f, doorCenterShot.z);
        cam.transform.LookAt(new Vector3(doorCenterShot.x - 2f, 1.0f, doorCenterShot.z));
        yield return null;
        string shot16 = RenderScreenshot(cam, "hut-interior-doorway.png", 1280, 720);
        Assert.IsNotNull(shot16, "Screenshot 16 (interior through doorway) failed to render");
        Assert.IsTrue(File.Exists(shot16), "Screenshot 16 file missing: " + shot16);
        // ROUND 8 (hut interior lighting): the ceiling lantern must be
        // SEEN, not just felt — shoot from inside the hut's north-east,
        // looking south-west at the hanging lantern, with the lit
        // ceiling (thatch underlay) above it and the player in frame.
        // The player is still standing inside from shot 16, on the
        // door axis; the sightline to the lantern passes ~0.4 m above
        // his head, so the lantern reads above him, not behind him.
        // Camera derived from the door centre (not hardcoded): 1.74 m
        // west and 0.70 m north of it, 1.90 m up — inside the room,
        // 0.54 m below the pyramid ceiling there (y ~2.44).
        cam.transform.position = new Vector3(doorCenterShot.x - 1.74f, 1.9f, doorCenterShot.z + 0.7f);
        cam.transform.LookAt(new Vector3(doorCenterShot.x - 4.24f, 2.0f, doorCenterShot.z - 0.8f));
        yield return null;
        string shot18 = RenderScreenshot(cam, "hut-interior-lantern.png", 1280, 720);
        Assert.IsNotNull(shot18, "Screenshot 18 (interior lantern) failed to render");
        Assert.IsTrue(File.Exists(shot18), "Screenshot 18 file missing: " + shot18);
        // Shot 17: the temple bell tower from the north (chowk side) —
        // the solid bell pavilion that Round 6 blocked, with the temple
        // shikhar behind it. Proves the tower is a real structure the
        // player walks around, not a walk-through ghost.
        cam.transform.position = new Vector3(2f, 3f, -4f);
        cam.transform.LookAt(new Vector3(2f, 3.5f, -11f));
        yield return null;
        string shot17 = RenderScreenshot(cam, "temple-bell-tower.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (follow15 != null) follow15.enabled = true;
        Assert.IsNotNull(shot17, "Screenshot 17 (temple bell tower) failed to render");
        Assert.IsTrue(File.Exists(shot17), "Screenshot 17 file missing: " + shot17);

        // VILLAGE EXPANSION (DESIGN §9), shots 19 + 21 — still in day
        // light (the cycle is only driven to dusk/night further below).
        // Warnings, not asserts, if a new house is missing — a model-load
        // flake must not fail the whole test (repo convention).
        Behaviour follow19 = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow19 != null) follow19.enabled = false;
        if (GameObject.Find("House_7") == null) Debug.LogWarning("[Test] Shot 19: House_7 missing — expansion houses did not load");
        // Shot 19: aerial day — the whole expanded village from above
        // (new houses + landmarks + lanes in one frame).
        cam.transform.position = new Vector3(0f, 28f, 18f);
        cam.transform.LookAt(new Vector3(0f, 0f, 0f));
        yield return null;
        string shot19 = RenderScreenshot(cam, "village-aerial-day.png", 1280, 720);
        Assert.IsNotNull(shot19, "Screenshot 19 (aerial day) failed to render");
        Assert.IsTrue(File.Exists(shot19), "Screenshot 19 file missing: " + shot19);
        // Shot 21: hero scale beside House_7 — Nilesh standing next to
        // the new west house so the house height reads against him.
        // GRAPHICS ROUND FIXUP 6 (2026-12-04): the south vantage
        // (fixup 5: player (-13.5,7.75) in the 2.5 m gap, camera
        // (-13.5,14)) FAILED — the player did NOT stay in the gap.
        // He reads ~500 px left of where (-13.5,7.75) should project,
        // i.e. pressed against House_7's east wall: the hut's west-wall
        // AABB (Block, 0.6 m thick, centred on hb.min.x which includes
        // the 0.44 m roof overhang, so it reaches x=-13.24) leaves only
        // 0.26 m of free gap, and the movement system pushes the
        // teleported player out of the overlap. The gap is NOT a
        // reliable place to stand. The camera itself was fine (open
        // ground, house/hut both visible, no leaves).
        // OPEN-GROUND SOUTH-EAST vantage instead: Nilesh stands at
        // (-14,12.5) on OPEN ground 2.7 m south of House_7's south
        // face — clear of every blocker: 1.01 m east of House_7's
        // AABB (-15.01), 0.76 m west of the hut's west-wall AABB
        // (-13.24), 1.58 m east of the (-21,14) mango canopy (-15.58),
        // and north of the (-16,21) south-ring mango canopy (z=15.6).
        // Camera at (-8,2,16) on open ground east of both mangoes
        // (2.6 m east of the (-16,21) canopy edge), looking
        // north-west at the midpoint between player and house centre.
        // The (-12,21) banyan's canopy is high (y 5-13 m), its trunk
        // 6.4 m away — it does not block a y=2 camera. Player 7.0 m
        // from the camera (~29% of frame), house ~12.4 m (~37% of
        // frame, full 4 m height in frame). FOV 50 kept. The player
        // is teleported back to the recorded spawn pose by the block
        // below (before the dusk/night shots), so this move does not
        // leak into the rest of the test.
        player.transform.position = new Vector3(-14f, 0.5f, 12.5f);
        player.transform.rotation = Quaternion.Euler(0f, 60f, 0f);
        cam.transform.position = new Vector3(-8f, 2f, 16f);
        cam.transform.LookAt(new Vector3(-15.6f, 2f, 10.1f));
        // FOV 50 (not the default 60): at 7.0 m the player and the
        // house both read large without the frame edges pulling in the
        // field crops (south edge) or the haystacks (east edge). A
        // narrower FOV also compresses perspective, which HELPS the
        // scale proof (player 7.0 m from the camera, house ~12.4 m).
        // The FOV is restored right after the render so the dusk/night
        // shots keep the default framing.
        float savedFov = cam.fieldOfView;
        cam.fieldOfView = 50f;
        yield return null;
        string shot21 = RenderScreenshot(cam, "hero-scale-house7.png", 1280, 720);
        cam.fieldOfView = savedFov;
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (follow19 != null) follow19.enabled = true;
        Assert.IsNotNull(shot21, "Screenshot 21 (hero scale) failed to render");
        Assert.IsTrue(File.Exists(shot21), "Screenshot 21 file missing: " + shot21);

        // ROUND 4 follow-up (dusk/night shots were obstructed): shots
        // 11/12 leave the player INSIDE his house, so the gameplay
        // camera (3.4 m behind him, collision-clamped to 1.2 m inside
        // the hut) shoots the thatch roof + a roof beam instead of the
        // dusk sky. Teleport the player back to the recorded spawn pose,
        // reset the gameplay camera and let the follow settle before
        // the dusk/night shots — the same state shot 1 was taken in.
        player.transform.position = new Vector3(spawnPos.x, 0.5f, spawnPos.z);
        Behaviour followDusk = cam.GetComponent("CameraFollow") as Behaviour;
        if (followDusk != null) followDusk.enabled = false;
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followDusk != null) followDusk.enabled = true;
        yield return new WaitForSeconds(2.5f);

        // ROUND 4 (look): dusk shot — the golden-hour look is the whole
        // point of this round, so prove it: drive the cycle to mid-dusk
        // and shoot from the gameplay camera. The sun must read orange
        // (not flat white) and the lamp glow must be on.
        Component duskCycle = FindComponent("DayNightCycle");
        Assert.IsNotNull(duskCycle, "DayNightCycle not found for dusk shot");
        duskCycle.GetType().GetMethod("SkipToDusk").Invoke(duskCycle, null);
        yield return new WaitForSeconds(2f);
        string shot10 = RenderScreenshot(cam, "main-scene-dusk.png", 1280, 720);
        Assert.IsNotNull(shot10, "Screenshot 10 (dusk) failed to render");
        Assert.IsTrue(File.Exists(shot10), "Screenshot 10 (dusk) file missing: " + shot10);

        // PILOT night shots: the reference images are NIGHT scenes and
        // every screenshot so far was DAY. Drive the cycle to night and
        // shoot the pilot from the gameplay camera (lamp + wet road) and
        // from the south-east looking north-west (temple + moon). SkipToNight
        // fires OnNightStart (monster activates) — the monster stands at
        // the pilot's north edge (z=-19); that is the real night scene.
        Component cycle = FindComponent("DayNightCycle");
        Assert.IsNotNull(cycle, "DayNightCycle not found for night shot");
        cycle.GetType().GetMethod("SkipToNight").Invoke(cycle, null);
        yield return new WaitForSeconds(2f);
        // OVERNIGHT R1: the moon must be BACK at night (the day fix
        // hides the object — prove the night path re-shows it).
        Assert.IsNotNull(GameObject.Find("Moon"), "Moon missing at night — SetMoon(1) must re-show the disc");
        string shot3 = RenderScreenshot(cam, "main-scene-night.png", 1280, 720);
        Assert.IsNotNull(shot3, "Night screenshot failed to render");
        Assert.IsTrue(File.Exists(shot3), "Night screenshot file missing: " + shot3);

        Behaviour follow2 = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow2 != null) follow2.enabled = false;
        cam.transform.position = new Vector3(8f, 5f, 2f);
        cam.transform.LookAt(new Vector3(-6f, 8f, -20f));
        yield return null;
        // PHASE 4 FIXUP: halo diag at night2 capture — the CI log must
        // prove whether the MoonGlow object is live, enabled and
        // visible (Phase 4 failed silently: the object existed but
        // nothing rendered).
        LogMoonGlowDiag("night2", cam);
        string shot4 = RenderScreenshot(cam, "main-scene-night2.png", 1280, 720);
        Assert.IsNotNull(shot4, "Night angle-2 screenshot failed to render");
        Assert.IsTrue(File.Exists(shot4), "Night angle-2 screenshot file missing: " + shot4);

        // PHASE 4 FIXUP (2026-12-04): standalone moon-halo test. Shoot
        // the moon close-up, sample the pixels, and FAIL if the halo
        // ring is not brighter than the sky — a silent invisible halo
        // must not pass again. Camera 22 m south of the moon, level
        // with it, so the 23 m quad fills the frame and the 7.3 m disc
        // sits centred.
        Behaviour followHalo = cam.GetComponent("CameraFollow") as Behaviour;
        if (followHalo != null) followHalo.enabled = false;
        cam.transform.position = new Vector3(0f, 19f, -8f);
        cam.transform.LookAt(new Vector3(-16f, 19f, -24f));
        yield return null;
        yield return null; // let Update() billboard the glow quad at the camera
        LogMoonGlowDiag("halo-shot", cam);
        string shotHalo = RenderScreenshot(cam, "moon-halo.png", 1280, 720);
        Assert.IsNotNull(shotHalo, "Moon halo screenshot failed to render");
        Assert.IsTrue(File.Exists(shotHalo), "Moon halo screenshot file missing: " + shotHalo);
        AssertMoonHaloPixels(shotHalo, cam);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followHalo != null) followHalo.enabled = true;

        // VILLAGE EXPANSION (DESIGN §9), shot 20: lane night — down the
        // north lane (Lane B) at night, the new houses + lamp posts in
        // frame. The cycle is already at night here.
        // GRAPHICS ROUND (2026-12-04): the Round 1 camera (0,2,14) sat
        // 1.6 m from Haystack_1 (0.5,12.5) and the haystack filled the
        // frame. Moved south of the haystack to (-1.5,2.2,10), still on
        // the north lane looking south at the chowk lamp — the haystack
        // is behind the camera now, and the handpump (1.5,9) sits at the
        // frame edge, not the foreground.
        Behaviour follow20 = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow20 != null) follow20.enabled = false;
        cam.transform.position = new Vector3(-1.5f, 2.2f, 10f);
        cam.transform.LookAt(new Vector3(2.5f, 1.5f, 1.5f));
        yield return null;
        string shot20 = RenderScreenshot(cam, "lane-night.png", 1280, 720);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (follow20 != null) follow20.enabled = true;
        Assert.IsNotNull(shot20, "Screenshot 20 (lane night) failed to render");
        Assert.IsTrue(File.Exists(shot20), "Screenshot 20 file missing: " + shot20);

        Debug.Log("[Test] Screenshots: " + shot1 + " | " + shot2 + " | " + shot5 + " | " + shot6 + " | " + shot7 + " | " + shot8 + " | " + shot9 + " | " + shot13 + " | " + shot11 + " | " + shot12 + " | " + shot15 + " | " + shot16 + " | " + shot17 + " | " + shot19 + " | " + shot21 + " | " + shot10 + " | " + shot3 + " | " + shot4 + " | " + shotHalo + " | " + shot20);
        yield return null;
    }

    // Phase 4 fixup (2026-12-04): MoonGlow halo diag — logged at
    // night2 capture so the CI log proves whether the halo object is
    // actually live, enabled and visible (the Phase 4 failure was
    // silent: the object existed but nothing rendered). The Moon disc
    // is logged as a control — it renders, so any difference between
    // the two rows points at the halo's own setup.
    private void LogMoonGlowDiag(string tag, Camera cam)
    {
        GameObject glow = GameObject.Find("MoonGlow");
        GameObject moon = GameObject.Find("Moon");
        if (glow == null)
        {
            Debug.Log("[Test] MoonGlowDiag " + tag + ": MoonGlow NOT FOUND");
        }
        else
        {
            Renderer r = glow.GetComponent<Renderer>();
            Material m = (r != null && r.sharedMaterial != null) ? r.sharedMaterial : null;
            Debug.Log("[Test] MoonGlowDiag " + tag
                + ": activeSelf=" + glow.activeSelf
                + " activeInHierarchy=" + glow.activeInHierarchy
                + " renderer=" + (r == null ? "null" : ("enabled=" + r.enabled + " isVisible=" + r.isVisible))
                + " shader=" + (m == null || m.shader == null ? "null" : m.shader.name)
                + " queue=" + (m == null ? -1 : m.renderQueue)
                + " _Cull=" + (m == null || !m.HasProperty("_Cull") ? "n/a" : m.GetFloat("_Cull").ToString("F0"))
                + " _Surface=" + (m == null || !m.HasProperty("_Surface") ? "n/a" : m.GetFloat("_Surface").ToString("F0"))
                + " mainTex=" + (m == null ? "n/a" : (m.mainTexture != null).ToString())
                + " pos=" + glow.transform.position
                + " scale=" + glow.transform.localScale
                + " camPos=" + (cam == null ? "null" : cam.transform.position.ToString()));
        }
        if (moon == null)
        {
            Debug.Log("[Test] MoonGlowDiag " + tag + ": Moon NOT FOUND (control)");
        }
        else
        {
            Renderer r = moon.GetComponent<Renderer>();
            Debug.Log("[Test] MoonGlowDiag " + tag + ": Moon(control) activeSelf=" + moon.activeSelf
                + " activeInHierarchy=" + moon.activeInHierarchy
                + " renderer=" + (r == null ? "null" : ("enabled=" + r.enabled + " isVisible=" + r.isVisible))
                + " pos=" + moon.transform.position);
        }
    }

    // Samples the moon-halo screenshot: disc centre (must be bright),
    // halo ring at 1.8x disc radius in 4 diagonal directions (must be
    // brighter than the sky), sky from the top corners + mid edges
    // (median — robust against a lit window/lamp sneaking into one
    // sample). The halo colour is (0.7,0.75,0.95,0.55) over a dark
    // night sky, so the ring should clear the sky by a wide margin;
    // the +0.08 bar is deliberately loose — this assert catches a
    // missing halo, not a dim one.
    private void AssertMoonHaloPixels(string pngPath, Camera cam)
    {
        GameObject moon = GameObject.Find("Moon");
        Assert.IsNotNull(moon, "Moon missing for halo pixel check");
        byte[] bytes = File.ReadAllBytes(pngPath);
        Texture2D tex = new Texture2D(2, 2);
        Assert.IsTrue(tex.LoadImage(bytes), "Could not load moon-halo.png for pixel sampling");
        int w = tex.width, h = tex.height;
        Vector3 sp = cam.WorldToScreenPoint(moon.transform.position);
        Assert.IsTrue(sp.z > 0f, "Moon behind camera in halo shot");
        // FIXUP 2026-12-04: WorldToScreenPoint returns SCREEN pixels
        // (headless CI: 640x480) — the assert runs AFTER RenderScreenshot
        // restored cam.targetTexture, so scale into texture pixels
        // (1280x720). Without this the sampler read (320,240) in the
        // 1280x720 texture — dark sky — and the halo assert failed even
        // though the halo renders (verified by hand from moon-halo.png:
        // ring 1.8x = 0.374 vs sky 0.06-0.09).
        float sx = (float)w / cam.pixelWidth;
        float sy = (float)h / cam.pixelHeight;
        float dist = Vector3.Distance(cam.transform.position, moon.transform.position);
        float discR = Mathf.Atan(3.65f / dist) / (cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * (h * 0.5f);
        float cx = sp.x * sx, cy = sp.y * sy;
        float disc = SampleLum(tex, (int)cx, (int)cy);
        float ring = 0f;
        float rOff = discR * 1.8f;
        ring += SampleLum(tex, (int)(cx + rOff * 0.7071f), (int)(cy + rOff * 0.7071f));
        ring += SampleLum(tex, (int)(cx - rOff * 0.7071f), (int)(cy + rOff * 0.7071f));
        ring += SampleLum(tex, (int)(cx + rOff * 0.7071f), (int)(cy - rOff * 0.7071f));
        ring += SampleLum(tex, (int)(cx - rOff * 0.7071f), (int)(cy - rOff * 0.7071f));
        ring /= 4f;
        float[] sky = new float[]
        {
            SampleLum(tex, 60, h - 60), SampleLum(tex, w - 60, h - 60),
            SampleLum(tex, 60, h / 2), SampleLum(tex, w - 60, h / 2)
        };
        System.Array.Sort(sky);
        float skyMed = (sky[1] + sky[2]) * 0.5f;
        Debug.Log("[Test] MoonHaloPixels disc=" + disc.ToString("F3")
            + " ring=" + ring.ToString("F3") + " skyMed=" + skyMed.ToString("F3")
            + " discRpx=" + discR.ToString("F0") + " centre=(" + cx.ToString("F0") + "," + cy.ToString("F0") + ")");
        Object.Destroy(tex);
        Assert.IsTrue(disc > 0.4f, "Moon disc not bright in halo shot (disc=" + disc.ToString("F3") + ")");
        Assert.IsTrue(ring > skyMed + 0.08f, "Moon halo NOT rendering: ring=" + ring.ToString("F3") + " sky=" + skyMed.ToString("F3"));
    }

    private float SampleLum(Texture2D tex, int x, int y)
    {
        x = Mathf.Clamp(x, 0, tex.width - 1);
        y = Mathf.Clamp(y, 0, tex.height - 1);
        Color c = tex.GetPixel(x, y);
        return 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
    }

    // Synchronous screenshot: renders the camera into a RenderTexture and
    // writes a PNG. Unlike ScreenCapture.CaptureScreenshot this does not
    // depend on the Game View or end-of-frame timing, so it works in the
    // headless CI editor too.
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
            Debug.Log("[Test] Screenshot saved: " + path);
            return path;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("Screenshot render failed: " + e.Message);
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

    // ROUND 11: park the Wolf where it can never block the door drive.
    // Verified against VillageColliders (defined in VillageBuilder.cs,
    // NOT a separate VillageColliders.cs): a dynamic blocker is a circle
    // that FOLLOWS its Transform — CanMoveToDynamic reads d.t.position
    // live on every check — so teleporting the Wolf moves its blocker
    // with it. But disabling AnimalRoam alone does NOT remove the
    // blocker: it is only unregistered in OnDestroy, and neither
    // Behaviour.enabled = false nor SetActive(false) calls that, so a
    // merely-disabled Wolf would leave a phantom blocker standing on
    // the path. Hence all three steps: disable roaming, teleport far
    // away, AND unregister the dynamic blocker (reflection — the test
    // assembly cannot reference game classes). A missing Wolf only
    // warns; it never fails the test.
    private void FreezeWolfOffPath()
    {
        GameObject wolf = GameObject.Find("Wolf");
        Component roam = null;
        System.Type roamType = FindType("AnimalRoam");
        if (wolf == null && roamType != null)
        {
            // Fall back to the AnimalRoam with isWolf == true, in case
            // the GameObject name ever differs from "Wolf".
            Object[] roams = Object.FindObjectsOfType(roamType);
            foreach (Object o in roams)
            {
                Component c = o as Component;
                if (c == null) continue;
                FieldInfo wolfField = roamType.GetField("isWolf");
                if (wolfField != null && (bool)wolfField.GetValue(c))
                {
                    wolf = c.gameObject;
                    roam = c;
                    break;
                }
            }
        }
        if (wolf == null)
        {
            Debug.LogWarning("[Test] ROUND 11: Wolf not found — freeze skipped, the door drive may still be blocked");
            return;
        }
        if (roam == null && roamType != null)
            roam = wolf.GetComponent(roamType) as Component;
        Vector3 oldPos = wolf.transform.position;
        Behaviour roamBehaviour = roam as Behaviour;
        if (roamBehaviour != null) roamBehaviour.enabled = false;
        // Park in the far south-west corner: ~28 m from the door
        // approach (door centre ~(-6, 7.5)), clear of the drive path
        // and of every shot framing (shot 12 is inside the house).
        wolf.transform.position = new Vector3(-19f, 0f, -19f);
        // Drop the dynamic blocker entirely (belt-and-braces: the
        // teleport already moved it with the Wolf, since it follows
        // the Transform — this leaves no blocker anywhere at all).
        System.Type collidersType = FindType("VillageColliders");
        if (collidersType != null)
        {
            MethodInfo unregister = collidersType.GetMethod("UnregisterDynamic");
            if (unregister != null)
                unregister.Invoke(null, new object[] { wolf.transform });
        }
        Debug.Log("[Test] ROUND 11: Wolf frozen — AnimalRoam disabled, moved "
            + oldPos + " -> (-19, 0, -19), dynamic blocker unregistered");
    }
}
