// Data/UpkeepUnits.cs
//
// PURPOSE: Defines which units are subject to army upkeep billing.
//
// AI AGENT NOTES:
// - All Military units (Recruitable + SiegeEquipment) are included EXCEPT CHIMP_TYPE_ARAB_SLAVE.
// - Workers, animals, special units, and lords are never included.
// - Uses HashSet for O(1) lookup.
//
using System.Collections.Generic;
using SHCDESE.Interop;

namespace CrusaderDEHandicap.Data
{
    internal static class UpkeepUnits
    {
        private static readonly HashSet<eChimps> _upkeepSet = new HashSet<eChimps>
        {
            // Crusader (Barracks)
            eChimps.CHIMP_TYPE_ARCHER,
            eChimps.CHIMP_TYPE_SPEARMAN,
            eChimps.CHIMP_TYPE_PIKEMAN,
            eChimps.CHIMP_TYPE_MACEMAN,
            eChimps.CHIMP_TYPE_XBOWMAN,
            eChimps.CHIMP_TYPE_SWORDSMAN,
            eChimps.CHIMP_TYPE_KNIGHT,

            // Arab Mercenaries — CHIMP_TYPE_ARAB_SLAVE intentionally excluded
            eChimps.CHIMP_TYPE_ARAB_BOW,
            eChimps.CHIMP_TYPE_ARAB_SLINGER,
            eChimps.CHIMP_TYPE_ARAB_ASSASIN,
            eChimps.CHIMP_TYPE_ARAB_HORSEMAN,
            eChimps.CHIMP_TYPE_ARAB_SWORDSMAN,
            eChimps.CHIMP_TYPE_ARAB_GRENADIER,

            // Bedouin Mercenaries
            eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER,
            eChimps.CHIMP_TYPE_BEDOUIN_SAPPER,
            eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER,
            eChimps.CHIMP_TYPE_BEDOUIN_HEAVY_CAMEL,
            eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER,
            eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH,
            eChimps.CHIMP_TYPE_BEDOUIN_HEALER,
            eChimps.CHIMP_TYPE_BEDOUIN_AMBUSHER,

            // Support (Engineer's Guild)
            eChimps.CHIMP_TYPE_ENGINEER,
            eChimps.CHIMP_TYPE_LADDERMAN,
            eChimps.CHIMP_TYPE_TUNNELER,

            // Religious
            eChimps.CHIMP_TYPE_MONK,

            // Siege Equipment
            eChimps.CHIMP_TYPE_CATAPULT,
            eChimps.CHIMP_TYPE_TREBUCHET,
            eChimps.CHIMP_TYPE_MANGONEL,
            eChimps.CHIMP_TYPE_BATTERING_RAM,
            eChimps.CHIMP_TYPE_SIEGE_TOWER,
            eChimps.CHIMP_TYPE_PORTABLE_SHIELD,
            eChimps.CHIMP_TYPE_BALLISTA,
            eChimps.CHIMP_TYPE_ARAB_BALLISTA,
        };

        internal static bool IsUpkeepUnit(eChimps type) => _upkeepSet.Contains(type);

        internal static IEnumerable<eChimps> All => _upkeepSet;
    }
}
