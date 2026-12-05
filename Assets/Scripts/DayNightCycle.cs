using UnityEngine;

/// <summary>
/// Day-night cycle for THE FORGOTTEN VILLAGE (Phase 1).
/// Day: warm sun, blue sky, light haze. Dusk: sun sinks and cools.
/// Night: cold moonlight (same directional light, low + blue),
/// thick fog, dark ambient, chowk lamp flickers on, moon fades in.
/// Dawn: dim grey morning, night ends (survived).
/// Fires OnNightStart / OnDawn (wired by VillageBuilder).
/// ROUND 4 (2026-11-09, look): the phone video was a flat bright
/// midday with no mood — the user's reference is a golden dusk /
/// moonlit night. Day is now a warm late afternoon (soft sun, light
/// haze) and dusk arrives fast (20 s) and lasts (15 s) through an
/// orange golden-hour stage; night fog is lighter and the lamps/moon
/// are brighter. Day stays readable — never pitch dark.
/// </summary>
public class DayNightCycle : MonoBehaviour
{
    public Light sun;
    public Light lampLight;
    public Material moonMaterial;
    public GameObject lampGlow;
    public GameObject moonGlow;
    // OVERNIGHT R1 (2026-11-09): the moon DISC itself. SetMoon(0) only
    // dimmed its material to 0.3-grey — the sphere stayed visible as a
    // pale disc in the day sky (audit 4.4). Now the whole object hides
    // by day and returns at night.
    public GameObject moonObject;

    // ROUND 4: day is short (20 s) so the golden dusk arrives fast,
    // and dusk is long (15 s) so the orange stage reads on screen.
    // Night still starts ~35 s in — the day objective (well pickup)
    // has time, and the monster still activates at night.
    // PHASE 7: the story needs a real day to do its missions in — day
    // is now 120 s, dusk 20 s, so night starts ~140 s after the core
    // gate opens. Night length is unchanged (75 s).
    public float dayLength = 120f;
    public float duskLength = 20f;
    public float nightLength = 75f;

    public bool IsNight { get; private set; }

    public System.Action OnNightStart;
    public System.Action OnDawn;
    // PHASE 7: fired once on the day -> dusk transition (phase 0 -> 1).
    public System.Action OnDusk;

    private Camera cam;
    private float t;
    private int phase; // 0 day, 1 dusk, 2 night, 3 dawn (held)
    private bool nightFired;
    private bool dawnFired;
    private bool duskFired;
    private float lampFlickerT;
    // PHASE 10 (Worker D): the lamp switch-on moment (the reel's
    // #5) — the chowk lamp + lanterns must come ALIVE at dusk, not
    // just fade in over the 20 s dusk blend. lampSwitchOnT >= 0
    // while the ramp runs; lampSwitchOnDone once it has fired (the
    // lamp then stays at full through dusk and night, instead of
    // following the slow blend back down); LampSwitchOnPulseFired
    // goes true at the glow-swell peak. Reset at dawn.
    public float LampSwitchOnDuration = 1.5f;
    public bool LampSwitchOnPulseFired { get; private set; }
    private float lampSwitchOnT = -1f;
    private bool lampSwitchOnDone;
    private float lampSwitchOnFrom;
    private Vector3 lampGlowBaseScale;
    private bool hasLampGlowBaseScale;
    // BHOOT GAON (Round 6, dark ground at night): the ambient-probe
    // push timer (see SetSky).
    private float nextProbe;
    private bool probeSet;

    // PHASE 3 (2026-12-04, per-frame waste): change-gated writes. The
    // phase methods run every frame with (mostly) constant values in the
    // held day/night/dawn phases, so every RenderSettings / material /
    // light write below is applied only when the value actually changed.
    // NaN sentinels mean "nothing applied yet".
    private float lastSunIntensity = float.NaN;
    private Color lastSunColor;
    private float lastSunElevation = float.NaN;
    private bool hasLastSun;
    private Light cachedSun; // if the sun ref is ever swapped, re-apply once
    private Color lastSkyColor;
    private Color lastFogColor;
    private float lastFogDensity = float.NaN;
    private Color lastAmbient;
    private bool hasLastSky;
    private bool lastFogEnabled;
    private bool hasLastFog;
    private CameraClearFlags lastClearFlags;
    private bool hasLastClearFlags;
    private float lastDayExposure = float.NaN;
    private float lastNightExposure = float.NaN;
    private float lastLampIntensity = float.NaN;
    private bool lastLampGlowActive;
    private bool hasLastLamp;
    private float lastMoonK = float.NaN;
    private bool lastMoonGlowActive;
    private bool lastMoonObjectActive;
    private bool hasLastMoon;
    // Moon shader kind, evaluated ONCE per moonMaterial assignment
    // (was a per-frame shader.name.Contains("Unlit") string check).
    private Material cachedMoonMaterial;
    private bool moonIsUnlit;

