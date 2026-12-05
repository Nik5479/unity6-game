using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Static AABB collision registry. VillageBuilder registers wall
/// segments, well, trees, fences and the closed door as XZ bounds;
/// PlayerController checks proposed positions against them.
/// </summary>
public static class VillageColliders
{
    private static readonly List<Bounds> s_blocks = new List<Bounds>();

    // ROUND 5c (feet clipping, 2026-11-10): walkable raised surfaces.
    // The player controller grounds to the terrain plane (y=0) and never
    // knew about raised walkable geometry — the temple plinth steps are
    // ~0.34 m (first) to ~1.27 m (top) tall, so a player standing on
    // them sank to his shins (user's screenshot 2026-11-10 00:09 IST:
    // the camera-collision test teleports him to (6.27, -14), on the
    // plinth's 4th tier, feet at y=0, step top ~0.5 m). A walkable top
    // is an XZ square with a top Y; GroundHeightAt returns the HIGHEST
    // top containing (x,z), else 0 (terrain). Nested squares model the
    // stepped plinth (12 tiers) and the temple platform — the highest
    // applicable top is the surface under the player's feet.
    private struct WalkableTop { public float cx, cz, half, top; }
    private static readonly List<WalkableTop> s_walkables = new List<WalkableTop>();

    public static void RegisterWalkable(float cx, float cz, float half, float top)
    {
        s_walkables.Add(new WalkableTop { cx = cx, cz = cz, half = half, top = top });
    }

    public static float GroundHeightAt(float x, float z)
    {
        float g = 0f;
        foreach (WalkableTop w in s_walkables)
        {
            if (Mathf.Abs(x - w.cx) <= w.half && Mathf.Abs(z - w.cz) <= w.half)
            {
                if (w.top > g) g = w.top;
            }
        }
        return g;
    }

    public static void Register(Bounds b)
    {
        s_blocks.Add(b);
    }

    public static void Unregister(Bounds b)
    {
        s_blocks.Remove(b);
    }

    // ROUND 4: remove the (single) small registered volume containing
    // a point — an animal's own FullBounds entry, whose exact Bounds
    // may have shifted a hair since registration (pose / normalise),
    // so List.Remove silently misses. Size-guarded (< 4 m on its
    // longest horizontal side) so a house/wall footprint can never be
    // removed by mistake, and vertically overlapped with [0, 2] (the
    // animal's own height band).
    public static bool UnregisterContaining(Vector3 pos)
    {
        for (int i = s_blocks.Count - 1; i >= 0; i--)
        {
            Bounds b = s_blocks[i];
            if (pos.x < b.min.x || pos.x > b.max.x) continue;
            if (pos.z < b.min.z || pos.z > b.max.z) continue;
            if (0f > b.max.y || 2f < b.min.y) continue;
            if (Mathf.Max(b.size.x, b.size.z) >= 4f) continue;
            s_blocks.RemoveAt(i);
            return true;
        }
        return false;
    }

    // ROUND 6 (aar-paar, 2026-11-10): dynamic blockers — NPCs, animals
    // and the monster. They MOVE, so a static Bounds entry can never
    // follow them, and registering their FullBounds froze them (the
    // animal's own-bounds bug: its position sat at the centre of its
    // own blocker, so every step failed). A dynamic blocker is a
    // circle (XZ) that follows a Transform; CanMoveToDynamic checks
    // static blocks AND dynamics. The pathfinder keeps using
    // static-only CanMoveTo — paths are planned over fixed geometry,
    // dynamic avoidance is per-step. The PLAYER is never a dynamic
    // blocker (the monster must be able to reach him for game over).
    private struct DynamicBlock { public Transform t; public float radius; public float yMin; public float yMax; }
    private static readonly List<DynamicBlock> s_dynamics = new List<DynamicBlock>();

    public static void RegisterDynamic(Transform t, float radius)
    {
        if (t == null) return;
        for (int i = 0; i < s_dynamics.Count; i++)
            if (s_dynamics[i].t == t) return; // already registered
        s_dynamics.Add(new DynamicBlock { t = t, radius = radius, yMin = 0f, yMax = 2.2f });
    }

    public static void UnregisterDynamic(Transform t)
    {
        for (int i = s_dynamics.Count - 1; i >= 0; i--)
            if (s_dynamics[i].t == t) { s_dynamics.RemoveAt(i); return; }
    }

    public static int DynamicBlockerCount { get { return s_dynamics.Count; } }

    // Circle (XZ) vs static AABBs AND dynamic circles. `ignore` is the
    // mover's own transform — an NPC must not block itself.
    public static bool CanMoveToDynamic(Vector3 pos, float radius, Transform ignore)
    {
        if (!CanMoveTo(pos, radius)) return false;
        float feetY = pos.y - 0.5f;
        float headY = pos.y + 1.3f;
        foreach (DynamicBlock d in s_dynamics)
        {
            if (d.t == null || d.t == ignore) continue;
            if (feetY >= d.yMax || headY <= d.yMin) continue;
            float dx = pos.x - d.t.position.x;
            float dz = pos.z - d.t.position.z;
            float rr = radius + d.radius;
            if (dx * dx + dz * dz < rr * rr) return false;
        }
        return true;
    }

    public static void Clear()
    {
        s_blocks.Clear();
        s_walkables.Clear();
        s_dynamics.Clear();
    }

    // Camera collision (audit M1): ray vs the registered blocking volumes
    // (glTF houses/well/walls have no physics colliders, only these AABBs).
    // Only volumes big enough to hide the player count (>= 1.5 m tall and
    // >= 1 m wide), so fence rails and small props no longer make the
    // camera jerk forward, and volumes that contain the ray origin (the
    // player standing inside a house's outer bounds) are ignored.
    public static bool CameraRay(Vector3 origin, Vector3 dir, float maxDist, out float hitDist)
    {
        hitDist = maxDist;
        bool hit = false;
        Ray ray = new Ray(origin, dir);
        foreach (Bounds b in s_blocks)
        {
            if (b.size.y < 1.5f || Mathf.Max(b.size.x, b.size.z) < 1f) continue;
            if (b.Contains(origin)) continue;
            float d;
            if (b.IntersectRay(ray, out d) && d < hitDist)
            {
                hitDist = d;
                hit = true;
            }
        }
        return hit;
    }

    // Circle (XZ) vs AABB test, radius in metres.
    public static bool CanMoveTo(Vector3 pos, float radius)
    {
        foreach (Bounds b in s_blocks)
        {
            float cx = Mathf.Clamp(pos.x, b.min.x, b.max.x);
            float cz = Mathf.Clamp(pos.z, b.min.z, b.max.z);
            float dx = pos.x - cx;
            float dz = pos.z - cz;
            if (dx * dx + dz * dz < radius * radius)
            {
                // Also require vertical overlap (doors/walls are ground level).
                // AUDIT FIX 2026-11-08 (B1, blocking): pos.y is the player
                // CENTRE (0.5 m above ground), so the interval must be
                // feet-based [pos.y-0.5, pos.y+1.3] (1.8 m tall). The old
                // centre-based [pos.y, pos.y+1.8] overstated height by
                // 0.5 m, so the doorway lintel (min.y 2.2) blocked the
                // player forever and the house was unenterable.
                float feetY = pos.y - 0.5f;
                float headY = pos.y + 1.3f;
                if (feetY < b.max.y && headY > b.min.y)
                {
                    return false;
                }
            }
        }
        return true;
    }
}

/// <summary>
/// THE FORGOTTEN VILLAGE — Phase 3 village builder.
/// Builds the whole scene at runtime:
///  - Phase 3: REAL Sketchfab .glb models (Assets/StreamingAssets/Models/)
///    loaded at runtime via glTFast — 6 DIFFERENT houses (thatched hut
///    shell for Nilesh's house + 5 other house models), real mango/
///    banyan/palm trees, real well, carts, tractor, gate, animals
///    (cow/goat/buffalo/horse/dog), handpump, matka, hospital bed,
///    oil barrel. Each model is normalised by its rendered bounds
///    (Sketchfab units are inconsistent) and gets an AABB collider.
///    A model that fails to load falls back to the Phase 2 primitive
///    (houses/trees/well) or is skipped (props/animals) — never fatal.
///  - Phase 2 primitives remain as the structural fallback + the lane,
///    field, fences, moon and the jungle-edge tree ring.
///  - working door (hinge) on Nilesh's house, monster figure, food
///    pickup near the well
///  - player figure: the REAL rigged indian_man.glb (Phase 4) as Nilesh;
///    the Phase 2 clothed humanoid (cream kurta, skin head, saffron
///    pagdi, dark pants) survives only as a fallback if the .glb fails
///    to load. Same capsule collider as before.
///  - Phase 4 (fix-push): the screenshot test failed on run #19 (only 2
///    of 6 houses in the camera frustum), so the follow camera is pulled
///    back / raised / widened (CameraFollow distance 9, height 4.6,
///    pitch 18 + 70-degree FOV set in SetupSystems) and VerifyCameraView
///    now requires the same >= 3 houses the test requires. New real
///    models: school, temple (real hindu_temple .glb + pujari), chickens, basket,
///    wooden stand, sandstone ground, soil + forest floor (.gltf), grave
///    stones, small grave (FBX), fallen pine (FBX), diya + chowk lanterns
///    (.gltf), neem substitute (PlantCatalog chinaberry, 2 instances),
///    MEERA (rigged indian_woman_in_saree, chowk NPC), HAVELI + MUKHIYA
///    (Meshy free tier), and a second rigged indian_man (sunglasses)
///    as a villager
///    NPC. Poly Haven CC0 1K textures are used for brick, thatch, mud
///    and cobble materials. (The dock/pier is REMOVED in Phase 4 —
///    no river in the scene; see the removal note at its old site.)
/// Materials are real .mat assets (Assets/Resources/Materials/) loaded by
/// name, so the Standard shader is referenced by assets and included in
/// the build — runtime Shader.Find is only a fallback. Each build step is
/// wrapped in try/catch so one failure cannot kill the whole village, and
/// an on-screen boot status line reports what was built. The glTF
/// shaders (glTF/PbrMetallicRoughness etc.) are in AlwaysIncludedShaders
/// so glTFast can find them in the player build too — without them the
/// runtime-loaded models would render magenta on the device.
/// </summary>
public class VillageBuilder : MonoBehaviour
{
    // Wired out for other systems.
    public DoorController playerDoor;
    public Transform monster;
    // Follow-up 2026-11-07: the real HellDemon model. PHASE 3: it loads
    // async when the night sequence starts (StartHellDemonLoad), NOT
    // during the village build — 14 MB the player never sees before
    // night. Until the night load completes (or if it fails),
    // BuildMonster()'s capsule fallback is the monster.
    private GameObject monsterModel;
    // PHASE 3 — HELLDEMON DEFERRAL. monsterKnock is the live knock
    // machine (for the night-load swap); hellDemonLoading/Loaded guard
    // the one-shot night load.
    private MonsterKnock monsterKnock;
    private bool hellDemonLoading;
    private bool hellDemonLoaded;
    public Transform doorFront;
    public Pickup foodPickup;
    public Pickup waterPickup;
    public Pickup medicinePickup;
    public Pickup batteryPickup;
    // Fix-push P2-15: NPC spots (same constants as the LoadProp calls in
    // BuildNewModelsAsync, so the lines work even if a model fails to load).
    // PILOT: Mukhiya stood at the chowk (-3.5, 2.5) as a STATIC unrigged
    // NPC — a statue among living villagers. He moves to his haveli
    // (13.5, -3.5), OUTSIDE the pilot bounds, where a standing elder by
    // his own house is plausible. (Pilot bounds: x -12..+10, z -19..+17.)
    private Vector3 mukhiyaPos = new Vector3(13.5f, 0f, -3.5f);
    private Vector3 meeraPos = new Vector3(0.5f, 0f, 6.5f);
    // (x 2 -> 3.6, 2026-11-07: the visual Pujari was moved 1.6 m east by
    // cheap-wins; the NPC trigger must sit on the visible priest.)
    // Phase 1 (2026-11-08): the temple is real-size now (10 m tall, front
    // at z=-10) — the priest moved with it to (4.5, -8.5), just outside
    // the entrance, still east of the Nandi-shivling sightline.
    private Vector3 pujariPos = new Vector3(4.5f, 0f, -8.5f);
    public Light lampLight;
    public Material moonMaterial;
    public GameObject lampGlow;
    public GameObject moonGlow;
    // ROUND 4 DOOR: persistent marker glow over the player's house.
    public GameObject houseMarkerGlow;
    // OVERNIGHT R1: the moon sphere itself (hidden by day, see DayNightCycle.moonObject).
    public GameObject moonGO;

    private Material matGround;
    private Material matPlaster;
    private Material matPlaster2;
    private Material matWood;
    private Material matCrate; // ROUND 5b: warm-brown crate body (wood_planks.jpg is grey).
    private Material matRoof;
    private Material matStone;
    private Material matGrass;
    private Material matDark;
    private Material matGlass;
    private Material matSkin;
    private Material matKurtaCream;
    private Material matPagdi;
    private Material matPants;
    private Material matEye;
    private Material matLampGlass;
    // OVERNIGHT R1: weathered dark grey-brown iron for the lamp pole /
    // frame. The old matDark (0.02 near-black) pole + emissive-yellow
    // head cube read as "black pole + yellow cube" by day (audit).
    private Material matLampPole;
    private Material matShadowBlob;
    // Phase 4: Poly Haven CC0 1K textures (Assets/Resources/Textures/).
    private Material matBrick;
    private Material matThatch;
    private Material matMudDry;
    private Material matMudWet; // PILOT: darkened wet-lane variant of matMudDry.
    // PHONE-VIDEO 2026-11-09: matMudFlat (OVERNIGHT R3, texture-less flat
    // mud) is GONE — the flat colour + 0.85 smoothness read as pale grey
    // floating plates on the phone (frames 22s/37s) and in CI.
    // ROUND 3 (2026-11-09): the textured flat PATCHES are gone too —
    // they still read as ovals (CI shot-07/shot-10). Wet lanes / chowk /
    // leaf litter now live IN the ground plane's own macro texture
    // (BuildGroundMacroTexture); these materials are kept only so their
    // source textures stay referenced — no patch object uses them.
    private Material matCobble;
    private Material matLeaves;
    private Material matWitheredGrass;

    private Transform villageRoot;
    private Camera mainCam;
    private Shader standardShader;
    private Text bootStatusText;
    // ROUND 4 (loading): full-screen dim + centre line shown while the
    // village builds, hidden by OpenCoreGate() (PHASE 3: at core
    // readiness, not at full build). The BootStatus text
    // (per-model progress) sits above it.
    private GameObject loadingOverlay;
    // ROUND 4 (loading fix): the MobileCanvas reference, cached in Awake.
    // GameObject.Find CANNOT find an inactive object, so OpenCoreGate()
    // must use this field — Find("MobileCanvas") there returns null and
    // the HUD stays hidden forever (joystick/buttons never come back).
    private GameObject mobileCanvas;
    private int buildErrors;

    // VILLAGE EXPANSION (DESIGN.md §5/§7) — load-once-and-clone cache, the
    // expansion's layout list, its collider-registration record, and the
    // new materials it creates (for the §8.1 count). The cached holders
    // are the live scene objects (e.g. the cached E holder IS House_5 at
    // 5.5 m; E at 4.0 m is a second keyed entry, file@4.0 — see §5.3).
    private readonly Dictionary<string, GameObject> _modelCache =
        new Dictionary<string, GameObject>();
    private readonly List<VillageLayoutData.ExpansionEntry> _expansionLayout =
        new List<VillageLayoutData.ExpansionEntry>();
    private readonly HashSet<string> _expansionColliderNames = new HashSet<string>();
    private readonly List<string> _expansionNewMaterials = new List<string>();
    private Material _pondWaterMat;
    // PHASE 10 (Worker D): shared rain-puddle material (dark, glassy).
    private Material _rainPuddleMat;
    private Material _awningClothMat;

    // Phase 3: real .glb models load async via glTFast. The CI test waits
    // for this flag (signalled by a "ModelsLoaded" GameObject — the test
    // assembly cannot reference game classes) before asserting/screenshots.
    public static bool AllModelsLoaded;
    // PHASE 3 — PROGRESSIVE ENABLE. CoreReady means the CORE set is built
    // (player house + chowk + Nilesh) and the input gate is open; the
    // jungle ring + distant landmarks may still be streaming.
    // ModelsLoaded keeps its old meaning: the FULL build (tests poll it —
    // do not change its semantics). Signalled by a "CoreReady" GameObject,
    // like ModelsLoaded.
    public static bool CoreReady;
    // PHASE 6 — STREAMING-ORDER TIMESTAMPS. Time.realtimeSinceStartup
    // values, set on the main thread at the three ordering milestones,
    // so a test can prove the gate opened while the STREAM group was
    // still running WITHOUT polling timing (racy). -1 = milestone not
    // reached yet (e.g. the watchdog cut the build short before the
    // STREAM group started). Reset in Awake alongside CoreReady — the
    // statics survive a scene reload (GAME OVER -> DOBARA KHELO), so
    // a stale value from the previous playthrough must never be read.
    public static float CoreReadyTime = -1f;
    public static float StreamStartTime = -1f;
    public static float StreamEndTime = -1f;
    // PHASE 3 — LOAD PIPELINE. Bounded concurrency for the parallel build
    // groups (see RunParallelSteps): at most this many LoadModel
    // coroutines interleave at once. _loadStepTimes collects per-step
    // durations for the [LoadTime] summary in FinishBuild.
    private const int kMaxConcurrentLoads = 3;
    private readonly System.Collections.Generic.List<string> _loadStepTimes =
        new System.Collections.Generic.List<string>();
    // Bed spot inside Nilesh's house (set while building the house, so the
    // real hospital-bed model lands exactly where the primitive bed was).
    private Vector3 playerBedPos = new Vector3(-11f, 0f, 4.3f);
    // ROUND 4 DOOR: the player's hut footprint (world bounds, measured
    // while building the house) — dawn survival uses these half extents,
    // not the old hardcoded ±3.5/±3.0. Default = the old values, so a
    // house that never builds still leaves a sane check.
    private Bounds playerHouseBounds = new Bounds(new Vector3(-9f, 0f, 6f), new Vector3(7f, 4f, 6f));

    // FREEZE FIX 2026-11-08: the village build is ~50 sequential glTF
    // loads. Editor: ~22 s. A budget phone (4 GB RAM, slow flash):
    // minutes — and any single load that never returned stalled the whole
    // chain forever, so SetupSystems never ran (no DayNightCycle, no
    // GameManager) and the game sat frozen at "Village: building...
    // Field OK" for 5+ min. The build now has a hard deadline: after it,
    // remaining models are skipped and the game starts with whatever
    // loaded. 90 s is ~4x the editor build time (so the editor/CI full
    // build is unaffected) and still caps a budget phone's wait at a
    // minute and a half.
    // 2026-11-08 asset diet: models are now ~10x lighter (KTX2 textures,
    // simplified meshes), so the full village should load well inside
    // this. The deadline is only a safety net for a stalled load now.
    private const float kBuildDeadlineSeconds = 240f;

    void Awake()
    {
        // Landscape lock (runtime belt-and-braces for ProjectSettings):
        // the game must open in landscape even if the phone is held portrait.
        // NOTE: the old ProjectSettings.asset used the wrong field name
        // (defaultOrientation) which Unity ignores — fixed to
        // defaultScreenOrientation + allowedAutorotate flags.
        try
        {
            Screen.autorotateToPortrait = false;
            Screen.autorotateToPortraitUpsideDown = false;
            Screen.autorotateToLandscapeLeft = true;
            Screen.autorotateToLandscapeRight = true;
            // Both landscape ways allowed (audit M5): AutoRotation honours
            // the autorotate flags above; LandscapeRight used to lock it.
            Screen.orientation = ScreenOrientation.AutoRotation;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Orientation lock failed: " + e.Message);
        }

        // Explicit 30 fps cap: stable frame pacing and less heat on
        // mid-range phones (Android's implicit default, now explicit).
        Application.targetFrameRate = 30;
        VillageColliders.Clear();
        mainCam = Camera.main;
        ApplyRenderDiagFlags();
        villageRoot = new GameObject("Village").transform;
        CreateBootStatus();
        // Camera + movement fix 2026-11-08 (user video, v1.0.2): wire the
        // GTA camera and the joystick BEFORE the village build starts, so
        // the user gets a third-person view and working controls from
        // second 0 instead of a static camera with no controls for the
        // whole ~10-30 s build (SetupSystems used to create both only at
        // the end of the build, and in the video the build never finished
        // in 33 s — so there was never a joystick at all).
        SetupCameraAndUIEarly();
        // ROUND 4 (loading): the HUD is built in SetupCameraAndUIEarly
        // (MobileControls.Awake runs synchronously on AddComponent), so
        // hide it now — the joystick/buttons sit behind the loading
        // screen until OpenCoreGate() shows them again. The input gate
        // in PlayerController is the real block; hiding the HUD is so
        // the player never sees dead controls. Cache the reference:
        // Find() cannot see it once it is inactive.
        mobileCanvas = GameObject.Find("MobileCanvas");
        if (mobileCanvas != null) mobileCanvas.SetActive(false);

        // Each step is isolated: one failing step must not kill the village.
        AllModelsLoaded = false;
        CoreReady = false;
        CoreReadyTime = -1f;
        StreamStartTime = -1f;
        StreamEndTime = -1f;
        // Freeze fix: arm the build deadline and the per-model progress
        // display (so the player sees models loading, not a frozen
        // "Building..." line).
        buildStartTime = Time.realtimeSinceStartup;
        GltfModelLoader.BuildDeadline = Time.realtimeSinceStartup + kBuildDeadlineSeconds;
        GltfModelLoader.DeadlineReached = false;
        GltfModelLoader.LoadTimings.Clear();
        GltfModelLoader.OnProgress = f => SetBootStatus("Village: building... " + f);
        RunStep("Materials", BuildMaterials);
        RunStep("Ground", BuildGround);
        RunStep("PlayerFigure", BuildPlayerFigure);
        // The rest loads async: real .glb models come in via glTFast, and
        // the systems (door/monster/UI) are wired only after the village
        // exists. Intro + camera check start at the end of the coroutine.
        StartCoroutine(BuildVillageAsync());
    }

    // RENDER DIAGNOSTICS (audit H1, inverted colours on the emulator):
    // the CI script can push <persistentDataPath>/diag.txt containing
    // "nopost" and/or "nomsaa" and relaunch, so one CI run can tell
    // whether post-processing or the MSAA resolve corrupts the colours.
    // Without the file nothing changes. Logs the graphics API either way.
    private void ApplyRenderDiagFlags()
    {
        Debug.Log("[Village] Graphics: " + SystemInfo.graphicsDeviceType + " / " + SystemInfo.graphicsDeviceVersion
            + " / colour space " + QualitySettings.activeColorSpace);
        try
        {
            string path = System.IO.Path.Combine(Application.persistentDataPath, "diag.txt");
            if (!System.IO.File.Exists(path)) return;
            string flags = System.IO.File.ReadAllText(path);
            // Reflection keeps this file free of a compile-time URP
            // assembly reference.
            if (flags.Contains("nopost") && mainCam != null)
            {
                Component data = mainCam.GetComponent("UniversalAdditionalCameraData");
                var prop = (data != null) ? data.GetType().GetProperty("renderPostProcessing") : null;
                if (prop != null) prop.SetValue(data, false, null);
            }
            if (flags.Contains("nomsaa"))
            {
                object urp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                var prop = (urp != null) ? urp.GetType().GetProperty("msaaSampleCount") : null;
                if (prop != null && prop.CanWrite) prop.SetValue(urp, 1, null);
            }
            Debug.Log("[Village] Render diag flags: " + flags.Trim());
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Render diag flags failed: " + e.Message);
        }
    }

    // Camera + movement fix 2026-11-08 (user video, v1.0.2): the follow
    // camera and the joystick used to be created only in SetupSystems, at
    // the END of the ~10-30 s village build — so for the whole build the
    // user saw a static scene camera with no controls at all, and Nilesh
    // could not move. They are wired here, before the build starts: a
    // GTA-style third-person camera behind Nilesh + a working joystick
    // from second 0. SetupSystems only fills in the parts that need the
    // built village (torch, game manager) and never creates a second copy.
    private void SetupCameraAndUIEarly()
    {
        GameObject player = GameObject.Find("Player");
        PlayerController pc = (player != null) ? player.GetComponent<PlayerController>() : null;
        if (pc != null)
        {
            pc.playerCamera = mainCam;
        }

        // Phase 4: wide 70-degree FOV so the gameplay camera sees the
        // chowk and the street ahead (was the scene default 60).
        if (mainCam != null)
        {
            mainCam.fieldOfView = 70f;
        }

        // Third-person follow camera (GTA values live in CameraFollow).
        if (mainCam != null)
        {
            CameraFollow follow = mainCam.GetComponent<CameraFollow>();
            if (follow == null)
            {
                follow = mainCam.gameObject.AddComponent<CameraFollow>();
            }
            follow.target = (player != null) ? player.transform : null;
        }

        // Mobile controls + HUD (joystick, buttons, subtitles).
        MobileControls ui = gameObject.GetComponent<MobileControls>();
        if (ui == null)
        {
            ui = gameObject.AddComponent<MobileControls>();
        }
        ui.player = pc;
    }

    // Phase 3: async village build. Real Sketchfab models load one by one
    // (each with a primitive fallback); a failed model never kills the
    // village. SetupSystems/SceneAmbience run at the core gate
    // (OpenCoreGate), not after everything is placed — see
    // BuildVillageAsync below for the two-group structure.
    // AUDIT M4: an exception thrown inside a nested build iterator used to
    // end the whole coroutine chain without running the finally block, so
    // SetupSystems (night, monster, GameManager) never ran. SafeStep drives
    // the nested iterators itself, catches per step and moves on.
    private System.Collections.IEnumerator SafeStep(string name, System.Collections.IEnumerator root)
    {
        var stack = new System.Collections.Generic.Stack<System.Collections.IEnumerator>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            // ROUND 4 (pop-in): if the watchdog already called
            // FinishBuild() (buildFinished), stop placing objects — the
            // player is already playing behind the loading gate, and any
            // object placed after the FULL build is a pop-in. (PHASE 3:
            // the gate now opens earlier, at CoreReady, while the jungle
            // ring + landmarks intentionally stream in — only
            // FinishBuild, not the core gate, stops placement.)
            if (buildFinished) yield break;
            System.Collections.IEnumerator top = stack.Peek();
            bool moved = false; object cur = null; bool failed = false;
            try
            {
                moved = top.MoveNext();
                if (moved) cur = top.Current;
            }
            catch (System.Exception e)
            {
                Debug.LogError("[Village] Step " + name + " threw, skipping rest of it: " + e);
                failed = true;
            }
            if (failed) break;
            if (!moved) { stack.Pop(); continue; }
            System.Collections.IEnumerator nested = cur as System.Collections.IEnumerator;
            if (nested != null) { stack.Push(nested); continue; }
            yield return cur;
        }
    }

    // Watchdog: if the build has not finished shortly after the deadline
    // (e.g. a step hangs), wire the game systems anyway.
    private System.Collections.IEnumerator BuildWatchdog()
    {
        yield return new WaitForSecondsRealtime(kBuildDeadlineSeconds + 30f);
        if (!buildFinished)
        {
            Debug.LogWarning("[Village] Watchdog: build still running after deadline, starting game systems");
            AllModelsLoaded = true;
            FinishBuild();
        }
    }

    // PHASE 3 (2026-12-04) — LOAD PIPELINE. The build runs in two
    // bounded-parallel groups (cap 3 — see RunParallelSteps), then the
    // expansion and the sync tail:
    //   CORE (gate): PlayerModel (Nilesh) + Houses (player house + door
    //     + interior, houses 2-6) + WellAndLamp (well + chowk lamp +
    //     pickups). When these three finish, OpenCoreGate() opens the
    //     input gate — the player moves while the rest streams in.
    //   STREAM: JungleAndFences (hero trees + jungle ring + fences) +
    //     Props (vehicles/animals/props) + NewModels (temple/school/
    //     haveli/NPCs/landmarks). Independent of each other and of the
    //     core group (all cross-step state is main-thread only).
    //   Then Expansion (depends on the clone sources the earlier groups
    //     loaded), then the sync tail (Field/WarmLights/CleanupStrays/
    //     Moon/ValidateVillage), then FinishBuild signals ModelsLoaded
    //     (= FULL build, unchanged semantics).
    private System.Collections.IEnumerator BuildVillageAsync()
    {
        StartCoroutine(BuildWatchdog());
        try
        {
            // CORE group — the gate set. All three run concurrently
            // (cap 3); the gate opens when the SLOWEST finishes.
            yield return RunParallelSteps("Core",
                new string[] { "PlayerModel", "Houses", "WellAndLamp" },
                new System.Func<System.Collections.IEnumerator>[]
                    { BuildPlayerModelAsync, BuildHousesAsync, BuildWellAndLampAsync },
                kMaxConcurrentLoads);
            if (buildFinished) yield break;
            // The player can move from here; the rest streams in behind
            // the (now hidden) loading screen.
            OpenCoreGate();
            RunStep("Field", BuildField);
            if (buildFinished) yield break;
            // STREAM group — distant content. Independent steps, same cap.
            // PHASE 6: timestamp the group so StreamingTest can prove the
            // gate opened while streaming was still in progress.
            StreamStartTime = Time.realtimeSinceStartup;
            yield return RunParallelSteps("Stream",
                new string[] { "JungleAndFences", "Props", "NewModels" },
                new System.Func<System.Collections.IEnumerator>[]
                    { BuildJungleAndFencesAsync, BuildPropsAsync, BuildNewModelsAsync },
                kMaxConcurrentLoads);
            StreamEndTime = Time.realtimeSinceStartup;
            if (buildFinished) yield break;
            // VILLAGE EXPANSION (DESIGN.md §10.1): after NewModels (every
            // clone source — houses, handpump, lantern, animals, basket /
            // matka — is loaded by then), before WarmLights (its objects
            // must exist before CleanupStrays runs). A failure here skips
            // the rest of the expansion only, never the village.
            yield return SafeStep("Expansion", BuildExpansionAsync());
            if (buildFinished) yield break;
            RunStep("WarmLights", BuildWarmLights);
            if (buildFinished) yield break;
            RunStep("CleanupStrays", CleanupStrays);
            if (buildFinished) yield break;
            RunStep("Moon", BuildMoon);
            // Validation (DESIGN.md §7): after Moon, before the finally
            // that calls FinishBuild — so a validation failure can never
            // block the game from starting. It logs and fixes floating /
            // sunk only; FinishBuild still runs.
            RunStep("ValidateVillage", ValidateVillage);
        }
        finally
        {
            // Always signal, even on failure, so the CI test never waits
            // forever — it proceeds with whatever did load.
            AllModelsLoaded = true;
            GameObject signal = new GameObject("ModelsLoaded");
            signal.transform.SetParent(villageRoot, false);
            // Freeze fix 2026-11-08: the game MUST start even when the
            // build was cut short by the deadline (or a step threw).
            // SetupSystems now runs at the core gate (OpenCoreGate);
            // FinishBuild only signals full completion. FinishBuild is
            // idempotent, so it can never wire the systems twice.
            FinishBuild();
        }
    }

    // PHASE 3 — BOUNDED PARALLEL LOADS. Runs a group of build steps
    // concurrently with at most `cap` steps in flight. Concurrency-safety
    // finding (verified in code, 2026-12-04): Unity coroutines all run on
    // the main thread, and each LoadModel coroutine only YIELDS while its
    // glTFast Task parses/decodes on background threads — every
    // Unity-object touch (InstantiateMainSceneAsync's scene writes,
    // Normalize, material fix-ups, collider registration, _modelCache
    // writes, LoadTimings, OnProgress) happens on the main thread inside
    // one MoveNext slice, so the main-thread work never truly overlaps.
    // The cap bounds in-flight memory/CPU (each in-flight import holds
    // its parsed glTF + decoded RGBA32 textures), not thread safety.
    // glTFast's own concurrent-import safety is assumed from its design
    // (one independent GltfImport per LoadModel call, no shared loader
    // state) — it cannot be proven headless; CI + the phone test must
    // confirm no import ever corrupts another. Each step is still driven
    // through SafeStep, so one failing step never kills the group, and a
    // step that starts after FinishBuild (watchdog) stops placing
    // objects instead of popping them in.
    private System.Collections.IEnumerator RunParallelSteps(
        string groupName, string[] names,
        System.Func<System.Collections.IEnumerator>[] runs, int cap)
    {
        float t0 = Time.realtimeSinceStartup;
        int count = names.Length;
        bool[] done = new bool[count];
        int next = 0;
        int finished = 0;
        while (finished < count)
        {
            // Start steps until the concurrency cap is reached.
            while (next < count && !buildFinished)
            {
                int running = 0;
                for (int i = 0; i < next; i++) if (!done[i]) running++;
                if (running >= cap) break;
                int idx = next++;
                StartCoroutine(RunStepTracked(names[idx], runs[idx](), idx, done));
            }
            yield return null;
            finished = 0;
            for (int i = 0; i < count; i++) if (done[i]) finished++;
            if (buildFinished && finished < count)
            {
                // Watchdog/deadline opened the gate mid-group — stop
                // waiting. The tracked steps wind themselves down via
                // SafeStep's buildFinished check; nothing else starts.
                Debug.LogWarning("[LoadTime] Group " + groupName + " cut short by FinishBuild ("
                    + finished + "/" + count + " steps done)");
                yield break;
            }
        }
        Debug.Log("[LoadTime] Group " + groupName + ": "
            + (Time.realtimeSinceStartup - t0).ToString("F1") + "s");
    }

    // One step inside a parallel group: SafeStep isolation + per-step
    // [LoadTime] duration. The finally guarantees the done flag is set
    // even when SafeStep stops the step early (buildFinished).
    private System.Collections.IEnumerator RunStepTracked(
        string name, System.Collections.IEnumerator root, int index, bool[] done)
    {
        float t0 = Time.realtimeSinceStartup;
        try
        {
            yield return SafeStep(name, root);
        }
        finally
        {
            float dt = Time.realtimeSinceStartup - t0;
            _loadStepTimes.Add(name + ": " + dt.ToString("F1") + "s");
            Debug.Log("[LoadTime] Step " + name + ": " + dt.ToString("F1") + "s");
            done[index] = true;
        }
    }

    // PHASE 3 — PROGRESSIVE ENABLE. Opens the game once the CORE set is
    // ready: the player house (+ working door/interior), the chowk (well
    // + lamp + pickups) and the real Nilesh model. The player can move
    // and play while the jungle ring + distant landmarks stream in.
    // Idempotent: the watchdog path through FinishBuild can reach it when
    // the core group itself was cut short. SetupSystems/SceneAmbience run
    // HERE (not in FinishBuild) so the day/night cycle, GameManager,
    // torch and monster exist from the first playable frame — the HUD
    // buttons no-op on nulls, but the door ACTION and the intro subtitles
    // need the real systems.
    private bool coreGateOpened;
    private void OpenCoreGate()
    {
        if (coreGateOpened) return;
        // Teardown guard: if the scene is going away, do not wire systems.
        if (villageRoot == null || gameObject == null || !gameObject.scene.isLoaded) return;
        coreGateOpened = true;
        // CoreReady signal (same pattern as ModelsLoaded — the test
        // assembly cannot reference game classes, so it polls for this
        // GameObject).
        CoreReady = true;
        CoreReadyTime = Time.realtimeSinceStartup;
        GameObject coreSignal = new GameObject("CoreReady");
        coreSignal.transform.SetParent(villageRoot, false);
        // Shader pre-warm BEFORE input opens: one explicit full render of
        // the core set (see WarmupShaders). Cheap: a single frame's work,
        // cost logged.
        WarmupShaders();
        RunStep("SetupSystems", SetupSystems);
        // PHASE 9: day starts here — the core gate opens and the player
        // starts playing (DayNightCycle phase 0, day, was created in
        // SetupSystems just above). Wind-only day ambience (0.12, no
        // crickets); the existing OnNightStart delegate later fades it
        // to night ambience (wind 0.45 + crickets 0.32). Called once —
        // OpenCoreGate is idempotent (coreGateOpened guard) — never
        // per frame. The pre-load pending gate inside StartDayAmbience
        // covers a gate opening before the clips finished loading.
        AudioManager.StartDayAmbience();
        RunStep("SceneAmbience", SetupSceneAmbience);
        // ROUND 4 (loading): the core village is built — release the input
        // gate and show the HUD. This runs for every exit (normal core
        // completion, deadline-skip, watchdog) because OpenCoreGate is the
        // single funnel. The loading dim hides; the "N objects built"
        // banner comes later, from FinishBuild.
        GameObject player = GameObject.Find("Player");
        PlayerController pc = (player != null) ? player.GetComponent<PlayerController>() : null;
        if (pc != null) pc.inputEnabled = true;
        // ROUND 5 (camera): refresh the camera's occluder list so the
        // core structures join the collision test before the player can
        // drag the camera. Streamed structures (temple, haveli, House_7+)
        // join it at FinishBuild (see below) — they arrive after the
        // gate, so a second refresh then is what keeps the camera out
        // of them.
        CameraFollow follow = mainCam != null ? mainCam.GetComponent<CameraFollow>() : null;
        if (follow != null) follow.RefreshOccluders();
        // ROUND 4 (loading fix): use the cached reference — Find() returns
        // null for the inactive canvas, which silently left the HUD hidden.
        if (mobileCanvas != null) mobileCanvas.SetActive(true);
        if (loadingOverlay != null) loadingOverlay.SetActive(false);
        SetBootStatus("Village: core ready — baaki gaon aa raha hai...");
        StartCoroutine(IntroSequence());
        StartCoroutine(VerifyCameraView());
        Debug.Log("[LoadTime] Core ready: " + (Time.realtimeSinceStartup - buildStartTime).ToString("F1")
            + "s (player house + chowk + Nilesh; jungle/landmarks still streaming)");
    }

    // PHASE 3 — SHADER PRE-WARM (cheap). One explicit render of the core
    // set through the main camera while the loading dim is still opaque,
    // so the first visible frame after the gate opens does not pay shader
    // compile for the core materials. Deliberately NOT
    // Shader.WarmupAllShaders(): that compiles every variant in the build
    // (seconds of stall, most of it unused). Cost is logged.
    // LIMITATION: streamed content (jungle ring, temple, haveli...) cannot
    // be warmed before it exists — its shaders compile on first visibility
    // after the gate. That is the accepted cost of streaming distant
    // objects; the core set (what the player looks at first) is warm.
    private void WarmupShaders()
    {
        float t0 = Time.realtimeSinceStartup;
        int materials = 0;
        var shaders = new System.Collections.Generic.HashSet<string>();
        if (villageRoot != null)
        {
            foreach (Renderer r in villageRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                foreach (Material m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null) continue;
                    materials++;
                    shaders.Add(m.shader.name);
                }
            }
        }
        GameObject player = GameObject.Find("Player");
        if (player != null)
        {
            foreach (Renderer r in player.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                foreach (Material m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null) continue;
                    materials++;
                    shaders.Add(m.shader.name);
                }
            }
        }
        // The actual warm-up: a full render now that every core object
        // exists. The scene renders behind the opaque dim every frame
        // during the build, but only this render is guaranteed to see the
        // complete core set.
        try
        {
            if (mainCam != null) mainCam.Render();
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[LoadTime] ShaderWarmup render failed (continuing without it): " + e.Message);
        }
        Debug.Log("[LoadTime] ShaderWarmup: " + ((Time.realtimeSinceStartup - t0) * 1000f).ToString("F0")
            + "ms (" + shaders.Count + " shaders, " + materials + " materials)");
    }

    // PHASE 3 — HELLDEMON DEFERRAL. The demon (14 MB) no longer loads at
    // startup: the capsule-monster fallback (BuildMonster) is the monster
    // until the night sequence starts. When DayNightCycle fires
    // OnNightStart (day 20 s + dusk 15 s after the core gate opens, or
    // SkipToNight in tests), the real demon loads in the background; the
    // capsule keeps playing the knock until the swap. On load failure the
    // capsule stays for the night and a warning is logged — the monster
    // is never missing.
    private void StartHellDemonLoad()
    {
        if (hellDemonLoaded || hellDemonLoading) return;
        if (monsterModel != null) return; // already loaded
        hellDemonLoading = true;
        StartCoroutine(LoadHellDemonForNight());
    }

    private System.Collections.IEnumerator LoadHellDemonForNight()
    {
        float t0 = Time.realtimeSinceStartup;
        Debug.Log("[LoadTime] HellDemon night load started (capsule monster stays until the swap)");
        // NOTE: deliberately NOT driven through SafeStep — SafeStep stops
        // placing objects after FinishBuild, and the night load runs long
        // after the build finished. LoadModel never throws by design, so
        // the only failure path is a null monsterModel below.
        try
        {
            yield return BuildMonsterModelAsync(true);
        }
        finally
        {
            hellDemonLoading = false;
        }
        if (monsterModel == null)
        {
            // Load failed / timed out — the capsule monster keeps the
            // night. Never leave the monster missing.
            Debug.LogWarning("[Village] HellDemon night load failed — capsule monster stays for the night");
            yield break;
        }
        hellDemonLoaded = true;
        Debug.Log("[LoadTime] HellDemon night load: " + (Time.realtimeSinceStartup - t0).ToString("F1") + "s");
        // Swap the live monster reference. MonsterKnock.SwapMonster keeps
        // the dynamic blocker in sync and, if the capsule is already out
        // walking to the door, puts the demon at its exact spot so the
        // knock continues from the same position. The swap normally lands
        // inside the 6 s stage-1 wait (monster still hidden at the lair),
        // so it is invisible.
        Transform oldMonster = (monsterKnock != null) ? monsterKnock.monster : monster;
        if (monsterKnock != null)
        {
            monsterKnock.SwapMonster(monsterModel.transform);
            monster = monsterModel.transform;
        }
        else
        {
            // No knock wired (should not happen — SetupSystems wires it at
            // the core gate): fall back to a plain transform swap.
            if (monster != null)
            {
                monsterModel.transform.position = monster.position;
                monsterModel.transform.rotation = monster.rotation;
                monsterModel.SetActive(monster.gameObject.activeSelf);
                monster = monsterModel.transform;
            }
        }
        if (oldMonster != null && oldMonster.gameObject != null)
        {
            Object.Destroy(oldMonster.gameObject);
        }
    }

    // Runs the end-of-build wiring exactly once, with whatever loaded:
    // the final boot status, the reflection probe, and the [LoadTime]
    // summary. PHASE 3: SetupSystems + SceneAmbience + the input gate +
    // HUD + intro now run at the core gate (OpenCoreGate), NOT here —
    // FinishBuild only signals FULL completion (ModelsLoaded). It still
    // calls OpenCoreGate for the watchdog path, where the core group was
    // cut short before the gate ever opened: the game must start with
    // whatever loaded. Safe on a partial village: SetupSystems
    // null-checks the player/door, and BuildMonster falls back to the
    // capsule-man when the HellDemon never loaded.
    private bool buildFinished;
    private float buildStartTime;
    private void FinishBuild()
    {
        if (buildFinished) return;
        buildFinished = true;
        // Dispose loads abandoned at the deadline once their tasks end.
        StartCoroutine(GltfModelLoader.ReapAbandoned());
        // Teardown guard: if the scene is going away, do not wire systems.
        if (villageRoot == null || gameObject == null || !gameObject.scene.isLoaded) return;
        // PHASE 3: the core gate normally opened earlier (OpenCoreGate at
        // core readiness). If the build was cut short before the core
        // group finished, open it now with whatever loaded.
        OpenCoreGate();
        // PHASE 3: the camera occluders refresh a second time here — the
        // streamed structures (temple, haveli, House_7+) arrived after
        // the core gate, and the camera must not clip through them.
        CameraFollow follow = mainCam != null ? mainCam.GetComponent<CameraFollow>() : null;
        if (follow != null) follow.RefreshOccluders();
        bool cutShort = GltfModelLoader.DeadlineReached;
        SetBootStatus("Village: " + CountVillageObjects() + " objects built"
            + (cutShort ? " — build timed out, started with what loaded" : "")
            + (buildErrors > 0 ? " (" + buildErrors + " step errors — see log)" : ""));
        // Phase 1 (2026-11-08): the final "N objects built" line is a
        // debug banner — it must not sit on screen in the game (owner's
        // phone video). The build progress stays visible WHILE loading
        // (useful), then the banner clears 5 s after the build finishes.
        // The message itself is kept in LastBootStatus (and the log) so
        // CI tests can still verify the build finished / timed out.
        StartCoroutine(ClearBootStatusAfter(5f));
        // One-time environment reflection for the village (URP fix):
        // render the reflection probe now that every model is loaded.
        SetupReflectionProbe();
        // Diagnostics for CI (emulator-play.sh greps this line).
        Debug.Log("[Village] BuildStats: time=" + (Time.realtimeSinceStartup - buildStartTime).ToString("F1")
            + "s models=" + GltfModelLoader.LoadTimings.Count + " cutShort=" + cutShort
            + " slowest=" + SlowestLoads(5));
        // PHASE 3 — load-time summary (stable [LoadTime] prefix for CI
        // greps): per-step durations + total to ModelsLoaded.
        Debug.Log("[LoadTime] TOTAL to ModelsLoaded: " + (Time.realtimeSinceStartup - buildStartTime).ToString("F1")
            + "s (steps: " + string.Join(", ", _loadStepTimes.ToArray()) + ")");
        if (cutShort)
        {
            Debug.LogWarning("[Village] Build cut short by the " + kBuildDeadlineSeconds
                + "s deadline — game started with a partial village. Slowest loads: "
                + SlowestLoads(5));
        }
    }

    // Slowest model loads, for the deadline log ("file: 12.3s, ...").
    private string SlowestLoads(int n)
    {
        var list = new System.Collections.Generic.List<string>(GltfModelLoader.LoadTimings);
        list.Sort((a, b) => ParseLoadSeconds(b).CompareTo(ParseLoadSeconds(a)));
        return string.Join(", ", list.GetRange(0, System.Math.Min(n, list.Count)).ToArray());
    }

    private float ParseLoadSeconds(string entry)
    {
        int c = entry.LastIndexOf(':');
        float v;
        if (c >= 0 && float.TryParse(entry.Substring(c + 1).Trim().TrimEnd('s'), out v)) return v;
        return 0f;
    }

    // Runs one build step; a failure is logged and the build continues.
    // NOTE (ROUND 4 pop-in fix, 2026-11-09): do NOT add a
    // "if (buildFinished) return;" guard here. FinishBuild() sets
    // buildFinished=true FIRST and then wires the game through this very
    // method via OpenCoreGate() (RunStep("SetupSystems", ...) /
    // RunStep("SceneAmbience", ...)) — a guard here silently skips
    // SetupSystems, so the game starts with no DayNightCycle, no
    // GameManager and no monster knock (that is exactly what broke CI
    // build 42602733035: FreezeFixTest + ScreenshotTest failed with
    // "SetupSystems never ran"). The watchdog-tail closure lives in
    // SafeStep + the yield-break checks between steps in
    // BuildVillageAsync, which is where it belongs.
    private void RunStep(string name, System.Action step)
    {
        try
        {
            step();
            SetBootStatus("Village: building... " + name + " OK");
        }
        catch (System.Exception e)
        {
            buildErrors++;
            Debug.LogWarning("[Village] Build step FAILED: " + name + " — "
                + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
            SetBootStatus("Village: ERROR in " + name + " — continuing");
        }
    }

    // On-screen boot status so a blank screen can never again be silent.
    private void CreateBootStatus()
    {
        try
        {
            GameObject canvasGO = new GameObject("BootStatusCanvas");
            Canvas canvas = canvasGO.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            GameObject textGO = new GameObject("BootStatus");
            RectTransform rt = textGO.AddComponent<RectTransform>();
            rt.SetParent(canvasGO.transform, false);
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -30f);
            rt.sizeDelta = new Vector2(1100f, 40f);
            Text t = textGO.AddComponent<Text>();
            Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
            t.font = f;
            t.fontSize = 24;
            t.alignment = TextAnchor.MiddleCenter;
            t.color = Color.white;
            t.text = "Village: starting...";
            MobileControls.ApplyUiMaterial(t, true);
            Shadow sh = textGO.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.9f);
            sh.effectDistance = new Vector2(2f, -2f);
            bootStatusText = t;
            // ROUND 4 (loading): full-screen dim + big centre line so
            // the build never looks like a frozen game. The per-model
            // progress (BootStatus text) stays on top of the dim — the
            // text is moved to last sibling below. Roman Hindi on
            // purpose: the boot font has no Devanagari glyphs.
            GameObject dimGO = new GameObject("LoadingDim");
            RectTransform dimRT = dimGO.AddComponent<RectTransform>();
            dimRT.SetParent(canvasGO.transform, false);
            dimRT.anchorMin = Vector2.zero;
            dimRT.anchorMax = Vector2.one;
            dimRT.sizeDelta = Vector2.zero;
            Image dimImg = dimGO.AddComponent<Image>();
            // ROUND 5 (final chance): the dim was 0.72 alpha, so the
            // player WATCHED the village assemble — empty mud plain,
            // fallback blocky Nilesh, houses popping in one by one — on
            // every launch AND every DOBARA KHELO reload (the user's
            // v1.0.6 video proves it: "Gaon ban raha hai..." over an empty
            // plain at 1 s, houses appearing at 2-5 s). A loading screen
            // that shows the build is not a loading screen. Fully opaque
            // now: the player sees only "Gaon ban raha hai..." + progress
            // until FinishBuild opens the gate with the complete village.
            dimImg.color = new Color(0f, 0f, 0f, 1f);
            GameObject loadGO = new GameObject("LoadingText");
            RectTransform loadRT = loadGO.AddComponent<RectTransform>();
            loadRT.SetParent(dimGO.transform, false);
            loadRT.anchorMin = new Vector2(0.5f, 0.5f);
            loadRT.anchorMax = new Vector2(0.5f, 0.5f);
            loadRT.anchoredPosition = Vector2.zero;
            loadRT.sizeDelta = new Vector2(1100f, 60f);
            Text lt = loadGO.AddComponent<Text>();
            lt.font = f;
            lt.fontSize = 34;
            lt.alignment = TextAnchor.MiddleCenter;
            lt.color = Color.white;
            lt.text = "Gaon ban raha hai...";
            MobileControls.ApplyUiMaterial(lt, true);
            Shadow lsh = loadGO.AddComponent<Shadow>();
            lsh.effectColor = new Color(0f, 0f, 0f, 0.9f);
            lsh.effectDistance = new Vector2(2f, -2f);
            loadingOverlay = dimGO;
            textGO.transform.SetAsLastSibling();
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Boot status UI failed: " + e.Message);
        }
    }

    // Last boot-status message (for CI tests: the on-screen text clears
    // after the build, but the message must stay checkable).
    public static string LastBootStatus = "";

    private System.Collections.IEnumerator ClearBootStatusAfter(float seconds)
    {
        yield return new WaitForSecondsRealtime(seconds);
        if (bootStatusText != null) bootStatusText.text = "";
    }

    private void SetBootStatus(string msg)
    {
        LastBootStatus = msg;
        if (bootStatusText != null)
        {
            bootStatusText.text = msg;
        }
        Debug.Log("[Village] " + msg);
    }

    private int CountVillageObjects()
    {
        if (villageRoot == null) return 0;
        return villageRoot.GetComponentsInChildren<Transform>(true).Length - 1;
    }

    // After the follow camera settles, verify the player and at least one
    // house are actually inside the camera frustum. If not, reset to the
    // known-good starter view instead of showing an empty frame.
    private System.Collections.IEnumerator VerifyCameraView()
    {
        yield return new WaitForSeconds(0.6f);
        if (mainCam == null) yield break;
        try
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(mainCam);
            bool playerVisible = false;
            GameObject player = GameObject.Find("Player");
            if (player != null)
            {
                Renderer pr = player.GetComponentInChildren<Renderer>();
                if (pr != null) playerVisible = GeometryUtility.TestPlanesAABB(planes, pr.bounds);
            }
            int housesVisible = 0;
            foreach (string houseName in new string[] { "House_Player", "House_2", "House_3", "House_4", "House_5", "House_6" })
            {
                GameObject h = GameObject.Find(houseName);
                if (h == null) continue;
                Renderer[] rs = h.GetComponentsInChildren<Renderer>();
                foreach (Renderer r in rs)
                {
                    if (GeometryUtility.TestPlanesAABB(planes, r.bounds)) { housesVisible++; break; }
                }
            }
            Debug.Log("[Village] Camera check: player visible=" + playerVisible + ", houses visible=" + housesVisible);
            // GTA camera fix 2026-11-08: the bar is >= 1 house, not >= 3.
            // The old >= 3 bar belonged to the high top-down camera; the
            // GTA camera sits 4.5 m behind Nilesh and shows the chowk +
            // the nearest house(s). Resetting to the starter view on a
            // close-up framing would bring back the top-down look.
            if (!playerVisible || housesVisible < 1)
            {
                Debug.LogWarning("[Village] Camera view check FAILED — resetting to starter view");
                SetBootStatus("Camera view failed — reset to starter view");
                CameraFollow follow = mainCam.GetComponent<CameraFollow>();
                if (follow != null) follow.ResetToStarterView();
                else
                {
                    mainCam.transform.position = new Vector3(0f, 3f, -8f);
                    mainCam.transform.rotation = Quaternion.Euler(20f, 0f, 0f);
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Camera view check error: " + e.Message);
        }
    }

    void Update()
    {
        // Billboard the glow quads toward the camera.
        if (mainCam != null)
        {
            if (lampGlow != null)
            {
                lampGlow.transform.LookAt(mainCam.transform.position);
            }
            if (moonGlow != null)
            {
                moonGlow.transform.LookAt(mainCam.transform.position);
            }
            if (houseMarkerGlow != null)
            {
                houseMarkerGlow.transform.LookAt(mainCam.transform.position);
            }
        }
    }

    // ------------------------------------------------------------------
    // Materials. FIX (blank scene on device): materials were created at
    // runtime with Shader.Find("Standard"), but the Standard shader was
    // stripped from the Android build (no asset referenced it), so
    // new Material(null) threw and Awake died before building anything.
    // Now the six textured materials are real .mat assets under
    // Assets/Resources/Materials/ (their Standard-shader reference keeps
    // the shader in the build) and are loaded by name. Flat/emissive
    // materials are built at runtime from that same shader. Nothing here
    // may throw: a null material leaves the renderer's default material
    // (visible) instead of killing the village.
    // ------------------------------------------------------------------
    private Texture2D LoadTex(string name)
    {
        Texture2D t = Resources.Load<Texture2D>("Textures/" + name);
        if (t == null)
        {
            Debug.LogWarning("[Village] Texture missing, using flat colour: " + name);
        }
        return t;
    }

    private Material LoadMaterialAsset(string name)
    {
        try
        {
            Material m = Resources.Load<Material>("Materials/" + name);
            if (m == null)
            {
                Debug.LogWarning("[Village] Material asset missing: Materials/" + name);
            }
            return m;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Material load failed: " + name + " — " + e.Message);
            return null;
        }
    }

    private void AssignTex(Material m, string texName, Vector2 tiling)
    {
        if (m == null) return;
        try
        {
            if (m.mainTexture == null)
            {
                Texture2D t = Resources.Load<Texture2D>("Textures/" + texName);
                if (t != null)
                {
                    m.mainTexture = t;
                    m.mainTextureScale = tiling;
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Texture assign failed: " + texName + " — " + e.Message);
        }
    }

    private Shader GetStandardShader()
    {
        if (standardShader != null) return standardShader;
        if (matGround != null && matGround.shader != null)
        {
            standardShader = matGround.shader;
            return standardShader;
        }
        Shader s = null;
        try { s = Shader.Find("Universal Render Pipeline/Lit"); } catch (System.Exception) { s = null; }
        if (s == null) { try { s = Shader.Find("Standard"); } catch (System.Exception) { s = null; } }
        if (s != null) standardShader = s;
        return s;
    }

    private Material MakeMat(string name, Texture2D tex, Color tint, float smoothness, Vector2 tiling,
        Texture2D normalMap = null, Texture2D metalSmoothMap = null, Texture2D aoMap = null)
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for " + name);
            return null;
        }
        Material m = new Material(s);
        m.name = name;
        if (tex != null)
        {
            m.mainTexture = tex;
            m.mainTextureScale = tiling;
        }
        m.color = tint;
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Glossiness", smoothness);
        m.SetFloat("_Smoothness", smoothness);
        // Cheap-wins PBR (2026-11-07): Poly Haven normal / metallic-smoothness
        // (R = metallic 0, A = smoothness from the roughness map) / AO maps.
        // URP Lit does NOT enable the keywords from SetTexture alone at
        // runtime — they must be enabled explicitly, or the maps are ignored.
        // Any map may be null (missing texture) — the material still works.
        if (normalMap != null)
        {
            m.SetTexture("_BumpMap", normalMap);
            m.SetTextureScale("_BumpMap", tiling);
            m.SetFloat("_BumpScale", 1f);
            m.EnableKeyword("_NORMALMAP");
        }
        if (metalSmoothMap != null)
        {
            m.SetTexture("_MetallicGlossMap", metalSmoothMap);
            m.SetTextureScale("_MetallicGlossMap", tiling);
            // The packed map drives smoothness via its alpha channel, so the
            // scalar multiplier must be 1 or it would flatten the map out.
            m.SetFloat("_Smoothness", 1f);
            m.SetFloat("_Glossiness", 1f);
            m.SetFloat("_SmoothnessTextureChannel", 0f);
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
        }
        if (aoMap != null)
        {
            m.SetTexture("_OcclusionMap", aoMap);
            m.SetTextureScale("_OcclusionMap", tiling);
            m.SetFloat("_OcclusionStrength", 1f);
            m.EnableKeyword("_OCCLUSIONMAP");
        }
        return m;
    }

    // PILOT: add generic fine-grain PBR maps to a loaded .mat asset
    // (plaster/wood/roof/stone/grass have no matched PBR sets in the
    // repo). Mud's normal + metal-smooth are pattern-free at low bump,
    // so they add surface grain without fake seams. No AO: a mismatched
    // AO map would darken the wrong places.
    private void UpgradeRuntimeMat(Material m, float bump)
    {
        if (m == null) return;
        try
        {
            Texture2D normal = LoadTex("brown_mud_dry_nor_gl_1k");
            Texture2D metalSmooth = LoadTex("brown_mud_dry_metal_smooth_1k");
            Vector2 tiling = m.mainTextureScale;
            if (normal != null)
            {
                m.SetTexture("_BumpMap", normal);
                m.SetTextureScale("_BumpMap", tiling);
                m.SetFloat("_BumpScale", bump);
                m.EnableKeyword("_NORMALMAP");
            }
            if (metalSmooth != null)
            {
                m.SetTexture("_MetallicGlossMap", metalSmooth);
                m.SetTextureScale("_MetallicGlossMap", tiling);
                m.SetFloat("_Smoothness", 1f);
                m.SetFloat("_SmoothnessTextureChannel", 0f);
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] PBR upgrade failed for " + m.name + " — " + e.Message);
        }
    }

    private Material MakeFlat(string name, Color color, float smoothness)
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for " + name);
            return null;
        }
        Material m = new Material(s);
        m.name = name;
        m.color = color;
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Glossiness", smoothness);
        m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    private Material MakeEmissive(string name, Color color, Color emission)
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for " + name);
            return null;
        }
        Material m = new Material(s);
        m.name = name;
        m.color = color;
        m.SetColor("_EmissionColor", emission);
        m.EnableKeyword("_EMISSION");
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Glossiness", 0.2f);
        m.SetFloat("_Smoothness", 0.2f);
        return m;
    }

    private void BuildMaterials()
    {
        // Real .mat assets first (keeps the Standard shader in the build).
        matGround = LoadMaterialAsset("GroundMud");
        matPlaster = LoadMaterialAsset("WallPlaster");
        matWood = LoadMaterialAsset("WoodPlanks");
        matRoof = LoadMaterialAsset("RoofTiles");
        matStone = LoadMaterialAsset("StoneWall");
        matGrass = LoadMaterialAsset("FieldGrass");

        // Fallback: rebuild any missing .mat at runtime from its texture.
        // Phase 2 ground fix (2026-11-08): the Ground plane is Unity's
        // 10 m Plane at scale 50 = 500 m across, so the old 5x5 tiling
        // stretched one mud tile over 100 m and the ground read as flat
        // beige. 200x200 = 2.5 m per tile, the mud photo's real scale.
        // PHASE 2 (2026-12-04): "ground_mud" was the deleted duplicate
        // of brown_mud_leaves_01_diff_1k.jpg — the fallback now names
        // the surviving twin.
        if (matGround == null) matGround = MakeMat("GroundMud", LoadTex("brown_mud_leaves_01_diff_1k"), new Color(0.85f, 0.78f, 0.68f), 0.05f, new Vector2(200f, 200f));
        if (matPlaster == null) matPlaster = MakeMat("WallPlaster", LoadTex("wall_plaster"), new Color(0.92f, 0.85f, 0.72f), 0.15f, new Vector2(2f, 1.5f));
        if (matWood == null) matWood = MakeMat("WoodPlanks", LoadTex("wood_planks"), new Color(0.75f, 0.6f, 0.42f), 0.3f, new Vector2(1f, 1f));
        if (matRoof == null) matRoof = MakeMat("RoofTiles", LoadTex("roof_tiles"), new Color(0.95f, 0.8f, 0.62f), 0.25f, new Vector2(3f, 2f));
        if (matStone == null) matStone = MakeMat("StoneWall", LoadTex("stone_wall"), new Color(0.8f, 0.78f, 0.72f), 0.1f, new Vector2(2f, 1f));
        if (matGrass == null) matGrass = MakeMat("FieldGrass", LoadTex("field_grass"), new Color(0.7f, 0.8f, 0.55f), 0.05f, new Vector2(4f, 3f));

        // Safety net: re-assign textures by name if a loaded .mat lost its reference.
        // Ground tiling 200 (see above): the .mat asset itself is also
        // re-tiled to 200, so the plane is sharp even before this runs.
        AssignTex(matGround, "brown_mud_leaves_01_diff_1k", new Vector2(200f, 200f));
        AssignTex(matPlaster, "wall_plaster", new Vector2(2f, 1.5f));
        AssignTex(matWood, "wood_planks", new Vector2(1f, 1f));
        AssignTex(matRoof, "roof_tiles", new Vector2(3f, 2f));
        AssignTex(matStone, "stone_wall", new Vector2(2f, 1f));
        AssignTex(matGrass, "field_grass", new Vector2(4f, 3f));

        // PILOT 2026-11-08: the ground is the biggest surface in every
        // screenshot and it was albedo-only (GroundMud.mat = ground_mud.jpg,
        // no normal/roughness/AO). The whole 500 m plane is ONE object, so
        // the pilot ground fix is a full PBR rebuild from the matched
        // Poly Haven brown_mud_dry set (diff + normal + metal-smooth + AO),
        // same 200x200 tiling (2.5 m/tile). The .mat assets for plaster /
        // wood / roof / stone / grass have no matched PBR sets in the repo,
        // so they get a generic fine-grain normal + metal-smooth (mud's,
        // low bump) instead of mismatched pattern maps — surface grain
        // without fake seams. matMudWet is the darkened wet-lane variant
        // (reference: a wet road reads darker + shinier than dry ground).
        matGround = MakeMat("GroundMudPBR", LoadTex("brown_mud_dry_diff_1k"), Color.white, 0.05f, new Vector2(200f, 200f),
            LoadTex("brown_mud_dry_nor_gl_1k"), LoadTex("brown_mud_dry_metal_smooth_1k"), LoadTex("brown_mud_dry_ao_1k"));
        // ROUND 5b: the metal-smooth map averages 0.47 smoothness (peaks
        // 1.0) and MakeMat leaves the scalar at 1, so the ground
        // mirror-reflects the blue sky at grazing angles — the blue
        // smears in the ground close-up. Cap the scalar to 0.35: the map
        // still varies it, but the max is 0.35 and the average ~0.16.
        if (matGround != null) matGround.SetFloat("_Smoothness", 0.35f);
        UpgradeRuntimeMat(matPlaster, 0.3f);
        UpgradeRuntimeMat(matWood, 0.35f);
        UpgradeRuntimeMat(matRoof, 0.4f);
        UpgradeRuntimeMat(matStone, 0.4f);
        UpgradeRuntimeMat(matGrass, 0.3f);
        // PHONE-VIDEO 2026-11-09: matMudWet used to be built HERE — but
        // matMudDry is only created 60 lines below, so the `if (matMudDry
        // != null)` guard never fired and matMudWet stayed null for every
        // build; the wet lanes silently fell back to the texture-less
        // matMudFlat. It is now created right after matMudDry (below).

        // Resolve the lit shader once for the flat/emissive materials
        // (URP Lit under URP, Standard under Built-in — see GetStandardShader).
        standardShader = GetStandardShader();
        if (standardShader == null)
        {
            Debug.LogWarning("[Village] Standard shader NOT found even after .mat loads!");
        }

        matPlaster2 = MakeMat("WallPlaster2", LoadTex("wall_plaster"), new Color(0.85f, 0.76f, 0.62f), 0.15f, new Vector2(2f, 1.5f));
        matDark = MakeFlat("MonsterDark", new Color(0.02f, 0.02f, 0.025f), 0.0f);
        matCrate = MakeFlat("CrateWood", new Color(0.42f, 0.28f, 0.15f), 0.5f);
        matGlass = MakeFlat("WindowGlass", new Color(0.03f, 0.04f, 0.07f), 0.6f);
        matSkin = MakeFlat("Skin", new Color(0.45f, 0.30f, 0.20f), 0.4f);
        matKurtaCream = MakeFlat("KurtaCream", new Color(0.88f, 0.82f, 0.68f), 0.5f);
        matPagdi = MakeFlat("Pagdi", new Color(0.85f, 0.45f, 0.10f), 0.4f);
        matPants = MakeFlat("Pants", new Color(0.18f, 0.16f, 0.14f), 0.4f);
        matEye = MakeEmissive("MonsterEyes", new Color(0.9f, 0.85f, 0.6f), new Color(1.4f, 1.1f, 0.35f));
        matLampGlass = MakeEmissive("LampGlass", new Color(1f, 0.85f, 0.55f), new Color(1.3f, 0.8f, 0.3f));
        // OVERNIGHT R1: lamp iron — dark grey-brown, not near-black.
        matLampPole = MakeFlat("LampPole", new Color(0.30f, 0.27f, 0.23f), 0.35f);
        // PHONE-VIDEO 2026-11-09: matMudFlat (OVERNIGHT R3, texture-less
        // flat mud) is REMOVED — it read as pale grey floating plates on
        // the phone and in CI. The wet lane is matMudWet (below).
        matShadowBlob = MakeTransparent("ShadowBlob", new Color(0f, 0f, 0f, 0.35f));

        // Phase 4: Poly Haven CC0 1K textures — brick (temple), thatch
        // (temple roof), dry mud (dirt paths), cobble (chowk paving).
        // LoadTex warns and returns null if a texture is missing, so a
        // missing texture leaves a flat colour instead of killing the build.
        // Cheap-wins 2026-11-07: each material now also gets its matching
        // normal / metallic-smoothness / AO map (same tiling, exact match
        // — the maps belong to these very diffuse textures).
        matBrick = MakeMat("Brick", LoadTex("brick_4_diff_1k"), Color.white, 0.1f, new Vector2(2f, 1f),
            LoadTex("brick_4_nor_gl_1k"), LoadTex("brick_4_metal_smooth_1k"), LoadTex("brick_4_ao_1k"));
        matThatch = MakeMat("Thatch", LoadTex("thatch_roof_angled_diff_1k"), new Color(0.9f, 0.85f, 0.7f), 0.05f, new Vector2(2f, 2f),
            LoadTex("thatch_roof_angled_nor_gl_1k"), LoadTex("thatch_roof_angled_metal_smooth_1k"), LoadTex("thatch_roof_angled_ao_1k"));
        // Phase 2: mud tiling 2 -> 3 (dirt-path boxes are ~3 m wide, so
        // 3 repeats = ~1 m per tile, matching the ground's 2.5 m tiles);
        // cobble 4 -> 6 (9 m chowk disc, 1.5 m per tile) + a darker tint
        // so the stones read instead of washing out to flat beige.
        matMudDry = MakeMat("MudDry", LoadTex("brown_mud_dry_diff_1k"), new Color(0.85f, 0.78f, 0.68f), 0.05f, new Vector2(3f, 3f),
            LoadTex("brown_mud_dry_nor_gl_1k"), LoadTex("brown_mud_dry_metal_smooth_1k"), LoadTex("brown_mud_dry_ao_1k"));
        // PHONE-VIDEO 2026-11-09: matMudWet is created HERE, after
        // matMudDry exists (see the note above — the old spot never ran).
        // Wet = darkened mud (worn wet earth, darker + shinier than dry
        // ground) but TEXTURED: same PBR maps, tint 0.55/0.50/0.45. The
        // old 0.42 tint times the mid-brown texture read as near-black;
        // 0.55 keeps it a readable dark wet mud.
        matMudWet = CloneTiledMaterial(matMudDry, 3f);
        if (matMudWet != null) matMudWet.color = new Color(0.55f, 0.50f, 0.45f);
        matCobble = MakeMat("Cobble", LoadTex("cobblestone_floor_04_diff_1k"), new Color(0.72f, 0.71f, 0.68f), 0.1f, new Vector2(6f, 6f),
            LoadTex("cobblestone_floor_04_nor_gl_1k"), LoadTex("cobblestone_floor_04_metal_smooth_1k"), LoadTex("cobblestone_floor_04_ao_1k"));
        // Ground variation: leaf litter + withered grass patches scattered
        // over the village ground (real photo textures, not flat colour).
        matLeaves = MakeMat("Leaves", LoadTex("brown_mud_leaves_01_diff_1k"), Color.white, 0.05f, new Vector2(1f, 1f),
            LoadTex("brown_mud_leaves_01_nor_gl_1k"), LoadTex("brown_mud_leaves_01_metal_smooth_1k"), LoadTex("brown_mud_leaves_01_ao_1k"));
        matWitheredGrass = MakeMat("WitheredGrass", LoadTex("withered_grass_diff_1k"), Color.white, 0.05f, new Vector2(1f, 1f),
            LoadTex("withered_grass_nor_gl_1k"), LoadTex("withered_grass_metal_smooth_1k"), LoadTex("withered_grass_ao_1k"));
    }

    // Transparent flat material (ground shadow blobs, dirt patches).
    private Material MakeTransparent(string name, Color color)
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for " + name);
            return null;
        }
        Material m = new Material(s);
        m.name = name;
        m.color = color;
        m.SetFloat("_Mode", 3f);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_ALPHABLEND_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        // URP Lit transparency (ignored by Standard): surface = Transparent, blend = Alpha.
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Glossiness", 0f);
        m.SetFloat("_Smoothness", 0f);
        return m;
    }

    // PILOT: real standing water — transparent, pale sky-blue over the mud
    // (alpha 0.5), smoothness 1.0 so the sun/lamp glints on it, with a fine
    // normal map for ripple sparkle. The old opaque dark discs reflected
    // nothing (no reflection probe in the scene) and read as black ovals.
    private Material MakeWaterMaterial()
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for WaterPuddle");
            return null;
        }
        Material m = new Material(s);
        m.name = "WaterPuddle";
        // OVERNIGHT R1b: the R1 CI shots cannot identify any puddle as
        // water — the discs are too small and too pale to read against
        // the lane. Bigger (0.9–1.4 m), darker and more opaque so they
        // read as distinct dark standing-water patches on the lane even
        // without a visible probe reflection.
        m.color = new Color(0.12f, 0.17f, 0.25f, 0.7f);
        m.SetFloat("_Mode", 3f);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_ALPHABLEND_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
        m.SetFloat("_Metallic", 0.35f);
        m.SetFloat("_Glossiness", 1f);
        m.SetFloat("_Smoothness", 1f);
        Texture2D ripple = LoadTex("brown_mud_dry_nor_gl_1k");
        if (ripple != null)
        {
            m.SetTexture("_BumpMap", ripple);
            m.SetFloat("_BumpScale", 0.3f);
            m.EnableKeyword("_NORMALMAP");
        }
        return m;
    }

    // ------------------------------------------------------------------
    // Primitive helpers
    // ------------------------------------------------------------------
    private GameObject Box(string name, Vector3 pos, Vector3 size, Material mat, Transform parent)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent != null ? parent : villageRoot, false);
        go.transform.position = pos;
        go.transform.localScale = size;
        if (mat != null)
        {
            go.GetComponent<Renderer>().material = mat;
        }
        return go;
    }

    private GameObject Cylinder(string name, Vector3 pos, Vector3 scale, Material mat, Transform parent)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        go.transform.SetParent(parent != null ? parent : villageRoot, false);
        go.transform.position = pos;
        go.transform.localScale = scale;
        if (mat != null)
        {
            go.GetComponent<Renderer>().material = mat;
        }
        return go;
    }

    // VILLAGE EXPANSION (DESIGN.md §8.1/§8.2): shared-material primitives.
    // Box()/Cylinder() assign renderer.material (a per-primitive fork —
    // Audit A), so the expansion never uses them: these build the same
    // primitive but assign sharedMaterial (no fork, instancing intact),
    // destroy the dead Unity physics collider (movement uses
    // VillageColliders, never Physics), and mark the object static for
    // static batching. Batchable primitives ONLY — never call these for
    // anything under House_Player (Round 11 ceiling fix) or for houses.
    private GameObject BoxShared(string name, Vector3 pos, Vector3 size, Material mat, Transform parent)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent != null ? parent : villageRoot, false);
        go.transform.position = pos;
        go.transform.localScale = size;
        Renderer r = go.GetComponent<Renderer>();
        if (r != null && mat != null) r.sharedMaterial = mat;
        Object.Destroy(go.GetComponent<Collider>());
        go.isStatic = true;
        return go;
    }

    private GameObject CylinderShared(string name, Vector3 pos, Vector3 scale, Material mat, Transform parent)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        go.transform.SetParent(parent != null ? parent : villageRoot, false);
        go.transform.position = pos;
        go.transform.localScale = scale;
        Renderer r = go.GetComponent<Renderer>();
        if (r != null && mat != null) r.sharedMaterial = mat;
        Object.Destroy(go.GetComponent<Collider>());
        go.isStatic = true;
        return go;
    }

    // OVERNIGHT R1: flat ground disc — a flattened cylinder (~20 sides).
    // Replaces Box for ground patches / lanes / grass: a box has 4 hard
    // straight edges and reads as a raised rectangular tile from above
    // (audit 1.3, pilot round 2). A disc with an elliptical scale and a
    // random yaw reads as an irregular worn patch. Same scale semantics
    // as Cylinder (x/z = diameters, y = thickness).
    // NOTE (PHONE-VIDEO 2026-11-09): Disc() is kept for non-ground uses
    // only — ground patches must NEVER use it: the cylinder rim reads
    // as a floating plate (frames 9s/22s/37s).
    // ROUND 3 (2026-11-09): ground patches are GONE entirely — even the
    // rim-less FlatPatch fans read as ovals (CI shot-07/shot-10). Ground
    // variation lives in the ground plane's own texture now, so Disc()
    // currently has NO ground callers at all.
    private GameObject Disc(string name, Vector3 pos, Vector3 scale, Material mat, Transform parent)
    {
        return Cylinder(name, pos, scale, mat, parent);
    }

    private GameObject Sphere(string name, Vector3 pos, Vector3 scale, Material mat, Transform parent)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = name;
        go.transform.SetParent(parent != null ? parent : villageRoot, false);
        go.transform.position = pos;
        go.transform.localScale = scale;
        if (mat != null)
        {
            go.GetComponent<Renderer>().material = mat;
        }
        return go;
    }

    private void Block(Vector3 center, Vector3 size)
    {
        VillageColliders.Register(new Bounds(center, size));
    }

    private Texture2D MakeRadialGlowTexture()
    {
        int s = 128;
        Texture2D t = new Texture2D(s, s, TextureFormat.RGBA32, false);
        for (int y = 0; y < s; y++)
        {
            for (int x = 0; x < s; x++)
            {
                float dx = (x - s / 2f) / (s / 2f);
                float dy = (y - s / 2f) / (s / 2f);
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - d);
                a = a * a;
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        t.Apply();
        return t;
    }

    // Glow quad using the Standard shader in transparent mode (the
    // Unlit/Transparent shader is not guaranteed in the build either).
    // Cosmetic only: on any failure the glow is skipped, never fatal.
    // doubleSided: render both faces (the MoonGlow halo must read from
    // the south too — its quad winding culls it from that side).
    // fogImmune: disable the real URP fog keywords on the quad's
    // material (see BuildMoon — the old "_Fog" tweak was a no-op).
    private GameObject MakeGlowQuad(string name, Vector3 pos, float size, Color color,
        bool doubleSided = false, bool fogImmune = false)
    {
        try
        {
            Shader s = GetStandardShader();
            if (s == null)
            {
                Debug.LogWarning("[Village] Glow quad skipped (no Standard shader): " + name);
                return null;
            }
            GameObject go = new GameObject(name);
            go.transform.SetParent(villageRoot, false);
            go.transform.position = pos;
            go.transform.localScale = new Vector3(size, size, size);
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            MeshFilter f = go.AddComponent<MeshFilter>();
            f.mesh = BuildQuadMesh();
            Material m = new Material(s);
            m.mainTexture = MakeRadialGlowTexture();
            m.color = color;
            m.SetFloat("_Mode", 3f);
            // Fix pass: URP/Lit ignores the legacy _Mode float — the
            // surface type must be set explicitly, or the glow renders
            // as an OPAQUE quad (a solid rectangle in the sky).
            m.SetFloat("_Surface", 1f); // 1 = Transparent
            m.SetFloat("_Blend", 0f);   // 0 = Alpha
            m.SetFloat("_AlphaClip", 0f);
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0);
            m.DisableKeyword("_ALPHATEST_ON");
            m.EnableKeyword("_ALPHABLEND_ON");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            // Phase 4 fixup: set the base colour explicitly too — m.color
            // maps to "_Color", which URP Lit does not define, so the
            // glow colour must also be written to "_BaseColor".
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (doubleSided) m.SetFloat("_Cull", 0f);
            if (fogImmune)
            {
                m.DisableKeyword("FOG_LINEAR");
                m.DisableKeyword("FOG_EXP");
                m.DisableKeyword("FOG_EXP2");
            }
            m.renderQueue = 3000;
            r.material = m;
            return go;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Glow quad failed: " + name + " — " + e.Message);
            return null;
        }
    }

    private Mesh BuildQuadMesh()
    {
        Mesh m = new Mesh();
        m.vertices = new Vector3[]
        {
            new Vector3(-0.5f, -0.5f, 0f),
            new Vector3(0.5f, -0.5f, 0f),
            new Vector3(0.5f, 0.5f, 0f),
            new Vector3(-0.5f, 0.5f, 0f)
        };
        m.uv = new Vector2[]
        {
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(1f, 1f),
            new Vector2(0f, 1f)
        };
        // NOTE (Phase 4 fixup 2026-12-04): winding flipped to +Z (was
        // -Z). Every glow quad is billboarded toward the camera with
        // LookAt, which points the quad's +Z at the camera — so a -Z
        // front face showed the camera the BACK face and was culled
        // (the MoonGlow halo never rendered, even with _Cull 0). The
        // old note's "flip made the moon disc DARK" predates the
        // Phase 4 disc fix (closer disc + emission 2.5 beats the fog);
        // CI night2 + the new moon-halo test prove the disc stays
        // bright with the flip in.
        m.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateNormals();
        return m;
    }

    // Crossed-plane wheat plant (fix pass 2026-11-08): two quads at
    // 90 degrees (X-shape) so the plant reads from every angle. The
    // wheat_plant texture is an RGBA cutout (stalk + grain head).
    private Mesh cropPlantMesh;
    private Material cropPlantMat;

    private Material MakeCropPlantMaterial()
    {
        Texture2D tex = Tex("wheat_plant");
        if (tex == null) return null;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) lit = GetStandardShader();
        if (lit == null) return null;
        Material m = new Material(lit);
        m.name = "CropWheat";
        m.mainTexture = tex;
        m.color = Color.white;
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Smoothness", 0.4f);
        // Alpha cutout (opaque surface + clip): the texture's alpha
        // channel cuts the quad to the plant silhouette.
        m.SetFloat("_Surface", 0f);
        m.SetFloat("_AlphaClip", 1f);
        m.SetFloat("_Cutoff", 0.4f);
        m.EnableKeyword("_ALPHATEST_ON");
        // Double-sided so the X reads from every angle.
        m.SetInt("_Cull", 0);
        m.renderQueue = 2450;
        return m;
    }

    private Mesh BuildCropPlantMesh()
    {
        Mesh m = new Mesh();
        m.name = "CropPlantX";
        float w = 0.35f, h = 0.9f;
        m.vertices = new Vector3[]
        {
            new Vector3(-w, 0f, 0f), new Vector3(w, 0f, 0f),
            new Vector3(w, h, 0f), new Vector3(-w, h, 0f),
            new Vector3(0f, 0f, -w), new Vector3(0f, 0f, w),
            new Vector3(0f, h, w), new Vector3(0f, h, -w)
        };
        m.uv = new Vector2[]
        {
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 1f), new Vector2(0f, 1f),
            new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 1f), new Vector2(0f, 1f)
        };
        m.triangles = new int[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };
        m.RecalculateNormals();
        return m;
    }

    // ------------------------------------------------------------------
    // Ground + player figure
    // ------------------------------------------------------------------
    private void BuildGround()
    {
        GameObject ground = GameObject.Find("Ground");
        Renderer groundRenderer = (ground != null) ? ground.GetComponent<Renderer>() : null;

        // ROUND 3 (PHONE-VIDEO 2026-11-09) — NO ground patch objects at
        // all. Round 1 replaced the grey cylinder discs with textured
        // flat fans (FlatPatch) and the parent STILL sees big flat ovals
        // in CI shot-07/shot-10: the 9 m cobble disc (hard curved rim,
        // uniform grey-beige), the dark-brown DirtPath / GroundPatch
        // ovals (bottom-centre + bottom-right), the grey disc by the
        // well. A perfect 24-segment circle with a hard 1-texel rim
        // reads as an oval at ANY height above the ground — re-tinting
        // or shrinking it cannot fix the shape. So every patch object
        // is DELETED (DirtPath, DirtPathEW, ChowkCobble, GrassPatch,
        // GroundPatch) and the WetSheen boxes go too (hard-edged
        // translucent strips). ALL ground variation now lives IN the
        // ground plane's own texture: BuildGroundMacroTexture() bakes
        // the wet lanes, the cobbled chowk and the leaf / withered-grass
        // blotches into one 1024 canvas with smoothstep-feathered
        // edges, tiled 7x7 over the plane — the village sits inside a
        // single tile, so nothing repeats or seams where the camera
        // looks. If generation fails for any reason the plain 200x PBR
        // mud stays (still no ovals).
        // (The macro texture is baked into matGround BEFORE it is handed
        // to the renderer: Renderer.material copies on access, so mutating
        // matGround after the hand-off would not reach the ground.)
        if (groundRenderer != null && matGround != null)
        {
            try
            {
                Texture2D macro = BuildGroundMacroTexture(groundRenderer);
                if (macro != null)
                {
                    matGround.mainTexture = macro;
                    matGround.mainTextureScale = new Vector2(7f, 7f);
                    Debug.Log("[Village] Ground macro texture applied (7x7, wet lanes + chowk + blotches baked in)");
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Village] Ground macro texture failed, keeping plain PBR mud — " + e.Message);
            }
            groundRenderer.material = matGround;
        }

        // PUDDLES — REMOVED (OVERNIGHT R3). Three rounds of transparent
        // water discs (pilot + R1 clusters + R1b bigger/darker) never read
        // as water in either renderer: dark stain ovals in the CI render,
        // pale/white ovals in the emulator — in both cases they read as
        // bugs, not standing water, even with the reflection probe in the
        // scene. The wet look now lives in the ground macro texture above
        // (darkened wet-lane bands baked into the plane, not objects).
        // MakeWaterMaterial() is kept unused for a future real-water pass.
    }

    // ROUND 3 (2026-11-09): bake ALL ground variation into the ground
    // plane's own albedo texture — wet lanes, cobbled chowk, leaf litter
    // and withered-grass blotches — so no patch object exists to read as
    // an oval. Returns null (caller keeps the plain PBR mud) if any
    // source texture is missing or not CPU-readable.
    // Layout: the canvas is ONE material tile; the material tiles 7x7
    // over the ~500 m plane (odd count, so the village centre falls
    // INSIDE a tile, never on a seam). One tile is ~71 m, so the whole
    // village (r ~20 m) sits in the middle of the canvas and the pattern
    // only repeats ~70 m out, past the camera's view. The mud photo is
    // sampled 28x across the canvas (2.5 m/tile, its real scale); lane /
    // chowk / blotch edges are smoothstep-feathered, never hard. The
    // world<->canvas mapping is derived from the ground renderer's
    // world bounds, not from assumed numbers. Cost: ~1M bilinear
    // samples, once, at build time; the CPU copy is freed after Apply.
    // The PBR normal / metal-smooth / AO maps stay at their 200x tiling
    // (2.5 m/tile, the mud's real scale) — fine grain over the macro
    // albedo, no re-tiling needed.
    private Texture2D BuildGroundMacroTexture(Renderer groundRenderer)
    {
        Texture2D mud = LoadTex("brown_mud_dry_diff_1k");
        if (mud == null || !mud.isReadable)
        {
            Debug.LogWarning("[Village] Ground macro texture skipped — mud texture missing/unreadable");
            return null;
        }
        Texture2D leaves = LoadTex("brown_mud_leaves_01_diff_1k");
        Texture2D grass = LoadTex("withered_grass_diff_1k");
        Texture2D cobble = LoadTex("cobblestone_floor_04_diff_1k");
        if (leaves != null && !leaves.isReadable) leaves = null;
        if (grass != null && !grass.isReadable) grass = null;
        if (cobble != null && !cobble.isReadable) cobble = null;

        Bounds b = groundRenderer.bounds;
        if (b.size.x < 300f || b.size.z < 300f)
        {
            Debug.LogWarning("[Village] Ground macro texture skipped — ground plane too small (" + b.size.x + "x" + b.size.z + ")");
            return null;
        }
        const int S = 1024;
        const float Tiling = 7f;
        // ROUND 5b: MudRepeats 28 -> 16. At 28 the 1024px canvas holds
        // 36 px per 2.5 m mud repeat, so the ground blurs into a smudge
        // at close range (ground-closeup.png). At 16 each repeat is
        // 64 px / ~4.4 m — same bake cost, visibly sharper mud.
        const float MudRepeats = 16f;
        float tileU = Mathf.Floor(Tiling * 0.5f); // central tile index (3 of 0..6)
        float minX = b.min.x, sizeX = b.size.x, minZ = b.min.z, sizeZ = b.size.z;

        Color[] px = new Color[S * S];
        // (1) Base: mud photo, wrapped, 28 repeats per tile.
        for (int py = 0; py < S; py++)
        {
            float v = (py + 0.5f) / S * MudRepeats;
            for (int pxx = 0; pxx < S; pxx++)
            {
                float u = (pxx + 0.5f) / S * MudRepeats;
                px[py * S + pxx] = SampleWrapped(mud, u, v);
            }
        }
        // (2) Wet lanes — darker wet mud with its own grain (mud sampled
        // at an offset, tinted like the old matMudWet 0.55/0.50/0.45).
        // NS lane: |x| <= 1.3 m full, feathered to 2.2 m; z -12..12.
        // EW lane: |z - 7| <= 1.3 m full, feathered to 2.2 m; x -10..10.
        StampWetLane(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, true);
        StampWetLane(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, false);
        // VILLAGE EXPANSION (DESIGN.md §2.2): lanes B/C/D as polylines
        // (same 1.3/2.2 m wet-mud profile). Lane A is the NS lane above,
        // extended to the gate (z1 20.9 in StampWetLane) — it is NOT
        // re-stamped here as a polyline (double-stamping would darken it).
        // Lane B2 is stamped ONLY if House_13 builds (same gate as the house).
        StampWetLanePolyline(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, VillageLayoutData.LaneB);
        StampWetLanePolyline(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, VillageLayoutData.LaneC);
        StampWetLanePolyline(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, VillageLayoutData.LaneD);
        if (VillageLayoutData.House13Builds)
            StampWetLanePolyline(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, VillageLayoutData.LaneB2);
        // (3) Cobbled chowk — cobble photo, stones ~0.5 m (sampled at
        // 1.5 m/tile like the old 6x chowk material), full inside r 3.6 m,
        // feathered to r 4.5 m. Painted AFTER the lanes, so paving wins
        // where they cross at the centre.
        if (cobble != null) StampChowk(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, cobble);
        // (4) Leaf litter / withered-grass blotches at the old patch
        // spots (same positions the GroundPatch discs used) + the grass
        // tufts by the field edge — soft ellipses, never circles with a
        // hard rim: full strength inside 65% of the radius, feathered
        // out to the rim.
        StampBlotches(px, S, minX, sizeX, minZ, sizeZ, Tiling, tileU, mud, leaves, grass);
        // (5) VILLAGE GRAPHICS ROUND (2026-12-04): fine grain — the macro
        // canvas at 16 mud repeats still reads flat brown in the ground
        // close-up (one mud tile every ~4.4 m, no per-texel variation).
        // A deterministic +/-3.5% brightness hash over the whole canvas
        // breaks the flat read at close range without a new texture or a
        // new material. Build-time only (once, ~1M px); zero runtime cost.
        for (int i = 0; i < px.Length; i++)
        {
            uint gx = (uint)(i % S), gy = (uint)(i / S);
            uint h = gx * 374761393u + gy * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            float n = ((h ^ (h >> 16)) % 1000) / 1000f - 0.5f; // -0.5..0.5
            float f = 1f + n * 0.07f;
            px[i] = new Color(px[i].r * f, px[i].g * f, px[i].b * f, 1f);
        }

        Texture2D tex = new Texture2D(S, S, TextureFormat.RGBA32, true, false);
        tex.name = "GroundMacroMud";
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.anisoLevel = 8; // ROUND 5b: 4 -> 8, sharper mud at grazing angles (the close-up camera).
        tex.SetPixels(px);
        tex.Apply(true, true);
        return tex;
    }

    // Smoothstep between two edges (0 below a, 1 above b).
    private static float Smooth01(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // Bilinear sample with manual repeat-wrap (GetPixelBilinear alone
    // is not relied on to wrap).
    private static Color SampleWrapped(Texture2D t, float u, float v)
    {
        return t.GetPixelBilinear(Mathf.Repeat(u, 1f), Mathf.Repeat(v, 1f));
    }

    // World coordinate -> canvas pixel (canvas = the central material tile).
    private static float WorldToCanvas(float world, float min, float size, float tiling, float tileU, int s)
    {
        return ((world - min) / size * tiling - tileU) * s;
    }

    // Canvas pixel -> world coordinate.
    private static float CanvasToWorld(float p, float min, float size, float tiling, float tileU, int s)
    {
        return min + ((tileU + p / s) / tiling) * size;
    }

    // One wet-lane band baked into the canvas. northSouth: the main lane
    // along x = 0; otherwise the east-west lane along z = 7.
    private void StampWetLane(Color[] px, int s, float minX, float sizeX, float minZ, float sizeZ,
        float tiling, float tileU, Texture2D mud, bool northSouth)
    {
        float x0 = northSouth ? -2.2f : -10.9f;
        float x1 = northSouth ? 2.2f : 10.9f;
        float z0 = northSouth ? -12.9f : 4.8f;
        // VILLAGE EXPANSION (DESIGN.md §2.2): Lane A extends the NS lane to
        // the gate (z 20.5). The south end still fades at -12..-12.9, so
        // the fade is asymmetric now (see maskZ below) — a symmetric
        // extension would have painted a lane south through the temple
        // courtyard to z -20.9.
        float z1 = northSouth ? 20.9f : 9.2f;
        int px0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(x0, minX, sizeX, tiling, tileU, s)));
        int px1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(x1, minX, sizeX, tiling, tileU, s)));
        int py0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(z0, minZ, sizeZ, tiling, tileU, s)));
        int py1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(z1, minZ, sizeZ, tiling, tileU, s)));
        for (int py = py0; py <= py1; py++)
        {
            float wz = CanvasToWorld(py + 0.5f, minZ, sizeZ, tiling, tileU, s);
            float maskZ = northSouth
                ? (wz >= 0f ? 1f - Smooth01(20f, 20.9f, wz) : 1f - Smooth01(12f, 12.9f, -wz))
                : 1f - Smooth01(1.3f, 2.2f, Mathf.Abs(wz - 7f));
            if (maskZ <= 0f) continue;
            for (int pxx = px0; pxx <= px1; pxx++)
            {
                float wx = CanvasToWorld(pxx + 0.5f, minX, sizeX, tiling, tileU, s);
                float maskX = northSouth
                    ? 1f - Smooth01(1.3f, 2.2f, Mathf.Abs(wx))
                    : 1f - Smooth01(10f, 10.9f, Mathf.Abs(wx));
                float mask = maskX * maskZ;
                if (mask <= 0f) continue;
                Color wet = SampleWrapped(mud, (pxx + 0.5f) / s * 16f + 0.37f, (py + 0.5f) / s * 16f + 0.61f);
                // ROUND 5b: the old 0.55/0.50/0.45 tint read as near-black
                // in the close-up (the lane is most of that shot). Lighter
                // wet mud: 0.68/0.63/0.58 — still clearly darker than dry.
                wet = new Color(wet.r * 0.68f, wet.g * 0.63f, wet.b * 0.58f, 1f);
                int idx = py * s + pxx;
                px[idx] = Color.Lerp(px[idx], wet, mask * 0.85f);
            }
        }
    }

    // VILLAGE EXPANSION (DESIGN.md §2.2): one wet-lane band along an
    // arbitrary polyline (Lanes B/C/D, +B2). Same profile as StampWetLane
    // (1.3 m full / 2.2 m feather, 0.68/0.63/0.58 wet-mud tint, 0.85
    // blend), sampled per pixel by distance to the polyline, with a
    // 0.9 m fade at both ends so no lane ends blunt. Build-time only.
    private void StampWetLanePolyline(Color[] px, int s, float minX, float sizeX, float minZ, float sizeZ,
        float tiling, float tileU, Texture2D mud, Vector3[] waypoints)
    {
        if (waypoints == null || waypoints.Length < 2 || mud == null) return;
        float minWx = float.MaxValue, maxWx = float.MinValue;
        float minWz = float.MaxValue, maxWz = float.MinValue;
        float total = 0f;
        for (int i = 0; i < waypoints.Length; i++)
        {
            minWx = Mathf.Min(minWx, waypoints[i].x); maxWx = Mathf.Max(maxWx, waypoints[i].x);
            minWz = Mathf.Min(minWz, waypoints[i].z); maxWz = Mathf.Max(maxWz, waypoints[i].z);
            if (i + 1 < waypoints.Length)
                total += Vector2.Distance(new Vector2(waypoints[i].x, waypoints[i].z),
                    new Vector2(waypoints[i + 1].x, waypoints[i + 1].z));
        }
        const float pad = 2.5f;
        int px0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(minWx - pad, minX, sizeX, tiling, tileU, s)));
        int px1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(maxWx + pad, minX, sizeX, tiling, tileU, s)));
        int py0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(minWz - pad, minZ, sizeZ, tiling, tileU, s)));
        int py1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(maxWz + pad, minZ, sizeZ, tiling, tileU, s)));
        for (int py = py0; py <= py1; py++)
        {
            float wz = CanvasToWorld(py + 0.5f, minZ, sizeZ, tiling, tileU, s);
            for (int pxx = px0; pxx <= px1; pxx++)
            {
                float wx = CanvasToWorld(pxx + 0.5f, minX, sizeX, tiling, tileU, s);
                float dist, along;
                DistToPolyline(wx, wz, waypoints, out dist, out along);
                if (dist >= 2.2f) continue;
                float mask = 1f - Smooth01(1.3f, 2.2f, dist);
                mask *= Smooth01(0f, 0.9f, Mathf.Min(along, total - along));
                if (mask <= 0f) continue;
                Color wet = SampleWrapped(mud, (pxx + 0.5f) / s * 16f + 0.37f, (py + 0.5f) / s * 16f + 0.61f);
                wet = new Color(wet.r * 0.68f, wet.g * 0.63f, wet.b * 0.58f, 1f);
                int idx = py * s + pxx;
                px[idx] = Color.Lerp(px[idx], wet, mask * 0.85f);
            }
        }
    }

    // Distance from a 2D point to a polyline + along-track distance of the
    // closest point (for the end fades in StampWetLanePolyline).
    private static void DistToPolyline(float px, float pz, Vector3[] pts, out float dist, out float along)
    {
        dist = float.MaxValue;
        along = 0f;
        float acc = 0f;
        for (int i = 0; i + 1 < pts.Length; i++)
        {
            float ax = pts[i].x, az = pts[i].z, bx = pts[i + 1].x, bz = pts[i + 1].z;
            float vx = bx - ax, vz = bz - az;
            float len2 = vx * vx + vz * vz;
            float len = Mathf.Sqrt(len2);
            float t = len2 <= 0f ? 0f : Mathf.Clamp01(((px - ax) * vx + (pz - az) * vz) / len2);
            float cx = ax + t * vx, cz = az + t * vz;
            float d = Mathf.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
            if (d < dist) { dist = d; along = acc + t * len; }
            acc += len;
        }
    }

    // Cobbled chowk disc baked into the canvas (feathered rim, no edge).
    private void StampChowk(Color[] px, int s, float minX, float sizeX, float minZ, float sizeZ,
        float tiling, float tileU, Texture2D cobble)
    {
        int px0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(-4.6f, minX, sizeX, tiling, tileU, s)));
        int px1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(4.6f, minX, sizeX, tiling, tileU, s)));
        int py0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(-4.6f, minZ, sizeZ, tiling, tileU, s)));
        int py1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(4.6f, minZ, sizeZ, tiling, tileU, s)));
        for (int py = py0; py <= py1; py++)
        {
            float wz = CanvasToWorld(py + 0.5f, minZ, sizeZ, tiling, tileU, s);
            for (int pxx = px0; pxx <= px1; pxx++)
            {
                float wx = CanvasToWorld(pxx + 0.5f, minX, sizeX, tiling, tileU, s);
                float r = Mathf.Sqrt(wx * wx + wz * wz);
                if (r >= 4.5f) continue;
                float mask = 1f - Smooth01(3.6f, 4.5f, r);
                Color c = SampleWrapped(cobble, wx / 1.5f, wz / 1.5f);
                c = new Color(c.r * 0.72f, c.g * 0.71f, c.b * 0.68f, 1f);
                int idx = py * s + pxx;
                px[idx] = Color.Lerp(px[idx], c, mask * 0.9f);
            }
        }
    }

    // Leaf litter / withered-grass blotches at the old GroundPatch spots
    // plus the grass tufts by the field edge (same positions/sizes the
    // deleted discs used — the variation stays, the shape goes).
    private void StampBlotches(Color[] px, int s, float minX, float sizeX, float minZ, float sizeZ,
        float tiling, float tileU, Texture2D mud, Texture2D leaves, Texture2D grass)
    {
        Vector3[] spots = new Vector3[]
        {
            new Vector3(-12f, 0f, -6f), new Vector3(12f, 0f, -10f),
            new Vector3(-14f, 0f, 4f), new Vector3(14f, 0f, 6f),
            new Vector3(-6f, 0f, -14f), new Vector3(8f, 0f, 14f),
            new Vector3(-10f, 0f, 12f), new Vector3(16f, 0f, -6f),
            new Vector3(-16f, 0f, -10f), new Vector3(10f, 0f, -14f),
            new Vector3(-4f, 0f, 16f), new Vector3(18f, 0f, 10f),
            new Vector3(-8f, 0f, -12f), new Vector3(8f, 0f, -12f),
            new Vector3(-15f, 0f, -4f), new Vector3(15f, 0f, 4f),
            new Vector3(-10f, 0f, 18f), new Vector3(4f, 0f, 18f),
            new Vector3(14f, 0f, 16f), new Vector3(18f, 0f, -12f),
            new Vector3(-18f, 0f, 8f), new Vector3(6f, 0f, -8f),
            new Vector3(-4f, 0f, 12f), new Vector3(4f, 0f, 12f),
            new Vector3(-10f, 0f, 14f), new Vector3(10f, 0f, 14f),
            new Vector3(-14f, 0f, -2f), new Vector3(14f, 0f, -2f),
            new Vector3(-8f, 0f, -14f), new Vector3(8f, 0f, -14f),
            new Vector3(12f, 0f, 10f), new Vector3(-12f, 0f, 10f),
            new Vector3(2f, 0f, 18f), new Vector3(18f, 0f, -4f),
        };
        for (int i = 0; i < spots.Length; i++)
        {
            Texture2D src = (i % 3 == 0) ? leaves : (i % 3 == 1) ? grass : mud;
            Color tint = (i % 3 == 2) ? new Color(0.8f, 0.8f, 0.8f, 1f) : Color.white;
            if (src == null) { src = mud; tint = new Color(0.8f, 0.8f, 0.8f, 1f); }
            float r = (1.8f + (i % 4) * 0.33f) * 0.5f;
            float rz = r * (0.8f + (i % 3) * 0.15f);
            StampBlotch(px, s, minX, sizeX, minZ, sizeZ, tiling, tileU, src, tint,
                spots[i].x, spots[i].z, r, rz, 0.65f);
        }
        // Grass tufts by the field edge (old GrassPatch positions).
        for (int i = 0; i < 16; i++)
        {
            float x = 4f + (i % 8) * 1.4f;
            float z = 12.5f + (i / 8) * 1.2f + ((i % 3) * 0.4f);
            float pw = 1.1f + (i % 3) * 0.3f;
            float pl = 0.9f + (i % 2) * 0.4f;
            Texture2D src = (grass != null) ? grass : mud;
            Color tint = (grass != null) ? Color.white : new Color(0.8f, 0.8f, 0.8f, 1f);
            StampBlotch(px, s, minX, sizeX, minZ, sizeZ, tiling, tileU, src, tint,
                x, z, pw * 0.5f, pl * 0.5f, 0.65f);
        }
    }

    // One soft elliptical blotch: full strength inside 65% of the
    // radius, feathered out to the rim — no hard edge, no circle outline.
    private void StampBlotch(Color[] px, int s, float minX, float sizeX, float minZ, float sizeZ,
        float tiling, float tileU, Texture2D src, Color tint, float cx, float cz, float rx, float rz, float strength)
    {
        int px0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(cx - rx, minX, sizeX, tiling, tileU, s)));
        int px1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(cx + rx, minX, sizeX, tiling, tileU, s)));
        int py0 = Mathf.Max(0, Mathf.FloorToInt(WorldToCanvas(cz - rz, minZ, sizeZ, tiling, tileU, s)));
        int py1 = Mathf.Min(s - 1, Mathf.CeilToInt(WorldToCanvas(cz + rz, minZ, sizeZ, tiling, tileU, s)));
        for (int py = py0; py <= py1; py++)
        {
            float wz = CanvasToWorld(py + 0.5f, minZ, sizeZ, tiling, tileU, s);
            for (int pxx = px0; pxx <= px1; pxx++)
            {
                float wx = CanvasToWorld(pxx + 0.5f, minX, sizeX, tiling, tileU, s);
                float ex = (wx - cx) / rx;
                float ez = (wz - cz) / rz;
                float d = Mathf.Sqrt(ex * ex + ez * ez);
                if (d >= 1f) continue;
                float mask = 1f - Smooth01(0.65f, 1f, d);
                Color c = SampleWrapped(src, wx / 2.5f, wz / 2.5f);
                c = new Color(c.r * tint.r, c.g * tint.g, c.b * tint.b, 1f);
                int idx = py * s + pxx;
                px[idx] = Color.Lerp(px[idx], c, mask * strength);
            }
        }
    }

    // Phase 2: clone a ground material with its texture tiling scaled to
    // the patch it covers, so a photo texture keeps the same texel density
    // on a 2 m patch as on the 500 m ground plane. All four PBR map scales
    // are set together — setting only the albedo scale would leave the
    // normal/AO maps stretched differently and the patch would shade wrong.
    // ROUND 3 (2026-11-09): retained unused — the ground patches it served
    // are deleted; ground variation is baked into the plane's texture now.
    private static Material CloneTiledMaterial(Material src, float tiling)
    {
        if (src == null) return null;
        Material m = new Material(src);
        m.mainTextureScale = new Vector2(tiling, tiling);
        string[] maps = new string[] { "_BaseMap", "_BumpMap", "_MetallicGlossMap", "_OcclusionMap" };
        foreach (string map in maps)
        {
            if (m.HasProperty(map)) m.SetTextureScale(map, new Vector2(tiling, tiling));
        }
        return m;
    }

    // Stray-object cleanup (runs after all models load):
    //  - leaf meshes detached at ground level (e.g. one big leaf lying on
    //    the dirt path in the 18:50 screenshots). A real canopy leaf never
    //    sits below ~1 m, so leaf-named renderers whose bounds centre is
    //    near the ground are disabled.
    //  - the temple's flat untextured 7x7 m base plate (Object_4): it reads
    //    as a white slab in front of the temple. The real stepped plinth
    //    (Object_25) stays.
    private void CleanupStrays()
    {
        if (villageRoot == null) return;
        int removed = 0;
        foreach (Renderer r in villageRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || r.gameObject == null) continue;
            string lname = r.gameObject.name.ToLower();
            // Leaf litter on the ground: the whole mesh lies flat (max.y
            // under 0.6 m). A canopy cluster or drooping frond spans metres
            // vertically and is never caught by this. Matches "leaf",
            // "leaves" (mango canopy mesh) and "frond".
            bool isLeaf = lname.Contains("leaf") || lname.Contains("leaves") || lname.Contains("frond");
            if (isLeaf && r.bounds.max.y < 0.6f)
            {
                Debug.Log("[Village] Disabling ground-level leaf mesh: " + r.gameObject.name
                    + " at " + r.bounds.center.ToString("F2"));
                r.gameObject.SetActive(false);
                removed++;
            }
            // Detached leaf with a generic Sketchfab name ("Object_N" — no
            // "leaf" in it): a small FLAT mesh lying on the dirt under a
            // tree. Canopy clusters and drooping fronds span metres
            // vertically and trunks are tall, so flat + low + small + under
            // a Tree only ever matches a stray leaf.
            if (!isLeaf && r.bounds.max.y < 0.5f && r.bounds.size.y < 0.08f
                && r.bounds.size.x < 2f && r.bounds.size.z < 2f)
            {
                bool underTree = false;
                for (Transform p = r.transform.parent; p != null; p = p.parent)
                {
                    if (p.name.ToLower().Contains("tree")) { underTree = true; break; }
                }
                if (underTree)
                {
                    Debug.Log("[Village] Disabling detached flat leaf under tree: " + r.gameObject.name
                        + " at " + r.bounds.center.ToString("F2"));
                    r.gameObject.SetActive(false);
                    removed++;
                }
            }
        }
        if (removed > 0) Debug.Log("[Village] Disabled " + removed + " ground-level leaf mesh(es)");

        GameObject temple = GameObject.Find("Temple");
        if (temple != null)
        {
            foreach (Renderer r in temple.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.gameObject == null) continue;
                if (r.gameObject.name == "Object_4" && r.bounds.size.y < 0.05f)
                {
                    Debug.Log("[Village] Disabling temple base plate Object_4 (white slab)");
                    r.gameObject.SetActive(false);
                }
            }
        }
    }

    private void BuildPlayerFigure()
    {
        GameObject player = GameObject.Find("Player");
        if (player == null) return;

        // Hide the starter cube; keep its BoxCollider for the player body.
        Renderer cubeRenderer = player.GetComponent<Renderer>();
        if (cubeRenderer != null)
        {
            cubeRenderer.enabled = false;
        }

        // Nilesh — clothed humanoid figure (cream kurta, skin head, saffron
        // pagdi, dark pants). Phase 4: this is now only the FALLBACK —
        // BuildPlayerModelAsync (first step of BuildVillageAsync) swaps
        // in the real rigged indian_man.glb as "Player/Nilesh" and removes
        // this figure. Same capsule collider + camera logic as before;
        // only the visuals changed. All parts hang under a "Figure"
        // container so CharacterWalk can bob/swing them.
        Transform root = player.transform;
        GameObject figure = new GameObject("Figure");
        figure.transform.SetParent(root, false);
        figure.transform.localPosition = Vector3.zero;
        Transform fig = figure.transform;

        // Kurta torso (cream) + collar + waist band.
        // Player root sits at y=0.5 above ground, so local -0.5 = feet on the ground.
        GameObject torso = Box("Torso", Vector3.zero, new Vector3(0.58f, 0.78f, 0.34f), matKurtaCream, fig);
        torso.transform.localPosition = new Vector3(0f, 0.55f, 0f);
        Destroy(torso.GetComponent<Collider>());
        GameObject collar = Box("Collar", Vector3.zero, new Vector3(0.34f, 0.1f, 0.36f), matPagdi, fig);
        collar.transform.localPosition = new Vector3(0f, 0.97f, 0f);
        Destroy(collar.GetComponent<Collider>());
        GameObject waist = Box("Waist", Vector3.zero, new Vector3(0.6f, 0.08f, 0.36f), matPants, fig);
        waist.transform.localPosition = new Vector3(0f, 0.15f, 0f);
        Destroy(waist.GetComponent<Collider>());

        // Head (skin) + pagdi (saffron turban: flattened sphere + wrap band).
        GameObject head = Sphere("Head", Vector3.zero, new Vector3(0.42f, 0.46f, 0.42f), matSkin, fig);
        head.transform.localPosition = new Vector3(0f, 1.16f, 0f);
        Destroy(head.GetComponent<Collider>());
        GameObject pagdi = Sphere("Pagdi", Vector3.zero, new Vector3(0.46f, 0.26f, 0.46f), matPagdi, fig);
        pagdi.transform.localPosition = new Vector3(0f, 1.38f, 0f);
        Destroy(pagdi.GetComponent<Collider>());
        GameObject pagdiBand = Cylinder("PagdiBand", Vector3.zero, new Vector3(0.47f, 0.1f, 0.47f), matPagdi, fig);
        pagdiBand.transform.localPosition = new Vector3(0f, 1.3f, 0f);
        Destroy(pagdiBand.GetComponent<Collider>());

        // Arms: cream sleeves + skin hands.
        GameObject armL = Box("ArmL", Vector3.zero, new Vector3(0.17f, 0.62f, 0.17f), matKurtaCream, fig);
        armL.transform.localPosition = new Vector3(-0.4f, 0.55f, 0f);
        Destroy(armL.GetComponent<Collider>());
        GameObject handL = Sphere("HandL", Vector3.zero, new Vector3(0.15f, 0.15f, 0.15f), matSkin, fig);
        handL.transform.localPosition = new Vector3(-0.4f, 0.2f, 0f);
        Destroy(handL.GetComponent<Collider>());
        GameObject armR = Box("ArmR", Vector3.zero, new Vector3(0.17f, 0.62f, 0.17f), matKurtaCream, fig);
        armR.transform.localPosition = new Vector3(0.4f, 0.55f, 0f);
        Destroy(armR.GetComponent<Collider>());
        GameObject handR = Sphere("HandR", Vector3.zero, new Vector3(0.15f, 0.15f, 0.15f), matSkin, fig);
        handR.transform.localPosition = new Vector3(0.4f, 0.2f, 0f);
        Destroy(handR.GetComponent<Collider>());

        // Legs: dark pants + feet (feet bottom at local -0.5 = ground level).
        GameObject legL = Box("LegL", Vector3.zero, new Vector3(0.22f, 0.55f, 0.22f), matPants, fig);
        legL.transform.localPosition = new Vector3(-0.16f, -0.125f, 0f);
        Destroy(legL.GetComponent<Collider>());
        GameObject footL = Box("FootL", Vector3.zero, new Vector3(0.22f, 0.1f, 0.34f), matDark, fig);
        footL.transform.localPosition = new Vector3(-0.16f, -0.45f, 0.05f);
        Destroy(footL.GetComponent<Collider>());
        GameObject legR = Box("LegR", Vector3.zero, new Vector3(0.22f, 0.55f, 0.22f), matPants, fig);
        legR.transform.localPosition = new Vector3(0.16f, -0.125f, 0f);
        Destroy(legR.GetComponent<Collider>());
        GameObject footR = Box("FootR", Vector3.zero, new Vector3(0.22f, 0.1f, 0.34f), matDark, fig);
        footR.transform.localPosition = new Vector3(0.16f, -0.45f, 0.05f);
        Destroy(footR.GetComponent<Collider>());

        // Walk bob + arm/leg swing (visual only).
        CharacterWalk walk = player.AddComponent<CharacterWalk>();
        walk.figureRoot = fig;
        walk.armL = armL.transform;
        walk.armR = armR.transform;
        walk.legL = legL.transform;
        walk.legR = legR.transform;
    }

    // Phase 4: THE REAL NILESH. Loads the rigged indian_man.glb under
    // the Player root as "Nilesh" (1.7 m tall, static pose — the .glb's
    // single animation is NOT retargeted in this push; animation is a
    // later step, never a blocker). On success the primitive fallback
    // figure is removed and CharacterWalk is repointed at the real model
    // (arms/legs null — CharacterWalk null-checks them, bob still works).
    // On failure the primitive figure stays, so the game still works and
    // the (c3) test falls back to checking it.
    private System.Collections.IEnumerator BuildPlayerModelAsync()
    {
        GameObject player = GameObject.Find("Player");
        if (player == null)
        {
            Debug.LogWarning("[Village] Player missing — real Nilesh model skipped");
            yield break;
        }
        // Phase 1 real-size table (2026-11-08): Nilesh is 1.75 m tall.
        GameObject nilesh = null;
        yield return GltfModelLoader.LoadModel(
            "indian_man_77_hwkm.glb", player.transform, "Nilesh",
            player.transform.position, 0f, 1.75f,
            GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.None, g => nilesh = g);
        if (nilesh == null)
        {
            Debug.LogWarning("[Village] Real Nilesh model failed to load — keeping primitive figure");
            yield break;
        }
        // Play his Mixamo walk/run/idle clips (remapped legacy clips in
        // Resources/Animations). NileshAnimator CrossFades by movement
        // speed and falls back to the embedded 'mixamo.com' idle clip
        // when the remapped clips are missing, so he is never frozen in
        // the bind (T-)pose. glTFast assigns the embedded clip after
        // AddComponent, so playAutomatically never fires — the animator
        // handles the explicit Play(). Paths stay valid: Normalize skips
        // the ModelRoot wrapper for animated models.
        player.AddComponent<NileshAnimator>();
        // Remove the primitive fallback figure.
        Transform oldFigure = player.transform.Find("Figure");
        if (oldFigure != null)
        {
            Object.Destroy(oldFigure.gameObject);
        }
        // Repoint the walk bob at the real model (no arm/leg refs — the
        // rigged model has no primitive limbs to swing).
        CharacterWalk walk = player.GetComponent<CharacterWalk>();
        if (walk == null)
        {
            walk = player.AddComponent<CharacterWalk>();
        }
        // ROUND 4 WALK: DISABLE CharacterWalk for the real Nilesh. Its
        // procedural bob (+6 cm, ~1 Hz) runs out of phase with the mocap
        // clip's own 7.7 cm hip bob, so the feet float/pulse — and its
        // footstep audio fires on the same unsynced phase, so footsteps
        // never match foot strikes. The mocap clips already bob + step
        // correctly on their own. CharacterWalk stays ONLY for the
        // primitive fallback figure (which has no clips). Footstep audio
        // goes quiet with it — unsynced steps are worse than none.
        walk.enabled = false;
        walk.figureRoot = nilesh.transform;
        walk.armL = null;
        walk.armR = null;
        walk.legL = null;
        walk.legR = null;
        Debug.Log("[Village] Real Nilesh model active (indian_man.glb)");
    }

    // ------------------------------------------------------------------
    // Houses. DoorSide: East = door on +X wall, West = door on -X wall.
    // All Phase 1 doors face the chowk.
    // ------------------------------------------------------------------
    private enum DoorSide { East, West }

    // Phase 3: houses are REAL Sketchfab models now — 6 houses, EACH a
    // different model (the user ordered every house different). The
    // player's house keeps its working hinged door + interior + LOCK: the
    // door assembly is fitted to the real hut's actual bounds. A model
    // that fails to load falls back to the primitive house.
    private System.Collections.IEnumerator BuildHousesAsync()
    {
        // Player's house: real thatched hut shell + primitive door/interior.
        // Phase 1 real-size table: a kachcha hut is 3-4 m tall. ByHeight
        // 4.0 (top of the range — the interior must still fit the 2.1 m
        // hospital bed). The old ByWidth 6.5 made the hut 5.8 m tall, so
        // Nilesh (1.75 m) looked like a child next to his own house.
        Vector3 playerCenter = new Vector3(-9f, 0f, 6f);
        GameObject hut = null;
        yield return GltfModelLoader.LoadModel(
            "thatched_hut_4_p31g.glb", villageRoot, "House_Player",
            playerCenter, 0f, 4.0f, GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.None, g => hut = g);
        if (hut != null)
        {
            // PILOT: the hut's walls are one orange plaster texture and the
            // Phase 2 tint (x0.78/0.74/0.68) barely dented it — the walls
            // stayed bright orange-red in the fix-round screenshot. A colour
            // multiplier cannot fix a saturated texture, so the walls get
            // a real PBR re-texture — see WeatherHutPlaster.
            WeatherHutPlaster(hut);
            Bounds hb = GetWorldBounds(hut);
            // ROUND 4 DOOR: the WALL bounds, not the whole-hut bounds.
            // hb includes the thatch roof, which overhangs the walls by
            // ~0.44 m (wall max-X 4.359 vs roof max-X 4.661 in the .glb) —
            // anchoring the door at hb.max.x stood the panel ~0.44 m proud
            // of the wall face (phone frames 18s/22s) and put the collision
            // walls 0.44 m outside the visual walls (invisible wall). The
            // walls are the Material.002 renderers (same filter
            // WeatherHutPlaster uses). Falls back to hb if the filter
            // finds nothing, so a model change can never break the door.
            Bounds wb = GetWorldBoundsForMaterial(hut, "Material.002");
            if (wb.size.x < 1f || wb.size.z < 1f)
            {
                Debug.LogWarning("[Village] Wall bounds degenerate — falling back to whole-hut bounds for the door");
                wb = hb;
            }
            playerHouseBounds = wb;
            float w = wb.size.x;
            float d = wb.size.z;
            float doorX = wb.max.x - playerCenter.x;
            // ROUND 8 (true door): the door moves to the model's REAL east
            // opening — measured from thatched_hut_4_p31g.glb (raycast +
            // plan/elevation maps, same parse Round 7 used): the east wall
            // is solid at z 5.25-6.75 (the old door sat on mud) and the
            // only through-hole is z 7.05-8.15 at floor level, narrowing
            // to z 7.15-8.05 at y 1.5, top ~1.85 m at the centre
            // (z 7.55). Nilesh is 1.75 m tall, so he clears the lintel by
            // ~10 cm standing (~5 cm at walk-bob peak) walking dead
            // centre; the collision gap is the floor-level width, so the
            // 0.45 m player radius leaves a 0.20 m passable band.
            // A hole CANNOT be cut in the wall mesh instead: the wall is
            // one coarse boolean mesh (1588 tris for the whole hut shell)
            // and whole-triangle removal at z=6 blows the hole out to
            // y 3.46 and z 7.78 — metres past the frame. The real opening
            // is the only honest doorway; see the Round 8 scene report.
            const float doorZ = 7.60f;
            const float doorW = 1.10f;
            const float doorH = 1.85f;
            BuildDoor(villageRoot, playerCenter, doorX, DoorSide.East, doorW, doorH, doorZ);
            yield return BuildPlayerDoorModelAsync(villageRoot, playerCenter, doorX, doorW, doorH, doorZ);
            BuildHouseInterior(villageRoot, playerCenter, w, d);
            RegisterHouseDoorGap(wb, DoorSide.East, doorW, doorH, doorZ);
            // ROUND 8: door frame around the REAL opening (same wood
            // posts + lintel language as before, re-centred on doorZ).
            // Frame sits proud of the WALL face (wb.max.x + 0.22), same
            // offset as the primitive house.
            float frameX = wb.max.x + 0.22f;
            Box("House_Player_DoorFrameL", new Vector3(frameX, doorH / 2f, doorZ + doorW / 2f + 0.09f), new Vector3(0.18f, doorH + 0.1f, 0.18f), matWood, villageRoot);
            Box("House_Player_DoorFrameR", new Vector3(frameX, doorH / 2f, doorZ - doorW / 2f - 0.09f), new Vector3(0.18f, doorH + 0.1f, 0.18f), matWood, villageRoot);
            Box("House_Player_DoorFrameTop", new Vector3(frameX, doorH + 0.09f, doorZ), new Vector3(0.18f, 0.18f, doorW + 0.36f), matWood, villageRoot);
            // ROUND 8: the fake-interior quad (House_Player_DoorwayDark)
            // is DELETED, not replaced — the doorway is a real hole now,
            // so opening the door shows the real lit interior. Nothing
            // takes its place: DoorController null-checks doorwayDark, and
            // matDoorwayWarm (field + assignment) is removed as dead code. The wall behind the OLD doorway (z=6) is just
            // solid mud wall again — no frame, no quad, no door there.
            // ROUND 4 DOOR: the real hut has no floor and no interior
            // light (BuildHouseInterior adds only table/pot/diya). Thin
            // stone slab so the interior reads as a room, not dirt, +
            // a dim warm diya light above the diya.
            Box("House_Player_Floor", playerCenter + new Vector3(0f, 0f, 0f), new Vector3(w, 0.06f, d), matStone, villageRoot);
            // ROUND 5c: the floor slab top (0.03 m) is a walkable
            // surface so the feet rest on the floor, not 3 cm under it.
            VillageColliders.RegisterWalkable(playerCenter.x, playerCenter.z,
                Mathf.Max(w, d) / 2f, 0.03f);
            GameObject diyaLightGO = new GameObject("House_Player_DiyaLight");
            diyaLightGO.transform.SetParent(villageRoot, false);
            diyaLightGO.transform.position = playerCenter + new Vector3(0f, 1.2f, -d / 2f + 0.5f);
            Light diyaLight = diyaLightGO.AddComponent<Light>();
            diyaLight.type = LightType.Point;
            diyaLight.color = new Color(1f, 0.6f, 0.25f);
            diyaLight.intensity = 1.0f; // ROUND 6 (door visuals): was 0.7 — brighter, the open doorway must read as lit.
            diyaLight.range = 5f;
            // ROUND 4 DOOR: persistent marker over the player's house —
            // a warm amber glow above the roof peak, so the player can
            // tell WHICH house is his (phone video: he tried the stilt
            // house, which has no door). Billboarded in Update.
            houseMarkerGlow = MakeGlowQuad("House_Player_Marker",
                new Vector3(hb.center.x, hb.max.y + 0.8f, hb.center.z), 1.6f,
                new Color(1f, 0.65f, 0.15f, 0.55f));
            // ROUND 6 (door visuals): the hut's windows were ragged
            // boolean-cut holes in the phone photo — frame each one in
            // wood so the torn edge reads as a proper window. Positions
            // measured from thatched_hut_4_p31g.glb (the Cube /
            // Material.003 bar assemblies mark each opening).
            // ROUND 8: the "East" call is DELETED — that opening
            // (z 7.1..8.0) is the DOOR now, framed by the door frame
            // above, not a window.
            FrameHutWindow(wb, "North", -11.22f, 0.74f, 1.54f, 0.33f);
            FrameHutWindow(wb, "West", 7.96f, 0.67f, 1.45f, 0.32f);
            FrameHutWindow(wb, "West", 4.18f, 0.65f, 1.43f, 0.33f);
            FrameHutWindow(wb, "South", -11.16f, 0.74f, 1.53f, 0.33f);
            // ROUND 6 (door visuals): warm light just inside the doorway
            // so the open door shows a lit interior, not darkness.
            // ROUND 8: moved to the real doorway (doorZ).
            AddPointLight("HutDoorLight", new Vector3(wb.max.x - 0.8f, 1.6f, doorZ),
                new Color(1f, 0.55f, 0.2f), 1.2f, 4f);
            // ROUND 8 (hut interior lighting): the ceiling — the dark
            // thatch-underlay pyramid (apex y 3.86 at (-9, 6)) — was
            // near-black in player-inside-house.png. Round 8 blamed
            // reach (DiyaLight at the south end, HutDoorLight at the
            // door) and added one hanging lantern near the room centre.
            // ROUND 9 CORRECTION: reach was NOT the cause. The Round 8
            // screenshots prove it — the GLB thatch 1 m from the new
            // lantern lights up bright warm, while the pyramid at the
            // same distance stays RGB ~(22,13,6). The pyramid's normals
            // pointed OUTWARD (BuildPyramidMesh) and URP Lit has no
            // backface normal-flip, so from inside N dot L <= 0 for
            // every light below the ceiling; _Cull 0 only makes the
            // backfaces visible, never lit. The fix is the winding flip
            // in BuildPyramidMesh (normals now point into the room), so
            // all three existing interior lights can finally light it.
            // One hanging lantern near the room centre, with a single
            // shadowless point light. It hangs from the pyramid's north
            // slope (face y ~3.37 at z 6.8) on an iron rod; its base
            // (y 2.28) clears Nilesh's head (1.75 m) and it sits 0.8 m
            // south of the walk-in path (z 7.60), so nobody walks into
            // it. No collider, no shadows — one extra light evaluation
            // on nearby objects only (URP per-object additional-light
            // cap is 2, per the Round 8 report).
            BuildHutCeilingLantern(new Vector3(-9f, 2.40f, 6.8f));
            // ROUND 9 (ceiling wash, second lantern): the winding flip
            // lets the north lantern light the north/east/west slopes
            // and the apex, but the south slope is 3.5-4.5 m from it
            // and may lose its slot to the door/diya light under the
            // per-object cap, so it would stay dim in shot 12's far
            // ceiling. One more hanging lantern, same builder, over the
            // south room: glass (-9.3, 2.28, 5.0), south face y ~3.24
            // there, rod top 3.33 (embeds 0.09, same as the north
            // lantern), base bottom y 2.16 clears Nilesh's head by
            // 0.41 m. x -9.3 (not -9) keeps it 0.4 m clear of the N-S
            // partition plane at x ~-8.9; z 5.0 sits just south of the
            // E-W partition (z 5.5-5.9), i.e. one lantern per room.
            // Dimmer on purpose (1.8 / 6.0) — a wash, not a second hero
            // light — same warm colour, shadowless. Village total goes
            // 10 -> 11 realtime point lights, all shadowless; no object
            // evaluates more than the per-object cap either way.
            BuildHutCeilingLantern(new Vector3(-9.3f, 2.28f, 5.0f), "South", "HutCeilingLanternLightSouth", 1.8f, 6.0f);
            // ROUND 6 (door visuals): dark thatch underlay under the hut
            // roof. The thatch is 4 separate plates with gaps between
            // them — the gaps read as black holes in the phone photo
            // ('roof messy'). A dark-brown pyramid just inside the
            // thatch (base 8.4 x 7.4 m at the eave, apex at the ridge)
            // fills every gap with dark thatch instead of void.
            // Double-sided (visible from inside the hut too) — and from
            // Round 9 wound inward, so it is LIT from inside as well.
            // From outside it stays dark fill: its faces are backfaces
            // there with inward normals, so the sun cannot light them.
            // ROUND 11 (ceiling light-cap fix): the pyramid is FOUR
            // separate face meshes now, one GameObject + MeshRenderer
            // per face under a shared "HutRoofUnderlay" parent, all
            // sharing one ThatchUnder material (same geometry, same
            // inward winding, same _Cull 0). URP picks additional
            // lights PER OBJECT (URP.asset cap 2), so the old single
            // mesh spent both slots on the two lanterns for EVERY
            // face — the south face's second slot went to the north
            // lantern 3.3 m away while the diya 1.35 m away was never
            // evaluated on it. Each face now gets its own two nearest
            // lights (south face: diya + south lantern; east face:
            // door light + north lantern).
            // The split alone cannot light the apex / upper slopes:
            // the nearest light is ~1.7 m away there with N dot L
            // ~0.5, so the material also carries a small warm
            // emissive floor (linear 0.035, 0.022, 0.009 — lantern
            // warm, 1 : 0.63 : 0.26). Sized from the Round 10 far
            // slope (64,28,9): it lifts a fully unlit point to
            // ~(52,41,24) and that slope to ~(83,51,28), inside the
            // (60-110, 40-70, 20-40) target, without touching the
            // already-lit north slope. No new lights, no cap change,
            // no shadows: +3 draw calls (1 triangle each).
            GameObject roofUnder = new GameObject("HutRoofUnderlay");
            roofUnder.transform.SetParent(villageRoot, false);
            roofUnder.transform.position = new Vector3(-9f, 1.58f, 6f);
            Material underMat = MakeFlat("ThatchUnder", new Color(0.32f, 0.23f, 0.14f), 0f);
            if (underMat != null) underMat.SetFloat("_Cull", 0f);
            // ROUND 10 step 3: enable the URP Lit double-sided keyword so
            // backfaces get their normals flipped for lighting (the Round 9
            // winding flip made the interior faces front-facing, but the
            // keyword is the last approved knob for the still-dark ceiling).
            // Round 10 proved it a no-op (pixel-identical); kept, harmless.
            if (underMat != null) underMat.EnableKeyword("_DOUBLESIDED_ON");
            // ROUND 11: warm emissive floor — see the comment above.
            if (underMat != null)
            {
                underMat.SetColor("_EmissionColor", new Color(0.035f, 0.022f, 0.009f));
                underMat.EnableKeyword("_EMISSION");
            }
            string[] roofFaceNames = { "South", "East", "North", "West" };
            for (int f = 0; f < 4; f++)
            {
                GameObject faceGO = new GameObject("HutRoofUnderlay_" + roofFaceNames[f]);
                faceGO.transform.SetParent(roofUnder.transform, false);
                MeshFilter mf = faceGO.AddComponent<MeshFilter>();
                mf.mesh = BuildPyramidFaceMesh(f, 4.2f, 3.7f, 2.28f);
                MeshRenderer mr = faceGO.AddComponent<MeshRenderer>();
                mr.material = underMat;
            }
        }
        else
        {
            BuildHouse("House_Player", playerCenter, 6f, 5f, 3f, DoorSide.East, true, false);
            playerHouseBounds = new Bounds(playerCenter, new Vector3(6f, 4f, 5f));
        }

        // Houses 2-6: one different real model each.
        // Phase 1 real-size table: houses are scaled by HEIGHT now, not
        // width. The old ByWidth sizes made squat models far too short —
        // House_5 was 2.6 m tall and House_6 3.05 m, so the 1.75 m hero
        // looked as tall as his neighbours' houses. Pakka houses 5.5 m,
        // kachcha huts 3.5 m.
        // Follow-up 2026-11-07: Indian House Old (35,565 tris, albedo-only)
        // replaces the 4,100-tri low-poly box.
        yield return BuildRealHouse("House_2", "indian_house_old_18_qlsq.glb",
            new Vector3(9f, 0f, 8f), 15f, 5.5f);
        // Replacement 2026-11-07: stealth86 Thatched Hut, decimated
        // 161k -> ~50k tris (full PBR on Material.002). House_4 stays the
        // old pointed hut until the round-2 hut arrives — every house
        // must be different.
        yield return BuildRealHouse("House_3", "thatched_hut_stealth86_50k.glb",
            new Vector3(-9f, 0f, -9f), -10f, 3.5f,
            g => WeatherHutPlaster(g)); // PILOT ROUND 2: same orange-wall
            // defect as House_Player (identical material layout: walls =
            // Material.002, thatch = Material.001) — the fix-round angle2
            // shot proves House_3's walls were still orange-red.
        // Follow-up 2026-11-07: traditional ROUND thatched hut, decimated
        // 149k -> 50k tris (full PBR). Round silhouette, genuinely different
        // from House_3's gabled stealth86 hut.
        yield return BuildRealHouse("House_4", "traditional_round_thatched_hut_50k.glb",
            new Vector3(9f, 0f, -7f), 25f, 3.5f);
        yield return BuildRealHouse("House_5", "old_village_house_-_indian_game_asset_24_bac7.glb",
            new Vector3(-13f, 0f, 13f), -20f, 5.5f,
            // OVERNIGHT R1: House_5 is the SAME single-"Material.002"
            // layout as House_Player/House_3 (verified in the .glb) and
            // the old 0.78x tint never dented its orange texture (audit
            // 1.1) — it gets the same real clay-PBR re-texture.
            g => WeatherHutPlaster(g));
        yield return BuildRealHouse("House_6", "indian_village_house_famous_3d_model_37_4zjm.glb",
            new Vector3(13f, 0f, -14f), 10f, 5.5f,
            // PHONE-VIDEO 2026-11-09 (fix #5): the stilt house renders
            // black-and-white sketch-like on the phone — see FixStiltHouse.
            g => FixStiltHouse(g));
    }

    private System.Collections.IEnumerator BuildRealHouse(
        string name, string file, Vector3 pos, float yaw, float size,
        System.Action<GameObject> onLoaded = null)
    {
        GameObject h = null;
        yield return LoadModelCached(
            file, villageRoot, name, pos, yaw, size,
            GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.FullBounds, g => h = g, onLoaded);
        if (h == null)
        {
            // Primitive fallback with the same footprint.
            BuildHouse(name, pos, 5f, 4f, 3f,
                (pos.x > 0f) ? DoorSide.West : DoorSide.East, false,
                (name == "House_2" || name == "House_4"));
        }
    }

    // World-space bounds of everything rendered under a loaded model.
    private static Bounds GetWorldBounds(GameObject root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0)
        {
            // No visible geometry (should not happen for a hut) — fall
            // back to a default footprint so the door still gets built.
            return new Bounds(root.transform.position, new Vector3(6f, 4f, 4f));
        }
        Bounds b = renderers[0].bounds;
        foreach (Renderer r in renderers)
        {
            b.Encapsulate(r.bounds);
        }
        return b;
    }

    // World-space bounds of the renderers under a model that use one
    // material (by name). ROUND 4 DOOR: the player's hut WALLS are
    // Material.002; the whole-hut bounds include the thatch roof, which
    // overhangs the walls by ~0.44 m. Returns an empty (zero-size) bounds
    // if no renderer uses the material — the caller falls back to hb.
    private static Bounds GetWorldBoundsForMaterial(GameObject root, string matName)
    {
        Bounds b = new Bounds();
        bool any = false;
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
        {
            bool hit = false;
            foreach (Material m in r.sharedMaterials)
            {
                if (m != null && m.name == matName) { hit = true; break; }
            }
            if (!hit) continue;
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }
        return b;
    }

    // Collision for a real hut used as the player's house: the hut's walls
    // as AABBs, with a door-sized gap on the door face (same pattern as the
    // primitive house) so the player can only enter through the door.
    // ROUND 8: gapZ — the gap is NOT centred on the hut (the real east
    // opening sits north of centre, z 7.60), so the two face segments
    // have different lengths. Back/side walls stay centred on the hut.
    private void RegisterHouseDoorGap(Bounds hb, DoorSide side, float doorW, float doorH, float gapZ)
    {
        float wallH = Mathf.Min(hb.size.y, 4f);
        float cx = hb.center.x;
        float cz = hb.center.z;
        float faceX = (side == DoorSide.East) ? hb.max.x : hb.min.x;
        float backX = (side == DoorSide.East) ? hb.min.x : hb.max.x;
        float southLen = (gapZ - doorW / 2f) - hb.min.z;
        float northLen = hb.max.z - (gapZ + doorW / 2f);
        if (southLen > 0.1f)
        {
            Block(new Vector3(faceX, wallH / 2f, hb.min.z + southLen / 2f),
                new Vector3(0.6f, wallH, southLen));
        }
        if (northLen > 0.1f)
        {
            Block(new Vector3(faceX, wallH / 2f, hb.max.z - northLen / 2f),
                new Vector3(0.6f, wallH, northLen));
        }
        Block(new Vector3(faceX, doorH + (wallH - doorH) / 2f, gapZ),
            new Vector3(0.6f, wallH - doorH, doorW));
        Block(new Vector3(backX, wallH / 2f, cz),
            new Vector3(0.6f, wallH, hb.size.z));
        Block(new Vector3(cx, wallH / 2f, hb.min.z),
            new Vector3(hb.size.x, wallH, 0.6f));
        Block(new Vector3(cx, wallH / 2f, hb.max.z),
            new Vector3(hb.size.x, wallH, 0.6f));
    }

    private void BuildHouse(string name, Vector3 center, float w, float d, float wallH, DoorSide doorSide, bool isPlayerHouse, bool plasterAlt)
    {
        Transform root = new GameObject(name).transform;
        root.SetParent(villageRoot, false);
        root.position = center;

        // Alternate plaster tint per house so the village is not one flat colour.
        Material plaster = plasterAlt ? matPlaster2 : matPlaster;
        if (plaster == null) plaster = matPlaster;

        float t = 0.3f;          // wall thickness
        float doorW = 1.2f;
        float doorH = 2.1f;      // Phase 1 real-size table: a door is 2.1 m tall.

        // Floor slab (stone plinth).
        Box(name + "_Floor", center + new Vector3(0f, 0.06f, 0f), new Vector3(w + 0.4f, 0.12f, d + 0.4f), matStone, root);
        // ROUND 5c: the floor slab top (0.12 m) is a walkable surface.
        VillageColliders.RegisterWalkable(center.x, center.z,
            Mathf.Max(w + 0.4f, d + 0.4f) / 2f, 0.12f);

        // Back wall (+/-X opposite the door) and side walls (+/-Z).
        float doorX = (doorSide == DoorSide.East) ? (w / 2f) : (-w / 2f);
        float backX = -doorX;
        Box(name + "_WallBack", center + new Vector3(backX, wallH / 2f, 0f), new Vector3(t, wallH, d), plaster, root);
        Box(name + "_WallSideA", center + new Vector3(0f, wallH / 2f, d / 2f), new Vector3(w, wallH, t), plaster, root);
        Box(name + "_WallSideB", center + new Vector3(0f, wallH / 2f, -d / 2f), new Vector3(w, wallH, t), plaster, root);

        // Front (door) wall: two segments + lintel above the door.
        float segLen = (d - doorW) / 2f;
        Box(name + "_WallFrontA", center + new Vector3(doorX, wallH / 2f, d / 2f - segLen / 2f), new Vector3(t, wallH, segLen), plaster, root);
        Box(name + "_WallFrontB", center + new Vector3(doorX, wallH / 2f, -d / 2f + segLen / 2f), new Vector3(t, wallH, segLen), plaster, root);
        Box(name + "_WallLintel", center + new Vector3(doorX, doorH + (wallH - doorH) / 2f, 0f), new Vector3(t, wallH - doorH, doorW), plaster, root);

        // Sloped clay-tile roof: two panels meeting at a ridge along X.
        float roofY = wallH + 0.55f;
        GameObject panelA = Box(name + "_RoofA", center + new Vector3(0f, roofY, d / 4f), new Vector3(w + 0.8f, 0.12f, d * 0.62f), matRoof, root);
        panelA.transform.rotation = Quaternion.Euler(30f, 0f, 0f);
        GameObject panelB = Box(name + "_RoofB", center + new Vector3(0f, roofY, -d / 4f), new Vector3(w + 0.8f, 0.12f, d * 0.62f), matRoof, root);
        panelB.transform.rotation = Quaternion.Euler(-30f, 0f, 0f);
        // Ridge beam.
        Box(name + "_RoofRidge", center + new Vector3(0f, wallH + 1.05f, 0f), new Vector3(w + 0.8f, 0.18f, 0.25f), matWood, root);

        // Door frame: two wood posts + a lintel beam around the doorway.
        float outDir = (doorSide == DoorSide.East) ? 1f : -1f;
        float frameX = doorX + outDir * 0.22f;
        Box(name + "_DoorFrameL", center + new Vector3(frameX, doorH / 2f, doorW / 2f + 0.09f), new Vector3(0.18f, doorH + 0.1f, 0.18f), matWood, root);
        Box(name + "_DoorFrameR", center + new Vector3(frameX, doorH / 2f, -doorW / 2f - 0.09f), new Vector3(0.18f, doorH + 0.1f, 0.18f), matWood, root);
        Box(name + "_DoorFrameTop", center + new Vector3(frameX, doorH + 0.09f, 0f), new Vector3(0.18f, 0.18f, doorW + 0.36f), matWood, root);

        // Windows (dark glass) on the side walls, with wood frames + cross bars.
        FrameWindow(root, name, center + new Vector3(-w / 4f, 1.7f, d / 2f), 1f);
        FrameWindow(root, name, center + new Vector3(w / 4f, 1.7f, -d / 2f), -1f);

        // Collision: wall segments as AABBs (doorway stays open).
        Block(center + new Vector3(backX, wallH / 2f, 0f), new Vector3(t + 0.2f, wallH, d));
        Block(center + new Vector3(0f, wallH / 2f, d / 2f), new Vector3(w, wallH, t + 0.2f));
        Block(center + new Vector3(0f, wallH / 2f, -d / 2f), new Vector3(w, wallH, t + 0.2f));
        Block(center + new Vector3(doorX, wallH / 2f, d / 2f - segLen / 2f), new Vector3(t + 0.2f, wallH, segLen));
        Block(center + new Vector3(doorX, wallH / 2f, -d / 2f + segLen / 2f), new Vector3(t + 0.2f, wallH, segLen));
        Block(center + new Vector3(doorX, doorH + (wallH - doorH) / 2f, 0f), new Vector3(t + 0.2f, wallH - doorH, doorW));

        if (isPlayerHouse)
        {
            // ROUND 8: primitive fallback — its door stays centred on
            // the house (doorZ = center.z), same as before.
            BuildDoor(root, center, doorX, doorSide, doorW, doorH, center.z);
            BuildHouseInterior(root, center, w, d);
        }
    }

    // ROUND 6 (door visuals): frame a REAL hut window with wooden trim
    // so the ragged boolean-cut edge of the .glb opening reads as a
    // proper window instead of torn mud. The hut's windows were
    // measured from thatched_hut_4_p31g.glb — the Cube/Material.003
    // bar assemblies mark each opening. face = which wall the window
    // is on ("East"/"West"/"North"/"South"); uCentre = the window's
    // centre along that wall (world coords); y0/y1 = the opening's
    // bottom/top; halfW = half the opening's width. Trim sits 0.08 m
    // proud of the wall face, covering the torn edge. A ground-level
    // opening (y0 ~ 0) gets no sill — it meets the ground. Visual
    // only (Box()); no collider is registered.
    private void FrameHutWindow(Bounds wb, string face, float uCentre, float y0, float y1, float halfW)
    {
        float t = 0.12f;     // trim thickness
        float proud = 0.08f; // how far the trim stands off the wall face
        float yMid = (y0 + y1) * 0.5f;
        float h = (y1 - y0) + 2f * t;  // post height (lintel-to-sill span)
        float w = 2f * halfW + 2f * t; // lintel/sill length (post-to-post)
        string tag = "Win" + face + ((int)(uCentre * 10f)).ToString();
        if (face == "East" || face == "West")
        {
            float x = face == "East" ? wb.max.x + proud : wb.min.x - proud;
            Box("Hut" + tag + "PostA", new Vector3(x, yMid, uCentre - (halfW + t * 0.5f)), new Vector3(t, h, t), matWood, villageRoot);
            Box("Hut" + tag + "PostB", new Vector3(x, yMid, uCentre + (halfW + t * 0.5f)), new Vector3(t, h, t), matWood, villageRoot);
            Box("Hut" + tag + "Lintel", new Vector3(x, y1 + t * 0.5f, uCentre), new Vector3(t, t, w), matWood, villageRoot);
            if (y0 > 0.05f)
                Box("Hut" + tag + "Sill", new Vector3(x, y0 - t * 0.5f, uCentre), new Vector3(t, t, w), matWood, villageRoot);
        }
        else
        {
            float z = face == "North" ? wb.max.z + proud : wb.min.z - proud;
            Box("Hut" + tag + "PostA", new Vector3(uCentre - (halfW + t * 0.5f), yMid, z), new Vector3(t, h, t), matWood, villageRoot);
            Box("Hut" + tag + "PostB", new Vector3(uCentre + (halfW + t * 0.5f), yMid, z), new Vector3(t, h, t), matWood, villageRoot);
            Box("Hut" + tag + "Lintel", new Vector3(uCentre, y1 + t * 0.5f, z), new Vector3(w, t, t), matWood, villageRoot);
            if (y0 > 0.05f)
                Box("Hut" + tag + "Sill", new Vector3(uCentre, y0 - t * 0.5f, z), new Vector3(w, t, t), matWood, villageRoot);
        }
    }

    // ROUND 6 (door visuals): one face of the 4-sided pyramid mesh
    // (a single side triangle, no base) — the dark thatch underlay
    // under the hut roof. Face 0 south, 1 east, 2 north, 3 west, in
    // the same corner order the old whole-pyramid mesh used, so the winding
    // and the inward normals are unchanged.
    // ROUND 9 (hut ceiling fix): wound so the normals point INWARD,
    // into the room (RecalculateNormals derives them from the winding).
    // Round 8 wound them outward and relied on the material being
    // double-sided — but _Cull 0 only makes backfaces VISIBLE, it does
    // not flip their normals, and URP Lit has no backface normal-flip
    // mode: from inside, every interior light sits below the ceiling,
    // so N dot L was <= 0 on all four faces and the pyramid rendered
    // near-black (RGB ~22,13,6 in the Round 8 shots) even 1 m from a
    // 2.0 light, while the GLB thatch beside it lit up warm. Flipping
    // the winding is the fix — no extra light could have lit it before.
    // From outside the faces are now backfaces (still rendered, _Cull
    // 0) with inward normals, so the sun cannot light them either: the
    // pyramid still reads as dark thatch filling the roof gaps, exactly
    // the Round 6 intent. Albedo is (0.32, 0.23, 0.14) after the
    // Round 10 step 2 lighten (was 0.23, 0.16, 0.10).
    // ROUND 11: one mesh per face (was one mesh for all four) so URP's
    // per-object additional-light selection (cap 2) runs per face:
    // each face gets its own two nearest lights instead of sharing
    // the pair picked for the pyramid centre. Callers pass face 0-3;
    // any other value falls through to the west face (default).
    private Mesh BuildPyramidFaceMesh(int face, float halfX, float halfZ, float height)
    {
        Vector3 apex = new Vector3(0f, height, 0f);
        Vector3 c0 = new Vector3(-halfX, 0f, -halfZ);
        Vector3 c1 = new Vector3(halfX, 0f, -halfZ);
        Vector3 c2 = new Vector3(halfX, 0f, halfZ);
        Vector3 c3 = new Vector3(-halfX, 0f, halfZ);
        Vector3 a, b;
        switch (face)
        {
            case 0: a = c0; b = c1; break; // south face (-z), normal now inward (+z, down)
            case 1: a = c1; b = c2; break; // east face (+x), normal now inward (-x, down)
            case 2: a = c2; b = c3; break; // north face (+z), normal now inward (-z, down)
            default: a = c3; b = c0; break; // west face (-x), normal now inward (+x, down)
        }
        Mesh m = new Mesh();
        m.name = "PyramidFace" + face;
        m.vertices = new Vector3[] {
            apex, a, b
        };
        m.triangles = new int[] { 0, 1, 2 };
        m.RecalculateNormals();
        return m;
    }

    // Window glass + wood frame (top/bottom rails, side posts, cross bars).
    // zDir: +1 = window on the +Z wall, -1 = on the -Z wall.
    private void FrameWindow(Transform root, string name, Vector3 pos, float zDir)
    {
        float z = pos.z + zDir * 0.02f;
        float fz = pos.z + zDir * 0.06f;
        Box(name + "_WindowGlass", new Vector3(pos.x, pos.y, z), new Vector3(0.8f, 0.8f, 0.06f), matGlass, root);
        Box(name + "_WindowTop", new Vector3(pos.x, pos.y + 0.45f, fz), new Vector3(0.96f, 0.1f, 0.08f), matWood, root);
        Box(name + "_WindowBottom", new Vector3(pos.x, pos.y - 0.45f, fz), new Vector3(0.96f, 0.1f, 0.08f), matWood, root);
        Box(name + "_WindowLeft", new Vector3(pos.x - 0.45f, pos.y, fz), new Vector3(0.1f, 0.96f, 0.08f), matWood, root);
        Box(name + "_WindowRight", new Vector3(pos.x + 0.45f, pos.y, fz), new Vector3(0.1f, 0.96f, 0.08f), matWood, root);
        Box(name + "_WindowBarV", new Vector3(pos.x, pos.y, fz), new Vector3(0.07f, 0.8f, 0.06f), matWood, root);
        Box(name + "_WindowBarH", new Vector3(pos.x, pos.y, fz), new Vector3(0.8f, 0.07f, 0.06f), matWood, root);
    }

    private void BuildDoor(Transform root, Vector3 center, float doorX, DoorSide doorSide, float doorW, float doorH, float doorZ)
    {
        // Hinge pivot at one edge of the doorway.
        float closedYaw = (doorSide == DoorSide.East) ? 90f : -90f;
        float openYaw = closedYaw + ((doorSide == DoorSide.East) ? -100f : 100f);
        // ROUND 8: the doorway sits at doorZ, not center.z — the real
        // east opening is north of the hut centre.
        Vector3 hingePos = new Vector3(center.x + doorX, 0f, doorZ + doorW / 2f);

        GameObject hinge = new GameObject("Door_Player");
        hinge.transform.SetParent(root, false);
        hinge.transform.position = hingePos;
        hinge.transform.rotation = Quaternion.Euler(0f, closedYaw, 0f);

        // Door panel: extends along hinge-local +X from the hinge edge.
        GameObject panel = Box("DoorPanel", Vector3.zero, new Vector3(doorW, doorH, 0.09f), matWood, hinge.transform);
        panel.transform.localPosition = new Vector3(doorW / 2f, doorH / 2f, 0f);
        Destroy(panel.GetComponent<Collider>());

        // Door handle.
        GameObject handle = Sphere("DoorHandle", Vector3.zero, new Vector3(0.12f, 0.12f, 0.12f), matDark, hinge.transform);
        handle.transform.localPosition = new Vector3(doorW - 0.18f, 1.05f, 0.08f);
        Destroy(handle.GetComponent<Collider>());

        // Door controller (added at runtime, no scene GUID needed).
        DoorController dc = hinge.AddComponent<DoorController>();
        dc.hinge = hinge.transform;
        dc.closedYaw = closedYaw;
        dc.openYaw = openYaw;
        // Closed-door collision block (thin in X, wide in Z for an East door).
        dc.closedBlockCenter = hingePos + new Vector3(0f, doorH / 2f, -doorW / 2f);
        dc.closedBlockSize = new Vector3(0.5f, doorH, doorW + 0.2f);
        dc.RegisterBlock();
        playerDoor = dc;

        // Spot in front of the door where the monster stops to knock.
        GameObject front = new GameObject("DoorFront");
        front.transform.SetParent(root, false);
        float outDir = (doorSide == DoorSide.East) ? 1f : -1f;
        front.transform.position = new Vector3(center.x + doorX + outDir * 2.0f, 0f, doorZ);
        doorFront = front.transform;
    }

    // PHASE 11 (2026-12-05): the Blender village door (SM_VillageDoor.glb,
    // ~/workspace/blender-skills-eval/village-door/) replaces the
    // primitive DoorPanel at the night-knock doorway. Behaviour is
    // UNCHANGED: BuildDoor above still builds the hinge, the
    // DoorController, the closed collision block and DoorFront exactly
    // as before — this coroutine only swaps the VISIBLE geometry.
    // Fit: the GLB is 1.14 m wide x 2.19 m tall x 0.12 m thick (frame
    // outer; leaf 0.90 x 2.00) with the floor pivot at y=0 and the
    // detailed front facing +Z in Unity (glTFast mirrors glTF -Z).
    // GltfModelLoader.Normalize is UNIFORM scale only (ByWidth /
    // ByHeight), so a ByHeight normalize CANNOT fit the 1.10 x 1.85 m
    // opening (it would leave ~7 cm side gaps). The load below uses
    // ByHeight 2.19 (== the model's own height, so the uniform factor
    // is ~1.0) and the EXACT non-uniform fit is then applied from
    // MEASURED world bounds, never from assumed numbers:
    //   local X (width)  = doorW / measured world-Z size
    //   local Y (height) = doorH / measured world-Y size
    //   local Z (thickness) = 1.0
    // (World Z is the width because the load yaw is 90 deg: model +X
    // -> world -Z along the east wall, model +Z front -> world +X,
    // outward.) The holder is then re-centred on the doorway from the
    // re-measured bounds, so Normalize's ModelRoot shift and its ~1.0
    // uniform factor are both absorbed by measuring, not assuming.
    // Split: the three frame nodes (JambL/JambR/Lintel) stay STATIC
    // under the village root; the other 17 nodes (5 planks, 2 bands,
    // 6 studs, ring, latch, 2 chalk marks) are reparented under the
    // existing "Door_Player" hinge with worldPositionStays, so the
    // closed pose is exact and the hinge rotation swings the leaf.
    // The hinge yaw is exactly 90 deg about Y, so the rotation +
    // non-uniform scale decompose exactly (no shear). On load failure
    // (missing file, build-deadline skip) the primitive panel stays
    // visible — the game still works, the door just looks old.
    private System.Collections.IEnumerator BuildPlayerDoorModelAsync(
        Transform root, Vector3 center, float doorX, float doorW, float doorH, float doorZ)
    {
        GameObject hingeObj = GameObject.Find("Door_Player");
        if (hingeObj == null)
        {
            Debug.LogWarning("[Village] Blender door skipped — Door_Player hinge not found");
            yield break;
        }
        Transform hinge = hingeObj.transform;
        // Doorway centre: the wall-face plane (x) at the real opening (z).
        Vector3 doorCentre = new Vector3(center.x + doorX, 0f, doorZ);
        GameObject door = null;
        yield return GltfModelLoader.LoadModel(
            "SM_VillageDoor.glb", root, "SM_VillageDoor",
            doorCentre, 90f, 2.19f,
            GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.None, g => door = g);
        if (door == null)
        {
            Debug.LogWarning("[Village] Blender door failed to load — keeping the primitive DoorPanel");
            yield break;
        }
        Bounds b = GetWorldBounds(door);
        if (b.size.x < 0.01f || b.size.y < 0.01f || b.size.z < 0.01f)
        {
            Debug.LogWarning("[Village] Blender door has degenerate bounds (" + b.size + ") — keeping the primitive DoorPanel");
            Object.Destroy(door);
            yield break;
        }
        Debug.Log("[Village] Blender door raw bounds: " + b.size + " (expect ~(0.12, 2.19, 1.14))");
        float fitX = doorW / b.size.z;
        float fitY = doorH / b.size.y;
        door.transform.localScale = new Vector3(fitX, fitY, 1f);
        // Re-measure and re-centre exactly: footprint centre on the
        // doorway, base on the floor.
        Bounds b2 = GetWorldBounds(door);
        door.transform.position += new Vector3(
            doorCentre.x - b2.center.x, -b2.min.y, doorCentre.z - b2.center.z);
        Bounds b3 = GetWorldBounds(door);
        if (Mathf.Abs(b3.size.z - doorW) > 0.02f || Mathf.Abs(b3.size.y - doorH) > 0.02f)
        {
            Debug.LogWarning("[Village] Blender door fit off-target: fitted " + b3.size
                + " vs opening (" + doorW + " x " + doorH + ") — check the model");
        }
        // No colliders on the door, ever: the camera raycasts colliders
        // and DoorController's closed block is the only collision.
        // (ColliderMode.None already registers none and glTFast adds
        // none — this sweep is defensive.)
        Collider[] doorColliders = door.GetComponentsInChildren<Collider>(true);
        foreach (Collider c in doorColliders) Object.Destroy(c);
        if (doorColliders.Length > 0)
            Debug.LogWarning("[Village] Blender door: destroyed " + doorColliders.Length + " unexpected collider(s)");
        // Frame nodes stay STATIC under the village root at the doorway.
        string[] frameNames = { "SM_VillageDoor_JambL", "SM_VillageDoor_JambR", "SM_VillageDoor_Lintel" };
        int frameMoved = 0;
        foreach (string frameName in frameNames)
        {
            Transform frameNode = FindDeep(door.transform, frameName);
            if (frameNode == null)
            {
                Debug.LogWarning("[Village] Blender door: frame node missing: " + frameName);
                continue;
            }
            frameNode.SetParent(root, true);
            frameMoved++;
        }
        // Every remaining SM_VillageDoor_* node is leaf geometry: swing
        // it with the hinge. (Collected first — reparenting while
        // iterating the child list would mutate it.)
        System.Collections.Generic.List<Transform> leafNodes = new System.Collections.Generic.List<Transform>();
        CollectNamedDescendants(door.transform, "SM_VillageDoor_", leafNodes);
        int leafMoved = 0;
        foreach (Transform leaf in leafNodes)
        {
            if (leaf.name == "SM_VillageDoor_JambL" || leaf.name == "SM_VillageDoor_JambR"
                || leaf.name == "SM_VillageDoor_Lintel") continue;
            leaf.SetParent(hinge, true);
            leafMoved++;
        }
        if (leafMoved != 17)
            Debug.LogWarning("[Village] Blender door: expected 17 leaf nodes, moved " + leafMoved + " — check the model");
        // Hide the primitive panel + handle — renderer OFF, NOT
        // SetActive(false): AuditLogicTest B1 does
        // GameObject.Find("DoorPanel") (active objects only) and reads
        // the panel Renderer's world bounds, so deactivating the object
        // would FAIL B1. A disabled renderer keeps the object findable
        // and its bounds measurable while drawing nothing. (ColliderTest
        // / AudioUITest / NavMeshEvalTest only use Door_Player +
        // DoorController, which are untouched.)
        Transform panelT = hinge.Find("DoorPanel");
        if (panelT != null)
        {
            Renderer panelR = panelT.GetComponent<Renderer>();
            if (panelR != null) panelR.enabled = false;
        }
        Transform handleT = hinge.Find("DoorHandle");
        if (handleT != null)
        {
            Renderer handleR = handleT.GetComponent<Renderer>();
            if (handleR != null) handleR.enabled = false;
        }
        Object.Destroy(door); // holder is empty now (ModelRoot only)
        Debug.Log("[Village] Blender door wired: frame " + frameMoved + "/3 static, leaf "
            + leafMoved + " nodes under Door_Player hinge, fitted " + b3.size
            + " at doorway (" + doorCentre.x.ToString("F2") + ", " + doorZ.ToString("F2") + ")");
    }

    // Recursive name search under a loaded model (glTFast nests the
    // scene nodes under Normalize's "ModelRoot" wrapper, so a flat
    // Transform.Find cannot see them).
    private static Transform FindDeep(Transform root, string name)
    {
        if (root == null) return null;
        foreach (Transform child in root)
        {
            if (child.name == name) return child;
            Transform found = FindDeep(child, name);
            if (found != null) return found;
        }
        return null;
    }

    // Every descendant (not the root itself) whose name starts with the
    // prefix — used to collect the Blender door leaf nodes.
    private static void CollectNamedDescendants(Transform root, string prefix,
        System.Collections.Generic.List<Transform> outList)
    {
        if (root == null) return;
        foreach (Transform child in root)
        {
            if (child.name.StartsWith(prefix, System.StringComparison.Ordinal)) outList.Add(child);
            CollectNamedDescendants(child, prefix, outList);
        }
    }

    // A hanging-lamp part must never block the player/camera (Unity
    // colliders are not used by PlayerController, but the camera raycasts
    // them) and must not cast a shadow (same rule as the Round 7 scene
    // lantern, whose parts are all m_CastShadows 0).
    private static void DressLanternPart(GameObject go)
    {
        if (go == null) return;
        Collider c = go.GetComponent<Collider>();
        if (c != null) Destroy(c);
        Renderer r = go.GetComponent<Renderer>();
        if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // ROUND 8 (hut interior lighting): hanging lantern + the room's main
    // light. Same construction language as the Round 7 scene lantern and
    // the chowk lamp (iron rod + wood frame + emissive glass core), all
    // realistic PBR materials already in the project — no new material,
    // no new texture. centre = the glass core position; the rod runs up
    // from the cap to the ceiling above (the caller picks a spot where
    // the pyramid face is ~0.9 m above the cap, so the rod reads as
    // hanging from the roof, not floating). Exactly ONE point light per
    // lantern, shadowless (AddPointLight never enables shadows).
    // ROUND 9: tag / lightName / intensity / range are parameters so a
    // second lantern can reuse this builder without duplicate
    // GameObject names. Defaults keep the original north lantern
    // identical (same part names, same light, 2.0 / 7.5).
    private void BuildHutCeilingLantern(Vector3 centre, string tag = "", string lightName = "HutCeilingLanternLight", float intensity = 2.0f, float range = 7.5f)
    {
        GameObject rod = Box("HutCeilingLantern" + tag + "Rod",
            centre + new Vector3(0f, 0.575f, 0f), new Vector3(0.03f, 0.95f, 0.03f), matLampPole, villageRoot);
        DressLanternPart(rod);
        GameObject cap = Box("HutCeilingLantern" + tag + "Cap",
            centre + new Vector3(0f, 0.10f, 0f), new Vector3(0.24f, 0.05f, 0.24f), matWood, villageRoot);
        DressLanternPart(cap);
        GameObject glass = Sphere("HutCeilingLantern" + tag + "Glass",
            centre, new Vector3(0.15f, 0.15f, 0.15f), matLampGlass, villageRoot);
        DressLanternPart(glass);
        GameObject bas = Box("HutCeilingLantern" + tag + "Base",
            centre + new Vector3(0f, -0.10f, 0f), new Vector3(0.22f, 0.04f, 0.22f), matWood, villageRoot);
        DressLanternPart(bas);
        float p = 0.09f;
        DressLanternPart(Box("HutCeilingLantern" + tag + "PostA",
            centre + new Vector3(p, 0f, p), new Vector3(0.025f, 0.16f, 0.025f), matWood, villageRoot));
        DressLanternPart(Box("HutCeilingLantern" + tag + "PostB",
            centre + new Vector3(-p, 0f, p), new Vector3(0.025f, 0.16f, 0.025f), matWood, villageRoot));
        DressLanternPart(Box("HutCeilingLantern" + tag + "PostC",
            centre + new Vector3(p, 0f, -p), new Vector3(0.025f, 0.16f, 0.025f), matWood, villageRoot));
        DressLanternPart(Box("HutCeilingLantern" + tag + "PostD",
            centre + new Vector3(-p, 0f, -p), new Vector3(0.025f, 0.16f, 0.025f), matWood, villageRoot));
        AddPointLight(lightName, centre,
            new Color(1f, 0.6f, 0.25f), intensity, range);
    }

    private void BuildHouseInterior(Transform root, Vector3 center, float w, float d)
    {
        // Bed spot: the real hospital-bed .glb is placed here in
        // BuildPropsAsync (the primitive bed is gone). Remember the spot
        // so Props can use it whichever house build ran.
        playerBedPos = center + new Vector3(-w / 2f + 1.0f, 0f, -d / 2f + 0.8f);
        // Table + clay pot.
        Box("Table", center + new Vector3(w / 2f - 1.0f, 0.45f, -d / 2f + 0.8f), new Vector3(1.1f, 0.08f, 0.7f), matWood, root);
        Box("TableLeg", center + new Vector3(w / 2f - 1.0f, 0.22f, -d / 2f + 0.8f), new Vector3(0.1f, 0.45f, 0.1f), matWood, root);
        Cylinder("ClayPot", center + new Vector3(w / 2f - 1.0f, 0.75f, d / 2f - 0.8f), new Vector3(0.5f, 0.5f, 0.5f), MakeFlat("PotClay", new Color(0.45f, 0.22f, 0.12f), 0.4f), root);
        // Diya (clay lamp, emissive only — no extra light cost).
        Cylinder("Diya", center + new Vector3(0f, 0.12f, -d / 2f + 0.5f), new Vector3(0.3f, 0.12f, 0.3f), matLampGlass, root);
    }

    // ------------------------------------------------------------------
    // Well + chowk lamp
    // ------------------------------------------------------------------
    private System.Collections.IEnumerator BuildWellAndLampAsync()
    {
        // Real stone well (.glb) at the chowk edge (kept clear of the
        // monster's lane path). Normalised by height (the model includes
        // its roof posts, so it is taller than wide).
        // Placement fix 2026-11-07: the well's west rim (x=-5.5) was
        // tangent to the west fence rail. Now (-4, -3.5): 0.5 m clear.
        Vector3 wellPos = new Vector3(-4f, 0f, -3.5f);
        GameObject well = null;
        yield return GltfModelLoader.LoadModel(
            "old_well_with_hanging_bucket_2_qm9u.glb", villageRoot, "Well",
            wellPos, 0f, 2.4f, GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.FullBounds, g => well = g);
        if (well == null)
        {
            // Primitive fallback (Phase 2 well). Phase 1 real-size table:
            // the well WALL is 0.8 m tall (posts + roof above it are the
            // rest of the structure).
            Cylinder("Well", wellPos + new Vector3(0f, 0.4f, 0f), new Vector3(2.0f, 0.8f, 2.0f), matStone, villageRoot);
            Cylinder("WellWater", wellPos + new Vector3(0f, 0.72f, 0f), new Vector3(1.7f, 0.06f, 1.7f), MakeFlat("WellWater", new Color(0.02f, 0.06f, 0.09f), 0.9f), villageRoot);
            Cylinder("WellPostA", wellPos + new Vector3(-0.9f, 1.6f, 0f), new Vector3(0.18f, 2.2f, 0.18f), matWood, villageRoot);
            Cylinder("WellPostB", wellPos + new Vector3(0.9f, 1.6f, 0f), new Vector3(0.18f, 2.2f, 0.18f), matWood, villageRoot);
            GameObject wellRoof = Box("WellRoof", wellPos + new Vector3(0f, 2.8f, 0f), new Vector3(2.6f, 0.12f, 1.8f), matRoof, villageRoot);
            wellRoof.transform.rotation = Quaternion.Euler(0f, 0f, 12f);
            // Crossed wood beams under the well roof.
            GameObject beamA = Box("WellBeamA", wellPos + new Vector3(0f, 2.62f, 0f), new Vector3(2.4f, 0.12f, 0.12f), matWood, villageRoot);
            beamA.transform.rotation = Quaternion.Euler(0f, 0f, 10f);
            GameObject beamB = Box("WellBeamB", wellPos + new Vector3(0f, 2.62f, 0f), new Vector3(0.12f, 0.12f, 1.7f), matWood, villageRoot);
            beamB.transform.rotation = Quaternion.Euler(10f, 0f, 0f);
            Block(wellPos + new Vector3(0f, 0.4f, 0f), new Vector3(2.2f, 0.9f, 2.2f));
        }
        else
        {
            // VILLAGE GRAPHICS ROUND (2026-12-04): the real well floats
            // ~0.35 m — see FixWellGrounding below.
            FixWellGrounding(well);
        }

        // Food pickup (crate) next to the well.
        foodPickup = MakePickup("Pickup_Food", wellPos + new Vector3(1.9f, 0.3f, 1.2f), "Khana", new Vector3(0.65f, 0.6f, 0.65f));

        // Fix-push P2-18b: 3 more pickups, same Pickup system as the food
        // crate — water by the handpump, medicine inside Nilesh's house,
        // battery by the chowk lamp.
        // PHONE-VIDEO FIX 2026-11-09: was (5, 10.2) — INSIDE House_2
        // (11.5 m wide, x[3.22,14.78] z[2.23,13.77]), unreachable. Now
        // by the handpump as intended, west of House_2.
        waterPickup = MakePickup("Pickup_Water", new Vector3(2.3f, 0.3f, 9f), "Paani");
        // Phase 2 collision fix (audit O6): the medicine crate sat ON
        // the hospital bed ((-10.5, 5) vs bed centre (-10.5, 4.8)).
        // Now (-8.2, 6.8): inside the house's north-east corner, clear
        // of the bed, the table and the door swing.
        medicinePickup = MakePickup("Pickup_Medicine", new Vector3(-8.2f, 0.3f, 6.8f), "Dawai");
        batteryPickup = MakePickup("Pickup_Battery", new Vector3(1.2f, 0.3f, 2.8f), "Battery");

        // Chowk lamp: pole + warm flickering point light + glow.
        // Phase 2: the old 0.5 m emissive head read as a pale yellow
        // cube in daylight (screenshot). Smaller glass (0.34 m) inside
        // a dark cap + base frame, so it reads as a lantern, not a box.
        // OVERNIGHT R1: still read as "black pole + yellow cube" by day
        // (audit) — the head was a solid emissive box and the pole
        // near-black iron. Now the pole/cap/base are weathered grey-brown
        // iron (matLampPole) and the head is the same iron frame; only
        // the small bulb sphere inside stays emissive glass.
        Vector3 lampPos = new Vector3(2.5f, 0f, 1.5f);
        Cylinder("LampPole", lampPos + new Vector3(0f, 1.6f, 0f), new Vector3(0.22f, 3.2f, 0.22f), matLampPole, villageRoot);
        Box("LampHead", lampPos + new Vector3(0f, 3.3f, 0f), new Vector3(0.34f, 0.3f, 0.34f), matLampPole, villageRoot);
        Box("LampCap", lampPos + new Vector3(0f, 3.5f, 0f), new Vector3(0.44f, 0.08f, 0.44f), matLampPole, villageRoot);
        Box("LampBase", lampPos + new Vector3(0f, 3.12f, 0f), new Vector3(0.4f, 0.06f, 0.4f), matLampPole, villageRoot);
        GameObject bulb = Sphere("LampBulb", lampPos + new Vector3(0f, 3.28f, 0f), new Vector3(0.22f, 0.22f, 0.22f), matLampGlass, villageRoot);
        Destroy(bulb.GetComponent<Collider>());
        GameObject lightGO = new GameObject("LampLight");
        lightGO.transform.SetParent(villageRoot, false);
        lightGO.transform.position = lampPos + new Vector3(0f, 3.2f, 0f);
        lampLight = lightGO.AddComponent<Light>();
        lampLight.type = LightType.Point;
        lampLight.color = new Color(1f, 0.75f, 0.4f);
        lampLight.intensity = 1.4f;
        lampLight.range = 10f;
        lampGlow = MakeGlowQuad("LampGlow", lampPos + new Vector3(0f, 3.3f, 0f), 2.2f, new Color(1f, 0.7f, 0.3f, 0.55f));
        Block(lampPos + new Vector3(0f, 1.6f, 0f), new Vector3(0.4f, 3.2f, 0.4f));

        // PHASE 10 (Worker D): wet rain puddles on the lanes (see
        // BuildRainPuddles) — flat quads on the ground, no collider
        // (the player walks through puddles), no planar reflection.
        BuildRainPuddles();
    }

    // VILLAGE GRAPHICS ROUND (2026-12-04): the old_well GLB floats
    // ~0.35 m. Measured from the file itself (vertex histogram of
    // old_well_with_hanging_bucket_2_qm9u.glb): the single mesh spans
    // raw y -174.9..1028.4; only 50 verts sit below y=0 — the hanging
    // bucket, bottom ring at raw y=-174.9 — while the stone wall base
    // starts at raw y=2.6. Normalised ByHeight 2.4 (scale 2.4/1203.36
    // = 0.001995) the loader grounds on the bucket, so the wall base
    // sits (2.6 + 174.9) * 0.001995 = 0.354 m above the ground. Sink so
    // the WALL BASE sits at -0.05 (the bucket bottom drops to -0.40,
    // underground inside the shaft — invisible). The loader already
    // registered the FullBounds block before this callback, so the stale
    // pre-sink bounds are unregistered and the sunk bounds registered
    // (an exact-match miss would only leave a second overlapping block
    // on the same spot — the well stays blocked either way).
    private static void FixWellGrounding(GameObject well)
    {
        if (well == null) return;
        const float kWellBucketDrop = 0.354f; // measured, see above
        Bounds before = GetWorldBounds(well);
        well.transform.position -= Vector3.up * (kWellBucketDrop + 0.05f);
        Bounds after = GetWorldBounds(well);
        VillageColliders.Unregister(before);
        VillageColliders.Register(after);
        Debug.Log("[Village] Well grounded: wall base at -0.05 (was +0.35), bucket min.y "
            + after.min.y.ToString("0.00") + " (underground)");
    }

    // PHASE 10 (Worker D): wet rain puddles — flat quads on the
    // ground (the expansion pond's construction: BuildQuadMesh
    // rotated +90 deg X, y = 0.02), dark + glassy so the chowk lamp
    // and moon specular read as wet ground. NO planar reflection
    // (too expensive), NO new models, NO collider (walkable — the
    // player walks THROUGH a puddle, not around it).
    // Names are RainPuddle1..3 — never "Puddle" / "WaterPuddle"
    // (both names are banned by ScreenshotTest (a2): the old opaque
    // discs). One sits just south of the chowk lamp so the lamp
    // glints on it; the other two sit on the north lane / chowk in
    // the lane-night camera's view. Spots are clear of pickups:
    // RainPuddle1 (x 1.4-3.6) misses the Battery pickup at (1.2,
    // 2.8); RainPuddle2 (z 6.35-7.65) misses the handpump / Water
    // pickup at z = 9; RainPuddle3 (x -1.3-0.3, z -1.6--0.4) misses
    // the Food pickup at (-2.1, -2.3) and the well rim (x -5--3).
    private void BuildRainPuddles()
    {
        if (_rainPuddleMat == null)
        {
            _rainPuddleMat = MakeRainPuddleMaterial();
            if (_rainPuddleMat == null) return;
        }
        BuildRainPuddle("RainPuddle1", new Vector3(2.5f, 0.02f, 3.4f), new Vector3(2.2f, 1.6f, 1f));
        BuildRainPuddle("RainPuddle2", new Vector3(0.5f, 0.02f, 7.0f), new Vector3(1.8f, 1.3f, 1f));
        BuildRainPuddle("RainPuddle3", new Vector3(-0.5f, 0.02f, -1.0f), new Vector3(1.6f, 1.2f, 1f));
    }

    private void BuildRainPuddle(string name, Vector3 pos, Vector3 scale)
    {
        GameObject puddle = new GameObject(name);
        puddle.transform.SetParent(villageRoot, false);
        puddle.transform.position = pos;
        puddle.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        puddle.transform.localScale = scale;
        MeshFilter mf = puddle.AddComponent<MeshFilter>();
        mf.mesh = BuildQuadMesh();
        MeshRenderer mr = puddle.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _rainPuddleMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // PHASE 10 (Worker D): rain-puddle material — URP Lit,
    // transparent, near-black blue, smoothness 1.0 (the lamp + moon
    // specular IS the "reflection": no probe, no planar pass), a
    // little metallic so the glint reads. The old MakeWaterMaterial
    // is NOT reused: its pale (0.12, 0.17, 0.25, 0.7) colour reads
    // as a light stain at night, not dark standing water. The
    // MATERIAL name "RainPuddle" is not a GameObject name, so it
    // cannot trip the ScreenshotTest (a2) bans on "Puddle" /
    // "WaterPuddle" objects.
    private Material MakeRainPuddleMaterial()
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for RainPuddle");
            return null;
        }
        Material m = new Material(s);
        m.name = "RainPuddle";
        m.color = new Color(0.05f, 0.06f, 0.10f, 0.82f);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_ALPHABLEND_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
        m.SetFloat("_Metallic", 0.15f);
        m.SetFloat("_Glossiness", 1f);
        m.SetFloat("_Smoothness", 1f);
        m.SetFloat("_Cull", 0f); // double-sided: the flat quad must read from above
        m.enableInstancing = true;
        Texture2D ripple = Tex("brown_mud_dry_nor_gl_1k");
        if (ripple != null)
        {
            m.SetTexture("_BumpMap", ripple);
            m.SetFloat("_BumpScale", 0.3f);
            m.EnableKeyword("_NORMALMAP");
        }
        return m;
    }

    // ------------------------------------------------------------------
    // Field, jungle, fences, props, moon
    // ------------------------------------------------------------------
    private void BuildField()
    {
        // Crop field, north-east of the chowk.
        Vector3 fieldPos = new Vector3(10f, 0f, 16f);
        GameObject field = Box("Field", fieldPos + new Vector3(0f, 0.02f, 0f), new Vector3(10f, 0.06f, 6f), matGrass, villageRoot);
        Destroy(field.GetComponent<Collider>());

        // Crop rows: TEXTURED crossed-plane wheat (fix pass 2026-11-08).
        // The box stalks (0.14 m columns + box heads) still read as
        // primitive columns at night. Each plant is now two crossed
        // quads (X-shape, 0.7 x 0.9 m) with the wheat_plant cutout
        // texture — a real stalk + grain head silhouette that reads as
        // wheat from any angle, in the same 6x14 dense layout.
        if (cropPlantMat == null) cropPlantMat = MakeCropPlantMaterial();
        if (cropPlantMesh == null) cropPlantMesh = BuildCropPlantMesh();
        if (cropPlantMat != null && cropPlantMesh != null)
        {
            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 14; c++)
                {
                    float jx = ((r * 3 + c * 5) % 5 - 2) * 0.06f;
                    float jz = ((r * 11 + c * 7) % 5 - 2) * 0.06f;
                    float yaw = (r * 31 + c * 17) % 360;
                    float s = 0.85f + ((r * 7 + c * 13) % 5) * 0.07f;
                    Vector3 p = fieldPos + new Vector3(-4.55f + c * 0.7f + jx, 0.02f, -2.2f + r * 0.85f + jz);
                    GameObject plant = new GameObject("CropPlant");
                    plant.transform.SetParent(villageRoot, false);
                    plant.transform.position = p;
                    plant.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    plant.transform.localScale = new Vector3(s, s, s);
                    MeshFilter mf = plant.AddComponent<MeshFilter>();
                    mf.sharedMesh = cropPlantMesh;
                    MeshRenderer mr = plant.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = cropPlantMat;
                }
            }
        }
    }

    private System.Collections.IEnumerator BuildJungleAndFencesAsync()
    {
        // Inner trees: REAL models first — they are also the clone sources
        // for the jungle-edge ring (clones share meshes/materials, so the
        // ring costs no extra texture memory).
        // Phase 1 real-size table: mango 9 m, banyan 13 m, palm 10 m.
        // The old heights (6/7/5 m) made the jungle read as shrubs next
        // to the 10 m temple.
        // Phase 2 collision fixes (audit O5/O9/O10): the mango's trunk
        // sat 0.5 m off the clinic's west wall, the banyan's canopy
        // overhung the haveli's north face, and the palm's trunk sat on
        // the dock's edge. All three move clear; the mango + banyan +
        // chinaberry leaf meshes were also restored from the original
        // files this pass (their canopies were decimated 87-94%).
        GameObject mango = null, banyan = null; // ROUND 5b: palm var dropped (hero + ring palms removed).
        yield return LoadRealTree("mango_tree_3_sl11.glb", "Tree_Mango",
            new Vector3(-18f, 0f, -5f), 9f, GltfModelLoader.ColliderMode.Trunk, g => mango = g, 0.2f);
        // Replacement 2026-11-07: Chinese Banyan, 111k tris with real
        // aerial roots (the old 3.2k-tri banyan + its 35 m base disc are gone).
        // PHASE 11 (2026-12-05, banyan layout fix): MOVED (19, 5) -> (3.5, 19.5),
        // to the north lane by the gate. The (19, 5) spot has NO ground-level
        // sightline (Phase 10: 48/49, the one open failure — west = House_2 +
        // haveli, south = haveli, east/north = the jungle-ring wall), and the
        // Phase 10 proposal (19, 13.8) is unbuildable: the trunk lands INSIDE
        // the AngkorTemple footprint (21, 12; 6.04 x 4.61 m at yaw -90 — the
        // trunk at (19, 13.8) is 0.30 m inside its west face), so every south
        // ray would cross 9 m of stone. The new spot is the north-lane tree
        // by the gate: trunk clear of the Gate (2.14 m), the HeroCar
        // (2.78 m) and Field_3 (4.16 m); the two north-ring clones that
        // engulf it are kept out below, and the hero canopy itself
        // (11.4 m wide, x -2.2..9.2) plugs the gap at the gate. House_2
        // is NOT moved: the move was only needed for the (19, 13.8) ray
        // window, and it would leave House_2's south wall 0.03 m from the
        // Cart at (5, 0.5). See village-phase11/banyan/NOTES.md for the
        // full geometry (12/288 honest passing poses, best 0.956).
        yield return LoadRealTree("chinese_banyan_ficus_microcarpa_9_tpa1.glb", "Tree_Banyan",
            new Vector3(3.5f, 0f, 19.5f), 13f, GltfModelLoader.ColliderMode.Trunk, g => banyan = g, 0.2f);
        // ROUND 5 (final chance): the hero palm is REMOVED, not replaced.
        // Its trunk is stacked flat yellow plates IN the model geometry
        // (verified in the .glb: a single trunk mesh of ringed plates) —
        // repainting cannot fix the shape, and no free realistic palm
        // .glb passes verification this round (searched Poly Haven,
        // GitHub, itch.io, Tripo, Meshy, free3d, CGTrader, Sketchfab,
        // Quaternius — the one downloadable candidate failed; everything
        // else needs a login, is low-poly/cartoon, or is paid). The palm
        // stood at (-1, 16.5), right on the spawn path, so it was the
        // worst offender in the user's phone videos. The jungle ring
        // keeps its far-variant palms (palm_far, distant, small on
        // screen). If a verified realistic palm is found later, restore
        // this call with the new file.
        // yield return LoadRealTree("realistic_palm_tree_free_8_k8rm.glb", "Tree_Palm",
        //     new Vector3(-1f, 0f, 16.5f), 10f, GltfModelLoader.ColliderMode.FullBounds,
        //     g => { palm = g; FixPalmMaterials(g); });
        // Phase 2 REMOVED: trees_25_wae0 "Tree_Pack" (was (-18,-18), 8 m).
        // Its three materials are flat colours with NO textures and
        // single-sided (doubleSided=false) — a cartoon-style cluster
        // that clashed with every PBR tree, and its spread clipped the
        // school's corner (audit O7). The SW corner is already covered
        // by the jungle ring; nothing replaces it.

        // Jungle edge: REAL tree clones ringing the village. The old
        // primitive blob trees (BuildTree) are gone — user ordered no
        // cartoon. Same ring positions as before, sources round-robin.
        // PERF 2026-11-08: the ring used to clone the full-detail trees 36x
        // (~3 M triangles). It now clones dedicated far-distance variants
        // (~3k tris each, 256 px KTX2 textures, made offline with
        // gltf-transform), and materials have GPU instancing on.
        // ROUND 4 (pop-in): the LODGroup that used to cull a clone when
        // it was tiny on screen is GONE — it made ring trees wink in/out
        // as the camera panned. If a far variant fails to load, the near
        // tree is used as before.
        GameObject mangoFar = null, banyanFar = null;
        Vector3 hidden = new Vector3(0f, 0f, -80f);
        yield return GltfModelLoader.LoadModel("mango_tree_far.glb", villageRoot, "Tree_MangoFar", hidden, 0f, 9f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None, g => mangoFar = g);
        yield return GltfModelLoader.LoadModel("banyan_far.glb", villageRoot, "Tree_BanyanFar", hidden, 0f, 13f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None, g => banyanFar = g);
        // ROUND 5b: the ring palm is REMOVED, not replaced — same broken
        // model as the hero palm. FixPalmMaterials DOES apply (CI log
        // proves 3 mats, baseMap=True) yet the fronds render BLACK on
        // Vulkan (emulator) while green in the CI editor: a renderer
        // difference no material tweak fixes. No verified replacement
        // exists (Round 5 search: Poly Haven has no palm, the rest are
        // low-poly/banned/paid/login-walled). The ring is mango/banyan
        // only now; restore a palm here if a verified one is found.
        // yield return GltfModelLoader.LoadModel("palm_far.glb", villageRoot, "Tree_PalmFar", hidden, 0f, 10f,
        //     GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None, g => palmFar = g);
        GameObject[] ringSources = new GameObject[] {
            mangoFar != null ? mangoFar : mango,
            banyanFar != null ? banyanFar : banyan };
        foreach (GameObject rs in ringSources)
        {
            if (rs == null) continue;
            foreach (Renderer r in rs.GetComponentsInChildren<Renderer>())
                foreach (Material m in r.sharedMaterials)
                    if (m != null) m.enableInstancing = true;
        }
        // PHASE 6 — RING CHUNKING. The player is already moving when this
        // runs (the core gate opened before the STREAM group), so the whole
        // ring landing in one main-thread burst was a hitch. Yield one
        // frame every 8 clones. ringIndex counts CloneRingTree CALLS
        // (it increments even for keep-out skips), so the chunk boundary
        // is deterministic; positions, order, scales, keep-outs and names
        // are exactly as before. 72 calls total (36 ring 1 + 36 ring 2).
        int ringIndex = 0;
        Debug.Log("[Village] Ring streaming start: 72 clone slots, 8 per frame");
        for (int x = -20; x <= 20; x += 4)
        {
            CloneRingTree(ringSources, ringIndex++, new Vector3(x, 0f, -21f));
            if (ringIndex % 8 == 0) yield return null;
            CloneRingTree(ringSources, ringIndex++, new Vector3(x, 0f, 21f));
            if (ringIndex % 8 == 0) yield return null;
        }
        for (int z = -16; z <= 16; z += 5)
        {
            CloneRingTree(ringSources, ringIndex++, new Vector3(-21f, 0f, z));
            if (ringIndex % 8 == 0) yield return null;
            CloneRingTree(ringSources, ringIndex++, new Vector3(21f, 0f, z));
            if (ringIndex % 8 == 0) yield return null;
        }
        // ROUND 5b: second, sparser ring at ~30 m — cheap horizon
        // dressing. The first ring sits at 21 m and beyond it the bare
        // ground plane runs to the fog fade (~100 m), which reads as a
        // flat brown horizon in every wide shot. A second tree line at
        // 30 m (mango/banyan only — no palms left) breaks the band.
        // Deterministic radial jitter so it does not read as a fence
        // line; same keep-out rules as the first ring (CloneRingTree).
        for (int x = -30; x <= 30; x += 6)
        {
            float j = ((ringIndex % 3) - 1) * 1.5f;
            CloneRingTree(ringSources, ringIndex++, new Vector3(x, 0f, -30f + j));
            if (ringIndex % 8 == 0) yield return null;
            CloneRingTree(ringSources, ringIndex++, new Vector3(x, 0f, 30f - j));
            if (ringIndex % 8 == 0) yield return null;
        }
        for (int z = -24; z <= 24; z += 8)
        {
            float j = ((ringIndex % 3) - 1) * 1.5f;
            CloneRingTree(ringSources, ringIndex++, new Vector3(-30f + j, 0f, z));
            if (ringIndex % 8 == 0) yield return null;
            CloneRingTree(ringSources, ringIndex++, new Vector3(30f - j, 0f, z));
            if (ringIndex % 8 == 0) yield return null;
        }
        Debug.Log("[Village] Ring streaming done: " + ringIndex + " clone slots");

        // The far sources were only templates for the ring clones.
        if (mangoFar != null) mangoFar.SetActive(false);
        if (banyanFar != null) banyanFar.SetActive(false);

        // Wood fences along the main lane: posts + two rails per segment.
        // VILLAGE GRAPHICS ROUND (2026-12-04): the west fence NO LONGER
        // runs its full length. House_3's TRUE footprint is 8.18x7.26 m
        // (measured from thatched_hut_stealth86_50k.glb, not the 6.0x5.0
        // the fence was placed against), so its east wall crosses x=-5.5
        // at z=-5.30 and the rail ran INSIDE the house for z -12.07..
        // -5.31. The fence now runs only where it clears the wall: from
        // z=-4.9 northward (rail face 0.22 m clear of the wall at the
        // closest point), and the whole west run shifts east to x=-5.3
        // (0.30 m clear of House_9's east edge at -5.75, 0.43 m clear of
        // the well's west rim at -4.72). The house wall itself is the
        // boundary along the deleted stretch. NOT jogged east around the
        // house: a jog at x=-4.0 would put a block 0.35 m from the
        // monster lair (-3.5,-10.5) and fail ColliderTest's
        // CanMoveTo(-3.5,-12) gap point.
        BuildFenceSegment(new Vector3(-5.3f, 0f, -4.55f), 0.7f);
        BuildFenceSegment(new Vector3(-5.3f, 0f, -2.4f), 2.8f);
        BuildFenceSegment(new Vector3(-5.3f, 0f, 0.8f), 2.8f);
        for (int i = 0; i < 4; i++)
        {
            BuildFenceSegment(new Vector3(5.5f, 0f, 10f + i * 3.0f), 2.6f);
        }
    }

    private System.Collections.IEnumerator LoadRealTree(
        string file, string goName, Vector3 pos, float height,
        GltfModelLoader.ColliderMode colMode, System.Action<GameObject> onDone,
        float lod1TransitionHeight = 0f)
    {
        GameObject t = null;
        yield return GltfModelLoader.LoadModel(
            file, villageRoot, goName, pos, 0f, height,
            GltfModelLoader.NormalizeMode.ByHeight, colMode, g => t = g);
        if (t == null)
        {
            // Real tree failed to load — leave the spot empty. Never fall
            // back to a primitive blob tree (user ordered no cartoon).
            Debug.LogWarning("[Village] Real tree failed to load, skipped: " + file);
            if (onDone != null) onDone(null);
            yield break;
        }
        // (Old banyan disc workaround REMOVED 2026-11-07: the old Sketchfab
        // banyan carried a 35 m base disc "pDisc1" that had to be hidden.
        // The replacement Chinese Banyan has real aerial roots and no
        // base disc, so there is nothing to hide.)
        if (lod1TransitionHeight > 0f)
            yield return AttachLod(t, file, height, GltfModelLoader.NormalizeMode.ByHeight, lod1TransitionHeight);
        if (onDone != null) onDone(t);
    }

    // PHASE 4 (2026-12-04): LOD wiring. Loads a decimated variant
    // "<basename>_lod1.glb" from the same Models folder IF the file
    // exists, and attaches a 2-level LODGroup (LOD0 = full model,
    // LOD1 = decimated). There is deliberately NO cull level: Round 4
    // proved a single-LOD culling setup makes ring trees wink in/out.
    // SCOPE (asset worker, 2026-12-04): _lod1 variants exist only for
    // mango_tree_3_sl11, chinese_banyan_ficus_microcarpa_9_tpa1,
    // realistic_palm_tree_free_8_k8rm, realistic_hd_chinaberry_tree_1330_83_1wiy,
    // hindu_temple_88_62er and meshy_haveli_86_hvl. The *_far files get
    // NO _lod1 (already low-poly) and are NOT wired here — the jungle
    // ring clones stay LOD-free, exactly as Round 4 left them. The palm
    // has no live call site (hero palm removed, Round 5), so its _lod1
    // has nothing to attach to until the palm is restored.
    // The LOD1 load is a QUIET probe (GltfModelLoader quiet flag): a
    // missing file is the normal case today (no _lod1 files exist at
    // HEAD) and must not log, warn, or change behaviour — absent file
    // means no LODGroup, no error, no log spam. Colliders register
    // from LOD0 only: the loader registers them during the LOD0 load,
    // before this runs, and the LOD1 load uses ColliderMode.None. The
    // LOD1 content nests under the holder (holder/LOD1), so no new root
    // name appears and CameraFollow's hardcoded occluder list keeps
    // working (its bounds encapsulation just also covers the LOD1
    // child, same footprint). NOTE — PopInTest asserts ZERO LODGroups
    // under the village root: dormant today (no _lod1 files), but the
    // moment a _lod1 file lands, that test MUST be updated to allow
    // 2-level non-culling groups, or this wiring must come out. See
    // NOTES.md. Edge case: if a far variant ever fails to load, the
    // hero tree becomes the ring source and its clones inherit the
    // hero's LODGroup (Unity remaps the renderer lists on Instantiate)
    // — same 2-level, no-cull setup, so no wink.
    private System.Collections.IEnumerator AttachLod(
        GameObject holder, string file, float size,
        GltfModelLoader.NormalizeMode normMode, float lod1TransitionHeight)
    {
        if (holder == null || lod1TransitionHeight <= 0f) yield break;
        if (holder.GetComponent<LODGroup>() != null) yield break; // already wired (cache-clone path)
        string lod1File = file.EndsWith(".glb")
            ? file.Substring(0, file.Length - 4) + "_lod1.glb"
            : file + "_lod1.glb";
        GameObject tmp = null;
        yield return GltfModelLoader.LoadModel(
            lod1File, holder.transform.parent, holder.name + "_Lod1Tmp",
            holder.transform.position, holder.transform.rotation.eulerAngles.y,
            size, normMode, GltfModelLoader.ColliderMode.None, g => tmp = g,
            respectDeadline: true, quiet: true);
        if (tmp == null) yield break; // no _lod1 file — identical to today, silently
        // Reparent the decimated content under the holder. Both holders
        // were normalised to the same target size at the same position
        // with the same yaw, so worldPositionStays=false keeps the
        // content exactly where the loader put it.
        GameObject lod1 = new GameObject("LOD1");
        lod1.transform.SetParent(holder.transform, false);
        while (tmp.transform.childCount > 0)
            tmp.transform.GetChild(0).SetParent(lod1.transform, false);
        Object.Destroy(tmp);
        Renderer[] lod1Renderers = lod1.GetComponentsInChildren<Renderer>();
        if (lod1Renderers.Length == 0)
        {
            Object.Destroy(lod1);
            yield break;
        }
        System.Collections.Generic.List<Renderer> lod0List =
            new System.Collections.Generic.List<Renderer>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
            if (!r.transform.IsChildOf(lod1.transform)) lod0List.Add(r);
        if (lod0List.Count == 0)
        {
            Object.Destroy(lod1);
            yield break;
        }
        LODGroup lg = holder.AddComponent<LODGroup>();
        lg.SetLODs(new LOD[]
        {
            new LOD(lod1TransitionHeight, lod0List.ToArray()),
            new LOD(0f, lod1Renderers),
        });
        Debug.Log("[Village] LOD attached: " + holder.name + " (LOD1: " + lod1File + ", transition " + lod1TransitionHeight.ToString("F2") + ")");
    }

    // Clone one of the loaded real trees onto the jungle-edge ring.
    // Clones share the source's meshes/materials (no extra texture
    // memory). Deterministic yaw + scale jitter so clones are not clones.
    // Phase 2 collision fix (audit O2/O3/O4): a ring tree used to grow
    // THROUGH the gate arch at (0, 21) and two flanked the Angkor temple
    // at (21, 12). Clones whose trunk would land inside a landmark's
    // clearance are skipped — a missing ring tree reads as a gap in the
    // jungle, a tree through a gateway reads as a bug. (The third
    // keep-out, the dock at (-7, 19), is gone with the dock — Phase 4.)
    private void CloneRingTree(GameObject[] sources, int index, Vector3 pos)
    {
        // PHASE 6 — HOUSE_7/8 WEST CLEARING. The ring-1 west line
        // (x=-21) runs 0.46-1.7 m from the west walls of House_7
        // (-20.54) and House_8 (-20.36), and the mango crowns
        // (~4.6-5.2 m radius) overhang both houses' west faces down to
        // ~1 m — the hero-scale shot (shot 21) photographed leaves, and
        // the player walking to House_7's west side walks INTO the
        // crown. Skip the three west ring-1 clones whose crowns
        // overhang the houses ((-21,9), (-21,4), (-21,-1)); r=2.0
        // skips exactly those positions (neighbours on the line are
        // 5 m away, ring 2 is 7.5+ m away). A clearing behind the two
        // western houses, not a gap in the jungle — the ring still
        // reads as a wall.
        // PHASE 6 FIXUP (2026-12-05, CI run 47416580173 attempt 2):
        // the (-21,14) ring-1 mango ALSO covers House_7's NW top
        // corner — its LIVE radius is 5.83 m (the yaw-rotated AABB
        // inflates the crown ~30% over the unrotated GLB measure), so
        // the corner ray's closest approach (4.72 m) is inside it at
        // every standoff. Skip it too; the west camera at camDist 4.2
        // then clears ring 2 (6.76 m > 5.87 m) and the shot is taken.
        // PHASE 7 (2026-12-05, size-mango): the (-21,-6) ring-1 mango
        // ALSO goes — its LIVE canopy radius is 7.02 m (Phase 6 CI log)
        // and its sphere ENGULFS the hero mango at (-18,-5): the trunks
        // are 3.16 m apart, so the two crowns interpenetrate and no
        // camera pose can ever photograph the mango while it stands
        // (every view ray ends inside the sphere). The hero mango IS
        // the west tree there; the ring clone duplicates it 3 m away.
        // PHASE 10 FIXUP 5 (2026-12-05, CI run 47488662227 attempt 2):
        // the (21, 4) ring-1 banyan ALSO goes — same defect as the
        // Phase 7 mango: its LIVE canopy radius is 6.87 m and its trunk
        // stands 2.24 m from the hero banyan at (19, 5), so the sphere
        // ENGULFS the hero tree and no camera pose can ever photograph
        // it (every view ray ends inside the sphere — 129/144 banyan
        // poses rejected by PoseClear in that run). The hero banyan IS
        // the east tree there; the ring clone duplicates it 2 m away.
        // r=2.0 skips exactly that slot (neighbours on the line are
        // 5 m away; (21, 9) and (21, 14) are already skipped by the
        // temple keep-out above).
        // PHASE 10 FIXUP 6 (2026-12-05, CI run 47491942689): the
        // (21, -1) ring-1 banyan ALSO goes — its LIVE canopy radius is
        // 7.39 m and its trunk stands 6.32 m from the hero banyan at
        // (19, 5), so the hero tree's trunk is INSIDE its sphere and
        // every view ray ending at the hero tree is rejected (the
        // (21, 4) keep-out alone left 123/144 poses PoseClear-rejected,
        // mostly on this sphere). Same precedent as the mango and the
        // (21, 4) banyan. r=2.0 skips exactly that slot (neighbours on
        // the line are 5 m away). The (21, -6) clone stays: its sphere
        // (r 5.88 m, 11.2 m away) does not engulf the hero tree, it only
        // blocks some south cameras, which PoseClear rejects per-pose.
        // (Phase 11: the hero banyan has since moved to (3.5, 19.5) — the
        // "(19, 5)" above is the Phase 10 position, kept as history.)
        // PHASE 11 (2026-12-05, banyan layout fix): the (4, 21) and
        // (8, 21) ring-1 banyans ALSO go — the hero banyan now stands at
        // (3.5, 19.5), 1.5 m south of the north ring line, and both clones
        // engulf it: (4, 21) stands 1.58 m from the trunk (live radius
        // ~6.7 m) and (8, 21) stands 4.74 m away (live radius ~5.9 m), so
        // the trunk and the tree's mid-height point sit inside both
        // spheres and no ground pose can photograph it. Same r=2.0
        // precedent (neighbours on the north line are 4 m away, so each
        // keep-out skips exactly one slot). The next north clone,
        // (12, 21), stays: 8.63 m away vs ~7.5 m radius (1.11 m clear on
        // measured radii; 0.08 m on the pessimistic max — if CI's live
        // radius ever exceeds ~8.6 m, add (12, 21) the same way). The
        // (21, 4) / (21, -1) keep-outs above STAY even though the hero
        // tree no longer stands at (19, 5): they cost two east-ring
        // clones and the wall still reads solid; restoring them is a
        // separate decision, not part of this move.
        Vector3[] keepOut = new Vector3[]
        {
            new Vector3(0f, 0f, 20.5f), new Vector3(21f, 0f, 12f),
            new Vector3(-21f, 0f, 9f), new Vector3(-21f, 0f, 4f), new Vector3(-21f, 0f, -1f),
            new Vector3(-21f, 0f, 14f), new Vector3(-21f, 0f, -6f),
            new Vector3(21f, 0f, 4f), new Vector3(21f, 0f, -1f),
            new Vector3(4f, 0f, 21f), new Vector3(8f, 0f, 21f),
        };
        float[] keepOutR = new float[] { 3.5f, 4.5f, 2.0f, 2.0f, 2.0f, 2.0f, 2.0f, 2.0f, 2.0f, 2.0f, 2.0f };
        for (int k = 0; k < keepOut.Length; k++)
        {
            float dx = pos.x - keepOut[k].x, dz = pos.z - keepOut[k].z;
            if (dx * dx + dz * dz < keepOutR[k] * keepOutR[k]) return;
        }
        GameObject src = null;
        for (int k = 0; k < sources.Length; k++)
        {
            GameObject cand = sources[(index + k) % sources.Length];
            if (cand != null) { src = cand; break; }
        }
        if (src == null) return;
        GameObject c = Object.Instantiate(src, villageRoot);
        c.name = src.name + "_Ring";
        c.transform.position = pos;
        c.transform.rotation = Quaternion.Euler(0f, (index * 47) % 360, 0f);
        float s = 0.9f + (index % 3) * 0.12f;
        c.transform.localScale = src.transform.localScale * s;
        c.SetActive(true);
        // ROUND 5 (lag): ring trees are distant far-variants — rendering
        // each one into the shadow map costs a draw call for almost no
        // visible gain (their shadows fall outside the play area). Shadow
        // casting stays ON for the hero trees, houses and props inside
        // the village. This is per-RENDERER, so the shared materials and
        // GPU instancing are untouched. (No LODGroup here — Round 4
        // proved a culling LOD makes ring trees wink in/out.)
        foreach (Renderer r in c.GetComponentsInChildren<Renderer>())
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        // ROUND 4 (pop-in): NO LODGroup here. A single LOD at 0.025
        // culls the whole tree when it covers < 2.5% of the screen, so
        // ring trees winked in/out as the camera panned — the "village
        // appears/disappears" bug. The ring already uses dedicated
        // ~3k-tri far variants, so ~36 trees staying rendered costs
        // ~108k tris total — trivial. Never a single-LOD setup whose
        // only next step is "culled".
        Block(pos + new Vector3(0f, 1.1f, 0f), new Vector3(0.6f, 2.2f, 0.6f));
    }

    private void BuildFenceSegment(Vector3 pos, float length)
    {
        float half = length / 2f;
        Box("FencePostA", pos + new Vector3(0f, 0.6f, -half), new Vector3(0.16f, 1.2f, 0.16f), matWood, villageRoot);
        Box("FencePostB", pos + new Vector3(0f, 0.6f, half), new Vector3(0.16f, 1.2f, 0.16f), matWood, villageRoot);
        Box("FenceRailTop", pos + new Vector3(0f, 0.95f, 0f), new Vector3(0.09f, 0.12f, length), matWood, villageRoot);
        Box("FenceRailLow", pos + new Vector3(0f, 0.45f, 0f), new Vector3(0.09f, 0.12f, length), matWood, villageRoot);
        Block(pos + new Vector3(0f, 0.55f, 0f), new Vector3(0.3f, 1.1f, length));
    }

    // Phase 3: props + animals are REAL Sketchfab models now. A model
    // that fails to load is simply skipped (decorative — no fallback).
    // NOTE: the charpai .glb is deliberately NOT placed — its file carries
    // a stray 911-unit "bake" plane that would render as a huge flat slab.
    // Fix-push P0-4: the file was deleted from the project (backed up in
    // fix-backups/) since nothing referenced it.
    private System.Collections.IEnumerator BuildPropsAsync()
    {
        // Vehicles / big props.
        // Phase 1 real-size table: carts, car and tractor are scaled by
        // HEIGHT now (a car is 1.5 m tall, not 3 m long — the old ByWidth
        // sizes made the Ambassador 1.4 m tall and the tractor 2.8 m).
        // PHONE-VIDEO FIX 2026-11-09: was (5.5, 3) — INSIDE House_2
        // (11.5 m wide, x[3.22,14.78] z[2.23,13.77]). Now south of it.
        yield return LoadProp("medieval_wooden_cart_1_jab4.glb", "Cart",
            new Vector3(5f, 0f, 0.5f), 0f, 1.5f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // Replacement 2026-11-07: Bullcart, 105k tris — good geometry but
        // ZERO textures as distributed (confirmed twice). Wood PBR is
        // applied in code (ApplyWoodPbr) — never used flat-coloured.
        // Placement fix 2026-11-07: the cart sat at (-6, -4) — ON the
        // west fence line (x=-5.5, z -13.4 to -1), the rail passing
        // through it. Now (-7.5, -4): 0.75 m clear of the fence.
        yield return LoadProp("Bullcart.glb", "BullockCart",
            new Vector3(-7.5f, 0f, -4f), 0f, 1.6f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds,
            ApplyWoodPbr);
        // Replacement 2026-11-07: Classic Tractor, 81.7k tris — good
        // geometry but ZERO textures as distributed. PBR is applied per
        // material name in code (ApplyTractorPbr) — never flat-coloured.
        // Phase 2 collision fix (audit O11): the tractor sat at (12, 11),
        // tangent to House_2 (9, 8) — 4.24 m apart vs a 4.25 m half-sum,
        // its nose on the house wall. Now (14, 12): 6.4 m from House_2,
        // 3.2 m from the goat, clear of the field's south edge (z=13).
        // PHONE-VIDEO FIX 2026-11-09: (14, 12) is INSIDE House_2
        // (11.5 m wide, x[3.22,14.78] z[2.23,13.77] — the "6.4 m"
        // was centre-to-centre, ignoring the width). Now (16, 15):
        // in the crop field, 1.2 m clear of House_2's east wall.
        yield return LoadProp("classic_tractor__1__11_scro.glb", "Tractor",
            new Vector3(16f, 0f, 15f), 30f, 2.5f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds,
            ApplyTractorPbr);
        // OVERNIGHT (Ambassador FIXED, 2026-11-09): the isolated Blender
        // split SUCCEEDED — the repo file is now the fixed .glb (same
        // filename, 7,993 tris, geometry byte-identical): BodyCream
        // (cream 0.887/0.823/0.673, rough 0.35, normal map kept, NO base
        // texture) + WheelRubber (near-black) + blinn2 glass unchanged.
        // Verified in the file's own JSON + preview (clean cream/white
        // Ambassador, dark wheels, no red doors / orange front / yellow
        // wheels). The car is BACK in the lane at the gate — the story
        // beat (car breaks down at the gate) returns with it. NOTE: do
        // NOT run WeatherAmbassador on the fixed file — it targets the
        // old blinn1 material (gone now) and would force smoothness 0.9
        // onto the authored BodyCream paint. The original toy file stays
        // in git history as the backup.
        yield return LoadProp("hindustan_ambassador_4_rh04.glb", "HeroCar",
            new Vector3(2.5f, 0f, 15f), 30f, 1.5f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // Ancient gate at the north lane entrance — a SOLID stair
        // monument (verified from ancient_gate_11_4q5m.glb: one mesh,
        // 2.8 m wide x 2.9 m deep x 4.5 m tall, solid from the ground
        // up — there is no arch to walk through). FullBounds, so the
        // player walks up the lane and stops at the gate instead of
        // passing through the stone. ROUND 6: was None ("walk through
        // the arch") — the arch does not exist in the mesh.
        yield return LoadProp("ancient_gate_11_4q5m.glb", "Gate",
            new Vector3(0f, 0f, 20.5f), 0f, 4.5f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // Small props near the houses.
        // Placement fix 2026-11-07: the handpump sat at (5, 9), 0.25 m
        // from the east fence rail. Now (4.5, 9): clear of the fence.
        // PHONE-VIDEO FIX 2026-11-09: (4.5, 9) is INSIDE House_2
        // (11.5 m wide, x[3.22,14.78] z[2.23,13.77]). Now (1.5, 9):
        // west of House_2, still by Villager_Man's patrol.
        yield return LoadProp("handpump_3d_39_aah5.glb", "Handpump",
            new Vector3(1.5f, 0f, 9f), 0f, 1.3f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // Phase 2 collision fix (audit O17): the matka grazed the wolf
        // (1.12 m apart vs a 1.15 m half-sum). Now (-4.2, 9.2): 2.2 m
        // from the wolf, 4.3 m from the chicken's new spot.
        yield return LoadProp("indian_terracotta_matka_red_clay_water_pot_40_ris7.glb", "Matka",
            new Vector3(-4.2f, 0f, 9.2f), 0f, 0.5f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds,
            MuteMatka);
        // PHONE-VIDEO FIX 2026-11-09: was (7.5, 3.5) — INSIDE House_2
        // (11.5 m wide, x[3.22,14.78] z[2.23,13.77]). Now south of it.
        yield return LoadProp("rusty_and_oil_stained_oil_barrel_43_s99h.glb", "OilBarrel",
            new Vector3(7.5f, 0f, 0.5f), 0f, 0.9f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds,
            MuteOilBarrel);
        // Hospital bed INSIDE Nilesh's house (replaces the primitive bed).
        yield return LoadProp("old_and_worn_out_hospital_bed_42_kn6o.glb", "HospitalBed",
            playerBedPos, 90f, 2.1f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds);
        // Animals: cow, goat and buffalo in the field; horse by the cart;
        // the dog by Nilesh's house.
        // Phase 1 real-size table: cow/buffalo 1.45 m at the shoulder,
        // goat 0.7 m, horse 1.6 m, wolf 0.75 m — all by HEIGHT now. The
        // old ByWidth sizes made the horse 2.35 m tall and the wolf
        // 1.0 m at the shoulder (a pony-sized dog).
        yield return LoadProp("cow_15_u1bj.glb", "Cow",
            new Vector3(8f, 0f, 15.5f), 0f, 1.45f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(8f, 0f, 15.5f), 4f, 0.5f, false));
        // Replacement 2026-11-07: Boer Goat, 10.4k tris, FULL PBR
        // (the old 1.5k-tri toy goat is gone).
        // Placement fix 2026-11-07: the goat stood at (12, 13) — INSIDE
        // the tractor's footprint (tractor at (12, 11) spans z 8.5-13.5).
        // Now (13, 15): inside the crop field, clear of the tractor.
        yield return LoadProp("boer_goat__3d_model_free_7_dr1w.glb", "Goat",
            new Vector3(13f, 0f, 15f), 0f, 0.7f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(13f, 0f, 15f), 3.5f, 0.7f, false));
        yield return LoadProp("water_buffalo_18_44fy.glb", "Buffalo",
            new Vector3(6.8f, 0f, 17f), 0f, 1.45f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(6.8f, 0f, 17f), 4f, 0.5f, false));
        // Replacement 2026-11-07: Horse, 70.5k tris, albedo+normal
        // (the old 2.9k-tri horse rendered black).
        yield return LoadProp("horse_6_jrh4.glb", "Horse",
            new Vector3(2f, 0f, 5f), 0f, 1.6f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(2f, 0f, 5f), 3f, 0.8f, false));
        // Wolf swap 2026-11-08: Dire Wolf Lite (Literock Studios, itch.io),
        // 9,991 tris, FULL PBR, rigged, 4 anims — replaces the old Shiba
        // (4,316 tris, 0 PBR; backed up to fix-backups/wolf-swap-20261108/).
        // Phase 1 real-size table: a dog/wolf is 0.6-0.8 m at the shoulder.
        // The old ByWidth 1.8 made it 1.0 m at the shoulder — a calf-sized dog.
        // PHASE 8 (Worker B): wolf home moved (-6, 8) r4 -> (-14, 13)
        // r3. The old home was not just "on the door approach" — the
        // old wolf SPAWNED INSIDE the player house: measured from the
        // HEAD thatched_hut_4_p31g.glb, the wall bounds are
        // x[-13.37,-4.76] z[2.27,9.84] (see NOTES.md), and (-6, 8) is
        // inside them, as is Chicken_1 (-8.5, 9.5) — the known
        // spawn-inside-collider bug MovementTest already excludes the
        // chicken for.
        // FIXUP 1 (WolfNotAtDoor — root cause): (-14, 13) was WRONG —
        // it is inside HOUSE_5, not open field. House_5 sits at
        // (-13, 13), the SAME old_village_house .glb as House_7, whose
        // CI-measured footprint is 4.48x4.11 at 4.0 m height
        // ([ValidateVillage] SCALE House_7) — at House_5's 5.5 m that
        // scales to ~6.16x5.65, yaw -20 deg, so (-14, 13) is 1.0 m
        // from its centre, deep inside its FullBounds block (CI:
        // "[AnimalRoam] Wolf still blocked at (-14, 13) after removing
        // its own bounds", and UnregisterContaining refused it — the
        // block is > 4 m, the size guard). Worker B's clearance math
        // checked the PLAYER house and House_7 corners and never
        // checked House_5 at all. New den (-19, 13): 2.1 m clear of
        // House_5's scaled-GLB AABB (1.5 m even under the widest
        // 9.04 m-wide reading in the cattle-shed comment), 3.2 m
        // clear of House_7's north edge (z 9.81), 2.4 m from the
        // nearest ring tree (-21, 11), 4.3 m south of the cattle-shed
        // fence (z 17.25), 17.1 m from the true DoorFront (-2.76, 7.6)
        // (needs > radius 3 + 3.0 = 6.0 m). The r3 disc grazes
        // House_5's west edge by at most a ~1 m sliver at its east
        // side; PickTarget's CanMoveTo check still filters any target
        // the disc grazes against a wall.
        yield return LoadProp("Dire_Wolf_Lite.glb", "Wolf",
            new Vector3(-19f, 0f, 13f), 0f, 0.75f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(-19f, 0f, 13f), 3f, 0.9f, true));
    }

    // Fix-push P2-18b: a pickup crate like the food one (Box + Pickup).
    // ROUND 5b: the old pickup was a bare cube in matWood — and the
    // wood_planks texture itself is GREY (avg RGB 107,100,90), so the
    // crates read as flat grey placeholder cubes in the middle of the
    // path. Now a real supply crate: warm-brown body + a coloured lid
    // per item (Battery yellow, Paani blue, Dawai white, Khana green),
    // built on a root so the Pickup bob/rotate moves the whole assembly.
    // Collection is distance-based (GameManager.TryCollectPickup, 2.8 m),
    // so the Pickup living on the root is safe.
    private Pickup MakePickup(string name, Vector3 pos, string itemName, Vector3 size = default(Vector3))
    {
        if (size == Vector3.zero) size = new Vector3(0.55f, 0.5f, 0.55f);
        GameObject root = new GameObject(name);
        root.transform.SetParent(villageRoot, false);
        root.transform.position = pos;
        Box(name + "_Body", pos, size, matCrate, root.transform);
        Color lidColor = new Color(0.25f, 0.6f, 0.25f); // Khana green
        if (itemName == "Battery") lidColor = new Color(0.9f, 0.75f, 0.1f);
        else if (itemName == "Paani") lidColor = new Color(0.15f, 0.45f, 0.8f);
        else if (itemName == "Dawai") lidColor = new Color(0.9f, 0.9f, 0.9f);
        Material lidMat = MakeFlat("Lid_" + itemName, lidColor, 0.4f);
        Vector3 lidSize = new Vector3(size.x * 0.78f, 0.08f, size.z * 0.78f);
        Box(name + "_Lid", pos + new Vector3(0f, size.y / 2f + lidSize.y / 2f, 0f), lidSize, lidMat, root.transform);
        Pickup p = root.AddComponent<Pickup>();
        p.itemName = itemName;
        p.bobHeight = 0.12f;
        return p;
    }

    // onLoaded (optional): runs after the model is loaded + URP-fixed, so
    // callers can texture/weather a model that shipped without textures
    // (bullock cart, tractor) or clean (Ambassador).
    private System.Collections.IEnumerator LoadProp(
        string file, string goName, Vector3 pos, float yaw, float size,
        GltfModelLoader.NormalizeMode normMode, GltfModelLoader.ColliderMode colMode,
        System.Action<GameObject> onLoaded = null, float lod1TransitionHeight = 0f)
    {
        GameObject p = null;
        yield return LoadModelCached(
            file, villageRoot, goName, pos, yaw, size, normMode, colMode,
            g => p = g, onLoaded);
        if (p == null)
        {
            Debug.LogWarning("[Village] Prop skipped (load failed): " + file);
        }
        else if (lod1TransitionHeight > 0f)
        {
            yield return AttachLod(p, file, size, normMode, lod1TransitionHeight);
        }
    }

    // ---- Post-load texturing helpers (replacement 2026-11-07) ----
    // Some replacement models shipped WITHOUT textures (bullock cart,
    // tractor) or clean (Ambassador). Their geometry is good, so PBR is
    // applied here from the Poly Haven maps cheap-wins downloaded
    // (Resources/Textures/) — never used flat-coloured.

    private static Texture2D Tex(string name)
    {
        Texture2D t = Resources.Load<Texture2D>("Textures/" + name);
        if (t == null) Debug.LogWarning("[Village] Texture missing: Textures/" + name);
        return t;
    }

    // Swaps one glTF material to URP/Lit, preserving its colour and maps.
    // Shader Graph glTF materials cannot take URP detail maps or
    // metallic-gloss maps, so weathering/texturing needs URP/Lit.
    // NOTE: a glTF metallic-roughness texture is NOT a URP metallic-gloss
    // map (different channel packing) — do not copy it across; use the
    // metallic/smoothness floats instead.
    private static Material ToUrpLit(Material m)
    {
        if (m == null) return null;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null || m.shader == lit) return m;
        Texture baseTex = m.HasProperty("baseColorTexture") ? m.GetTexture("baseColorTexture") : null;
        if (baseTex == null) baseTex = m.mainTexture;
        Color baseCol = m.HasProperty("baseColorFactor") ? m.GetColor("baseColorFactor") : m.color;
        Texture normTex = m.HasProperty("normalTexture") ? m.GetTexture("normalTexture") : null;
        Texture occTex = m.HasProperty("occlusionTexture") ? m.GetTexture("occlusionTexture") : null;
        m.shader = lit;
        if (baseTex != null) m.SetTexture("_BaseMap", baseTex);
        m.SetColor("_BaseColor", baseCol);
        if (normTex != null) m.SetTexture("_BumpMap", normTex);
        if (occTex != null) m.SetTexture("_OcclusionMap", occTex);
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Smoothness", 0.5f);
        m.SetFloat("_Cull", 0f);
        return m;
    }

    // Phase 2: the thatched hut (House_Player) and the old village house
    // (House_5) ship with a flat saturated orange plaster texture that
    // reads as a bright toy slab in daylight. There is no separate wall
    // material to swap — the whole main texture is one material — so
    // the fix is a weathering tint on that material only (ToUrpLit first,
    // like WeatherAmbassador): multiply the base colour down and toward
    // grey-brown. Deliberately mild (0.78/0.74/0.68): the walls should
    // look like weathered terracotta, not repainted grey. Verify in the
    // CI screenshot — if the wrong house is orange, this tint is a no-op
    // on the right one and the real culprit needs its own pass.
    private static void MuteOrangePlaster(GameObject holder, string materialName)
    {
        if (holder == null) return;
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || m.name != materialName) continue;
                ToUrpLit(m);
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.78f, c.g * 0.74f, c.b * 0.68f, c.a));
            }
        }
        Debug.Log("[Village] Orange plaster muted on " + holder.name + " (" + materialName + ")");
    }

    // PILOT: the hut's walls are ONE orange plaster texture (Material.002,
    // the only textured wall material — the 4 big bool meshes are the
    // thatch roof, the 5 cubes are the dark-wood frame) and the Phase 2
    // tint (x0.78/0.74/0.68 on the base colour) barely dented it — the
    // walls stayed bright orange-red in the fix-round screenshot. A colour
    // multiplier cannot fix a saturated texture, so the wall gets a REAL
    // PBR treatment: the muted clay-block Poly Haven set (diff + normal +
    // metal-smooth + AO) replaces the orange base map, tinted warm
    // grey-brown. The thatch roof (Material.001) is untouched.
    private static void WeatherHutPlaster(GameObject holder)
    {
        if (holder == null) return;
        Texture2D albedo = Tex("clay_block_wall_diff_1k");
        Texture2D normal = Tex("clay_block_wall_nor_gl_1k");
        Texture2D metalSmooth = Tex("clay_block_wall_metal_smooth_1k");
        Texture2D ao = Tex("clay_block_wall_ao_1k");
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null) continue;
                // Diagnostics: if the orange persists in the next CI shot,
                // this log says which material actually carries it.
                Debug.Log("[Village] Hut material: " + m.name + " baseColor=" +
                    (m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").ToString("F2") : "?") +
                    " hasBaseMap=" + (m.mainTexture != null));
                if (m.name != "Material.002") continue;
                ToUrpLit(m);
                if (albedo != null) m.SetTexture("_BaseMap", albedo);
                m.SetTextureScale("_BaseMap", new Vector2(3f, 2f));
                m.SetColor("_BaseColor", new Color(0.88f, 0.82f, 0.70f));
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetTextureScale("_BumpMap", new Vector2(3f, 2f));
                    m.SetFloat("_BumpScale", 1f);
                    m.EnableKeyword("_NORMALMAP");
                }
                if (metalSmooth != null)
                {
                    m.SetTexture("_MetallicGlossMap", metalSmooth);
                    m.SetTextureScale("_MetallicGlossMap", new Vector2(3f, 2f));
                    m.SetFloat("_Smoothness", 1f);
                    m.SetFloat("_SmoothnessTextureChannel", 0f);
                    m.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
                if (ao != null)
                {
                    m.SetTexture("_OcclusionMap", ao);
                    m.SetTextureScale("_OcclusionMap", new Vector2(3f, 2f));
                    m.SetFloat("_OcclusionStrength", 1f);
                    m.EnableKeyword("_OCCLUSIONMAP");
                }
            }
        }
        Debug.Log("[Village] Hut walls re-textured (clay PBR) on " + holder.name);
    }

    // PHONE-VIDEO 2026-11-09 (fix #5): the stilt house (House_6,
    // indian_village_house_famous) renders black-and-white sketch-like
    // on the phone — white walls, near-black timber, no visible surface
    // detail. Verified in the .glb AND the R3c CI diag (not a loader
    // bug): ONE albedo-only Material.002, no normal/roughness/AO maps,
    // so the flat lighting response blows the white plaster out and
    // crushes the timber to black. The fix keeps the model's OWN texture
    // atlas (it carries the plaster/timber/thatch regions — replacing it
    // would brick the roof and stilts, which is what WeatherHutPlaster
    // does to House_5) and gives it the PBR response it lacks: URP Lit
    // + fine-grain normal + metal-smooth + a warm dim so the white stops
    // blowing out. House_5 is NOT touched here — its clay re-texture is
    // confirmed working (brown house in frame 37s, URP Lit in the diag).
    private static void FixStiltHouse(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        Texture2D metalSmooth = Tex("brown_mud_dry_metal_smooth_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        int fixedCount = 0;
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                m.SetFloat("_Metallic", 0f);
                m.SetFloat("_Smoothness", 0.6f);
                // Warm dim: the white plaster blows out in the day sun.
                // 0.86/0.83/0.78 keeps the texture readable instead of
                // sketch-white; the timber stays timber, just not crushed.
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.86f, c.g * 0.83f, c.b * 0.78f, c.a));
                // Generic fine-grain PBR (same maps UpgradeRuntimeMat uses
                // for the plaster/wood/roof .mats): the model ships no
                // normal or metal-smooth map of its own.
                if (normal != null && (!m.HasProperty("_BumpMap") || m.GetTexture("_BumpMap") == null))
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", 0.3f);
                    m.EnableKeyword("_NORMALMAP");
                }
                if (metalSmooth != null && (!m.HasProperty("_MetallicGlossMap") || m.GetTexture("_MetallicGlossMap") == null))
                {
                    m.SetTexture("_MetallicGlossMap", metalSmooth);
                    m.SetFloat("_Smoothness", 1f);
                    m.SetFloat("_SmoothnessTextureChannel", 0f);
                    m.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
                Debug.Log("[Village] Stilt house material: " + m.name + " baseMap=" + (m.mainTexture != null)
                    + " baseColor=" + m.GetColor("_BaseColor").ToString("F2"));
                fixedCount++;
            }
        }
        Debug.Log("[Village] Stilt house fix applied to " + holder.name + " (" + fixedCount + " material(s))");
    }

    // ROUND 5 (final chance): the Bhumija shrine (AngkorTemple, NE jungle
    // edge, (21, 12)) renders as a bright silver-white jagged spire on
    // the phone AND in CI (village-east.png) — its single albedo-only
    // KTX2 texture is pale stone with no PBR response, so the day sun
    // blows it out to silver and it reads as a glitch, not a temple.
    // Same treatment as the stilt house: URP Lit + warm stone dim +
    // fine-grain normal, so it reads as old stone. If the CI shot still
    // shows it silver, the model must be REMOVED, not re-tinted again.
    private static void FixBhumija(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        Texture2D metalSmooth = Tex("brown_mud_dry_metal_smooth_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        int fixedCount = 0;
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                m.SetFloat("_Metallic", 0f);
                m.SetFloat("_Smoothness", 0.6f);
                // Warm stone dim: the pale albedo blows out to silver-white
                // in the day sun. 0.62/0.58/0.52 keeps the carving readable
                // instead of a silver spike.
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.62f, c.g * 0.58f, c.b * 0.52f, c.a));
                if (normal != null && (!m.HasProperty("_BumpMap") || m.GetTexture("_BumpMap") == null))
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", 0.3f);
                    m.EnableKeyword("_NORMALMAP");
                }
                if (metalSmooth != null && (!m.HasProperty("_MetallicGlossMap") || m.GetTexture("_MetallicGlossMap") == null))
                {
                    m.SetTexture("_MetallicGlossMap", metalSmooth);
                    m.SetFloat("_Smoothness", 1f);
                    m.SetFloat("_SmoothnessTextureChannel", 0f);
                    m.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
                Debug.Log("[Village] Bhumija material: " + m.name + " baseMap=" + (m.mainTexture != null)
                    + " baseColor=" + m.GetColor("_BaseColor").ToString("F2"));
                fixedCount++;
            }
        }
        Debug.Log("[Village] Bhumija stone fix applied to " + holder.name + " (" + fixedCount + " material(s))");
    }

    // PHONE-VIDEO 2026-11-09 (fix #7): palm fronds and trunk render
    // dark/black on the phone while the CI render shows them green and
    // textured (size-palm.png). The R3c CI diag proves the materials are
    // NOT broken by the loader — they arrive as "Shader Graphs/glTF-
    // pbrMetallicRoughness", TEX_OK 1024x1024, white, metallicFactor 0 —
    // so this is a renderer difference, not a missing texture: the
    // Shader Graph's double-sided foliage lighting goes dark on the
    // phone GPU (backlit fronds read as black silhouettes). The fix
    // converts the palm to URP Lit — the engine's own mobile-proven
    // shader, the same treatment the banyan already has in the diag
    // (URP Lit, bright green in CI) — and restores the MASK alpha
    // cutout on the fronds (glTF alphaCutoff 0.32), which ToUrpLit alone
    // would drop. Only HP_Palm3_* materials are touched; mango/banyan/
    // chinaberry are left alone (diag-verified good).
    private static void FixPalmMaterials(GameObject holder)
    {
        if (holder == null) return;
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        int fixedCount = 0;
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                if (!m.name.StartsWith("HP_Palm3_")) continue;
                bool isLeaf = m.name.Contains("Leaf");
                ToUrpLit(m);
                m.SetFloat("_Metallic", 0f);
                m.SetFloat("_Smoothness", 0.4f); // glTF roughnessFactor 0.6
                m.SetFloat("_Cull", 0f); // double-sided (fronds are single quads)
                if (isLeaf)
                {
                    // Restore the MASK cutout (glTF alphaCutoff 0.32 on
                    // both leaf materials) so the quads clip to fronds
                    // instead of rendering as solid dark cards.
                    float cutoff = 0.32f;
                    if (m.HasProperty("alphaCutoff")) cutoff = m.GetFloat("alphaCutoff");
                    m.SetFloat("_Surface", 0f);
                    m.SetFloat("_AlphaClip", 1f);
                    m.SetFloat("_Cutoff", cutoff);
                    m.SetFloat("_ZWrite", 1f);
                    m.renderQueue = 2450;
                    m.EnableKeyword("_ALPHATEST_ON");
                    m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    m.SetOverrideTag("RenderType", "Opaque");
                }
                else
                {
                    m.SetFloat("_Surface", 0f);
                    m.SetFloat("_AlphaClip", 0f);
                    m.DisableKeyword("_ALPHATEST_ON");
                    m.renderQueue = 2000;
                }
                Debug.Log("[Village] Palm material: " + m.name + " baseMap=" + (m.mainTexture != null)
                    + " baseColor=" + m.GetColor("_BaseColor").ToString("F2") + (isLeaf ? " MASK cutout" : " opaque"));
                fixedCount++;
            }
        }
        Debug.Log("[Village] Palm material fix applied to " + holder.name + " (" + fixedCount + " material(s))");
    }

    // PILOT: the Pujari renders as a flat white sheet because his biggest
    // mesh (Cylinder_Material.001, ~6k tris — the dhoti/lower body) is an
    // UNTEXTURED flat [0.8,0.8,0.8] grey, and the small orange cylinder
    // (Material.002) is flat saturated orange. Verified in the .glb, not
    // a loader bug: only 3 of his 9 materials have textures (face,
    // outfit top, one more). The dhoti gets a warm cream tint + fine
    // normal grain so it reads as cloth instead of a white sheet; the
    // orange pot is muted to terracotta. Face / textured mats untouched.
    private static void FixPujari(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            // ROUND 5b: the two static cylinders (Cylinder_Material.001
            // dhoti + Cylinder_Material.002 orange pot) are ~2.4 m
            // diameter tubes spanning Z 0.39..2.62 in model space — they
            // swallow the whole Wolf3D avatar. Only the black hair tuft
            // (top) and black footwear (bottom) poke out, so he reads as
            // a blank beige mannequin in the photos. Tinting the tube
            // (the old fix) only changed its colour. Hide both meshes;
            // the avatar underneath (textured face / outfit top, hair,
            // body, footwear) renders normally without them.
            // ROUND 5b FIX 1b: the first attempt matched on the mesh name
            // (StartsWith "Cylinder_") and hid NOTHING — the CI log shows
            // zero "cylinder hidden" lines and pujari.png still shows the
            // capsule, so glTFast evidently renames runtime meshes (or
            // the cylinders are skinned). Match on the MATERIAL names
            // instead: Material.001 and Material.002 exist ONLY on the
            // two cylinders (verified in the .glb), and material names
            // are proven preserved at runtime (tractor / Bhumija / palm
            // fixes all match on them). Mesh-name check stays as an OR.
            // Diagnostic line per renderer so the CI log proves the
            // runtime mesh/material names.
            Mesh mesh = null;
            if (r is SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
            else
            {
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
            }
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.Append("[Village] Pujari renderer mesh=");
                sb.Append(mesh != null ? mesh.name : "(none)");
                sb.Append(" mats=");
                foreach (Material mm in r.sharedMaterials) { if (mm != null) { sb.Append(mm.name); sb.Append(","); } }
                Debug.Log(sb.ToString());
            }
            bool isCylinder = mesh != null && mesh.name.StartsWith("Cylinder_");
            if (!isCylinder)
            {
                foreach (Material m in r.sharedMaterials)
                {
                    if (m != null && (m.name == "Material.001" || m.name == "Material.002"))
                    {
                        isCylinder = true;
                        break;
                    }
                }
            }
            if (isCylinder)
            {
                r.enabled = false;
                Debug.Log("[Village] Pujari cylinder hidden: " + (mesh != null ? mesh.name : "?"));
                continue;
            }
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                if (m.name == "Material.001")
                {
                    ToUrpLit(m);
                    // PILOT ROUND 2: the first tint (0.78,0.72,0.60) was
                    // still pale enough to read as a white sheet at
                    // distance — deepened to a real dhoti cream/tan.
                    m.SetColor("_BaseColor", new Color(0.60f, 0.53f, 0.42f));
                    m.SetFloat("_Smoothness", 0.55f);
                    if (normal != null)
                    {
                        m.SetTexture("_BumpMap", normal);
                        m.SetFloat("_BumpScale", 0.35f);
                        m.EnableKeyword("_NORMALMAP");
                    }
                }
                else if (m.name == "Material.002")
                {
                    ToUrpLit(m);
                    m.SetColor("_BaseColor", new Color(0.55f, 0.30f, 0.12f));
                    m.SetFloat("_Smoothness", 0.5f);
                }
            }
        }
        Debug.Log("[Village] Pujari cloth fix applied");
    }

    // OVERNIGHT R1b: the 0.62/0.55/0.48 mute did NOT dent the red in the
    // R1 CI shot (the barrel still reads toy-red at the fence). Two
    // changes: (a) stronger factor, toward grey-brown; (b) apply to ALL
    // materials on the holder, not just "oil_barell" — and log every
    // material name found, so the CI log proves which material the
    // loaded model actually carries (glTFast may rename it).
    private static void MuteOilBarrel(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null) continue;
                Debug.Log("[Village] OilBarrel material: " + m.name);
                ToUrpLit(m);
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.5f, c.g * 0.45f, c.b * 0.42f, c.a));
                m.SetFloat("_Smoothness", 0.55f);
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", 0.3f);
                    m.EnableKeyword("_NORMALMAP");
                }
            }
        }
        Debug.Log("[Village] Oil barrel muted");
    }

    // ROUND 4 (ground): the Matka (red-clay water pot) renders bright
    // saturated red-orange on the phone (frames 22s/25s) — its single
    // material carries the red entirely in its base texture and no fix
    // ever touched it. Mirrors MuteOilBarrel with the stronger
    // terracotta multiplier (0.55/0.30/0.12, the values FixPujari uses
    // for its orange pot) — the mild 0.78/0.74/0.68 of
    // MuteOrangePlaster did NOT dent the red (R1b lesson). The pot's
    // material is unique to this .glb, so mutating sharedMaterials is
    // safe here (unlike the old Dock fence fix, removed with the dock
    // in Phase 4 — its material was shared with the stairs and stilt
    // bases, so it had to be cloned per renderer).
    private static void MuteMatka(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null) continue;
                ToUrpLit(m);
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.55f, c.g * 0.30f, c.b * 0.12f, c.a));
                m.SetFloat("_Smoothness", 0.5f);
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", 0.3f);
                    m.EnableKeyword("_NORMALMAP");
                }
            }
        }
        Debug.Log("[Village] Matka muted to terracotta");
    }

    // OVERNIGHT R1: Mukhiya (Meshy, 1 textured material) reads as a flat
    // white sheet at distance — the pale texture blows out in the day sun.
    // A mild warm tint + grain knocks the blow-out down. 0.88 is
    // deliberately gentle: his texture carries the face detail and must
    // not be re-coloured, only dimmed.
    private static void MuteMukhiyaWhite(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                m.SetColor("_BaseColor", new Color(c.r * 0.88f, c.g * 0.86f, c.b * 0.84f, c.a));
                m.SetFloat("_Smoothness", 0.6f);
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", 0.25f);
                    m.EnableKeyword("_NORMALMAP");
                }
            }
        }
        Debug.Log("[Village] Mukhiya white muted");
    }

    // OVERNIGHT R2: attach a day/night routine to a loaded NPC.
    private static void AddNpcRoutine(GameObject g, Vector3 home, Vector3[] waypoints, float walkSpeed, bool idleOnly)
    {
        if (g == null) return;
        NpcRoutine r = g.AddComponent<NpcRoutine>();
        r.home = home;
        r.waypoints = waypoints;
        r.walkSpeed = walkSpeed;
        r.idleOnly = idleOnly;
    }

    // OVERNIGHT R2: attach roaming to a loaded animal (wolf starts on
    // its idle_loop clip; AnimalRoam switches to walk_loop while moving).
    private static void AddAnimalRoam(GameObject g, Vector3 home, float radius, float speed, bool isWolf)
    {
        if (g == null) return;
        AnimalRoam a = g.AddComponent<AnimalRoam>();
        a.home = home;
        a.roamRadius = radius;
        a.walkSpeed = speed;
        a.isWolf = isWolf;
        if (isWolf) GltfModelLoader.PlayEmbeddedAnimation(g, "idle_loop");
    }

    // Bullock cart: 2 materials, zero textures. Weathered wood PBR from
    // Poly Haven bark (albedo) + mud normal/metal-smooth (bark's own
    // normal/roughness maps were never downloaded — mud's fine-grain
    // normal is the neutral rough-surface substitute).
    private static void ApplyWoodPbr(GameObject holder)
    {
        if (holder == null) return;
        Texture2D albedo = Tex("bark_brown_02_diff_1k");
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        Texture2D metalSmooth = Tex("brown_mud_dry_metal_smooth_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                if (albedo != null) m.SetTexture("_BaseMap", albedo);
                m.SetColor("_BaseColor", Color.white);
                if (normal != null) m.SetTexture("_BumpMap", normal);
                m.SetFloat("_BumpScale", 0.6f);
                if (metalSmooth != null) m.SetTexture("_MetallicGlossMap", metalSmooth);
            }
        }
        Debug.Log("[Village] Bullock cart wood PBR applied to " + seen.Count + " materials");
    }

    // PHASE 4 (2026-12-04): FixDockFence deleted with the dock itself
    // (see the removal note at the old Dock placement below). The
    // blue-patch fence re-texture it performed goes with the model.

    // Tractor: 12 flat-colour materials, zero textures. PBR per material
    // name — original flat colours are KEPT (they are the right colours),
    // only surface response is added: a neutral normal map to break the
    // flat shading + per-part metallic/smoothness.
    private static void ApplyTractorPbr(GameObject holder)
    {
        if (holder == null) return;
        Texture2D normal = Tex("brown_mud_dry_nor_gl_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                string name = m.name;
                float metallic = 0f, smooth = 0.4f, bump = 0.3f;
                switch (name)
                {
                    case "TireBlack":
                        smooth = 0.12f; bump = 0.8f; break;   // rubber
                    case "Chrome":
                        metallic = 1f; smooth = 0.9f; bump = 0f; break;
                    case "Glass":
                        smooth = 0.95f; bump = 0f; break;
                    case "HoodTexture":
                    case "WheelBlue":
                        // ROUND 5 (final chance): ROOT CAUSE of "the fix
                        // did not take" — the old code only added PBR
                        // response and KEPT the authored flat colours, and
                        // the authored colours ARE the defect: HoodTexture
                        // [0.012, 0.105, 0.549] and WheelBlue
                        // [0.031, 0.119, 0.411] are saturated blue
                        // (verified in the .glb). On the phone that reads
                        // as a flat bright-blue toy tractor. The blue is
                        // replaced with a muted Mahindra red, rough
                        // painted metal. WheelWhite stays white.
                        m.SetColor("_BaseColor", new Color(0.42f, 0.10f, 0.08f));
                        smooth = 0.35f; bump = 0.25f; break;
                    case "WheelWhite":
                        smooth = 0.55f; bump = 0.25f; break;  // painted metal
                    case "TurnSignal":
                        m.SetColor("_EmissionColor", new Color(1f, 0.45f, 0.05f));
                        m.EnableKeyword("_EMISSION");
                        smooth = 0.5f; break;
                    case "StopSignal":
                        m.SetColor("_EmissionColor", new Color(0.8f, 0.05f, 0.02f));
                        m.EnableKeyword("_EMISSION");
                        smooth = 0.5f; break;
                    default:
                        smooth = 0.35f; break;                 // black/grey parts
                }
                if (normal != null && bump > 0f)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_BumpScale", bump);
                }
                m.SetFloat("_Metallic", metallic);
                m.SetFloat("_Smoothness", smooth);
                // ROUND 5: log the resulting colour per material, so the
                // CI log proves the blue is gone (the old fix logged only
                // a count, which is why the blue survived unnoticed).
                Debug.Log("[Village] Tractor material: " + name + " baseColor="
                    + (m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").ToString("F2") : "(none)"));
            }
        }
        Debug.Log("[Village] Tractor PBR applied to " + seen.Count + " materials");
    }

    // Ambassador: full PBR but showroom-clean. Weather it with mud detail
    // maps (grime over the paint) + matte smoothness, so it reads as the
    // broken-down car.
    // PILOT: the old weathering multiplied the base colour x2.2 — that blew
    // the texture's colours out, so the wheels read bright YELLOW and the
    // doors vivid RED (toy car). The paint lives in the TEXTURE, so the
    // multiplier is gone (base colour back to 1.0) and the mud detail stays
    // subtle. The wheels share the body's ONE material (blinn1 — verified
    // in the .glb: all 4 wheel meshes + body use blinn1), so wheels cannot
    // be fixed by material name: the 4 wheel meshes get their own
    // dark-rubber material by MESH name instead. If the doors still read
    // red in the CI render, the red is painted in the body texture itself
    // and the car must be REMOVED (replacement model needed) — code cannot
    // repaint one part of a shared texture.
    private static void WeatherAmbassador(GameObject holder)
    {
        if (holder == null) return;
        Texture2D mudAlbedo = Tex("brown_mud_dry_diff_1k");
        Texture2D mudNormal = Tex("brown_mud_dry_nor_gl_1k");
        System.Collections.Generic.HashSet<Material> seen =
            new System.Collections.Generic.HashSet<Material>();
        foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
        {
            foreach (Material m in r.sharedMaterials)
            {
                if (m == null || !seen.Add(m)) continue;
                ToUrpLit(m);
                // blinn1 is the body paint (+ wheels, same material);
                // blinn2 is the glass/chrome and is left alone so the
                // windows stay dark.
                bool isBody = m.name.StartsWith("blinn1");
                m.SetFloat("_Smoothness", isBody ? 0.45f : 0.9f);
                if (isBody)
                {
                    // PILOT: base colour back to 1.0 — the old 2.2x
                    // multiplier blew the yellow wheels / red doors out.
                    m.SetColor("_BaseColor", Color.white);
                    if (mudAlbedo != null)
                    {
                        m.SetTexture("_DetailMap", mudAlbedo);
                        m.SetFloat("_DetailAlbedoMapScale", 0.05f);
                        m.EnableKeyword("_DETAIL_MAP");
                    }
                    if (mudNormal != null)
                    {
                        m.SetTexture("_DetailNormalMap", mudNormal);
                        m.SetFloat("_DetailNormalMapScale", 0.25f);
                    }
                }
            }
        }
        // PILOT: wheels share blinn1 with the body — override them by
        // MESH name with real dark rubber.
        Material wheelMat = null;
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit != null)
        {
            wheelMat = new Material(lit);
            wheelMat.name = "AmbassadorWheelRubber";
            wheelMat.SetColor("_BaseColor", new Color(0.05f, 0.05f, 0.06f));
            wheelMat.SetFloat("_Metallic", 0f);
            wheelMat.SetFloat("_Smoothness", 0.15f);
            Texture2D mudN = Tex("brown_mud_dry_nor_gl_1k");
            if (mudN != null)
            {
                wheelMat.SetTexture("_BumpMap", mudN);
                wheelMat.SetFloat("_BumpScale", 0.5f);
                wheelMat.EnableKeyword("_NORMALMAP");
            }
        }
        int wheels = 0;
        if (wheelMat != null)
        {
            foreach (Renderer r in holder.GetComponentsInChildren<Renderer>())
            {
                if (r.gameObject.name.ToLower().Contains("wheel"))
                {
                    r.sharedMaterial = wheelMat;
                    wheels++;
                }
            }
        }
        Debug.Log("[Village] Ambassador weathering applied to " + seen.Count + " materials, wheels overridden: " + wheels);
    }

    // ------------------------------------------------------------------
    // Phase 4: temple + new real models.
    // ------------------------------------------------------------------
    // Fix-push P2-14: the temple is the REAL hindu_temple .glb now (loaded
    // once in BuildNewModelsAsync at the temple spot (2, -17)). The old
    // primitive temple shell (BuildTemple) was REMOVED — the real model
    // carries its own walls/roof and gets a FullBounds collider, so the
    // player cannot walk through it. The shivling stays OUT (defective).
    // ------------------------------------------------------------------

    // ROUND 5c (feet clipping): the temple's stepped plinth must be
    // walkable. The step profile is derived from the ACTUAL rendered
    // plinth mesh (Object_25), so the registered tops match the visible
    // geometry exactly regardless of the .glb normalisation scale: the
    // mesh vertices are transformed to world space, grouped by height,
    // and each height level becomes a nested walkable square (centre =
    // temple position, half-width = widest vertex at that height). The
    // shrine itself stays blocked (lower + middle AABB boxes) so the
    // player walks the plinth but not through the shrine walls. The
    // gateway pillars are NOT blocked (their positions are not
    // derivable from the .glb bounds) — minor known gap: the player
    // can walk through a gateway pillar. The temple platform top is
    // registered as walkable too (its ring is narrow and mostly blocked
    // by the shrine boxes, so the player rarely reaches it, but the
    // ground height there is correct).
    // Fallback (Object_25 not found, e.g. renamed): the tier profile
    // derived from the .glb on 2026-11-10 (ByHeight 10, 12 tiers) —
    // GRAPHICS ROUND 2026-12-04: those tops were measured on the
    // FLOATING temple (+0.129 lift); corrected here by -0.179 (lift +
    // 0.05 sink) so they match the sunk temple — tops 0.164/0.248/
    // 0.333/0.417/0.502/0.587/0.671/0.756/0.840/0.925/1.010/1.094 m,
    // half-widths 4.949 down to 2.771 m. Approximate; the runtime mesh
    // path is authoritative.
    // VILLAGE GRAPHICS ROUND (2026-12-04): the hindu_temple GLB floats
    // ~0.13 m. Measured from the file: raw bounds y -0.185..14.196; the
    // ONLY mesh below y=0 is the front gateway base (raw y -0.185..4.448
    // at z 8.76..9.79) while the plinth base plate sits at raw y=0. The
    // loader grounds on the gateway piece, lifting the plinth 0.185 raw
    // x (10/14.381) = 0.129 m off the ground. Sink so the WIDEST base
    // slab (the plinth base plate, largest XZ footprint — or the plinth
    // body itself, whose min.y is also raw 0) sits at -0.05; the gateway
    // piece drops to -0.18, underground at the front — invisible. MUST
    // run BEFORE RegisterTempleWalkables: the walkable tier tops are
    // measured from live mesh vertices, so they land on the sunk steps.
    private static void FixTempleGroundingAndWalkables(GameObject temple)
    {
        if (temple == null) return;
        Renderer widest = null;
        float widestArea = 0f;
        foreach (Renderer r in temple.GetComponentsInChildren<Renderer>())
        {
            float area = r.bounds.size.x * r.bounds.size.z;
            if (area > widestArea) { widestArea = area; widest = r; }
        }
        if (widest != null)
        {
            float plateMinY = widest.bounds.min.y;
            float shift = plateMinY + 0.05f;
            if (Mathf.Abs(shift) > 0.001f) temple.transform.position -= Vector3.up * shift;
            Debug.Log("[Village] Temple grounded on base plate '" + widest.gameObject.name
                + "' min.y " + plateMinY.ToString("0.00") + " -> -0.05 (shift " + shift.ToString("0.00") + " m)");
        }
        else
        {
            Debug.LogWarning("[Village] Temple grounding skipped — no renderers found");
        }
        RegisterTempleWalkables(temple);
    }

    private static void RegisterTempleWalkables(GameObject temple)
    {
        if (temple == null) return;
        Vector3 tp = temple.transform.position; // (2, 0, -17)
        bool foundPlinth = false;

        Transform plinth = FindChildRecursive(temple.transform, "Object_25");
        if (plinth != null)
        {
            Mesh mesh = null;
            Renderer plinthR = plinth.GetComponent<Renderer>();
            if (plinthR is MeshRenderer)
            {
                MeshFilter mf = plinth.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
            }
            else if (plinthR is SkinnedMeshRenderer)
            {
                mesh = ((SkinnedMeshRenderer)plinthR).sharedMesh;
            }
            if (mesh != null && plinthR != null)
            {
                // Group world-space vertices by height (2 cm buckets —
                // the tiers are ~8.5 cm apart, so no two tiers merge)
                // and take the widest vertex at each height as the
                // tier's half-width (Chebyshev from the plinth centre).
                Matrix4x4 m = plinthR.localToWorldMatrix;
                var levels = new Dictionary<int, float>();
                foreach (Vector3 v in mesh.vertices)
                {
                    Vector3 w = m.MultiplyPoint3x4(v);
                    if (w.y < 0.02f) continue; // ground level, not a step
                    int key = Mathf.RoundToInt(w.y / 0.02f);
                    float half = Mathf.Max(Mathf.Abs(w.x - tp.x), Mathf.Abs(w.z - tp.z));
                    float cur;
                    if (!levels.TryGetValue(key, out cur) || half > cur)
                        levels[key] = half;
                }
                foreach (var kv in levels)
                {
                    float top = kv.Key * 0.02f;
                    if (top < 0.05f || kv.Value < 0.5f) continue;
                    VillageColliders.RegisterWalkable(tp.x, tp.z, kv.Value, top);
                }
                foundPlinth = true;
                Debug.Log("[Village] Temple plinth: registered " + levels.Count
                    + " walkable tiers from Object_25 mesh");
            }
        }
        if (!foundPlinth)
        {
            Debug.LogWarning("[Village] Temple plinth Object_25 not found — "
                + "using hardcoded tier profile (approximate)");
            float[] tops = { 0.164f, 0.248f, 0.333f, 0.417f, 0.502f, 0.587f,
                0.671f, 0.756f, 0.840f, 0.925f, 1.010f, 1.094f };
            float[] halves = { 4.949f, 4.750f, 4.552f, 4.354f, 4.156f, 3.958f,
                3.760f, 3.563f, 3.365f, 3.167f, 2.969f, 2.771f };
            for (int i = 0; i < tops.Length; i++)
                VillageColliders.RegisterWalkable(tp.x, tp.z, halves[i], tops[i]);
        }

        // Temple platform top (Object_27): walkable square from its
        // rendered bounds.
        RegisterWalkableFromBounds(temple, "Object_27");
        // Shrine blocking boxes (from rendered bounds; lower extended
        // up so the player can never jump over the walls, upper kept
        // at its real height so the player can walk under its overhang
        // on the platform ring).
        RegisterBlockFromBounds(temple, "Object_32", 10f); // lower walls
        RegisterBlockFromBounds(temple, "Object_30", 10f); // middle tower
        RegisterBlockFromBounds(temple, "Object_34", 0f);  // upper block
        // ROUND 6 (aar-paar): the gateway bell tower north of the
        // plinth (Object_39 pillar_bell + the hanging bell Object_49).
        // Measured from hindu_temple_88_62er.glb: the tower stands at
        // x 0.31..3.99, z -11.19..-9.9, 0..6.59 m on the floating temple
        // (base -0.05 after the 2026-12-04 grounding sink; the code below
        // measures live bounds, so it stays correct) — a solid bell
        // pavilion the player must walk AROUND, not through. One block
        // from the base part extended to the tower top (the base is
        // the widest part) plus the bell itself (y 1.74..3.09 — the
        // player is 1.8 m tall, so he cannot walk under it). The
        // plinth steps stay open: the tower stands 0.86 m north of
        // the plinth's north edge (-12.05) and the steps span the
        // plinth's full width, so the player reaches them around
        // either side.
        RegisterBlockFromBounds(temple, "Object_39", 6.6f);
        RegisterBlockFromBounds(temple, "Object_49", 0f);
    }

    private static void RegisterWalkableFromBounds(GameObject root, string childName)
    {
        Transform t = FindChildRecursive(root.transform, childName);
        if (t == null) return;
        Bounds b = GetChildBounds(t);
        if (b.size.x < 0.1f || b.size.z < 0.1f) return;
        VillageColliders.RegisterWalkable(b.center.x, b.center.z,
            Mathf.Max(b.size.x, b.size.z) / 2f, b.max.y);
        Debug.Log("[Village] Walkable top: " + childName + " top "
            + b.max.y.ToString("F2") + " m, half "
            + (Mathf.Max(b.size.x, b.size.z) / 2f).ToString("F2") + " m");
    }

    private static void RegisterBlockFromBounds(GameObject root, string childName, float extendUpTo)
    {
        Transform t = FindChildRecursive(root.transform, childName);
        if (t == null) return;
        Bounds b = GetChildBounds(t);
        if (b.size.x < 0.1f || b.size.y < 0.1f || b.size.z < 0.1f) return;
        if (extendUpTo > b.max.y)
            b.max = new Vector3(b.max.x, extendUpTo, b.max.z);
        VillageColliders.Register(b);
        Debug.Log("[Village] Shrine block: " + childName + " " + b.ToString("F2"));
    }

    private static Transform FindChildRecursive(Transform parent, string name)
    {
        foreach (Transform c in parent)
        {
            if (c.name == name) return c;
            Transform found = FindChildRecursive(c, name);
            if (found != null) return found;
        }
        return null;
    }

    private static Bounds GetChildBounds(Transform t)
    {
        Renderer[] rs = t.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return new Bounds(t.position, Vector3.zero);
        Bounds b = rs[0].bounds;
        foreach (Renderer r in rs) b.Encapsulate(r.bounds);
        return b;
    }

    // Phase 4: every new real model. Each load is independent — one
    // failure is logged and skipped, never fatal. .gltf bundles (soil,
    // forest floor, lanterns) load from their subfolders under
    // StreamingAssets/Models/ via the same glTFast path as .glb.
    private System.Collections.IEnumerator BuildNewModelsAsync()
    {
        // Fix-push P2-14: REAL temple (hindu_temple .glb, once only) at the
        // temple spot (2, -17) — REPLACES the primitive shell (removed
        // above). NOTE: model yaw is unverified — check the CI screenshot
        // that the entrance faces north (chowk).
        // Phase 1 real-size table: a temple with shikhar is 10-14 m tall.
        // The old ByWidth 7 made it 5.1 m tall — barely 3x the hero, so
        // Nilesh looked as big as the temple. ByHeight 10 (low end of
        // the range — the model is wider than tall, so 10 m already
        // spans 13.7 m wide).
        // ROUND 5c (feet clipping): was ColliderMode.FullBounds — the
        // whole 10 m temple (including its stepped plinth) was one
        // blocking box, so the player could never step onto the plinth
        // at all, and the feet-sink bug was invisible to the collider
        // system. Now None: RegisterTempleWalkables registers the
        // shrine as blocking boxes and the plinth tiers as walkable
        // tops, so the player walks UP the steps with his feet on the
        // step surface.
        yield return LoadProp("hindu_temple_88_62er.glb", "Temple",
            new Vector3(2f, 0f, -17f), 0f, 10f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => FixTempleGroundingAndWalkables(g), 0.1f);
        // School landmark (south-west, clear of House_3 and the jungle ring).
        // Phase 1: a pakka school is 5 m tall (the old ByWidth 7 made it
        // 2.6 m — shorter than two Nileshes stacked).
        yield return LoadProp("school-building_74_yizq.glb", "School",
            new Vector3(-16.5f, 0f, -14f), 25f, 5f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // HAVELI (Meshy, free tier) — the big missing landmark, east of
        // the chowk facing it. Set back from the jungle ring so it only
        // brushes one ring tree. Fix-push P2-17: moved 1 m west (17 -> 16).
        // Phase 1: a 2-storey haveli is 8 m tall (was ByWidth 8 -> 9.1 m).
        yield return LoadProp("meshy_haveli_86_hvl.glb", "Haveli",
            new Vector3(16f, 0f, -3.5f), -90f, 8f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds, null, 0.1f);
        // Shivling (cheap-wins 2026-11-07): the OLD 58 MB file was
        // defective (5 of 15 embedded textures zeroed) and is gone for
        // good — this is the NEW clean Mahadev (5.9 MB, 213k tris,
        // 1 texture, verified valid glTF v2), a seated Shiva murti.
        // Placed ON the shrine platform just inside the front: the
        // shrine's solid interior block scales with the temple, so at
        // the new 10 m temple the murti sits at z=-15 (was -16), still
        // just south of the block's south face.
        yield return LoadProp("mahadev_001__1__2_t4b6.glb", "Shivling",
            new Vector3(2f, 0f, -15f), 0f, 1.0f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None);
        // NANDI (cheap-wins 2026-11-07): user-sent granite Nandi,
        // decimated 441k -> 150k tris. Placed in the temple courtyard
        // NORTH of the gateway, facing the temple (yaw 180). Phase 1:
        // the temple front moved south to z=-10 when the temple grew
        // to 10 m, so the Nandi moved with it to (2, -8.8) — still in
        // the courtyard, facing the shrine, clear of the entrance.
        yield return LoadProp("granite_figure_of_a_nandi_bull_3_3z0y.glb", "Nandi",
            new Vector3(2f, 0f, -8.8f), 180f, 1.2f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None);
        // ROUND 6 (aar-paar): the Nandi is a solid granite bull in the
        // courtyard — the player must walk around it, not through it.
        // Block from its own rendered bounds (None mode keeps the
        // load, the block is the collision).
        GameObject nandiGO = GameObject.Find("Nandi");
        if (nandiGO != null) VillageColliders.Register(GetWorldBounds(nandiGO));
        // Pujari at the temple entrance, facing the chowk.
        // Phase 1: moved with the temple front to (4.5, -8.5) — just
        // outside the entrance, still east of the Nandi-shivling
        // sightline (x=2), and clear of the temple's own footprint.
        // Lighting pass 2026-11-07: yaw 0 -> 180. The close-up proved he
        // faced NORTH (toward the temple) at yaw 0 — the camera south of
        // him saw his back. Yaw 180 turns him to face the chowk (+z).
        // NULL-material note (verified from the .glb, not a defect):
        // Wolf3D_Teeth is flat white [0.8,0.8,0.8] = teeth (correct, no
        // texture needed); Material.003 is flat black [0,0,0] = footwear
        // (correct); Material.001/002 are flat-colour prop cylinders.
        // The FACE (Material.007) has its skin texture — it renders
        // skin-toned, verified in the follow-up close-up.
        // Replacement 2026-11-07: Indian Man In Dhoti, 21.6k tris,
        // RIGGED (the old 141k-tri priest had a flat grey untextured
        // face). 5 of his 9 materials have albedo textures; the rest are
        // flat colours — CHECK the screenshot: if his face renders flat
        // grey, the replacement has NOT fixed the defect.
        // Cheap-wins 2026-11-07: moved 1.6 m east (2 -> 3.6) so he no
        // longer stands on the Nandi-shivling sightline — from the chowk
        // he was hiding the Nandi behind him (same x, 1 m apart).
        // (Position NOT changed by this replacement — x stays 3.6.)
        yield return LoadProp("indian_man_in_dhoti__1__2_kfur.glb", "Pujari",
            new Vector3(4.5f, 0f, -8.5f), 270f, 1.75f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            // OVERNIGHT R2: PilotNpcIdle replaced by the day/night routine
            // (same breathing, plus a small temple-courtyard wander by day
            // and home at night). The priest no longer stands frozen.
            // PHASE 8 (Worker B): NpcWalkAnimator drives his remapped
            // walk clip (degrades silently to idle if it cannot bind).
            g => { if (g != null) { FixPujari(g); AddNpcRoutine(g, new Vector3(4.5f, 0f, -8.5f), new Vector3[] { new Vector3(3.5f, 0f, -8.5f), new Vector3(6f, 0f, -7f), new Vector3(4.5f, 0f, -8.5f) }, 0.7f, false); g.AddComponent<NpcWalkAnimator>(); } });
        // Fix pass 2026-11-08: yaw 180 faced EAST (south close-up
        // showed his face in profile pointing right) and yaw 90 faced
        // NORTH (south close-up showed only his back). Yaw 270 faces
        // SOUTH, toward the chowk, so his textured face is visible
        // from the village. PujariLight (south of him) now lights
        // his front.
        // He is rigged but has NO embedded animation clip — this call is
        // a no-op unless a clip exists; he stands in his bind pose.
        GltfModelLoader.PlayEmbeddedAnimations(GameObject.Find("Pujari"));
        // Second villager (rigged indian_man, sunglasses variant) near the handpump.
        yield return LoadProp("indian_man__sunglasses_76_gmed.glb", "Villager_Man",
            new Vector3(1.5f, 0f, 10.5f), -60f, 1.75f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            // OVERNIGHT R2: day routine — wanders the handpump / north
            // lane by day, home at night. (His embedded idle clip keeps playing.)
            // PHONE-VIDEO FIX 2026-11-09: was (6.5, 10.5) — INSIDE House_2
            // (11.5 m wide, x[3.22,14.78] z[2.23,13.77]). Now west of it.
            // PHASE 8 (Worker B): NpcWalkAnimator drives his remapped
            // walk clip (degrades silently to idle if it cannot bind).
            g => { if (g != null) { AddNpcRoutine(g, new Vector3(1.5f, 0f, 10.5f), new Vector3[] { new Vector3(1.5f, 0f, 10.5f), new Vector3(0f, 0f, 8f), new Vector3(2f, 0f, 12.5f), new Vector3(-1f, 0f, 12f) }, 0.8f, false); g.AddComponent<NpcWalkAnimator>(); } });
        GltfModelLoader.PlayEmbeddedAnimations(GameObject.Find("Villager_Man"));
        // MEERA — second main character (rigged indian_woman_in_saree,
        // like Nilesh: static pose first, animation retargeting is a later
        // step, never a blocker). Stands on the chowk lane by Nilesh's
        // house, facing the player spawn / camera.
        yield return LoadProp("indian_woman_in_saree_84_8ssr.glb", "Meera",
            new Vector3(0.5f, 0f, 6.5f), 180f, 1.70f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            // OVERNIGHT R2: day routine — wanders the chowk / Nilesh's
            // house lane by day, home at night. (Her embedded idle clip keeps playing.)
            // PHASE 8 (Worker B): NpcWalkAnimator drives her remapped
            // walk clip (degrades silently to idle if it cannot bind).
            g => { if (g != null) { AddNpcRoutine(g, new Vector3(0.5f, 0f, 6.5f), new Vector3[] { new Vector3(0.5f, 0f, 6.5f), new Vector3(-2f, 0f, 4f), new Vector3(2f, 0f, 8f), new Vector3(-3f, 0f, 9f) }, 0.8f, false); g.AddComponent<NpcWalkAnimator>(); } });
        GltfModelLoader.PlayEmbeddedAnimations(GameObject.Find("Meera"));
        // MUKHIYA (Meshy, free tier) — the old village headman. PILOT: moved
        // from the chowk (-3.5, 2.5) to his haveli (13.5, -3.5) — he is
        // UNRIGGED (no skeleton, no animation), so he must not stand in
        // the pilot area as a "living" NPC. By the haveli he reads as a
        // static elder at his own house, outside the pilot bounds.
        yield return LoadProp("meshy_mukhiya_87_mky.glb", "Mukhiya",
            new Vector3(13.5f, 0f, -3.5f), 45f, 1.75f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            // OVERNIGHT R2: the elder stays by his haveli (unrigged — he
            // cannot walk), but he is no longer a statue: breathing + he
            // turns to face a player who comes near.
            g => { MuteMukhiyaWhite(g); AddNpcRoutine(g, new Vector3(13.5f, 0f, -3.5f), null, 0f, true); });
        // Chickens (user-made on Meshy) — placed ONCE (fix-push P0-4b:
        // was 3 copies of the same 2.4M-tri file; the file itself is
        // replaced with a decimated version by another worker).
        // Phase 1: a chicken is 0.45 m tall (was ByWidth 0.6 -> ~0.67 m).
        // Phase 2 collision fix (audit O1, HIGH): the chicken stood
        // 0.5 m from the wolf — the wolf stood on/through it. Now
        // (-8.5, 9.5): 2.9 m from the wolf, 3.6 m from the matka, just
        // north of Nilesh's house wall. (Matches the new night
        // reference: chicken near the hero, left of the lane.)
        yield return LoadProp("chicken_73_eoja.glb", "Chicken_1",
            new Vector3(-8.5f, 0f, 9.5f), 40f, 0.45f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => AddAnimalRoam(g, new Vector3(-8.5f, 0f, 9.5f), 3f, 0.9f, false));
        // yield return LoadProp("chicken_73_eoja.glb", "Chicken_2",
        //     new Vector3(7f, 0f, 5.5f), -120f, 0.6f,
        //     GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.None);
        // yield return LoadProp("chicken_73_eoja.glb", "Chicken_3",
        //     new Vector3(11f, 0f, -4.5f), 200f, 0.6f,
        //     GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.None);
        // Small props: wicker basket by the well, wooden stand by Nilesh's door.
        yield return LoadProp("historic_miscellaneous_basket_wicker_old_03_xdwjadj_mid_51_y3o8.glb", "Basket",
            new Vector3(-3f, 0f, -1.5f), 30f, 0.7f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds);
        yield return LoadProp("historic_miscellaneous_stand_wood_old_05_xeokah0_mid_50_69zs.glb", "WoodStand",
            new Vector3(-5.5f, 0f, 3.5f), -20f, 1.1f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // ROUND 4 (ground): the three single-quad ground tiles are
        // DELETED — SandstoneGround, SoilGround and ForestFloor were
        // the same defect as the Round 3 oval patches: a flat texture
        // tile (one 1024 KTX2 stretched over a 5-8 m quad) with a hard
        // edge sitting on top of the macro-textured ground plane.
        // SoilGround was the big smooth tan slab in front of the houses
        // (phone frames 22s/25s/28s/30s). The ground underneath is
        // already the Round 3 macro mud (wet lanes + cobble + blotches
        // baked in, incl. spots at (-4, 12)), so deletion leaves
        // textured ground, not a hole.
        // (LoadProp calls removed — see git history for the originals.)

        // Shamshan (south-east corner): grave stone set + small grave.
        // Fix-push P2-17: moved 2 m east (17 -> 19 / 14.5 -> 16.5) so the
        // graves no longer overlap House_6's corner (~0.25 m before).
        // Phase 1: House_6 grew to 5.5 m tall (9 m wide), so the whole
        // cluster shifts ~0.5-1 m south-east again to stay clear of it.
        // Phase 2 collision fix (audit O8): the pyre stood 1.58 m from
        // the grave stones (half-sum ~2.65 m) and the fire place 0.3 m
        // from the small grave — the whole shamshan cluster overlapped
        // itself. Spread along the SE jungle edge: graves stay, pyre
        // goes east (2.7 m from the graves), fire goes west (2.7 m from
        // the small grave), small grave goes south-east (3.4 m from the
        // graves). All clear of House_6 and the ring trunks.
        yield return LoadProp("grave_stone_collection_64_7j05.glb", "GraveStones",
            new Vector3(19.5f, 0f, -18.5f), 0f, 3.5f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds);
        // Fix-push P2-14: shamshan pyre (woodpile) + fire, by the graves.
        yield return LoadProp("woodpile_game_ready_asset_91_qdgo.glb", "PyreWood",
            new Vector3(22f, 0f, -19.5f), 20f, 1.8f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds);
        yield return LoadProp("small_fire_place_90_23ou.glb", "ShamshanFire",
            new Vector3(15f, 0f, -19.5f), 0f, 1.5f,
            GltfModelLoader.NormalizeMode.ByWidth, GltfModelLoader.ColliderMode.FullBounds);
        // Phase B: BHUMIJA SHIKARA (replacement 2026-11-07) — a real
        // 12th-century Hoysala shrine scan (150k tris, albedo-only) as the
        // OLD ABANDONED temple at the north-east jungle edge, once only,
        // far from the chowk and the main hindu temple (2, -17). A place
        // nobody goes to. (User's FINAL choice after two flips; Old Ruined
        // Temple stays on disk as backup only — do NOT place it.)
        yield return LoadProp("Bhumija.glb", "AngkorTemple",
            new Vector3(21f, 0f, 12f), -90f, 9f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds,
            FixBhumija);
        // Follow-up 2026-11-07: Abandoned hospital building (54,041 tris,
        // 21 meshes, 11 materials, ALL full PBR) replaces the decimated
        // kralls clinic (149,968 tris, 724 meshes / 60 materials) — same
        // spot at the west village edge facing the chowk. 21 vs 724 meshes
        // is a huge draw-call win.
        // Phase 1: the old ByWidth 6 made the 3-storey hospital 2.6 m
        // tall. ByHeight 6 (a long low block — the model is 3.5x wider
        // than tall) and moved 4.5 m east to (-13.5, -2) so its 14 m
        // length still fits inside the jungle ring.
        yield return LoadProp("abandoned_hospital_building_20_2516.glb", "Clinic",
            new Vector3(-13.5f, 0f, -2f), 90f, 6f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.FullBounds);
        // PHASE 4 (2026-12-04): the wooden dock/pier is REMOVED. It was
        // placed as "the pier at the water's edge; river comes later" —
        // the river never came, and the audit says replace or remove
        // (no river in the scene). No Phase 3 screenshot frames it as a
        // coherent feature (it sits just outside the aerial frame and
        // only its plank edge shows in main-scene-angle2), it had no
        // gameplay role, and no test references it. FixDockFence is
        // deleted with it; the ring-tree keep-out at (-7, 19) is dropped
        // (a ring tree may now grow there — it is jungle edge). The GLB
        // blob Assets/StreamingAssets/Models/dock_pier_78_n66e.glb (+ its
        // .meta, if any) must be deleted from the repo at push time.
        // Lanterns: brass diya inside Nilesh's house, chowk lantern by the lamp.
        // Phase 1: the player's hut shrank to 4 m tall (z span 4.93-7.07),
        // so the house diya moved from z=4.5 to z=5.5 to stay inside it.
        // Phase 2 collision fix (audit O6): the house diya stood in the
        // bed/medicine cluster. Now the north-west corner (-10.8, 6.6):
        // 1.8 m from the bed, inside the hut (z span 4.93-7.07).
        yield return LoadProp("brass_diya_lantern.glb", "DiyaLantern",
            new Vector3(-10.8f, 0f, 6.6f), 0f, 0.45f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None);
        yield return LoadProp("Lantern_01.glb", "ChowkLantern",
            new Vector3(3.2f, 0f, 2.2f), 0f, 0.9f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None);
        // Neem substitute (PlantCatalog Realistic HD Chinaberry tree,
        // CC-BY, 221,798 tris): ONE instance only (cheap-wins 2026-11-07:
        // was 2 instances = 444k tris; the second one on the north lane
        // is removed — the tree itself is the best in the project, the
        // count was the cost). South of the chowk. Trunk-only collider
        // like the other real trees, so the canopy never walls off an area.
        // Phase 1: the temple grew to 10 m tall and its front now sits
        // at z=-10, so the tree moved from (4, -10) to (8, -4) — still
        // north of the chowk, clear of the temple's front face, and 8 m
        // tall like a real neem.
        yield return LoadProp("realistic_hd_chinaberry_tree_1330_83_1wiy.glb", "Tree_Neem1",
            new Vector3(8f, 0f, -4f), 0f, 8f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.Trunk, null, 0.2f);
        // FBX props (native Unity import, under Assets/Resources/):
        // fallen pine at the north-west jungle edge, small grave in the shamshan.
        RunStep("FallenPine", delegate
        {
            GameObject pine = InstantiateResourceModel("FallenPine/FallenPine", "FallenPine",
                new Vector3(-18f, 0f, 18f), 40f, 4f, false);
            if (pine == null) Debug.LogWarning("[Village] Fallen pine FBX not placed");
            // ROUND 6 (aar-paar): a fallen trunk is solid — the player
            // must walk around it, not through it.
            else VillageColliders.Register(GetWorldBounds(pine));
        });
        RunStep("SmallGrave", delegate
        {
            // SmallGrave FBX is a FLAT slab (raw 1.1 wide x 0.23 thick x 2.2
            // long) — normalise by WIDTH to a real 2.2 m grave length.
            // ByHeight (old: 1.2 m tall) scaled it to a 13 m wide slab.
            // Phase 2: moved with the rest of the shamshan cluster to
            // (18, -21.5), clear of the grown House_6 and of the fire
            // place's new spot (15, -19.5).
            GameObject grave = InstantiateResourceModel("SmallGrave/SmallGrave", "SmallGrave",
                new Vector3(18f, 0f, -21.5f), -30f, 2.2f, false);
            if (grave == null) Debug.LogWarning("[Village] Small grave FBX not placed");
            // ROUND 6 (aar-paar): a grave slab is solid ground furniture.
            else VillageColliders.Register(GetWorldBounds(grave));
        });
    }

    // Instantiates a natively-imported FBX (under Assets/Resources/) and
    // normalises it by rendered bounds, the same way GltfModelLoader
    // normalises .glb/.gltf models: uniform scale to the target size,
    // footprint centred on pos, base on the ground. Rotation is applied
    // AFTER normalising (a yawed footprint would break the centre shift).
    // Returns null on any failure — never throws.
    private GameObject InstantiateResourceModel(
        string resourcePath, string goName, Vector3 pos, float yaw,
        float targetSize, bool byHeight)
    {
        try
        {
            GameObject prefab = Resources.Load<GameObject>(resourcePath);
            if (prefab == null)
            {
                Debug.LogWarning("[Village] Resource model missing: " + resourcePath);
                return null;
            }
            GameObject go = Object.Instantiate(prefab, pos, Quaternion.identity, villageRoot);
            go.name = goName;
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
            {
                Debug.LogWarning("[Village] Resource model has no renderers: " + resourcePath);
                return go;
            }
            Bounds b = renderers[0].bounds;
            foreach (Renderer r in renderers)
            {
                b.Encapsulate(r.bounds);
            }
            float dim = byHeight ? b.size.y : Mathf.Max(b.size.x, b.size.z);
            if (dim > 0.001f)
            {
                float s = targetSize / dim;
                if (s > 0.0001f && s < 1000f)
                {
                    go.transform.localScale = Vector3.one * s;
                    renderers = go.GetComponentsInChildren<Renderer>();
                    b = renderers[0].bounds;
                    foreach (Renderer r in renderers)
                    {
                        b.Encapsulate(r.bounds);
                    }
                    Vector3 shift = new Vector3(pos.x - b.center.x, -b.min.y, pos.z - b.center.z);
                    GameObject content = new GameObject("ModelRoot");
                    content.transform.SetParent(go.transform, false);
                    Transform[] children = new Transform[go.transform.childCount];
                    int n = 0;
                    foreach (Transform child in go.transform)
                    {
                        if (child != content.transform)
                        {
                            children[n++] = child;
                        }
                    }
                    for (int i = 0; i < n; i++)
                    {
                        children[i].SetParent(content.transform, true);
                    }
                    content.transform.localPosition = shift / s;
                }
            }
            go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Debug.Log("[Village] Resource model placed: " + resourcePath + " as " + goName);
            return go;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Resource model failed: " + resourcePath + " — " + e.Message);
            return null;
        }
    }

    private void BuildMoon()
    {
        // Big pale moon low in the sky + soft glow. DayNightCycle fades it in at night.
        // Lighting pass 2026-11-07: bigger disc (8 m, was 6) + wider glow
        // (20 m, was 16) — the reference's big full moon is the night's
        // anchor, and the old moon read as a small dim ball.
        // Fix pass 2026-11-08: the moon is a bright pale disc with a
        // wide glow halo. The disc is the original emissive sphere
        // (which renders as a visible pale disc). Fog is DISABLED on
        // the disc (_Fog 0): the moon sits 57 m out, and the night
        // fog was swallowing its emission and turning it into a dark
        // disc. DayNightCycle.SetMoon drives the disc's emission
        // colour. (The crater texture could not be made to show in
        // this headless render — Unlit rendered it black, the quad
        // invisible — so the disc stays a pale emissive disc; the
        // texture file moon_surface.png remains in the project.)
        // Phase 2 (new references, 2026-11-08): the moon is the night's
        // anchor in BOTH reference images — a BIG full moon high in a
        // dark blue sky. The old 8 m disc at 57 m read small and dim.
        // Now 11 m at ~52 m (about 12 degrees across, like the
        // reference) with a wider halo. This is a position/size change,
        // not another material tweak: DayNightCycle drives its brightness.
        // (The "_Fog 0" fog-disable claim that used to sit here was a
        // no-op — see the Phase 4 note below.)
        // Phase 4 (2026-12-04): moved closer (was (-24,28,-36), 52 m out,
        // scale 11) and shrunk to match, so the disc keeps its ~12-degree
        // angular size while the night Exp2 fog (density 0.018) bites far
        // less: fog factor 58% -> ~32%. The old "_Fog 0" + DisableKeyword
        // ("_FOG") lines were no-ops — URP Lit has no "_Fog" property and
        // URP fog keywords are FOG_LINEAR / FOG_EXP / FOG_EXP2, not
        // "_FOG" — so they are replaced by the real keyword disables
        // below (belt-and-braces; the distance move is the mechanism CI
        // can verify). Phase 3 night2 proves the disc itself already
        // renders bright white (emission 2.5 beats the fog mix); what was
        // actually missing was the halo — the glow quad's front face is
        // -Z, so it is backface-culled from the south, where the night
        // cameras sit. The moon glow is now double-sided + fog-immune.
        // JUDGEMENT CALL: an old note says flipping the quad's winding
        // made the halo visible but "turned the moon disc DARK". The
        // arithmetic disagrees (white radial glow at 0.55 alpha over a
        // white disc can only grey it slightly), but if CI night2 shows
        // a dark disc again, revert the doubleSided flag on the MoonGlow
        // call below — one argument, no other change.
        // NOTE: the disc is still a plain pale sphere (the crater
        // texture attempt was abandoned 2026-11-08); this fix is about
        // fog + halo, not surface detail.
        moonMaterial = MakeEmissive("Moon", new Color(0.85f, 0.88f, 0.95f), new Color(0.25f, 0.25f, 0.3f));
        moonMaterial.DisableKeyword("FOG_LINEAR");
        moonMaterial.DisableKeyword("FOG_EXP");
        moonMaterial.DisableKeyword("FOG_EXP2");
        GameObject moon = Sphere("Moon", new Vector3(-16f, 19f, -24f), new Vector3(7.3f, 7.3f, 7.3f), moonMaterial, villageRoot);
        Destroy(moon.GetComponent<Collider>());
        // OVERNIGHT R1: the disc starts HIDDEN — DayNightCycle.SetMoon
        // fades it in at night and hides it by day (audit 4.4: pale disc
        // in the day sky). Without this the moon is visible for the first
        // frames before the cycle's first ApplyDay runs.
        moonGO = moon;
        moon.SetActive(false);
        moonGlow = MakeGlowQuad("MoonGlow", new Vector3(-16f, 19f, -24f), 23f, new Color(0.7f, 0.75f, 0.95f, 0.55f), true, true);
        // PHASE 3: SetupSystems now runs at the core gate, before this moon
        // exists — hand it to the live cycle now that it is built.
        DayNightCycle cycle = GetComponent<DayNightCycle>();
        if (cycle != null)
        {
            cycle.moonMaterial = moonMaterial;
            cycle.moonObject = moonGO;
            cycle.moonGlow = moonGlow;
        }
    }

    // ------------------------------------------------------------------
    // VILLAGE EXPANSION (DESIGN.md §5/§6/§7/§10.1)
    // ------------------------------------------------------------------
    // Load-once-and-clone: GltfModelLoader.LoadModel has NO cache (Audit
    // A), so every expansion object is either a fresh load at a NEW
    // height (exactly one: E at 4.0 m — see BuildExpansionHouses) or an
    // Instantiate clone of an already-loaded live object. Never a
    // primitive-house fallback: a missing source leaves its slot empty
    // and logs a warning for the validator to report.

    private static string CacheKey(string file, float size)
    {
        return file + "@" + size.ToString("F2");
    }

    // The only new loading entry point. Cache-hit: clone the cached holder
    // (no re-parse), run fixup on the CLONE, report it. Cache-miss: one
    // LoadModel, fixup on the fresh holder, then cache it. Existing steps
    // were migrated to this (BuildRealHouse, LoadProp) so the cache is warm
    // before the expansion step runs; the miss path is behaviour-identical
    // to the old direct LoadModel call. NOTE: no 5 cm sink here — the sink
    // applies to EXPANSION objects only (CloneModel / House_7). Sinking
    // the migrated existing loads would drop the player house 5 cm and
    // eat half the door-lintel clearance (1.85 m opening, Nilesh clears
    // by ~10 cm).
    private System.Collections.IEnumerator LoadModelCached(
        string file, Transform parent, string goName, Vector3 pos, float yaw, float size,
        GltfModelLoader.NormalizeMode normMode, GltfModelLoader.ColliderMode colMode,
        System.Action<GameObject> onLoaded, System.Action<GameObject> fixup)
    {
        string key = CacheKey(file, size);
        GameObject cached;
        if (_modelCache.TryGetValue(key, out cached) && cached != null)
        {
            Bounds cb;
            float cMinY;
            // A cache-hit clone gets the same collider the loader would
            // have registered for a fresh load (FullBounds only); the
            // hit path never triggers in the current flow (no duplicate
            // file@size load exists), but the behaviour must match if it
            // ever does.
            bool registerCollider = colMode == GltfModelLoader.ColliderMode.FullBounds;
            GameObject clone = CloneModel(cached, goName, pos, yaw, registerCollider, true, out cb, out cMinY);
            if (clone != null && fixup != null) fixup(clone);
            if (onLoaded != null) onLoaded(clone);
            yield break;
        }
        GameObject loaded = null;
        yield return GltfModelLoader.LoadModel(
            file, parent, goName, pos, yaw, size, normMode, colMode, g => loaded = g);
        if (loaded != null)
        {
            if (fixup != null) fixup(loaded);
            _modelCache[key] = loaded;
        }
        if (onLoaded != null) onLoaded(loaded);
    }

    // Shift an object so its rendered bounds sit at targetMinY (DESIGN §6).
    private static void SinkToGround(GameObject go, float targetMinY)
    {
        if (go == null) return;
        Bounds b = GetWorldBounds(go);
        float shift = b.min.y - targetMinY;
        if (Mathf.Abs(shift) > 0.001f) go.transform.position -= Vector3.up * shift;
    }

    // CloneModel (DESIGN §5.3): Instantiate from a cached source, rename,
    // place, yaw. The source was already normalised to its target height,
    // so a clone at the SAME height needs no rescale; a different height
    // is a second cache entry, never a rescaled clone. Sinks to
    // bounds.min.y = -0.05 when sinkToGround (DESIGN §6). Registers a
    // FullBounds-equivalent block itself when registerCollider (the
    // loader's FullBounds path is NOT available to a clone). Strips the
    // behaviours that must not duplicate: a copied AnimalRoam would roam
    // from the SOURCE's home, a copied Light would add a real-time light.
    // Never static-batches a clone (DESIGN §8.2: new houses stay individual).
    private GameObject CloneModel(GameObject source, string goName, Vector3 pos, float yaw,
        bool registerCollider, bool sinkToGround, out Bounds bounds, out float expMinY)
    {
        bounds = new Bounds(pos, Vector3.zero);
        expMinY = 0f;
        if (source == null)
        {
            Debug.LogWarning("[Village] CloneModel skipped, null source: " + goName);
            return null;
        }
        GameObject c = Object.Instantiate(source, villageRoot);
        c.name = goName;
        c.transform.position = pos;
        c.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        c.isStatic = false;
        foreach (AnimalRoam a in c.GetComponents<AnimalRoam>()) Object.Destroy(a);
        foreach (NpcRoutine n in c.GetComponents<NpcRoutine>()) Object.Destroy(n);
        foreach (Light l in c.GetComponentsInChildren<Light>()) Object.Destroy(l);
        c.SetActive(true);
        if (sinkToGround) SinkToGround(c, -0.05f);
        bounds = GetWorldBounds(c);
        expMinY = sinkToGround ? -0.05f : bounds.min.y;
        if (registerCollider) RegisterExpansionBlock(goName, bounds);
        return c;
    }

    // Per-clone wear tint (DESIGN §1.4): clone each distinct shared
    // material named matName ONCE per clone and multiply its base colour —
    // the source's shared materials are untouched, and only ONE extra
    // material instance is created per call (see the §8.1 count note in
    // the build report). Never renderer.material (that forks per renderer).
    private void TintCloneMaterial(GameObject clone, string matName, Color mult)
    {
        if (clone == null) return;
        Dictionary<Material, Material> map = new Dictionary<Material, Material>();
        foreach (Renderer r in clone.GetComponentsInChildren<Renderer>())
        {
            Material[] shared = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < shared.Length; i++)
            {
                Material m = shared[i];
                if (m == null || m.name != matName) continue;
                Material tinted;
                if (!map.TryGetValue(m, out tinted))
                {
                    tinted = new Material(m);
                    tinted.name = m.name + "_ExpansionTint";
                    if (tinted.HasProperty("_BaseColor"))
                    {
                        Color b = tinted.GetColor("_BaseColor");
                        tinted.SetColor("_BaseColor", new Color(b.r * mult.r, b.g * mult.g, b.b * mult.b, b.a));
                    }
                    map[m] = tinted;
                    _expansionNewMaterials.Add(tinted.name);
                }
                shared[i] = tinted;
                changed = true;
            }
            if (changed) r.sharedMaterials = shared;
        }
    }

    private void RegisterExpansionBlock(string name, Bounds b)
    {
        VillageColliders.Register(b);
        _expansionColliderNames.Add(name);
    }

    private void NoteExpansionEntry(string name, Bounds b, float expMinY, bool needsCollider,
        string kind, float expW, float expD, float expH, float yaw, string file)
    {
        _expansionLayout.Add(new VillageLayoutData.ExpansionEntry
        {
            name = name,
            file = file,
            kind = kind,
            bounds = b,
            yaw = yaw,
            expW = expW,
            expD = expD,
            expH = expH,
            expMinY = expMinY,
            needsCollider = needsCollider,
        });
    }

    // Belt-and-braces warm-up: any expansion source the migrated helpers
    // did not cache (e.g. a step that still calls LoadModel directly) is
    // resolved from the live scene by name. A source that is neither cached
    // nor found leaves its clones skipped with a warning.
    private void WarmExpansionCache()
    {
        string[,] sources = new string[,]
        {
            { VillageLayoutData.FileHouseE, "5.5", "House_5" },
            { VillageLayoutData.FileHouseC, "3.5", "House_3" },
            { VillageLayoutData.FileHouseD, "3.5", "House_4" },
            { VillageLayoutData.FileHandpump, "1.3", "Handpump" },
            { VillageLayoutData.FileLantern, "0.9", "ChowkLantern" },
            { VillageLayoutData.FileCow, "1.45", "Cow" },
            { VillageLayoutData.FileGoat, "0.7", "Goat" },
            { VillageLayoutData.FileBasket, "0.7", "Basket" },
            { VillageLayoutData.FileMatka, "0.5", "Matka" },
        };
        for (int i = 0; i < sources.GetLength(0); i++)
        {
            string file = sources[i, 0];
            float size;
            if (!float.TryParse(sources[i, 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out size)) continue;
            string key = CacheKey(file, size);
            GameObject cached;
            if (_modelCache.TryGetValue(key, out cached) && cached != null) continue;
            GameObject found = GameObject.Find(sources[i, 2]);
            if (found != null)
            {
                _modelCache[key] = found;
                Debug.Log("[Village] Expansion cache warmed from scene: " + file + " @" + size.ToString("F1") + " (" + sources[i, 2] + ")");
            }
            else
            {
                Debug.LogWarning("[Village] Expansion source not loaded, its clones will be skipped: " + file + " (expected " + sources[i, 2] + ")");
            }
        }
    }

    private bool TryGetSource(string file, float size, out GameObject src)
    {
        if (_modelCache.TryGetValue(CacheKey(file, size), out src) && src != null) return true;
        src = null;
        Debug.LogWarning("[Village] Expansion source missing (not loaded, clones skipped): " + file + " @" + size.ToString("F1"));
        return false;
    }

    // DESIGN.md §10.1: after NewModels, before WarmLights. Houses first
    // (Table A, then Table B if its gate is met), then landmarks in §3
    // order. Lanes are NOT built here — they are baked into the ground
    // macro texture (§2.2); this step only logs the polylines it serves.
    private System.Collections.IEnumerator BuildExpansionAsync()
    {
        WarmExpansionCache();
        yield return BuildExpansionHouses();
        if (buildFinished) yield break;
        RunStep("ExpansionHandpumps", BuildExpansionHandpumps);
        if (buildFinished) yield break;
        RunStep("ExpansionChabutra", BuildExpansionChabutra);
        if (buildFinished) yield break;
        RunStep("ExpansionKirana", BuildExpansionKirana);
        if (buildFinished) yield break;
        RunStep("ExpansionPond", BuildExpansionPond);
        if (buildFinished) yield break;
        RunStep("ExpansionFields", BuildExpansionFields);
        if (buildFinished) yield break;
        RunStep("ExpansionCattleShed", BuildExpansionCattleShed);
        if (buildFinished) yield break;
        RunStep("ExpansionHaystacks", BuildExpansionHaystacks);
        if (buildFinished) yield break;
        RunStep("ExpansionCharpais", BuildExpansionCharpais);
        if (buildFinished) yield break;
        RunStep("ExpansionClotheslines", BuildExpansionClotheslines);
        if (buildFinished) yield break;
        RunStep("ExpansionLampPosts", BuildExpansionLampPosts);
        int clones = 0, houses = 0;
        foreach (VillageLayoutData.ExpansionEntry e in _expansionLayout)
        {
            if (e.kind == "house") houses++;
            if (e.file != "") clones++;
        }
        Debug.Log("[Village] Expansion done: " + houses + " new houses, " + _expansionLayout.Count
            + " layout entries, lanes A/B/C/D"
            + (VillageLayoutData.House13Builds ? "+B2" : " (B2 omitted — House_13 skipped)")
            + " stamped in the ground macro texture; panchayat OPTIONAL/deferred (DESIGN §3)");
    }

    // Houses (SALVAGED TABLE — jointly SAT-verified 2026-11-27, true GLB
    // footprints; DESIGN Table A is superseded: 4 of its 6 houses FAIL
    // against the true footprints). 5 houses: House_7, House_8, House_9,
    // House_10, House_12. House_11 DROPPED (Wolf/Chicken roam discs
    // intrude 1.75 m / 1.54 m and AnimalRoam.PickTarget() never rejects
    // inside-house targets); House_13 DROPPED (haveli 7.04 m > 6.0 m).
    private System.Collections.IEnumerator BuildExpansionHouses()
    {
        // House_7 — E at 4.0 m. The source House_5 is 5.5 m, and §5.3
        // forbids rescaling a clone (it would shrink the footprint to
        // 4.2 x 3.2 against the SAT-verified 6.57 x 4.22), so this is the
        // ONE fresh load of the round, cached as file@4.0 (the §5.3
        // keyed second-height entry). House_8 + House_12 clone from it.
        // DESIGN §5.4's "0 new unique loads / 18 clones" cannot hold as
        // written for E (its table rows sum to 20, not 18); this round is
        // 1 fresh load + 17 clones = 18 expansion GLB objects (see the
        // build report for the full count).
        GameObject house7 = null;
        yield return LoadModelCached(VillageLayoutData.FileHouseE, villageRoot, "House_7",
            new Vector3(-17.25f, 0f, 7.75f), 0f, 4.0f,
            GltfModelLoader.NormalizeMode.ByHeight, GltfModelLoader.ColliderMode.None,
            g => house7 = g, g => WeatherHutPlaster(g));
        if (house7 != null)
        {
            SinkToGround(house7, -0.05f);
            Bounds b7 = GetWorldBounds(house7);
            RegisterExpansionBlock("House_7", b7);
            NoteExpansionEntry("House_7", b7, -0.05f, true, "house", 6.57f, 4.22f, 4.0f, 0f, VillageLayoutData.FileHouseE);
        }
        else
        {
            Debug.LogWarning("[Village] Expansion: House_7 failed to load — slot left empty (no primitive fallback)");
        }

        // House_8 — clone of House_7 (same E@4.0 holder), yaw 90, soot-darkened walls.
        // MOVED south z 2.5 -> 1.5 (salvaged table; min margins ring 0.64, Clinic 1.27).
        GameObject e40;
        if (TryGetSource(VillageLayoutData.FileHouseE, 4.0f, out e40))
        {
            Bounds b;
            float minY;
            GameObject h8 = CloneModel(e40, "House_8", new Vector3(-18.25f, 0f, 1.5f), 90f, true, true, out b, out minY);
            if (h8 != null)
            {
                TintCloneMaterial(h8, "Material.002", new Color(0.75f, 0.72f, 0.70f));
                NoteExpansionEntry("House_8", b, minY, true, "house", 6.57f, 4.22f, 4.0f, 90f, VillageLayoutData.FileHouseE);
            }
        }

        // House_9 + House_10 — D clones from House_4 (3.5 m, same height).
        // House_9 MOVED south z 0.1 -> -0.55 (salvaged table; valid window
        // [-0.57,-0.55], -0.54 FAILS; binding margin only 0.06 m to the
        // player WALL box — the live validator re-confirms it in V4).
        GameObject d35;
        if (TryGetSource(VillageLayoutData.FileHouseD, 3.5f, out d35))
        {
            Bounds b;
            float minY;
            GameObject h9 = CloneModel(d35, "House_9", new Vector3(-8.5f, 0f, -0.55f), 0f, true, true, out b, out minY);
            if (h9 != null) NoteExpansionEntry("House_9", b, minY, true, "house", 5.5f, 5.5f, 3.5f, 0f, VillageLayoutData.FileHouseD);
            GameObject h10 = CloneModel(d35, "House_10", new Vector3(-7.75f, 0f, -17.0f), 0f, true, true, out b, out minY);
            if (h10 != null) NoteExpansionEntry("House_10", b, minY, true, "house", 5.5f, 5.5f, 3.5f, 0f, VillageLayoutData.FileHouseD);
            Debug.Log("[Village] Expansion: House_10 moss-thatch wear NOT applied — the D-model thatch material name is unverified (forking blind could tint the walls); see build report");
        }

        // House_11 DROPPED (salvaged table): the D-at-(-4.5,13.0) swap
        // passes hard constraints, but the Wolf (-6,8) r4 and Chicken
        // (-8.5,9.5) r3 roam discs intrude 1.75 m / 1.54 m into the
        // footprint, and AnimalRoam.PickTarget() picks a random point in
        // the disc with NO validity check — a target inside the house
        // makes the animal press against the wall for up to 1.5 s, give
        // up, pause 2-4 s, and repeat. No House_11 object is built.

        // House_12 — E clone from the E@4.0 holder (MODEL SWAP C->E),
        // yaw -90. The E model's front face is Unity -Z (the only face
        // with door openings — see the build report's door-face analysis),
        // so yaw -90 puts the front EAST onto Lane B. Footprint
        // SAT-identical to yaw 90 (6.57 x 4.22 world 4.22 x 6.57).
        if (TryGetSource(VillageLayoutData.FileHouseE, 4.0f, out e40))
        {
            Bounds b;
            float minY;
            GameObject h12 = CloneModel(e40, "House_12", new Vector3(3.1f, 0f, -4.0f), -90f, true, true, out b, out minY);
            if (h12 != null) NoteExpansionEntry("House_12", b, minY, true, "house", 6.57f, 4.22f, 4.0f, -90f, VillageLayoutData.FileHouseE);
        }

        // House_13 — DROPPED, permanently gated OFF (DESIGN Table B).
        // The haveli's MEASURED N-S extent is 7.04 m (> 6.0 m), so
        // House13Builds is false and this block never runs. At
        // (16.05, 2.0) House_13 would penetrate the haveli by 0.13 m;
        // alternative pocket spots also fail. Do NOT nudge it west or
        // south to force it in, and do NOT flip the gate constant.
        if (VillageLayoutData.House13Builds)
        {
            if (TryGetSource(VillageLayoutData.FileHouseE, 4.0f, out e40))
            {
                Bounds b;
                float minY;
                GameObject h13 = CloneModel(e40, "House_13", new Vector3(16.05f, 0f, 2.0f), 0f, true, true, out b, out minY);
                if (h13 != null) NoteExpansionEntry("House_13", b, minY, true, "house", 6.57f, 4.22f, 4.0f, 0f, VillageLayoutData.FileHouseE);
            }
        }
        else
        {
            Debug.Log("[Village] Expansion: House_13 SKIPPED — haveli N-S extent gate (HaveliTrueNSExtentM="
                + VillageLayoutData.HaveliTrueNSExtentM.ToString("0.00") + " m measured > 6.0; House_13 DROPPED, see VillageLayoutData)");
        }
        Debug.Log("[Village] Expansion: panchayat building OPTIONAL/deferred — no free 6 m slot inside |20| (DESIGN §3); not built.");
    }

    private void BuildExpansionHandpumps()
    {
        GameObject src;
        if (!TryGetSource(VillageLayoutData.FileHandpump, 1.3f, out src)) return;
        Bounds b;
        float minY;
        GameObject hp2 = CloneModel(src, "Handpump_2", new Vector3(-1f, 0f, 18f), 0f, true, true, out b, out minY);
        if (hp2 != null) NoteExpansionEntry("Handpump_2", b, minY, true, "prop", 0.8f, 0.8f, 1.3f, 0f, VillageLayoutData.FileHandpump);
        GameObject hp3 = CloneModel(src, "Handpump_3", new Vector3(10.5f, 0f, -3f), 30f, true, true, out b, out minY);
        if (hp3 != null) NoteExpansionEntry("Handpump_3", b, minY, true, "prop", 0.8f, 0.8f, 1.3f, 30f, VillageLayoutData.FileHandpump);
    }

    private void BuildExpansionChabutra()
    {
        // PHASE 11 (2026-12-05, banyan layout fix): moved with the hero
        // banyan (19, 5) -> (3.5, 19.5) — the platform is the tree's base.
        GameObject box = BoxShared("Chabutra", new Vector3(3.5f, 0.2f, 19.5f), new Vector3(3.0f, 0.4f, 3.0f), matStone, villageRoot);
        // Trunk-through-platform exception (DESIGN §3): the banyan trunk
        // passes through the platform by design; the trunk's Trunk block
        // stays, and the platform top is a walkable (0.40 m < StepUp 0.45).
        // No Block for the platform itself — it is walked on, not into.
        VillageColliders.RegisterWalkable(3.5f, 19.5f, 1.5f, 0.40f);
        Bounds b = GetWorldBounds(box);
        NoteExpansionEntry("Chabutra", b, 0f, false, "landmark", 3.0f, 3.0f, 0.4f, 0f, "");
    }

    private void BuildExpansionKirana()
    {
        // House_12 IS the kirana shop (DESIGN §3): counter across its EAST
        // front (faces Lane B), striped awning above it, baskets + matka
        // on the counter, one hanging lantern. No new GLB, no new door.
        // RE-FIT 2026-11-27 (salvaged table): House_12 is now the E model
        // at yaw -90, whose front face (Unity -Z, the only face with door
        // openings) faces EAST — the east wall is at x 5.21, so the shop
        // sits at x 5.45-6.2. The OLD C-model counter at x 6.65 overlapped
        // House_4 by 0.6 x 0.65 m (earlier audit missed it); this re-fit
        // fixes that (counter vs House_4 gap 0.20 m). The awning is
        // narrowed to 1.0 m and centred at x 5.65 so its plan footprint
        // clears House_4's true west edge (x 6.25) — the rotated panels
        // span x ~5.18-6.12. The matka moved to z -3.9 so it clears
        // House_4's north edge (z -4.25) by 0.10 m.
        GameObject counter = BoxShared("KiranaCounter", new Vector3(5.75f, 0.45f, -4f), new Vector3(0.6f, 0.9f, 1.8f), matWood, villageRoot);
        Bounds cb = GetWorldBounds(counter);
        RegisterExpansionBlock("KiranaCounter", cb);
        NoteExpansionEntry("KiranaCounter", cb, 0f, true, "landmark", 0.6f, 1.8f, 0.9f, 0f, "");
        if (_awningClothMat == null)
        {
            _awningClothMat = MakeFlat("KiranaAwningCloth", new Color(0.72f, 0.25f, 0.16f), 0.4f);
            if (_awningClothMat != null)
            {
                _awningClothMat.enableInstancing = true;
                _expansionNewMaterials.Add(_awningClothMat.name);
            }
        }
        GameObject awnParent = new GameObject("KiranaAwning");
        awnParent.transform.SetParent(villageRoot, false);
        awnParent.transform.position = new Vector3(5.65f, 2.45f, -4f);
        GameObject p1 = BoxShared("KiranaAwning_N", new Vector3(5.65f, 2.45f, -4.45f), new Vector3(1.0f, 0.05f, 1.0f), _awningClothMat, awnParent.transform);
        p1.transform.rotation = Quaternion.Euler(0f, 0f, -20f);
        GameObject p2 = BoxShared("KiranaAwning_S", new Vector3(5.65f, 2.45f, -3.55f), new Vector3(1.0f, 0.05f, 1.0f), _awningClothMat, awnParent.transform);
        p2.transform.rotation = Quaternion.Euler(0f, 0f, -20f);
        Bounds ab = GetWorldBounds(awnParent);
        NoteExpansionEntry("KiranaAwning", ab, ab.min.y, false, "landmark", 1.0f, 2.0f, 0.05f, 0f, "");
        GameObject basketSrc, matkaSrc, lanternSrc;
        if (TryGetSource(VillageLayoutData.FileBasket, 0.7f, out basketSrc))
        {
            Bounds b;
            float minY;
            GameObject b1 = CloneModel(basketSrc, "KiranaBasket_1", new Vector3(5.75f, 0.9f, -4.7f), 0f, false, false, out b, out minY);
            if (b1 != null) NoteExpansionEntry("KiranaBasket_1", b, minY, false, "prop", 0.7f, 0.7f, 0.7f, 0f, VillageLayoutData.FileBasket);
            GameObject b2 = CloneModel(basketSrc, "KiranaBasket_2", new Vector3(5.75f, 0.9f, -3.3f), 0f, false, false, out b, out minY);
            if (b2 != null) NoteExpansionEntry("KiranaBasket_2", b, minY, false, "prop", 0.7f, 0.7f, 0.7f, 0f, VillageLayoutData.FileBasket);
        }
        if (TryGetSource(VillageLayoutData.FileMatka, 0.5f, out matkaSrc))
        {
            Bounds b;
            float minY;
            GameObject m = CloneModel(matkaSrc, "KiranaMatka", new Vector3(5.9f, 0.9f, -3.9f), 0f, false, false, out b, out minY);
            if (m != null) NoteExpansionEntry("KiranaMatka", b, minY, false, "prop", 0.5f, 0.5f, 0.5f, 0f, VillageLayoutData.FileMatka);
        }
        if (TryGetSource(VillageLayoutData.FileLantern, 0.9f, out lanternSrc))
        {
            Bounds b;
            float minY;
            // Hanging lantern in the gap between the two awning panels.
            GameObject l = CloneModel(lanternSrc, "KiranaLantern", new Vector3(5.75f, 1.5f, -4f), 0f, false, false, out b, out minY);
            if (l != null) NoteExpansionEntry("KiranaLantern", b, minY, false, "prop", 0.9f, 0.9f, 0.9f, 0f, VillageLayoutData.FileLantern);
        }
    }

    // Pond water material (DESIGN §3/§8.1): URP Lit, transparent,
    // blue-green tint, smoothness 0.9, NO new shader. Named
    // "VillagePondWater" — never "WaterPuddle" (banned name).
    private Material MakePondWaterMaterial()
    {
        Shader s = GetStandardShader();
        if (s == null)
        {
            Debug.LogWarning("[Village] Standard shader not available for VillagePondWater");
            return null;
        }
        Material m = new Material(s);
        m.name = "VillagePondWater";
        m.color = new Color(0.16f, 0.35f, 0.38f, 0.75f);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_ALPHABLEND_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = 3000;
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Glossiness", 0.9f);
        m.SetFloat("_Smoothness", 0.9f);
        m.SetFloat("_Cull", 0f); // double-sided: the flat plane must read from above
        m.enableInstancing = true;
        Texture2D ripple = Tex("brown_mud_dry_nor_gl_1k");
        if (ripple != null)
        {
            m.SetTexture("_BumpMap", ripple);
            m.SetFloat("_BumpScale", 0.3f);
            m.EnableKeyword("_NORMALMAP");
        }
        return m;
    }

    private void BuildExpansionPond()
    {
        if (_pondWaterMat == null)
        {
            _pondWaterMat = MakePondWaterMaterial();
            if (_pondWaterMat != null) _expansionNewMaterials.Add(_pondWaterMat.name);
        }
        // Water plane (BuildQuadMesh, front face up via +90 deg X rotation
        // — the mesh's front face is -Z, and R_x(+90) maps -Z to +Y).
        GameObject pond = new GameObject("VillagePond");
        pond.transform.SetParent(villageRoot, false);
        pond.transform.position = new Vector3(16.1f, 0.02f, 8.2f);
        pond.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        pond.transform.localScale = new Vector3(3.4f, 3.0f, 1f);
        MeshFilter mf = pond.AddComponent<MeshFilter>();
        mf.mesh = BuildQuadMesh();
        MeshRenderer mr = pond.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _pondWaterMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Bounds pb = GetWorldBounds(pond);
        // The player walks AROUND the pond, not through the water.
        RegisterExpansionBlock("VillagePond", new Bounds(new Vector3(16.1f, 0.25f, 8.2f), new Vector3(3.4f, 0.5f, 3.0f)));
        NoteExpansionEntry("VillagePond", pb, pb.min.y, true, "landmark", 3.4f, 3.0f, 0.02f, 0f, "");
        // Mud-bund rim (matMudDry — NOT matGround: matGround now carries
        // the baked GroundMacroMud texture at 7x7, which would sample the
        // wrong patch on a 0.3 m box; matMudDry is the same mud PBR).
        GameObject rimN = BoxShared("VillagePond_RimN", new Vector3(16.1f, 0.15f, 9.85f), new Vector3(4.0f, 0.3f, 0.3f), matMudDry, villageRoot);
        NoteExpansionEntry("VillagePond_RimN", GetWorldBounds(rimN), 0f, false, "landmark", 4.0f, 0.3f, 0.3f, 0f, "");
        GameObject rimS = BoxShared("VillagePond_RimS", new Vector3(16.1f, 0.15f, 6.55f), new Vector3(4.0f, 0.3f, 0.3f), matMudDry, villageRoot);
        NoteExpansionEntry("VillagePond_RimS", GetWorldBounds(rimS), 0f, false, "landmark", 4.0f, 0.3f, 0.3f, 0f, "");
        GameObject rimW = BoxShared("VillagePond_RimW", new Vector3(14.25f, 0.15f, 8.2f), new Vector3(0.3f, 0.3f, 3.0f), matMudDry, villageRoot);
        NoteExpansionEntry("VillagePond_RimW", GetWorldBounds(rimW), 0f, false, "landmark", 0.3f, 3.0f, 0.3f, 0f, "");
        GameObject rimE = BoxShared("VillagePond_RimE", new Vector3(17.95f, 0.15f, 8.2f), new Vector3(0.3f, 0.3f, 3.0f), matMudDry, villageRoot);
        NoteExpansionEntry("VillagePond_RimE", GetWorldBounds(rimE), 0f, false, "landmark", 0.3f, 3.0f, 0.3f, 0f, "");
    }

    private void BuildExpansionFields()
    {
        // Field_2 MOVED (-12,-18) -> (-14.5,-19) and Field_3 MOVED
        // (-12.5,19) -> (-2,16) (salvaged landmark positions, 2026-11-27;
        // the old spots penetrated House_10 / CattleShed against the TRUE
        // footprints). Field_3's east edge sits on Lane A's centreline —
        // the lane stamp's west fade is covered by grass for z 14.75-17.25
        // (visual seam, not a collision failure; see VillageLayoutData).
        BuildCropField("Field_2", new Vector3(-14.5f, 0f, -19f), 5.0f, 3.0f, 3, 7);
        BuildCropField("Field_3", new Vector3(-2f, 0f, 16f), 4.0f, 2.5f, 3, 6);
    }

    // One crop field: grass box + wheat cross-quads (same shared mesh /
    // material as the existing field at (10,16) — no colliders on the
    // plants) + mud-bund rim boxes (0.3 m high, stepped over, no Block).
    private void BuildCropField(string name, Vector3 centre, float w, float d, int rows, int cols)
    {
        GameObject grass = BoxShared(name, centre + new Vector3(0f, 0.02f, 0f), new Vector3(w, 0.06f, d), matGrass, villageRoot);
        BoxShared(name + "_BundN", centre + new Vector3(0f, 0.15f, d / 2f + 0.15f), new Vector3(w + 0.6f, 0.3f, 0.3f), matMudDry, villageRoot);
        BoxShared(name + "_BundS", centre + new Vector3(0f, 0.15f, -d / 2f - 0.15f), new Vector3(w + 0.6f, 0.3f, 0.3f), matMudDry, villageRoot);
        BoxShared(name + "_BundW", centre + new Vector3(-w / 2f - 0.15f, 0.15f, 0f), new Vector3(0.3f, 0.3f, d), matMudDry, villageRoot);
        BoxShared(name + "_BundE", centre + new Vector3(w / 2f + 0.15f, 0.15f, 0f), new Vector3(0.3f, 0.3f, d), matMudDry, villageRoot);
        if (cropPlantMat == null) cropPlantMat = MakeCropPlantMaterial();
        if (cropPlantMesh == null) cropPlantMesh = BuildCropPlantMesh();
        if (cropPlantMat != null && cropPlantMesh != null)
        {
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    float jx = ((r * 3 + c * 5) % 5 - 2) * 0.06f;
                    float jz = ((r * 11 + c * 7) % 5 - 2) * 0.06f;
                    float yaw = (r * 31 + c * 17) % 360;
                    float s = 0.85f + ((r * 7 + c * 13) % 5) * 0.07f;
                    float xStep = (w - 0.9f) / Mathf.Max(cols - 1, 1);
                    float zStep = (d - 0.8f) / Mathf.Max(rows - 1, 1);
                    Vector3 p = centre + new Vector3(-(w - 0.9f) / 2f + c * xStep + jx, 0.02f, -(d - 0.8f) / 2f + r * zStep + jz);
                    GameObject plant = new GameObject(name + "_Plant_" + r + "_" + c);
                    plant.transform.SetParent(villageRoot, false);
                    plant.transform.position = p;
                    plant.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    plant.transform.localScale = new Vector3(s, s, s);
                    MeshFilter mf = plant.AddComponent<MeshFilter>();
                    mf.sharedMesh = cropPlantMesh;
                    MeshRenderer mr = plant.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = cropPlantMat;
                }
            }
        }
        if (grass != null) NoteExpansionEntry(name, GetWorldBounds(grass), 0f, false, "field", w, d, 0.06f, 0f, "");
    }

    private void BuildExpansionCattleShed()
    {
        // MOVED +0.5 in x (-14,18.75) -> (-13.5,18.75) (salvaged landmark
        // positions, 2026-11-27; House_5 is 9.04 m wide, so the old spot
        // left only 0.06 m to its north corner; the new spot leaves 0.24 m).
        // Fence runs are relative to shedC so the fence follows the shed.
        Vector3 shedC = new Vector3(-13.5f, 0f, 18.75f);
        // Open hut: 4 posts + thatch roof plane, NO walls (animals walk
        // in/out). Each post gets its own small Block; the roof has none.
        Vector3[] postOffsets = new Vector3[]
        {
            new Vector3(-1.9f, 1.1f, 1.4f), new Vector3(1.9f, 1.1f, 1.4f),
            new Vector3(-1.9f, 1.1f, -1.4f), new Vector3(1.9f, 1.1f, -1.4f),
        };
        string[] postNames = new string[] { "CattleShed_PostNW", "CattleShed_PostNE", "CattleShed_PostSW", "CattleShed_PostSE" };
        for (int i = 0; i < 4; i++)
        {
            GameObject post = BoxShared(postNames[i], shedC + postOffsets[i], new Vector3(0.15f, 2.2f, 0.15f), matWood, villageRoot);
            Bounds pb = GetWorldBounds(post);
            RegisterExpansionBlock(postNames[i], new Bounds(pb.center, new Vector3(0.2f, 2.2f, 0.2f)));
            NoteExpansionEntry(postNames[i], pb, 0f, true, "landmark", 0.2f, 0.2f, 2.2f, 0f, "");
        }
        GameObject roof = BoxShared("CattleShed_Roof", shedC + new Vector3(0f, 2.24f, 0f), new Vector3(4.0f, 0.08f, 3.0f), matThatch, villageRoot);
        Bounds rb = GetWorldBounds(roof);
        NoteExpansionEntry("CattleShed_Roof", rb, rb.min.y, false, "landmark", 4.0f, 3.0f, 0.08f, 0f, "");
        // Low fence on the south + east sides, visual only (no Block —
        // the gate gap is the entry; a Block would trap the animals).
        // South side has a 1.2 m gate gap at its centre.
        GameObject fence = new GameObject("CattleShed_Fence");
        fence.transform.SetParent(villageRoot, false);
        fence.transform.position = shedC;
        BuildShedFenceRun(fence.transform, shedC + new Vector3(-2f, 0f, -1.5f), shedC + new Vector3(-0.6f, 0f, -1.5f));
        BuildShedFenceRun(fence.transform, shedC + new Vector3(0.6f, 0f, -1.5f), shedC + new Vector3(2f, 0f, -1.5f));
        BuildShedFenceRun(fence.transform, shedC + new Vector3(2f, 0f, -1.5f), shedC + new Vector3(2f, 0f, 1.5f));
        Bounds fb = GetWorldBounds(fence);
        NoteExpansionEntry("CattleShed_Fence", fb, 0f, false, "landmark", 4.0f, 3.0f, 1.2f, 0f, "");
        // Two cloned animals, roam r 1.5 m — clear of every MovementTest
        // subject's roam by 11+ m. (No second chicken: Chicken_1 is
        // already excluded from MovementTest for a spawn-inside-collider
        // bug, and a second chicken risks the same.)
        GameObject cowSrc, goatSrc;
        if (TryGetSource(VillageLayoutData.FileCow, 1.45f, out cowSrc))
        {
            Bounds b;
            float minY;
            GameObject cow2 = CloneModel(cowSrc, "Cow_2", new Vector3(-13.5f, 0f, 18.75f), 0f, false, true, out b, out minY);
            if (cow2 != null)
            {
                AddAnimalRoam(cow2, new Vector3(-13.5f, 0f, 18.75f), 1.5f, 0.5f, false);
                NoteExpansionEntry("Cow_2", b, minY, false, "animal", 1.0f, 2.0f, 1.45f, 0f, VillageLayoutData.FileCow);
            }
        }
        if (TryGetSource(VillageLayoutData.FileGoat, 0.7f, out goatSrc))
        {
            Bounds b;
            float minY;
            GameObject goat2 = CloneModel(goatSrc, "Goat_2", new Vector3(-13.5f, 0f, 18.75f), 0f, false, true, out b, out minY);
            if (goat2 != null)
            {
                AddAnimalRoam(goat2, new Vector3(-13.5f, 0f, 18.75f), 1.5f, 0.7f, false);
                NoteExpansionEntry("Goat_2", b, minY, false, "animal", 0.6f, 1.2f, 0.7f, 0f, VillageLayoutData.FileGoat);
            }
        }
    }

    // One fence run: posts at both ends + two rails. Visual only, no Block.
    private void BuildShedFenceRun(Transform parent, Vector3 a, Vector3 b)
    {
        Vector3 mid = (a + b) / 2f;
        float len = Vector3.Distance(a, b);
        bool alongX = Mathf.Abs(a.x - b.x) > Mathf.Abs(a.z - b.z);
        BoxShared("CattleShed_FencePost", new Vector3(a.x, 0.6f, a.z), new Vector3(0.16f, 1.2f, 0.16f), matWood, parent);
        BoxShared("CattleShed_FencePost", new Vector3(b.x, 0.6f, b.z), new Vector3(0.16f, 1.2f, 0.16f), matWood, parent);
        Vector3 railSize = alongX ? new Vector3(len, 0.12f, 0.09f) : new Vector3(0.09f, 0.12f, len);
        BoxShared("CattleShed_FenceRailTop", new Vector3(mid.x, 0.95f, mid.z), railSize, matWood, parent);
        BoxShared("CattleShed_FenceRailLow", new Vector3(mid.x, 0.45f, mid.z), railSize, matWood, parent);
    }

    private void BuildExpansionHaystacks()
    {
        // MOVED (salvaged landmark positions, 2026-11-27 — the old spots
        // overlapped the Ambassador / House_4 / House_10 against the TRUE
        // footprints): HS_1 (1.5,13.5)->(0.5,12.5), HS_2 (11,-5)->(13,-8),
        // HS_3 (-6,-14)->(-3.75,-14).
        BuildHaystack("Haystack_1", new Vector3(0.5f, 0f, 12.5f));
        BuildHaystack("Haystack_2", new Vector3(13f, 0f, -8f));
        BuildHaystack("Haystack_3", new Vector3(-3.75f, 0f, -14f));
    }

    // Stepped-cylinder stack (no custom cone mesh — avoids winding risk):
    // mud base + three thatch tiers, 2.2 m total. Reads as a thatched
    // stack at village scale.
    private void BuildHaystack(string name, Vector3 pos)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(villageRoot, false);
        root.transform.position = pos;
        CylinderShared(name + "_Base", pos + new Vector3(0f, 0.1f, 0f), new Vector3(1.9f, 0.2f, 1.9f), matMudDry, root.transform);
        CylinderShared(name + "_TierLow", pos + new Vector3(0f, 0.6f, 0f), new Vector3(1.8f, 0.8f, 1.8f), matThatch, root.transform);
        CylinderShared(name + "_TierMid", pos + new Vector3(0f, 1.35f, 0f), new Vector3(1.2f, 0.7f, 1.2f), matThatch, root.transform);
        CylinderShared(name + "_TierTop", pos + new Vector3(0f, 1.95f, 0f), new Vector3(0.6f, 0.5f, 0.6f), matThatch, root.transform);
        Bounds b = GetWorldBounds(root);
        RegisterExpansionBlock(name, new Bounds(pos + new Vector3(0f, 1.1f, 0f), new Vector3(1.2f, 2.2f, 1.2f)));
        NoteExpansionEntry(name, b, 0f, true, "landmark", 1.2f, 1.2f, 2.2f, 0f, "");
    }

    private void BuildExpansionCharpais()
    {
        // Charpai_1 MOVED (-4.5,3) -> (-4.0,2.5) (salvaged landmark
        // positions, 2026-11-27; the old spot penetrated the player wall
        // box by 0.19 m). Charpai_2 unchanged.
        BuildCharpai("Charpai_1", new Vector3(-4.0f, 0f, 2.5f), 0f);
        BuildCharpai("Charpai_2", new Vector3(3f, 0f, 13f), 90f);
    }

    // Primitives ONLY — the charpai GLB was deleted for a bad bake plane
    // (911-unit slab) and must NOT be re-added (DESIGN §3). The root is
    // unrotated; the yaw is baked into the part sizes (long axis N-S at
    // yaw 0, E-W at yaw 90), so the live entry records world sizes.
    private void BuildCharpai(string name, Vector3 pos, float yaw)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(villageRoot, false);
        root.transform.position = pos;
        float hx = (Mathf.Abs(yaw - 90f) < 1f) ? 0.86f : 0.41f;
        float hz = (Mathf.Abs(yaw - 90f) < 1f) ? 0.41f : 0.86f;
        float fx = hx * 2f + 0.08f;
        float fz = hz * 2f + 0.08f;
        foreach (float sx in new float[] { -1f, 1f })
        {
            foreach (float sz in new float[] { -1f, 1f })
            {
                BoxShared(name + "_Leg", pos + new Vector3(sx * hx, 0.175f, sz * hz), new Vector3(0.08f, 0.35f, 0.08f), matWood, root.transform);
            }
        }
        BoxShared(name + "_Frame", pos + new Vector3(0f, 0.39f, 0f), new Vector3(fx, 0.08f, fz), matWood, root.transform);
        BoxShared(name + "_Top", pos + new Vector3(0f, 0.45f, 0f), new Vector3(fx - 0.1f, 0.04f, fz - 0.1f), matWood, root.transform);
        Bounds b = GetWorldBounds(root);
        NoteExpansionEntry(name, b, 0f, false, "landmark", b.size.x, b.size.z, 0.47f, 0f, "");
    }

    private void BuildExpansionClotheslines()
    {
        // CL_1 CORRECTED (see VillageLayoutData): DESIGN §3 lists its posts
        // at x -6.5, which falls INSIDE the player-house OBB (x -12.5..-5.5,
        // z 3..9) and 0.5 m from the door approach (-6, 7.5) on the monster
        // path. The same row claims "clears the player house by 1.2 m" —
        // the posts belong EAST of the east wall at x -4.3 (-5.5 + 1.2).
        BuildClothesline("Clothesline_1", new Vector3(-4.3f, 0f, 5.5f), new Vector3(-4.3f, 0f, 8.5f));
        // CL_2 MOVED x 14.5 -> 14.0 (salvaged landmark positions,
        // 2026-11-27; the old posts penetrated the pond by 0.08 m).
        BuildClothesline("Clothesline_2", new Vector3(14.0f, 0f, 9f), new Vector3(14.0f, 0f, 11.5f));
    }

    private void BuildClothesline(string name, Vector3 postA, Vector3 postB)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(villageRoot, false);
        root.transform.position = (postA + postB) / 2f;
        CylinderShared(name + "_PostA", postA + new Vector3(0f, 0.95f, 0f), new Vector3(0.08f, 1.9f, 0.08f), matWood, root.transform);
        CylinderShared(name + "_PostB", postB + new Vector3(0f, 0.95f, 0f), new Vector3(0.08f, 1.9f, 0.08f), matWood, root.transform);
        Vector3 mid = (postA + postB) / 2f;
        float len = Vector3.Distance(postA, postB);
        bool alongX = Mathf.Abs(postA.x - postB.x) > Mathf.Abs(postA.z - postB.z);
        Vector3 lineSize = alongX ? new Vector3(len, 0.04f, 0.04f) : new Vector3(0.04f, 0.04f, len);
        BoxShared(name + "_Line", mid + new Vector3(0f, 1.8f, 0f), lineSize, matWood, root.transform);
        Vector3 dir = (postB - postA).normalized;
        Vector3 clothSize = alongX ? new Vector3(0.7f, 0.9f, 0.02f) : new Vector3(0.02f, 0.9f, 0.7f);
        BoxShared(name + "_ClothA", mid - dir * (len / 6f) + new Vector3(0f, 1.35f, 0f), clothSize, matPlaster, root.transform);
        BoxShared(name + "_ClothB", mid + dir * (len / 6f) + new Vector3(0f, 1.35f, 0f), clothSize, matPlaster, root.transform);
        Bounds b = GetWorldBounds(root);
        NoteExpansionEntry(name, b, 0f, false, "landmark", b.size.x, b.size.z, 1.9f, 0f, "");
    }

    private void BuildExpansionLampPosts()
    {
        // LP_1 MOVED (-6,10) -> (-6,10.5) and LP_3 MOVED (-10,-12) ->
        // (-4.5,-12) (salvaged landmark positions, 2026-11-27; the old
        // spots penetrated House_3 / the School, and LP_1's pole sat under
        // the player's roof overhang). LP_2 / LP_4 / LP_5 unchanged.
        BuildLampPost("LampPost_1", new Vector3(-6f, 0f, 10.5f));
        BuildLampPost("LampPost_2", new Vector3(12f, 0f, -9f));
        BuildLampPost("LampPost_3", new Vector3(-4.5f, 0f, -12f));
        BuildLampPost("LampPost_4", new Vector3(18f, 0f, 16f));
        BuildLampPost("LampPost_5", new Vector3(0f, 0f, -6f));
    }

    // Emissive ONLY — zero new real-time lights (DESIGN §8.4). The lantern
    // is a clone of the existing ChowkLantern (Lantern_01); its glass
    // carries the same warm emissive. No Light component anywhere here
    // (CloneModel also strips any Light a GLB might carry).
    private void BuildLampPost(string name, Vector3 pos)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(villageRoot, false);
        root.transform.position = pos;
        CylinderShared(name + "_Pole", pos + new Vector3(0f, 1.6f, 0f), new Vector3(0.24f, 3.2f, 0.24f), matWood, root.transform);
        RegisterExpansionBlock(name, new Bounds(pos + new Vector3(0f, 1.6f, 0f), new Vector3(0.3f, 3.2f, 0.3f)));
        GameObject lanternSrc;
        if (TryGetSource(VillageLayoutData.FileLantern, 0.9f, out lanternSrc))
        {
            Bounds b;
            float minY;
            GameObject lantern = CloneModel(lanternSrc, name + "_Lantern", pos + new Vector3(0f, 3.2f, 0f), 0f, false, false, out b, out minY);
            if (lantern != null) lantern.transform.SetParent(root.transform, true);
        }
        Bounds rb = GetWorldBounds(root);
        NoteExpansionEntry(name, rb, 0f, true, "landmark", 0.3f, 0.3f, 4.1f, 0f, "");
    }

    // ---- Validation entry points (DESIGN §7) ----
    // One implementation, two entry points: the runtime step calls
    // ValidateVillage(), the editor menu (PlayMode) calls ValidateVillageNow().
    public Transform VillageRootTransform { get { return villageRoot; } }

    public List<VillageLayoutData.ExpansionEntry> GetExpansionEntries()
    {
        return new List<VillageLayoutData.ExpansionEntry>(_expansionLayout);
    }

    public HashSet<string> GetExpansionColliderNames()
    {
        return new HashSet<string>(_expansionColliderNames);
    }

    public List<string> GetExpansionNewMaterialNames()
    {
        return new List<string>(_expansionNewMaterials);
    }

    public int ValidateVillageNow()
    {
        try
        {
            return VillageValidator.ValidateLive(this);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[ValidateVillage] validator threw: " + e);
            return -1;
        }
    }

    private void ValidateVillage()
    {
        int errors = ValidateVillageNow();
        Debug.Log("[ValidateVillage] step done, errors=" + errors + " (never blocks FinishBuild)");
    }

    // ------------------------------------------------------------------
    // Systems wiring
    // ------------------------------------------------------------------
    private void SetupSystems()
    {
        GameObject player = GameObject.Find("Player");
        PlayerController pc = (player != null) ? player.GetComponent<PlayerController>() : null;
        if (pc != null)
        {
            pc.playerCamera = mainCam;
        }

        // Phase 4: wide 70-degree FOV so the gameplay camera sees >= 3
        // houses from the chowk (run #19 failed at the default 60).
        if (mainCam != null)
        {
            mainCam.fieldOfView = 70f;
        }

        // Third-person follow camera (created early in Awake by
        // SetupCameraAndUIEarly — only add it here if it is missing, so
        // there is never a second CameraFollow on the camera).
        CameraFollow follow = mainCam.GetComponent<CameraFollow>();
        if (follow == null)
        {
            follow = mainCam.gameObject.AddComponent<CameraFollow>();
            follow.target = (player != null) ? player.transform : null;
        }

        // Torch (spotlight attached to the camera).
        TorchController torch = gameObject.AddComponent<TorchController>();

        // Day/night.
        DayNightCycle cycle = gameObject.AddComponent<DayNightCycle>();
        GameObject sunGO = GameObject.Find("Directional Light");
        if (sunGO != null)
        {
            cycle.sun = sunGO.GetComponent<Light>();
            // Hard shadows from the sun (was off — the scene looked flat).
            // Quality level is forced to shadows-on below, so this applies.
            cycle.sun.shadows = LightShadows.Soft;
            cycle.sun.shadowStrength = 0.9f;
            cycle.sun.shadowBias = 0.02f;
            cycle.sun.shadowNormalBias = 0.05f;
        }
        cycle.lampLight = lampLight;
        cycle.moonMaterial = moonMaterial;
        cycle.lampGlow = lampGlow;
        cycle.moonGlow = moonGlow;
        cycle.moonObject = moonGO;

        // PHASE 10 (Worker D): rainy-night atmosphere — one cheap
        // particle system, night-only, no new lights. Wired to the
        // cycle here (not via OnNightStart += — SetupSystems assigns
        // that delegate with =, so a += before this point would be
        // wiped); RainController polls cycle.IsNight instead.
        RainController rain = gameObject.AddComponent<RainController>();
        rain.cycle = cycle;

        // Monster (tall dark figure, hidden until night).
        GameObject monsterGO = BuildMonster();
        MonsterKnock knock = gameObject.AddComponent<MonsterKnock>();
        knock.monster = monsterGO.transform;
        knock.door = playerDoor;
        knock.doorFront = doorFront;
        knock.camFollow = follow;
        knock.player = (player != null) ? player.transform : null;
        knock.playerHouseCenter = new Vector3(-9f, 0f, 6f);
        monster = monsterGO.transform;
        // PHASE 3: keep the knock machine for the HellDemon night-load swap.
        monsterKnock = knock;

        // Game manager + mobile controls.
        GameManager gm = gameObject.AddComponent<GameManager>();
        gm.player = pc;
        // PHASE 8 (Worker A): player health. HealthSystem.cs + the
        // GameManager.health field are Worker A's deliverable — these
        // three lines are the wiring only, and do NOT compile without
        // them (see NOTES.md). Guarded for a null player so a partial
        // build still reaches SetupSystems.
        // PHASE 8 (coordinator merge fix): `hs` is declared outside the
        // guard so the knock machine below can be wired to it too.
        HealthSystem hs = null;
        if (player != null)
        {
            hs = player.AddComponent<HealthSystem>();
            hs.gameManager = gm;
            gm.health = hs;
        }
        gm.playerDoor = playerDoor;
        // ROUND 4 DOOR: dawn survival uses the ACTUAL hut footprint, not
        // the old hardcoded ±3.5/±3.0 — a player standing inside near the
        // walls counted as outside at dawn.
        GameManager.PlayerHouseHalfExtents = new Vector3(
            playerHouseBounds.size.x / 2f, 0f, playerHouseBounds.size.z / 2f);
        gm.dayNight = cycle;
        gm.monster = knock;
        gm.torch = torch;
        // PHASE 8 (coordinator merge fix): wire the knock machine to the
        // health + torch systems explicitly. Worker A built fallbacks
        // (GetComponent + GameManager.Instance.torch) so a missing wire
        // is not a functional bug, but the explicit wiring belongs here,
        // next to gm.torch — and it is what MonsterAITest probes for.
        knock.health = hs;
        knock.torch = torch;
        gm.foodPickup = foodPickup;
        gm.waterPickup = waterPickup;
        gm.medicinePickup = medicinePickup;
        gm.batteryPickup = batteryPickup;
        gm.totalPickups = 4;
        gm.npcMukhiyaPos = mukhiyaPos;
        gm.npcMeeraPos = meeraPos;
        gm.npcPujariPos = pujariPos;

        // PHASE 7: story mission chain + dialogue (same GameObject as
        // the GameManager, so the systems live and die together).
        MissionManager missions = gameObject.AddComponent<MissionManager>();
        DialogueManager dialogue = gameObject.AddComponent<DialogueManager>();
        gm.missions = missions;
        gm.dialogue = dialogue;
        missions.gameManager = gm;
        missions.dialogue = dialogue;
        dialogue.gameManager = gm;

        // Mobile controls (created early in Awake by SetupCameraAndUIEarly
        // — only fill in the parts that need the built village here, never
        // create a second copy).
        MobileControls ui = gameObject.GetComponent<MobileControls>();
        if (ui == null)
        {
            ui = gameObject.AddComponent<MobileControls>();
        }
        ui.player = pc;
        ui.torch = torch;
        ui.gameManager = gm;
        gm.ui = ui;

        cycle.OnNightStart = delegate { knock.BeginNight(); AudioManager.StartNightAmbience(); StartHellDemonLoad(); if (missions != null) missions.OnNightStart(); };
        // PHASE 7: dusk starts the lock-in mission.
        cycle.OnDusk = delegate { if (missions != null) missions.OnDusk(); };
        // AUDIT FIX 2026-11-08: dawn birds only on a real survival. The old
        // delegate played them unconditionally, so they also played over
        // the dawn-outside GameOver screen. (IsOver alone cannot guard
        // this — Survived() sets it on a win too — so the check is the
        // same inside-house condition Survived() uses.)
        // PHASE 7: missions.OnDawn() runs BEFORE gm.Survived() — the
        // survive mission completes at dawn, then the ending is shown.
        // PHASE 8 (Worker A): knock.OnDawn() also runs before
        // Survived() — the monster returns to its lair and vanishes.
        // OnDawn() itself is Worker A's method on MonsterKnock.
        cycle.OnDawn = delegate { if (missions != null) missions.OnDawn(); knock.OnDawn(); gm.Survived(); AudioManager.StopNightAmbience(); if (gm.player != null && GameManager.IsInsidePlayerHouse(gm.player.transform.position)) AudioManager.PlayDawnRelief(); };
    }

    // Follow-up 2026-11-07: the REAL monster — HellDemon Reborn (73,844
    // tris, rigged, 7 animations, full PBR) replaces the black capsule-man.
    // PHASE 3: loaded when the night sequence starts (StartHellDemonLoad),
    // NOT during the village build — 14 MB the player never sees before
    // night. ignoreDeadline: the night load happens after the startup
    // build, so the 240 s build deadline must not skip it (the 30 s
    // per-load timeout in GltfModelLoader still bounds it).
    private System.Collections.IEnumerator BuildMonsterModelAsync(bool ignoreDeadline = false)
    {
        GameObject demon = null;
        yield return GltfModelLoader.LoadModel(
            "helldemon_reborn_16_sr87.glb", villageRoot, "Monster",
            MonsterKnock.kLair, 0f, 2.3f,
            GltfModelLoader.NormalizeMode.ByHeight,
            GltfModelLoader.ColliderMode.None, g => demon = g, respectDeadline: !ignoreDeadline);
        if (demon == null)
        {
            Debug.LogWarning("[Village] HellDemon failed to load — falling back to capsule monster");
            yield break;
        }
        // Walk loop while it hunts (MonsterKnock moves the transform).
        GltfModelLoader.PlayEmbeddedAnimation(demon, "WALKING");
        demon.SetActive(false);
        monsterModel = demon;
        // Lighting pass 2026-11-07: the demon rendered as a BLACK
        // silhouette at the jungle edge — night ambient (0.13) + moonlight
        // (0.35) never reach it and the chowk lamp is 20 m away. A cool
        // blue point light just in front of it (moonlight spill) rims its
        // horns and body so its detail reads instead of a black blob.
        // Attempt-8 shot proved 1.6 was still too dim to read the demon
        // at 6 m — raised to 3.0 / range 9.
        // MonsterLight: attempt-11 proved 3.0 at (-2, 2.8, -17.5) still
        // leaves the demon a silhouette (dark albedo, ~3.2 m to the
        // chest). Raised to 6.0 and moved closer/lower (-2, 2.0, -18)
        // so it hits the chest and face directly (2026-11-07).
        // OVERNIGHT R3c: the light follows the lair (see MonsterKnock) —
        // same 1 m-north offset as the old (-2,2,-18) light over (-2,-19).
        AddPointLight("MonsterLight", MonsterKnock.kLair + new Vector3(0f, 2f, 1f),
            new Color(0.55f, 0.65f, 1.0f), 6.0f, 9f);
    }

    private GameObject BuildMonster()
    {
        // Follow-up 2026-11-07: the real HellDemon model already loaded
        // (and hidden) by BuildMonsterModelAsync — use it. Fall back to
        // the capsule-man only if the .glb failed to load.
        if (monsterModel != null)
        {
            return monsterModel;
        }
        GameObject m = new GameObject("Monster");
        m.transform.SetParent(villageRoot, false);
        m.transform.position = MonsterKnock.kLair;

        GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        body.name = "MonsterBody";
        body.transform.SetParent(m.transform, false);
        body.transform.localPosition = new Vector3(0f, 1.35f, 0f);
        body.transform.localScale = new Vector3(0.85f, 1.9f, 0.85f);
        body.GetComponent<Renderer>().material = matDark;
        Destroy(body.GetComponent<Collider>());

        GameObject head = Sphere("MonsterHead", Vector3.zero, new Vector3(0.55f, 0.65f, 0.55f), matDark, m.transform);
        head.transform.localPosition = new Vector3(0f, 2.55f, 0f);
        Destroy(head.GetComponent<Collider>());

        // Pale glowing eyes.
        GameObject eyeL = Sphere("EyeL", Vector3.zero, new Vector3(0.1f, 0.1f, 0.1f), matEye, m.transform);
        eyeL.transform.localPosition = new Vector3(-0.13f, 2.6f, 0.26f);
        Destroy(eyeL.GetComponent<Collider>());
        GameObject eyeR = Sphere("EyeR", Vector3.zero, new Vector3(0.1f, 0.1f, 0.1f), matEye, m.transform);
        eyeR.transform.localPosition = new Vector3(0.13f, 2.6f, 0.26f);
        Destroy(eyeR.GetComponent<Collider>());

        // Long arms.
        GameObject armL = Box("MonsterArmL", Vector3.zero, new Vector3(0.18f, 1.5f, 0.18f), matDark, m.transform);
        armL.transform.localPosition = new Vector3(-0.55f, 1.5f, 0f);
        Destroy(armL.GetComponent<Collider>());
        GameObject armR = Box("MonsterArmR", Vector3.zero, new Vector3(0.18f, 1.5f, 0.18f), matDark, m.transform);
        armR.transform.localPosition = new Vector3(0.55f, 1.5f, 0f);
        Destroy(armR.GetComponent<Collider>());

        m.SetActive(false);
        return m;
    }

    // Lighting pass 2026-11-07 — TWO-COLOUR night lighting (the
    // reference image): warm orange lamp light against cool blue
    // moonlight. The scene had ONE warm light (the chowk lamp) and cold
    // moonlight, so most of the village went black at night. Three small
    // warm point lights — temple entrance, haveli front, gate — give the
    // landmarks the warm glow the reference shows, and the gate lantern
    // also lights the Ambassador (which sits in the dark south lane).
    // Ranges are small (8-9 m) and the count is low (4 new point lights
    // total incl. the monster light) so the phone's forward renderer
    // stays within its additional-light budget.
    private void BuildWarmLights()
    {
        // Temple entrance — warm glow on the temple front, Pujari + Nandi.
        AddPointLight("TempleLantern", new Vector3(2f, 3f, -13.5f),
            new Color(1f, 0.7f, 0.35f), 1.4f, 9f);
        // Pujari's FRONT: the temple lantern sits behind him (north), so
        // his south face falls in shadow. A small warm light south of him
        // lights his face and the courtyard ground for the front close-up.
        // PujariLight: attempt-10 proved 0.8 leaves his front unreadable
        // at 2.2 m — raised to 1.2 / 6 m (2026-11-07).
        AddPointLight("PujariLight", new Vector3(3.6f, 2.2f, -11.5f),
            new Color(1f, 0.72f, 0.38f), 1.2f, 6f);
        // Haveli front (haveli sits at x=16 facing the chowk/west).
        AddPointLight("HaveliLantern", new Vector3(13.5f, 2.5f, -3.5f),
            new Color(1f, 0.72f, 0.38f), 1.0f, 8f);
        // Gate + Ambassador (car at (2.5, 15), gate at (0, 20.5)). The
        // lantern sits SOUTH of the car (z=14, not 18): attempt-20
        // proved a lantern north of the car lights only its far side —
        // the camera-facing south side stayed black. At z=14 it lights
        // the car's south side (the side the player/camera sees) and
        // still reaches the gate (6 m, within its 8 m range).
        AddPointLight("GateLantern", new Vector3(1f, 2.6f, 14f),
            new Color(1f, 0.72f, 0.38f), 1.6f, 8f);
    }

    // Small helper: one warm/cool point light under the village root.
    // Failures are warnings, never fatal (one bad light must not kill
    // the village build).
    private void AddPointLight(string name, Vector3 pos, Color color, float intensity, float range)
    {
        try
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(villageRoot, false);
            go.transform.position = pos;
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            Debug.Log("[Village] Light added: " + name + " at " + pos);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Light failed (" + name + "): " + e.Message);
        }
    }

    private void SetupSceneAmbience()
    {
        // Shadows on for every quality level (Android default was Low = no shadows).
        try
        {
            QualitySettings.shadows = UnityEngine.ShadowQuality.All;
            // ROUND 6 (lag): shadow distance 30 -> 20 m. The v1.0.7
            // phone video showed heavy lag while walking; the shadow
            // map re-renders the village a second time, and 30 m covers
            // nearly the whole village. 20 m still covers the player's
            // surroundings; shadows past that range simply stop instead
            // of costing a second render. (This runtime force is the
            // real control — the QualitySettings asset value is
            // overridden here every launch.)
            QualitySettings.shadowDistance = 20f;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Shadow settings failed: " + e.Message);
        }
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.004f;
        RenderSettings.fogColor = new Color(0.6f, 0.65f, 0.7f);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.55f);
        if (mainCam != null)
        {
            // URP skybox: the moonless-HDRI skybox material is assigned to
            // RenderSettings.skybox (see Assets/Editor/UrpFixSetup.cs) — the
            // camera must clear to Skybox or the sky never renders.
            mainCam.clearFlags = CameraClearFlags.Skybox;
            mainCam.backgroundColor = new Color(0.53f, 0.81f, 0.98f);
            mainCam.farClipPlane = 300f;
        }

        // VILLAGE GRAPHICS ROUND (2026-12-04): filmic post — ACES tone
        // mapping + subtle bloom, built at runtime (no URP asset or scene
        // file lives in this repo checkout to edit). One global volume,
        // no new lights, no new textures. Bloom is threshold-gated (0.9:
        // only near-white — moon disc, lamp bulbs, sun disc — blooms)
        // with low-quality filtering, so the fullscreen pass stays cheap
        // at 720p on the Moto G85; ACES rolls the highlights off for the
        // filmic read. The camera must have post-processing enabled or
        // the volume is a no-op — forced here (GetComponent first; the
        // extension-method fallback covers a camera whose additional data
        // was never attached). Any failure is caught: the game continues
        // without ACES/bloom, it never blocks the build.
        try
        {
            GameObject volGo = new GameObject("VillagePostVolume");
            volGo.transform.SetParent(villageRoot, false);
            UnityEngine.Rendering.Volume volume = volGo.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            volume.weight = 1f;
            UnityEngine.Rendering.VolumeProfile profile = ScriptableObject.CreateInstance<UnityEngine.Rendering.VolumeProfile>();
            volume.profile = profile;
            Tonemapping tm = profile.Add<Tonemapping>();
            tm.mode.overrideState = true;
            tm.mode.value = TonemappingMode.ACES;
            Bloom bloom = profile.Add<Bloom>();
            bloom.threshold.overrideState = true;
            bloom.threshold.value = 0.9f;
            bloom.intensity.overrideState = true;
            bloom.intensity.value = 0.35f;
            bloom.scatter.overrideState = true;
            bloom.scatter.value = 0.6f;
            bloom.highQualityFiltering.overrideState = true;
            bloom.highQualityFiltering.value = false;
            if (mainCam != null)
            {
                UniversalAdditionalCameraData camData =
                    mainCam.GetComponent<UniversalAdditionalCameraData>();
                if (camData == null) camData = mainCam.GetUniversalAdditionalCameraData();
                if (camData != null) camData.renderPostProcessing = true;
            }
            Debug.Log("[Village] Post volume: ACES tonemapping + bloom (threshold 0.9, intensity 0.35)");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Post volume failed (game continues without ACES/bloom): " + e.Message);
        }
    }

    // URP environment reflection (2026-11-07 URP fix): a single reflection
    // probe rendered ONCE, after every model is loaded, so metallic/PBR
    // materials have an environment to reflect. Realtime + ViaScripting
    // means exactly one cubemap render at village build time (no per-frame
    // cost on the phone). Renderers already use ReflectionProbeUsage
    // BlendProbes, so they pick this probe up automatically.
    private void SetupReflectionProbe()
    {
        try
        {
            GameObject probeGo = new GameObject("VillageReflectionProbe");
            probeGo.transform.SetParent(villageRoot, false);
            probeGo.transform.localPosition = new Vector3(0f, 2.5f, 0f);
            ReflectionProbe probe = probeGo.AddComponent<ReflectionProbe>();
            probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
            probe.refreshMode = UnityEngine.Rendering.ReflectionProbeRefreshMode.ViaScripting;
            probe.size = new Vector3(55f, 30f, 55f);
            // ROUND 5 (lag): 128 -> 64 cubemap. One-time build cost, but
            // the probe renders the whole village six times — 64 is
            // plenty for PBR reflections on a phone.
            probe.resolution = 64;
            probe.nearClipPlane = 0.3f;
            probe.farClipPlane = 120f;
            probe.RenderProbe();
            Debug.Log("[Village] Reflection probe rendered (128 cubemap).");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Village] Reflection probe failed: " + e.Message);
        }
    }

    private System.Collections.IEnumerator IntroSequence()
    {
        yield return new WaitForSeconds(0.8f);
        GameManager gm = GetComponent<GameManager>();
        if (gm == null) yield break;
        // PHASE 7: the mission chain starts with the intro, so the M1
        // objective shows while the intro lines play.
        if (gm.missions != null) gm.missions.StartMissions();
        gm.ShowSubtitle("Parivaar ki chitthi ne Nilesh ko Bhairavpur bula liya.", 4f);
        yield return new WaitForSeconds(4.2f);
        gm.ShowSubtitle("Gaadi kharab ho gayi... network bhi nahi hai.", 4f);
        yield return new WaitForSeconds(4.2f);
        gm.ShowSubtitle("Shaam hote hi gaon darwaze band kar leta hai.", 4f);
        yield return new WaitForSeconds(4.2f);
        gm.ShowSubtitle("Mukhiya se milo — chowk ke paas, haveli ki taraf.", 4f);
    }
}
