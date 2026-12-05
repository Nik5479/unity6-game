using UnityEngine;

/// <summary>
/// Torch: a warm spotlight attached to the main camera (so it always
/// points where the player looks). Toggled by the TORCH button / T key.
/// Most useful at night; the chowk lamp + moonlight are the other
/// night light sources.
/// </summary>
public class TorchController : MonoBehaviour
{
    public bool IsOn { get; private set; }

    // PHASE 7: torch battery (percent). Starts full; a Battery pickup
    // recharges it (GameManager.OnPickupCollected). Drain is 1.0/s
    // while the torch is on.
    public float BatteryLevel { get; private set; }
    public float MaxBattery { get { return 100f; } }
    private bool lowWarned;

    // PHASE 10 (Worker A, torch-beam fix): the ON intensity.
    // Was 3.2. Phase 9 proved 3.2 is invisible in torch-night.png:
    // the beam region (lower-centre lane) brightened by only
    // +0.88/255 luminance vs the torch-off lane-night.png, i.e. the
    // torch added ~3% on top of the night ambient floor (ambientLight
    // 0.40 + moonlight 0.5). URP point/spot lights fall off as
    // 1/d^2, so at 5 m the old torch delivered 3.2/25 = 0.13
    // irradiance against a 0.40 ambient floor — it never stood a
    // chance. 16 delivers 16/25 = 0.64 at the 5-6 m pool centre
    // (beats the ambient floor, so the pool reads warm against the
    // night), 16/64 = 0.25 at the 8 m chowk (a visible warm lift,
    // not a washout), and 16/9 = 1.78 at 3 m — bright near-field
    // pool, but the ground is dark mud under ACES tonemapping, so
    // it rolls off warm, not clipped white. No new light, no URP
    // cap change: this is the same single spotlight, brighter.
    private const float kOnIntensity = 16f;

    private Light torch;

    void Awake()
    {
        BatteryLevel = MaxBattery;
        Camera cam = Camera.main;
        if (cam == null) return;
        GameObject go = new GameObject("TorchLight");
        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = new Vector3(0.25f, -0.18f, 0.35f);
        // PHASE 10 (Worker A, torch-beam fix): pitch the beam down
        // 15 deg from the camera axis (was 6 deg). The lane-night
        // camera looks ~4.6 deg down, so the old beam axis ran
        // ~10.6 deg down and its pool centre landed ~10.8 m out —
        // at/past the chowk lamp, where the lamp already lights the
        // ground and the torch adds least contrast, while the
        // mid-lane (4-6 m, dead centre of frame) got only the
        // cone's upper edge. At 15 deg the axis runs ~19.6 deg down
        // and the pool centre lands ~5.7 m ahead (torch ~2.0 m up:
        // 2.02/tan(19.6 deg)), i.e. a bright warm ellipse in the
        // lower-centre of the frame, fading down the lane toward
        // the chowk. Cone (42 deg) and range (16 m) are unchanged:
        // the pool still spans ~2.4 m out to the chowk.
        go.transform.localRotation = Quaternion.Euler(15f, 0f, 0f);
        torch = go.AddComponent<Light>();
        torch.type = LightType.Spot;
        torch.color = new Color(1f, 0.9f, 0.68f);
        torch.intensity = 0f;
        torch.range = 16f;
        torch.spotAngle = 42f;
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.T))
        {
            Toggle();
        }
        // PHASE 7: battery drain — 1.0/s while the torch is on. At 0 the
        // torch switches itself off; the low warning fires once per charge.
        if (IsOn)
        {
            BatteryLevel -= Time.deltaTime * 1f;
            if (BatteryLevel <= 25f && !lowWarned)
            {
                lowWarned = true;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("Torch ki battery kam ho rahi hai.", 3f);
                }
            }
            if (BatteryLevel <= 0f)
            {
                BatteryLevel = 0f;
                SetOn(false);
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.ShowSubtitle("Torch ki battery khatam ho gayi! Battery dhoondo.", 3f);
                }
            }
        }
    }

    public void Toggle()
    {
        // Dead battery: refuse to switch on (and say why).
        if (!IsOn && BatteryLevel <= 0.1f)
        {
            if (GameManager.Instance != null)
            {
                GameManager.Instance.ShowSubtitle("Torch ki battery khatam hai — pehle Battery uthao.", 3f);
            }
            return;
        }
        SetOn(!IsOn);
    }

    public void AddBattery(float amount)
    {
        BatteryLevel = Mathf.Clamp(BatteryLevel + amount, 0f, MaxBattery);
        if (BatteryLevel > 25f) lowWarned = false;
    }

    // Test / save hook: set the level directly (clamped 0..Max).
    public void SetBatteryLevel(float v)
    {
        BatteryLevel = Mathf.Clamp(v, 0f, MaxBattery);
        if (BatteryLevel > 25f) lowWarned = false;
    }

    private void SetOn(bool on)
    {
        IsOn = on;
        if (torch != null)
        {
            torch.intensity = IsOn ? kOnIntensity : 0f;
        }
        if (GameManager.Instance != null)
        {
            GameManager.Instance.OnTorchToggled(IsOn);
        }
    }
}
