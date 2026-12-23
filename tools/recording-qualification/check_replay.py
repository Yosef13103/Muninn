"""Check short 60 fps, no-B-frame, 48 kHz AAC continuous-tone MKV fixtures."""
import argparse
import array
import json
from pathlib import Path
import re
import subprocess
import sys


def run(*args):
    result = subprocess.run(args, capture_output=True)
    if result.returncode or result.stderr:
        raise ValueError(f"{args[0]} reported a decode or probe error")
    return result.stdout


def quiet_intervals(pcm):
    samples = array.array("h", pcm)
    if sys.byteorder != "little":
        samples.byteswap()
    if not samples:
        raise ValueError("empty audio")
    mask = bytes(abs(value) <= 3 for value in samples)
    return [[match.start() / 48, len(match.group()) / 48]
            for match in re.finditer(rb"\x01{480,}", mask)]


def check(path):
    data = json.loads(run("ffprobe", "-v", "error", "-show_packets", "-show_streams",
                          "-of", "json", str(path)))
    streams = data["streams"]
    if (sum(s["codec_type"] == "video" for s in streams) != 1 or
            not any(s["codec_type"] == "audio" for s in streams)):
        raise ValueError("expected one video and at least one audio track")
    errors, metrics = [], []
    for stream in streams:
        kind, index = stream["codec_type"], stream["index"]
        if kind not in ("video", "audio"):
            continue
        packets = [p for p in data["packets"] if p["stream_index"] == index]
        times = [round(float(p["pts_time"]) * 1000) for p in packets]
        if len(times) < 2:
            raise ValueError("too few packets")
        steps = [b - a for a, b in zip(times, times[1:])]
        end = times[-1] + round(float(packets[-1]["duration_time"]) * 1000)
        track = dict(index=index, kind=kind, packets=len(times), start_ms=times[0],
                     end_ms=end, max_step_ms=max(steps))
        metrics.append(track)
        if min(steps) <= 0 or max(steps) > (17 if kind == "video" else 22):
            errors.append(f"track {index} packet cadence")
        decode = ("ffmpeg", "-v", "error", "-xerror", "-i", str(path), "-map", f"0:{index}")
        if kind == "video":
            frames = run(*decode, "-vf", "scale=80:45,format=gray", "-fps_mode",
                         "passthrough", "-enc_time_base", "1:1000", "-f", "rawvideo", "-")
            if len(frames) != len(times) * 3600:
                errors.append("decoded frame count")
            continue
        if stream["codec_name"] != "aac" or stream["sample_rate"] != "48000":
            raise ValueError("expected 48 kHz AAC")
        skip = sum(int(d.get("skip_samples", 0)) for p in packets
                   for d in p.get("side_data_list", []))
        quiet = quiet_intervals(run(*decode, "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
        track.update(skip_samples=skip, quiet_ms=quiet)
        if skip:
            errors.append(f"track {index} AAC skip")
        if any(start > 0 or length > 50 for start, length in quiet):
            errors.append(f"track {index} quiet interval")
    video_end = next(m["end_ms"] for m in metrics if m["kind"] == "video")
    delta = max(abs(m["end_ms"] - video_end) for m in metrics)
    if delta > 22:
        errors.append("end difference exceeds one AAC packet")
    return dict(tracks=metrics, max_end_delta_ms=delta, errors=errors)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("clips", type=Path, nargs="+")
    failed = False
    for case, clip in enumerate(parser.parse_args().clips, 1):
        try:
            result = check(clip.resolve())
        except (KeyError, ValueError, OSError) as exc:
            result = {"errors": [type(exc).__name__ if isinstance(exc, OSError) else str(exc)]}
        print(json.dumps(dict(case=case, **result)), flush=True)
        failed |= bool(result["errors"])
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
