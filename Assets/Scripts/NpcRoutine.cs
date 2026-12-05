using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// OVERNIGHT R2 (2026-11-09): day/night routine for villagers.
/// Day: wander between waypoints near home (slow walk, pauses, idle
/// breathing). Night: walk home and stay there until dawn. Movement uses
/// VillagePathfinder for trips (never through walls) with a direct-steer
/// fallback for short hops; facing follows movement, and an idle
/// villager turns to face a nearby player. Includes the PilotNpcIdle
/// breathing so rigged-but-clipless NPCs (Pujari: rigged, 0 clips) still
/// look alive instead of frozen. NOTE: villagers walk without a walk
/// clip (their .glb files carry only an idle clip) — the slow pace +
/// small bob reads as a shuffle; a real walk-cycle remap for NPCs is
/// out of scope for tonight.
///
/// PHONE-VIDEO FIX (2026-11-09, Worker C): Meera stood frozen for the
/// whole 38 s phone video even though this routine ran. Root cause, proven
/// from the .glb bounds + the collider registry: the pathfinder RELOCATES
/// a blocked goal to the nearest free cell (VillagePathfinder.NearestFree)
/// but this script checked arrival against the RAW waypoint. Meera's
/// waypoint (3, 8) sits 0.22 m from House_2's west wall (registered
/// footprint x[3.22, 14.78] z[2.23, 13.77]) — inside the 0.4 m walk
/// radius — so the goal relocated to (2.5, 7.5), 0.71 m from the waypoint,
/// and the "< 0.5 m from waypoint" arrival test NEVER passed: she walked
/// to the wall once, then stood there forever with walking=true, repathing
/// every 3 s. Same defect on (-4, 9) (0.32 m from House_Player's east wall
/// x=-4.32) and Pujari's (3.5, -10) (0.10 m from the Temple's south face).
/// Fix: arrival is now checked against walkGoal — the ACTUAL reachable
/// destination (last path point, or the raw target for direct steer) — plus
/// a watchdog that abandons a trip that makes no progress, so no NPC can
/// freeze forever on an unreachable waypoint again.
/// PHASE 2 (2026-12-04): the waypoint DATA patches this comment used to
/// ask for are APPLIED in VillageBuilder — Villager_Man's spawn moved
/// from (6.5, 10.5) (inside House_2) to (1.5, 10.5) on 2026-11-09,
/// Meera's waypoints are (2, 8) and (-3, 9), Pujari's is (3.5, -8.5).
/// The walkGoal + watchdog fixes above stay as the safety net.
/// PHASE 8 (2026-12-05, Worker B): night possession. Walking villagers
/// (NOT idleOnly — Mukhiya never possesses) stop their day routine at
/// night and become possessed: they sense the player (sight 10 m / 150
/// deg cone + line of sight, hearing a run > 5.0 m/s within 14 m — the
/// monster's thresholds), shamble after him at 3.8 m/s, and deal 15
/// damage on touch (1.5 s cooldown each). Unsensed for 5 s they patrol
/// the chowk; at dawn they walk home first, then resume the day
/// routine. Day behaviour is byte-identical: the possessed branch only
/// replaces the old go-home-at-night branch for walking villagers, and
/// the day wander / pause / watchdog code below is untouched.
/// </summary>
public class NpcRoutine : MonoBehaviour
{
    public Vector3 home;
    public Vector3[] waypoints; // day wander spots (world XZ, y ignored)
    public float walkSpeed = 0.8f;
    public bool idleOnly = false; // elder (Mukhiya): never walks, just breathes + faces the player
    public bool stayHomeAtNight = true;

    private int wpIndex;
    private float pauseT = 2f;
    private bool walking;
    private Vector3 baseScale;
    private readonly List<Vector3> path = new List<Vector3>();
    private int pathIdx;
    private Vector3 pathTarget;
    private float repathT;
    private DayNightCycle cycle;
    private Transform player;
    private float stuckT;
    private Vector3 lastPos;
    // PHONE-VIDEO FIX: the reachable destination of the current trip.
    // VillagePathfinder relocates a blocked goal to the nearest free cell,
    // so the last path point — not the raw waypoint — is what "arrived"
    // must be measured against, or the NPC waits forever 0.5-1 m short.
    private Vector3 walkGoal;
    // PHONE-VIDEO FIX: watchdog — a trip that makes no progress (goal
    // unreachable even after relocation, or the NPC spawned inside a
    // collider) is abandoned instead of freezing the NPC forever.
    private float walkT;
    private const float kMaxTripTime = 12f;

