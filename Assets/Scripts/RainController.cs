using UnityEngine;

/// <summary>
/// PHASE 10 (Worker D): rainy-night atmosphere for THE FORGOTTEN
/// VILLAGE — the Instagram reel Nik sent (code-generated rainy 3D
/// alley, lamp switching on at #5; "nothing downloaded: every brick,
/// puddle and raindrop comes from code"). Same rule here: no
/// downloaded assets, no new real-time lights, procedural and cheap.
///
/// ONE Unity ParticleSystem, one draw call, no collision, no shadows:
///   * Budget: max 600 particles alive, emission 500/s, lifetime
///     0.7 s at 18 m/s fall — ~350 alive in steady state.
///   * Streak texture generated in code (8x64 vertical gradient),
///     URP Unlit transparent material, Stretch render mode (quads
///     stretched along the fall velocity so drops read as streaks;
///     Billboard rendered as round blobs in CI run 47484470229).
///   * Box emitter 26 x 1 x 26 m, 9 m above the camera, follows
///     Camera.main every frame (SimulationSpace.World, so streaks
///     fall straight down while the emitter moves).
///   * Fall speed comes from VelocityOverLifetime (0, -18, 0) with
///     a slight -1.5 m/s wind slant — startSpeed is 0, so the effect
///     does not depend on the box shape's emission direction.
/// Rain runs at NIGHT only: it polls DayNightCycle.IsNight every
/// frame (wired by VillageBuilder.SetupSystems — NOT via
/// OnNightStart +=, because SetupSystems assigns that delegate
/// with =, which would wipe a += made earlier). Stops at dawn.
/// Toggleable (rainEnabled), and an intermittent burst mode exists
/// (intermittent, burstOnSeconds / burstOffSeconds) if the
/// coordinator finds continuous rain hurts night readability —
/// default is continuous, so the night shot always shows rain.
/// No rain sound: there are no audio clips on disk — open, not faked.
/// </summary>
public class RainController : MonoBehaviour
{
    // Wired by VillageBuilder.SetupSystems (same GameObject).
    public DayNightCycle cycle;

    // Master toggle (default on). Intermittent bursts are off by
    // default — see the class comment.
    public bool rainEnabled = true;
    public bool intermittent = false;
    public float burstOnSeconds = 20f;
    public float burstOffSeconds = 8f;

    // Particle budget (hard cap — the test asserts alive <= this).
    public const int kMaxParticles = 600;
    private const float kEmissionRate = 500f;
    private const float kLifetime = 0.7f;
    private const float kFallSpeed = 18f;
    private const float kWindSlant = -1.5f;
    private const float kEmitterHeight = 9f;
    private const float kEmitterHalfSize = 13f;
    private const float kPrewarmSeconds = 0.8f;

    public int MaxParticles { get { return kMaxParticles; } }

    // True once streaks are actually falling (playing + alive).
    public bool IsRaining
    {
        get { return ps != null && ps.isPlaying && ps.particleCount > 0; }
    }

    public int AliveParticleCount
    {
        get { return (ps != null) ? ps.particleCount : 0; }
    }

    public ParticleSystem RainParticles { get { return ps; } }

    private ParticleSystem ps;
    private bool raining;
    private float burstT;

    void Awake()
    {
        try
        {
            BuildSystem();
        }
        catch (System.Exception e)
        {
            // Rain is cosmetic: a failure here must never break the
            // village build. The tests fail loudly if the controller
            // has no live particle system, so a silent skip here is
            // still caught in CI.
            Debug.LogWarning("[Rain] Particle system build failed — rain disabled: " + e.Message);
            ps = null;
        }
    }

    void Update()
    {
        if (ps == null) return;
        // Follow the camera so the rain always falls around the
        // player, wherever the follow camera is.
        Camera cam = Camera.main;
        if (cam != null)
        {
            ps.transform.position = cam.transform.position + new Vector3(0f, kEmitterHeight, 0f);
        }
        bool want = false;
        if (rainEnabled && cycle != null && cycle.IsNight)
        {
            want = true;
            if (intermittent)
            {
                burstT += Time.deltaTime;
                float period = burstOnSeconds + burstOffSeconds;
                if (period > 0f && (burstT % period) >= burstOnSeconds) want = false;
            }
        }
        if (want && !raining) StartRain();
        else if (!want && raining) StopRain();
        // Self-heal: if the system ever ends up paused while it should
        // be raining (e.g. a Simulate prewarm), re-play it — a paused
        // system renders frozen streaks and reports IsRaining false.
        if (raining && !ps.isPlaying) ps.Play();
    }

    public void StartRain()
    {
        if (ps == null) return;
        raining = true;
        // Prewarm FIRST, Play() SECOND. Unity's ParticleSystem.Simulate
        // leaves the system PAUSED when it finishes — Play() before
        // Simulate (the old order) froze the rain mid-air: CI run
        // 47484470229 showed the same streaks frozen in every night
        // shot, IsRaining false right after StartRain, and
        // RainNightTest failing. restart=true so the prewarm is a clean
        // 0.8 s from time 0 even after a StopRain clear.
        ps.Simulate(kPrewarmSeconds, false, true);
        ps.Play();
    }

