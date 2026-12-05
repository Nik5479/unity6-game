using UnityEngine;

/// <summary>
/// Night monster sequence (Phase 1, GDD Chapter 2: first night).
/// At nightfall the monster walks out of the jungle to Nilesh's door,
/// knocks three times and calls in a mimicked familiar voice
/// (on-screen subtitles — no voice audio files in Phase 1).
/// - Door LOCKED: monster gives up, walks away, dawn = survived.
/// - Door open / unlocked: monster forces it open and enters = game over.
/// - Player outside the house while the monster is out: it chases.
/// OVERNIGHT R3c — LAIR MOVED: the monster used to appear at (-2,-19),
/// the jungle edge south of the Temple. That spot is INSIDE the Temple's
/// FullBounds collider, and the south is sealed by overlapping building
/// footprints (School / House_3 / Temple / House_6) — the R2+R3b CI tests
/// proved NO walkable path exists from (-2,-19) to the door even on a
/// 0.5 m A* grid, so the monster could only ever reach the door by
/// clipping through walls. The lair is now (-3.5,-10.5), the open temple
/// approach north of the seal: still south, still dark, and the walk to
/// the door runs down the open lane where the player can see it coming.
/// (The seal itself is a layout defect for a future pass — see
/// VillagePathfinder.LogMap — not something a spawn point should hide.)
///
/// PHASE 8 (Worker A) — monster is a real threat, not an instant kill:
/// - Chase speed 6.8 m/s (faster than the player's 6.5 m/s run).
/// - A catch is an ATTACK, not GameOver: 34 damage, 1.2 s cooldown,
///   0.8 s post-hit pause, roar + "atack" clip + camera shake.
///   3 hits = death (via HealthSystem, which calls GameOver once).
/// - After the knock resolves the monster PATROLS (stage 6) the night
///   instead of vanishing: lair -> chowk -> north lane -> temple
///   approach -> lair at 1.6 m/s, hunting whenever it senses the
///   player outside the house. At dawn OnDawn() returns it to the
///   lair and vanishes it (Worker B wires knock.OnDawn() into the
///   VillageBuilder OnDawn delegate — this file never touches
///   DayNightCycle or VillageBuilder).
/// - Lose-sight: if the player is OUTSIDE, the monster SEARCHES the
///   last-seen position (stage 7: walk there, scan 3 s), then resumes
///   patrol. If the player is INSIDE, it returns to the door (stage 2,
///   the old behaviour).
/// - Hiding: sight range 20 m normally, 8 m crouched, 4 m crouched +
///   torch off + stationary (moved &lt; 0.1 m in the last 2 s).
///   Hearing (run &gt; 5.0 m/s within 14 m) and proximity (&lt; 2.5 m)
///   are unchanged.
/// - The knock itself (stages 1-&gt;2-&gt;3-&gt;4-&gt;5, subtitles, sounds,
///   timings) is byte-identical to HEAD for a player who stays inside.
/// </summary>
public class MonsterKnock : MonoBehaviour
{
    // The monster's lair (spawn + retreat point). See the class comment.
    public static readonly Vector3 kLair = new Vector3(-3.5f, 0f, -10.5f);
    public Transform monster;
    public DoorController door;
    public Transform doorFront;
    public Transform player;
    public CameraFollow camFollow;
    public Vector3 playerHouseCenter = new Vector3(-9f, 0f, 6f);
    // PHASE 8: wired by VillageBuilder.SetupSystems (Worker B). Both
    // have a GameManager fallback so a missed wire never null-refs:
    // health falls back to player.GetComponent<HealthSystem>(), torch
    // falls back to GameManager.Instance.torch.
    public HealthSystem health;
    public TorchController torch;

    public bool MonsterOutside { get; private set; }

    // PHASE 8 test hooks (Worker C).
    public int CurrentStage { get { return stage; } }
    public bool IsChasing { get { return chaseMode; } }
    public bool IsPatrolling { get { return stage == 6; } }

