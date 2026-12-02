// layer: game | responsibility: pure selection/arm/pause/crit advance state for melee cheat
namespace Wizard.Cheats.Melee.Logic;

public sealed class ModeState<TKey> where TKey : struct, IEquatable<TKey>
{
    private readonly List<TKey> _selection = new(MeleeTuning.MaxSelection);
    private readonly Dictionary<TKey, long> _outOfRangeSinceMs = new();
    private readonly Dictionary<TKey, long> _pausedUntilMs = new();
    /// <summary>User re-clicked a crit/dead target — allow auto-finish/gib for that id only.</summary>
    private readonly HashSet<TKey> _finishMarked = new();
    private int _failStreak;
    private int _activeIndex;

    public IReadOnlyList<TKey> Selection => _selection;
    public bool Armed => _selection.Count > 0;
    public bool HasActive => _selection.Count > 0;
    public TKey Active => _selection[_activeIndex];
    public int FailStreak => _failStreak;
    public bool IsFinishMarked(TKey id) => _finishMarked.Contains(id);

    /// <summary>
    /// Higher = sooner in the attack queue. Active gets MaxSelection+1; unselected → 0.
    /// </summary>
    public int PriorityOf(TKey id)
    {
        var idx = IndexOf(id);
        if (idx < 0)
            return 0;
        if (idx == _activeIndex)
            return MeleeTuning.MaxSelection + 1;
        return MeleeTuning.MaxSelection - idx;
    }

    /// <param name="markFinish">True when selecting a target that is already crit/dead — enable gib finish.</param>
    public bool Toggle(TKey id, bool markFinish = false)
    {
        var idx = IndexOf(id);
        if (idx >= 0)
        {
            RemoveAt(idx);
            return false;
        }

        if (_selection.Count >= MeleeTuning.MaxSelection)
            return false;

        _selection.Add(id);
        if (markFinish)
            _finishMarked.Add(id);
        if (_selection.Count == 1)
            _activeIndex = 0;
        return true;
    }

    public void Clear()
    {
        _selection.Clear();
        _outOfRangeSinceMs.Clear();
        _pausedUntilMs.Clear();
        _finishMarked.Clear();
        _failStreak = 0;
        _activeIndex = 0;
    }

    public void SetOrder(IReadOnlyList<TKey> ordered)
    {
        if (ordered.Count == 0)
        {
            Clear();
            return;
        }

        _selection.Clear();
        foreach (var id in ordered)
        {
            if (_selection.Count >= MeleeTuning.MaxSelection)
                break;
            if (!_selection.Exists(x => x.Equals(id)))
                _selection.Add(id);
        }

        // Always snap to best-ranked (standing before downed). Finish/gib marks stay in
        // the selection for later, but never override a living peer in attack order.
        _activeIndex = 0;
    }

    public void NotifyInRange(TKey id) => _outOfRangeSinceMs.Remove(id);

    public void NotifyOutOfRange(TKey id, long nowMs)
    {
        if (!_outOfRangeSinceMs.ContainsKey(id))
            _outOfRangeSinceMs[id] = nowMs;

        if (nowMs - _outOfRangeSinceMs[id] >= MeleeTuning.OutOfRangeDropMs)
            Remove(id);
    }

    /// <summary>
    /// When Active is out of range, promote a selected peer that is in range.
    /// Prefers standing peers over downed/finish-marked ones. Returns true when Active changed.
    /// </summary>
    public bool PreferInRange(Func<TKey, bool> inRange, Func<TKey, bool>? isStanding = null)
    {
        if (!HasActive)
            return false;
        if (inRange(Active))
            return false;

        // Pass 1: standing + in range (never jump to a crit body while a living peer is reachable).
        if (isStanding is not null)
        {
            for (var i = 0; i < _selection.Count; i++)
            {
                if (i == _activeIndex)
                    continue;
                if (!isStanding(_selection[i]) || !inRange(_selection[i]))
                    continue;

                _activeIndex = i;
                _failStreak = 0;
                return true;
            }
        }

        // Pass 2: any in-range peer (gib finish when nobody standing is in range).
        for (var i = 0; i < _selection.Count; i++)
        {
            if (i == _activeIndex)
                continue;
            if (!inRange(_selection[i]))
                continue;

            _activeIndex = i;
            _failStreak = 0;
            return true;
        }

        return false;
    }

