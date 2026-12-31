using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>只记本次运行的学习和休息时间，手动选择始终优先。</summary>
internal sealed class StudyRhythm
{
    private double _studyMs;
    private double _breakMs;
    private double _unwindMs;
    private double _restRatio;
    internal bool OnBreak => _breakMs > 0;
    internal bool Unwinding => _unwindMs > 0;

    internal void BeginStudy()
    {
        _studyMs = 0;
        _restRatio = 2;
    }

    internal void Advance(PetBehaviorPhase phase, bool holdingPose, double dtMs, Random random)
    {
        if (phase == PetBehaviorPhase.Activity)
        {
            if (holdingPose) return;
            // 真正读了一会儿才决定本轮休息长短，避免点播预览改变后续动作的随机顺序。
            const double settledMs = 4000;
            if (_studyMs < settledMs && _studyMs + dtMs >= settledMs)
                _restRatio = 1.6 + 1.8 * random.NextDouble();
            _studyMs += dtMs;
            if (_studyMs >= settledMs) _unwindMs = Math.Min(12_000, _studyMs);
            _breakMs = Math.Max(_breakMs, _restRatio * _studyMs);
        }
        else
        {
            _breakMs = Math.Max(0, _breakMs - dtMs);
            _unwindMs = Math.Max(0, _unwindMs - dtMs);
        }
    }
}
