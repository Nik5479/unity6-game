using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// Phase 1 size check (2026-11-08): the village must be REAL size —
/// Nilesh 1.75 m against a 10 m temple, 5.5 m houses, a 13 m banyan,
/// a 1.45 m cow and a 1.5 m Ambassador. The owner's phone video showed
/// the hero as tall as the temple and the houses, so this test asserts
/// every large object's rendered-bounds height against the real-size
/// table AND renders Nilesh standing next to each one (960x540 PNGs in
/// TestScreenshots/size-&lt;name&gt;.png) for the CI artifact — the
/// screenshots are the proof a human judges, the assertions are the gate.
/// </summary>
public class SizeCheckTest
{
    private struct Landmark
    {
        public string goName;
        public string slug;
        public float minH;
        public float maxH;
        // PHASE 5: try the sun-lit sides first for this landmark
        // (banyan only — its SW/centre side is backlit black).
        public bool sunSideFirst;
        public Landmark(string goName, string slug, float minH, float maxH, bool sunSideFirst = false)
        {
            this.goName = goName; this.slug = slug; this.minH = minH; this.maxH = maxH;
            this.sunSideFirst = sunSideFirst;
        }
    }

    private static readonly Landmark[] kLandmarks = new Landmark[]
    {
        new Landmark("Temple", "temple", 10f, 14f),
        new Landmark("Haveli", "haveli", 6f, 10f),
        new Landmark("House_2", "house2", 4f, 7f),
        new Landmark("House_5", "house5", 4f, 7f),
        new Landmark("Tree_Banyan", "banyan", 12f, 18f, true),
        // ROUND 5: Tree_Palm (hero palm) was REMOVED — its trunk is
        // stacked plates in the model and no verified replacement exists.
        // The mango is the replacement tree landmark (9 m, same range).
        new Landmark("Tree_Mango", "mango", 8f, 12f),
        new Landmark("Cow", "cow", 1.2f, 1.7f),
        new Landmark("HeroCar", "herocar", 1.3f, 1.7f),
    };

