"""从解压的 Flight-assets/flight-v1 生成 WPF 小翼飞行图集与清单。"""
from pathlib import Path
import argparse
import json
import re

import numpy as np
from PIL import Image

# 下标从 0 计。起飞 680 ms，短于日常最短航程 700 ms。
TAKEOFF = [0, 13, 19, 23, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44, 47, 50, 53,
           56, 59, 61, 63, 65, 67, 69, 71, 73, 75, 77, 79, 81, 83, 85, 87, 89]
# 悬停第 43 格对应原片第 90 帧附近，紧接起飞收尾。只有此段会循环。
HOVER = list(range(43, 73)) + list(range(43))
LAND = [*range(158, 228, 2), 229, 239]
SHEET = "animations/flight-v4.png"
COLS = ROWS = 12
SIZE = (384, 416)


def cells(start, count, duration):
    times = [round(i * duration / count) for i in range(count + 1)]
    lines = []
    for i in range(count):
        row, col = divmod(start + i, COLS)
        lines.append(f'        {{ "row": {row}, "column": {col}, "durationMs": {times[i+1]-times[i]} }}')
    return '[\n' + ',\n'.join(lines) + '\n      ]'


def landing_map(images):
    # 只在尚未着地的画面中选入口。对齐两侧翅膀和尾巴，降低服饰纹理的影响。
    def silhouette(frame):
        alpha = frame.getchannel('A').resize((96, 104), Image.Resampling.BOX)
        return np.asarray(alpha, dtype=np.int32)[30:99, :]

    first = len(TAKEOFF)
    split = first + len(HOVER)
    options = np.stack([silhouette(im) for im in images[split:split+15]])
    indices = []
    for im in images[first:split]:
        diff = np.abs(options - silhouette(im))
        diff[:,:40,:30] *= 2
        diff[:,:40,-30:] *= 2
        indices.append(int(np.argmin(diff.sum((1, 2)))))
    return indices


def pack(source, character):
    images = []
    for section, sequence in [('frames', TAKEOFF), ('hover', HOVER), ('frames', LAND)]:
        for n in sequence:
            with Image.open(source / section / f'{n+1:04}.png') as im:
                if im.size != SIZE or im.mode != 'RGBA':
                    raise ValueError(f'格式不符 {section} {n}')
                images.append(im.copy())
    assert len(images) == ROWS * COLS
    atlas = Image.new('RGBA', (COLS * SIZE[0], ROWS * SIZE[1]))
    for i, im in enumerate(images):
        atlas.paste(im, (i % COLS * SIZE[0], i // COLS * SIZE[1]))
    mapping = landing_map(images)
    config = character / 'character.json'
    text = config.read_text(encoding='utf-8')
    for name in ['Fly', 'Land']:
        offset = len(TAKEOFF)
        if name == 'Fly':
            extra = '"takeoffFrames": ' + cells(0, offset, 680)
            frames = cells(offset, len(HOVER), 3042)
        else:
            extra = '"landingFrames": ' + json.dumps(mapping)
            frames = cells(offset + len(HOVER), len(LAND), 790)
        block = f'''    "{name}": {{
      "loop": {str(name == 'Fly').lower()},
      "sheet": "{SHEET}",
      "columns": {COLS}, "rows": {ROWS},
      "bakedMotion": true,
      {extra},
      "frames": {frames}
    }}'''
        text, changes = re.subn(rf'^    "{name}": {{.*?^    }}', block, text, flags=re.M | re.S)
        if changes != 1:
            raise ValueError(f'清单中无法唯一定位 {name}')
    json.loads(text)
    atlas.save(character / SHEET, compress_level=3)
    config.write_text(text, encoding='utf-8', newline='\n')
    print(atlas.size, len(images), mapping)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    args = parser.parse_args()
    pack(args.source, Path(__file__).resolve().parents[2] / 'characters/gpt-dragon')