    // PHASE 8 (Worker B): night possession.
    // Test hook (read-only): true while this villager is possessed.
    public bool IsPossessed { get; private set; }
    private float dayWalkSpeed; // day walkSpeed, restored at dawn
    private bool returningHome; // dawn: walk home first, then day routine
    private bool possessionAnnounced; // subtitle fires once per villager
    private float loseSenseT; // seconds since the player was last sensed
    private float damageCooldownT; // per-villager touch-damage cooldown
    private PlayerController cachedPc; // cached for the hearing check
    private int possWpIndex; // chowk-patrol waypoint index
    private const float kPossessedSpeed = 3.8f; // shamble speed (m/s)
    private const float kPossessedSight = 10f; // sight range (m)
    private const float kPossessedHearSpeed = 5.0f; // run speed that is heard
    private const float kPossessedHearRange = 14f; // hearing range (m)
    private const float kPossessedTouch = 1.2f; // touch-damage range (m)
    private const float kDamageCooldown = 1.5f; // touch-damage cooldown (s)
    private const float kLoseSenseDelay = 5f; // unsensed time before patrol
    // Chowk patrol waypoints (world XZ, y ignored) — shambling patrol
    // while possessed and the player has not been sensed for 5 s.
    private static readonly Vector3[] kPossessedPatrol = new Vector3[]
    {
        new Vector3(0f, 0f, 0f), new Vector3(2f, 0f, 4f),
        new Vector3(-2f, 0f, 4f), new Vector3(0f, 0f, 8f),
    };

    void Start()
    {
        baseScale = transform.localScale;
        dayWalkSpeed = walkSpeed; // PHASE 8: restored at dawn
        if (home == Vector3.zero) home = transform.position;
        cycle = Object.FindFirstObjectByType<DayNightCycle>();
        GameObject p = GameObject.Find("Player");
        if (p != null) player = p.transform;
        lastPos = transform.position;
        walkGoal = transform.position;
        // ROUND 6 (aar-paar): I am solid — the player (and other NPCs)
        // must not walk through me. A dynamic circle follows me; the
        // player checks it via CanMoveToDynamic. Radius 0.45 m matches
        // the 0.4 m walk radius the pathfinder uses for me.
        VillageColliders.RegisterDynamic(transform, 0.45f);
        // PHONE-VIDEO FIX: loud spawn check. An NPC whose spawn sits inside
        // a registered blocker can never take a step — no routine fix can
        // move it out. This names it in the CI log instead of leaving a
        // silently frozen NPC in the game.
        // WARNING, not Error: Mukhiya is intentionally static at his
        // haveli (unrigged elder, never meant to move) and his spawn sits
        // inside the haveli collider — an Error here fails EVERY PlayMode
        // test that builds the village (6/8 failed on this one line).
        // (Villager_Man used to trip this — his old home (6.5, 10.5) was
        // inside House_2 — but his spawn moved to (1.5, 10.5) on
        // 2026-11-09; only Mukhiya trips it now, by design.)
        if (!VillageColliders.CanMoveTo(transform.position, 0.4f))
        {
            Debug.LogWarning("[NpcRoutine] " + gameObject.name + " spawned INSIDE a collider at "
                + transform.position + " — it can never move. Move its spawn in VillageBuilder.");
        }
    }

