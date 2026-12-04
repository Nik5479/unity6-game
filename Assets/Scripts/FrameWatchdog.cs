using System;
using UnityEngine;

/// <summary>
/// THE FORGOTTEN VILLAGE — runtime frame watchdog (Phase 3, Sheru ANR-guard pattern).
///
/// Self-contained: creates itself before the first scene, persists across
/// scene loads, needs no scene edit, no Inspector setup, no other script.
///
/// - Logs a warning when the main thread stalls (no frame for > 2 s),
///   with the last few frame times from a ring buffer for context.
/// - Logs a one-line frame-time summary (avg / p95 / long-frame counts)
///   once per 60 s of play.
///
/// SAFETY: this component must never break the game. Every entry point is
/// wrapped in try/catch; after 3 failures it disables itself. It allocates
/// nothing per frame (fixed ring buffer + reusable scratch array; the
/// summary sorts a copy once per 60 s). It uses Time.realtimeSinceStartup,
/// so a paused game (timeScale 0) or a slow-motion effect can never
/// false-positive as a stall.
///
/// LIMIT: a stall is only detected AFTER the main thread recovers — the
/// watchdog itself runs on the main thread, so a hard ANR that never
/// returns cannot log from inside the game. What it gives is the exact
/// stall duration + the frame history around it, in logcat, the next
/// time the game runs.
/// </summary>
public class FrameWatchdog : MonoBehaviour
{
    // A stall is a gap of > 2 s with no frame on the main thread.
    private const float kStallThresholdSeconds = 2f;
    // One-line frame-time summary every 60 s of play.
    private const float kSummaryIntervalSeconds = 60f;
    // Ring buffer of recent per-frame times (seconds, realtime).
    private const int kRingSize = 240;
    // Frames slower than these count as "long" in the summary.
    private const float kLongFrameSeconds = 0.05f;  // 50 ms
    private const float kVeryLongFrameSeconds = 0.1f; // 100 ms
    // After this many internal failures the watchdog gives up quietly
    // instead of spamming the log every frame.
    private const int kMaxFailures = 3;

    private static FrameWatchdog s_instance;

    private readonly float[] m_ring = new float[kRingSize];
    private readonly float[] m_scratch = new float[kRingSize];
    private int m_ringHead;
    private int m_ringCount;
    private float m_lastFrameRealtime = -1f;
    private float m_nextSummaryAt;
    private int m_failures;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        try
        {
            if (s_instance != null) return;
            GameObject go = new GameObject("FrameWatchdog");
            go.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(go);
            s_instance = go.AddComponent<FrameWatchdog>();
        }
        catch (Exception e)
        {
            // The watchdog is diagnostic only — if it cannot even start,
            // the game must still run. One warning, then silence.
            try { Debug.LogWarning("[FrameWatchdog] Bootstrap failed (watchdog disabled): " + e.Message); } catch { }
        }
    }

    void Update()
    {
        try
        {
            float now = Time.realtimeSinceStartup;
            if (m_lastFrameRealtime < 0f)
            {
                // First frame after load — seed the clock, nothing to report.
                m_lastFrameRealtime = now;
                m_nextSummaryAt = now + kSummaryIntervalSeconds;
                return;
            }

            float dt = now - m_lastFrameRealtime;
            m_lastFrameRealtime = now;
            if (dt < 0f) dt = 0f; // clock stepped backwards — never negative

            PushFrame(dt);

            if (dt > kStallThresholdSeconds)
            {
                LogStall(dt);
            }

            if (now >= m_nextSummaryAt)
            {
                m_nextSummaryAt = now + kSummaryIntervalSeconds;
                LogSummary();
            }
        }
        catch (Exception e)
        {
            // Never break the game. After a few failures, switch off.
            m_failures++;
            try { Debug.LogWarning("[FrameWatchdog] Update failed (ignored, " + m_failures + "/" + kMaxFailures + "): " + e.Message); } catch { }
            try { m_lastFrameRealtime = Time.realtimeSinceStartup; } catch { }
            if (m_failures >= kMaxFailures)
            {
                try { enabled = false; } catch { }
            }
        }
    }

    private void PushFrame(float dt)
    {
        m_ring[m_ringHead] = dt;
        m_ringHead = (m_ringHead + 1) % kRingSize;
        if (m_ringCount < kRingSize) m_ringCount++;
    }

    // Last N frame times BEFORE the stall frame (oldest first), as text.
    private string RecentFramesText(int count)
    {
        // The stall frame was just pushed at m_ringHead - 1, so start
        // one slot earlier. Guarded: count is capped to what we hold.
        int n = Math.Min(count, Math.Max(0, m_ringCount - 1));
        if (n <= 0) return "(no prior frames)";
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        for (int i = n; i >= 1; i--)
        {
            int idx = (m_ringHead - 1 - i + kRingSize * 2) % kRingSize;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append((m_ring[idx] * 1000f).ToString("F0"));
            sb.Append("ms");
        }
        return sb.ToString();
    }

    private void LogStall(float stallSeconds)
    {
        try
        {
            int longFrames = 0;
            for (int i = 0; i < m_ringCount; i++)
            {
                if (m_ring[i] > kVeryLongFrameSeconds) longFrames++;
            }
            Debug.LogWarning("[FrameWatchdog] MAIN THREAD STALL: no frame for "
                + stallSeconds.ToString("F2") + "s (> " + kStallThresholdSeconds.ToString("F0")
                + "s). Frames >100ms in buffer: " + longFrames + "/" + m_ringCount
                + ". Last 8 frame times before stall: " + RecentFramesText(8));
        }
        catch (Exception e)
        {
            try { Debug.LogWarning("[FrameWatchdog] Stall of " + stallSeconds.ToString("F2") + "s (detail log failed: " + e.Message + ")"); } catch { }
        }
    }

    private void LogSummary()
    {
        try
        {
            if (m_ringCount == 0) return;
            Array.Copy(m_ring, 0, m_scratch, 0, m_ringCount);
            float sum = 0f;
            float worst = 0f;
            int longFrames = 0;
            int veryLongFrames = 0;
            for (int i = 0; i < m_ringCount; i++)
            {
                float v = m_ring[i];
                sum += v;
                if (v > worst) worst = v;
                if (v > kLongFrameSeconds) longFrames++;
                if (v > kVeryLongFrameSeconds) veryLongFrames++;
            }
            Array.Sort(m_scratch, 0, m_ringCount);
            int p95Index = Math.Min(m_ringCount - 1, (int)(m_ringCount * 0.95f));
            float p95 = m_scratch[p95Index];
            float avgMs = (sum / m_ringCount) * 1000f;
            Debug.Log("[FrameWatchdog] 60s summary: frames=" + m_ringCount
                + " avg=" + avgMs.ToString("F1") + "ms"
                + " p95=" + (p95 * 1000f).ToString("F1") + "ms"
                + " worst=" + (worst * 1000f).ToString("F0") + "ms"
                + " >50ms=" + longFrames + " >100ms=" + veryLongFrames);
        }
        catch (Exception e)
        {
            try { Debug.LogWarning("[FrameWatchdog] Summary failed (ignored): " + e.Message); } catch { }
        }
    }
}
