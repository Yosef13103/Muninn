"""Collect local timing measurements from Muninn MKVs without copying paths or content."""
import argparse
import csv
import json
import subprocess
from pathlib import Path


def measure(probe, clip):
    output = subprocess.check_output([
        probe, '-v', 'error', '-show_entries',
        'stream=index,codec_name,codec_type,width,height:packet=stream_index,pts_time,duration_time',
        '-of', 'json', clip
    ])
    info = json.loads(output)
    for s in info['streams']:
        if s['codec_type'] not in ('video', 'audio'):
            continue
        rows = [p for p in info['packets'] if p['stream_index'] == s['index']]
        pts = [round(float(p['pts_time']) * 1000) for p in rows]
        steps = [b - a for a, b in zip(pts, pts[1:])]
        end = pts[-1] + round(float(rows[-1].get('duration_time', 0)) * 1000)
        yield [s['index'], s['codec_type'], s['codec_name'], s.get('width'), s.get('height'),
               len(pts), pts[0], end, min(steps, default=None), max(steps, default=None),
               sum(d <= 0 for d in steps)]


def main():
    p = argparse.ArgumentParser()
    p.add_argument('root', type=Path)
    p.add_argument('output', type=Path)
    p.add_argument('--ffprobe', default='ffprobe')
    a = p.parse_args()
    with a.output.open('x', newline='', encoding='utf-8') as out:
        w = csv.writer(out, lineterminator='\n')
        w.writerow(['clip', 'track', 'type', 'codec', 'width', 'height', 'packets', 'first_ms',
                    'end_ms', 'min_step_ms', 'max_step_ms', 'nonpositive_steps'])
        for number, file in enumerate(sorted(a.root.rglob('*.mkv')), 1):
            for row in measure(a.ffprobe, file):
                w.writerow([number, *row])


if __name__ == '__main__':
    main()
