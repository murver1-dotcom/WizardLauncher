// layer: game | responsibility: predict hits-to-crit (alive) or hits-to-gib (crit/dead); refresh on weapon swap
using Content.Shared.Mobs;
using Robust.Shared.GameObjects;
using Wizard.Cheats.Melee.Logic;

namespace Wizard.Cheats.Melee;

internal static class TargetHitFeedback
{
    private static EntityUid? _watching;
    private static string? _weaponKey;
    private static float _lastDamage;
    private static float _lastBlunt;
    private static float _sampleHitDamage;
    private static float _lastHitPercent;
    private static int? _hitsRemaining;
    private static bool _hasRealSample;
    private static bool _gibMode;
    private static string? _logLine;
    private static double _hitFlashUntilRt;

    public static float LastHitPercent => _lastHitPercent;
    public static int? HitsRemaining => _hitsRemaining;
    public static bool GibMode => _gibMode;

    /// <summary>RealTime seconds until hit-flash on target brackets ends.</summary>
    public static double HitFlashUntilRt => _hitFlashUntilRt;

    public static void Clear()
    {
        _watching = null;
        _weaponKey = null;
        _lastDamage = 0f;
        _lastBlunt = 0f;
        _sampleHitDamage = 0f;
        _lastHitPercent = 0f;
        _hitsRemaining = null;
        _hasRealSample = false;
        _gibMode = false;
        _logLine = null;
        _hitFlashUntilRt = 0;
    }

    /// <summary>Structured combat panel fields (existing predictions — no new formulas).</summary>
    public readonly record struct CombatSnapshot(
        string Name,
        float HpFraction,
        bool GibMode,
        float? DamagePerHitPercent,
        int? HitsRemaining,
        bool CritReady,
        bool Approximate);

    public static bool TryGetCombatSnapshot(EntityUid target, out CombatSnapshot snap)
    {
        snap = default;
        if (!MeleeHost.State.HasActive || !MeleeHost.State.Active.Equals(target))
            return false;
        if (_watching is not { } watch || !watch.Equals(target))
            return false;

        var name = MeleeWorld.NameOf(target);
        float hpFrac;
        if (_gibMode)
            hpFrac = Math.Clamp(MeleeWorld.DamageRemainingToGib(target) / MeleeWorld.DefaultGibBluntThreshold, 0f, 1f);
        else
            hpFrac = MeleeWorld.HpLeft(target);

        float? dmgPct = _lastHitPercent > 0.05f ? _lastHitPercent : null;
        var hits = _hitsRemaining;
        var critReady = hits is 0;
        var approx = !_hasRealSample && dmgPct is not null;

        snap = new CombatSnapshot(name, hpFrac, _gibMode, dmgPct, hits, critReady, approx);
        return true;
    }

    public static void Tick(EntityUid player, EntityUid target)
    {
        var state = MeleeWorld.ReadMobState(target);
        var gibMode = state is MobState.Critical or MobState.Dead;

        string? weaponKey = null;
        float predicted = 0f;
        if (MeleeWorld.TryReadWeapon(player, out var weapon))
        {
            weaponKey = $"{weapon.Proto}|gun={weapon.IsFirearmHeld}|uid={weapon.WeaponUid}|gib={gibMode}";
            predicted = gibMode
                ? MeleeWorld.EstimateGibHitDamage(player, target, weapon)
                : MeleeWorld.EstimateHitDamage(player, target, weapon);
        }

        float pool;
        float hpLeftFrac;
        if (gibMode)
        {
            pool = MeleeWorld.DefaultGibBluntThreshold;
            hpLeftFrac = Math.Clamp(MeleeWorld.DamageRemainingToGib(target) / pool, 0f, 1f);
        }
        else
        {
            var thr = MeleeWorld.CritThreshold(target);
            if (thr is not { } crit || crit <= 0f)
            {
                Clear();
                return;
            }

            pool = crit;
            // Same % the HUD shows (remaining to crit), not absolute HP points.
            hpLeftFrac = HitToCrit.HpLeft(MeleeWorld.TotalDamage(target), crit);
        }

        var targetChanged = _watching is not { } cur || !cur.Equals(target);
        var weaponChanged = !string.Equals(_weaponKey, weaponKey, StringComparison.Ordinal);
        var modeChanged = _gibMode != gibMode;

        if (targetChanged || modeChanged)
        {
            _watching = target;
            _gibMode = gibMode;
            _lastDamage = MeleeWorld.TotalDamage(target);
            _lastBlunt = MeleeWorld.BluntDamage(target);
            _hasRealSample = false;
            _lastHitPercent = 0f;
            _weaponKey = weaponKey;
            ApplyPrediction(hpLeftFrac, predicted, pool, forceLog: true);
            // #region agent log
            EspDebugLog.HitOnce(
                $"{target}|{state}|{weaponKey}",
                "A",
                "TargetHitFeedback.cs:acquire",
                "target acquire/mode change",
                "{\"mob\":\"" + state +
                "\",\"gibMode\":" + (gibMode ? "true" : "false") +
                ",\"totalDmg\":" + _lastDamage.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"blunt\":" + _lastBlunt.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"pool\":" + pool.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"hpLeftFrac\":" + hpLeftFrac.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"predicted\":" + predicted.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"hits\":" + (_hitsRemaining?.ToString() ?? "null") +
                ",\"hitPct\":" + _lastHitPercent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"weapon\":\"" + (weaponKey ?? "") + "\"}");
            // #endregion
            return;
        }

        if (weaponChanged)
        {
            _weaponKey = weaponKey;
            _hasRealSample = false;
            _lastHitPercent = 0f;
            _lastDamage = MeleeWorld.TotalDamage(target);
            _lastBlunt = MeleeWorld.BluntDamage(target);
            ApplyPrediction(hpLeftFrac, predicted, pool, forceLog: true);
            return;
        }

        // Real hit: total damage and/or blunt progressed → convert delta to % of pool.
        var totalNow = MeleeWorld.TotalDamage(target);
        var bluntNow = MeleeWorld.BluntDamage(target);
        var deltaTotal = totalNow - _lastDamage;
        var deltaBlunt = bluntNow - _lastBlunt;
        _lastDamage = totalNow;
        _lastBlunt = bluntNow;

        var delta = gibMode ? deltaBlunt : deltaTotal;
        // Gib: ignore slash-only / tiny blunt samples (was −0.1% → ~1000 to gib).
        var meaningful = gibMode
            ? deltaBlunt >= MeleeWorld.MinMeaningfulGibBlunt
            : deltaTotal > 0.05f;
        if (meaningful)
        {
            _hasRealSample = true;
            _sampleHitDamage = gibMode ? deltaBlunt : delta;
            _lastHitPercent = HitToCrit.HitPercent(_sampleHitDamage, pool);
            _hitsRemaining = HitToCrit.HitsRemainingFromPercent(hpLeftFrac, _lastHitPercent);
            try
            {
                _hitFlashUntilRt = Robust.Shared.IoC.IoCManager.Resolve<Robust.Shared.Timing.IGameTiming>()
                    .RealTime.TotalSeconds + 0.100;
            }
            catch
            {
                // timing unavailable
            }

            LogLine(target, predicted: false);
            return;
        }

        if (!_hasRealSample)
        {
            ApplyPrediction(hpLeftFrac, predicted, pool, forceLog: false);
            return;
        }

        _hitsRemaining = HitToCrit.HitsRemainingFromPercent(hpLeftFrac, _lastHitPercent > 0.05f
            ? _lastHitPercent
            : HitToCrit.HitPercent(_sampleHitDamage, pool));
    }

