"""Measure repeated A/V cues from short no-B-frame MKVs. See the recording notes."""
import argparse
import array
import cmath
import json
import math
from pathlib import Path
import statistics
import sys

from check_replay import run


def measure(path):
    packets = json.loads(run("ffprobe", "-v", "error", "-show_packets",
                             "-of", "json", str(path)))["packets"]
    video = [round(1000 * float(p["pts_time"])) for p in packets if p["stream_index"] == 0]
    audio = [round(1000 * float(p["pts_time"])) for p in packets if p["stream_index"] == 1]
    if not video or not audio or any(b - a not in (21, 22) for a, b in zip(audio, audio[1:])):
        raise ValueError("expected video followed by contiguous 48 kHz AAC")
    decode = ("ffmpeg", "-v", "error", "-xerror", "-i", str(path))
    pixels = run(*decode, "-map", "0:0", "-vf", "crop=80:80,scale=1:1,format=gray",
                 "-fps_mode", "passthrough", "-enc_time_base", "1:1000", "-f", "rawvideo", "-")
    if len(pixels) != len(video):
        raise ValueError("expected one decoded picture per packet")
    pcm = array.array("h", run(*decode, "-map", "0:1", "-ac", "1", "-ar", "48000",
                               "-f", "s16le", "-"))
    if sys.byteorder != "little":
        pcm.byteswap()
    # Five cycles of the 1 kHz tone per 5 ms block.
    basis = [cmath.exp(2j * math.pi * i / 48) for i in range(240)]
    levels = [abs(sum(x * y for x, y in zip(pcm[j:j+240], basis))) / 120
              for j in range(0, len(pcm) - 239, 240)]
    # Exclude a partial cue already playing as the file opened.
    pictures = [video[i] for i in range(1, len(video))
                if video[i] >= 100 and pixels[i-1] < 100 <= pixels[i]]
    sounds = [audio[0] + i * 5 for i in range(1, len(levels)) if levels[i-1] < 100 <= levels[i]]
    offsets = []
    for t in pictures:
        candidates = [s - t for s in sounds if abs(s - t) < 350]
        if len(candidates) == 1:
            offsets.append(candidates[0])
    return dict(pictures=len(pictures), matched=len(offsets), audio_minus_video_ms=offsets,
                median_ms=statistics.median(offsets) if offsets else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("clips", type=Path, nargs="+")
    failed = False
    for case, clip in enumerate(parser.parse_args().clips, 1):
        result = measure(clip.resolve())
        print(json.dumps(dict(case=case, **result)))
        failed |= result["matched"] < 3 or result["matched"] != result["pictures"]
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
