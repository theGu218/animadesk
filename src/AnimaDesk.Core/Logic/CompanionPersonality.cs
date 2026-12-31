using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

internal enum CompanionMood { Calm, Content, Sleepy }
internal enum CompanionMoment { Pat, Reading, Coding, Yawn }

/// <summary>短期情绪和说话间隔只存在于本次运行。调用方提供本地小时与单调时钟。</summary>
internal sealed class CompanionPersonality
{
    private long? _lastPat;
    private long? _lastLine;
    private long? _lastUnprompted;
    private readonly int[] _indices = new int[4];
    internal CompanionMood Mood { get; private set; }
    internal int StudyBalance { get; private set; }
    internal event Action? Patted;

    internal void Update(PetSettings settings, int hour, long now)
    {
        StudyBalance = settings.RememberStudy ? settings.StudyBalance : 0;
        Mood = Within(now, _lastPat, 90_000) ? CompanionMood.Content :
            hour is >= 23 or < 6 ? CompanionMood.Sleepy : CompanionMood.Calm;
    }

    internal void Pat(long now)
    {
        _lastPat = now;
        Mood = CompanionMood.Content;
        Patted?.Invoke();
    }

    internal string? TryLine(PetSettings settings, CompanionMoment moment, long now)
    {
        if (!settings.BubblesEnabled || Within(now, _lastLine, 120_000)) return null;
        if (moment != CompanionMoment.Pat)
        {
            if (settings.Mode == CompanionMode.Quiet || Within(now, _lastUnprompted, 420_000)) return null;
            _lastUnprompted = now;
        }
        _lastLine = now;
        string[] lines = moment switch
        {
            CompanionMoment.Pat => ["嗯……再一会儿。", "你的手好暖。", "我在呢。"],
            CompanionMoment.Reading => ["这页，慢慢看吧。", "我陪你看一会儿。"],
            CompanionMoment.Coding => ["这一行，我陪你想。", "不急，慢慢来。"],
            _ => ["让我眯一小会儿……", "唔，有点困了。"]
        };
        int index = (int)moment;
        string line = lines[_indices[index]];
        _indices[index] = (_indices[index] + 1) % lines.Length;
        return line;
    }

    // 单调时钟即使跨过 long 上界，短间隔的差值仍正确。
    private static bool Within(long now, long? last, int intervalMs) =>
        last.HasValue && unchecked(now - last.Value) < intervalMs;
}
