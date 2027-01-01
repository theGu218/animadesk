using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

internal enum AttentionCue { None, Approach, Welcome }

public sealed partial class AutonomousPetBrain
{
    private long _attentionTime;
    private long? _lastResponse;
    private bool _outside;
    private long? _nearSince;

    private void RecordInteraction(bool wake = false)
    {
        _rhythm.Interact(wake);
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

    internal void SuspendAttention()
    {
        ResetProximity();
        _previousIdle = null;
    }

    // 距离按当前角色尺寸计算。进出用两个半径，停在边界不反复计时。
    private bool Approached(long now, (double X, double Y)? cursor)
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
            if (unchecked(now - _nearSince.Value) >= 1200)
            {
                ResetProximity();
                return true;
            }
        }
        else _nearSince = null;
        return false;
    }

    // 只从站稳的空闲状态发起，跳过忙碌期间的机会。自动回应不刷新 P3 入睡保护。
    internal AttentionCue ObserveAttention(PetSettings settings, long now, (double X, double Y)? cursor,
        long? idleMs = null)
    {
        if (settings.Mode != CompanionMode.Lively || _phase == PetBehaviorPhase.Sleep)
        {
            SuspendAttention();
            return AttentionCue.None;
        }
        bool ready = _phase == PetBehaviorPhase.Idle && CanPlayDaily && !HoldingPose &&
            _seatProgress <= 0 && _followUp == null && !_rhythm.Bedtime;
        if (!ready || !settings.GazeFollowEnabled || settings.ClickThroughEnabled) cursor = null;
        bool near = Approached(now, cursor);
        // 只认连续采样中从长时间空闲到刚恢复输入的变化，错过时不补发。
        long away = _previousIdle ?? 0;
        bool returned = away >= 600_000 && idleMs is >= 0 and < 2000 &&
            unchecked(now - _previousSample) is >= 0 and <= 2000;
        _previousIdle = idleMs;
        _previousSample = now;
        if (!ready || (_lastResponse is long last && unchecked(now - last) < 60_000))
            return AttentionCue.None;
        if (!near && !returned) return AttentionCue.None;
        bool longBreak = !near && away >= 1_800_000;
        if (_random.NextDouble() >= (longBreak ? .85 : .65)) return AttentionCue.None;
        _lastResponse = now;
        bool gentle = Personality.Upset > 0 || Drowsiness >= .5;
        StartDaily(gentle ? DailyGesture.SlowBlink : longBreak
            ? (_random.NextDouble() < .75 ? DailyGesture.Greet : DailyGesture.HappyHop)
            : DailyGesture.HeadTilt);
        return near ? AttentionCue.Approach : AttentionCue.Welcome;
    }
}
