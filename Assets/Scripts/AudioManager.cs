using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// THE FORGOTTEN VILLAGE — self-contained audio manager (Phase 1).
///
/// - Creates itself at runtime (no scene edit, no Inspector setup needed).
/// - Creates the game's ONLY AudioListener and follows Camera.main with it.
///   (Main Camera has no AudioListener in the scene — do NOT add one.)
/// - Loads all clips from StreamingAssets/Audio/*.ogg at runtime, so no
///   clip references are needed in the Inspector.
/// - 3D sounds (knock / door / footsteps / lock / roar) are positional;
///   night ambience (wind + crickets) is a 2D loop.
/// - Every Play* method is a safe no-op if its clip failed to load, so a
///   missing file can never crash the game or block a build.
///
/// WIRING: see AUDIO_WIRING.md next to this file. Nothing in this file
/// needs to be edited to wire the sounds in — the other scripts just call
/// the static methods (e.g. AudioManager.PlayKnock()).
///
/// Built-in RP only, no packages. Unity 6 (6000.3) compatible.
/// </summary>
public class AudioManager : MonoBehaviour
{
    // ------------------------------------------------------------------
    // Clip file names (in Assets/StreamingAssets/Audio/).
    // To swap a sound, replace the .ogg file — no code change needed.
    // ------------------------------------------------------------------
    private const string kKnock = "knock.ogg";               // Kenney chop.ogg (wood impact)
    private const string kDoorCreak = "door_creak.ogg";       // Kenney creak2.ogg
    private const string kDoorOpen = "door_open.ogg";         // Kenney doorOpen_2.ogg
    private const string kDoorClose = "door_close.ogg";       // Kenney doorClose_1.ogg
    private const string kLockClunk = "lock_clunk.ogg";       // Kenney metalLatch.ogg
    private const string kFootstep1 = "footstep_1.ogg";       // Kenney footstep00.ogg
    private const string kFootstep2 = "footstep_2.ogg";       // Kenney footstep01.ogg
    private const string kPickup = "pickup.ogg";              // Kenney handleCoins.ogg
    private const string kUiClick = "ui_click.ogg";           // Kenney click1.ogg
    private const string kNightWind = "night_wind.ogg";       // Mixkit "Breeze through the trees"
    private const string kNightCrickets = "night_crickets.ogg"; // Mixkit "Summer crickets loop"
    private const string kGameOverSting = "gameover_sting.ogg"; // Mixkit "Cinematic transition swoosh heartbeat trailer"
    private const string kMonsterRoar = "monster_roar.ogg";   // Mixkit "Aggressive beast roar"
    private const string kDawnBirds = "dawn_birds.ogg";       // Mixkit "Little birds singing in the trees"

    // AUDIT 2026-11-08: the 3 whisper lines ARE on disk and wired in
    // (Aria AI voice, user-selected 2026-11-07 afternoon; whisper_2/3
    // approved, whisper_1 regenerated and awaiting verdict). The old
    // TODO below is stale and is kept only as history.
    // TODO (PENDING USER STEP — do NOT fake): the 3 mimicked-voice Hindi
    // whisper lines ("Nilesh... darwaza kholo...", etc.) must be recorded
    // by the user on his phone (whisper, pitch slightly lowered) and saved
    // as whisper_1.ogg / whisper_2.ogg / whisper_3.ogg in the same
    // StreamingAssets/Audio/ folder. Until then PlayWhisperLine() is a
    // safe no-op (subtitle text already shows the line on screen).
    private const string kWhisperPrefix = "whisper_";

    private static AudioManager s_instance;

    private Dictionary<string, AudioClip> m_clips = new Dictionary<string, AudioClip>();
    private AudioSource m_ambienceWind;
    private AudioSource m_ambienceCrickets;
    private AudioSource m_2dSource;      // UI / pickup / sting / dawn (non-positional)
    private List<AudioSource> m_3dPool = new List<AudioSource>();
    private int m_3dIndex;
    private int m_footstepAlt;
    private Coroutine m_ambienceFade;
    // PHASE 3 (2026-12-04): cached Camera.main for DefaultPosition
    // (was a tag search on every positional Play* call).
    private Camera m_mainCam;

