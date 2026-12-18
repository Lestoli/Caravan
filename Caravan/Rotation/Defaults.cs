using System.Collections.Generic;

namespace Rotation;

/// <summary>
/// Built-in priority lists. Buttons the character has not learned yet are skipped, so one list covers every level.
/// These are sensible general lists, not yet tuned against top logs.
/// </summary>
public static class Defaults
{
    public static readonly Dictionary<string, string> Jobs = new()
    {
        ["PLD"] = """
            Iron Will | self lacks Iron Will
            Sentinel | targeted & hp < 40
            Rampart | targeted & hp < 60
            Sheltron | targeted & hp < 85
            Fight or Flight | combat > 2
            Requiescat | self has Fight or Flight
            Circle of Scorn | near 1
            Spirits Within
            Confiteor | lit
            Holy Spirit | self has Divine Might
            Atonement | lit
            Prominence | lit & near 3
            Total Eclipse | near 3
            Goring Blade | lit
            Rage of Halone | lit
            Riot Blade | lit
            Fast Blade
            Shield Lob
            """,
        ["WAR"] = """
            Defiance | self lacks Defiance
            Vengeance | targeted & hp < 40
            Rampart | targeted & hp < 60
            Thrill of Battle | targeted & hp < 60
            Raw Intuition | targeted & hp < 85
            Equilibrium | hp < 50
            Berserk | combat > 2
            Infuriate | self lacks Nascent Chaos & self lacks Inner Release
            Upheaval
            Onslaught | self has Surging Tempest
            Primal Rend | lit
            Steel Cyclone | near 3
            Inner Beast
            Mythril Tempest | lit & near 3
            Overpower | near 3
            Storm's Eye | lit & self lacks Surging Tempest 10
            Storm's Path | lit
            Maim | lit
            Heavy Swing
            Tomahawk
            """,
        ["WHM"] = """
            Swiftcast | dead ally
            Raise | dead ally
            Benediction | ally hp < 25
            Tetragrammaton | ally hp < 55
            Afflatus Solace | ally hp < 60
            Cure II | ally hp < 50
            Cure | ally hp < 60
            Afflatus Rapture | allies 3 hp < 70
            Medica | allies 3 hp < 65
            Regen | ally hp < 85 & ally lacks Regen
            Lucid Dreaming | mp < 70
            Presence of Mind | combat > 2
            Assize
            Afflatus Misery
            Aero | target lacks Aero/Aero II/Dia 3 & target hp > 10
            Holy | near 3
            Stone
            """,
        ["SCH"] = """
            Summon Eos | no pet
            Swiftcast | dead ally
            Resurrection | dead ally
            Aetherflow | combat > 1
            Lustrate | ally hp < 50
            Excogitation | ally hp < 70
            Whispering Dawn | allies 2 hp < 80
            Indomitability | allies 3 hp < 65
            Adloquium | ally hp < 45
            Physick | ally hp < 60
            Succor | allies 3 hp < 60
            Lucid Dreaming | mp < 70
            Chain Stratagem | combat > 2
            Energy Drain | combat > 20
            Bio | target lacks Bio/Bio II/Biolysis 3 & target hp > 10
            Art of War | near 3
            Ruin
            """,
        ["SMN"] = """
            Summon Carbuncle | no pet
            Physick | ally hp < 35
            Searing Light | combat > 2
            Energy Drain
            Fester
            Enkindle Bahamut
            Astral Flow
            Aethercharge
            Summon Ruby
            Summon Topaz
            Summon Emerald
            Precious Brilliance | aoe 3
            Gemshine
            Outburst | aoe 3
            Ruin
            """,
        ["BLM"] = """
            Manafont | astral & mp < 10
            Blizzard III | astral & mp < 16
            Fire III | umbral & mp > 95
            Transpose | astral & mp < 16
            Transpose | umbral & mp > 95
            Thunder | lit & target lacks Thunder/Thunder III/High Thunder 3 & target hp > 10
            Fire III | lit & astral
            Despair | astral & mp < 24
            Fire IV | astral
            Fire | astral
            Blizzard IV | umbral
            Blizzard | umbral
            Fire | mp > 30
            Blizzard
            """,
        ["BRD"] = """
            Raging Strikes | combat > 2
            Battle Voice | self has Raging Strikes
            Barrage | self has Raging Strikes
            The Wanderer's Minuet | combat > 1
            Mage's Ballad | combat > 1
            Army's Paeon | combat > 1
            Empyreal Arrow
            Sidewinder
            Bloodletter
            Iron Jaws | target has Caustic Bite/Venomous Bite & target lacks Caustic Bite/Venomous Bite 6
            Venomous Bite | target lacks Venomous Bite/Caustic Bite 3 & target hp > 10
            Windbite | target lacks Windbite/Stormbite 3 & target hp > 10
            Straight Shot | lit
            Quick Nock | aoe 3
            Heavy Shot
            """,
        ["DRG"] = """
            Lance Charge | combat > 2
            Battle Litany | self has Lance Charge
            Geirskogul
            Jump
            Mirage Dive | lit
            Dragonfire Dive
            Doom Spike | near 3
            Drakesbane | lit
            Fang and Claw | lit
            Wheeling Thrust | lit
            Chaos Thrust | lit
            Full Thrust | lit
            Disembowel | lit & self lacks Power Surge 10
            Vorpal Thrust | lit
            True Thrust
            Piercing Talon
            """,
        ["MNK"] = """
            Riddle of Fire | combat > 2
            Brotherhood | self has Riddle of Fire
            Steel Peak
            Arm of the Destroyer | near 3
            Snap Punch | lit
            Demolish | lit
            True Strike | lit
            Twin Snakes | lit
            Dragon Kick | lit
            Bootshine
            """,
        ["NIN"] = """
            Mug | combat > 2
            Assassinate
            Bhavacakra
            Death Blossom | near 3
            Aeolian Edge | lit
            Gust Slash | lit
            Spinning Edge
            Throwing Dagger
            """,
    };
}
