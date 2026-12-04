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

    private Light torch;

    void Awake()
    {
        BatteryLevel = MaxBattery;
        Camera cam = Camera.main;
        if (cam == null) return;
        GameObject go = new GameObject("TorchLight");
        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = new Vector3(0.25f, -0.18f, 0.35f);
        go.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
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
            torch.intensity = IsOn ? 3.2f : 0f;
        }
        if (GameManager.Instance != null)
        {
            GameManager.Instance.OnTorchToggled(IsOn);
        }
    }
}