    // PHASE 3 (2026-12-04): load gate. Before this change, any Play*
    // call made before LoadAllClips finished was silently dropped
    // (GetClip returned null) — an early knock / click at boot simply
    // never played, with no log to say so. Play* calls now queue
    // (bounded, in order) and drain once loading completes; ambience
    // fades requested early are applied then too. Nothing else about
    // audio behaviour changes: a clip that failed to load is still a
    // safe no-op when its turn comes.
    private bool m_clipsLoaded;
    private struct PendingPlay
    {
        public string file;
        public Vector3 position;
        public float volume;
        public float pitch;
        public bool is3D;
    }
    private readonly List<PendingPlay> m_pendingPlays = new List<PendingPlay>();
    private const int kMaxPendingPlays = 24;
    private bool m_pendingAmbience;
    private float m_pendingWindTarget;
    private float m_pendingCricketTarget;
    private float m_pendingAmbienceSeconds;

    // PHASE 9 (2026-12-05): master volume + mute, persisted in
    // PlayerPrefs ("FV_MasterVolume" 0..1, "FV_Muted" 0/1). Applied to
    // AudioListener.volume, so it covers ambience loops, 2D and 3D
    // sources alike. Loaded in Awake before any sound plays.
    private float m_masterVolume = 1f;
    private bool m_muted;
    private const string kPrefMasterVolume = "FV_MasterVolume";
    private const string kPrefMuted = "FV_Muted";

    // PHASE 9: monster-approach cue throttle — PlayMonsterApproach
    // ignores calls < 6 s after the last one (Time.time).
    private float m_lastMonsterApproachT = -100f;

    // PHASE 9 test hooks (public static, exact names matter): set in
    // Play3D/Play2D only when the sound actually plays, never when a
    // call is queued behind the load gate.
    public static string LastPlayedFile { get; private set; }
    public static Vector3 LastPlayedPosition { get; private set; }
    public static bool LastPlayedIs3D { get; private set; }