    // Dawn colours (were per-frame `new Color(...)` in ApplyDawn).
    private static readonly Color kDawnSun = new Color(0.8f, 0.82f, 0.85f);
    private static readonly Color kDawnSky = new Color(0.45f, 0.48f, 0.55f);
    private static readonly Color kDawnFog = new Color(0.4f, 0.42f, 0.48f);
    private static readonly Color kDawnAmbient = new Color(0.35f, 0.36f, 0.4f);

    private static readonly Color kDaySky = new Color(0.53f, 0.81f, 0.98f);
    private static readonly Color kNightSky = new Color(0.02f, 0.03f, 0.07f);
    private static readonly Color kDaySun = new Color(1f, 0.95f, 0.84f);
    private static readonly Color kNightMoon = new Color(0.55f, 0.65f, 0.92f);
    // ROUND 4: golden-hour orange the dusk sun passes through on its
    // way from warm day to cool blue night (was a straight day->blue
    // lerp — no orange stage existed, so dusk read as grey-blue).
    private static readonly Color kDuskSun = new Color(1f, 0.55f, 0.25f);
    private static readonly Color kDayFog = new Color(0.6f, 0.65f, 0.7f);
    // ROUND 4: night fog lifted so the mist reads blue-grey, not black.
    private static readonly Color kNightFog = new Color(0.08f, 0.09f, 0.14f);
    // ROUND 4: day ambient slightly warm and a touch dimmer — the old
    // flat 0.55 grey was part of the "flat bright day" look.
    private static readonly Color kDayAmbient = new Color(0.52f, 0.50f, 0.46f);
    // Night must still READ (reference target: a moonlit village you can
    // see, not pitch black). Attempt-11 proved 0.22 ambient + 0.5
    // moonlight still leaves the ground near-black and the demon a
    // silhouette — raised to 0.30 ambient / 0.7 moonlight (2026-11-07).
    // Fix pass 2026-11-08: night backgrounds were still near pitch
    // black in the close-ups — ambient 0.30 -> 0.40, fog lifted a
    // touch, moonlight 0.35 -> 0.5. Warm lamp vs cool moon contrast
    // is kept (lamps are warm, moon is cool blue).
    private static readonly Color kNightAmbient = new Color(0.40f, 0.41f, 0.48f);

    // Daytime sky (audit M8): the only skybox was the moonless NIGHT
    // HDRI, so the day sky read near-black at the top. By day a
    // procedural sky (Skybox/Procedural, in Always Included Shaders) is
    // used; the night HDRI comes back as the light fades. If the shader
    // is missing the camera clears to the day sky colour instead.
    private Material nightSkybox, daySkybox;

    void Awake()
    {
        cam = Camera.main;
        nightSkybox = RenderSettings.skybox;
        Shader proc = Shader.Find("Skybox/Procedural");
        if (proc != null)
        {
            daySkybox = new Material(proc);
            daySkybox.name = "DaySkyProcedural";
            if (daySkybox.HasProperty("_SunDisk")) daySkybox.SetFloat("_SunDisk", 2f);
            if (daySkybox.HasProperty("_SunSize")) daySkybox.SetFloat("_SunSize", 0.035f);
            // VILLAGE GRAPHICS ROUND (2026-12-04): deeper blue zenith —
            // the old warm-grey tint (0.55,0.54,0.50) read as overcast
            // haze in the day shots. Slightly thicker atmosphere for a
            // richer sky gradient at the horizon.
            if (daySkybox.HasProperty("_AtmosphereThickness")) daySkybox.SetFloat("_AtmosphereThickness", 1.30f);
            if (daySkybox.HasProperty("_SkyTint")) daySkybox.SetColor("_SkyTint", new Color(0.45f, 0.55f, 0.75f));
            if (daySkybox.HasProperty("_GroundColor")) daySkybox.SetColor("_GroundColor", new Color(0.42f, 0.38f, 0.33f));
            if (daySkybox.HasProperty("_Exposure")) daySkybox.SetFloat("_Exposure", 1.0f);
        }
        else
        {
            Debug.LogWarning("[DayNight] Skybox/Procedural not in build - day sky uses a solid colour");
        }
    }