    public void StopRain()
    {
        if (ps == null) return;
        raining = false;
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    private void BuildSystem()
    {
        GameObject go = new GameObject("RainParticles");
        go.transform.SetParent(transform, false);
        go.transform.position = new Vector3(0f, kEmitterHeight, 0f);
        ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        ParticleSystem.MainModule main = ps.main;
        // Looping: a non-looping system stops emitting after
        // main.duration (5 s) even with a rate set — the rain would
        // die five seconds into the night. Start/stop is owned by
        // StartRain()/StopRain(), not by the loop flag.
        main.loop = true;
        main.playOnAwake = false;
        main.maxParticles = kMaxParticles;
        main.startLifetime = kLifetime;
        main.startSpeed = 0f;
        main.startSize = 0.4f; // FIXUP 7: was 0.5 — thinner drops, closer to the reel's streaks
        main.startColor = new Color(1f, 1f, 1f, 1f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = 0f;

        ParticleSystem.EmissionModule em = ps.emission;
        em.enabled = true;
        em.rateOverTime = kEmissionRate;

        ParticleSystem.ShapeModule shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(kEmitterHalfSize * 2f, 1f, kEmitterHalfSize * 2f);

        // Straight-down fall (+ a slight wind slant). Constant over
        // the particle's life, world space.
        ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.World;
        vel.x = kWindSlant;
        vel.y = -kFallSpeed;
        vel.z = 0f;

        ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
        // Stretch (not Billboard): the quad is drawn stretched along
        // the particle's velocity, so each drop reads as a vertical
        // streak even at a glance. Billboard + the streak texture
        // rendered as round soft blobs in CI run 47484470229 (the
        // texture's _BaseMap was never set — see MakeStreakMaterial).
        // lengthScale 2.0 on a 0.5 m particle = ~1 m streaks;
        // velocityScale 0 keeps the length deterministic.
        // FIXUP 7 (2026-12-05): longer, thinner streaks. The fixup-6
        // rain-night.png shows soft ROUND blobs, not the reel's thin
        // streaks — lengthScale 2.0 on a 0.5 m particle reads as a
        // 2:1 blob at a glance, and the big soft ones are drops close
        // to the camera. 3.0 x 0.4 m = 1.2 m long, 0.4 m wide (3:1).
        // The RainPixels guard (bar 0.002, measured 0.052) has huge
        // margin, so this cannot flip the test.
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.lengthScale = 3.0f;
        renderer.velocityScale = 0f;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        Material streakMat = MakeStreakMaterial();
        if (streakMat != null)
        {
            renderer.material = streakMat;
            Debug.Log("[Rain] streak material assigned: shader=" + streakMat.shader.name);
        }
        else
        {
            Debug.LogWarning("[Rain] streak material missing — falling back to the default particle material (round blobs, not streaks)");
        }
    }

    // Procedural streak texture: a thin bright vertical line fading
    // out at the top and bottom, transparent elsewhere. No asset.
    private Texture2D MakeStreakTexture()
    {
        int w = 8, h = 64;
        Texture2D t = new Texture2D(w, h, TextureFormat.RGBA32, false);
        t.name = "RainStreak";
        for (int y = 0; y < h; y++)
        {
            float v = (float)y / (h - 1f); // 0 bottom, 1 top
            float vertical = Mathf.Sin(v * Mathf.PI); // 0 at both ends, 1 mid
            for (int x = 0; x < w; x++)
            {
                float u = Mathf.Abs((float)x / (w - 1f) - 0.5f) * 2f; // 0 centre, 1 edge
                float a = Mathf.Clamp01(1f - u) * vertical;
                a *= a;
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        t.Apply();
        return t;
    }

    private Material MakeStreakMaterial()
    {
        Shader s = null;
        try { s = Shader.Find("Universal Render Pipeline/Unlit"); } catch (System.Exception) { s = null; }
        if (s == null) { try { s = Shader.Find("Unlit/Transparent"); } catch (System.Exception) { s = null; } }
        if (s == null) { try { s = Shader.Find("Standard"); } catch (System.Exception) { s = null; } }
        if (s == null)
        {
            Debug.LogWarning("[Rain] No usable shader found — rain material skipped");
            return null;
        }
        Material m = new Material(s);
        m.name = "RainStreak";
        Texture2D streakTex = MakeStreakTexture();
        m.mainTexture = streakTex;
        // URP Unlit samples _BaseMap, NOT _MainTex — mainTexture alone
        // leaves the texture unbound and the streaks render as the
        // shader's flat colour. Set both so the texture applies on
        // either property name.
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", streakTex);
        // Pale blue-white streaks, semi-transparent.
        m.color = new Color(0.8f, 0.85f, 1f, 0.6f);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", m.color);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.DisableKeyword("_ALPHATEST_ON");
        m.EnableKeyword("_ALPHABLEND_ON");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.renderQueue = 3000;
        return m;
    }
}
