using System.Collections.Generic;

namespace DOL.GS.Quests;

// Issue 1213: epic steps that close a few levels after they open, and a Midgard step that accepts only one of the two
// starts. EpicChainLinks applies both in memory as it reads the quest rows (behind the same epic_chains_linked
// switch), each only while the row still holds the released value below; the world database is never written.
//
// Read from a 1.2.3-era world (main ccd5928, 2026-12-13). Every row here is a classic class quest that a later step of
// the same class needs, so once its window closed the chain could only go on through "/epic done": a Thane or Skald
// who reached 20 before visiting the trainer was never offered The Red Dagger 15, while Genlu Edrill's 20 stayed open.
// The other epic steps of these lines are offered up to level 50. Short-window classic quests that no later step
// needs are left as released, since nothing dead-ends on them: Rasczel's Nose (Skald, 11-11), Hill Cat Hunt (11-14),
// Hunt for Dorga (11-17), Jewel Hunt (11-16) and the generic quests and kill tasks.
public static class EpicStepWindows
{
    /// <summary>The MaxLevel these steps open to: the one every other step of their chains has.</summary>
    public const byte OpenTo = 50;

    /// <summary>Quest ID -> the MaxLevel it was released with.</summary>
    public static readonly IReadOnlyDictionary<int, byte> Released = Build();

    /// <summary>
    /// Quest ID, the released QuestDependency, and the one that also accepts the other start. The Red Dagger 15
    /// (Jordheim) needs Traveler's Way, the Jordheim 7; a character who started in Aegirhamn did Helping Dalea and Dark
    /// Essence instead and was offered Traveler's Way by their trainer in place of the 15. Now either start's quest
    /// counts: Traveler's Way, or that class's Dark Essence (which needs Helping Dalea). The Warrior's 15 (21065) is
    /// left alone: no Helping Dalea is given to Warriors, so they can't take Dark Essence.
    /// </summary>
    public static readonly IReadOnlyList<(int Id, string Released, string Routed)> Routes = new[]
    {
        (21066, "Traveler's Way", "#20983/21024"), // Berserker (Hodr): Traveler's Way 20983, Dark Essence 21024
        (21067, "Traveler's Way", "#20993/21025"), // Thane (Frode): Traveler's Way 20993, Dark Essence 21025
        (21068, "Traveler's Way", "#20991/21026"), // Skald (Sven): Traveler's Way 20991, Dark Essence 21026
        (21069, "Traveler's Way", "#20988/21027"), // Savage (Pirkko): Traveler's Way 20988, Dark Essence 21027
    };

    private static Dictionary<int, byte> Build()
    {
        var released = new Dictionary<int, byte>();
        void Add(byte maxLevel, params int[] ids)
        {
            foreach (int id in ids)
                released[id] = maxLevel;
        }
        // Midgard: The Red Dagger 15 (Warrior, Berserker, Thane, Skald, Savage), 15-19; the 20, 25, 30 and 43 need it.
        Add(19, 21065, 21066, 21067, 21068, 21069);
        // Midgard: Darksong's Dirge (classes 26 and 28), 11-15; Wisdom of Time 21093 / 21094 needs it.
        Add(15, 21021, 21022);
        // Albion: Fortune of Few (classes 2, 3, 10, 5), 11-16; Legend of the Lake 15 needs it.
        Add(16, 20163, 20164, 20165, 20166);
        // Albion: Legend of the Lake 15 (classes 2, 3, 10, 5), 15-19; the class lines' 20s need it.
        Add(19, 21288, 21289, 21290, 21291);
        // Albion: Wisdom (classes 7, 8, 4), 11-11; 21310-21312 need it.
        Add(11, 20498, 20499, 20500);
        // Hibernia: Connla's Well (classes 50, 46, 44, 40), 11-20; 20743-20746 need it.
        Add(20, 20228, 20229, 20230, 20231);
        // Hibernia: Strange Matters Indeed (classes 45, 41, 48, 49), 7-14; 20239-20242 need it.
        Add(14, 20251, 20252, 20253, 20254);
        return released;
    }
}