    [UnityTest]
    public IEnumerator PlayerScaleVsLandmarks()
    {
        // testMode: all runs this test in EditMode too, where
        // SceneManager.LoadSceneAsync is not allowed. Skip in EditMode.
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
        Debug.Log("[SizeCheck] Waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1.5f);

        var player = GameObject.Find("Player");
        Assert.IsNotNull(player, "Player not found in Main scene");
        var cam = Camera.main;
        Assert.IsNotNull(cam, "Main Camera not found in Main scene");

        // (1) Nilesh himself must be real size: 1.70-1.80 m tall.
        GameObject nilesh = GameObject.Find("Player/Nilesh");
        GameObject hero = nilesh != null ? nilesh : player;
        Bounds heroBounds;
        Assert.IsTrue(TryRenderedBounds(hero, out heroBounds),
            "Nilesh has no renderers — real model did not build");
        float heroH = heroBounds.size.y;
        Debug.Log("[SizeCheck] Nilesh height: " + heroH + " m (expected 1.70-1.80)");
        Assert.GreaterOrEqual(heroH, 1.6f, "Nilesh is too short: " + heroH + " m");
        Assert.LessOrEqual(heroH, 1.9f, "Nilesh is too tall: " + heroH + " m");

        // (2) Each landmark: height in range, then Nilesh beside it.
        Behaviour follow = cam.GetComponent("CameraFollow") as Behaviour;
        if (follow != null) follow.enabled = false;
        Vector3 savedPlayerPos = player.transform.position;
        Quaternion savedPlayerRot = player.transform.rotation;
        Vector3 savedCamPos = cam.transform.position;
        Quaternion savedCamRot = cam.transform.rotation;

        // Occluders for the pose search: every big BUILDING, so the camera
        // never ends up staring at a wall instead of the landmark (first
        // run: House_5's shot was blocked by the player's hut, the cow's
        // by House_2). PHASE 6 (2026-12-05): trees ARE occluders now —
        // as canopy SPHERES (CollectCanopySpheres), not as full AABBs.
        // The old "trees are deliberately NOT occluders" rule existed
        // because a ray at 2 m height passing under a canopy still
        // intersects the canopy's 0..13 m AABB, which wrongly rejected
        // good sides — the haveli and banyan shots regressed to jungle
        // foliage when trees were included. A crown-only sphere fixes
        // that: the ball is centred on the crown, so a low ray passing
        // under the leaves misses it, while a camera standing inside
        // the crown (or a view ray through it) is caught. A trunk on
        // the ray is thin enough to see past — trunks stay
        // non-occluders.
        System.Collections.Generic.List<Bounds> buildings = new System.Collections.Generic.List<Bounds>();
        System.Collections.Generic.List<string> buildingNames = new System.Collections.Generic.List<string>();
        // PHASE 7 (2026-12-05): the six expansion houses are occluders
        // now - the pre-expansion list let the mango side-0 view ray
        // pass straight through House_9 (-8.5,-0.55) and fill the frame
        // with its roof (Phase 6). House_13 is gated off
        // (GameObject.Find returns null, skipped below) - harmless.
        // NOTE: this moves the currently-good House_5 side-1 pose -
        // its camera sits 0.16 m from House_8's wall, inside the 0.3 m
        // pad - so House_5 will pick a different side in CI. That is
        // the fix working (the old pose was only "good" because
        // House_8 was not an occluder); the new House_5 shot must
        // still be checked clear in the CI photos.
        string[] buildingNameList = { "House_Player", "House_2", "House_3", "House_4", "House_5", "House_6",
            "House_7", "House_8", "House_9", "House_10", "House_12", "House_13",
            "Temple", "Haveli", "School", "Clinic" };
        foreach (string n in buildingNameList)
        {
            GameObject o = GameObject.Find(n);
            Bounds ob;
            if (o == null || !TryRenderedBounds(o, out ob)) continue;
            buildings.Add(ob);
            buildingNames.Add(n);
        }
        // PHASE 6: canopy spheres, collected once (the trees never move
        // during this test). See CollectCanopySpheres for the definition.
        System.Collections.Generic.List<CanopySphere> canopies = CollectCanopySpheres();
        Debug.Log("[SizeCheck] Canopy spheres: " + canopies.Count);

        foreach (Landmark lm in kLandmarks)
        {
            GameObject go = GameObject.Find(lm.goName);
            Assert.IsNotNull(go, "Landmark missing: " + lm.goName);
            Bounds b;
            Assert.IsTrue(TryRenderedBounds(go, out b),
                lm.goName + " has no renderers — model did not build");
            float h = b.size.y;
            Debug.Log("[SizeCheck] " + lm.goName + " height: " + h
                + " m (expected " + lm.minH + "-" + lm.maxH + ")");
            // Tolerance 0.05 m: rendered bounds are float32 sums over
            // transformed vertices, so a model normalised to exactly
            // 10 m reads back as 9.999998 m (seen 2026-11-08 — the first
            // run failed the Temple on 2 micrometres). 5 cm is far below
            // any scale error a human could see.
            Assert.GreaterOrEqual(h, lm.minH - 0.05f,
                lm.goName + " is too short: " + h + " m (expected >= " + lm.minH + ")");
            Assert.LessOrEqual(h, lm.maxH + 0.05f,
                lm.goName + " is too tall: " + h + " m (expected <= " + lm.maxH + ")");

            // Pose: player 2.2 m clear of the footprint, facing the
            // object; camera behind the player (further from the object,
            // 3.2 m + 0.25 m per metre of object height so tall objects
            // still fit the frame). Try the village-centre side first,
            // then the other three sides: the centre side can be blocked
            // by another building between the camera and the target, and
            // a blocked shot proves nothing. A side is usable when the
            // player and camera stand clear of every building and the
            // view ray reaches the target without crossing any occluder.
            // Sun-side landmarks (banyan) try the sides in lit-first
            // order instead — see the sun block below.
            Vector3 toCentre = new Vector3(-b.center.x, 0f, -b.center.z);
            if (toCentre.sqrMagnitude < 0.01f) toCentre = Vector3.forward;
            toCentre.Normalize();
            float clear = Mathf.Max(b.extents.x, b.extents.z) + 2.2f;
            float camDist = 3.2f + h * 0.25f;
            Vector3 playerPos = Vector3.zero;
            Vector3 camPos = Vector3.zero;
            Vector3 lookTarget = Vector3.zero;
            int usedSide = -1;
            // PHASE 7 FIXUP (2026-12-05) - the 45 deg grid stepped OVER
            // the mango's clear windows: run 47434188869 rejected all
            // 16 poses (8 bearings x 2 standoffs). Geometry from the
            // live bounds: House_9 (x -11.25..-5.75) kills bearing 0
            // (camera inside it), House_8 (x -20.36..-16.14, z
            // -1.79..4.79) clips the bearing-315 view ray, the School
            // (z -19..-9.3) kills the south bearings, ring-2 crowns
            // (-28.5,-8) r6.94 and (-30,0) r6.28 kill the west ones.
            // The clear windows are only ~22 deg wide — the House_9 W
            // / House_8 S gap at ~337 deg and the House_9 S / School N
            // gap at ~22 deg — so the grid now samples 16 bearings at
            // 22.5 deg steps (TryBearingGrid). Same PoseClear gates,
            // same standoffs, still FAIL LOUDLY (the old centre-side
            // fallback shot House_9's roof).
            if (lm.slug == "mango")
            {
                Vector3 gpp, gcp, glt;
                int gb;
                if (TryBearingGrid(b, h, toCentre, lm.goName, buildings, buildingNames, canopies,
                    new float[] { 3.5f, 5.5f },
                    out gpp, out gcp, out glt, out gb))
                {
                    playerPos = gpp;
                    camPos = gcp;
                    lookTarget = glt;
                    usedSide = gb;
                }
                else
                {
                    Assert.Fail("mango: no clear pose from 16 bearings x 2 standoffs - see rejection lines above");
                }
            }
            // PHASE 5 (2026-12-04) — banyan sun-side: the hero banyan's
            // canopy reads BLACK from the village-centre (SW) side
            // because the day sun sits ENE/N (DayNightCycle.SetSun:
            // Euler(35, -30) -> toward-sun ~ (0.50, -0.87) XZ) — the
            // SW shot looks straight into the sun, so the
            // camera-facing canopy is the shaded back side. Read the
            // sun direction from the live Directional Light at shot
            // time and try the sides in lit-first order (most
            // sun-aligned first) for sunSideFirst landmarks. Other
            // landmarks keep the old order (their shots already read
            // correctly — do not reframe the whole suite). Materials
            // are NOT touched (Phase 4 fixup proved the banyan
            // material is already correct — this was a lighting angle,
            // not a material bug).
            Vector3 sunDir = SunSideDirection();
            if (lm.sunSideFirst)
            {
                Debug.Log("[SizeCheck] " + lm.goName + " sun-side order: sunDir=" + sunDir
                    + (sunDir == Vector3.zero ? " (no directional light — centre-side order kept)" : ""));
            }
            int[] sideOrder = new int[] { 0, 1, 2, 3 };
            if (lm.sunSideFirst && sunDir != Vector3.zero)
            {
                // Sort the 4 side dirs by alignment with the sun
                // (camera on the sun side = sun behind the camera,
                // canopy front-lit). Simple selection sort — 4 elements.
                float[] align = new float[4];
                for (int i = 0; i < 4; i++)
                {
                    Vector3 d = Quaternion.Euler(0f, i * 90f, 0f) * toCentre;
                    d.y = 0f; d.Normalize();
                    align[i] = Vector3.Dot(d, sunDir);
                }
                for (int i = 0; i < 4; i++)
                    for (int j = i + 1; j < 4; j++)
                        if (align[sideOrder[j]] > align[sideOrder[i]])
                        { int t = sideOrder[i]; sideOrder[i] = sideOrder[j]; sideOrder[j] = t; }
                Debug.Log("[SizeCheck] " + lm.goName + " side order by sun alignment: "
                    + sideOrder[0] + "(" + align[sideOrder[0]].ToString("F2") + ") "
                    + sideOrder[1] + "(" + align[sideOrder[1]].ToString("F2") + ") "
                    + sideOrder[2] + "(" + align[sideOrder[2]].ToString("F2") + ") "
                    + sideOrder[3] + "(" + align[sideOrder[3]].ToString("F2") + ")");
            }
            // PHASE 8 (Worker C) — banyan dedicated pose: the generic
            // 4-side + fallback grid can land a pose whose camera->player
            // sightline crosses the tractor at (16,0,15) (Phase 7 fixup 3:
            // the grid pose put a tractor across the foreground). For the
            // banyan ONLY, scan all 16 bearings at standoffs {clear ..
            // clear+16} and take the BEST-scoring pose (TryBanyanBestPose
            // scores the projected framing, not the tractor clearance).
            // FAIL LOUDLY when no pose passes the gates — never fall back
            // to a tractor-blocked or canopy-fringe photo. The crown
            // luminance + framing asserts below and every other landmark
            // are untouched.
            if (lm.slug == "banyan")
            {
                Vector3 bpp, bcp, blt;
                int bb;
                float bscore;
                if (TryBanyanBestPose(b, h, toCentre, buildings, buildingNames, canopies, clear,
                    heroBounds, heroH, cam, sunDir,
                    out bpp, out bcp, out blt, out bb, out bscore))
                {
                    playerPos = bpp;
                    camPos = bcp;
                    lookTarget = blt;
                    usedSide = bb;
                    Debug.Log("[SizeCheck] banyan dedicated pose: bearing " + (bb * 22.5f).ToString("F1")
                        + " deg framing score " + bscore.ToString("F3") + " player=" + bpp + " cam=" + bcp);
                }
                else
                {
                    Assert.Fail("banyan: no pose from 16 bearings x 9 standoffs x 2 cameras (ground + mid, clear..clear+16) passes the gates — PoseClear, canopy clearance (camera outside the tree bounds + 1.5 m margin), village-interior (camera inside the village |20| boundary), tractor sightline (clearance > 0.01 m), hero-size (AABB heroH >= 0.17 so the rendered Nilesh is >= 64.8 px) AND a projectable framing rect; see rejection lines above. No fallback to a tractor-blocked, canopy-fringe or unframable photo.");
                }
            }
            for (int si = 0; si < 4 && usedSide < 0; si++)
            {
                int side = sideOrder[si];
                Vector3 dir = Quaternion.Euler(0f, side * 90f, 0f) * toCentre;
                Vector3 pp = b.center + dir * clear;
                pp.y = 0.5f;
                Vector3 cp = pp + dir * camDist + new Vector3(0f, 1.7f, 0f);
                Vector3 chest = pp + new Vector3(0f, 1.2f, 0f);
                Vector3 objPoint = new Vector3(b.center.x, b.min.y + h * 0.35f, b.center.z);
                Vector3 lt = (chest + objPoint) * 0.5f;
                if (!PoseClear(pp, cp, lt, lm.goName, buildings, buildingNames, canopies)) continue;
                playerPos = pp;
                camPos = cp;
                lookTarget = lt;
                usedSide = side;
            }
            if (usedSide < 0)
            {
                // PHASE 7 FIXUP 3 (2026-12-05): fallback FIRST, grid
                // SECOND. Run 47443184878 showed grid-first can pick a
                // gates-clean but ugly pose: the banyan's grid pose
                // (bearing 90) put a tractor across the foreground
                // (PoseClear knows buildings + canopies, not props),
                // while its centre-side fallback was acceptable. So:
                // (a) if the centre-side fallback is building-clean,
                // keep it — the known behaviour (House_2, banyan);
                // (b) else try the 16-bearing grid (House_5: fallback
                // camera sits in the player-house thatch, grid finds
                // the 112.5 deg pose); (c) else FAIL LOUDLY.
                Vector3 dir = toCentre;
                Vector3 fpp = b.center + dir * clear;
                fpp.y = 0.5f;
                Vector3 fcp = fpp + dir * camDist + new Vector3(0f, 1.7f, 0f);
                if (!PoseInsideBuilding(fpp, fcp, buildings, buildingNames, lm.goName))
                {
                    Debug.LogWarning("[SizeCheck] " + lm.goName + ": no clear side, using centre side");
                    playerPos = fpp;
                    camPos = fcp;
                    Vector3 chest = playerPos + new Vector3(0f, 1.2f, 0f);
                    Vector3 objPoint = new Vector3(b.center.x, b.min.y + h * 0.35f, b.center.z);
                    lookTarget = (chest + objPoint) * 0.5f;
                    usedSide = 0;
                }
                else
                {
                    // (b) try the 16-bearing grid — standoffs are
                    // size-based here (`clear`, the generic standoff):
                    // the mango's fixed 3.5 m would put the player
                    // INSIDE a house's walls.
                    Vector3 gpp, gcp, glt;
                    int gb;
                    if (TryBearingGrid(b, h, toCentre, lm.goName, buildings, buildingNames, canopies,
                        new float[] { clear, clear + 2.0f },
                        out gpp, out gcp, out glt, out gb))
                    {
                        playerPos = gpp;
                        camPos = gcp;
                        lookTarget = glt;
                        usedSide = gb;
                        Debug.Log("[SizeCheck] " + lm.goName + ": no clear side, using grid pose bearing " + gb);
                    }
                    else
                    {
                        Assert.Fail(lm.goName + ": no clear pose from 16 bearings x 2 standoffs and the centre-side fallback puts the camera/player inside a building - see rejection lines above");
                    }
                }
            }
            Debug.Log("[SizeCheck] " + lm.goName + " pose side " + usedSide
                + " player=" + playerPos + " cam=" + camPos);
            player.transform.position = playerPos;
            player.transform.LookAt(new Vector3(b.center.x, playerPos.y, b.center.z));
            cam.transform.position = camPos;
            cam.transform.LookAt(lookTarget);
            yield return null;
            yield return null;
            // PHASE 6 (2026-12-05): banyan crown luminance. The Phase 5
            // size-banyan.png passed every assert while showing dark
            // ring leaves at point-blank range — a passing test must
            // not hide a black canopy again. The crown rect is
            // projected from the landmark's own rendered bounds (upper
            // half) BEFORE the render, and the mean luminance is
            // sampled from the Texture2D inside RenderScreenshotSampled
            // before it is destroyed. Calibration: a black canopy reads
            // <0.05, lit foliage >=0.12 — the 0.08 bar sits between
            // them. The OLD failing frame's whole-frame mean was 0.188
            // (bright wall + sky in frame), which is why whole-frame
            // mean is USELESS and the assert measures the projected
            // crown rect only. Other landmarks keep the plain render.
            string shot;
            if (lm.slug == "banyan")
            {
                Rect crownRect;
                string crownWhy;
                Assert.IsTrue(TryCrownPixelRect(cam, b, 960, 540, out crownRect, out crownWhy),
                    "Banyan crown rect unusable: " + crownWhy);
                float crownLum;
                shot = RenderScreenshotSampled(cam, "size-" + lm.slug + ".png", 960, 540, crownRect, out crownLum);
                Assert.IsNotNull(shot, "Size screenshot failed: " + lm.slug);
                Assert.IsTrue(File.Exists(shot), "Size screenshot missing: " + shot);
                Debug.Log("[SizeCheck] banyan crown luminance=" + crownLum.ToString("F3")
                    + " rect=" + crownRect);
                Assert.GreaterOrEqual(crownLum, 0.08f,
                    "Banyan crown is BLACK in size-banyan.png (crown luminance " + crownLum.ToString("F3")
                    + " < 0.08) — the framing fix did not land a lit crown; see the photo, not just the pose log");
                // PHASE 10 (Worker B) — framing asserts. The Phase 9
                // frame passed the luminance bar (0.211) while showing
                // trunk slabs edge-to-edge, so luminance alone cannot
                // certify this photo. These asserts measure the frame
                // the pose actually produced, from the same projected
                // rects the pose score used — recomputed here from the
                // LIVE hero bounds after the pose landed (the score's
                // hero box was an approximation; this is exact).
                //   tree top >= 8% below the frame top (sky above the
                //     crown — Phase 9 measured 0%: crown rect top was
                //     540/540, so this assert FAILS the Phase 9 frame);
                //   tree base/sides inside the frame with a 2% margin;
                //   whole tree >= 30% of frame height (not a speck);
                //   Nilesh fully in frame and >= 12% of frame height
                //     (Phase 9 measured ~19%, so he passes this leg —
                //     it is the floor against a hidden/tiny hero, not
                //     the discriminator for the trunk-slab frame);
                //   crown rect >= 8% of the frame (floor only — Phase 9
                //     measured 20.6%, so it passes; the top-margin
                //     check is what catches the trunk slab).
                Bounds liveHero;
                Assert.IsTrue(TryRenderedBounds(hero, out liveHero),
                    "Nilesh has no renderers at the banyan pose — real model did not build");
                Rect treeRect, heroRect;
                string frameWhy;
                Assert.IsTrue(TryProjectedPixelRect(cam, b, 960, 540, out treeRect, out frameWhy),
                    "Banyan whole-tree rect unusable: " + frameWhy);
                Assert.IsTrue(TryProjectedPixelRect(cam, liveHero, 960, 540, out heroRect, out frameWhy),
                    "Banyan Nilesh rect unusable: " + frameWhy);
                Debug.Log("[SizeCheck] banyan framing: treeRect=" + treeRect + " heroRect=" + heroRect
                    + " crownRect=" + crownRect);
                Assert.LessOrEqual(treeRect.yMax, 496.8f,
                    "Banyan crown touches the top of size-banyan.png (tree top " + treeRect.yMax.ToString("F1")
                    + " px of 540) — no sky above the crown, the camera is still too close/under it; see the photo");
                Assert.GreaterOrEqual(treeRect.yMin, 10.8f,
                    "Banyan base runs off the bottom of size-banyan.png (tree bottom " + treeRect.yMin.ToString("F1")
                    + " px) — the tree is cropped; see the photo");
                Assert.GreaterOrEqual(treeRect.xMin, 19.2f,
                    "Banyan runs off the left of size-banyan.png (tree left " + treeRect.xMin.ToString("F1") + " px)");
                Assert.LessOrEqual(treeRect.xMax, 940.8f,
                    "Banyan runs off the right of size-banyan.png (tree right " + treeRect.xMax.ToString("F1") + " px)");
                Assert.GreaterOrEqual(treeRect.height, 162f,
                    "Banyan is a speck in size-banyan.png (tree height " + treeRect.height.ToString("F1")
                    + " px < 162) — the camera is too far back; see the photo");
                Assert.GreaterOrEqual(heroRect.xMin, 0f, "Nilesh runs off the left of size-banyan.png");
                Assert.GreaterOrEqual(heroRect.yMin, 0f, "Nilesh runs off the bottom of size-banyan.png (feet cropped)");
                Assert.LessOrEqual(heroRect.xMax, 960f, "Nilesh runs off the right of size-banyan.png");
                Assert.LessOrEqual(heroRect.yMax, 540f, "Nilesh runs off the top of size-banyan.png");
                Assert.GreaterOrEqual(heroRect.height, 64.8f,
                    "Nilesh is tiny/hidden in size-banyan.png (hero height " + heroRect.height.ToString("F1")
                    + " px < 64.8) — no scale reference in the photo; see the photo");
                Assert.GreaterOrEqual(crownRect.width * crownRect.height, 41472f,
                    "Banyan crown is a speck in size-banyan.png (crown area "
                    + (crownRect.width * crownRect.height).ToString("F0") + " px < 41472)");
            }
            else
            {
                shot = RenderScreenshot(cam, "size-" + lm.slug + ".png", 960, 540);
                Assert.IsNotNull(shot, "Size screenshot failed: " + lm.slug);
                Assert.IsTrue(File.Exists(shot), "Size screenshot missing: " + shot);
            }
        }

        player.transform.position = savedPlayerPos;
        player.transform.rotation = savedPlayerRot;
        cam.transform.position = savedCamPos;
        cam.transform.rotation = savedCamRot;
        if (follow != null) follow.enabled = true;
        Debug.Log("[SizeCheck] All " + kLandmarks.Length + " landmarks in range, screenshots rendered");
        yield return null;
    }

    // Horizontal direction FROM the scene TOWARD the day sun, from the
    // live Directional Light (DayNightCycle drives it: day = Euler(35,
    // -30) -> toward-sun ~(0.50, -0.87) XZ, i.e. ENE/N). A directional
    // light's forward is the direction its rays travel, so toward-sun
    // is -forward, flattened to XZ. Vector3.zero when no directional
    // light is found (caller keeps the old side order).
    private static Vector3 SunSideDirection()
    {
        foreach (Light l in Object.FindObjectsOfType<Light>())
        {
            if (l == null || l.type != LightType.Directional) continue;
            Vector3 sunDir = -l.transform.forward;
            sunDir.y = 0f;
            if (sunDir.sqrMagnitude < 0.01f) return Vector3.zero;
            sunDir.Normalize();
            Debug.Log("[SizeCheck] Directional light '" + l.name + "' forward=" + l.transform.forward
                + " -> sunDir=" + sunDir);
            return sunDir;
        }
        Debug.LogWarning("[SizeCheck] No Directional Light found — sun-side order unavailable");
        return Vector3.zero;
    }

    // Is this pose usable? The player and the camera must stand clear of
    // every building (not inside one), and the view ray from the camera
    // to the look target must not cross any building (the target itself
    // is excluded — the ray ends at it). PHASE 6: the same rule now
    // covers canopy spheres — (a) the camera must stand outside every
    // crown (+0.3 m) and (c) the view ray must miss every crown. The
    // target landmark's own crown is excluded from the ray check only
    // (the ray is supposed to reach the subject — same principle as
    // the target building above); it stays in the camera-point check,
    // so the camera still cannot sit inside the subject's own crown.
    // Anything wrong returns false and the caller tries the next side.
    // Canopy rejections are logged (building rejections stay silent,
    // as before) so the CI log shows which side the crown killed.
    private static bool PoseClear(Vector3 playerPos, Vector3 camPos, Vector3 lookTarget,
        string targetName,
        System.Collections.Generic.List<Bounds> buildings,
        System.Collections.Generic.List<string> buildingNames,
        System.Collections.Generic.List<CanopySphere> canopies)
    {
        // FIXUP v2 (2026-12-05): the target itself is EXCLUDED here.
        // The player stands `clear` (= max extent + 2.2 m) from the
        // target's centre, but along a DIAGONAL the target's own
        // footprint corner sticks out further than `clear` — e.g.
        // House_2 (11.55x11.54 m, corner 8.17 m from centre) with
        // `clear` 7.98 m puts the player 0.19 m inside its own PADDED
        // corner, so every side rejected and the test fell back. The
        // player is genuinely outside the real walls (0.18 m past the
        // corner); only the 0.5 m pad makes it "inside". Other
        // buildings still gate exactly as before.
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildingNames[i] == targetName) continue;
            Bounds b = buildings[i];
            if (PointInAABBXZ(playerPos, b, 0.5f)) return false;
            if (PointInAABBXZ(camPos, b, 0.3f)) return false;
        }
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildingNames[i] == targetName) continue;
            Bounds b = buildings[i];
            // Pad the box a little: a ray grazing a wall still hides
            // the target behind it.
            Bounds padded = new Bounds(b.center, b.size + new Vector3(0.4f, 0.4f, 0.4f));
            if (SegmentHitsAABB(camPos, lookTarget, padded)) return false;
        }
        foreach (CanopySphere s in canopies)
        {
            float camD = Vector3.Distance(camPos, s.center);
            if (camD < s.radius + 0.3f)
            {
                Debug.Log("[SizeCheck] " + targetName + " pose rejected: camera inside canopy sphere " + s.name
                    + " centre=" + s.center
                    + " (dist " + camD.ToString("F2") + " m < radius+0.3 " + (s.radius + 0.3f).ToString("F2") + " m)");
                return false;
            }
        }
        foreach (CanopySphere s in canopies)
        {
            if (s.name == targetName) continue;
            float closest, tHit;
            if (SegmentSphereHit(camPos, lookTarget, s.center, s.radius, out closest, out tHit))
            {
                Debug.Log("[SizeCheck] " + targetName + " pose rejected: view ray hits canopy sphere " + s.name
                    + " centre=" + s.center
                    + " (closest " + closest.ToString("F2") + " m < radius " + s.radius.ToString("F2") + " m)");
                return false;
            }
        }
        return true;
    }

    // PHASE 7 FIXUP (2026-12-05) - bearing-grid pose search, shared by
    // the mango block and the generic fallback. Samples 16 bearings
    // (22.5 deg steps) from the centre side at standoffs 3.5 m then
    // 5.5 m; player 3.5/5.5 m from the landmark centre, camera 4.0 m
    // behind the player on the same bearing, look target the midpoint
    // of the player chest and the landmark point at 35% height. First
    // pose passing the SAME PoseClear gates wins. 22.5 deg steps
    // because the clear windows are narrow (the mango's are ~22 deg).
    private static bool TryBearingGrid(Bounds b, float h, Vector3 toCentre, string goName,
        System.Collections.Generic.List<Bounds> buildings,
        System.Collections.Generic.List<string> buildingNames,
        System.Collections.Generic.List<CanopySphere> canopies,
        float[] standoffs,
        out Vector3 playerPos, out Vector3 camPos, out Vector3 lookTarget, out int usedBearing)
    {
        for (int ms = 0; ms < standoffs.Length; ms++)
        {
            for (int mb = 0; mb < 16; mb++)
            {
                Vector3 dir = Quaternion.Euler(0f, mb * 22.5f, 0f) * toCentre;
                dir.y = 0f;
                dir.Normalize();
                Vector3 pp = b.center + dir * standoffs[ms];
                pp.y = 0.5f;
                Vector3 cp = pp + dir * 4.0f + new Vector3(0f, 1.7f, 0f);
                Vector3 chest = pp + new Vector3(0f, 1.2f, 0f);
                Vector3 objPoint = new Vector3(b.center.x, b.min.y + h * 0.35f, b.center.z);
                Vector3 lt = (chest + objPoint) * 0.5f;
                if (!PoseClear(pp, cp, lt, goName, buildings, buildingNames, canopies))
                {
                    Debug.Log("[SizeCheck] " + goName + " bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                        + standoffs[ms].ToString("F1") + " m rejected (see rejection line above)");
                    continue;
                }
                playerPos = pp;
                camPos = cp;
                lookTarget = lt;
                usedBearing = mb;
                Debug.Log("[SizeCheck] " + goName + " grid pose bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                    + standoffs[ms].ToString("F1") + " m player=" + pp + " cam=" + cp);
                return true;
            }
        }
        playerPos = Vector3.zero;
        camPos = Vector3.zero;
        lookTarget = Vector3.zero;
        usedBearing = -1;
        return false;
    }

    // PHASE 8 (Worker C) — banyan dedicated pose search. Same pose
    // geometry as TryBearingGrid (player at the standoff, camera 4.0 m
    // behind the player on the same bearing, look target the midpoint
    // of the player chest and the landmark point at 35% height) and the
    // SAME PoseClear gates — but it scans ALL 16 bearings and never
    // returns early. The tractor obstacle is its live renderer bounds
    // when the Tractor object exists, else a 2.5 m sphere (radius
    // 1.25 m) centred at (16, 1.25, 15).
    // PHASE 9 (Worker C) — CANOPY CLEARANCE: the size-banyan photo is
    // STILL WEAK — the camera sits inside the canopy fringe and giant
    // leaves fill the frame (verified by eye on run 47469523432).
    // PoseClear's canopy-sphere gate cannot catch this: the sphere is
    // centred high in the crown (centre.y + size.y * 0.1), so a low
    // camera at y ~2.2 m standing under the fringe passes the sphere
    // check while sitting inside the leaves. The exclusion volume is
    // the FULL tree Bounds expanded by a 1.5 m margin (Expand(3.0f)
    // grows the size by 3 m total, i.e. 1.5 m per side) — any pose
    // whose CAMERA lies inside it is rejected outright. The tractor
    // rule stays FIRST: a pose must pass BOTH gates.
    // PHASE 10 (Worker B) — FRAMING SCORE, not tractor clearance.
    // Run 47478012951 (Phase 9) proves the Phase 8/9 score picks a bad
    // photo: it maximised tractor clearance (17.52 m, bearing 202.5
    // deg, standoff 13.9 m) and the frame STILL came out as grey trunk
    // slabs with Nilesh ~19% of frame height and the crown touching
    // the top edge (crown rect yMax = 540/540, sky 1.1% of frame).
    // The tree is 13 m tall and 11.4 m wide; the camera was only ~12 m
    // from the nearest trunk, so the near crown corners loomed over
    // the frame top. The fix is DISTANCE plus a score that measures
    // the frame itself: the scan now runs standoffs {clear..clear+16}
    // in 2 m steps (9 x 16 = 144 candidates) and scores every
    // gate-passing pose by its PROJECTED framing — the camera is moved
    // to each candidate pose (transform only, no render) and the
    // whole-tree rect and the Nilesh rect are projected with
    // TryProjectedPixelRect. Score (0..1, higher better):
    //   0.45 * tree fit   — projected tree height vs the 55% ideal
    //                        (1 at 55% of frame height, 0 at <=20% or
    //                        >=90%: the whole tree must read, neither
    //                        a speck nor overflowing);
    //   0.30 * top margin — sky gap above the crown (1 when the tree
    //                        rect top sits >=15% below the frame top;
    //                        the Phase 9 frame scores 0 here);
    //   0.15 * Nilesh     — Nilesh's projected height (1 when >=18%
    //                        of frame height, 0 when his rect leaves
    //                        the frame or he is <8% tall);
    //   0.10 * sun side   — bearing alignment with the day sun
    //                        (front-lit canopy preferred; 0.5 when no
    //                        directional light exists).
    // The tractor sightline is a GATE now, not the score — maximising
    // it is what picked the bad Phase 9 pose. The pose geometry is
    // UNCHANGED (35% aim kept deliberately: aiming at mid-height
    // would push Nilesh's feet to the bottom edge — his feet sit ~27
    // deg below horizontal at 4 m, the axis would rise to ~+8 deg,
    // leaving ~1 deg of margin against the 35 deg half-FOV — while
    // distance alone fixes the crown top without that trade). False
    // when no pose passes the gates.
    private static bool TryBanyanBestPose(Bounds b, float h, Vector3 toCentre,
        System.Collections.Generic.List<Bounds> buildings,
        System.Collections.Generic.List<string> buildingNames,
        System.Collections.Generic.List<CanopySphere> canopies,
        float clear, Bounds heroBounds, float heroH, Camera cam, Vector3 sunDir,
        out Vector3 playerPos, out Vector3 camPos, out Vector3 lookTarget, out int usedBearing, out float bestScore)
    {
        playerPos = Vector3.zero;
        camPos = Vector3.zero;
        lookTarget = Vector3.zero;
        usedBearing = -1;
        bestScore = -1f;
        Bounds tractorBounds = new Bounds();
        bool hasTractorBounds = false;
        GameObject tractor = GameObject.Find("Tractor");
        if (tractor != null) hasTractorBounds = TryRenderedBounds(tractor, out tractorBounds);
        Vector3 tractorSphereC = new Vector3(16f, 1.25f, 15f);
        float tractorSphereR = 1.25f;
        Debug.Log("[SizeCheck] banyan tractor obstacle: "
            + (hasTractorBounds ? ("live bounds " + tractorBounds) : ("fallback 2.5 m sphere at " + tractorSphereC)));
        // PHASE 9 (Worker C): canopy exclusion volume — full tree Bounds
        // + 1.5 m margin per side (see the method comment above).
        Bounds canopyExclusion = b;
        canopyExclusion.Expand(3.0f);
        Debug.Log("[SizeCheck] banyan canopy exclusion: " + canopyExclusion
            + " (tree bounds " + b + " + 1.5 m margin)");
        // PHASE 10 (Worker B): standoffs out to clear+16. The tree is
        // 13 m tall and 11.4 m wide, so a camera at clear+6 (13.9 m
        // standoff, 17.9 m from the centre, ~12 m from the nearest
        // trunk) still has the near crown corners looming over the
        // frame top. clear+16 puts the camera ~28 m from the centre;
        // the score below picks the best passing distance, it does not
        // force the farthest one.
        // FIXUP 8 (2026-12-05, CI run 47497444962 attempt 2): the high
        // camera is REPLACED by a mid camera. The 12 m high camera
        // DID find a pose (bearing 0 deg, standoff 13.9 m, framing
        // score 0.781, treeH 0.55) — but the RENDERED Nilesh is only
        // 35.7 px (< 64.8): from 12.5 m up the camera looks down so
        // steeply at Nilesh that foreshortening shrinks him to
        // nothing, and no back distance fixes it (at H=9 m the
        // Nilesh-size equation has no solution — the height dominates
        // the distance). The mid camera (8 m back, 5 m up, aim at the
        // tree's 60% height) threads the needle: the ray ASCENDS from
        // 5.5 m to 7.8 m, so it stays above House_2's 5.9 m padded
        // roof for the whole crossing, while the lower height keeps
        // Nilesh at ~70 px (above the 64.8 bar). The ground camera is
        // unchanged (eye-level, midpoint aim). Same gates, best score
        // wins; rejection lines name the camera config.
        // FIXUP 10 (2026-12-05, CI run 47510405613): the mid camera
        // changes again (8 m back, 6 m up, aim at the tree's 50%
        // height). The 6 m-back version put Nilesh OFF-SCREEN
        // (rendered rect 98.5x0.0 px — "bounds fully off-screen"):
        // at 6 m back the camera aims so steeply up at the 60%
        // point that Nilesh falls below the frame. The 8 m-back
        // version (fixup 8) kept him in frame at 52.3 px. At 6 m up
        // aiming at 50% (6.5 m) the ray is LEVEL at 6.5 m — above
        // House_2's 5.9 m padded roof for the whole crossing — while
        // the frame centre sits low enough that Nilesh (at the
        // bottom, ~67 px by the foreshortening estimate) stays in
        // frame. The ground camera is unchanged.
        float[][] camConfigs = new float[][]
        {
            new float[] { 4.0f, 1.7f },   // ground: eye-level, midpoint aim
            new float[] { 8.0f, 6.0f },   // mid: 6.5 m up, tree-50% aim
        };
        string bestCamTag = "";
        float[] standoffs = new float[] { clear, clear + 2.0f, clear + 4.0f, clear + 6.0f, clear + 8.0f,
            clear + 10.0f, clear + 12.0f, clear + 14.0f, clear + 16.0f };
        bool found = false;
        float bestStandoff = 0f;
        float bestTreeH = 0f;
        float bestTopGap = 0f;
        float bestHeroH = 0f;
        for (int ms = 0; ms < standoffs.Length; ms++)
        {
            for (int mb = 0; mb < 16; mb++)
            {
                Vector3 dir = Quaternion.Euler(0f, mb * 22.5f, 0f) * toCentre;
                dir.y = 0f;
                dir.Normalize();
                Vector3 pp = b.center + dir * standoffs[ms];
                pp.y = 0.5f;
                for (int mc = 0; mc < camConfigs.Length; mc++)
                {
                    string camTag = mc == 0 ? "ground" : "mid";
                    Vector3 cp = pp + dir * camConfigs[mc][0] + new Vector3(0f, camConfigs[mc][1], 0f);
                    Vector3 chest = pp + new Vector3(0f, 1.2f, 0f);
                    Vector3 objPoint = new Vector3(b.center.x, b.min.y + h * 0.35f, b.center.z);
                    Vector3 objPointHigh = new Vector3(b.center.x, b.min.y + h * 0.5f, b.center.z);
                    // FIXUP 10: the mid camera aims at the tree's 50%
                    // height (6.5 m), not 60% — at 60% the frame centre
                    // sits so high that Nilesh falls below the frame
                    // (fixup 9: rendered rect 98.5x0.0 px). At 50% the
                    // ray is LEVEL at 6.5 m (above House_2's 5.9 m
                    // padded roof) and the frame centre is low enough
                    // to keep Nilesh in frame. The ground camera keeps
                    // the midpoint aim (Nilesh centred with the tree).
                    Vector3 lt = mc == 0 ? (chest + objPoint) * 0.5f : objPointHigh;
                    if (!PoseClear(pp, cp, lt, "Tree_Banyan", buildings, buildingNames, canopies))
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " rejected by PoseClear (see rejection line above)");
                        continue;
                    }
                    // PHASE 9 (Worker C): canopy-clearance gate — the camera
                    // must stand OUTSIDE the tree bounds + 1.5 m margin.
                    // A camera inside the fringe fills the frame with
                    // leaves no matter how clear the tractor sightline is.
                    if (canopyExclusion.Contains(cp))
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " canopy-BLOCKED (camera " + cp
                            + " inside canopy exclusion " + canopyExclusion + ")");
                        continue;
                    }
                    // FIXUP 3 (2026-12-05): village-interior gate — the
                    // camera must stay inside the village (|x|,|z| <= 20).
                    // The sun-side bearings point EAST, past the banyan into
                    // the jungle ring: CI run 47484470229 picked bearing
                    // 202.5 deg with the camera at (42.7, 2.2, 1.8) — 24 m
                    // east of the tree, deep among ring/far trees — and
                    // size-banyan.png came out as a wall of foreground
                    // foliage with Nilesh tiny, even though every projected
                    // -bounds assert passed (a bounds rect cannot see
                    // foreground foliage). The tree is at the east edge
                    // (19, 5), so west/south bearings from inside the
                    // village still frame it with sky behind; the crown may
                    // read backlit from the west, which the crown-luminance
                    // assert below verifies honestly.
                    if (Mathf.Abs(cp.x) > 20f || Mathf.Abs(cp.z) > 20f)
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " jungle-side (camera " + cp
                            + " outside the village |20| boundary — foreground foliage, not a clean shot)");
                        continue;
                    }
                    // PHASE 10 (Worker B): tractor sightline is a GATE now,
                    // not the score — maximising it picked the bad Phase 9
                    // pose (17.52 m clearance, trunk-slab frame).
                    float tractorClear = TractorSightlineClearance(cp, pp, tractorBounds, hasTractorBounds,
                        tractorSphereC, tractorSphereR);
                    if (tractorClear <= 0.01f)
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " tractor-BLOCKED (sightline clearance "
                            + tractorClear.ToString("F2") + " m)");
                        continue;
                    }
                    // PHASE 10 (Worker B): framing score from the projected
                    // rects. The camera is moved to the candidate pose
                    // (transform only, no render) so WorldToScreenPoint
                    // measures the frame this pose would actually produce;
                    // the caller applies the winning pose afterwards, so
                    // leaving the camera at the last scored pose is
                    // harmless. Nilesh's box at the candidate is built
                    // from his live footprint (heroBounds.size) standing
                    // on pp — the same feet convention as `chest` above
                    // (pp is the ground point, chest 1.2 m above it).
                    // Score-only approximation: the assert below re-measures
                    // from his live rendered bounds after the pose lands.
                    cam.transform.position = cp;
                    cam.transform.LookAt(lt);
                    Rect treeRect, heroRect;
                    string why;
                    if (!TryProjectedPixelRect(cam, b, 960, 540, out treeRect, out why)
                        || !TryProjectedPixelRect(cam,
                            new Bounds(pp + new Vector3(0f, heroH * 0.5f, 0f),
                                new Vector3(heroBounds.size.x, heroH, heroBounds.size.z)),
                            960, 540, out heroRect, out why))
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " unprojectable (" + why + ")");
                        continue;
                    }
                    float treeH = treeRect.height / 540f;
                    float topGap = 1f - treeRect.yMax / 540f;
                    float heroHfrac = heroRect.height / 540f;
                    bool heroInFrame = heroRect.xMin >= 0f && heroRect.yMin >= 0f
                        && heroRect.xMax <= 960f && heroRect.yMax <= 540f;
                    // FIXUP 10 (2026-12-05, CI run 47510405613): hero-size
                    // GATE. The scoring's AABB-based heroH overestimates
                    // the RENDERED figure height by ~30% (0.14 scored ->
                    // 0.097 rendered in run 47500869698), so a pose can
                    // win on tree framing while Nilesh renders too small
                    // (52.3 px < 64.8) or off-screen (fixup 9: 98.5x0.0
                    // px). Require the AABB heroH >= 0.17, which maps to
                    // rendered >= ~64 px at the observed ~0.7 ratio.
                    // Without this gate the scorer picks the farthest
                    // standoff (best tree framing) and Nilesh shrinks
                    // below the bar. Poses that fail it are rejected,
                    // not scored.
                    if (!heroInFrame || heroHfrac < 0.17f)
                    {
                        Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                            + standoffs[ms].ToString("F1") + " m " + camTag + " hero-too-small (heroH "
                            + heroHfrac.ToString("F2") + (heroInFrame ? "" : " HEROOFFFRAME") + " < 0.17)");
                        continue;
                    }
                    float treeScore = 1f - Mathf.Clamp01(Mathf.Abs(treeH - 0.55f) / 0.35f);
                    float marginScore = Mathf.Clamp01(topGap / 0.15f);
                    float nileshScore = heroInFrame ? Mathf.Clamp01((heroHfrac - 0.08f) / 0.10f) : 0f;
                    float sunScore = sunDir == Vector3.zero
                        ? 0.5f : (Vector3.Dot(dir, sunDir) + 1f) * 0.5f;
                    float score = 0.45f * treeScore + 0.30f * marginScore + 0.15f * nileshScore + 0.10f * sunScore;
                    Debug.Log("[SizeCheck] banyan bearing " + (mb * 22.5f).ToString("F1") + " deg standoff "
                        + standoffs[ms].ToString("F1") + " m " + camTag + " treeH " + treeH.ToString("F2")
                        + " topGap " + topGap.ToString("F2") + " heroH " + heroHfrac.ToString("F2")
                        + (heroInFrame ? "" : " HEROOFFFRAME") + " sun " + sunScore.ToString("F2")
                        + " score " + score.ToString("F3"));
                    if (!found || score > bestScore)
                    {
                        found = true;
                        bestScore = score;
                        bestCamTag = camTag;
                        bestStandoff = standoffs[ms];
                        bestTreeH = treeH;
                        bestTopGap = topGap;
                        bestHeroH = heroHfrac;
                        playerPos = pp;
                        camPos = cp;
                        lookTarget = lt;
                        usedBearing = mb;
                    }
                }
            }
        }
        if (!found) return false;
        Debug.Log("[SizeCheck] banyan best pose: bearing " + (usedBearing * 22.5f).ToString("F1")
            + " deg " + bestCamTag + " standoff " + bestStandoff.ToString("F1") + " m framing score "
            + bestScore.ToString("F3") + " (treeH " + bestTreeH.ToString("F2")
            + " topGap " + bestTopGap.ToString("F2") + " heroH " + bestHeroH.ToString("F2")
            + ") player=" + playerPos + " cam=" + camPos);
        return true;
    }

    // Min distance (m) from segment a->b to the tractor volume: 0 when
    // the segment enters it. Live bounds: exact intersection test plus
    // a 0.1 m sampled point-to-AABB distance. Fallback sphere: exact
    // closest-approach distance minus the radius (reuses the canopy
    // segment-sphere test below).
    private static float TractorSightlineClearance(Vector3 a, Vector3 b,
        Bounds tractorBounds, bool hasTractorBounds, Vector3 sphereC, float sphereR)
    {
        if (hasTractorBounds)
        {
            if (SegmentHitsAABB(a, b, tractorBounds)) return 0f;
            float min = float.MaxValue;
            Vector3 d = b - a;
            float len = d.magnitude;
            int steps = Mathf.Max(1, Mathf.CeilToInt(len / 0.1f));
            for (int i = 0; i <= steps; i++)
            {
                Vector3 p = a + d * ((float)i / steps);
                min = Mathf.Min(min, PointAABBDistance(p, tractorBounds));
            }
            return min;
        }
        float closest, tHit;
        SegmentSphereHit(a, b, sphereC, sphereR, out closest, out tHit);
        return closest - sphereR;
    }

    // Distance from a point to an AABB (0 when the point is inside).
    private static float PointAABBDistance(Vector3 p, Bounds b)
    {
        float dx = Mathf.Max(Mathf.Max(b.min.x - p.x, 0f), p.x - b.max.x);
        float dy = Mathf.Max(Mathf.Max(b.min.y - p.y, 0f), p.y - b.max.y);
        float dz = Mathf.Max(Mathf.Max(b.min.z - p.z, 0f), p.z - b.max.z);
        return new Vector3(dx, dy, dz).magnitude;
    }

    // PHASE 7 FIXUP - PoseClear gate 1 only: is the player or the
    // camera inside any building footprint (same pads)? Used to judge
    // the centre-side fallback — a ray graze is tolerated, but a
    // camera inside a wall is never a usable photo. The target itself
    // is excluded (same diagonal-corner reason as PoseClear gate 1:
    // House_2's fallback player sits 0.19 m inside its own padded
    // corner while genuinely outside its walls).
    private static bool PoseInsideBuilding(Vector3 playerPos, Vector3 camPos,
        System.Collections.Generic.List<Bounds> buildings,
        System.Collections.Generic.List<string> buildingNames, string targetName)
    {
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildingNames[i] == targetName) continue;
            if (PointInAABBXZ(playerPos, buildings[i], 0.5f)) return true;
            if (PointInAABBXZ(camPos, buildings[i], 0.3f)) return true;
        }
        return false;
    }

    // Is the point (XZ only) inside the box's footprint? Only meaningful
    // when the point is below the box's top (a camera above a roof is
    // fine — but our camera is at 2.2 m, below every roof here).
    private static bool PointInAABBXZ(Vector3 p, Bounds b, float pad)
    {
        if (p.y > b.max.y) return false;
        return p.x > b.min.x - pad && p.x < b.max.x + pad
            && p.z > b.min.z - pad && p.z < b.max.z + pad;
    }

    // Does the segment a->c intersect the box? Slab method; starting
    // inside the box counts as a hit.
    private static bool SegmentHitsAABB(Vector3 a, Vector3 c, Bounds b)
    {
        Vector3 d = c - a;
        float tmin = 0f, tmax = 1f;
        if (!Slab(a.x, d.x, b.min.x, b.max.x, ref tmin, ref tmax)) return false;
        if (!Slab(a.y, d.y, b.min.y, b.max.y, ref tmin, ref tmax)) return false;
        if (!Slab(a.z, d.z, b.min.z, b.max.z, ref tmin, ref tmax)) return false;
        return true;
    }

    private static bool Slab(float o, float d, float mn, float mx, ref float tmin, ref float tmax)
    {
        if (Mathf.Abs(d) < 1e-8f) return o >= mn && o <= mx;
        float t1 = (mn - o) / d, t2 = (mx - o) / d;
        if (t1 > t2) { float t = t1; t1 = t2; t2 = t; }
        tmin = Mathf.Max(tmin, t1);
        tmax = Mathf.Min(tmax, t2);
        return tmin <= tmax;
    }

    // PHASE 6 (2026-12-05): one canopy sphere per tree — same
    // definition as ScreenshotTest (duplicated here on purpose: the
    // two test files already duplicate helpers like SegmentHitsAABB;
    // no shared file). Centre = (trunk x, bounds centre.y + bounds
    // size.y * 0.1, trunk z); radius = max(bounds extents.x,
    // bounds extents.z). Crown-only: a full AABB wrongly rejects
    // good sides (see the buildings comment above).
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

    // Canopy spheres from LIVE scene objects: every ring clone
    // ("*_Ring") plus the hero trees ("Tree_Mango", "Tree_Banyan"),
    // all direct children of Village. The far-source templates
    // (Tree_MangoFar / Tree_BanyanFar, parked at (0,0,-80) and
    // inactive) are excluded by the name filter.
    private static System.Collections.Generic.List<CanopySphere> CollectCanopySpheres()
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
            if (!TryRenderedBounds(t.gameObject, out b)) continue;
            Vector3 centre = new Vector3(t.position.x, b.center.y + b.size.y * 0.1f, t.position.z);
            float radius = Mathf.Max(b.extents.x, b.extents.z);
            if (radius <= 0.01f) continue;
            spheres.Add(new CanopySphere(centre, radius, tn));
        }
        return spheres;
    }

    // Does segment a->b enter the sphere? Closest-approach test in
    // 3D: tHit is the clamped parameter of the closest point,
    // closestDist its distance to the centre. Starting inside the
    // sphere counts as a hit at t=0.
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

    // PHASE 6: project the crown (upper half of the landmark's
    // rendered bounds) into TEXTURE pixels. The 8 crown-box corners go
    // through Camera.WorldToScreenPoint; the rect is their min/max,
    // clamped to the frame. Screen pixels are scaled into texture
    // pixels (the render is texW x texH; the headless Game View is
    // smaller — same scaling as ScreenshotTest.AssertMoonHaloPixels).
    // False when a corner is behind the camera or the rect is empty
    // (crown fully off-screen) — the caller fails loudly instead of
    // passing on an empty sample. WorldToScreenPoint y is
    // bottom-origin, matching Texture2D.GetPixel.
    private static bool TryCrownPixelRect(Camera cam, Bounds b, int texW, int texH,
        out Rect rect, out string why)
    {
        rect = new Rect();
        why = "";
        Bounds crown = new Bounds(
            new Vector3(b.center.x, b.center.y + b.size.y * 0.25f, b.center.z),
            new Vector3(b.size.x, b.size.y * 0.5f, b.size.z));
        if (cam.pixelWidth <= 0 || cam.pixelHeight <= 0)
        {
            why = "camera pixel size is " + cam.pixelWidth + "x" + cam.pixelHeight + " — cannot scale screen points to texture pixels";
            return false;
        }
        float sx = (float)texW / cam.pixelWidth;
        float sy = (float)texH / cam.pixelHeight;
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new Vector3(
                (i & 1) == 0 ? crown.min.x : crown.max.x,
                (i & 2) == 0 ? crown.min.y : crown.max.y,
                (i & 4) == 0 ? crown.min.z : crown.max.z);
            Vector3 sp = cam.WorldToScreenPoint(corner);
            if (sp.z <= 0f)
            {
                why = "crown corner " + corner + " is behind the camera (z=" + sp.z.ToString("F2") + ") — crown not fully in front of the lens";
                return false;
            }
            float px = sp.x * sx, py = sp.y * sy;
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
        }
        float x0 = Mathf.Clamp(minX, 0f, texW);
        float x1 = Mathf.Clamp(maxX, 0f, texW);
        float y0 = Mathf.Clamp(minY, 0f, texH);
        float y1 = Mathf.Clamp(maxY, 0f, texH);
        if (x1 - x0 < 1f || y1 - y0 < 1f)
        {
            why = "projected crown rect is empty (" + (x1 - x0).ToString("F1") + "x" + (y1 - y0).ToString("F1")
                + " px) — crown fully off-screen";
            return false;
        }
        rect = new Rect(x0, y0, x1 - x0, y1 - y0);
        return true;
    }

    // PHASE 10 (Worker B) — project ANY world-space Bounds into
    // texture pixels: the 8 box corners go through
    // Camera.WorldToScreenPoint, the rect is their min/max, clamped
    // to the frame. Same technique as TryCrownPixelRect (left
    // untouched — it projects the crown's upper-half sub-bounds for
    // the luminance sample); this one projects a whole bounds, so the
    // banyan pose scorer and the framing asserts can measure the
    // whole tree and Nilesh in the frame. False when a corner is
    // behind the camera or the rect is empty — the caller skips the
    // pose / fails loudly instead of scoring a frame it cannot see.
    private static bool TryProjectedPixelRect(Camera cam, Bounds b, int texW, int texH,
        out Rect rect, out string why)
    {
        rect = new Rect();
        why = "";
        if (cam.pixelWidth <= 0 || cam.pixelHeight <= 0)
        {
            why = "camera pixel size is " + cam.pixelWidth + "x" + cam.pixelHeight + " — cannot scale screen points to texture pixels";
            return false;
        }
        float sx = (float)texW / cam.pixelWidth;
        float sy = (float)texH / cam.pixelHeight;
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new Vector3(
                (i & 1) == 0 ? b.min.x : b.max.x,
                (i & 2) == 0 ? b.min.y : b.max.y,
                (i & 4) == 0 ? b.min.z : b.max.z);
            Vector3 sp = cam.WorldToScreenPoint(corner);
            if (sp.z <= 0f)
            {
                why = "bounds corner " + corner + " is behind the camera (z=" + sp.z.ToString("F2") + ") — bounds not fully in front of the lens";
                return false;
            }
            float px = sp.x * sx, py = sp.y * sy;
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
        }
        float x0 = Mathf.Clamp(minX, 0f, texW);
        float x1 = Mathf.Clamp(maxX, 0f, texW);
        float y0 = Mathf.Clamp(minY, 0f, texH);
        float y1 = Mathf.Clamp(maxY, 0f, texH);
        if (x1 - x0 < 1f || y1 - y0 < 1f)
        {
            why = "projected rect is empty (" + (x1 - x0).ToString("F1") + "x" + (y1 - y0).ToString("F1")
                + " px) — bounds fully off-screen";
            return false;
        }
        rect = new Rect(x0, y0, x1 - x0, y1 - y0);
        return true;
    }

    // Mean luminance (0.299R + 0.587G + 0.114B) of the pixels inside
    // rect. Stride 2 on very large rects (still thousands of samples).
    // -1 when the rect holds no pixel.
    private static float MeanLuminance(Texture2D tex, Rect rect)
    {
        int x0 = Mathf.Clamp(Mathf.FloorToInt(rect.xMin), 0, tex.width - 1);
        int x1 = Mathf.Clamp(Mathf.CeilToInt(rect.xMax), 0, tex.width);
        int y0 = Mathf.Clamp(Mathf.FloorToInt(rect.yMin), 0, tex.height - 1);
        int y1 = Mathf.Clamp(Mathf.CeilToInt(rect.yMax), 0, tex.height);
        int area = (x1 - x0) * (y1 - y0);
        int step = area > 40000 ? 2 : 1;
        double sum = 0.0;
        int n = 0;
        for (int y = y0; y < y1; y += step)
        {
            for (int x = x0; x < x1; x += step)
            {
                Color c = tex.GetPixel(x, y);
                sum += 0.299 * c.r + 0.587 * c.g + 0.114 * c.b;
                n++;
            }
        }
        if (n == 0) return -1f;
        return (float)(sum / n);
    }

    // Union of every renderer bounds under go (the loader's rendered
    // bounds, same measure the normaliser scales by). False if none.
    private static bool TryRenderedBounds(GameObject go, out Bounds bounds)
    {
        bounds = new Bounds();
        Renderer[] rs = go.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return false;
        bounds = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) bounds.Encapsulate(rs[i].bounds);
        return true;
    }

    // Same synchronous render as ScreenshotTest (Camera.Render to a
    // RenderTexture) — works in the headless CI editor.
    // PHASE 6: RenderScreenshotSampled additionally samples the mean
    // luminance of sampleRect (TEXTURE pixels) from the Texture2D
    // BEFORE it is destroyed, and returns it in meanLum (-1 when the
    // rect is empty). The plain RenderScreenshot below is the
    // no-sampling wrapper — every existing call site uses it.
    private string RenderScreenshotSampled(Camera cam, string fileName, int width, int height,
        Rect sampleRect, out float meanLum)
    {
        meanLum = -1f;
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
            if (sampleRect.width > 0f && sampleRect.height > 0f)
                meanLum = MeanLuminance(tex, sampleRect);
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestScreenshots");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log("[SizeCheck] Screenshot saved: " + path);
            return path;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("Size screenshot render failed: " + e.Message);
            return null;
        }
    }

    private string RenderScreenshot(Camera cam, string fileName, int width, int height)
    {
        float unused;
        return RenderScreenshotSampled(cam, fileName, width, height, new Rect(0f, 0f, 0f, 0f), out unused);
    }
}