    void Update()
    {
        t += Time.deltaTime;

        if (phase == 0)
        {
            ApplyDay();
            if (t >= dayLength)
            {
                phase = 1;
                t = 0f;
                // PHASE 7: dusk starts — the lock-in mission goes live.
                if (!duskFired)
                {
                    duskFired = true;
                    if (OnDusk != null) OnDusk();
                }
                // PHASE 10 (Worker D): dusk is the lamp switch-on
                // moment — the lamps ramp on over ~1.5 s from here.
                BeginLampSwitchOn();
            }
        }
        else if (phase == 1)
        {
            // PHASE 10 (Worker D): SkipToDusk lands mid-dusk without
            // the transition above, so the ramp also triggers on the
            // first dusk frame if it has not fired yet.
            if (!lampSwitchOnDone && lampSwitchOnT < 0f) BeginLampSwitchOn();
            ApplyBlend(Mathf.Clamp01(t / duskLength));
            if (t >= duskLength)
            {
                phase = 2;
                t = 0f;
                IsNight = true;
                if (!nightFired)
                {
                    nightFired = true;
                    if (OnNightStart != null) OnNightStart();
                }
            }
        }
        else if (phase == 2)
        {
            ApplyNight();
            if (t >= nightLength)
            {
                phase = 3;
                t = 0f;
                IsNight = false;
                // PHASE 10 (Worker D): dawn resets the switch-on so
                // the next night gets its own moment (and the lamp
                // goes out — SetLamp(0) in ApplyDawn).
                ResetLampSwitchOn();
                if (!dawnFired)
                {
                    dawnFired = true;
                    if (OnDawn != null) OnDawn();
                }
            }
        }
        else
        {
            ApplyDawn();
        }
    }

    // Lighting pass 2026-11-07: jump straight to night (used by the
    // close-up test — the village takes 60 s day + 8 s dusk to get there
    // on its own). Fires OnNightStart so the monster activates.
    public void SkipToNight()
    {
        phase = 2;
        t = 0f;
        IsNight = true;
        // PHASE 10 (Worker D): a skipped-to night still gets the
        // switch-on moment — the lamp ramps from 0 over ~1.5 s
        // instead of snapping to full flicker.
        if (!lampSwitchOnDone) BeginLampSwitchOn();
        if (!nightFired)
        {
            nightFired = true;
            if (OnNightStart != null) OnNightStart();
        }
        ApplyNight();
    }

    // ROUND 4: jump to mid-dusk (used by the screenshot test for the
    // dusk shot). Does NOT fire OnNightStart — dusk is not night yet.
    public void SkipToDusk()
    {
        phase = 1;
        t = duskLength * 0.5f;
        ApplyBlend(0.5f);
    }

    private void ApplyDay()
    {
        // ROUND 4 (look): warm late afternoon instead of flat bright
        // midday — softer sun (1.05, was 1.3) lower in the sky (35 deg,
        // was 50) for longer shadows, and visible light haze (fog
        // 0.008, was 0.006 — ROUND 5b horizon dressing). Still bright enough to read clearly.
        SetSun(1.05f, kDaySun, 35f);
        SetSunShadows(true);
        SetSky(kDaySky, kDayFog, 0.008f, kDayAmbient); // ROUND 5b: 0.006 -> 0.008, horizon haze (see ApplyBlend).
        SetLamp(0f);
        SetMoon(0f);
    }

    private void ApplyBlend(float k)
    {
        // ROUND 4: golden-hour dusk. The sun cools through orange
        // (kDuskSun at mid-blend) instead of straight day->blue, and
        // the blend starts at the DAY sun (1.05, 35 deg) — the old
        // blend started at 1.0/50 deg, a visible intensity step at
        // t = dayLength. Fog stays light (0.018 at night, was 0.03).
        Color sunColor = k < 0.5f
            ? Color.Lerp(kDaySun, kDuskSun, k * 2f)
            : Color.Lerp(kDuskSun, kNightMoon, (k - 0.5f) * 2f);
        SetSun(Mathf.Lerp(1.05f, 0.7f, k), sunColor, Mathf.Lerp(35f, 16f, k));
        SetSunShadows(true); // dusk: the sun is still up, shadows stay
        SetSky(Color.Lerp(kDaySky, kNightSky, k), Color.Lerp(kDayFog, kNightFog, k), Mathf.Lerp(0.008f, 0.018f, k), Color.Lerp(kDayAmbient, kNightAmbient, k));
        SetLamp(k);
        SetMoon(k);
    }

