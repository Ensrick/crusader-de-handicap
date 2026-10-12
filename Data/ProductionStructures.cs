// Data/ProductionStructures.cs
//
// PURPOSE: Defines which buildings are subject to production cost scaling, and groups them.
//
// AI AGENT NOTES:
// - Ox tethers (STRUCT_OXEN_BASE) are explicitly excluded.
// - Storage buildings (Armoury, Goodsyard, Granary) are excluded — they don't produce goods.
// - STRUCT_QUARRYPILE is a visual/resource pile, not a placeable building — excluded.
// - Group enum is used to resolve the config exponent hierarchy.
// - Housing (since 1.3.7, GitLab #5): the Hovel (STRUCT_HOVEL, SE Interop/EStructs.cs:11 at v2.8.0
//   and v2.14.1) on request, although it produces no goods. It inherits like the other groups, so
//   at the default settings nothing changes; with a GlobalExponent above 0 hovels scale too.
//
using System.Collections.Generic;
using SHCDESE.Interop;

namespace CrusaderDEHandicap.Data
{
    internal enum ProductionGroup
    {
        Farms,
        FoodWorkshops,
        RawResources,
        EquipmentWorkshops,
        Housing,
    }

    internal static class ProductionStructures
    {
        private static readonly Dictionary<eStructs, ProductionGroup> _buildings =
            new Dictionary<eStructs, ProductionGroup>
        {
            // --- Farms ---
            { eStructs.STRUCT_WHEATFARM,            ProductionGroup.Farms },
            { eStructs.STRUCT_HOPSFARM,             ProductionGroup.Farms },
            { eStructs.STRUCT_APPLEFARM,            ProductionGroup.Farms },
            { eStructs.STRUCT_CATTLEFARM,           ProductionGroup.Farms },
            { eStructs.STRUCT_HUNTERS_HUT,          ProductionGroup.Farms },

            // --- Food Workshops ---
            { eStructs.STRUCT_MILL,                 ProductionGroup.FoodWorkshops },
            { eStructs.STRUCT_BAKERS_WORKSHOP,      ProductionGroup.FoodWorkshops },
            { eStructs.STRUCT_BREWERS_WORKSHOP,     ProductionGroup.FoodWorkshops },
            { eStructs.STRUCT_INN,                  ProductionGroup.FoodWorkshops },

            // --- Raw Resources ---
            { eStructs.STRUCT_WOODCUTTERS_HUT,      ProductionGroup.RawResources },
            { eStructs.STRUCT_QUARRY,               ProductionGroup.RawResources },
            { eStructs.STRUCT_IRON_MINE,            ProductionGroup.RawResources },
            { eStructs.STRUCT_PITCH_DIGGER,         ProductionGroup.RawResources },

            // --- Equipment Workshops ---
            { eStructs.STRUCT_FLETCHERS_WORKSHOP,   ProductionGroup.EquipmentWorkshops },
            { eStructs.STRUCT_BLACKSMITHS_WORKSHOP, ProductionGroup.EquipmentWorkshops },
            { eStructs.STRUCT_ARMOURERS_WORKSHOP,   ProductionGroup.EquipmentWorkshops },
            { eStructs.STRUCT_POLETURNERS_WORKSHOP, ProductionGroup.EquipmentWorkshops },
            { eStructs.STRUCT_TANNERS_WORKSHOP,     ProductionGroup.EquipmentWorkshops },

            // --- Housing ---
            { eStructs.STRUCT_HOVEL,                ProductionGroup.Housing },
        };

        internal static bool IsProduction(eStructs type) => _buildings.ContainsKey(type);

        internal static bool TryGetGroup(eStructs type, out ProductionGroup group) =>
            _buildings.TryGetValue(type, out group);

        internal static IEnumerable<eStructs> All => _buildings.Keys;
    }
}
