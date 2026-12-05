using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Phase 1 game state for THE FORGOTTEN VILLAGE.
/// Singleton, wired by VillageBuilder. Handles objectives, the food
/// pickup, door interaction (ACTION near the door / pickup), the LOCK
/// button, game-over and survived-the-night states.
/// </summary>
public class GameManager : MonoBehaviour
{
    public static GameManager Instance;

    public MobileControls ui;
    public DoorController playerDoor;
    public PlayerController player;
    public DayNightCycle dayNight;
    public MonsterKnock monster;
    public TorchController torch;
    // PHASE 8 (Worker A): player health (HealthSystem on the Player,
    // wired by VillageBuilder.SetupSystems). Null until then — every
    // use below guards for null.
    public HealthSystem health;
    // PHASE 7: story mission chain + dialogue (wired by
    // VillageBuilder.SetupSystems; null until then — every use below
    // guards for null so the pre-Phase-7 behaviour survives).
    public MissionManager missions;
    public DialogueManager dialogue;
    public Pickup foodPickup;
    public Pickup waterPickup;
    public Pickup medicinePickup;
    public Pickup batteryPickup;
    public int totalPickups = 1;
    // Fix-push P2-15: NPC spots (set by VillageBuilder in SetupSystems).
    public Vector3 npcMukhiyaPos;
    public Vector3 npcMeeraPos;
    public Vector3 npcPujariPos;

    // Fix-push P1-9: the player's house (hut at (-9, 6) in VillageBuilder,
    // normalised to ~6.5 m wide). Dawn only counts as survived if the
    // player is inside these bounds.
    // ROUND 4 DOOR: the half extents come from the ACTUAL hut footprint
    // (VillageBuilder sets them in SetupSystems from the measured world
    // bounds, ~±4.65/±4.15). The old hardcoded ±3.5/±3.0 was smaller than
    // the hut — a player standing inside near the walls counted as
    // outside at dawn. Default = the old values until SetupSystems runs.
    public static readonly Vector3 PlayerHouseCenter = new Vector3(-9f, 0f, 6f);
    public static Vector3 PlayerHouseHalfExtents = new Vector3(3.5f, 0f, 3f);
    public const string MukhiyaWarning = "Raat me koi bhi darwaza khatkhataye to kholna mat, awaaz chahe kisi apne ki hi kyun na ho!";

    public static bool IsInsidePlayerHouse(Vector3 p)
    {
        return Mathf.Abs(p.x - PlayerHouseCenter.x) <= PlayerHouseHalfExtents.x
            && Mathf.Abs(p.z - PlayerHouseCenter.z) <= PlayerHouseHalfExtents.z;
    }

    private int foodCollected;
    private bool isOver;
    // PHASE 8 (Worker A): pause state. SetPaused guards against
    // pausing once the game is over; Time.timeScale is 0 while paused.
    private bool isPaused;

    public bool IsOver
    {
        get { return isOver; }
    }

    public bool IsPaused
    {
        get { return isPaused; }
    }

    public void SetPaused(bool paused)
    {
        if (paused && isOver) return;
        isPaused = paused;
        Time.timeScale = paused ? 0f : 1f;
    }

    void Awake()
    {
        Instance = this;
    }

    public void ShowSubtitle(string text, float duration)
    {
        if (ui != null)
        {
            ui.ShowSubtitle(text, duration);
        }
    }

    public void SetObjective(string text)
    {
        if (ui != null)
        {
            ui.SetObjective(text);
        }
    }

    public void OnTorchToggled(bool on)
    {
        if (ui != null)
        {
            ui.SetTorchState(on);
        }
    }

    public void OnPickupCollected(string itemName)
    {
        foodCollected++;
        AudioManager.PlayPickup();
        ShowSubtitle(itemName + " mil gaya! (" + foodCollected + "/" + totalPickups + ")", 2.5f);
        // PHASE 7: the mission chain owns the objective now, and a
        // Battery pickup recharges the torch.
        if (missions != null)
        {
            missions.OnPickupCollected(itemName);
        }
        if (itemName == "Battery" && torch != null)
        {
            torch.AddBattery(100f);
        }
        // PHASE 8 (Worker A): pickup healing — Khana +25 HP, Dawai
        // +50 HP, Paani +40 stamina. Mission supplies counting above
        // is UNCHANGED.
        if (itemName == "Khana" && health != null)
        {
            health.Heal(25f);
        }
        if (itemName == "Dawai" && health != null)
        {
            health.Heal(50f);
        }
        if (itemName == "Paani" && player != null)
        {
            player.AddStamina(40f);
        }
        if (missions == null)
        {
            if (itemName == "Khana")
            {
                SetObjective("Khana mil gaya! Raat hone se pehle ghar ke andar jao.");
            }
            else
            {
                SetObjective("Saman mil gaya! Raat hone se pehle ghar ke andar jao.");
            }
        }
    }

