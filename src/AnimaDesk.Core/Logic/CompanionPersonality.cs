using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

internal enum CompanionMood { Calm, Content, Sleepy, Upset }
internal enum CompanionMoment { Pat, Reading, Coding, Yawn, Welcome }

/// <summary>短期情绪和说话间隔只存在于本次运行。调用方提供本地小时与单调时钟。</summary>
internal sealed class CompanionPersonality
{
    private long? _lastPat;
    private readonly Queue<long> _pokes = new(4);
    private long? _upsetAt;
    private int _upsetDuration;
    private long? _comfortedAt;
    private long? _lastLine;
    private long? _lastUnprompted;
    private readonly int[] _indices = new int[Enum.GetValues<CompanionMoment>().Length];
    internal bool IsNight { get; private set; }
    internal double Joy { get; private set; }
    internal double Upset { get; private set; }
    // 只用于概括当前表现。作息和动作选择分别读取时间与心情。
    internal CompanionMood Mood => Upset > 0 ? CompanionMood.Upset : Joy > 0 ? CompanionMood.Content :
        IsNight ? CompanionMood.Sleepy : CompanionMood.Calm;
    internal int StudyBalance { get; private set; }
    internal event Action? Patted;

    internal void Update(PetSettings settings, int hour, long now)
    {
        StudyBalance = settings.RememberStudy ? settings.StudyBalance : 0;
        IsNight = hour is >= 23 or < 6;
        UpdateFeelings(now);
    }

    private void UpdateFeelings(long now)
    {
        Joy = _lastPat is long pat ? Math.Clamp(1 - unchecked(now - pat) / 90_000.0, 0, 1) : 0;
        if (_upsetAt is not long start) return;
        Upset = Math.Clamp(1 - unchecked(now - start) / (double)_upsetDuration, 0, 1);
        if (_comfortedAt is long comfort)
            Upset *= Math.Clamp(1 - unchecked(now - comfort) / 6000.0, 0, 1);
        if (Upset <= 0) _upsetAt = _comfortedAt = null;
    }

    // 只保留最近十秒的戳身时间。委屈期间再戳不续时，也不积攒下一轮。
    internal DailyGesture? Poke(long now, Random random)
    {
        UpdateFeelings(now);
        if (Upset > 0) return null;
        while (_pokes.TryPeek(out var first) && unchecked(now - first) > 10_000) _pokes.Dequeue();
        _pokes.Enqueue(now);
        if (_pokes.Count < 4) return random.Next(2) == 0 ? DailyGesture.HeadTilt : DailyGesture.WingFlick;
        _pokes.Clear();
        _lastPat = null;
        Joy = 0;
        _upsetAt = now;
        _upsetDuration = random.Next(30_000, 90_001);
        Upset = 1;
        return DailyGesture.Droop;
    }

    internal void Pat(long now)
    {
        _pokes.Clear();
        UpdateFeelings(now);
        if (Upset > 0) _comfortedAt ??= now;
        else
        {
            _lastPat = now;
            Joy = 1;
        }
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
            CompanionMoment.Welcome => ["嗨，我在这儿。", "嗯，我陪着你。"],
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