    void Update()
    {
        float dt = Time.deltaTime;
        // ROUND 4: the cycle is created in SetupSystems at FinishBuild
        // — AFTER all NPCs spawn — so the Start() lookup always
        // returned null and NPCs never went home at night (the night
        // branch could never fire). Re-fetch when null.
        if (cycle == null) cycle = Object.FindFirstObjectByType<DayNightCycle>();
        bool night = stayHomeAtNight && cycle != null && cycle.IsNight;

        // Breathing (always — even while standing at home).
        float breathe = 1f + 0.008f * Mathf.Sin(Time.time * 1.57f);
        transform.localScale = new Vector3(baseScale.x, baseScale.y * breathe, baseScale.z);

        if (idleOnly)
        {
            FacePlayerIfNear(dt);
            return;
        }

        // PHASE 8 (Worker B): at night the walking villagers do NOT go
        // home any more — they become possessed (see UpdatePossessed).
        // idleOnly villagers (Mukhiya) returned above and never reach
        // this branch, exactly as before.
        if (night)
        {
            UpdatePossessed(dt);
            return;
        }

        // PHASE 8 (Worker B): dawn — possession ends, day speed is
        // restored, and the villager walks home FIRST before resuming
        // the day waypoints.
        if (IsPossessed)
        {
            IsPossessed = false;
            walkSpeed = dayWalkSpeed;
            returningHome = true;
            walking = false;
            walkT = 0f;
            path.Clear();
            pathIdx = 0;
            repathT = 0f;
            walkGoal = home;
        }
        if (returningHome)
        {
            // Same arrival + watchdog rules as the old go-home branch
            // (arrival against walkGoal, not raw home).
            WalkTo(home, dt);
            if (Vector3.Distance(Flat(transform.position), Flat(walkGoal)) < 0.6f)
            {
                returningHome = false;
                walking = false;
                walkT = 0f;
                pauseT = Random.Range(2f, 5f);
                FacePlayerIfNear(dt);
            }
            else
            {
                walking = true;
                walkT += dt;
                if (walkT > kMaxTripTime)
                {
                    Debug.LogWarning("[NpcRoutine] " + gameObject.name
                        + " could not reach home " + home + " in "
                        + kMaxTripTime + "s after dawn — resuming day routine from "
                        + transform.position + ".");
                    returningHome = false;
                    walking = false;
                    walkT = 0f;
                    pauseT = Random.Range(2f, 4f);
                }
            }
            return;
        }

        if (walking)
        {
            WalkTo(pathTarget, dt);
            // PHONE-VIDEO FIX: arrive against walkGoal (the reachable
            // destination), not the raw waypoint — the pathfinder may have
            // relocated the goal up to ~1 m, and the old test never passed.
            if (Vector3.Distance(Flat(transform.position), Flat(walkGoal)) < 0.5f)
            {
                walking = false;
                pauseT = Random.Range(2f, 5f);
            }
            else
            {
                // PHONE-VIDEO FIX: watchdog — a trip that makes no progress
                // (entombed spawn, sealed goal) is abandoned and the
                // waypoint skipped, instead of freezing the NPC forever.
                walkT += dt;
                if (walkT > kMaxTripTime)
                {
                    Debug.LogWarning("[NpcRoutine] " + gameObject.name
                        + " abandoned trip to " + pathTarget + " after "
                        + kMaxTripTime + "s without arriving (from "
                        + transform.position + ") — waypoint skipped.");
                    walking = false;
                    pauseT = Random.Range(2f, 4f);
                    walkT = 0f;
                    if (waypoints != null && waypoints.Length > 0)
                        wpIndex = (wpIndex + 1) % waypoints.Length;
                }
            }
            return;
        }

        pauseT -= dt;
        FacePlayerIfNear(dt);
        if (pauseT > 0f || waypoints == null || waypoints.Length == 0) return;
        wpIndex = (wpIndex + 1) % waypoints.Length;
        pathTarget = waypoints[wpIndex];
        path.Clear();
        pathIdx = 0;
        repathT = 0f;
        walkGoal = pathTarget;
        walkT = 0f;
        walking = true;
    }

    // PHASE 8 (Worker B): possessed night behaviour. The first call of
    // the night flips the villager into possession (shamble speed
    // applied, day speed saved in Start) and fires the one-time
    // subtitle. Sensed -> shamble at the player (A* WalkTo, same as
    // day) and deal 15 touch damage inside 1.2 m (1.5 s cooldown).
    // Unsensed for 5 s -> shamble a patrol around the chowk. Dawn is
    // handled by Update (possession ends, walk home first).
    // "NEVER ENTER THE PLAYER HOUSE": WalkTo uses A* + VillageColliders
    // and the CLOSED door is a registered blocker — but DoorController
    // unregisters that block while the door is OPEN, and the doorway
    // (z 7.05-8.15 in the east wall) is then a real A* opening, so the
    // door alone does NOT guarantee it. The hard guarantee is the
    // IsInsidePlayerHouse guard on the chase below: a player inside the
    // house is never chased, in any door state. (Verified by reading
    // DoorController.cs + RegisterHouseDoorGap, not by a playtest.)
    private void UpdatePossessed(float dt)
    {
        if (!IsPossessed)
        {
            IsPossessed = true;
            walkSpeed = kPossessedSpeed;
            walking = false;
            pauseT = 0f;
            loseSenseT = 0f;
            possWpIndex = 0;
            path.Clear();
            pathIdx = 0;
            repathT = 0f;
            if (!possessionAnnounced)
            {
                possessionAnnounced = true;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle(
                        gameObject.name + " ki aankhein... kuch theek nahi hai...", 4f);
                }
            }
        }
        if (damageCooldownT > 0f) damageCooldownT -= dt;

