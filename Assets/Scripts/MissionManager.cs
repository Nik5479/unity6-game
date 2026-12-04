using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// PHASE 7 — Story mission chain for THE FORGOTTEN VILLAGE.
/// Original story only: Nilesh follows a family letter to Bhairavpur,
/// his car breaks down, the villagers lock their doors before sunset,
/// the mukhiya warns him never to open the door at a night knock, and
/// he must survive till dawn. Missions complete in ANY order; the
/// objective always shows the first incomplete mission.
/// Wired by VillageBuilder.SetupSystems; GameManager owns the
/// interaction entry points (TryInteract / OnPickupCollected).
/// All UI text is Roman Hinglish (ASCII + the em dash already used by
/// the existing subtitles).
/// </summary>
public class MissionManager : MonoBehaviour
{
    public static MissionManager Instance;

    public GameManager gameManager;
    public DialogueManager dialogue;

    // Mission ids, in chain order.
    public const string IdMukhiya = "mukhiya";
    public const string IdSupplies = "supplies";
    public const string IdPujari = "pujari";
    public const string IdMeera = "meera";
    public const string IdLockin = "lockin";
    public const string IdSurvive = "survive";

    // Static NPC home positions (fall back to these if the live
    // GameObject is missing — e.g. its model failed to load, or the
    // STREAM group has not placed it yet when missions start).
    public static readonly Vector3 MukhiyaHome = new Vector3(13.5f, 0f, -3.5f);
    public static readonly Vector3 PujariHome = new Vector3(4.5f, 0f, -8.5f);
    public static readonly Vector3 MeeraHome = new Vector3(0.5f, 0f, 6.5f);

    private bool missionsStarted;
    private bool mukhiyaDone;
    private bool suppliesDone;
    private bool pujariDone;
    private bool meeraDone;
    private bool lockinDone;
    private bool surviveDone;
    private bool duskReached;
    private bool nightStarted;
    private bool dawnReached;
    private bool warningHeeded;
    private HashSet<string> suppliesFound = new HashSet<string>();

    public bool MissionsStarted { get { return missionsStarted; } }
    public bool WarningHeeded { get { return warningHeeded; } }
    public int SuppliesCollected { get { return suppliesFound.Count; } }
    public int TotalMissions { get { return 6; } }

    public int MissionsCompletedCount
    {
        get
        {
            int n = 0;
            if (mukhiyaDone) n++;
            if (suppliesDone) n++;
            if (pujariDone) n++;
            if (meeraDone) n++;
            if (lockinDone) n++;
            if (surviveDone) n++;
            return n;
        }
    }

    public string CurrentMissionId
    {
        get
        {
            if (!mukhiyaDone) return IdMukhiya;
            if (!suppliesDone) return IdSupplies;
            if (!pujariDone) return IdPujari;
            if (!meeraDone) return IdMeera;
            if (!lockinDone) return IdLockin;
            return IdSurvive;
        }
    }

    public string CurrentObjectiveText
    {
        get
        {
            // All day missions done but dusk has not come yet: wait.
            if (mukhiyaDone && suppliesDone && pujariDone && meeraDone && !duskReached)
            {
                return "Sab taiyaari poori! Shaam hone ka intezaar karo — phir ghar ke andar jao.";
            }
            string id = CurrentMissionId;
            if (id == IdMukhiya) return "Mukhiya se milo — chowk ke paas, haveli ki taraf";
            if (id == IdSupplies) return "Saman ikattha karo raat se pehle (" + suppliesFound.Count + "/4)";
            if (id == IdPujari) return "Pujari se baat karo — mandir ke paas";
            if (id == IdMeera) return "Meera se baat karo — chowk ke paas";
            if (id == IdLockin) return "Shaam ho gayi! Ghar ke andar jao aur darwaza LOCK karo";
            return "Raat: Darwaza LOCK rakho. Subah tak bacho!";
        }
    }

    void Awake()
    {
        Instance = this;
    }

    void Update()
    {
        // LOCKIN: check whenever relevant while it is still winnable —
        // from dusk until night starts. At night start OnNightStart
        // evaluates it definitively (missed if not complete then).
        if (duskReached && !nightStarted && !lockinDone)
        {
            CheckLockin();
        }
    }

    public void StartMissions()
    {
        missionsStarted = true;
        RefreshObjective();
    }

    public bool IsMissionComplete(string id)
    {
        if (id == IdMukhiya) return mukhiyaDone;
        if (id == IdSupplies) return suppliesDone;
        if (id == IdPujari) return pujariDone;
        if (id == IdMeera) return meeraDone;
        if (id == IdLockin) return lockinDone;
        if (id == IdSurvive) return surviveDone;
        return false;
    }

    public bool IsTalkAvailable(string npcId)
    {
        if (!missionsStarted) return false;
        if (dialogue != null && dialogue.IsDialogueActive) return false;
        return npcId == IdMukhiya || npcId == IdPujari || npcId == IdMeera;
    }

    public Vector3 GetNpcPosition(string npcId)
    {
        string goName = null;
        Vector3 home = Vector3.zero;
        if (npcId == IdMukhiya) { goName = "Mukhiya"; home = MukhiyaHome; }
        else if (npcId == IdPujari) { goName = "Pujari"; home = PujariHome; }
        else if (npcId == IdMeera) { goName = "Meera"; home = MeeraHome; }
        else return Vector3.zero;
        GameObject go = GameObject.Find(goName);
        if (go != null) return go.transform.position;
        return home;
    }