    private void ApplyNight()
    {
        // ROUND 4: lighter fog (0.018, was 0.03 — "light fog", not a
        // whiteout) and a brighter lamp (flicker base 1.6, was 1.35)
        // so the warm lamp vs cool moon contrast reads like the
        // reference. Moonlight stays 0.5 and ambient 0.40 — the
        // readability floor, do not go below.
        SetSun(0.5f, kNightMoon, 16f);
        // BHOOT GAON (Round 6, lag): no shadow pass at night. The sun
        // is the moon now (dim, 0.5) — its shadows are barely visible,
        // but the shadow map still re-renders the whole village every
        // frame. Hark turns the sun's shadows off at night; the lamp
        // lights never cast shadows in URP, so night has no shadow
        // pass at all.
        SetSunShadows(false);
        SetSky(kNightSky, kNightFog, 0.018f, kNightAmbient);
        // Lamp flickers: mostly on, occasional dips (horror feel).
        lampFlickerT += Time.deltaTime;
        float flicker = 1.6f;
        float n = Mathf.PerlinNoise(lampFlickerT * 7f, 0f);
        if (n < 0.18f)
        {
            flicker = 0.25f;
        }
        else if (n < 0.3f)
        {
            flicker = 0.7f;
        }
        SetLamp(1f, flicker);
        SetMoon(1f);
    }

    private void ApplyDawn()
    {
        // Dim grey morning after the night.
        SetSun(0.6f, kDawnSun, 30f);
        SetSunShadows(true);
        SetSky(kDawnSky, kDawnFog, 0.008f, kDawnAmbient);
        SetLamp(0f);
        SetMoon(0f);
    }

    private void SetSun(float intensity, Color color, float elevationDeg)
    {
        if (sun == null) return;
        if (sun != cachedSun)
        {
            cachedSun = sun;
            hasLastSun = false; // new light — apply once even if values match the old one
        }
        // PHASE 3: skip the write (incl. the transform rotation) when
        // nothing changed — day/night/dawn hold constant values.
        if (hasLastSun && intensity == lastSunIntensity && color == lastSunColor && elevationDeg == lastSunElevation) return;
        sun.intensity = intensity;
        sun.color = color;
        sun.transform.rotation = Quaternion.Euler(elevationDeg, -30f, 0f);
        lastSunIntensity = intensity;
        lastSunColor = color;
        lastSunElevation = elevationDeg;
        hasLastSun = true;
    }

    // BHOOT GAON (Round 6, lag): no shadow pass at night. Guarded set
    // — only touches the light when the value actually changes, so the
    // per-frame phase methods cost nothing once it is set.
    private void SetSunShadows(bool on)
    {
        if (sun == null) return;
        LightShadows want = on ? LightShadows.Soft : LightShadows.None;
        if (sun.shadows != want) sun.shadows = want;
    }

