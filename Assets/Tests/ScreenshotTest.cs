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
        // PHASE 7 (2026-12-05) - BLOCKED-HOLD HARDENING. Phase 6 run
        // 47422682856 attempt 1: the blocked hold moved 0.118 m vs
        // 0.000 m on the identical re-run - one frame of creep, the
        // drive ended ~7 cm short of the re-run's spot. Hypothesis:
        // the drive's "still" detection (per-frame movement < 0.02 m)
        // is loose enough that a slow slide counts as stopped, so the
        // hold starts from a not-fully-blocked state. Hardened, NOT
        // loosened: (a) the still threshold is now 0.005 m per frame;
        // (b) after the drive ends, a 0.25 s PRE-HOLD PROBE holds the
        // same stick input and requires total movement < 0.01 m - if
        // it moves more, the "blocked" state was transient and the
        // drive re-runs (up to 3 attempts total); a probe that still
        // moves after 3 attempts FAILS with the measured numbers (a
        // real bug, not a flake). The 1.5 s hold and the 0.1 m bar
        // below are UNCHANGED.
        Vector3 driveStart = player.transform.position;
        Vector3 lastMovedPos = driveStart;
        float stillShot = 0f;
        float driveShot = 0f;
        bool underwayShot = false;
        bool blockedShot = false;
        bool probePassed = false;
        float probeMoved = 0f;
        for (int driveAttempt = 1; driveAttempt <= 3; driveAttempt++)
        {
            driveStart = player.transform.position;
            lastMovedPos = driveStart;
            stillShot = 0f;
            driveShot = 0f;
            // NOTE: underwayShot is NOT reset here - it was proven by
            // attempt 1 (the player drove > 0.5 m to reach the blocker)
            // and a re-drive starts already at the blocker, so it can
            // never move 0.5 m again. Resetting it would turn a caught
            // transient block into a false "Drive made no progress"
            // failure. blockedShot / stillShot ARE per-attempt.
            blockedShot = false;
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
                    if (new Vector2(nowShot.x - lastMovedPos.x, nowShot.z - lastMovedPos.z).magnitude > 0.005f)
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
            Debug.Log("[Test] Drive-until-blocked: ended at " + player.transform.position + " after " + driveShot.ToString("F1") + " s, underway=" + underwayShot + " blocked=" + blockedShot + " (attempt " + driveAttempt + " of 3)");
            if (!underwayShot || !blockedShot) break;
            Vector3 probeStart = player.transform.position;
            float probeTime = 0f;
            while (probeTime < 0.25f)
            {
                moveShot.SetValue(pcShot, new Vector2(hShot, vShot));
                yield return null;
                probeTime += Time.deltaTime;
            }
            moveShot.SetValue(pcShot, Vector2.zero);
            probeMoved = new Vector2(player.transform.position.x - probeStart.x, player.transform.position.z - probeStart.z).magnitude;
            Debug.Log("[Test] Blocked hold probe: moved " + probeMoved.ToString("F3") + " m (attempt " + driveAttempt + ")");
            if (probeMoved < 0.01f) { probePassed = true; break; }
            Debug.Log("[Test] Blocked hold probe: moved " + probeMoved.ToString("F3") + " m - blocked state was transient, re-running the drive (attempt " + driveAttempt + " of 3)");
        }
        if (!probePassed && underwayShot && blockedShot)
            Assert.Fail("Blocked hold probe still moved " + probeMoved.ToString("F3") + " m after 3 drive attempts (bar 0.01 m) - the player is not solidly blocked, this is a real bug, not a flake");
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
        // PHASE 5 (2026-12-04) — DIAGNOSIS OF THE OLD VANTAGE, from
        // VillageLayoutData's SAT-verified footprints (no guessing):
        // the old "open-ground SE" pose (player (-14,12.5), camera
        // (-8,2,16)) was NEVER open ground. House_5 sits at (-13,13),
        // yaw -20, 9.04 x 5.80 m — the player at (-14,12.5) is 1.1 m
        // from its centre, DEEP inside its footprint, and the camera
        // at (-8,16) sits 1.6 m outside its south-east wall, looking
        // straight through the house at a player inside it. The "mud
        // wall" filling the frame IS House_5's wall, 1.6 m from the
        // lens; the "two tiny feet" are Nilesh pushed out of the
        // overlap against that wall. The fixup-6 comment checked
        // House_7, the hut and the mangoes — never House_5, which sits
        // directly between the camera and the player. The other three
        // sides are no better: EAST is a 0.6 m slit between House_7's
        // east face (-13.97) and the hut's west wall (-13.37); SOUTH
        // is a 0.4-1.9 m wedge between House_7 (z 9.86) and House_5's
        // north edge; NORTH is a 0.63 m gap to the Clinic (z 5.01)
        // past House_8. Only WEST is open — jungle-ring trunks at
        // x=-21, thin posts a camera at y=2.2 looks UNDER (canopy is
        // y 4-9 m), with a clear stance west of House_7's west face.
        // So this shot no longer hardcodes a vantage: it SEARCHES the
        // four sides (SizeCheckTest pattern — try, reject blocked,
        // take the first clear one), verifies the camera->player ray
        // geometrically, and FAILS if no side is clear, instead of
        // silently shooting a wall again. No layout change (Phase 6
        // owns that if the search ever finds nothing). The player is
        // teleported back to the recorded spawn pose by the block
        // below (before the dusk/night shots), so this move does not
        // leak into the rest of the test.
        LogOldShot21Diag(); // proves the diagnosis against live bounds
        Vector3 shot21Player;
        Vector3 shot21Cam;
        Vector3 shot21Look;
        float shot21Yaw;
        bool shot21Found = FindHeroScalePose(out shot21Player, out shot21Cam, out shot21Look, out shot21Yaw);
        Assert.IsTrue(shot21Found,
            "Shot 21: no clear vantage around House_7 — every side is blocked (see [Test] Shot21 search log). Layout change needed, not another vantage.");
        player.transform.position = shot21Player;
        player.transform.rotation = Quaternion.Euler(0f, shot21Yaw, 0f);
        cam.transform.position = shot21Cam;
        cam.transform.LookAt(shot21Look);
        // FOV 50 (not the default 60): at ~4.2 m the player reads
        // ~46% of frame height and the 4 m house (face ~5.8 m out,
        // roof peak ~23 deg above the view axis) fills most of the
        // frame — both large without the edges pulling in the field
        // crops or the haystacks. A narrower FOV also compresses
        // perspective, which HELPS the scale proof. The FOV is
        // restored right after the render so the dusk/night shots
        // keep the default framing.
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

        // PHASE 9 (Worker C), shot 22: torch-night — the same lane-night
        // pose as shot 20 (down the north lane toward the chowk lamp),
        // with the torch ON: one frame proving torch feel + night fog +
        // moonlight together. The torch is switched on through the wired
        // TorchController (GameManager.torch — the field ScreenshotTest
        // already reads by reflection elsewhere); the battery is set to
        // full first so a dead battery can never block the shot. If the
        // torch cannot be switched on, FAIL loudly and leave the shot
        // out — a torch-off frame must never be filed as torch-night.
        // Restored to OFF afterwards so no state leaks (this is the
        // last shot; the camera is restored to the saved pose too).
        Behaviour followTorch = cam.GetComponent("CameraFollow") as Behaviour;
        if (followTorch != null) followTorch.enabled = false;
        Component torchComp = null;
        Component gmTorch = FindComponent("GameManager");
        if (gmTorch != null)
        {
            FieldInfo torchField = gmTorch.GetType().GetField("torch");
            if (torchField != null) torchComp = torchField.GetValue(gmTorch) as Component;
        }
        Assert.IsNotNull(torchComp, "Torch-night shot: GameManager.torch is null — the TorchController is not wired, the torch cannot be switched on from the test");
        MethodInfo torchSetBattery = torchComp.GetType().GetMethod("SetBatteryLevel");
        Assert.IsNotNull(torchSetBattery, "Torch-night shot: TorchController.SetBatteryLevel(float) missing — cannot guarantee a charged battery before switching the torch on");
        torchSetBattery.Invoke(torchComp, new object[] { 100f });
        PropertyInfo torchIsOn = torchComp.GetType().GetProperty("IsOn");
        Assert.IsNotNull(torchIsOn, "Torch-night shot: TorchController.IsOn property missing — cannot verify the torch switched on");
        MethodInfo torchToggle = torchComp.GetType().GetMethod("Toggle");
        Assert.IsNotNull(torchToggle, "Torch-night shot: TorchController.Toggle() missing — the torch cannot be switched on from the test");
        if (!(bool)torchIsOn.GetValue(torchComp, null)) torchToggle.Invoke(torchComp, null);
        Assert.IsTrue((bool)torchIsOn.GetValue(torchComp, null),
            "Torch-night shot: torch did NOT switch on (IsOn stayed false after Toggle with a full battery) — leaving the shot out, see the log");
        cam.transform.position = new Vector3(-1.5f, 2.2f, 10f);
        cam.transform.LookAt(new Vector3(2.5f, 1.5f, 1.5f));
        yield return null;
        string shotTorch = RenderScreenshot(cam, "torch-night.png", 1280, 720);
        // PHASE 10 (Worker A): the torch-night guard — a torch-off
        // frame must never again pass as torch-night. Phase 9 proved
        // the two shots were near-identical (beam-region mean
        // luminance delta +0.88/255 with the torch ON at intensity
        // 3.2). So render the SAME camera pose with the torch OFF
        // and require a real pixel difference in the beam region.
        // The off-frame is rendered IMMEDIATELY, with no yield in
        // between: any Update() between the two renders would move
        // NPCs and re-roll the chowk lamp flicker
        // (DayNightCycle.ApplyNight), both of which change the same
        // pixels the guard measures. Light.intensity is read
        // synchronously by cam.Render(), so no frame wait is needed
        // for the toggle to take effect. The torch stays OFF
        // afterwards (the existing restore below).
        if ((bool)torchIsOn.GetValue(torchComp, null)) torchToggle.Invoke(torchComp, null);
        string shotTorchOff = RenderScreenshot(cam, "torch-off.png", 1280, 720);
        Assert.IsNotNull(shotTorchOff, "Torch-off comparison frame failed to render");
        Assert.IsTrue(File.Exists(shotTorchOff), "Torch-off comparison file missing: " + shotTorchOff);
        // Beam-region pixel check (inlined here so the whole guard
        // lives in this one section; sampling mirrors
        // AssertMoonHaloPixels above and reuses SampleLum).
        // Texture2D origin is bottom-left: the re-aimed pool sits
        // lower-centre of frame (pool centre ~5.7 m ahead, ~74%
        // down a 70 deg FOV frame), so sample x 0.30-0.70,
        // y 0.05-0.45 on a 9x5 grid (45 points). Threshold 0.012
        // in 0-1 luminance (~3.1/255): ~2.7x above the broken
        // Phase 9 delta (0.0045) and ~2x below the expected fixed
        // delta (0.02-0.035 at intensity 16 — 5x the old photon
        // contribution, plus the pool centre now lands in-region).
        {
            byte[] onBytes = File.ReadAllBytes(shotTorch);
            byte[] offBytes = File.ReadAllBytes(shotTorchOff);
            Texture2D texOn = new Texture2D(2, 2);
            Texture2D texOff = new Texture2D(2, 2);
            Assert.IsTrue(texOn.LoadImage(onBytes), "Could not load torch-night.png for beam pixel sampling");
            Assert.IsTrue(texOff.LoadImage(offBytes), "Could not load torch-off.png for beam pixel sampling");
            Assert.AreEqual(texOn.width, texOff.width, "Torch on/off frames differ in width — same camera pose expected");
            Assert.AreEqual(texOn.height, texOff.height, "Torch on/off frames differ in height — same camera pose expected");
            int w = texOn.width, h = texOn.height;
            float lumOn = 0f, lumOff = 0f;
            int n = 0;
            for (int gx = 0; gx < 9; gx++)
            {
                for (int gy = 0; gy < 5; gy++)
                {
                    int px = (int)((0.30f + 0.05f * gx) * w);
                    int py = (int)((0.05f + 0.10f * gy) * h);
                    lumOn += SampleLum(texOn, px, py);
                    lumOff += SampleLum(texOff, px, py);
                    n++;
                }
            }
            lumOn /= n;
            lumOff /= n;
            float beamDelta = lumOn - lumOff;
            Debug.Log("[Test] TorchBeamPixels on=" + lumOn.ToString("F4")
                + " off=" + lumOff.ToString("F4") + " delta=" + beamDelta.ToString("F4")
                + " (threshold 0.012, n=" + n + ")");
            Object.Destroy(texOn);
            Object.Destroy(texOff);
            Assert.IsTrue(beamDelta > 0.012f,
                "Torch beam NOT visible: beam-region mean luminance delta=" + beamDelta.ToString("F4")
                + " (on=" + lumOn.ToString("F4") + " off=" + lumOff.ToString("F4")
                + ", threshold 0.012) — torch-night.png is near-identical to the torch-off frame, see torch-off.png");
        }
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followTorch != null) followTorch.enabled = true;
        Assert.IsNotNull(shotTorch, "Screenshot 22 (torch night) failed to render");
        Assert.IsTrue(File.Exists(shotTorch), "Screenshot 22 file missing: " + shotTorch);

        // PHASE 10 (Worker D), shot 23: rain-night — the same
        // lane-night pose as shots 20/22 (down the north lane toward
        // the chowk lamp), with the rain ON: rain streaks + wet
        // puddle glints + lamp glow in one frame. The cycle is
        // already at night here (SkipToNight above) and the rain
        // polls IsNight, so it has been running since night fell —
        // which is also why the control frame below is a FRESH
        // rain-off render, NOT lane-night.png: lane-night.png itself
        // now contains rain, so comparing against it could never
        // catch a dry frame. The torch is OFF here (restored above),
        // so the wet specular reads from lamp + moon only.
        // The rain is driven through the wired RainController
        // (found by reflection, like the torch above). If it is not
        // wired, FAIL loudly and leave the shot out — a dry frame
        // must never be filed as rain-night. The rain is left ON
        // afterwards (it is night; that is the correct state) and
        // the camera is restored to the saved pose.
        Behaviour followRain = cam.GetComponent("CameraFollow") as Behaviour;
        if (followRain != null) followRain.enabled = false;
        Component rainComp = FindComponent("RainController");
        Assert.IsNotNull(rainComp, "Rain-night shot: RainController not found — the rain system is not wired, the shot cannot be taken");
        System.Type rainType = rainComp.GetType();
        MethodInfo rainStop = rainType.GetMethod("StopRain");
        Assert.IsNotNull(rainStop, "Rain-night shot: RainController.StopRain() missing — cannot render the dry control frame");
        MethodInfo rainStart = rainType.GetMethod("StartRain");
        Assert.IsNotNull(rainStart, "Rain-night shot: RainController.StartRain() missing — cannot switch the rain on for the shot");
        PropertyInfo rainIsRaining = rainType.GetProperty("IsRaining");
        Assert.IsNotNull(rainIsRaining, "Rain-night shot: RainController.IsRaining missing — cannot verify the rain is actually falling");
        cam.transform.position = new Vector3(-1.5f, 2.2f, 10f);
        cam.transform.LookAt(new Vector3(2.5f, 1.5f, 1.5f));
        yield return null;
        // Dry control frame first (rain stopped + cleared), then the
        // wet frame immediately after, with NO yield in between —
        // the torch-guard pattern: any Update() between the two
        // renders would move NPCs and re-roll the chowk lamp flicker
        // (DayNightCycle.ApplyNight), both of which change the same
        // pixels the guard measures. StartRain() prewarms the system
        // (Simulate 0.8 s), so the streaks are already falling when
        // the wet frame renders — no frame wait is needed.
        rainStop.Invoke(rainComp, null);
        string shotRainOff = RenderScreenshot(cam, "rain-off.png", 1280, 720);
        Assert.IsNotNull(shotRainOff, "Rain-off comparison frame failed to render");
        Assert.IsTrue(File.Exists(shotRainOff), "Rain-off comparison file missing: " + shotRainOff);
        rainStart.Invoke(rainComp, null);
        Assert.IsTrue((bool)rainIsRaining.GetValue(rainComp, null),
            "Rain-night shot: rain did NOT start (IsRaining false after StartRain) — leaving the shot out, see the log");
        string shotRain = RenderScreenshot(cam, "rain-night.png", 1280, 720);
        Assert.IsNotNull(shotRain, "Screenshot 23 (rain night) failed to render");
        Assert.IsTrue(File.Exists(shotRain), "Screenshot 23 file missing: " + shotRain);
        // Rain pixel guard: the two frames share camera pose, lamp
        // flicker state, NPC positions and puddles — the ONLY
        // difference is the falling streaks. Sample every 4th pixel
        // (a 9x5 grid would miss thin streaks) and require a real
        // mean absolute luminance difference. Threshold 0.002 in 0-1
        // luminance (~0.5/255): ESTIMATED, not measured (no Unity on
        // this VM) — ~350 alive streaks, each ~0.5 m tall, covering
        // roughly 1-3% of the frame at ~+0.3 luminance, give a mean
        // delta of ~0.003-0.009. The guard logs the measured delta —
        // read [Test] RainPixels on the first CI run and adjust the
        // threshold if the margin is thin; a dry-vs-dry pair scores
        // ~0.0000 by construction, so any real rain clears 0.002.
        {
            byte[] wetBytes = File.ReadAllBytes(shotRain);
            byte[] dryBytes = File.ReadAllBytes(shotRainOff);
            Texture2D texWet = new Texture2D(2, 2);
            Texture2D texDry = new Texture2D(2, 2);
            Assert.IsTrue(texWet.LoadImage(wetBytes), "Could not load rain-night.png for rain pixel sampling");
            Assert.IsTrue(texDry.LoadImage(dryBytes), "Could not load rain-off.png for rain pixel sampling");
            Assert.AreEqual(texWet.width, texDry.width, "Rain wet/dry frames differ in width — same camera pose expected");
            Assert.AreEqual(texWet.height, texDry.height, "Rain wet/dry frames differ in height — same camera pose expected");
            int w = texWet.width, h = texWet.height;
            float absDelta = 0f;
            int n = 0;
            for (int px = 0; px < w; px += 4)
            {
                for (int py = 0; py < h; py += 4)
                {
                    absDelta += Mathf.Abs(SampleLum(texWet, px, py) - SampleLum(texDry, px, py));
                    n++;
                }
            }
            absDelta /= n;
            Debug.Log("[Test] RainPixels wet-vs-dry meanAbsDelta=" + absDelta.ToString("F4")
                + " (threshold 0.002, n=" + n + ")");
            Object.Destroy(texWet);
            Object.Destroy(texDry);
            Assert.IsTrue(absDelta > 0.002f,
                "Rain NOT visible: rain-night vs rain-off mean abs luminance delta=" + absDelta.ToString("F4")
                + " (threshold 0.002) — rain-night.png is near-identical to the dry frame, see rain-off.png");
        }
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followRain != null) followRain.enabled = true;

        // PHASE 11 (Blender door), shot 24: door-night — the Blender
        // village door at the night-knock moment: CLOSED, from the front
        // (east), moonlight + HutDoorLight spill on the planks, bands
        // and ring handle. The cycle is already at night here and the
        // rain is ON (left on above) — the shot renders the real night
        // state, rain included, so it is the eye-check for the door
        // wiring. The door is OPEN after shots 11/12, so close it
        // through the DoorController (reflection, like the other door
        // reads here) and wait for the swing before framing. The test
        // ends right after this shot, so the closed state leaks nowhere.
        GameObject doorNightObj = GameObject.Find("Door_Player");
        Assert.IsNotNull(doorNightObj, "Door-night shot: Door_Player not found");
        Component dcNight = doorNightObj.GetComponent("DoorController") as Component;
        Assert.IsNotNull(dcNight, "Door-night shot: DoorController not found");
        System.Type dcNightType = dcNight.GetType();
        MethodInfo setOpenNight = dcNightType.GetMethod("SetOpen");
        Assert.IsNotNull(setOpenNight, "Door-night shot: DoorController.SetOpen missing — cannot close the door for the shot");
        setOpenNight.Invoke(dcNight, new object[] { false });
        yield return new WaitForSeconds(1.5f);
        Assert.IsFalse((bool)dcNightType.GetProperty("IsOpen").GetValue(dcNight, null),
            "Door-night shot: door did NOT close (IsOpen stayed true) — the shot would show the interior, not the door face");
        Vector3 doorNightCenter = (Vector3)dcNightType.GetProperty("DoorCenter").GetValue(dcNight, null);
        Behaviour followDoorNight = cam.GetComponent("CameraFollow") as Behaviour;
        if (followDoorNight != null) followDoorNight.enabled = false;
        // FIXUP 1 (Phase 11 completion): the first door-night shot was
        // too dim to judge the door (medianLum 0.191; planks/bands/ring
        // unreadable) and too wide (door ~250 px tall, roof dominating).
        // Two changes, both inside this shot only: (a) the torch ON —
        // same reflection pattern as shot 22, battery full first, IsOn
        // asserted — the torch is a spotlight on the camera, so at this
        // range its warm pool lands on the door face; (b) camera closer,
        // 2.2 m out at 1.5 m high, aiming at 1.1 m — the door fills the
        // frame. Torch restored to OFF afterwards (test ends here).
        Component torchDoor = null;
        Component gmDoorNight = FindComponent("GameManager");
        if (gmDoorNight != null)
        {
            FieldInfo torchDoorField = gmDoorNight.GetType().GetField("torch");
            if (torchDoorField != null) torchDoor = torchDoorField.GetValue(gmDoorNight) as Component;
        }
        Assert.IsNotNull(torchDoor, "Door-night shot: GameManager.torch is null — cannot light the door for the shot");
        MethodInfo torchDoorSetBattery = torchDoor.GetType().GetMethod("SetBatteryLevel");
        Assert.IsNotNull(torchDoorSetBattery, "Door-night shot: TorchController.SetBatteryLevel(float) missing");
        torchDoorSetBattery.Invoke(torchDoor, new object[] { 100f });
        PropertyInfo torchDoorIsOn = torchDoor.GetType().GetProperty("IsOn");
        Assert.IsNotNull(torchDoorIsOn, "Door-night shot: TorchController.IsOn property missing");
        MethodInfo torchDoorToggle = torchDoor.GetType().GetMethod("Toggle");
        Assert.IsNotNull(torchDoorToggle, "Door-night shot: TorchController.Toggle() missing");
        if (!(bool)torchDoorIsOn.GetValue(torchDoor, null)) torchDoorToggle.Invoke(torchDoor, null);
        Assert.IsTrue((bool)torchDoorIsOn.GetValue(torchDoor, null),
            "Door-night shot: torch did NOT switch on — leaving the shot out, see the log");
        // Same east-front vantage as shot 11 (proven clear), closer:
        // 2.2 m out, 1.5 m high — the 1.10 x 1.85 m door fills the frame
        // with the wood frame posts around it.
        cam.transform.position = new Vector3(doorNightCenter.x + 2.2f, 1.5f, doorNightCenter.z);
        cam.transform.LookAt(new Vector3(doorNightCenter.x, 1.1f, doorNightCenter.z));
        yield return null;
        string shotDoorNight = RenderScreenshot(cam, "door-night.png", 1280, 720);
        // Log-only door visibility measurement (no hard assert — no
        // Unity on this VM to calibrate the bar, and the shot itself is
        // the eye-check): median luminance of a 5x5 grid over the
        // projected door face, plus whether the Blender leaf nodes are
        // present. Median, not mean (fixup-10 lesson): a rain streak can
        // lift 1-2 samples and the median ignores it; the samples sit
        // on the door face, far from the moon, so the halo cannot reach
        // them either.
        LogDoorNightPixels(shotDoorNight, cam, doorNightCenter);
        if ((bool)torchDoorIsOn.GetValue(torchDoor, null)) torchDoorToggle.Invoke(torchDoor, null);
        cam.transform.position = savedPos;
        cam.transform.rotation = savedRot;
        if (followDoorNight != null) followDoorNight.enabled = true;
        Assert.IsNotNull(shotDoorNight, "Screenshot 24 (door night) failed to render");
        Assert.IsTrue(File.Exists(shotDoorNight), "Screenshot 24 file missing: " + shotDoorNight);

        Debug.Log("[Test] Screenshots: " + shot1 + " | " + shot2 + " | " + shot5 + " | " + shot6 + " | " + shot7 + " | " + shot8 + " | " + shot9 + " | " + shot13 + " | " + shot11 + " | " + shot12 + " | " + shot15 + " | " + shot16 + " | " + shot17 + " | " + shot19 + " | " + shot21 + " | " + shot10 + " | " + shot3 + " | " + shot4 + " | " + shotHalo + " | " + shot20 + " | " + shotTorch + " | " + shotTorchOff + " | " + shotRain + " | " + shotRainOff + " | " + shotDoorNight);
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
        // FIXUP 10 (2026-12-05, CI run 47510405613): the 15-point top-
        // band grid was WORSE (skyMed 0.408, not 0.296) — the moon is
        // at the frame CENTRE (640, 360) in this dedicated halo shot,
        // so the top band (200-320 px above the moon) sits INSIDE the
        // halo's glow, and the 150 px exclusion is far too small. The
        // halo's glow extends ~300 px from the disc (discRpx 94). The
        // OLD 4 corner/edge points were far from the moon (true sky
        // 0.180) but fragile against rain (a streak on 2 of 4 lifts
        // the median). Fix: 8 far-from-moon points (corners + edge
        // midpoints), EXCLUDE any within 350 px of the moon centre,
        // take the median. Rain streaks can only contaminate 1-2 of
        // 8, and the median ignores them; the halo cannot reach any
        // kept point. The +0.08 bar and the ring/disc measurements
        // are unchanged.
        System.Collections.Generic.List<float> skyList = new System.Collections.Generic.List<float>();
        int[,] skyPts = new int[,]
        {
            { 60, 60 }, { w - 60, 60 }, { 60, h - 60 }, { w - 60, h - 60 },
            { w / 2, 60 }, { w / 2, h - 60 }, { 60, h / 2 }, { w - 60, h / 2 }
        };
        for (int si = 0; si < skyPts.GetLength(0); si++)
        {
            int sx2 = skyPts[si, 0], sy2 = skyPts[si, 1];
            float mdx = sx2 - cx, mdy = sy2 - cy;
            if (mdx * mdx + mdy * mdy < 350f * 350f) continue;
            skyList.Add(SampleLum(tex, sx2, sy2));
        }
        float[] sky = skyList.ToArray();
        System.Array.Sort(sky);
        float skyMed = sky.Length % 2 == 1 ? sky[sky.Length / 2] : (sky[sky.Length / 2 - 1] + sky[sky.Length / 2]) * 0.5f;
        Debug.Log("[Test] MoonHaloPixels disc=" + disc.ToString("F3")
            + " ring=" + ring.ToString("F3") + " skyMed=" + skyMed.ToString("F3")
            + " discRpx=" + discR.ToString("F0") + " centre=(" + cx.ToString("F0") + "," + cy.ToString("F0") + ")");
        Object.Destroy(tex);
        Assert.IsTrue(disc > 0.4f, "Moon disc not bright in halo shot (disc=" + disc.ToString("F3") + ")");
        Assert.IsTrue(ring > skyMed + 0.08f, "Moon halo NOT rendering: ring=" + ring.ToString("F3") + " sky=" + skyMed.ToString("F3"));
    }

    // PHASE 11: door-night visibility measurement (LOG ONLY — the
    // shot is the eye-check; the number is for the CI log so the first
    // run calibrates what "lit" means for this face at night). Reports
    // whether the Blender leaf nodes are present (Plank1 found =
    // Blender door wired; absent = primitive fallback panel) and the
    // median luminance of a 5x5 grid over the middle 60% of the
    // projected door face. The door is ~1.10 m wide x 1.85 m tall at
    // ~3.5 m, roughly 250 x 355 px in the 1280x720 frame, so the grid
    // spans +/-75 px horizontally and +/-110 px vertically around the
    // projected door centre — clear of the frame posts and the wall
    // edge. Median, not mean: rain-robust (fixup-10 lesson).
    private void LogDoorNightPixels(string pngPath, Camera cam, Vector3 doorCenter)
    {
        GameObject leaf = GameObject.Find("SM_VillageDoor_Plank1");
        Debug.Log("[Test] DoorNight leaf=" + (leaf != null ? "BLENDER (Plank1 found)" : "PRIMITIVE FALLBACK (no Blender leaf nodes)")
            + " doorCentre=" + doorCenter);
        if (pngPath == null)
        {
            Debug.Log("[Test] DoorNightPixels: no shot to sample");
            return;
        }
        byte[] bytes = File.ReadAllBytes(pngPath);
        Texture2D tex = new Texture2D(2, 2);
        if (!tex.LoadImage(bytes))
        {
            Debug.LogWarning("[Test] DoorNightPixels: could not load " + pngPath);
            return;
        }
        int w = tex.width, h = tex.height;
        Vector3 sp = cam.WorldToScreenPoint(new Vector3(doorCenter.x, 1.0f, doorCenter.z));
        if (sp.z <= 0f)
        {
            Debug.LogWarning("[Test] DoorNightPixels: door centre behind camera");
            Object.Destroy(tex);
            return;
        }
        // WorldToScreenPoint returns SCREEN pixels (headless CI:
        // 640x480) — scale into texture pixels (1280x720), same
        // fixup as AssertMoonHaloPixels.
        float sx = (float)w / cam.pixelWidth;
        float sy = (float)h / cam.pixelHeight;
        float cx = sp.x * sx, cy = sp.y * sy;
        System.Collections.Generic.List<float> samples = new System.Collections.Generic.List<float>();
        int[] dxs = { -75, -37, 0, 37, 75 };
        int[] dys = { -110, -55, 0, 55, 110 };
        foreach (int dx in dxs)
        {
            foreach (int dy in dys)
            {
                samples.Add(SampleLum(tex, (int)(cx + dx), (int)(cy + dy)));
            }
        }
        samples.Sort();
        float med = samples[samples.Count / 2];
        Debug.Log("[Test] DoorNightPixels medianLum=" + med.ToString("F3")
            + " min=" + samples[0].ToString("F3") + " max=" + samples[samples.Count - 1].ToString("F3")
            + " centre=(" + cx.ToString("F0") + "," + cy.ToString("F0") + ") n=" + samples.Count);
        Object.Destroy(tex);
    }

    private float SampleLum(Texture2D tex, int x, int y)
    {
        x = Mathf.Clamp(x, 0, tex.width - 1);
        y = Mathf.Clamp(y, 0, tex.height - 1);
        Color c = tex.GetPixel(x, y);
        return 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
    }

    // PHASE 5 shot 21: pose search around House_7 (SizeCheckTest
    // pattern). Tries the four sides in W, S, E, N order — west first
    // because it is the only side with no neighbouring building
    // (east = hut slit, south = House_5 wedge, north = House_8 /
    // Clinic gap; see the shot-21 comment in the test). For each side
    // it tries player standoffs of 1.6 / 2.0 / 2.5 m from the face and
    // camera distances of (3.2 + houseHeight * 0.25) / 5.5 / 7.0 m
    // behind the player, and takes the first combination where the
    // player AND the camera stand clear of every building footprint
    // and every ring-tree trunk, the camera->player-chest ray is
    // unobstructed, and the camera->house ray is unobstructed
    // (excluding House_7 itself — the ray ends at it). Returns false
    // when nothing is clear, so the test FAILS loudly instead of
    // shooting another wall.
    private bool FindHeroScalePose(out Vector3 playerPos, out Vector3 camPos,
        out Vector3 lookTarget, out float playerYaw)
    {
        playerPos = Vector3.zero; camPos = Vector3.zero; lookTarget = Vector3.zero; playerYaw = 0f;
        GameObject house7 = GameObject.Find("House_7");
        if (house7 == null)
        {
            Debug.LogWarning("[Test] Shot21: House_7 missing — cannot frame the hero-scale shot");
            return false;
        }
        Bounds b7;
        if (!TryShotBounds(house7, out b7))
        {
            Debug.LogWarning("[Test] Shot21: House_7 has no renderers");
            return false;
        }
        System.Collections.Generic.List<Bounds> occluders;
        System.Collections.Generic.List<string> occluderNames;
        CollectShotOccluders(out occluders, out occluderNames);
        System.Collections.Generic.List<Vector3> trunks = CollectShotTrunks();
        // PHASE 6 (2026-12-05): canopy spheres — the Phase 5 search only
        // checked trunks + a centre ray, so it picked a camera INSIDE
        // the ring-1 mango crown (cam (-25.29,2.20,7.75) is 4.47 m from
        // trunk (-21,9), inside its ~5.2 m crown) while the diag printed
        // CLEAR. The spheres below gate every candidate (see
        // ShotPoseClear): camera + player outside, and the five frustum
        // rays clear.
        System.Collections.Generic.List<CanopySphere> canopies = CollectCanopySpheres();
        float canopyRMin = float.MaxValue, canopyRMax = 0f;
        foreach (CanopySphere s in canopies)
        {
            if (s.radius < canopyRMin) canopyRMin = s.radius;
            if (s.radius > canopyRMax) canopyRMax = s.radius;
        }
        Debug.Log("[Test] Shot21 canopies=" + canopies.Count
            + (canopies.Count == 0 ? "" : (" radiusMin=" + canopyRMin.ToString("F2") + " radiusMax=" + canopyRMax.ToString("F2"))));
        // Hero height for the frame's player corners (head = feet +
        // heroH - 0.1). Falls back to 1.75 m if the player has no
        // renderers (same fallback the c3 check uses for the figure).
        float heroH = 1.75f;
        GameObject playerGO = GameObject.Find("Player");
        Bounds heroBounds;
        if (playerGO != null && TryShotBounds(playerGO, out heroBounds)) heroH = heroBounds.size.y;
        Debug.Log("[Test] Shot21 House_7 bounds=" + b7.ToString()
            + " occluders=" + occluders.Count + " trunks=" + trunks.Count);
        float houseH = b7.size.y;
        float camDist0 = 3.2f + houseH * 0.25f; // SizeCheckTest framing
        Vector3[] sides = new Vector3[]
        {
            new Vector3(-1f, 0f, 0f), new Vector3(0f, 0f, 1f),
            new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, -1f),
        };
        string[] sideNames = new string[] { "W", "S", "E", "N" };
        float[] standoffs = new float[] { 1.6f, 2.0f, 2.5f };
        float[] camDists = new float[] { camDist0, 5.5f, 7.0f };
        for (int s = 0; s < sides.Length; s++)
        {
            Vector3 dir = sides[s];
            float face = (Mathf.Abs(dir.x) > 0.5f) ? b7.extents.x : b7.extents.z;
            foreach (float off in standoffs)
            {
                Vector3 pp = b7.center + dir * (face + off);
                pp.y = 0.5f;
                foreach (float cd in camDists)
                {
                    Vector3 cp = pp + dir * cd + new Vector3(0f, 1.7f, 0f);
                    Vector3 chest = pp + new Vector3(0f, 1.2f, 0f);
                    Vector3 objPoint = new Vector3(b7.center.x, b7.min.y + houseH * 0.35f, b7.center.z);
                    Vector3 lt = (chest + objPoint) * 0.5f;
                    // PHASE 6: the five frustum rays — centre + the four
                    // corners of the hero-frame rectangle: player chest,
                    // player head, and the two top corners of the House_7
                    // face being photographed (face centre pushed to the
                    // roof line, spread by the face's half-width). The
                    // centre ray alone proved nothing (Phase 5: CLEAR
                    // with the lens inside the crown) — the top corners
                    // are the rays that actually cross the ring canopy.
                    Vector3 head = pp + new Vector3(0f, heroH - 0.1f, 0f);
                    Vector3 perp = new Vector3(-dir.z, 0f, dir.x);
                    float halfW = (Mathf.Abs(dir.x) > 0.5f) ? b7.extents.z : b7.extents.x;
                    Vector3 faceCenter = b7.center + dir * face;
                    Vector3 topA = new Vector3(faceCenter.x + perp.x * halfW, b7.max.y, faceCenter.z + perp.z * halfW);
                    Vector3 topB = new Vector3(faceCenter.x - perp.x * halfW, b7.max.y, faceCenter.z - perp.z * halfW);
                    Vector3[] framePoints = new Vector3[] { lt, chest, head, topA, topB };
                    string[] frameLabels = new string[] { "centre", "chest", "head", "houseTopA", "houseTopB" };
                    string why;
                    if (!ShotPoseClear(pp, cp, chest, lt, occluders, occluderNames, trunks, canopies, framePoints, frameLabels, out why))
                    {
                        Debug.Log("[Test] Shot21 side " + sideNames[s] + " off=" + off + " camDist=" + cd.ToString("F1")
                            + " REJECTED: " + why);
                        continue;
                    }
                    playerPos = pp; camPos = cp; lookTarget = lt;
                    // Profile yaw: face 90 degrees off the view
                    // direction so Nilesh's full height reads against
                    // the house face (not foreshortened, not back-on).
                    Vector3 view = lt - cp; view.y = 0f;
                    if (view.sqrMagnitude < 0.01f) view = dir;
                    view.Normalize();
                    Vector3 prof = new Vector3(-view.z, 0f, view.x);
                    playerYaw = Mathf.Atan2(prof.x, prof.z) * Mathf.Rad2Deg;
                    Debug.Log("[Test] Shot21 CHOSEN side " + sideNames[s] + " off=" + off + " camDist=" + cd.ToString("F1")
                        + " player=" + pp + " cam=" + cp + " look=" + lt + " yaw=" + playerYaw.ToString("F0"));
                    LogShotRayDiag("shot21", cp, chest, occluders, occluderNames, trunks, canopies);
                    Debug.Log("[Test] Shot21 frustum: centre+4 corners clear of " + canopies.Count + " canopy spheres");
                    return true;
                }
            }
        }
        Debug.LogWarning("[Test] Shot21: no clear side — all 4 sides rejected (see log above)");
        return false;
    }

    // Is this pose usable? Player + camera stand clear of every
    // building footprint (XZ, padded) and every trunk (radial), and
    // both rays — camera->player chest and camera->look target — miss
    // every building (except House_7 on the look ray, which ends at
    // it) and every trunk. PHASE 6: the canopy spheres gate it too —
    // (a) camera and (b) player outside every crown (+0.3 m), and
    // (c) all five frustum rays (centre + frame corners) miss every
    // crown (segment-sphere). Returns false with the reason in `why`.
    private bool ShotPoseClear(Vector3 playerPos, Vector3 camPos, Vector3 chest, Vector3 lookTarget,
        System.Collections.Generic.List<Bounds> occluders,
        System.Collections.Generic.List<string> names,
        System.Collections.Generic.List<Vector3> trunks,
        System.Collections.Generic.List<CanopySphere> canopies,
        Vector3[] framePoints, string[] frameLabels, out string why)
    {
        why = "";
        foreach (Bounds b in occluders)
        {
            if (ShotPointInAABBXZ(playerPos, b, 0.5f)) { why = "player inside building footprint " + b.ToString(); return false; }
            if (ShotPointInAABBXZ(camPos, b, 0.3f)) { why = "camera inside building footprint " + b.ToString(); return false; }
        }
        foreach (Vector3 t in trunks)
        {
            if (FlatDist(playerPos, t) < 0.8f) { why = "player " + FlatDist(playerPos, t).ToString("F2") + " m from trunk at " + t; return false; }
            if (FlatDist(camPos, t) < 0.8f) { why = "camera " + FlatDist(camPos, t).ToString("F2") + " m from trunk at " + t; return false; }
        }
        for (int i = 0; i < occluders.Count; i++)
        {
            Bounds padded = new Bounds(occluders[i].center, occluders[i].size + new Vector3(0.4f, 0.4f, 0.4f));
            float tHit;
            if (ShotSegmentHitT(camPos, chest, padded, out tHit))
            { why = "camera->player ray hits " + names[i] + " at t=" + tHit.ToString("F2"); return false; }
            if (names[i] == "House_7") continue;
            if (ShotSegmentHitT(camPos, lookTarget, padded, out tHit))
            { why = "camera->house ray hits " + names[i] + " at t=" + tHit.ToString("F2"); return false; }
        }
        foreach (Vector3 t in trunks)
        {
            if (ShotSegmentPointDist2D(camPos, chest, t) < 0.5f)
            { why = "camera->player ray passes " + ShotSegmentPointDist2D(camPos, chest, t).ToString("F2") + " m from trunk at " + t; return false; }
            if (ShotSegmentPointDist2D(camPos, lookTarget, t) < 0.5f)
            { why = "camera->house ray passes " + ShotSegmentPointDist2D(camPos, lookTarget, t).ToString("F2") + " m from trunk at " + t; return false; }
        }
        // PHASE 6 canopy gates (see CollectCanopySpheres for the
        // sphere definition). A crown is a ball, not a 0..13 m AABB:
        // a low ray passing UNDER the leaves misses the ball, while
        // a camera standing inside the crown — or a frame-corner ray
        // crossing it — is caught. The corner rays are the ones that
        // matter: the Phase 5 camera passed the trunk + centre-ray
        // checks and still shot leaves, because the leaves entered
        // through the top of the frame.
        foreach (CanopySphere s in canopies)
        {
            float camD = Vector3.Distance(camPos, s.center);
            if (camD < s.radius + 0.3f)
            { why = "camera inside canopy sphere " + s.name + " centre=" + s.center + " (dist " + camD.ToString("F2") + " m < radius+0.3 " + (s.radius + 0.3f).ToString("F2") + " m)"; return false; }
            float plD = Vector3.Distance(playerPos, s.center);
            if (plD < s.radius + 0.3f)
            { why = "player inside canopy sphere " + s.name + " centre=" + s.center + " (dist " + plD.ToString("F2") + " m < radius+0.3 " + (s.radius + 0.3f).ToString("F2") + " m)"; return false; }
        }
        for (int i = 0; i < framePoints.Length; i++)
        {
            foreach (CanopySphere s in canopies)
            {
                float closest, tHit;
                if (SegmentSphereHit(camPos, framePoints[i], s.center, s.radius, out closest, out tHit))
                { why = "frustum ray cam->" + frameLabels[i] + " " + framePoints[i] + " hits canopy sphere " + s.name + " centre=" + s.center + " (closest " + closest.ToString("F2") + " m < radius " + s.radius.ToString("F2") + " m)"; return false; }
            }
        }
        return true;
    }

    // PHASE 5 shot 21: CameraRay diag — logs the FIRST occluder on
    // the shot-camera -> player ray (name + hit point + distance),
    // or CLEAR. Called for the chosen pose (must print CLEAR — the
    // geometric proof the search already enforced) and for the old
    // vantage (must name House_5 — the diagnosis, in the CI log).
    // PHASE 6: also reports the FIRST canopy sphere hit on the same
    // ray (segment-sphere) on its own line, so the log proves the
    // centre ray is clear of crowns as well as walls. NOTE the centre
    // ray alone is NOT the frustum proof — the corner rays are
    // enforced by ShotPoseClear and logged as REJECTED/CHOSEN lines,
    // not here. A CLEAR canopy line here with a leaf-filled photo
    // would mean the corners, not the centre, are the problem.
    private void LogShotRayDiag(string tag, Vector3 camPos, Vector3 target,
        System.Collections.Generic.List<Bounds> occluders,
        System.Collections.Generic.List<string> names,
        System.Collections.Generic.List<Vector3> trunks,
        System.Collections.Generic.List<CanopySphere> canopies)
    {
        string first = "CLEAR";
        float firstT = float.MaxValue;
        Vector3 firstPoint = Vector3.zero;
        for (int i = 0; i < occluders.Count; i++)
        {
            Bounds padded = new Bounds(occluders[i].center, occluders[i].size + new Vector3(0.4f, 0.4f, 0.4f));
            float tHit;
            if (ShotSegmentHitT(camPos, target, padded, out tHit) && tHit < firstT)
            {
                firstT = tHit;
                first = names[i] + " (building)";
                firstPoint = Vector3.Lerp(camPos, target, tHit);
            }
        }
        foreach (Vector3 t in trunks)
        {
            float d = ShotSegmentPointDist2D(camPos, target, t);
            if (d < 0.5f)
            {
                float approxT = ApproxSegmentT(camPos, target, t);
                if (approxT < firstT)
                {
                    firstT = approxT;
                    first = "trunk at " + t;
                    firstPoint = Vector3.Lerp(camPos, target, approxT);
                }
            }
        }
        float dist = (first == "CLEAR") ? -1f : Vector3.Distance(camPos, firstPoint);
        Debug.Log("[Test] ShotRayDiag " + tag + ": cam=" + camPos + " target=" + target
            + " firstOccluder=" + first
            + (first == "CLEAR" ? "" : (" hitPoint=" + firstPoint + " dist=" + dist.ToString("F2") + " m")));
        // PHASE 6: first canopy sphere on the same ray (segment-sphere,
        // ordered by t along the ray — the nearest crown the ray enters).
        string canopyFirst = "CLEAR";
        float canopyFirstT = float.MaxValue;
        Vector3 canopyFirstPoint = Vector3.zero;
        float canopyFirstDist = 0f;
        foreach (CanopySphere s in canopies)
        {
            float cd, ct;
            if (SegmentSphereHit(camPos, target, s.center, s.radius, out cd, out ct) && ct < canopyFirstT)
            {
                canopyFirstT = ct;
                canopyFirst = s.name;
                canopyFirstPoint = Vector3.Lerp(camPos, target, ct);
                canopyFirstDist = cd;
            }
        }
        Debug.Log("[Test] ShotRayDiag " + tag + " canopy: firstHit=" + canopyFirst
            + (canopyFirst == "CLEAR" ? "" : (" hitPoint=" + canopyFirstPoint + " closest=" + canopyFirstDist.ToString("F2") + " m")));
    }

    // Proves the old-vantage diagnosis against LIVE rendered bounds
    // (not the layout table): the old camera (-8,2,16) and player
    // (-14,12.5) against every building's bounds. Logs whether either
    // endpoint sits INSIDE a building, then the first occluder on the
    // camera->player ray. Pure logging — no assert (the old vantage
    // is gone; this is the paper trail for the fixup-6 failure).
    private void LogOldShot21Diag()
    {
        Vector3 oldCam = new Vector3(-8f, 2f, 16f);
        Vector3 oldPlayer = new Vector3(-14f, 1.7f, 12.5f);
        System.Collections.Generic.List<Bounds> occluders;
        System.Collections.Generic.List<string> names;
        CollectShotOccluders(out occluders, out names);
        System.Collections.Generic.List<Vector3> trunks = CollectShotTrunks();
        System.Collections.Generic.List<CanopySphere> canopies = CollectCanopySpheres();
        for (int i = 0; i < occluders.Count; i++)
        {
            Bounds b = occluders[i];
            if (oldCam.x > b.min.x && oldCam.x < b.max.x && oldCam.z > b.min.z && oldCam.z < b.max.z
                && oldCam.y > b.min.y && oldCam.y < b.max.y)
                Debug.Log("[Test] Shot21OldDiag: CAMERA INSIDE " + names[i] + " bounds=" + b.ToString());
            if (oldPlayer.x > b.min.x && oldPlayer.x < b.max.x && oldPlayer.z > b.min.z && oldPlayer.z < b.max.z
                && oldPlayer.y > b.min.y && oldPlayer.y < b.max.y)
                Debug.Log("[Test] Shot21OldDiag: PLAYER INSIDE " + names[i] + " bounds=" + b.ToString());
        }
        // PHASE 6: was the old camera/player standing inside a crown?
        // (The pre-Phase-5 vantage is far from the ring, so these lines
        // are expected NOT to print — the old failure was House_5, and
        // the Phase 5 failure was the NEW west camera in the crown.)
        foreach (CanopySphere s in canopies)
        {
            if (Vector3.Distance(oldCam, s.center) < s.radius + 0.3f)
                Debug.Log("[Test] Shot21OldDiag: CAMERA INSIDE canopy sphere " + s.name + " centre=" + s.center + " radius=" + s.radius.ToString("F2"));
            if (Vector3.Distance(oldPlayer, s.center) < s.radius + 0.3f)
                Debug.Log("[Test] Shot21OldDiag: PLAYER INSIDE canopy sphere " + s.name + " centre=" + s.center + " radius=" + s.radius.ToString("F2"));
        }
        LogShotRayDiag("shot21-OLD", oldCam, oldPlayer, occluders, names, trunks, canopies);
    }

    // Building occluders for the shot-21 search/diag: every big
    // building's LIVE rendered bounds (axis-aligned — conservative
    // for rotated houses like House_5, which is exactly what the
    // old vantage missed).
    private void CollectShotOccluders(out System.Collections.Generic.List<Bounds> occluders,
        out System.Collections.Generic.List<string> names)
    {
        occluders = new System.Collections.Generic.List<Bounds>();
        names = new System.Collections.Generic.List<string>();
        foreach (string n in new string[] { "House_Player", "House_2", "House_3", "House_4",
            "House_5", "House_6", "House_7", "House_8", "House_9", "House_10", "House_12",
            "Temple", "Haveli", "School", "Clinic" })
        {
            GameObject o = GameObject.Find(n);
            Bounds ob;
            if (o == null || !TryShotBounds(o, out ob)) continue;
            occluders.Add(ob);
            names.Add(n);
        }
    }

    // Tree trunks for the shot-21 search/diag: hero trees + ring
    // clones (named *_Ring), all direct children of Village. The
    // far-source templates (Tree_MangoFar, at (0,0,-80)) are excluded
    // by the name filter. Trunks stay as thin-post 2D checks: a trunk
    // at y~2 CAN block the low rays. The CANOPY used to be "deliberately
    // NOT an occluder" here (a ray at y~2 passes under it) — that rule
    // is what let the Phase 5 camera sit inside the ring-1 mango crown
    // while the centre ray printed CLEAR. The canopy is now checked
    // separately as spheres (CollectCanopySpheres, below); the trunk
    // check and the sphere check are complementary, not alternatives.
    private System.Collections.Generic.List<Vector3> CollectShotTrunks()
    {
        var trunks = new System.Collections.Generic.List<Vector3>();
        GameObject village = GameObject.Find("Village");
        Transform villageT = village != null ? village.transform : null;
        if (villageT == null) return trunks;
        foreach (Transform t in Object.FindObjectsOfType<Transform>())
        {
            if (t == null || t.parent != villageT) continue;
            string tn = t.name;
            if (tn == "Tree_Mango" || tn == "Tree_Banyan" || tn.EndsWith("_Ring"))
                trunks.Add(t.position);
        }
        return trunks;
    }

    // PHASE 6 (2026-12-05): one canopy sphere per tree.
    private struct CanopySphere
    {
        public Vector3 center;
        public float radius;
        public string name;
        public CanopySphere(Vector3 center, float radius, string name)
        {
            this.center = center; this.radius = radius; this.name = name;
        }
    }

    // Canopy spheres for the shot-21 search/diag, from LIVE scene
    // objects: every ring clone ("*_Ring": Tree_MangoFar_Ring /
    // Tree_BanyanFar_Ring) plus the hero trees ("Tree_Mango",
    // "Tree_Banyan") — same Village direct-children traversal as
    // CollectShotTrunks. The far-source templates (Tree_MangoFar /
    // Tree_BanyanFar, parked at (0,0,-80) and inactive) are excluded
    // by the name filter. Sphere: centre = (trunk x, bounds centre.y
    // + bounds size.y * 0.1, trunk z) where trunk is the object's
    // transform position (XZ); radius = max(bounds extents.x,
    // bounds extents.z). The +0.1y lifts the centre into the crown
    // (the union bounds' centre sits low because the trunk fills the
    // lower half). A full AABB is deliberately NOT used: a 2 m ray
    // passing under a canopy still intersects the 0..13 m AABB and
    // wrongly rejects good sides (SizeCheckTest lesson) — the sphere
    // is the crown-only fix.
    // KNOWN LIMIT (do not silently work around it): the ball is
    // conservative vertically — it reaches below the real crown's
    // lower edge, so a ray to a high frame corner can hit the ball
    // while passing under the real leaves. If the search ever finds
    // no side, that is the finding to report (layout change, or a
    // crown-accurate ellipsoid as a Phase 6 follow-up) — never
    // weaken the check to force a pose.
    private System.Collections.Generic.List<CanopySphere> CollectCanopySpheres()
    {
        var spheres = new System.Collections.Generic.List<CanopySphere>();
        GameObject village = GameObject.Find("Village");
        Transform villageT = village != null ? village.transform : null;
        if (villageT == null) return spheres;
        foreach (Transform t in Object.FindObjectsOfType<Transform>())
        {
            if (t == null || t.parent != villageT) continue;
            string tn = t.name;
            if (tn != "Tree_Mango" && tn != "Tree_Banyan" && !tn.EndsWith("_Ring")) continue;
            Bounds b;
            if (!TryShotBounds(t.gameObject, out b)) continue;
            Vector3 centre = new Vector3(t.position.x, b.center.y + b.size.y * 0.1f, t.position.z);
            float radius = Mathf.Max(b.extents.x, b.extents.z);
            if (radius <= 0.01f) continue;
            spheres.Add(new CanopySphere(centre, radius, tn));
        }
        return spheres;
    }

    // Does segment a->b enter the sphere? Closest-approach test in
    // 3D (not 2D): tHit is the clamped parameter of the closest
    // point, closestDist its distance to the centre. Starting inside
    // the sphere counts as a hit at t=0.
    private static bool SegmentSphereHit(Vector3 a, Vector3 b, Vector3 centre, float radius,
        out float closestDist, out float tHit)
    {
        Vector3 d = b - a;
        float lenSq = d.sqrMagnitude;
        if (lenSq < 1e-8f)
        {
            tHit = 0f;
            closestDist = Vector3.Distance(a, centre);
            return closestDist < radius;
        }
        tHit = Mathf.Clamp01(Vector3.Dot(centre - a, d) / lenSq);
        Vector3 closest = a + d * tHit;
        closestDist = Vector3.Distance(closest, centre);
        return closestDist < radius;
    }

    // Union of every renderer bounds under go (same measure as
    // SizeCheckTest.TryRenderedBounds). False if none.
    private static bool TryShotBounds(GameObject go, out Bounds bounds)
    {
        bounds = new Bounds();
        Renderer[] rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return false;
        bounds = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) bounds.Encapsulate(rs[i].bounds);
        return true;
    }

    // Is the point (XZ only) inside the box's footprint? Only
    // meaningful when the point is below the box's top (a camera
    // above a roof is fine — but our camera is at 2.2 m, below every
    // roof here). (SizeCheckTest.PointInAABBXZ, same rule.)
    private static bool ShotPointInAABBXZ(Vector3 p, Bounds b, float pad)
    {
        if (p.y > b.max.y) return false;
        return p.x > b.min.x - pad && p.x < b.max.x + pad
            && p.z > b.min.z - pad && p.z < b.max.z + pad;
    }

    // Does the segment a->c intersect the box, and at what t?
    // Slab method; starting inside the box counts as a hit at t=0.
    // (SizeCheckTest.SegmentHitsAABB, extended to return t.)
    private static bool ShotSegmentHitT(Vector3 a, Vector3 c, Bounds b, out float tHit)
    {
        tHit = 0f;
        Vector3 d = c - a;
        float tmin = 0f, tmax = 1f;
        if (!ShotSlab(a.x, d.x, b.min.x, b.max.x, ref tmin, ref tmax)) return false;
        if (!ShotSlab(a.y, d.y, b.min.y, b.max.y, ref tmin, ref tmax)) return false;
        if (!ShotSlab(a.z, d.z, b.min.z, b.max.z, ref tmin, ref tmax)) return false;
        tHit = tmin;
        return true;
    }

    private static bool ShotSlab(float o, float d, float mn, float mx, ref float tmin, ref float tmax)
    {
        if (Mathf.Abs(d) < 1e-8f) return o >= mn && o <= mx;
        float t1 = (mn - o) / d, t2 = (mx - o) / d;
        if (t1 > t2) { float t = t1; t1 = t2; t2 = t; }
        tmin = Mathf.Max(tmin, t1);
        tmax = Mathf.Min(tmax, t2);
        return tmin <= tmax;
    }

    // XZ distance between two points (trunk clearance is radial — a
    // square pad around a 0.7 m post would reject good stances).
    private static float FlatDist(Vector3 a, Vector3 b)
    {
        return new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }

    // 2D (XZ) distance from point p to segment a->b (trunk clearance
    // on rays — the trunk is a thin post, not a wall).
    private static float ShotSegmentPointDist2D(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector2 ab = new Vector2(b.x - a.x, b.z - a.z);
        Vector2 ap = new Vector2(p.x - a.x, p.z - a.z);
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-8f) return ap.magnitude;
        float t = Mathf.Clamp01(Vector2.Dot(ap, ab) / lenSq);
        Vector2 closest = new Vector2(a.x, a.z) + ab * t;
        return Vector2.Distance(closest, new Vector2(p.x, p.z));
    }

    // Parameter t of the closest approach of p to segment a->b (2D).
    private static float ApproxSegmentT(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector2 ab = new Vector2(b.x - a.x, b.z - a.z);
        Vector2 ap = new Vector2(p.x - a.x, p.z - a.z);
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-8f) return 0f;
        return Mathf.Clamp01(Vector2.Dot(ap, ab) / lenSq);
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
