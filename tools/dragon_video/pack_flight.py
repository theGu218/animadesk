"""从解压的 Flight-assets/flight-v1 生成 WPF 小翼飞行图集与清单。"""
from pathlib import Path
import argparse
import json
import re

import numpy as np
from PIL import Image
from flight_pose import pose

# 下标从 0 计。起飞 680 ms，短于日常最短航程 700 ms。
TAKEOFF = [0, 7, 12, 16, 20, 24, 28, 30, 32, 34, 36, 38, 40, 42, 44, 47, 50,
           53, 56, 59, 61, 63, 65, 67, 69, 71, 73, 75, 77, 79, 81, 84, 87, 89]
# 悬停第 43 格对应原片第 90 帧附近，紧接起飞收尾。只有此段会循环。
HOVER = list(range(43, 73)) + list(range(43))
LAND = [*range(158, 228, 2), 229, 239]
# 尾尖在身后时，从悬停中段沿原轨迹滑入落地段。复用原有格子，不增加贴图。
APPROACH = list(range(25, 68, 3))
SHEET = "animations/flight-v5.png"
COLS = ROWS = 12
SIZE = (384, 416)


def cells(start, count, duration, approach=()):
    times = [round(i * duration / count) for i in range(count + 1)]
    lines = []
    sequence = [(len(TAKEOFF) + n, 17) for n in approach]
    sequence.extend((start + i, times[i+1]-times[i]) for i in range(count))
    for index, ms in sequence:
        row, col = divmod(index, COLS)
        lines.append(f'        {{ "row": {row}, "column": {col}, "durationMs": {ms} }}')
    return '[\n' + ',\n'.join(lines) + '\n      ]'


def landing_map(images):
    # 同时比较轮廓和颜色，避免只看透明度时头发、尾尖和眼睛突然换位。
    def features(frame):
        small = frame.resize((96, 104), Image.Resampling.BOX)
        return np.asarray(small.convert('RGBa'), dtype=np.float32)

    first = len(TAKEOFF)
    split = first + len(HOVER)
    candidates = [images[first + i] for i in APPROACH] + images[split:split+15]
    options = np.stack([features(im) for im in candidates])
    indices = []
    for im in images[first:split]:
        diff = np.abs(options - features(im))
        diff[:,28:72,:30] *= 1.6
        diff[:,28:72,-30:] *= 1.6
        indices.append(int(np.argmin(diff.sum((1, 2, 3)))))
    return indices


def pack(source, character):
    images = []
    with Image.open(character / 'spritesheet.png') as master:
        faces = [master.crop((i*384, 0, (i+1)*384, 416)).convert('RGBA') for i in range(3)]
    # 保留视频原有眨眼时机，改用与待机一致的眼形。
    blink = {145: 1, 146: 2, 147: 2, 148: 1}
    rest = {0: 1, 7: .83, 12: .57, 16: .30, 20: .09,
            220: .06, 222: .18, 224: .40, 226: .65, 229: .87, 239: 1}
    for section, sequence in [('frames', TAKEOFF), ('hover', HOVER), ('frames', LAND)]:
        for n in sequence:
            with Image.open(source / section / f'{n+1:04}.png') as im:
                if im.size != SIZE or im.mode != 'RGBA':
                    raise ValueError(f'格式不符 {section} {n}')
                source_frame = n + 120 if section == 'hover' else n
                images.append(pose(im, faces[blink.get(source_frame, 0)], rest.get(source_frame, 0)))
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
            frames = cells(offset + len(HOVER), len(LAND), 740, APPROACH)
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