    // ACTION button / E key: nearest interactable within range wins.
    // ROUND 4 DOOR: the door wins when the player is right at it
    // (< 1.5 m XZ) — before pickups/NPCs, so pressing ACTION to close
    // the door from inside no longer collects the Dawai crate instead,
    // and a nearby NPC can no longer steal the press at the door itself.
    // From further out the door still works, at 4.0 m XZ to the door
    // centre (was: 3.0 m 3D distance to the hinge — the hinge sits at
    // the door's edge and the Y difference shrank the usable range).
    public void TryInteract()
    {
        // PHASE 7: ACTION advances an open dialogue first. Advance is
        // a no-op while a choice is showing, so the player must tap a
        // choice or press 1 / 2 during a choice.
        if (dialogue != null && dialogue.IsDialogueActive)
        {
            dialogue.Advance();
            return;
        }
        if (isOver || player == null) return;

        Vector3 p = player.transform.position;

        if (playerDoor != null && DistXZ(p, playerDoor.DoorCenter) < 1.5f)
        {
            playerDoor.ToggleDoor();
            return;
        }

        // Fix-push P2-18b: any pickup works the same way as the food crate.
        if (TryCollectPickup(foodPickup)) return;
        if (TryCollectPickup(waterPickup)) return;
        if (TryCollectPickup(medicinePickup)) return;
        if (TryCollectPickup(batteryPickup)) return;

        // Fix-push P2-15: one line each from the NPCs (existing subtitles).
        // PHASE 7: with missions wired, talk to the LIVE NPCs instead —
        // positions follow the wandering NPCs and TalkTo runs the
        // dialogue chain. Without missions the exact old one-liner
        // behaviour stays (defensive fallback).
        if (missions != null)
        {
            if (Vector3.Distance(p, missions.GetNpcPosition("mukhiya")) < 3f)
            {
                missions.TalkTo("mukhiya");
                return;
            }
            if (Vector3.Distance(p, missions.GetNpcPosition("meera")) < 3f)
            {
                missions.TalkTo("meera");
                return;
            }
            if (Vector3.Distance(p, missions.GetNpcPosition("pujari")) < 3f)
            {
                missions.TalkTo("pujari");
                return;
            }
        }
        else
        {
            if (npcMukhiyaPos.sqrMagnitude > 0.01f &&
                Vector3.Distance(p, npcMukhiyaPos) < 3f)
            {
                ShowSubtitle(MukhiyaWarning, 4f);
                return;
            }
            if (npcMeeraPos.sqrMagnitude > 0.01f &&
                Vector3.Distance(p, npcMeeraPos) < 3f)
            {
                ShowSubtitle("Meera: Mandir ke peeche se raat ko awaazein aati hain... pujari bhi wahan jaane se darta hai.", 4f);
                return;
            }
            if (npcPujariPos.sqrMagnitude > 0.01f &&
                Vector3.Distance(p, npcPujariPos) < 3f)
            {
                ShowSubtitle("Pujari: Mandir ka shivling gayab hai... jab se wo gaya, gaon par chhaya hai.", 4f);
                return;
            }
        }

        if (playerDoor != null &&
            DistXZ(p, playerDoor.DoorCenter) < 4.0f)
        {
            playerDoor.ToggleDoor();
            return;
        }

        ShowSubtitle("Paas me kuch nahi hai — kuaan ya darwaze ke paas jao.", 2f);
    }

    // XZ-only distance (ignore height — the door centre sits at y=1.05
    // and the player at y=0.5, so a 3D check shrank the range).
    private static float DistXZ(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private bool TryCollectPickup(Pickup p)
    {
        if (p != null && !p.Collected &&
            Vector3.Distance(player.transform.position, p.transform.position) < 2.8f)
        {
            p.Collect();
            return true;
        }
        return false;
    }

    // LOCK button: locks/unlocks Nilesh's door when the player is near it.
    public void ToggleLock()
    {
        if (isOver || player == null || playerDoor == null) return;

        if (Vector3.Distance(player.transform.position, playerDoor.transform.position) > 3.5f)
        {
            ShowSubtitle("LOCK karne ke liye darwaze ke paas jao.", 2f);
            return;
        }
        playerDoor.SetLocked(!playerDoor.IsLocked);
        if (ui != null)
        {
            ui.SetLockState(playerDoor.IsLocked);
        }
    }

    public void GameOver(string reason)
    {
        if (isOver) return;
        isOver = true;
        // AUDIT FIX 2026-11-08: the sting (sting + roar + stop ambience)
        // belongs here so ALL THREE death paths play it — door forced open,
        // chase catch, and dawn-outside. Previously it was called only in
        // MonsterKnock stage 4, so 2 of 3 deaths were silent.
        AudioManager.PlayGameOverSting();
        if (player != null)
        {
            player.enabled = false;
        }
        if (ui != null)
        {
            ui.ShowCenter("GAME OVER\n" + reason, true);
            ui.ShowRestartButton(true);
        }
    }

    public void Survived()
    {
        if (isOver) return;
        // Fix-push P1-9: surviving the night only counts INSIDE the house.
        // Caught outside at dawn = the night takes you.
        if (player == null || !IsInsidePlayerHouse(player.transform.position))
        {
            GameOver("Subah hui, par tum ghar ke bahar the... wo tumhe le gaya.");
            return;
        }
        isOver = true;
        // PHASE 2 (2026-12-04): disable the player, mirroring GameOver —
        // Nov 8 audit minor: Survived() left the player walking after the
        // win banner. TryInteract/ToggleLock already return early when
        // isOver, but the joystick still drove the player.
        if (player != null)
        {
            player.enabled = false;
        }
        if (ui != null)
        {
            ui.ShowCenter("SUBAH HO GAYI\nTum raat bhar bach gaye!", false);
            ui.ShowRestartButton(true);
        }
        // PHASE 7: the dawn line depends on how the night went.
        if (missions != null)
        {
            SetObjective(missions.GetEndingKind() == "good"
                ? "Subah ho gayi — sab kaam poore, tum bach gaye!"
                : "Subah ho gayi — bach gaye, par kuch kaam adhure reh gaye.");
        }
        else
        {
            SetObjective("Phase 1 poora! Subah ho gayi — tum bach gaye.");
        }
    }

    public void Restart()
    {
        // PHASE 8: a paused game must never reload paused — timeScale
        // survives a scene load, so reset it here.
        Time.timeScale = 1f;
        SceneManager.LoadScene("Main");
    }
}