    private void SetSky(Color sky, Color fog, float density, Color ambient)
    {
        // PHASE 3: Camera.main was cached in Awake; re-resolve only if
        // the cached camera was destroyed (e.g. scene reload). A new
        // camera gets its background/clearFlags applied once.
        if (cam == null)
        {
            cam = Camera.main;
            if (cam != null)
            {
                hasLastSky = false;
                hasLastClearFlags = false;
            }
        }
        // PHASE 3: RenderSettings / camera writes only when the values
        // actually changed. In the held day/night/dawn phases the inputs
        // are constant, so after the first frame this is a no-op; during
        // dusk the blend still updates every frame, as before.
        bool skyChanged = !hasLastSky || sky != lastSkyColor || fog != lastFogColor || density != lastFogDensity || ambient != lastAmbient;
        if (skyChanged)
        {
            if (cam != null)
            {
                cam.backgroundColor = sky;
            }
            if (!hasLastFog || !lastFogEnabled)
            {
                RenderSettings.fog = true;
                lastFogEnabled = true;
                hasLastFog = true;
            }
            RenderSettings.fogColor = fog;
            RenderSettings.fogDensity = density;
            RenderSettings.ambientLight = ambient;
            lastSkyColor = sky;
            lastFogColor = fog;
            lastFogDensity = density;
            lastAmbient = ambient;
            hasLastSky = true;
        }
        // BHOOT GAON (Round 6, dark ground at night): URP lights
        // everything from the ambient probe, which stays black in a
        // scene that was never baked — the ground/characters/houses
        // were black in the shade even though ambientLight was set.
        // Push the ambient colour into the probe ourselves, every
        // 0.5 s (cheap; a no-op if the engine already syncs it).
        if (Time.time >= nextProbe || !probeSet)
        {
            nextProbe = Time.time + 0.5f; probeSet = true;
            var sh = new UnityEngine.Rendering.SphericalHarmonicsL2();
            sh.AddAmbientLight(ambient);
            RenderSettings.ambientProbe = sh;
        }
        // URP skybox: the moonless-HDRI sky is a night image, so its
        // exposure follows the phase — brighter in the day (reads as an
        // overcast grey-blue sky), darker at night. backgroundColor above
        // is a no-op while the camera clears to Skybox, but harmless.
        // Ambient stays Flat (animated here) by design: switching ambient
        // to Skybox would freeze it at the dark HDRI level all day.
        float skyLum = 0.2126f * sky.r + 0.7152f * sky.g + 0.0722f * sky.b;
        bool dayish = skyLum > 0.3f;
        if (dayish && daySkybox != null)
        {
            if (RenderSettings.skybox != daySkybox) RenderSettings.skybox = daySkybox;
            if (cam != null && (!hasLastClearFlags || lastClearFlags != CameraClearFlags.Skybox))
            {
                cam.clearFlags = CameraClearFlags.Skybox;
                lastClearFlags = CameraClearFlags.Skybox;
                hasLastClearFlags = true;
            }
            if (daySkybox.HasProperty("_Exposure"))
            {
                float exposure = Mathf.Lerp(0.5f, 1.25f, Mathf.InverseLerp(0.3f, 0.76f, skyLum));
                if (exposure != lastDayExposure)
                {
                    daySkybox.SetFloat("_Exposure", exposure);
                    lastDayExposure = exposure;
                }
            }
            return;
        }
        if (RenderSettings.skybox != nightSkybox && nightSkybox != null) RenderSettings.skybox = nightSkybox;
        CameraClearFlags wantFlags = (dayish && daySkybox == null) ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
        if (cam != null && (!hasLastClearFlags || lastClearFlags != wantFlags))
        {
            cam.clearFlags = wantFlags;
            lastClearFlags = wantFlags;
            hasLastClearFlags = true;
        }
        Material skybox = RenderSettings.skybox;
        if (skybox != null && skybox.HasProperty("_Exposure"))
        {
            // PILOT ROUND 2: the moonless-HDRI night sky rendered pale
            // grey-white (sampled (200,200,200) in the CI night shot) —
            // the old 1.9 base exposure blew the night HDRI out. Now 0.8
            // so the night reads dark blue with stars, like the
            // reference. (Day uses the procedural skybox branch above,
            // so this only touches dusk/night.)
            // ROUND 4: base 0.8 -> 1.0 so the HDRI stars read brighter
            // at night (still dark blue, not blown out).
            float exposure = 1.0f + Mathf.Clamp01(skyLum / 0.8f) * 1.1f;
            if (exposure != lastNightExposure)
            {
                skybox.SetFloat("_Exposure", exposure);
                lastNightExposure = exposure;
            }
        }
    }

    // PHASE 10 (Worker D): the lamp switch-on moment. Starts the
    // ~1.5 s ramp from the lamp's CURRENT level (0 at a natural dusk
    // start, 0.5 after a SkipToDusk) up to full, with a one-time
    // lampGlow swell. No-op if the ramp already fired or is running.
    // The ramp is what makes the switch-on a VISIBLE moment: without
    // it the lamp just follows the 20 s dusk blend (SetLamp(k)).
    private void BeginLampSwitchOn()
    {
        if (lampSwitchOnDone || lampSwitchOnT >= 0f) return;
        lampSwitchOnT = 0f;
        lampSwitchOnFrom = (lampLight != null) ? Mathf.Clamp01(lampLight.intensity / 1.4f) : 0f;
        LampSwitchOnPulseFired = false;
        if (lampGlow != null)
        {
            lampGlowBaseScale = lampGlow.transform.localScale;
            hasLampGlowBaseScale = true;
        }
    }

    private void ResetLampSwitchOn()
    {
        lampSwitchOnT = -1f;
        lampSwitchOnDone = false;
        LampSwitchOnPulseFired = false;
        if (lampGlow != null && hasLampGlowBaseScale)
        {
            lampGlow.transform.localScale = lampGlowBaseScale;
        }
    }