    // ------------------------------------------------------------------
    // Bootstrap: create the persistent GameObject before the first scene.
    // ------------------------------------------------------------------
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        if (s_instance != null) return;
        GameObject go = new GameObject("AudioManager");
        DontDestroyOnLoad(go);
        s_instance = go.AddComponent<AudioManager>();
    }

    void Awake()
    {
        if (s_instance != null && s_instance != this)
        {
            Destroy(gameObject);
            return;
        }
        s_instance = this;
        DontDestroyOnLoad(gameObject);

        // The game's only AudioListener. It follows Camera.main (see
        // AudioListenerFollow below) so 3D sounds stay positioned right.
        if (GetComponent<AudioListener>() == null)
        {
            gameObject.AddComponent<AudioListener>();
        }
        gameObject.AddComponent<AudioListenerFollow>();

        // PHASE 9: persisted master volume / mute, loaded BEFORE any
        // sound plays (defaults: volume 1.0, unmuted).
        m_masterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(kPrefMasterVolume, 1f));
        m_muted = PlayerPrefs.GetInt(kPrefMuted, 0) != 0;
        ApplyMasterVolume();

        m_ambienceWind = MakeSource("AmbienceWind", spatialBlend: 0f, loop: true, volume: 0f);
        m_ambienceCrickets = MakeSource("AmbienceCrickets", spatialBlend: 0f, loop: true, volume: 0f);
        m_2dSource = MakeSource("OneShot2D", spatialBlend: 0f, loop: false, volume: 1f);
        for (int i = 0; i < 4; i++)
        {
            m_3dPool.Add(MakeSource("OneShot3D_" + i, spatialBlend: 1f, loop: false, volume: 1f));
        }

        StartCoroutine(LoadAllClips());
    }

    private AudioSource MakeSource(string name, float spatialBlend, bool loop, float volume)
    {
        GameObject child = new GameObject(name);
        child.transform.SetParent(transform, false);
        AudioSource src = child.AddComponent<AudioSource>();
        src.spatialBlend = spatialBlend;
        src.loop = loop;
        src.volume = volume;
        src.playOnAwake = false;
        src.minDistance = 1.5f;
        src.maxDistance = 28f;
        src.rolloffMode = AudioRolloffMode.Linear;
        return src;
    }

    // ------------------------------------------------------------------
    // Runtime clip loading (StreamingAssets needs UnityWebRequest on
    // Android, where the folder lives inside the APK).
    // ------------------------------------------------------------------
    private IEnumerator LoadAllClips()
    {
        string[] files =
        {
            kKnock, kDoorCreak, kDoorOpen, kDoorClose, kLockClunk,
            kFootstep1, kFootstep2, kPickup, kUiClick,
            kNightWind, kNightCrickets, kGameOverSting, kMonsterRoar, kDawnBirds,
            kWhisperPrefix + "1.ogg", kWhisperPrefix + "2.ogg", kWhisperPrefix + "3.ogg",
        };
        string basePath = Path.Combine(Application.streamingAssetsPath, "Audio");
        foreach (string file in files)
        {
            string url = Path.Combine(basePath, file);
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android: streamingAssetsPath is already a jar:file:// URI
            // inside the APK — UnityWebRequest handles it as-is.
#else
            url = "file://" + url;
#endif
            using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.OGGVORBIS))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                {
                    AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
                    if (clip != null) m_clips[file] = clip;
                }
                else if (!file.StartsWith(kWhisperPrefix))
                {
                    Debug.LogWarning("[AudioManager] Could not load " + file + ": " + req.error);
                }
                // Whisper files are expected to be missing until the user
                // records them — no warning spam for those.
            }
        }
        m_ambienceWind.clip = GetClip(kNightWind);
        m_ambienceCrickets.clip = GetClip(kNightCrickets);
        // PHASE 3: loading is done — drain anything that was queued
        // while clips were still loading, then apply a pending ambience
        // fade (a StartNightAmbience issued before load finished).
        m_clipsLoaded = true;
        DrainPendingPlays();
        if (m_pendingAmbience)
        {
            m_pendingAmbience = false;
            if (m_ambienceFade != null) StopCoroutine(m_ambienceFade);
            m_ambienceFade = StartCoroutine(FadeAmbience(m_pendingWindTarget, m_pendingCricketTarget, m_pendingAmbienceSeconds));
        }
    }

    // PHASE 3: play the queued one-shots in call order. The queue is
    // copied then cleared first so a drained play can never re-queue.
    // Clips that failed to load are still safe no-ops inside Play3D/Play2D.
    private void DrainPendingPlays()
    {
        if (m_pendingPlays.Count == 0) return;
        PendingPlay[] queued = m_pendingPlays.ToArray();
        m_pendingPlays.Clear();
        foreach (PendingPlay p in queued)
        {
            if (p.is3D) Play3D(p.file, p.position, p.volume, p.pitch);
            else Play2D(p.file, p.volume, p.pitch);
        }
    }

    private void QueuePendingPlay(string file, Vector3 position, float volume, float pitch, bool is3D)
    {
        // Bounded: past the cap the newest call is dropped (old behaviour
        // for that call) rather than letting the queue grow unbounded.
        if (m_pendingPlays.Count >= kMaxPendingPlays) return;
        m_pendingPlays.Add(new PendingPlay { file = file, position = position, volume = volume, pitch = pitch, is3D = is3D });
    }

    private AudioClip GetClip(string file)
    {
        AudioClip clip;
        return m_clips.TryGetValue(file, out clip) ? clip : null;
    }

    // ------------------------------------------------------------------
    // Internal one-shot players.
    // ------------------------------------------------------------------
    private void Play3D(string file, Vector3 position, float volume, float pitch)
    {
        // PHASE 3: queue until loading finishes instead of silently dropping.
        if (!m_clipsLoaded)
        {
            QueuePendingPlay(file, position, volume, pitch, true);
            return;
        }
        AudioClip clip = GetClip(file);
        if (clip == null) return; // safe no-op until the clip has loaded
        // PHASE 9 test hook: only set when the sound actually plays.
        LastPlayedFile = file;
        LastPlayedPosition = position;
        LastPlayedIs3D = true;
        AudioSource src = m_3dPool[m_3dIndex];
        m_3dIndex = (m_3dIndex + 1) % m_3dPool.Count;
        src.transform.position = position;
        src.pitch = pitch;
        src.PlayOneShot(clip, volume);
    }

    private void Play2D(string file, float volume, float pitch)
    {
        // PHASE 3: queue until loading finishes instead of silently dropping.
        if (!m_clipsLoaded)
        {
            QueuePendingPlay(file, Vector3.zero, volume, pitch, false);
            return;
        }
        AudioClip clip = GetClip(file);
        if (clip == null) return;
        // PHASE 9 test hook: only set when the sound actually plays.
        LastPlayedFile = file;
        LastPlayedPosition = Vector3.zero;
        LastPlayedIs3D = false;
        m_2dSource.pitch = pitch;
        m_2dSource.PlayOneShot(clip, volume);
    }

    private Vector3 DefaultPosition()
    {
        // PHASE 3: Camera.main cached (was a tag search per call).
        if (m_mainCam == null) m_mainCam = Camera.main;
        return m_mainCam != null ? m_mainCam.transform.position : Vector3.zero;
    }

    private static AudioManager Instance
    {
        get
        {
            if (s_instance == null) Bootstrap();
            return s_instance;
        }
    }

    // PHASE 9: AudioListener.volume is the master gain — it scales
    // ambience loops, 2D and 3D sources alike. 0 while muted.
    // FIXUP 1: AudioListener.volume is STATIC — the instance access
    // (listener.volume) was CS0176 and killed the whole CI build.
    private void ApplyMasterVolume()
    {
        AudioListener.volume = m_muted ? 0f : m_masterVolume;
    }

    /// <summary>PHASE 9 test hook: true if the clip file loaded
    /// (m_clips contains it). False before loading finishes or if the
    /// file failed to load / does not exist.</summary>
    public static bool IsClipLoaded(string file)
    {
        AudioManager m = Instance;
        if (m == null || file == null) return false;
        return m.m_clips.ContainsKey(file);
    }

    // ==================================================================
    // PHASE 9 — MASTER VOLUME + MUTE (persisted in PlayerPrefs).
    // ==================================================================

    /// <summary>Master volume 0..1 (default 1.0). Applies to
    /// AudioListener.volume, so ambience, 2D and 3D are all scaled.</summary>
    public static float MasterVolume
    {
        get
        {
            AudioManager m = Instance;
            return m != null ? m.m_masterVolume : 1f;
        }
    }

    public static void SetMasterVolume(float v)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.m_masterVolume = Mathf.Clamp01(v);
        PlayerPrefs.SetFloat(kPrefMasterVolume, m.m_masterVolume);
        PlayerPrefs.Save();
        m.ApplyMasterVolume();
    }

    /// <summary>True while muted (AudioListener.volume forced to 0).
    /// Default false.</summary>
    public static bool Muted
    {
        get
        {
            AudioManager m = Instance;
            return m != null && m.m_muted;
        }
    }

    public static void SetMuted(bool muted)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.m_muted = muted;
        PlayerPrefs.SetInt(kPrefMuted, muted ? 1 : 0);
        PlayerPrefs.Save();
        m.ApplyMasterVolume();
    }

    // ==================================================================
    // PUBLIC STATIC API — this is what the game scripts call.
    // Every method is null-safe: if audio isn't ready yet, one-shot
    // calls are queued (bounded) and played once loading finishes,
    // and a clip that failed to load stays a safe no-op — nothing here
    // can crash the game or block a build.
    // ==================================================================

    /// <summary>One door knock (wood thud). Call once per knock; the
    /// pitch varies slightly each call so 3 knocks don't sound identical.
    /// Pass the door position for a positional knock.</summary>
    public static void PlayKnock() { PlayKnock(Vector3.zero, false); }
    public static void PlayKnock(Vector3 position)
    {
        PlayKnock(position, true);
    }
    private static void PlayKnock(Vector3 position, bool hasPosition)
    {
        AudioManager m = Instance;
        if (m == null) return;
        Vector3 pos = hasPosition ? position : m.DefaultPosition();
        float pitch = Random.Range(0.92f, 1.08f);
        m.Play3D(kKnock, pos, 1f, pitch);
    }

    /// <summary>Long door creak (monster forcing the door / slow open).</summary>
    public static void PlayDoorCreak() { PlayDoorCreak(Vector3.zero, false); }
    public static void PlayDoorCreak(Vector3 position)
    {
        PlayDoorCreak(position, true);
    }
    private static void PlayDoorCreak(Vector3 position, bool hasPosition)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play3D(kDoorCreak, hasPosition ? position : m.DefaultPosition(), 1f, 1f);
    }

    /// <summary>Door swinging open (hinge + swing).</summary>
    public static void PlayDoorOpen() { PlayDoorOpen(Vector3.zero, false); }
    public static void PlayDoorOpen(Vector3 position)
    {
        PlayDoorOpen(position, true);
    }
    private static void PlayDoorOpen(Vector3 position, bool hasPosition)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play3D(kDoorOpen, hasPosition ? position : m.DefaultPosition(), 1f, 1f);
    }

    /// <summary>Door swinging shut.</summary>
    public static void PlayDoorClose() { PlayDoorClose(Vector3.zero, false); }
    public static void PlayDoorClose(Vector3 position)
    {
        PlayDoorClose(position, true);
    }
    private static void PlayDoorClose(Vector3 position, bool hasPosition)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play3D(kDoorClose, hasPosition ? position : m.DefaultPosition(), 1f, 1f);
    }

    /// <summary>Lock / barricade clunk (metal latch).</summary>
    public static void PlayLockClunk()
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play3D(kLockClunk, m.DefaultPosition(), 1f, Random.Range(0.95f, 1.05f));
    }

    /// <summary>One footstep at the player's position. Alternates two
    /// footstep clips; pitch/volume vary by surface (see
    /// PlayFootstep(Vector3, FootstepSurface)). The no-surface overload
    /// decides the surface from the position via SurfaceAt.</summary>
    public static void PlayFootstep()
    {
        AudioManager m = Instance;
        if (m == null) return;
        Vector3 pos = m.DefaultPosition();
        PlayFootstep(pos, SurfaceAt(pos));
    }
    public static void PlayFootstep(Vector3 position)
    {
        PlayFootstep(position, SurfaceAt(position));
    }
    /// <summary>One footstep at a position on a given surface. Same 2
    /// clips, pitch/volume vary by surface: Mud vol 0.7 pitch
    /// 0.94-1.06, Lane (packed dirt/stone) vol 0.8 pitch 1.0-1.12,
    /// Wood (indoors) vol 0.55 pitch 1.08-1.2.</summary>
    public static void PlayFootstep(Vector3 position, FootstepSurface surface)
    {
        AudioManager m = Instance;
        if (m == null) return;
        string file = (m.m_footstepAlt++ % 2 == 0) ? kFootstep1 : kFootstep2;
        float volume;
        float pitch;
        switch (surface)
        {
            case FootstepSurface.Lane:
                volume = 0.8f;
                pitch = Random.Range(1.0f, 1.12f);
                break;
            case FootstepSurface.Wood:
                volume = 0.55f;
                pitch = Random.Range(1.08f, 1.2f);
                break;
            default: // Mud
                volume = 0.7f;
                pitch = Random.Range(0.94f, 1.06f);
                break;
        }
        m.Play3D(file, position, volume, pitch);
    }

    /// <summary>PHASE 9: pure function — which footstep surface a
    /// position is on. Inside the player-house bounds -&gt; Wood; on the
    /// NS lane (|x| &lt; 1.5), the EW lane (|z - 7| &lt; 1.5) or the
    /// chowk (dist from (0,0) &lt; 3.6) -&gt; Lane; anywhere else -&gt; Mud.
    /// House is checked first: the hut sits on the EW lane's z band,
    /// so indoors must win over Lane.</summary>
    public static FootstepSurface SurfaceAt(Vector3 pos)
    {
        if (GameManager.IsInsidePlayerHouse(pos)) return FootstepSurface.Wood;
        if (Mathf.Abs(pos.x) < 1.5f) return FootstepSurface.Lane;
        if (Mathf.Abs(pos.z - 7f) < 1.5f) return FootstepSurface.Lane;
        if (new Vector2(pos.x, pos.z).magnitude < 3.6f) return FootstepSurface.Lane;
        return FootstepSurface.Mud;
    }

    /// <summary>Pickup chime (food crate collected).</summary>
    public static void PlayPickup()
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play2D(kPickup, 0.9f, 1f);
    }

    /// <summary>UI button click.</summary>
    public static void PlayUIClick()
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play2D(kUiClick, 0.8f, 1f);
    }

    /// <summary>Monster roar at a 3D position (Phase 8 attack).</summary>
    public static void PlayMonsterRoar(Vector3 position)
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play3D(kMonsterRoar, position, 1f, Random.Range(0.95f, 1.05f));
    }

    /// <summary>PHASE 9: monster approach / chase cue — the same roar
    /// clip, but low-volume (0.5) and slightly low-pitched (0.85) at
    /// the monster's position, so a chase starting is audible before
    /// the monster is on top of the player. Internally throttled:
    /// calls less than 6 s after the last one are ignored. No new clip.</summary>
    public static void PlayMonsterApproach(Vector3 position)
    {
        AudioManager m = Instance;
        if (m == null) return;
        if (Time.time - m.m_lastMonsterApproachT < 6f) return;
        m.m_lastMonsterApproachT = Time.time;
        m.Play3D(kMonsterRoar, position, 0.5f, 0.85f);
    }

    /// <summary>Game-over sting (heartbeat trailer) + monster roar.
    /// Call once when the monster gets in.</summary>
    public static void PlayGameOverSting()
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play2D(kGameOverSting, 1f, 1f);
        m.Play3D(kMonsterRoar, m.DefaultPosition(), 1f, 1f);
        StopNightAmbience();
    }

    /// <summary>Dawn relief cue (morning birds) when the player survives.</summary>
    public static void PlayDawnRelief()
    {
        AudioManager m = Instance;
        if (m == null) return;
        m.Play2D(kDawnBirds, 0.9f, 1f);
    }

    // ------------------------------------------------------------------
    // Night ambience: wind + crickets loops, faded in/out over ~3s.
    // ------------------------------------------------------------------
    public static void StartNightAmbience()
    {
        AudioManager m = Instance;
        if (m == null) return;
        // PHASE 3: requested before load finished — remember it and fade
        // in once the clips exist (the old code started a fade whose
        // clips were null, so the ambience never came up).
        if (!m.m_clipsLoaded)
        {
            m.m_pendingAmbience = true;
            m.m_pendingWindTarget = 0.45f;
            m.m_pendingCricketTarget = 0.32f;
            m.m_pendingAmbienceSeconds = 3f;
            return;
        }
        if (m.m_ambienceFade != null) m.StopCoroutine(m.m_ambienceFade);
        m.m_ambienceFade = m.StartCoroutine(m.FadeAmbience(0.45f, 0.32f, 3f));
    }

    /// <summary>PHASE 9: day ambience — wind loop only, volume 0.12,
    /// no crickets. Same FadeAmbience path and the same pre-load
    /// pending gate as StartNightAmbience, so a call before loading
    /// finishes fades in once the clips exist instead of being lost.
    /// The day -&gt; night switch works through FadeAmbience lerping
    /// from the current volumes: StartNightAmbience stops the running
    /// fade and lerps wind 0.12 -&gt; 0.45 while crickets fade 0 -&gt; 0.32.</summary>
    public static void StartDayAmbience()
    {
        AudioManager m = Instance;
        if (m == null) return;
        if (!m.m_clipsLoaded)
        {
            m.m_pendingAmbience = true;
            m.m_pendingWindTarget = 0.12f;
            m.m_pendingCricketTarget = 0f;
            m.m_pendingAmbienceSeconds = 3f;
            return;
        }
        if (m.m_ambienceFade != null) m.StopCoroutine(m.m_ambienceFade);
        m.m_ambienceFade = m.StartCoroutine(m.FadeAmbience(0.12f, 0f, 3f));
    }

    public static void StopNightAmbience()
    {
        AudioManager m = Instance;
        if (m == null) return;
        // PHASE 3: same gate as Start — a stop requested before load
        // finished must win over a queued start (it overwrites the
        // pending targets, so the drain applies the stop, not the start).
        if (!m.m_clipsLoaded)
        {
            m.m_pendingAmbience = true;
            m.m_pendingWindTarget = 0f;
            m.m_pendingCricketTarget = 0f;
            m.m_pendingAmbienceSeconds = 2f;
            return;
        }
        if (m.m_ambienceFade != null) m.StopCoroutine(m.m_ambienceFade);
        m.m_ambienceFade = m.StartCoroutine(m.FadeAmbience(0f, 0f, 2f));
    }

    private IEnumerator FadeAmbience(float windTarget, float cricketTarget, float seconds)
    {
        if (m_ambienceWind.clip != null && !m_ambienceWind.isPlaying) m_ambienceWind.Play();
        if (m_ambienceCrickets.clip != null && !m_ambienceCrickets.isPlaying) m_ambienceCrickets.Play();
        float windStart = m_ambienceWind.volume;
        float cricketStart = m_ambienceCrickets.volume;
        float t = 0f;
        while (t < seconds)
        {
            t += Time.deltaTime;
            float k = Mathf.Clamp01(t / seconds);
            m_ambienceWind.volume = Mathf.Lerp(windStart, windTarget, k);
            m_ambienceCrickets.volume = Mathf.Lerp(cricketStart, cricketTarget, k);
            yield return null;
        }
        m_ambienceWind.volume = windTarget;
        m_ambienceCrickets.volume = cricketTarget;
        if (windTarget <= 0f && cricketTarget <= 0f)
        {
            m_ambienceWind.Stop();
            m_ambienceCrickets.Stop();
        }
        m_ambienceFade = null;
    }

    // ------------------------------------------------------------------
    // Mimicked-voice whispers — PENDING USER RECORDING. Do NOT fake.
    // See the TODO at the top of this file. When whisper_1/2/3.ogg exist
    // in StreamingAssets/Audio/, this plays the matching line at the
    // door position. Until then it silently does nothing.
    // ------------------------------------------------------------------
    public static void PlayWhisperLine(int index)
    {
        AudioManager m = Instance;
        if (m == null) return;
        // Kept for compatibility: the old camera-position behaviour.
        PlayWhisperLine(index, m.DefaultPosition());
    }

    /// <summary>PHASE 9: whisper line as a 3D sound AT the door
    /// position (not the camera), so the mimicked voice comes from
    /// the door the monster is knocking on. Safe no-op if the clip
    /// file is missing (same as the old overload).</summary>
    public static void PlayWhisperLine(int index, Vector3 doorPosition)
    {
        AudioManager m = Instance;
        if (m == null) return;
        AudioClip clip = m.GetClip(kWhisperPrefix + (index + 1) + ".ogg");
        if (clip == null) return; // not recorded yet — subtitle already shows the line
        m.Play3D(kWhisperPrefix + (index + 1) + ".ogg", doorPosition, 1f, 0.92f);
    }

    // ------------------------------------------------------------------
    // Keeps the runtime-created AudioListener glued to Camera.main.
    // ------------------------------------------------------------------
    private class AudioListenerFollow : MonoBehaviour
    {
        // SMOOTHNESS (2026-11-27): Camera.main is a tag search — it ran
        // every frame here. The main camera never changes at runtime,
        // so cache its transform once (retry while null).
        private Transform camT;

        void LateUpdate()
        {
            if (camT == null)
            {
                Camera cam = Camera.main;
                if (cam == null) return;
                camT = cam.transform;
            }
            transform.position = camT.position;
            transform.rotation = camT.rotation;
        }
    }
}
