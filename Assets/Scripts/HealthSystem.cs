using UnityEngine;

/// <summary>
/// PHASE 8 (Worker A) — Player health for THE FORGOTTEN VILLAGE.
/// Component on the Player (wired by VillageBuilder.SetupSystems:
/// HealthSystem on the Player GameObject, GameManager.health = it).
/// 100 HP. Monster attacks deal 34 (3 hits = death). Khana heals 25,
/// Dawai heals 50 (via GameManager.OnPickupCollected). Death calls
/// GameManager.GameOver("Usne tumhe pakad liya...") exactly once.
/// </summary>
public class HealthSystem : MonoBehaviour
{
    public GameManager gameManager;

    private float health = 100f;
    private bool dead;

    public float Health { get { return health; } }
    public float MaxHealth { get { return 100f; } }
    public bool IsDead { get { return dead; } }

    public void TakeDamage(float amount, string source)
    {
        if (dead) return;
        if (amount <= 0f) return;
        health = Mathf.Clamp(health - amount, 0f, MaxHealth);
        Debug.Log("[Health] -" + amount + " HP from " + source + " (" + health + "/" + MaxHealth + ")");
        if (health <= 0f)
        {
            dead = true;
            GameManager gm = gameManager != null ? gameManager : GameManager.Instance;
            if (gm != null)
            {
                gm.GameOver("Usne tumhe pakad liya...");
            }
        }
    }

    public void Heal(float amount)
    {
        if (dead) return;
        if (amount <= 0f) return;
        health = Mathf.Clamp(health + amount, 0f, MaxHealth);
    }
}