        // PHASE 8 (Worker B): chase ONLY while the player is outside
        // the house. A player inside is never chased — this is the hard
        // "never enter the house" guarantee (see the comment above):
        // the closed-door block alone does not hold when the door is
        // open, so the chase itself stops at the threshold. A sensed
        // player who steps inside is treated as lost (loseSenseT grows
        // below, patrol resumes after 5 s).
        if (CanSensePlayer() && !GameManager.IsInsidePlayerHouse(player.position))
        {
            loseSenseT = 0f;
            walking = true;
            WalkTo(player.position, dt);
            if (Vector3.Distance(Flat(transform.position), Flat(player.position)) < kPossessedTouch
                && damageCooldownT <= 0f)
            {
                damageCooldownT = kDamageCooldown;
                // HealthSystem is Worker A's file (Phase 8); null-guarded
                // so this file still runs without it.
                if (GameManager.Instance != null && GameManager.Instance.health != null)
                {
                    GameManager.Instance.health.TakeDamage(15, gameObject.name);
                }
            }
            return;
        }

        loseSenseT += dt;
        if (loseSenseT < kLoseSenseDelay)
        {
            // Lost him a moment ago — hold position, still possessed.
            walking = false;
            FacePlayerIfNear(dt);
            return;
        }

        // Shambling patrol around the chowk (same trip rules as day:
        // arrival against walkGoal, watchdog abandons a stuck trip).
        if (walking)
        {
            WalkTo(pathTarget, dt);
            if (Vector3.Distance(Flat(transform.position), Flat(walkGoal)) < 0.5f)
            {
                walking = false;
                pauseT = Random.Range(0.5f, 1.5f);
            }
            else
            {
                walkT += dt;
                if (walkT > kMaxTripTime)
                {
                    walking = false;
                    pauseT = Random.Range(0.5f, 1.5f);
                    walkT = 0f;
                    possWpIndex = (possWpIndex + 1) % kPossessedPatrol.Length;
                }
            }
            return;
        }
        pauseT -= dt;
        FacePlayerIfNear(dt);
        if (pauseT > 0f) return;
        possWpIndex = (possWpIndex + 1) % kPossessedPatrol.Length;
        pathTarget = kPossessedPatrol[possWpIndex];
        path.Clear();
        pathIdx = 0;
        repathT = 0f;
        walkGoal = pathTarget;
        walkT = 0f;
        walking = true;
    }

    // PHASE 8 (Worker B): the monster's senses, retuned for a villager
    // (MonsterKnock.CanSensePlayer). Sight is 10 m (monster: 20 m) in
    // a 150-degree cone (half-angle 75 deg) with a clear line of sight;
    // hearing is a run (> 5.0 m/s — Jog at 4.5 stays quiet) within
    // 14 m. No proximity sense: unlike the monster, a possessed
    // villager does not feel a silent player at arm's length — he must
    // see or hear him. (Deliberate, per the Phase 8 brief.)
    private bool CanSensePlayer()
    {
        if (player == null) return false;
        Vector3 toPlayer = Flat(player.position) - Flat(transform.position);
        float dist = toPlayer.magnitude;
        if (cachedPc == null) cachedPc = player.GetComponent<PlayerController>();
        if (cachedPc != null && cachedPc.CurrentSpeed > kPossessedHearSpeed
            && dist < kPossessedHearRange) return true;
        if (dist < kPossessedSight)
        {
            float angle = Vector3.Angle(transform.forward, toPlayer);
            if (angle < 75f && VillagePathfinder.HasLineOfSight(
                    transform.position + Vector3.up * 2f,
                    player.position + Vector3.up * 1.2f, 0.45f))
            {
                return true;
            }
        }
        return false;
    }

    // ROUND 6 (aar-paar): unregister my dynamic blocker when I go away
    // (scene reload / destroy) so no stale entry blocks the player.
    void OnDestroy()
    {
        VillageColliders.UnregisterDynamic(transform);
    }

    private void WalkTo(Vector3 target, float dt)
    {
        repathT -= dt;
        if (path.Count == 0 || Vector3.Distance(Flat(pathTarget), Flat(target)) > 1.5f || repathT <= 0f)
        {
            repathT = 3f;
            pathTarget = target;
            pathIdx = 0;
            if (!VillagePathfinder.FindPath(transform.position, target, 0.4f, path))
            {
                // No path (should not happen for open wander spots) —
                // direct steer with collision slide instead.
                path.Clear();
                // PHONE-VIDEO FIX: the fallback steers at the raw target,
                // so that IS the arrival goal.
                walkGoal = target;
                DirectSteer(target, dt);
                return;
            }
            // PHONE-VIDEO FIX: the pathfinder may have relocated a blocked
            // goal to the nearest free cell — the LAST path point is the
            // real destination. Arriving there counts as arriving.
            if (path.Count > 0) walkGoal = path[path.Count - 1];
        }
        Vector3 dest = path[Mathf.Min(pathIdx, path.Count - 1)];
        while (pathIdx < path.Count - 1 && Vector3.Distance(Flat(transform.position), Flat(path[pathIdx])) < 0.35f)
        {
            pathIdx++;
            dest = path[Mathf.Min(pathIdx, path.Count - 1)];
        }
        StepToward(dest, dt);
    }

    private void DirectSteer(Vector3 target, float dt)
    {
        Vector3 step = (Flat(target) - Flat(transform.position)).normalized * walkSpeed * dt;
        Vector3 p = transform.position;
        TryMove(ref p, step);
        transform.position = p;
        FaceDir(Flat(target) - Flat(transform.position), dt);
        Bob();
    }

    private void StepToward(Vector3 dest, float dt)
    {
        Vector3 from = Flat(transform.position);
        Vector3 to = Flat(dest);
        Vector3 dir = to - from;
        if (dir.sqrMagnitude < 0.0004f) return;
        Vector3 step = dir.normalized * walkSpeed * dt;
        Vector3 p = transform.position;
        TryMove(ref p, step);
        // Stuck (wall in the way and the path says otherwise)? Give up
        // this trip and pick a new waypoint next pause.
        if (Vector3.Distance(Flat(p), Flat(lastPos)) < 0.001f && step.sqrMagnitude > 0.0001f)
        {
            stuckT += dt;
            if (stuckT > 1.5f)
            {
                walking = false;
                pauseT = Random.Range(2f, 4f);
                stuckT = 0f;
                return;
            }
        }
        else stuckT = 0f;
        lastPos = Flat(p);
        transform.position = p;
        FaceDir(dir, dt);
        Bob();
    }

    private void Bob()
    {
        Vector3 p = transform.position;
        p.y = Mathf.Abs(Mathf.Sin(Time.time * 5f)) * 0.02f;
        transform.position = p;
    }

    // Same axis-separated slide as PlayerController — but dynamic:
    // other NPCs, animals and the monster block me too (ignore = my
    // own transform, so I never block myself).
    private void TryMove(ref Vector3 p, Vector3 step)
    {
        Vector3 full = new Vector3(p.x + step.x, p.y, p.z + step.z);
        if (VillageColliders.CanMoveToDynamic(full, 0.4f, transform)) { p = full; return; }
        Vector3 onlyX = new Vector3(p.x + step.x, p.y, p.z);
        if (VillageColliders.CanMoveToDynamic(onlyX, 0.4f, transform)) { p = onlyX; return; }
        Vector3 onlyZ = new Vector3(p.x, p.y, p.z + step.z);
        if (VillageColliders.CanMoveToDynamic(onlyZ, 0.4f, transform)) { p = onlyZ; }
    }

    private void FaceDir(Vector3 dir, float dt)
    {
        if (dir.sqrMagnitude < 0.001f) return;
        float targetYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        float curYaw = transform.eulerAngles.y;
        transform.rotation = Quaternion.Euler(0f, Mathf.MoveTowardsAngle(curYaw, targetYaw, 360f * dt), 0f);
    }

    private void FacePlayerIfNear(float dt)
    {
        if (player == null) return;
        Vector3 toPlayer = Flat(player.position) - Flat(transform.position);
        if (toPlayer.sqrMagnitude < 3.5f * 3.5f) FaceDir(toPlayer, dt);
    }

    private static Vector3 Flat(Vector3 v) { return new Vector3(v.x, 0f, v.z); }
}
