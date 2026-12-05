using UnityEngine;

/// <summary>
/// PHASE 8 (2026-12-05, Worker B): drives a walking villager's remapped
/// walk clip. Mirrors NileshAnimator, cut down to what an NPC needs: on
/// Start it finds the legacy Animation component under this GameObject
/// (glTFast adds it with the embedded idle clip), loads the remapped
/// NileshWalk + NileshRun clips from Resources/Animations, and
/// crossfades by the villager's REAL XZ position delta — walk above
/// 0.4 m/s (playback speed = speed / 1.75, clamped 0.35-1.5, the same
/// measured Walk base speed NileshAnimator uses), otherwise the
/// embedded idle clip.
///
/// BINDING RISK (honest): the remapped clips' curve paths are bound to
/// Nilesh's hierarchy (Hips_01, LeftArm_013, ...). Villager_Man and
/// Meera share those bone names, Pujari's numbering differs
/// (LeftArm_011, ...) — the clips may or may not resolve on a given
/// villager's hierarchy. If a clip cannot bind, the legacy Animation
/// system simply does not move those bones: the villager degrades
/// silently to its idle clip + NpcRoutine bob, i.e. exactly the current
/// behaviour. This component never throws and never freezes an NPC:
/// no Animation component, or a missing Resources clip, disables it
/// silently in Start.
///
/// Attached by VillageBuilder to Villager_Man, Meera and Pujari only —
/// NOT Mukhiya (unrigged, idleOnly, no Animation component).
///
/// PHASE 9 MEERA REMAP — ATTEMPTED AND REVERTED (fixup 2, 2026-12-05):
/// Worker C rewrote the NileshWalk/Run curve-path .fbx hash to Meera's
/// (803b21a9 -> c4fe5462) and wired Meera to MeeraWalk/MeeraRun. CI
/// (run 47474759105, WalkClipBinds) measured Meera's LeftUpLeg swing at
/// 0.73 deg — BELOW her 2.52 deg embedded-idle ceiling, i.e. the clip
/// did NOT bind: the remapped paths still carry Nilesh's .fbx hash, so
/// no curve resolves on her hierarchy. Per the Phase 9 remap gate the
/// wiring is reverted here and the MeeraWalk/MeeraRun .anim files are
/// deleted from Resources; Meera stays on the documented idle+bob
/// fallback. Do NOT re-wire a remap without a CI WalkClipBinds number
/// above her idle ceiling. (Villager_Man 15.14 deg binds fine.)
/// </summary>
public class NpcWalkAnimator : MonoBehaviour
{
    private Animation anim;
    private string current = "";
    private string idleName;
    private bool hasIdle;
    private bool hasWalk;
    private Vector3 prevPos;
    private float speedSmooth;
    private const float kBlend = 0.25f;

    void Start()
    {
        prevPos = transform.position;
        anim = GetComponentInChildren<Animation>();
        if (anim == null)
        {
            // No Animation component (e.g. an unrigged model, or a .glb
            // with no animations at all — Pujari's likely case, 0
            // embedded clips): nothing to drive. The NPC keeps its idle
            // pose + routine bob, i.e. current behaviour.
            enabled = false;
            return;
        }
        // The embedded idle clip is whatever glTFast assigned as
        // anim.clip ("mixamo.com" on Villager_Man / Meera). Never
        // hardcoded: the name is read off the component.
        if (anim.clip != null)
        {
            idleName = anim.clip.name;
            hasIdle = true;
        }
        AddClip("NileshWalk");
        AddClip("NileshRun");
        hasWalk = SetLoop("NileshWalk");
        SetLoop("NileshRun");
        if (!hasWalk)
        {
            // The remapped walk clip is missing from Resources — without
            // it there is nothing to crossfade to. Disable silently; the
            // embedded idle clip keeps playing as today.
            enabled = false;
            return;
        }
        current = hasIdle ? idleName : "";
    }

    private bool SetLoop(string name)
    {
        AnimationState st = anim[name];
        if (st == null) return false;
        st.wrapMode = WrapMode.Loop;
        return true;
    }

    private void AddClip(string name)
    {
        AnimationClip clip = Resources.Load<AnimationClip>("Animations/" + name);
        if (clip != null)
        {
            anim.AddClip(clip, name);
        }
        // Missing clip: silent. Start() disables this component when
        // the walk clip is missing; a missing run clip is tolerated
        // (run is loaded but never selected — see Update).
    }

    void Update()
    {
        if (anim == null) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        // REAL movement — actual XZ position delta per frame, not an
        // intended speed (same Round 8 rule as NileshAnimator: a
        // villager blocked against a wall must idle, not walk in place).
        // Smoothed at the same 8/s rate, instantaneous speed clamped
        // to 10 m/s so a teleport cannot spike the animator.
        Vector3 p = transform.position;
        float speed = new Vector2(p.x - prevPos.x, p.z - prevPos.z).magnitude / dt;
        prevPos = p;
        speed = Mathf.Min(speed, 10f);
        speedSmooth = Mathf.Lerp(speedSmooth, speed, Mathf.Clamp01(dt * 8f));

        // Per the Phase 8 brief only Walk is selected (run is loaded
        // for parity with NileshAnimator but never used): possessed
        // shamble at 3.8 m/s plays Walk at the 1.5x clamp, so the feet
        // will slide somewhat at full shamble — accepted, spec'd
        // behaviour, not a bug in this component.
        string want = (speedSmooth > 0.4f) ? "NileshWalk" : (hasIdle ? idleName : "");
        if (want != current)
        {
            if (want == "")
            {
                // No embedded idle clip to fall back to (Pujari: 0
                // clips) — stop the walk clip instead of playing a
                // walk-in-place. The NPC stands in its bind pose,
                // exactly as it does today without this component.
                anim.Stop();
            }
            else
            {
                anim.CrossFade(want, kBlend);
            }
            current = want;
        }
        // Match the clip's playback speed to the ground speed so the
        // feet don't slide. Walk base speed 1.75 m/s, measured from the
        // committed clip (same value NileshAnimator uses).
        if (current == "NileshWalk")
        {
            AnimationState st = anim["NileshWalk"];
            if (st != null)
            {
                st.speed = Mathf.Clamp(speedSmooth / 1.75f, 0.35f, 1.5f);
            }
        }
    }
}
