using AnimaDesk.Core.Models;

namespace AnimaDesk.Core.Logic;

/// <summary>
/// 精灵图时间轴播放器：按帧时长精确推进动画，支持循环取模与一次性动作自动回 Idle。
/// 与渲染层彻底解耦，只负责「当前应显示哪一帧」这一纯逻辑。
/// </summary>
public sealed class SpriteTimelinePlayer
{
    private readonly CharacterManifest _manifest;
    private int _frameIndex;
    // 当前帧已经消耗的毫秒数（0 <= _elapsedInFrame < 当前帧时长）。
    private double _elapsedInFrame;
    private const double OpenWingFrameMs = 25;
    private double _openingMs;
    private int _foldAtLaunch;
    private int OpeningIndex => _foldAtLaunch + (int)Math.Ceiling(_openingMs / OpenWingFrameMs);

    // 单次过渡可借用别的动作帧，完成事件仍属于当前状态。切换状态时统一清除。
    private SpriteAnimationSpec? _segment;
    // 记住从哪一帧滑入降落。中途反向时原路展开，返回同一个悬停姿势。
    private (int Hover, int Entry)? _landingOrigin;

    // 旧角色包没有独立起飞段，继续倒放收翅。
    internal void OpenWings()
    {
        if (CurrentState != PetActionState.Fly || _frameIndex != 0 || _segment != null) return;
        var fly = _manifest.Animations[CurrentState];
        if (fly.TakeoffFrames is { Count: > 0 } takeoff)
        {
            _segment = new SpriteAnimationSpec { Sheet = fly.Sheet, Frames = takeoff };
            _elapsedInFrame = 0;
            return;
        }
        if (_manifest.Id != "gpt-dragon" ||
            !_manifest.Animations.TryGetValue(PetActionState.Land, out var fold) ||
            fold.LandingFrames is not { Length: > 0 } map || (uint)map[0] >= fold.Frames.Count) return;
        _foldAtLaunch = map[0];
        _openingMs = (fold.Frames.Count - 1 - _foldAtLaunch) * OpenWingFrameMs;
    }

    internal void CancelOpening()
    {
        _openingMs = 0;
        if (_segment == null || CurrentState != PetActionState.Fly) return;
        _segment = null;
        _landingOrigin = null;
        _frameIndex = 0;
        _elapsedInFrame = 0;
    }
    // 原画一个步态周期 920 ms，接触帧的支撑脚相差约 32/384 图素。
    // 窗口在 100% 时高 230，8 步相位共前进约 128 物理像素。
    internal static double StrideTime(double distance, double height)
        => height > 0 ? 920 * distance * 230 / (128 * height) : 0;

