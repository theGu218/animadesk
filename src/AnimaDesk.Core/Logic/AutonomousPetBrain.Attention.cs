using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

internal enum AttentionCue { None, Approach, Welcome, Glance, Noticed, WalkCloser }

public sealed partial class AutonomousPetBrain
{
    private long _attentionTime;
    private long? _lastResponse;
    private bool _outside;
    private long? _nearSince;
    private bool _watching;
    private AttentionFrequency _scheduled;
    internal long? NextAttentionAt { get; private set; }

    private void RecordInteraction(bool wake = false)
    {
        _rhythm.Interact(wake);
        _watching = false;
        if (_rhythm.Started) _lastResponse = _attentionTime;
        ResetProximity();
    }

    private void ResetProximity()
    {
        _outside = false;
        _nearSince = null;
    }

    private long? _previousIdle;
    private long _previousSample;
    private DateTime? _previousWall;

    internal void SuspendAttention()
    {
        NextAttentionAt = null;
        _watching = false;
        ResetProximity();
        _previousIdle = null;
        _previousWall = null;
    }

    // 到点先重抽，忙碌或静止时直接跳过，不累计次数。
    private bool AttentionDue(PetSettings settings, long now)
    {
        bool same = NextAttentionAt.HasValue && _scheduled == settings.Attention;
        if (same && now < NextAttentionAt) return false;
        var (min, max) = settings.AttentionMinutes;
        NextAttentionAt = now + (int)((min + (max - min) * _random.NextDouble()) * 60_000);
        _scheduled = settings.Attention;
        return same;
    }

    // 距离按当前角色尺寸计算。进出用两个半径，停在边界不反复计时。
    private bool Approached(long now, (double X, double Y)? cursor, int dwellMs)
    {
        if (cursor is not { } point)
        {
            ResetProximity();
            return false;
        }
        double dx = (point.X - CenterX) / _width;
        double dy = (point.Y - _top) / _height - .5;
        double distance2 = dx * dx + dy * dy;
        if (distance2 >= 1)
        {
            _outside = true;
            _nearSince = null;
        }
        else if (_outside && distance2 <= .65 * .65)
        {
            _nearSince ??= now;
            if (unchecked(now - _nearSince.Value) >= dwellMs)
            {
                ResetProximity();
                return true;
            }
        }
        else _nearSince = null;
        return false;
    }

    private bool CanWalkBothWays => _availableAnimations?.Contains(PetActionState.RunLeft) == true &&
        _availableAnimations.Contains(PetActionState.RunRight);

    // 只在家门口考虑短途往返。鼠标只用于起步选一次目标，返程沿用散步和可取消的后续动作。
    private bool TryWalkCloser((double X, double Y) point)
    {
        if (Nearby is not { } home || !CanWalkBothWays || !home.Screen.ContainsPoint(point.X, point.Y) ||
            Math.Abs(_left - home.HomeLeft) >= 1 || Math.Abs(_top - home.HomeTop) >= 1) return false;
        double dx = point.X - CenterX;
        double distance = Math.Min(_width * .65, Math.Abs(dx) - _width * .8);
        if (distance < 40) return false;
        double target = Math.Clamp(_left + Math.Sign(dx) * distance, home.Bounds.Left, home.Bounds.Right);
        if (Math.Abs(target - _left) < 40 || _random.NextDouble() >= .2) return false;
        StartWalk(target + _width / 2);
        _lastChoice = PetActionState.RunRight;
        _followUp = new(Routine.ReturnHome, 0);
        return true;
    }

    // 只从站稳的空闲状态发起，跳过忙碌期间的机会。自动回应不刷新 P3 入睡保护。
    internal AttentionCue ObserveAttention(PetSettings settings, long now, (double X, double Y)? cursor,
        long? idleMs = null, bool blocked = false)
    {
        if (settings.Mode != CompanionMode.Lively || _phase == PetBehaviorPhase.Sleep)
        {
            SuspendAttention();
            return AttentionCue.None;
        }
        bool due = AttentionDue(settings, now);
        bool free = !blocked && CanPlayDaily && !HoldingPose &&
            _seatProgress <= 0 && _followUp == null && !_rhythm.Bedtime;
        bool ready = free && _phase == PetBehaviorPhase.Idle;
        bool watching = free && _watching && DailyPose?.Kind == DailyGesture.ShyGlance && _queuedDaily == null;
        if ((!ready && !watching) || !settings.GazeFollowEnabled || settings.ClickThroughEnabled) cursor = null;
        bool near = Approached(now, cursor, watching ? 250 : 1200);
        // 认连续采样中从长时间空闲到恢复输入，以及合盖/休眠唤醒（单调时钟与挂钟同时跨越满十分钟）；错过时不补发。
        long sampleGap = unchecked(now - _previousSample);
        long wallGap = _previousWall is DateTime prevWall ? (long)(_clockLocal - prevWall).TotalMilliseconds : 0;
        bool resumedFromSleep = _previousIdle.HasValue && sampleGap >= 600_000 && wallGap >= 600_000;
        long away = resumedFromSleep
            ? Math.Max(_previousIdle ?? 0, Math.Min(sampleGap, wallGap))
            : (_previousIdle ?? 0);
        bool returned = away >= 600_000 && idleMs is >= 0 and < 2000 &&
            (sampleGap is >= 0 and <= 2000 || resumedFromSleep);
        _previousIdle = idleMs;
        _previousSample = now;
        _previousWall = idleMs.HasValue && _rhythm.Started ? _clockLocal : null;
        bool gentle = Personality.Upset > 0 || Drowsiness >= .5;
        if (watching && near)
        {
            _watching = false;
            BlendDaily(!gentle && _random.NextDouble() < .5 ? DailyGesture.HeadTilt : DailyGesture.SlowBlink);
            return AttentionCue.Noticed;
        }
        if (!ready || (_lastResponse is long last && unchecked(now - last) < 60_000))
            return AttentionCue.None;
        if (!near && !returned)
        {
            if (!due || idleMs is not (>= 0 and <= 60_000) ||
                _random.NextDouble() >= (gentle ? .5 : .8)) return AttentionCue.None;
            _lastResponse = now;
            if (!gentle && settings.Choice == ParkingChoice.Nearby && cursor is { } point && TryWalkCloser(point))
                return AttentionCue.WalkCloser;
            bool glance = gentle || _random.NextDouble() < .8;
            StartDaily(glance ? DailyGesture.ShyGlance : DailyGesture.Greet);
            _watching = glance;
            return AttentionCue.Glance;
        }
        bool longBreak = !near && away >= 1_800_000;
        if (_random.NextDouble() >= (longBreak ? .85 : .65)) return AttentionCue.None;
        _lastResponse = now;
        StartDaily(gentle ? DailyGesture.SlowBlink : longBreak
            ? (_random.NextDouble() < .75 ? DailyGesture.Greet : DailyGesture.HappyHop)
            : DailyGesture.HeadTilt);
        return near ? AttentionCue.Approach : AttentionCue.Welcome;
    }
}