    private int stage; // 0 idle, 1 wait, 2 walk to door, 3 knocking/chase, 4 resolve, 5 leave, 6 patrol, 7 search
    private float t;
    private int knocksDone;
    private float nextKnockAt;
    private bool chaseMode;
    // SMOOTHNESS (2026-11-27): cached PlayerController — CanSensePlayer
    // used to GetComponent it on every call (up to twice a frame).
    private PlayerController cachedPlayerController;

    // OVERNIGHT R2: A* path following (VillagePathfinder) + senses.
    // The old WalkToward was straight-line MoveTowards — the monster
    // walked through walls, houses and trees (audit 4.6b / 6.5).
    private System.Collections.Generic.List<Vector3> path =
        new System.Collections.Generic.List<Vector3>();
    private int pathIdx;
    private Vector3 pathTarget;
    private float repathT;
    private float loseSightT;

    // PHASE 8 — attack tuning. Chase 6.8 m/s beats the player's 6.5 m/s
    // run, so a caught player cannot simply outrun the monster; the
    // 0.8 s post-hit pause is the escape window. 34 x 3 = 102 >= 100 HP.
    private const float kChaseSpeed = 6.8f;
    private const float kCatchRadius = 1.6f;
    private const float kAttackDamage = 34f;
    private const float kAttackCooldown = 1.2f;
    private const float kAttackPause = 0.8f;
    private float attackCooldownT;
    private float attackPauseT;

    // PHASE 8 — patrol waypoints (stage 6): lair -> chowk (0,0) ->
    // north lane (0,10) -> temple approach (-3.5,-8) -> lair, looped.
    // The monster enters stage 6 AT the lair (stage 5 ends there), so
    // patrolIdx starts at 1 (chowk).
    private static readonly Vector3[] kPatrolWaypoints = new Vector3[]
    {
        kLair,
        new Vector3(0f, 0f, 0f),
        new Vector3(0f, 0f, 10f),
        new Vector3(-3.5f, 0f, -8f),
    };
    private const float kPatrolSpeed = 1.6f;
    private int patrolIdx = 1;

    // PHASE 8 — search (stage 7): last-seen position, then a 3 s scan.
    private Vector3 lastSeenPos;
    private float searchT;
    private bool searchScanning;

    // PHASE 8 — hiding: "stationary" = moved < 0.1 m in the last 2 s.
    // Measured as displacement over a rolling 2 s window (anchor
    // position re-taken every 2 s), not per-frame jitter.
    private Vector3 stillAnchorPos;
    private float stillAnchorT;
    private bool playerStill;

    private static readonly string[] kKnockLines = new string[]
    {
        "Awaaz: Nilesh... beta... darwaza kholo... main hoon...",
        "Awaaz: Nilesh, bahar aao... tumhari maa bula rahi hai...",
        "Awaaz: KHOLO! Main andar aa raha hoon..."
    };

    private bool PlayerOutsideHouse()
    {
        return player != null && !GameManager.IsInsidePlayerHouse(player.position);
    }

    // ROUND 6 (aar-paar): the monster blocks the player while it is out
    // (visible). It starts HIDDEN (inactive) — an inactive monster must
    // NOT block the lair, or the player would bump into an invisible
    // wall during the day. Synced every frame from activeSelf.
    private bool blockerRegistered;
    private void SyncMonsterBlocker()
    {
        if (monster == null) return;
        bool active = monster.gameObject.activeSelf;
        if (active && !blockerRegistered)
        {
            VillageColliders.RegisterDynamic(monster, 0.55f);
            blockerRegistered = true;
        }
        else if (!active && blockerRegistered)
        {
            VillageColliders.UnregisterDynamic(monster);
            blockerRegistered = false;
        }
    }

    void OnDestroy()
    {
        if (blockerRegistered) VillageColliders.UnregisterDynamic(monster);
    }

    public void BeginNight()
    {
        if (monster == null || door == null) return;
        stage = 1;
        t = 0f;
        knocksDone = 0;
        chaseMode = false;
        attackCooldownT = 0f;
        attackPauseT = 0f;
        loseSightT = 0f;
        patrolIdx = 1;
        searchT = 0f;
        searchScanning = false;
        lastSeenPos = kLair;
        stillAnchorT = 0f;
        playerStill = false;
        if (GameManager.Instance != null)
        {
            GameManager.Instance.ShowSubtitle("Raat ho gayi... darwaza LOCK karo!", 3.5f);
            GameManager.Instance.SetObjective("Raat: Ghar ke andar raho. Darwaza LOCK rakho!");
        }
    }