    // 起步时只选一次步态起点，使回正前落在双腿靠拢的支撑帧。行进中仍严格按路程走帧。
    internal void AlignLastStep(double distance, double height)
    {
        if (_manifest.Id != "gpt-dragon" || CurrentState is not (PetActionState.RunLeft or PetActionState.RunRight)
            || height <= 0 || distance <= AutonomousPetBrain.TurnBackDistance) return;
        var frames = _manifest.Animations[CurrentState].Frames;
        if (frames.Count != 8) return;
        double cycle = 0, near = 0, far = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (i == 2) near = cycle + frames[i].DurationMs * .5;
            if (i == 6) far = cycle + frames[i].DurationMs * .5;
            cycle += frames[i].DurationMs;
        }
        if (cycle <= 0) return;
        double arrival = StrideTime(distance - AutonomousPetBrain.TurnBackDistance, height) % cycle;
        double offset = Math.Min((near - arrival + cycle) % cycle, (far - arrival + cycle) % cycle);
        Advance(offset);
    }

    private SpriteAnimationSpec ActiveAnimation => _segment ?? _manifest.Animations[CurrentState];
    internal bool OnLastFrame => _frameIndex == ActiveAnimation.Frames.Count - 1;
    internal double FrameProgress => _elapsedInFrame / FrameDurationMs(ActiveAnimation);
    // 叫醒倒放保持蜷尾原速 40ms/格，不因 96 格较长而快放；超时预算只作上限兜底。
    private double FrameDurationMs(SpriteAnimationSpec anim) => CurrentState == PetActionState.Wake && _segment != null
        ? Math.Min(40, AutonomousPetBrain.WakePlaybackBudgetMs / anim.Frames.Count)
        : anim.Frames[_frameIndex].DurationMs;

    internal const double PatDurationMs = 1950;
    private double? _waitForPat;
    private int _patFrame;
    internal double PatElapsedMs { get; private set; }
    internal bool Patting => _waitForPat == 0;

    internal bool RequestHeadPat()
    {
        if (_waitForPat.HasValue) return true;
        var anim = _manifest.Animations[CurrentState];
        int columns = anim.Columns ?? _manifest.Columns;
        if (anim.PatCells is not { Length: > 0 } safe || anim.ClosedEyesCell is not >= 0 || columns <= 0)
            return false;

        double wait = 0;
        for (int i = _frameIndex; i < anim.Frames.Count; i++)
        {
            var frame = anim.Frames[i];
            if (safe.Contains(frame.Row * columns + frame.Column))
            {
                _patFrame = i;
                _waitForPat = wait;
                PatElapsedMs = 0;
                return true;
            }
            wait += frame.DurationMs - (i == _frameIndex ? _elapsedInFrame : 0);
        }
        return false;
    }

    internal void CancelHeadPat()
    {
        _waitForPat = null;
        PatElapsedMs = 0;
    }

    /// <summary>
    /// 一次性（非循环）动作播完并切回 Idle 时触发，参数为刚播完的状态。
    /// </summary>
    public event Action<PetActionState>? OneShotCompleted;

    /// <summary>当前动作状态。</summary>
    public PetActionState CurrentState { get; private set; } = PetActionState.Idle;

    /// <summary>当前帧在当前动画帧列表中的下标。</summary>
    public int CurrentFrameIndex => _frameIndex;

    /// <summary>是否正在播放一次性（非循环）动作。</summary>
    public bool IsPlayingOneShot { get; private set; }

    /// <summary>当前应显示的精灵图网格坐标。</summary>
    public GridCoord CurrentFrame => CurrentFrameRef.Coord;

    /// <summary>
    /// 当前帧的完整引用：携带所在动画的外挂 Sheet 路径（null 表示主 spritesheet）与 Row/Column。
    /// 与 <see cref="CurrentFrame"/> 兼容，供渲染层区分主图集与外挂动作条带。
    /// </summary>
    public SpriteFrameRef CurrentFrameRef
    {
        get
        {
            if (_openingMs > 0)
            {
                var fold = _manifest.Animations[PetActionState.Land];
                return fold.Frames[OpeningIndex].ToFrameRef(fold.Sheet);
            }
            var anim = _segment ?? _manifest.Animations.GetValueOrDefault(CurrentState);
            if (anim is { Frames.Count: > 0 })
            {
                int idx = Math.Clamp(_frameIndex, 0, anim.Frames.Count - 1);
                return anim.Frames[idx].ToFrameRef(anim.Sheet);
            }
            // 兜底：当前状态缺失时回退中性帧（主图集）。
            return _manifest.NeutralFrame.ToFrameRef(null);
        }
    }

    /// <summary>
    /// 用角色清单构造播放器，初始停留在 Idle 第 0 帧。
    /// </summary>
    public SpriteTimelinePlayer(CharacterManifest manifest)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        CurrentState = PetActionState.Idle;
        _frameIndex = 0;
        _elapsedInFrame = 0;
        IsPlayingOneShot = manifest.Animations.TryGetValue(PetActionState.Idle, out var idle) && !idle.Loop;
    }

    /// <summary>
    /// 切换到指定动作。清单不含该状态时按语义温和回退：
    /// Fly 优先回退 DragHover（展翅滑翔），其余缺失状态（Sleep / SitDangle / ReadBook / Coding 等）回退 Idle；
    /// 相同状态且 <paramref name="restartIfSame"/> 为 false 时保持当前进度不重置。
    /// </summary>
    public void Play(PetActionState state, bool restartIfSame = false)
    {
        var resolved = ResolveState(state);
        if (resolved == CurrentState && !restartIfSame)
            return; // 保持当前进度
        int start = 0;
        if (resolved == PetActionState.Fly && CurrentState == PetActionState.Land &&
            _manifest.Animations[resolved].TakeoffFrames is { Count: > 0 })
        {
            if (_segment is { } interrupted)
            {
                // 短途收回倒播的是起飞帧，从这一格继续向前。
                int index = interrupted.Frames.Count - 1 - _frameIndex;
                StartState(resolved);
                OpenWings();
                _frameIndex = index;
                return;
            }
            if (_landingOrigin is { } origin)
            {
                var fold = ActiveAnimation;
                var reverse = fold.Frames.GetRange(origin.Entry, _frameIndex - origin.Entry + 1);
                reverse.Reverse();
                StartState(resolved);
                _landingOrigin = origin;
                _segment = new SpriteAnimationSpec { Sheet = fold.Sheet, Frames = reverse };
                return;
            }
        }
        if (resolved == PetActionState.Land && CurrentState == PetActionState.Fly &&
            _segment is { } opening)
        {
            if (_landingOrigin is { } origin)
            {
                // 收翅被打断又再次松手，仍使用同一条着陆轨迹。
                int index = origin.Entry + opening.Frames.Count - 1 - _frameIndex;
                StartState(resolved);
                _landingOrigin = origin;
                _frameIndex = index;
                return;
            }
            // 短程提前结束时仍从屏幕上的姿势收回，不能拿起飞序号查悬停映射。
            var reverse = opening.Frames.Take(_frameIndex + 1).Reverse().ToList();
            StartState(resolved);
            _segment = new SpriteAnimationSpec { Sheet = opening.Sheet, Frames = reverse };
            return;
        }
        if (resolved == PetActionState.Land && CurrentState == PetActionState.Fly &&
            _manifest.Animations[resolved] is { LandingFrames: { } map } landing &&
            map.Length == _manifest.Animations[CurrentState].Frames.Count &&
            (uint)map[_frameIndex] < landing.Frames.Count)
        {
            int hover = _frameIndex;
            start = _openingMs > 0 ? OpeningIndex : map[hover];
            StartState(resolved);
            _landingOrigin = (hover, start);
            _frameIndex = start;
            return;
        }

        // 熟睡叫醒：倒放完整的蜷尾图集（原速）从睡姿原路起身，取代低帧的 curl.png 30 格；
        // 清单没有蜷尾图的旧角色包仍按清单原 Wake 播放。
        if (resolved == PetActionState.Wake && CurrentState == PetActionState.Sleep &&
            _manifest.Animations.TryGetValue(PetActionState.CurlUp, out var curled) && curled.Frames.Count > 1)
        {
            var standby = new List<SpriteFrameSpec>(curled.Frames);
            standby.Reverse();
            StartState(resolved);
            _segment = new SpriteAnimationSpec { Sheet = curled.Sheet, Frames = standby };
            IsPlayingOneShot = true;
            return;
        }

        // 中途叫醒时从刚才的蜷尾姿势往回播，跳过熟睡后的睁眼段。
        if (resolved == PetActionState.Wake && CurrentState == PetActionState.CurlUp)
        {
            var frame = CurrentFrameRef;
            var wake = _manifest.Animations[resolved];
            var wakeSheet = string.IsNullOrWhiteSpace(wake.Sheet) ? null : wake.Sheet;
            if (frame.Sheet != wakeSheet)
            {
                // 跨图集没有共同格。只倒放已经显示的部分，不改清单或熟睡后的完整 Wake。
                var curl = ActiveAnimation;
                var reverse = curl.Frames.GetRange(0, _frameIndex + 1);
                reverse.Reverse();
                StartState(resolved);
                _segment = new SpriteAnimationSpec { Sheet = curl.Sheet, Frames = reverse };
                IsPlayingOneShot = true;
                return;
            }
            // 同图集仍按最后一个匹配格接续，找不到则沿用原来从首格播放的行为。
            start = Math.Max(0, wake.Frames.FindLastIndex(f => f.ToCoord() == frame.Coord));
        }

        StartState(resolved);
        _frameIndex = start;
    }

    // 语义回退链：命中清单直接播放；Fly 缺失时优先 DragHover，否则与其余缺失状态一律回退 Idle。
    private PetActionState ResolveState(PetActionState state)
    {
        if (_manifest.Animations.ContainsKey(state))
            return state;
        if (state == PetActionState.Fly && _manifest.Animations.ContainsKey(PetActionState.DragHover))
            return PetActionState.DragHover;
        return PetActionState.Idle;
    }

    /// <summary>
    /// 推进时间轴并返回当前帧。对 NaN / Infinity / 非正增量安全返回当前帧；
    /// 循环动画对大 deltaMs 正确取模不卡死；非循环动画播完自动切回 Idle 并触发 OneShotCompleted。
    /// </summary>
    public GridCoord Advance(double deltaMs)
    {
        if (double.IsNaN(deltaMs) || double.IsInfinity(deltaMs) || deltaMs <= 0)
            return CurrentFrame;

        if (_openingMs > 0)
        {
            double used = Math.Min(deltaMs, _openingMs);
            _openingMs -= used;
            deltaMs -= used;
            if (deltaMs <= 0) return CurrentFrame;
        }

        if (_waitForPat is double wait)
        {
            if (deltaMs < wait)
            {
                _waitForPat = wait - deltaMs;
                return AdvanceFrames(deltaMs);
            }
            if (wait > 0)
            {
                // 直接落到安全帧开头，避免小数毫秒累加误差把上一张翻页帧定住。
                _frameIndex = _patFrame;
                _elapsedInFrame = 0;
            }
            _waitForPat = 0;
            PatElapsedMs += deltaMs - wait;
            if (PatElapsedMs < PatDurationMs) return CurrentFrame;
            deltaMs = PatElapsedMs - PatDurationMs;
            CancelHeadPat();
        }
        return AdvanceFrames(deltaMs);
    }

    private GridCoord AdvanceFrames(double deltaMs)
    {
        var anim = _segment ?? _manifest.Animations.GetValueOrDefault(CurrentState);
        if (anim == null || anim.Frames.Count == 0)
            return CurrentFrame;

        var frames = anim.Frames;

        if (anim.Loop)
        {
            // 循环动画：把「当前帧起点 + 已消耗 + 增量」对整周期取模，O(帧数) 定位，避免大 deltaMs 逐帧空转。
            double cycleMs = 0;
            foreach (var f in frames)
                cycleMs += f.DurationMs;
            if (cycleMs <= 0)
                return CurrentFrame;

            double startMs = 0;
            for (int i = 0; i < _frameIndex && i < frames.Count; i++)
                startMs += frames[i].DurationMs;

            double pos = (startMs + _elapsedInFrame + deltaMs) % cycleMs;

            double acc = 0;
            for (int i = 0; i < frames.Count; i++)
            {
                double dur = frames[i].DurationMs;
                if (pos < acc + dur)
                {
                    _frameIndex = i;
                    _elapsedInFrame = pos - acc;
                    return CurrentFrame;
                }
                acc += dur;
            }

            // 理论上 pos < cycleMs 必命中某一帧；兜底回到第 0 帧。
            _frameIndex = 0;
            _elapsedInFrame = 0;
            return CurrentFrame;
        }

        // 非循环动画：逐帧消耗剩余时间，播完最后一帧后切回 Idle。
        double remaining = _elapsedInFrame + deltaMs;
        while (true)
        {
            double dur = FrameDurationMs(anim);
            if (remaining < dur)
            {
                _elapsedInFrame = remaining;
                return CurrentFrame;
            }

            remaining -= dur;
            if (_frameIndex >= frames.Count - 1)
            {
                if (_segment != null && CurrentState == PetActionState.Fly)
                {
                    int resume = _landingOrigin?.Hover ?? 0;
                    CancelOpening();
                    _frameIndex = resume;
                    return AdvanceFrames(remaining);
                }
                var completed = CurrentState;
                StartState(PetActionState.Idle);
                OneShotCompleted?.Invoke(completed);
                return CurrentFrame;
            }

            _frameIndex++;
        }
    }

    // 真正重置到某个状态的起点（要求该状态一定存在于清单中）。
    private void StartState(PetActionState state)
    {
        if (!_manifest.Animations.TryGetValue(state, out var anim))
            throw new InvalidOperationException($"角色清单缺少必需动画: {state}。");

        CancelHeadPat();
        CancelOpening();
        _segment = null;
        _landingOrigin = null;
        CurrentState = state;
        _frameIndex = 0;
        _elapsedInFrame = 0;
        IsPlayingOneShot = !anim.Loop;
    }
}