    public void NotifyCritOrDead(TKey id)
    {
        // Finish-marked (user re-clicked while downed) stay for gib; everyone else drops.
        if (_finishMarked.Contains(id))
        {
            _failStreak = 0;
            return;
        }

        Remove(id);
        _failStreak = 0;
    }

    /// <summary>
    /// If Active is downed and a standing peer is in range, switch — even for finish/gib marks.
    /// Living targets always take attack priority; gib only when no standing peer remains in range.
    /// </summary>
    public bool PreferStanding(Func<TKey, bool> isStanding, Func<TKey, bool> inRange)
    {
        if (!HasActive)
            return false;
        if (isStanding(Active) && inRange(Active))
            return false;

        for (var i = 0; i < _selection.Count; i++)
        {
            if (i == _activeIndex)
                continue;
            if (!isStanding(_selection[i]) || !inRange(_selection[i]))
                continue;

            _activeIndex = i;
            _failStreak = 0;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Among selected peers, pick the best silent-aim target: closer and lower HP.
    /// Score = distance + hpLeft * hpWeight (lower wins). Returns true when Active changed.
    /// </summary>
    public bool PreferCloserLowerHp(Func<TKey, float> distance, Func<TKey, float> hpLeft, float hpWeight = 8f)
    {
        if (_selection.Count <= 1)
            return false;

        var best = _activeIndex;
        var bestScore = float.PositiveInfinity;
        for (var i = 0; i < _selection.Count; i++)
        {
            var id = _selection[i];
            var d = distance(id);
            if (float.IsNaN(d) || float.IsInfinity(d))
                d = 999f;
            var hp = Math.Clamp(hpLeft(id), 0f, 1f);
            var score = d + hp * hpWeight;
            if (score >= bestScore)
                continue;
            bestScore = score;
            best = i;
        }

        if (best == _activeIndex)
            return false;

        _activeIndex = best;
        _failStreak = 0;
        return true;
    }

    public bool IsPaused(TKey id, long nowMs) =>
        _pausedUntilMs.TryGetValue(id, out var until) && nowMs < until;

    public bool CanAttempt(TKey id, long nowMs, bool cadenceReady, bool inRange)
    {
        if (!HasActive || !Active.Equals(id))
            return false;
        if (!cadenceReady || !inRange)
            return false;
        if (IsPaused(id, nowMs))
            return false;
        return true;
    }

    public void OnAttackResult(TKey id, bool success, long nowMs)
    {
        if (success)
        {
            _failStreak = 0;
            _pausedUntilMs.Remove(id);
            return;
        }

        _failStreak++;
        if (_failStreak >= MeleeTuning.RetryFailThreshold)
        {
            _pausedUntilMs[id] = nowMs + MeleeTuning.RetryPauseMs;
            _failStreak = 0;
        }
    }

    public void AdvancePast(TKey id)
    {
        Remove(id);
    }

    private int IndexOf(TKey id)
    {
        for (var i = 0; i < _selection.Count; i++)
        {
            if (_selection[i].Equals(id))
                return i;
        }

        return -1;
    }

    private void Remove(TKey id)
    {
        var idx = IndexOf(id);
        if (idx >= 0)
            RemoveAt(idx);
        _outOfRangeSinceMs.Remove(id);
        _pausedUntilMs.Remove(id);
        _finishMarked.Remove(id);
    }

    private void RemoveAt(int idx)
    {
        _selection.RemoveAt(idx);
        if (_selection.Count == 0)
        {
            _activeIndex = 0;
            return;
        }

        if (_activeIndex > idx)
            _activeIndex--;
        else if (_activeIndex >= _selection.Count)
            _activeIndex = 0;
    }
}