    // PHASE 8 — dawn: the monster returns to the lair and vanishes
    // (stage 0, inactive). Called from the VillageBuilder OnDawn
    // delegate (Worker B adds knock.OnDawn() there, before
    // gm.Survived()). Teleport, not a walk: at dawn the player is
    // inside the house (survived) or the game is already over, so a
    // slow walk-back would play out over the end screen.
    public void OnDawn()
    {
        stage = 0;
        chaseMode = false;
        attackCooldownT = 0f;
        attackPauseT = 0f;
        loseSightT = 0f;
        searchScanning = false;
        MonsterOutside = false;
        if (monster != null)
        {
            monster.position = new Vector3(kLair.x, monster.position.y, kLair.z);
            monster.gameObject.SetActive(false);
        }
    }

    // PHASE 3 (2026-12-04) — HELLDEMON DEFERRAL. The real demon loads at
    // night, after the capsule fallback has been the monster all day.
    // Swap the live monster Transform to the loaded demon, keeping the
    // dynamic blocker in sync: the capsule's blocker is unregistered
    // (SyncMonsterBlocker re-registers the demon on the next Update if it
    // is visible). If the capsule is already out walking to the door, the
    // demon takes its exact position/rotation so the knock continues
    // from the same spot instead of teleporting back to the lair. The
    // caller destroys the old GameObject after this returns.
    public void SwapMonster(Transform replacement)
    {
        if (replacement == null || monster == replacement) return;
        Transform old = monster;
        bool wasActive = old != null && old.gameObject.activeSelf;
        Vector3 pos = (old != null) ? old.position : kLair;
        Quaternion rot = (old != null) ? old.rotation : Quaternion.identity;
        if (blockerRegistered && old != null)
        {
            VillageColliders.UnregisterDynamic(old);
            blockerRegistered = false;
        }
        if (old != null) old.gameObject.SetActive(false);
        monster = replacement;
        monster.position = pos;
        monster.rotation = rot;
        monster.gameObject.SetActive(wasActive);
        Debug.Log("[Monster] Swapped to " + replacement.name + " (wasActive=" + wasActive + ")");
    }

