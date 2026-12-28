// Assets/Scripts/VoxelEngine/GridSystem/LiquidType.cs
//
// Liquids that grid liquid tanks and liquid pipes can carry. A tank can be
// reconfigured to any of these from its UI (only while empty).

using UnityEngine;

namespace VoxelEngine.Items
{
    public enum LiquidType
    {
        Water = 0,
        CrudeOil = 1,
        RefinedOil = 2,
        LiquidFuel = 3,
        HeavyFuelOil = 4,
        MarineGasOil = 5,
        MarineEngineCoolant = 6,
        // 9.38.0-dev: fractionating-column cuts. Appended (never reordered) so the
        // int values of existing liquids — and every save that stores them — stay put.
        Lpg = 7,
        Naphtha = 8,
        Kerosene = 9,
        Diesel = 10,
        Gasoline = 11,
        // 17.25.0-dev: renewable liquid biofuel pressed from crops, wood chips, and biomass.
        Biofuel = 12,
    }

    public static class LiquidTypeExt
    {
        public static string DisplayName(this LiquidType t) => t switch
        {
            LiquidType.Water               => "Water",
            LiquidType.CrudeOil            => "Crude Oil",
            LiquidType.RefinedOil          => "Refined Oil",
            LiquidType.LiquidFuel          => "Liquid Fuel",
            LiquidType.HeavyFuelOil        => "Heavy Fuel Oil",
            LiquidType.MarineGasOil        => "Marine Gas Oil (MGO)",
            LiquidType.MarineEngineCoolant => "Marine Engine Coolant",
            LiquidType.Lpg                 => "LPG",
            LiquidType.Naphtha             => "Naphtha",
            LiquidType.Kerosene            => "Kerosene",
            LiquidType.Diesel              => "Diesel",
            LiquidType.Gasoline            => "Gasoline",
            LiquidType.Biofuel             => "Biofuel",
            _                              => t.ToString(),
        };

        /// <summary>Tint used for the tank fill gauge.</summary>
        public static Color Color(this LiquidType t) => t switch
        {
            LiquidType.Water               => new Color(0.25f, 0.55f, 0.95f),
            LiquidType.CrudeOil            => new Color(0.12f, 0.10f, 0.08f),
            LiquidType.RefinedOil          => new Color(0.55f, 0.35f, 0.12f),
            LiquidType.LiquidFuel          => new Color(0.95f, 0.65f, 0.15f),
            LiquidType.HeavyFuelOil        => new Color(0.28f, 0.20f, 0.08f),
            LiquidType.MarineGasOil        => new Color(0.85f, 0.80f, 0.30f),
            LiquidType.MarineEngineCoolant => new Color(0.20f, 0.85f, 0.75f),
            LiquidType.Lpg                 => new Color(0.72f, 0.78f, 0.88f),
            LiquidType.Naphtha             => new Color(0.96f, 0.82f, 0.42f),
            LiquidType.Kerosene            => new Color(0.96f, 0.70f, 0.30f),
            LiquidType.Diesel              => new Color(0.80f, 0.48f, 0.14f),
            LiquidType.Gasoline            => new Color(0.98f, 0.74f, 0.16f),
            LiquidType.Biofuel             => new Color(0.52f, 0.86f, 0.22f),
            _                              => new Color(0.5f, 0.5f, 0.5f),
        };

        /// <summary>Density in kg per litre — drives the stored-liquid mass on the ship.</summary>
        public static float DensityKgPerL(this LiquidType t) => t switch
        {
            LiquidType.Water               => 1.0f,
            LiquidType.CrudeOil            => 1.12f,
            LiquidType.RefinedOil          => 0.82f,
            LiquidType.LiquidFuel          => 0.78f,
            LiquidType.HeavyFuelOil        => 0.96f,
            LiquidType.MarineGasOil        => 0.86f,
            LiquidType.MarineEngineCoolant => 1.05f,
            LiquidType.Lpg                 => 0.51f,
            LiquidType.Naphtha             => 0.70f,
            LiquidType.Kerosene            => 0.80f,
            LiquidType.Diesel              => 0.85f,
            LiquidType.Gasoline            => 0.74f,
            LiquidType.Biofuel             => 0.84f,
            _                              => 1.0f,
        };