    private void SetLamp(float k, float flickerOverride = -1f)
    {
        // PHASE 10 (Worker D): the switch-on ramp overrides the
        // blend level. While it runs, the level eases from the
        // switch-on start level to full (smoothstep) and the glow
        // swells 1x -> 1.5x -> 1x across it. Once fired, the lamp
        // STAYS at full through dusk and night (level = 1) instead
        // of sinking back to the slow blend value — the lamps came
        // on, they do not dim again until dawn.
        float level = k;
        if (lampSwitchOnT >= 0f)
        {
            lampSwitchOnT += Time.deltaTime;
            float p = Mathf.Clamp01(lampSwitchOnT / LampSwitchOnDuration);
            float s = p * p * (3f - 2f * p); // smoothstep
            level = Mathf.Lerp(lampSwitchOnFrom, 1f, s);
            if (p >= 0.5f) LampSwitchOnPulseFired = true;
            if (lampGlow != null && hasLampGlowBaseScale)
            {
                lampGlow.transform.localScale = lampGlowBaseScale * (1f + 0.5f * Mathf.Sin(p * Mathf.PI));
            }
            if (p >= 1f)
            {
                lampSwitchOnT = -1f;
                lampSwitchOnDone = true;
                if (lampGlow != null && hasLampGlowBaseScale)
                {
                    lampGlow.transform.localScale = lampGlowBaseScale;
                }
            }
        }
        else if (lampSwitchOnDone)
        {
            level = 1f;
        }
        if (lampLight != null)
        {
            // The night flicker scales with the ramp too, so a
            // skipped-to night also ramps up instead of snapping on.
            float intensity = (flickerOverride >= 0f) ? flickerOverride * level : (1.4f * level);
            // PHASE 3: the night flicker changes most frames (intended),
            // but the held 0 / 1.4 values in day/dusk/dawn now skip the write.
            if (intensity != lastLampIntensity)
            {
                lampLight.intensity = intensity;
                lastLampIntensity = intensity;
            }
        }
        if (lampGlow != null)
        {
            bool active = level > 0.05f;
            if (!hasLastLamp || active != lastLampGlowActive)
            {
                lampGlow.SetActive(active);
                lastLampGlowActive = active;
            }
        }
        // Only mark "applied" if there was something to apply to — a
        // lamp assigned later (Inspector ref filled at runtime) must
        // still get its first write.
        if (lampLight != null || lampGlow != null) hasLastLamp = true;
    }

    private void SetMoon(float k)
    {
        if (moonMaterial != null)
        {
            // PHASE 3: shader kind evaluated ONCE per material assignment
            // — the old code ran shader.name.Contains("Unlit") (string
            // alloc + compare) every frame. If the Inspector reference is
            // swapped at runtime the check re-runs for the new material.
            if (moonMaterial != cachedMoonMaterial)
            {
                cachedMoonMaterial = moonMaterial;
                moonIsUnlit = moonMaterial.shader != null && moonMaterial.shader.name.Contains("Unlit");
            }
            // PHASE 3: material writes only when k changed — in the held
            // night phase k is a constant 1, in day a constant 0.
            if (!hasLastMoon || k != lastMoonK)
            {
                // ROUND 4: brighter moon disc at night (emission 2.0/2.1,
                // was 1.5/1.6) so it reads as the big full moon in the
                // reference, not a dim ball.
                moonMaterial.SetColor("_EmissionColor", new Color(0.5f + 2.0f * k, 0.5f + 2.0f * k, 0.55f + 2.1f * k));
                // Fix pass: the moon is URP/Unlit now (the Lit+emission-map
                // disc rendered dark). Unlit brightness is the base colour.
                if (moonIsUnlit)
                {
                    float b = 0.3f + 0.7f * k;
                    moonMaterial.color = new Color(b, b, b);
                }
            }
        }
        bool active = k > 0.05f;
        if (moonGlow != null && (!hasLastMoon || active != lastMoonGlowActive))
        {
            moonGlow.SetActive(active);
            lastMoonGlowActive = active;
        }
        // OVERNIGHT R1: hide the disc itself by day — dimming its
        // colour to 0.3 grey still left a visible pale disc in the sky.
        if (moonObject != null && (!hasLastMoon || active != lastMoonObjectActive))
        {
            moonObject.SetActive(active);
            lastMoonObjectActive = active;
        }
        if (moonMaterial != null || moonGlow != null || moonObject != null)
        {
            lastMoonK = k;
            hasLastMoon = true;
        }
    }
}