    /// <summary>NAKI pill above active target — remaining %, per-hit, hits to crit/gib.</summary>
    public static bool TryFormatHud(
        EntityUid target,
        out string title,
        out string subtitle,
        out Robust.Shared.Maths.Color accent)
    {
        title = "";
        subtitle = "";
        accent = NakiTheme.StatusOn;
        if (!MeleeHost.State.HasActive || !MeleeHost.State.Active.Equals(target))
            return false;

        var watching = _watching is { } watch && watch.Equals(target);
        var name = MeleeWorld.NameOf(target);
        if (_gibMode)
        {
            var left = Math.Clamp(MeleeWorld.DamageRemainingToGib(target) / MeleeWorld.DefaultGibBluntThreshold, 0f, 1f);
            title = $"{name}  gib {left * 100f:0.#}%";
            accent = NakiTheme.StatusBad;
        }
        else
        {
            var hpLeft = MeleeWorld.HpLeft(target);
            title = $"{name}  HP {hpLeft * 100f:0.#}%";
            var state = MeleeWorld.ReadMobState(target);
            accent = state switch
            {
                MobState.Critical => NakiTheme.StatusWarn,
                MobState.Dead => NakiTheme.StatusBad,
                _ => NakiTheme.StatusOn,
            };
        }

        subtitle = "";
        if (watching)
        {
            var suffix = FormatSuffix();
            if (!string.IsNullOrWhiteSpace(suffix))
                subtitle = suffix.TrimStart(' ', '·');
        }

        return true;
    }

    public static string? FormatSuffix()
    {
        if (_hitsRemaining is null && _sampleHitDamage <= 0.01f)
            return null;

        var hits = _hitsRemaining is { } n ? n.ToString() : "?";
        var goal = _gibMode ? "gib" : "crit";

        if (_gibMode && _sampleHitDamage < MeleeWorld.MinMeaningfulGibBlunt)
            return " · no blunt (can't gib)";

        if (_hasRealSample && _lastHitPercent > 0.05f)
            return $" · last −{_lastHitPercent:0.#}% · ~{hits} to {goal}";

        if (_lastHitPercent > 0.05f)
            return $" · ~{_lastHitPercent:0.#}%/hit · ~{hits} to {goal}";

        return $" · ~{hits} to {goal}";
    }

    private static void ApplyPrediction(float hpLeftFrac, float predicted, float pool, bool forceLog)
    {
        if (predicted <= 0.01f || pool <= 0.01f)
        {
            _sampleHitDamage = 0f;
            _hitsRemaining = null;
            if (forceLog)
                _logLine = null;
            return;
        }

        _sampleHitDamage = predicted;
        _lastHitPercent = HitToCrit.HitPercent(predicted, pool);
        _hitsRemaining = HitToCrit.HitsRemainingFromPercent(hpLeftFrac, _lastHitPercent);
        if (_watching is { } target)
            LogLine(target, predicted: true, forceLog);
    }

    private static void LogLine(EntityUid target, bool predicted, bool forceLog = false)
    {
        var hits = _hitsRemaining is { } n ? n.ToString() : "?";
        var goal = _gibMode ? "gib" : "crit";
        string line;
        if (_gibMode && predicted && _sampleHitDamage <= 0.01f)
            line = $"est: {MeleeWorld.NameOf(target)} no blunt — can't gib (slash severs parts)";
        else if (predicted)
            line = $"est: {MeleeWorld.NameOf(target)} ~{_lastHitPercent:0.#}%/hit · ~{hits} to {goal}";
        else
            line = $"hit: {MeleeWorld.NameOf(target)} −{_lastHitPercent:0.#}% · ~{hits} to {goal}";

        if (!forceLog && string.Equals(_logLine, line, StringComparison.Ordinal))
            return;
        _logLine = line;
        MeleeHost.Log(line);
    }
}