    public void TalkTo(string npcId)
    {
        if (dialogue == null) return;
        if (dialogue.IsDialogueActive) return;
        if (npcId == IdMukhiya)
        {
            // Lines 1-2, then the binary choice, then the reply line.
            dialogue.ShowDialogue(new string[]
            {
                "Mukhiya: Nilesh? Tumhare dada ke potey ho na...",
                "Mukhiya: Raat ko gaon me koi bahar nahi rehta."
            }, FindSpeaker("Mukhiya"), delegate
            {
                dialogue.ShowChoice(
                    "Mukhiya: Raat me koi darwaza khatkhataye to khologe?",
                    "Nahi kholunga", "Dekhte hain",
                    delegate(int choice)
                    {
                        // Coordinator fix: first answer wins — a repeat
                        // (flavour) talk after the mission is done must
                        // not flip the ending. mukhiyaDone is still false
                        // on the first talk (it is set only when the reply
                        // dialogue completes), so this guards replays only.
                        if (choice == 0 && !mukhiyaDone) warningHeeded = true;
                        dialogue.ShowDialogue(new string[]
                        {
                            choice == 0
                                ? "Mukhiya: Samajhdar ho. Awaaz chahe kisi ki ho — kholna mat."
                                : "Mukhiya: Hmm... phir mat kehna bataya nahi tha."
                        }, FindSpeaker("Mukhiya"), delegate { OnDialogueComplete(IdMukhiya); });
                    });
            });
        }
        else if (npcId == IdPujari)
        {
            dialogue.ShowDialogue(new string[]
            {
                "Pujari: Mandir ka shivling gayab hai... tab se chhaya hai.",
                "Pujari: Raat ko mandir ke peeche awaazein aati hain.",
                "Pujari: Ghar ke andar raho. Subah sab theek hoga."
            }, FindSpeaker("Pujari"), delegate { OnDialogueComplete(IdPujari); });
        }
        else if (npcId == IdMeera)
        {
            dialogue.ShowDialogue(new string[]
            {
                "Meera: Tum naye ho na? Shaam ko sab ghar band kar lete hain.",
                "Meera: Amma kehti thi — raat ki awaaz apno ki nahi hoti.",
                "Meera: Saman ikattha kar lo aur ghar jao. Der mat karo."
            }, FindSpeaker("Meera"), delegate { OnDialogueComplete(IdMeera); });
        }
    }

    public void OnDialogueComplete(string npcId)
    {
        // Idempotent: a repeat (flavour) talk after the mission is done
        // must not re-complete it (or re-fire the objective).
        if (npcId == IdMukhiya && !mukhiyaDone) { mukhiyaDone = true; RefreshObjective(); }
        else if (npcId == IdPujari && !pujariDone) { pujariDone = true; RefreshObjective(); }
        else if (npcId == IdMeera && !meeraDone) { meeraDone = true; RefreshObjective(); }
    }

    public void OnPickupCollected(string itemName)
    {
        if (itemName == "Khana" || itemName == "Paani" || itemName == "Dawai" || itemName == "Battery")
        {
            if (suppliesFound.Add(itemName))
            {
                if (suppliesFound.Count >= 4 && !suppliesDone)
                {
                    suppliesDone = true;
                }
                RefreshObjective();
            }
        }
    }

    public void OnDusk()
    {
        duskReached = true;
        RefreshObjective();
    }

    public void OnNightStart()
    {
        nightStarted = true;
        // Definitive lockin evaluation: inside the house with the door
        // locked by nightfall, or the mission is MISSED (game continues).
        if (!lockinDone)
        {
            CheckLockin();
        }
        RefreshObjective();
    }

    public void OnDawn()
    {
        dawnReached = true;
        // Survive only counts if the player is actually inside the house
        // — the same condition GameManager.Survived() uses. Outside at
        // dawn the night takes him (GameOver), so no completion.
        if (!surviveDone && gameManager != null && gameManager.player != null
            && GameManager.IsInsidePlayerHouse(gameManager.player.transform.position))
        {
            surviveDone = true;
        }
        RefreshObjective();
    }

    public string GetEndingKind()
    {
        if (!dawnReached) return "none";
        if (mukhiyaDone && suppliesDone && pujariDone && meeraDone && lockinDone && warningHeeded)
        {
            return "good";
        }
        return "partial";
    }

    // Inside the player house with the door locked.
    private bool CheckLockin()
    {
        if (lockinDone) return true;
        if (gameManager == null || gameManager.player == null || gameManager.playerDoor == null) return false;
        if (GameManager.IsInsidePlayerHouse(gameManager.player.transform.position)
            && gameManager.playerDoor.IsLocked)
        {
            lockinDone = true;
            RefreshObjective();
            return true;
        }
        return false;
    }

    private Transform FindSpeaker(string goName)
    {
        GameObject go = GameObject.Find(goName);
        return (go != null) ? go.transform : null;
    }

    private void RefreshObjective()
    {
        if (gameManager != null)
        {
            gameManager.SetObjective(CurrentObjectiveText);
        }
    }
}
