using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>只记本次运行的学习和休息时间，手动选择始终优先。</summary>
internal sealed class StudyRhythm
{
    private double _studyMs;
    private double _breakMs;
    internal bool OnBreak => _breakMs > 0;

    internal void BeginStudy() => _studyMs = 0;

    internal void Advance(PetBehaviorPhase phase, bool holdingPose, double dtMs)
    {
        if (phase == PetBehaviorPhase.Activity)
        {
            if (holdingPose) return;
            // 读书或编程一秒，随后留两秒给其他活动。连点重播不累加多份休息。
            _studyMs += dtMs;
            _breakMs = Math.Max(_breakMs, 2 * _studyMs);
        }
        else
            _breakMs = Math.Max(0, _breakMs - dtMs);
    }
}
