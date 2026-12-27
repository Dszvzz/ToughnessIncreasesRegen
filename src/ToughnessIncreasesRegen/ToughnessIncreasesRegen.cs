using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.ToughnessIncreasesRegen;

public sealed class ToughnessIncreasesRegenSettings
{	
	[Setting(
        "Enable mod",
        Hint = "Toggles the Toughness and Strength limb regeneration bonus on or off.")]
    public bool Enabled { get; set; } = true;
    
	[Setting(
        "Toughness regeneration bonus (0.1% per point)",
        Hint = "10 = +1.0% limb regeneration speed per Toughness point (100 Toughness = +100% speed / 2x speed).",
        Min = 0,
        Max = 100,
        Step = 1)]
    public int ToughnessBonusTenthsPercent { get; set; } = 15;

    [Setting(
        "Strength regeneration bonus (0.1% per point)",
        Hint = "10 = +1.0% limb regeneration speed per Strength point (100 Strength = +100% speed / 2x speed).",
        Min = 0,
        Max = 100,
        Step = 1)]
    public int StrengthBonusTenthsPercent { get; set; } = 10;

    [Setting(
        "Apply to robotic limbs & Skeletons",
        Hint = "If disabled, only organic flesh limbs receive the Toughness/Strength regeneration bonus.")]
    public bool AffectRobotics { get; set; } = false;
}

public sealed class ToughnessIncreasesRegenMod : IMod
{
    public void Initialize(ModContext c)
    {
        var settings = new ToughnessIncreasesRegenSettings();
        c.AddSettings(settings);

        c.AddSystem(
            "toughness-increases-regen",
            ctx => new ToughnessIncreasesRegenSystem(settings),
            SystemAnchor.Before(StandardParts.Combat)
        );

        c.Log("Toughness increases regeneration rate initialized.");
    }
}

public sealed class ToughnessIncreasesRegenSystem : ITickSystem
{
    // 10 on slider = 0.01f (+1.0% regeneration speed per skill point)
    private const float TenthsPercentToMultiplier = 0.001f;

    // Kenshi vanilla organic heal rate: 1.0% of MaxHp per game-hour at 1.0x race heal rate
    private const float BasePercentPerGameHour = 0.01f;
    private const float SecondsPerGameHour = 3600f;

    private readonly ToughnessIncreasesRegenSettings _settings;

    public ToughnessIncreasesRegenSystem(ToughnessIncreasesRegenSettings settings)
    {
        _settings = settings;
    }

    public void Schedule(World world)
    {
		//Early exit if mod is disabled on the menu
		if (!_settings.Enabled)
        {
            return;
        }
		
        float toughnessRate = _settings.ToughnessBonusTenthsPercent * TenthsPercentToMultiplier;
        float strengthRate = _settings.StrengthBonusTenthsPercent * TenthsPercentToMultiplier;

        if (toughnessRate <= 0f && strengthRate <= 0f)
        {
            return;
        }

        float dt = world.TickSeconds;
        if (dt <= 0f)
        {
            return;
        }

        float baseTickRate = BasePercentPerGameHour * (dt / SecondsPerGameHour);
        bool affectRobotics = _settings.AffectRobotics;
        var table = world.Characters;

        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var cold = table.Cold(slot);
            if (cold is null || cold.Stats is null || cold.Medical is null || cold.Race is null)
            {
                continue;
            }

            var medical = cold.Medical;
            if (medical.Dead)
            {
                continue;
            }

            float toughness = MathF.Max(0f, cold.Stats.ScaledToughness);
            float strength = MathF.Max(0f, cold.Stats.Strength);
            float bonusMultiplier = (toughness * toughnessRate) + (strength * strengthRate);

            if (bonusMultiplier <= 0f)
            {
                continue;
            }

            var parts = medical.Parts;
            int partCount = parts.Count;
            
            // Defer calculating effectiveRate until we confirm at least one limb needs healing
            float effectiveRate = 0f;
            bool rateCalculated = false;

            for (int i = 0; i < partCount; i++)
            {
                var part = parts[i];
                if (part is null || part.Limb != LimbState.Original)
                {
                    continue;
                }

                // Early exit: skip healthy or unbandaged limbs immediately
                bool hasStun = part.Stun > 0f;
                bool hasBandagedCut = part.Bandage > 0f && part.Flesh < part.MaxHp;
                if (!hasStun && !hasBandagedCut)
                {
                    continue;
                }

                if (!affectRobotics && part.IsRobotic(cold.Race))
                {
                    continue;
                }

                float maxHp = part.MaxHp;
                if (maxHp <= 0f)
                {
                    continue;
                }

                if (!rateCalculated)
                {
                    float raceHealRate = MathF.Max(0.1f, cold.Race.HealRate);
                    effectiveRate = raceHealRate * bonusMultiplier * baseTickRate;
                    rateCalculated = true;
                }

                float healAmount = maxHp * effectiveRate;

                // Heal stun damage (Stun counts upward from 0; 0 = no stun damage)
                if (hasStun)
                {
                    part.Stun = MathF.Max(0f, part.Stun - healAmount);
                }

                // Heal bandaged cut damage (Flesh counts down from MaxHp; Bandage tracks bandaged damage)
                if (hasBandagedCut)
                {
                    float fleshMissing = maxHp - part.Flesh;
                    float heal = MathF.Min(healAmount, MathF.Min(fleshMissing, part.Bandage));
                    part.Flesh += heal;
                    part.Bandage -= heal;
                }
            }
        }
    }
}