        /// <summary>Specific combustion energy (MJ per litre) — drives generators, engines, and flare heat recovery.</summary>
        public static float BurnEnergyMJPerL(this LiquidType t) => t switch
        {
            LiquidType.HeavyFuelOil        => 41.0f,
            LiquidType.MarineGasOil        => 38.5f,
            LiquidType.RefinedOil          => 38.0f,
            LiquidType.LiquidFuel          => 39.0f,
            LiquidType.CrudeOil            => 37.0f,
            LiquidType.Diesel              => 36.5f,
            LiquidType.Kerosene            => 35.0f,
            LiquidType.Biofuel             => 34.5f,
            LiquidType.Gasoline            => 32.5f,
            LiquidType.Naphtha             => 31.5f,
            LiquidType.Lpg                 => 26.0f,
            _                              => 0f,
        };

        /// <summary>Freezing / wax-cloud point (°C). Cold planets freeze or wax heavy fractions first.</summary>
        public static float FreezingPointC(this LiquidType t) => t switch
        {
            LiquidType.HeavyFuelOil        => 15f,
            LiquidType.CrudeOil            => -5f,
            LiquidType.Water               => 0f,
            LiquidType.Diesel              => -12f,
            LiquidType.RefinedOil          => -15f,
            LiquidType.MarineGasOil        => -20f,
            LiquidType.Biofuel             => -25f,
            LiquidType.Naphtha             => -35f,
            LiquidType.MarineEngineCoolant => -40f,
            LiquidType.Gasoline            => -45f,
            LiquidType.Kerosene            => -47f,
            LiquidType.Lpg                 => -180f,
            _                              => 0f,
        };

        // ── Residual-fuel viscosity (21.7.0) ────────────────────────────────────
        // One fraction in the game will not pump cold: a heavy residual fuel sets solid
        // around 55 °C and has to be warmed in its tank before it feeds a main at full
        // flow. Everything a hull actually burns - MGO, diesel, kerosene, gasoline, LPG,
        // biofuel, water, coolant - pours at 100% at any temperature, so the mechanic can
        // never surprise a player who did not choose the cheap stuff.

        /// <summary>Pour point of a heavy residual fuel, in °C.</summary>
        public const float HfoPourPointC = 55f;

        /// <summary>Temperature at which a warmed residual fuel reaches full flow.</summary>
        public const float HfoFullFlowC = 64f;

        /// <summary>The trickle a cold residual fuel still delivers. Never zero.</summary>
        public const float HfoColdFlow01 = 0.30f;

        /// <summary>Where a tank heater takes the fluid; it thermostats off here.</summary>
        public const float HfoHeatedTargetC = 68f;

        /// <summary>The hottest anything here drives a tank's fluid - it never boils.</summary>
        public const float HfoMaxTemperatureC = 90f;

        /// <summary>Only a residual fuel needs warming. One line, one owner.</summary>
        public static bool RequiresHeating(this LiquidType t) => t == LiquidType.HeavyFuelOil;

        /// <summary>
        /// How much of a requested draw this liquid delivers at <paramref name="temperatureC"/>:
        /// full flow for every fraction that pours cold, and a viscous 30% trickle at a cold
        /// residual, rising to full flow at <see cref="HfoFullFlowC"/>. Never zero, so a cold
        /// tank slows a ship down instead of stranding it.
        /// </summary>
        public static float Pumpable01(this LiquidType t, float temperatureC)
        {
            if (!t.RequiresHeating()) return 1f;
            if (temperatureC <= HfoPourPointC) return HfoColdFlow01;
            return Mathf.Lerp(HfoColdFlow01, 1f,
                Mathf.InverseLerp(HfoPourPointC, HfoFullFlowC, temperatureC));
        }

        /// <summary>True if this liquid is combustible and can be burned in engines, generators, or flare stacks.</summary>
        public static bool IsCombustible(this LiquidType t) => t switch
        {
            LiquidType.HeavyFuelOil or LiquidType.MarineGasOil or LiquidType.RefinedOil
            or LiquidType.LiquidFuel or LiquidType.CrudeOil or LiquidType.Diesel
            or LiquidType.Kerosene or LiquidType.Gasoline or LiquidType.Naphtha
            or LiquidType.Lpg or LiquidType.Biofuel => true,
            _ => false,
        };
    }
}
