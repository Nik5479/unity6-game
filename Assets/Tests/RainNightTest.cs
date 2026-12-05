using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

/// <summary>
/// PHASE 10 (Worker D) - rainy-night atmosphere test: rain, wet
/// puddles and the lamp switch-on moment, end to end through the
/// real VillageBuilder / DayNightCycle / RainController wiring.
///
/// The test assembly CANNOT reference game classes directly (CS0246),
/// so everything here is REFLECTION ONLY, exactly like
/// ScreenshotTest.cs / MissionTest.cs (FindType / FindComponent and
/// property / method / field reads off the live components). The
/// public API contract below is FIXED - RainController.cs and the
/// DayNightCycle lamp switch-on are written against the same names;
/// if a name below is missing, the test FAILS LOUDLY naming the
/// member (that is a merge mismatch, not a test bug):
///   RainController: IsRaining, AliveParticleCount, MaxParticles
///     (= 600), StartRain(), StopRain(), cycle (DayNightCycle).
///   DayNightCycle: IsNight, dayLength, nightLength, lampLight,
///     LampSwitchOnPulseFired, SkipToDusk(), SkipToNight().
///   VillageBuilder puddles: RainPuddle1 / RainPuddle2 / RainPuddle3
///     (flat quads, URP Lit, smoothness 1.0, grounded at y = 0.02).
///
/// The cycle clock is PINNED (dayLength = 10000) as soon as the
/// cycle is found, MissionTest-style, so no natural phase change can
/// fire mid-test; dusk / night / dawn are then driven explicitly
/// (SkipToDusk / SkipToNight / nightLength = 0.5). The lamp ramp is
/// proven on the SkipToDusk path: the natural day -&gt; dusk
/// transition calls the same BeginLampSwitchOn, and the day assert
/// below proves the lamp starts at 0 (lampSwitchOnFrom = 0 on the
/// natural path, 0.5 on the SkipToDusk path where ApplyBlend(0.5)
/// already set it).
/// No rain sound is asserted: there are no audio clips on disk.
/// </summary>
public class RainNightTest
{
    [UnityTest]
    public IEnumerator RainNightAtmosphere()
    {
        // testMode: runs in EditMode too, where LoadSceneAsync is
        // not allowed — skip the body there, run fully in PlayMode.
        if (!Application.isPlaying)
        {
            yield break;
        }

        yield return SceneManager.LoadSceneAsync("Main");

        // Phase 3: real .glb models load async via glTFast — wait
        // for them (max 150 s, ScreenshotTest pattern) before
        // asserting, so the test checks the REAL village.
        yield return new WaitForSeconds(1f);
        float modelWait = 0f;
        while (GameObject.Find("ModelsLoaded") == null && modelWait < 150f)
        {
            yield return new WaitForSeconds(0.5f);
            modelWait += 0.5f;
        }
        Debug.Log("[Test] RainNight: waited " + modelWait + "s for models; loaded="
            + (GameObject.Find("ModelsLoaded") != null));
        yield return new WaitForSeconds(1.5f);

        Component rainComp = FindComponent("RainController");
        Assert.IsNotNull(rainComp, "RainController not found — VillageBuilder.SetupSystems did not wire the rain system");
        System.Type rainType = rainComp.GetType();
        PropertyInfo isRainingProp = rainType.GetProperty("IsRaining");
        Assert.IsNotNull(isRainingProp, "RainController.IsRaining missing");
        PropertyInfo aliveProp = rainType.GetProperty("AliveParticleCount");
        Assert.IsNotNull(aliveProp, "RainController.AliveParticleCount missing");
        PropertyInfo maxProp = rainType.GetProperty("MaxParticles");
        Assert.IsNotNull(maxProp, "RainController.MaxParticles missing");
        int maxParticles = (int)maxProp.GetValue(rainComp, null);
        Assert.AreEqual(600, maxParticles, "Rain particle budget is not 600 (got " + maxParticles + ")");
        // The ParticleSystem lives on the "RainParticles" CHILD
        // GameObject (RainController.BuildSystem) — GetComponent on the
        // controller itself is always null. GetComponentInChildren is
        // the correct lookup; the old call failed CI run 47484470229
        // even though the system existed.
        ParticleSystem ps = rainComp.GetComponentInChildren<ParticleSystem>();
        Assert.IsNotNull(ps, "RainController has no ParticleSystem child — the rain effect was not built");

        // (1) DAY: no rain falling, no particles alive.
        Assert.IsFalse((bool)isRainingProp.GetValue(rainComp, null),
            "Rain is falling during the DAY — rain must run at night only");
        Assert.AreEqual(0, (int)aliveProp.GetValue(rainComp, null),
            "Rain particles alive during the day (" + (int)aliveProp.GetValue(rainComp, null) + ") — rain must be stopped by day");

        // (2) PUDDLES: all three exist, flat on the ground, dark and glassy.
        foreach (string puddleName in new string[] { "RainPuddle1", "RainPuddle2", "RainPuddle3" })
        {
            GameObject puddle = GameObject.Find(puddleName);
            Assert.IsNotNull(puddle, "Puddle missing: " + puddleName + " — VillageBuilder.BuildRainPuddles did not run");
            Renderer r = puddle.GetComponent<Renderer>();
            Assert.IsNotNull(r, "Puddle has no Renderer: " + puddleName);
            Bounds b = r.bounds;
            Debug.Log("[Test] RainNight puddle " + puddleName + " at " + puddle.transform.position
                + " boundsMinY=" + b.min.y.ToString("F3") + " sizeY=" + b.size.y.ToString("F3"));
            Assert.GreaterOrEqual(b.min.y, -0.05f, "Puddle sunk below ground: " + puddleName + " (min.y=" + b.min.y + ")");
            Assert.LessOrEqual(b.min.y, 0.1f, "Puddle FLOATING: " + puddleName + " (min.y=" + b.min.y + ") — must sit on the ground like the pond");
            Assert.LessOrEqual(b.size.y, 0.1f, "Puddle is not flat: " + puddleName + " (size.y=" + b.size.y + ")");
            Material m = r.sharedMaterial;
            Assert.IsNotNull(m, "Puddle has no material: " + puddleName);
            Assert.IsTrue(m.HasProperty("_Smoothness") && m.GetFloat("_Smoothness") >= 0.9f,
                "Puddle is not glassy: " + puddleName + " (_Smoothness=" + (m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness").ToString("F2") : "n/a") + ", need >= 0.9) — the lamp/moon specular will not read as wet");
            float lum = 0.299f * m.color.r + 0.587f * m.color.g + 0.114f * m.color.b;
            Assert.Less(lum, 0.2f, "Puddle is too pale to read as dark standing water: " + puddleName + " (luminance " + lum.ToString("F3") + ")");
        }
        // The banned names stay banned: the old opaque discs must not
        // have come back under a new builder.
        Assert.IsNull(GameObject.Find("Puddle"), "Old opaque Puddle disc is back — banned name");
        Assert.IsNull(GameObject.Find("WaterPuddle"), "Old WaterPuddle disc is back — banned name");

        // (3) LAMP SWITCH-ON: pin the clock, prove the lamp is at 0
        // in the day, then drive to mid-dusk and watch it ramp up
        // with the glow pulse.
        Component cycle = FindComponent("DayNightCycle");
        Assert.IsNotNull(cycle, "DayNightCycle not found for lamp switch-on check");
        System.Type cycleType = cycle.GetType();
        FieldInfo dayLengthField = cycleType.GetField("dayLength");
        Assert.IsNotNull(dayLengthField, "DayNightCycle.dayLength field missing");
        dayLengthField.SetValue(cycle, 10000f); // pin the clock (MissionTest pattern)
        FieldInfo lampField = cycleType.GetField("lampLight");
        Assert.IsNotNull(lampField, "DayNightCycle.lampLight field missing");
        Light lamp = lampField.GetValue(cycle) as Light;
        Assert.IsNotNull(lamp, "DayNightCycle.lampLight is null — the chowk lamp is not wired");
        Assert.AreEqual(0f, lamp.intensity,
            "Lamp is already on in the day (intensity=" + lamp.intensity + ") — the switch-on must start from 0");
        PropertyInfo pulseProp = cycleType.GetProperty("LampSwitchOnPulseFired");
        Assert.IsNotNull(pulseProp, "DayNightCycle.LampSwitchOnPulseFired missing");
        MethodInfo skipToDusk = cycleType.GetMethod("SkipToDusk");
        Assert.IsNotNull(skipToDusk, "DayNightCycle.SkipToDusk() missing");
        skipToDusk.Invoke(cycle, null);
        float duskStartIntensity = lamp.intensity;
        Debug.Log("[Test] RainNight lamp at mid-dusk (pre-ramp): " + duskStartIntensity.ToString("F2"));
        yield return new WaitForSeconds(2f); // ramp is 1.5 s — done by now
        float duskEndIntensity = lamp.intensity;
        Debug.Log("[Test] RainNight lamp after switch-on ramp: " + duskEndIntensity.ToString("F2")
            + " pulseFired=" + (bool)pulseProp.GetValue(cycle, null));
        Assert.Greater(duskEndIntensity, duskStartIntensity + 0.3f,
            "Lamp did NOT ramp up at dusk (" + duskStartIntensity.ToString("F2") + " -> " + duskEndIntensity.ToString("F2") + ") — the switch-on moment is missing");
        Assert.Greater(duskEndIntensity, 1.2f,
            "Lamp did not reach full brightness after the switch-on ramp (" + duskEndIntensity.ToString("F2") + ", need > 1.2)");
        Assert.IsTrue((bool)pulseProp.GetValue(cycle, null),
            "LampGlow pulse did NOT fire during the switch-on ramp — the glow swell is missing");

        // (4) NIGHT RAIN: drive to night, rain must start and stay
        // within budget; the emitter must sit above the camera.
        MethodInfo skipToNight = cycleType.GetMethod("SkipToNight");
        Assert.IsNotNull(skipToNight, "DayNightCycle.SkipToNight() missing");
        skipToNight.Invoke(cycle, null);
        float rainWait = 0f;
        while (!(bool)isRainingProp.GetValue(rainComp, null) && rainWait < 5f)
        {
            yield return new WaitForSeconds(0.1f);
            rainWait += 0.1f;
        }
        Assert.IsTrue((bool)isRainingProp.GetValue(rainComp, null),
            "Rain did NOT start at night (IsRaining false after " + rainWait.ToString("F1") + "s) — the night rain is missing");
        Assert.IsTrue(ps.isPlaying, "Rain ParticleSystem is not playing at night");
        int alive = (int)aliveProp.GetValue(rainComp, null);
        Debug.Log("[Test] RainNight alive particles at night: " + alive + " (budget " + maxParticles + ")");
        Assert.Greater(alive, 0, "Rain reports IsRaining but 0 particles are alive");
        Assert.LessOrEqual(alive, maxParticles,
            "Rain over budget: " + alive + " alive particles (max " + maxParticles + ")");
        Camera cam = Camera.main;
        Assert.IsNotNull(cam, "Main camera not found for rain emitter check");
        float emitterDist = Vector3.Distance(ps.transform.position, cam.transform.position);
        Debug.Log("[Test] RainNight emitter distance from camera: " + emitterDist.ToString("F1") + " m");
        Assert.Less(emitterDist, 15f,
            "Rain emitter is " + emitterDist.ToString("F1") + " m from the camera — the rain is not falling around the player");
        PropertyInfo isNightProp = cycleType.GetProperty("IsNight");
        Assert.IsNotNull(isNightProp, "DayNightCycle.IsNight missing");
        Assert.IsTrue((bool)isNightProp.GetValue(cycle, null), "Cycle is not at night after SkipToNight");
        Assert.Greater(lamp.intensity, 0.1f,
            "Lamp is off at night (intensity=" + lamp.intensity + ") — lamps must stay on through the night");

        // (5) DAWN: the night ends, the rain stops, the lamp goes out.
        FieldInfo nightLengthField = cycleType.GetField("nightLength");
        Assert.IsNotNull(nightLengthField, "DayNightCycle.nightLength field missing");
        nightLengthField.SetValue(cycle, 0.5f); // t is already past this — dawn fires on the next Update
        float dawnWait = 0f;
        while ((bool)isNightProp.GetValue(cycle, null) && dawnWait < 5f)
        {
            yield return new WaitForSeconds(0.1f);
            dawnWait += 0.1f;
        }
        Assert.IsFalse((bool)isNightProp.GetValue(cycle, null),
            "Dawn did not arrive after nightLength was shortened — the cycle is stuck at night");
        yield return new WaitForSeconds(1.5f);
        Assert.IsFalse((bool)isRainingProp.GetValue(rainComp, null),
            "Rain is STILL falling at dawn — it must stop when the night ends");
        Assert.AreEqual(0, (int)aliveProp.GetValue(rainComp, null),
            "Rain particles still alive at dawn (" + (int)aliveProp.GetValue(rainComp, null) + ") — StopRain must clear them");
        Assert.AreEqual(0f, lamp.intensity,
            "Lamp is still on at dawn (intensity=" + lamp.intensity + ") — the switch-on state must reset");
        Debug.Log("[Test] RainNight: PASS — rain night-only, puddles grounded + glassy, lamp ramp + pulse, dawn stop");
        yield return null;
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
