# -*- coding: utf-8 -*-
"""从已对齐的 think_v4/rgba、think_v6/rgba 原样重建两套托腮图集。

用法： python tools/dragon_video/turnleft/build_think_sheets.py [all|think|daydream]
- think    （认真思考，V6 夹下巴低头款）→ animations/think-v3.png + 托腮思考-图生视频-预览.gif
- daydream （托腮发呆，V4 歪头托腮放空款）→ animations/daydream-v1.png + 托腮发呆-预览.gif

若要从原始 mp4 重来，先跑（脚本在仓库根目录执行）：
  python tools/dragon_video/turnleft/process_think_new.py decode tools/dragon_video/turnleft/gen/think-v6-take1.mp4 think_v6
  python tools/dragon_video/turnleft/process_think_new.py align think_v6
V4 同理：源为 gen/think-v4-take1.mp4，目录 think_v4。
"""
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))   # tools/dragon_video，供 pack_think_v3 导入

from pack_think_v3 import build

PRESETS = {
    # 认真思考 V6：marks 4..123，首尾各 10 格线性桥接，104 格 × 30ms
    'think': dict(directory=HERE / 'think_v6', feather=10, mark_first=4, mark_last=123,
                  out_name='think-v3.png', preview_name='托腮思考-图生视频-预览.gif'),
    # 托腮发呆 V4：marks 2..122，首尾各 10 格线性桥接，104 格 × 30ms
    'daydream': dict(directory=HERE / 'think_v4', feather=10, mark_first=2, mark_last=122,
                     out_name='daydream-v1.png', preview_name='托腮发呆-预览.gif'),
}

if __name__ == '__main__':
    which = sys.argv[1] if len(sys.argv) > 1 else 'all'
    if which != 'all' and which not in PRESETS:
        raise SystemExit(f'unknown preset {which!r}; use all | think | daydream')
    for name in (PRESETS if which == 'all' else [which]):
        print('== building', name, flush=True)
        build(**PRESETS[name])