    void Update()
    {
        // ROUND 6: keep my dynamic blocker in sync with visibility
        // (hidden monster = no blocker) even while idle at stage 0.
        SyncMonsterBlocker();
        if (stage == 0 || monster == null) return;
        // PHASE 8: once the game is over (death by attack, door forced,
        // dawn-outside) the monster freezes — it must not keep chasing
        // or patrolling over the end screen.
        if (GameManager.Instance != null && GameManager.Instance.IsOver) return;
        t += Time.deltaTime;

        // Fix-push P2-18a: the monster hunts from night start, not only at
        // knock stage 3 — a player outside the house at night is chased
        // while it is still waiting (stage 1) or walking to the door (2).
        // OVERNIGHT R2: ...but only when it can SENSE the player (see /
        // hear / very close — CanSensePlayer). The old rule chased any
        // outside player instantly, even 25 m away behind a house. An
        // unsensed player is left alone: the monster walks to the door
        // and knocks, as the story demands.
        if ((stage == 1 || stage == 2) && PlayerOutsideHouse() && CanSensePlayer())
        {
            if (stage == 1)
            {
                monster.gameObject.SetActive(true);
                monster.position = kLair;
            }
            chaseMode = true;
            MonsterOutside = true;
            stage = 3;
            t = 0f;
            knocksDone = 0;
            nextKnockAt = 1.2f;
            // PHASE 9: the chase STARTS here (stage 1/2 -> 3) — one
            // low roar cue at the monster's position. This is the ONLY
            // PlayMonsterApproach call site: patrol (stage 6) and search
            // (stage 7) re-entries into stage 3, and the mid-knock
            // chaseMode flip inside stage 3, deliberately get no call.
            AudioManager.PlayMonsterApproach(monster.position);
            // FIXUP 1 (SearchAfterLosingPlayer): seed lastSeenPos here so
            // the stage 3 chase never steers at a stale value (kLair) on
            // its first unsensed frame — the stage 6 -> 3 entry already
            // does this; the stage 1/2 -> 3 entry did not.
            lastSeenPos = player.position;
            if (GameManager.Instance != null)
            {
                GameManager.Instance.ShowSubtitle("Wo tumhe dekh raha hai... bhaago!", 3f);
            }
        }

        if (stage == 1)
        {
            // Wait in the dark, then appear at the jungle edge.
            if (t > 6f)
            {
                monster.gameObject.SetActive(true);
                monster.position = kLair;
                stage = 2;
                t = 0f;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("...jungle se kuch aa raha hai...", 3f);
                }
            }
        }
        else if (stage == 2)
        {
            // Walk to the door front.
            Vector3 target = doorFront.position;
            WalkToward(target, 1.6f);
            if (Vector3.Distance(Flat(monster.position), Flat(target)) < 0.4f)
            {
                stage = 3;
                t = 0f;
                knocksDone = 0;
                nextKnockAt = 1.2f;
                MonsterOutside = true;
            }
        }
        else if (stage == 3)
        {
            // SMOOTHNESS (2026-11-27): sense ONCE per frame. CanSensePlayer
            // runs a grid line-of-sight walk (up to ~50 CanMoveTo probes
            // at 20 m); the old code called it twice a frame here (entry
            // check + lose-sight check) with identical inputs, since
            // nothing moves between the two calls. Same result, half the
            // probes.
            bool sensed = CanSensePlayer();
            // If the player left the house, the monster chases instead —
            // OVERNIGHT R2: only when it can sense the player (see/hear).
            // A player standing silently far away in the dark is NOT
            // chased mid-knock; the knocks continue.
            if (PlayerOutsideHouse() && sensed)
            {
                chaseMode = true;
            }
            if (chaseMode)
            {
                // Fix-push P2-18a: stop chasing a player who got back
                // inside and locked the door — the monster gives up.
                if (door != null && door.IsLocked && !PlayerOutsideHouse())
                {
                    chaseMode = false;
                    MonsterOutside = false;
                    stage = 5;
                    t = 0f;
                    if (GameManager.Instance != null)
                    {
                        GameManager.Instance.ShowSubtitle("Awaaz: ...main phir aaunga, Nilesh...", 3f);
                    }
                    return;
                }
                // OVERNIGHT R2: lose the trail — if it can neither see
                // nor hear the player for 4 s and the player is far, it
                // gives up the chase.
                // PHASE 8: the give-up splits — an OUTSIDE player is
                // searched for at the last-seen spot (stage 7), then the
                // monster resumes patrol (stage 6). Only an INSIDE
                // player sends it back to the door (stage 2, old
                // behaviour). The inside branch keeps the old subtitle
                // and timing exactly.
                if (sensed)
                {
                    loseSightT = 0f;
                    lastSeenPos = player.position;
                }
                else
                {
                    loseSightT += Time.deltaTime;
                    if (loseSightT > 4f && Vector3.Distance(Flat(monster.position), Flat(player.position)) > 15f)
                    {
                        chaseMode = false;
                        loseSightT = 0f;
                        t = 0f;
                        if (!PlayerOutsideHouse())
                        {
                            stage = 2;
                            if (GameManager.Instance != null)
                            {
                                GameManager.Instance.ShowSubtitle("...wo tumhe kho baitha. Darwaza band rakho!", 3f);
                            }
                        }
                        else
                        {
                            stage = 7;
                            searchT = 0f;
                            searchScanning = false;
                        }
                        return;
                    }
                }
                // PHASE 8 — post-hit pause: for 0.8 s after an attack the
                // monster does not move (the player's escape window).
                // When the pause ends the walk loop is restored — the
                // attack clip replaced it (see DoAttack).
                if (attackPauseT > 0f)
                {
                    attackPauseT -= Time.deltaTime;
                    if (attackPauseT <= 0f)
                    {
                        attackPauseT = 0f;
                        GltfModelLoader.PlayEmbeddedAnimation(monster.gameObject, "WALKING");
                    }
                    return;
                }
                if (attackCooldownT > 0f) attackCooldownT -= Time.deltaTime;
                // FIXUP 1 (SearchAfterLosingPlayer — root cause): while
                // UNSENSED, walk to the LAST-SEEN position, not the
                // player's live position. The old code steered at
                // player.position every frame, so the monster magically
                // knew where the player was without sensing him: it
                // closed the 30 m gap at 6.8 m/s, re-sensed inside
                // crouch range, reset the 4 s lose-timer, and stage 3
                // never exited (CI: stage -> 3 at 0.7 s sim, never left
                // it, then a catch at the hiding spot). Sensed -> live
                // position (unchanged); unsensed -> lastSeenPos, so the
                // lose timer fires and stage 7 (search) -> 6 (patrol)
                // follows, as designed.
                Vector3 chaseTarget = sensed ? player.position : lastSeenPos;
                WalkToward(chaseTarget, kChaseSpeed);
                if (Vector3.Distance(Flat(monster.position), Flat(player.position)) < kCatchRadius)
                {
                    // PHASE 8: a catch is an ATTACK, not instant GameOver.
                    if (attackCooldownT <= 0f)
                    {
                        DoAttack();
                    }
                }
                return;
            }

            // Knock rounds.
            if (knocksDone < 3 && t >= nextKnockAt)
            {
                Knock(knocksDone);
                knocksDone++;
                nextKnockAt = t + 3.2f;
            }
            else if (knocksDone >= 3 && t >= nextKnockAt + 2.5f)
            {
                stage = 4;
                t = 0f;
            }
        }
        else if (stage == 4)
        {
            // Resolve: locked door = safe; anything else = it gets in.
            if (door.IsLocked)
            {
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("Awaaz: ...main phir aaunga, Nilesh...", 3f);
                }
                stage = 5;
                t = 0f;
                MonsterOutside = false;
            }
            else
            {
                AudioManager.PlayDoorCreak(door.transform.position);
                door.ForceOpen();
                if (camFollow != null)
                {
                    camFollow.AddShake(1.5f);
                }
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.GameOver("Darwaza khula tha... wo andar aa gaya.");
                    // AUDIT FIX 2026-11-08: sting removed here — it now
                    // plays inside GameManager.GameOver() for all deaths.
                }
                stage = 0;
                MonsterOutside = false;
            }
        }
        else if (stage == 5)
        {
            // Walk back into the dark jungle.
            // PHASE 8: it no longer vanishes at the lair — it starts
            // PATROLLING (stage 6) for the rest of the night.
            Vector3 target = kLair;
            WalkToward(target, 1.8f);
            if (Vector3.Distance(Flat(monster.position), Flat(target)) < 0.6f)
            {
                patrolIdx = 1;
                MonsterOutside = true;
                stage = 6;
                t = 0f;
            }
        }
        else if (stage == 6)
        {
            // PHASE 8 — patrol: lair -> chowk -> north lane -> temple
            // approach -> lair, looped, at 1.6 m/s. Hunting whenever it
            // senses the player — but ONLY outside the house: a player
            // inside must never be chased through a wall.
            if (PlayerOutsideHouse() && CanSensePlayer())
            {
                chaseMode = true;
                MonsterOutside = true;
                stage = 3;
                t = 0f;
                knocksDone = 0;
                nextKnockAt = 1.2f;
                lastSeenPos = player.position;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("Wo tumhe dekh raha hai... bhaago!", 3f);
                }
                return;
            }
            Vector3 target = kPatrolWaypoints[patrolIdx];
            WalkToward(target, kPatrolSpeed);
            if (Vector3.Distance(Flat(monster.position), Flat(target)) < 0.5f)
            {
                patrolIdx = (patrolIdx + 1) % kPatrolWaypoints.Length;
            }
        }
        else if (stage == 7)
        {
            // PHASE 8 — search the last-seen position: walk there, then
            // scan (rotate slowly) for 3 s, then resume patrol (stage 6).
            // Re-sensing the player outside restarts the chase.
            if (PlayerOutsideHouse() && CanSensePlayer())
            {
                chaseMode = true;
                MonsterOutside = true;
                stage = 3;
                t = 0f;
                knocksDone = 0;
                nextKnockAt = 1.2f;
                loseSightT = 0f;
                lastSeenPos = player.position;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("Wo tumhe dekh raha hai... bhaago!", 3f);
                }
                return;
            }
            if (!searchScanning)
            {
                WalkToward(lastSeenPos, kPatrolSpeed);
                if (Vector3.Distance(Flat(monster.position), Flat(lastSeenPos)) < 0.5f)
                {
                    searchScanning = true;
                    searchT = 0f;
                }
            }
            else
            {
                searchT += Time.deltaTime;
                monster.rotation = Quaternion.Euler(0f,
                    monster.rotation.eulerAngles.y + 30f * Time.deltaTime, 0f);
                if (searchT >= 3f)
                {
                    searchScanning = false;
                    stage = 6;
                    t = 0f;
                }
            }
        }
    }

    // PHASE 8 — one attack: "atack" clip (HellDemon clip is spelled
    // Armature|atack — PlayEmbeddedAnimation is a case-insensitive
    // contains-match and falls back safely to the current clip), 3D
    // roar at the monster, camera shake, 34 damage. 3 hits kill via
    // HealthSystem (GameOver once). Cooldown 1.2 s, post-hit pause 0.8 s
    // (monster frozen — see the stage 3 chase branch, which restores
    // the WALKING clip when the pause ends).
    private void DoAttack()
    {
        GltfModelLoader.PlayEmbeddedAnimation(monster.gameObject, "atack");
        AudioManager.PlayMonsterRoar(monster.position);
        if (camFollow != null)
        {
            camFollow.AddShake(1.2f);
        }
        HealthSystem hs = health;
        if (hs == null && player != null)
        {
            hs = player.GetComponent<HealthSystem>();
        }
        if (hs != null)
        {
            hs.TakeDamage(kAttackDamage, "monster");
        }
        else if (GameManager.Instance != null)
        {
            // No HealthSystem wired (and none on the player): fall back
            // to the old instant GameOver so a catch is never harmless.
            GameManager.Instance.GameOver("Usne tumhe pakad liya...");
            stage = 0;
            MonsterOutside = false;
        }
        attackCooldownT = kAttackCooldown;
        attackPauseT = kAttackPause;
    }

    private void Knock(int index)
    {
        // PHASE 9: the whisper plays AT the door (same position as the
        // knock), not at the camera — the mimicked voice comes from the
        // door. Still a safe no-op until whisper_1/2/3.ogg exist.
        Vector3 doorPos = door != null ? door.transform.position : transform.position;
        AudioManager.PlayKnock(doorPos);
        AudioManager.PlayWhisperLine(index, doorPos);
        if (door != null)
        {
            door.Shake(0.8f);
        }
        if (camFollow != null)
        {
            camFollow.AddShake(0.7f);
        }
        if (GameManager.Instance != null)
        {
            GameManager.Instance.ShowSubtitle(kKnockLines[index], 3f);
        }
    }

    // OVERNIGHT R2: the monster's senses (audit 6.3 — chase used to
    // trigger on player-outside-at-night alone, with no vision or
    // hearing). Three ways to be noticed:
    //  - PROXIMITY (< 2.5 m): it feels you, even in the dark.
    //  - HEARING: running footsteps (player speed > 4.5 m/s) within 14 m.
    //    ROUND 6: was > 3.0 m/s, but Jog is now 3.5 m/s — jogging must
    //    stay quiet; only a full Run (6.5 m/s) is loud enough to hear.
    //  - SIGHT: within range, inside a ~150-degree forward cone, with a
    //    clear line of sight (walls and houses block it — the same
    //    CanMoveTo walkability the pathfinder uses).
    // PHASE 8 — hiding: sight range shrinks when the player crouches
    // (20 -> 8 m), and to 4 m when crouched AND torch off AND
    // stationary (moved < 0.1 m in the last 2 s). Hearing and
    // proximity are unchanged.
    private bool CanSensePlayer()
    {
        if (player == null || monster == null) return false;
        // PHASE 8: rolling 2 s still-window (anchor re-taken every 2 s).
        if (stillAnchorT <= 0f)
        {
            stillAnchorPos = player.position;
            stillAnchorT = Time.time;
            playerStill = false;
        }
        else if (Time.time - stillAnchorT >= 2f)
        {
            playerStill = Vector3.Distance(Flat(player.position), Flat(stillAnchorPos)) < 0.1f;
            stillAnchorPos = player.position;
            stillAnchorT = Time.time;
        }
        Vector3 toPlayer = Flat(player.position) - Flat(monster.position);
        float dist = toPlayer.magnitude;
        if (dist < 2.5f) return true;
        // Cached (player is known non-null here — early return above).
        if (cachedPlayerController == null)
            cachedPlayerController = player.GetComponent<PlayerController>();
        PlayerController pc = cachedPlayerController;
        // BHOOT GAON (Round 6): Jog is now 4.5 m/s, so the hearing
        // threshold rises 4.5 -> 5.0 — Jog stays quiet, only a full
        // Run (6.5) is loud enough for the monster to hear.
        if (pc != null && pc.CurrentSpeed > 5.0f && dist < 14f) return true;
        float sightRange = 20f;
        if (pc != null && pc.IsCrouching)
        {
            sightRange = 8f;
            if (!TorchIsOn() && playerStill) sightRange = 4f;
        }
        if (dist < sightRange)
        {
            float angle = Vector3.Angle(monster.forward, toPlayer);
            if (angle < 75f && VillagePathfinder.HasLineOfSight(
                    monster.position + Vector3.up * 2f, player.position + Vector3.up * 1.2f, 0.45f))
            {
                return true;
            }
        }
        return false;
    }

    // PHASE 8: torch state for the 4 m hiding bonus. Prefers the wired
    // field; falls back to GameManager.Instance.torch. Unknown torch
    // (neither wired) counts as ON — the hiding bonus is never granted
    // on missing data.
    private bool TorchIsOn()
    {
        if (torch != null) return torch.IsOn;
        if (GameManager.Instance != null && GameManager.Instance.torch != null)
            return GameManager.Instance.torch.IsOn;
        return true;
    }

    private void WalkToward(Vector3 target, float speed)
    {
        // OVERNIGHT R2: A* path following (VillagePathfinder) instead of
        // straight-line MoveTowards — the old code walked through walls,
        // houses and trees. Replans every 3 s (or when the target moves),
        // so a running player is re-tracked. If no path exists, falls
        // back to the old straight line (never worse than before).
        repathT -= Time.deltaTime;
        if (path == null || Vector3.Distance(Flat(pathTarget), Flat(target)) > 1.5f || repathT <= 0f)
        {
            repathT = 3f;
            pathTarget = target;
            pathIdx = 0;
            if (path == null) path = new System.Collections.Generic.List<Vector3>();
            if (!VillagePathfinder.FindPath(monster.position, target, 0.45f, path))
            {
                path = null;
                Debug.LogWarning("[Monster] No path to " + target + " — straight-line fallback");
            }
        }
        Vector3 dest = target;
        if (path != null && path.Count > 0)
        {
            while (pathIdx < path.Count - 1 && Vector3.Distance(Flat(monster.position), Flat(path[pathIdx])) < 0.35f)
            {
                pathIdx++;
            }
            dest = path[Mathf.Min(pathIdx, path.Count - 1)];
        }
        Vector3 from = Flat(monster.position);
        Vector3 to = Flat(dest);
        Vector3 next = Vector3.MoveTowards(from, to, speed * Time.deltaTime);
        monster.position = new Vector3(next.x, monster.position.y, next.z);
        Vector3 dir = to - from;
        if (dir.sqrMagnitude > 0.001f)
        {
            float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            monster.rotation = Quaternion.Euler(0f, yaw, 0f);
        }
        // Slight bob while walking.
        float bob = Mathf.Abs(Mathf.Sin(Time.time * 6f)) * 0.08f;
        monster.position = new Vector3(monster.position.x, bob, monster.position.z);
    }

    private static Vector3 Flat(Vector3 v)
    {
        return new Vector3(v.x, 0f, v.z);
    }
}
