"""Checks MP4 files with FFmpeg's decoder, so Jarvis's output is judged by code it does not share.

    pip install av numpy
    python verify.py pattern <file.mp4> [...]   files from: Jarvis.Checks encode
    python verify.py small   <file.mp4> [...]   files from: Jarvis.Checks shrink, made from a 60 fps pattern
    python verify.py webcam  <file.mp4> [...]   files from: Jarvis.Checks encode ... webcam
    python verify.py game    <file.mp4>         from: Jarvis.Checks game
    python verify.py sound   <file.mp4>         from: Jarvis.Checks audio
    python verify.py plain   <file.mp4> [...]   any clip or recording
"""
import sys
import warnings
import av
import numpy as np

warnings.filterwarnings("ignore", category=DeprecationWarning)
failed = False


def check(ok, text):
    global failed
    failed |= not ok
    print(("ok   " if ok else "FAIL ") + text)


def structure(path, keyframes=1):
    with av.open(path) as f:
        v = f.streams.video[0]
        a = f.streams.audio[0] if f.streams.audio else None
        fps = min((30, 60, 120), key=lambda r: abs(r - float(v.average_rate)))
        times, keys, size = [], [], 0
        for p in f.demux(v):
            if p.pts is None:
                continue
            times.append(float(p.pts * p.time_base))
            keys.append(p.is_keyframe)
            size += p.size
        steps = np.diff(times) * fps
        seconds = len(times) / fps
        cc = v.codec_context
        print(f"     {v.width}x{v.height}@{fps} {cc.profile} {seconds:.2f}s {size * 8 / seconds / 1e6:.1f} Mbit/s, "
              f"audio {a.codec_context.name + ' ' + str(a.rate) if a else 'none'}")
        check(keys[0], "first frame is a keyframe")
        check(abs(times[0]) < 0.001, "video starts at zero")
        check(np.all(steps > 0.5), "timestamps increase")
        check(np.mean(np.abs(steps - 1) < 0.05) > 0.98, f"constant frame rate ({np.mean(np.abs(steps - 1) < 0.05):.2%} of steps, longest {steps.max():.2f} frames)")
        gaps = np.diff(np.flatnonzero(keys))
        if len(gaps):
            check(gaps.max() <= fps * keyframes * 1.1, f"keyframe at least every {keyframes} s (longest gap {gaps.max()} frames)")
        if a:
            length = float(a.duration * a.time_base)
            check(abs(length - seconds) < 0.1, f"sound as long as picture ({length:.2f} vs {seconds:.2f})")
        return fps


def video(path):
    with av.open(path) as f:
        f.streams.video[0].thread_type = "AUTO"
        for frame in f.decode(video=0):
            yield float(frame.pts * frame.time_base), frame


def audio(path):
    with av.open(path) as f:
        s = f.streams.audio[0]
        blocks, start = [], None
        for frame in f.decode(s):
            if start is None:
                start = float(frame.pts * frame.time_base)
            blocks.append(frame.to_ndarray()[0])
        return start, np.concatenate(blocks), s.rate


def small(path):
    """What Jarvis.Checks shrink made out of a 60 fps pattern file."""
    pattern(path, 4, 60)


def pattern(path, keyframes=1, source=None):
    fps = structure(path, keyframes)
    step = (source or fps) // fps
    numbers, flashes, colours = [], [], None
    for t, frame in video(path):
        y = frame.to_ndarray(format="yuv420p")[:frame.height]
        u = frame.width // 20
        bits = [y[u + u // 2, u * (b + 2) + u // 2] > 125 for b in range(16)]
        numbers.append(sum(1 << b for b, on in enumerate(bits) if on))
        if y[3 * u + u // 2, 2 * u] > 125:
            flashes.append(t)
        if colours is None:
            space = (frame.colorspace, frame.color_range)
            yuv = frame.to_ndarray(format="yuv420p").astype(float)
            h, w = frame.height, frame.width
            cb = yuv[h:h + h // 4].reshape(h // 2, w // 2)
            cr = yuv[h + h // 4:].reshape(h // 2, w // 2)
            colours = []
            for i in range(6):
                cx, cy = u * (2 + 3 * i), 6 * u
                l, b, r = (yuv[cy, cx] - 16) / 219, (cb[cy // 2, cx // 2] - 128) / 224, (cr[cy // 2, cx // 2] - 128) / 224
                red, blue = l + 1.5748 * r, l + 1.8556 * b
                colours.append([red, (l - 0.2126 * red - 0.0722 * blue) / 0.7152, blue])
    first = numbers[0]
    check(first % fps == 0, f"starts on frame {first}")
    numbers = [n - first for n in numbers]
    check(numbers == list(range(0, len(numbers) * step, step)), f"all {len(numbers)} frames present, in order")
    want = np.array([[255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 255], [128, 128, 128], [220, 160, 30]]) / 255
    worst = np.abs(np.array(colours) - want).max() * 255
    check(worst <= 5, f"colours survive (worst error {worst:.1f} of 255)")
    # 2 and 0 mean "not stated". Intel's and Microsoft's encoders omit the tag, and players then assume BT.709 for HD.
    check(space[0] in (1, 2) and space[1] in (0, 1), f"colour tag is BT.709 limited range or absent {space}")

    start, sound, rate = audio(path)
    loud = np.abs(sound) > 0.3
    onsets = [i for i in np.flatnonzero(loud) if not loud[max(0, i - rate // 4):i].any()]
    clicks = [start + i / rate for i in onsets]
    check(len(clicks) == len(flashes), f"{len(clicks)} clicks for {len(flashes)} flashes")
    if len(clicks) == len(flashes):
        off = (np.array(clicks) - np.array(flashes)) * 1000
        check(np.abs(off).max() < 5, f"sound on picture (offset {off.min():.1f} to {off.max():.1f} ms)")


def sound(path):
    """The recording from Jarvis.Checks audio: tone at 100%, at 200%, then muted, microphone on its own track."""
    with av.open(path) as f:
        check(len(f.streams.audio) == 2, f"{len(f.streams.audio)} audio tracks")
    _, y, rate = audio(path)
    level = [float(np.sqrt(np.mean(y[int(a * rate):int((a + 1) * rate)] ** 2))) for a in (1.0, 3.2, 5.0)]
    check(level[0] > 0.0005, f"PC sound is recorded (levels {', '.join(f'{v:.4f}' for v in level)})")
    check(1.8 < level[1] / max(level[0], 1e-9) < 2.2, "200% is twice as loud")
    check(level[2] < level[0] * 0.02, "0% is silent")


def plain(path):
    structure(path)
    changes, previous, count, dark = 0, None, 0, 0
    for _, frame in video(path):
        y = frame.to_ndarray(format="yuv420p")[:frame.height:8, ::8].astype(int)
        changes += previous is not None and np.abs(y - previous).max() > 8
        dark += y.max() < 20
        previous, count = y, count + 1
    check(count > 0, f"{count} frames decode, {changes} differ from the one before")
    check(dark == 0, f"{dark} black frames")


def game(path):
    """The three stages of Jarvis.Checks game: magenta window, cyan at 1080p, yellow at 720p."""
    structure(path)
    seen, previous = {}, None
    for t, frame in video(path):
        r, g, b = frame.to_ndarray(format="rgb24")[frame.height // 3, frame.width // 3].astype(int)  # off centre: the pointer sits in the middle
        name = {(1, 0, 1): "window", (0, 1, 1): "fullscreen 1080p", (1, 1, 0): "fullscreen 720p"}.get((int(r > 90), int(g > 90), int(b > 90)))
        if name:
            s = seen.setdefault(name, [t, t, 0, 0])
            s[1] = t
            s[2] += 1
            s[3] += previous is not None and max(abs(r - previous[0]), abs(g - previous[1]), abs(b - previous[2])) > 5
        previous = (r, g, b)
    for name in ("window", "fullscreen 1080p", "fullscreen 720p"):
        a, b, n, fresh = seen.get(name, (0, 0, 0, 0))
        check(n > 60, f"{name}: visible {a:.2f}-{b:.2f}s, {n} frames, {fresh} of them new")


def webcam(path):
    """The stand-in camera: bottom right in even seconds, bottom left in odd ones, blue left of red under a green strip."""
    pattern(path)
    wrong, frames = {}, 0
    for t, frame in video(path):
        image, frames = frame.to_ndarray(format="rgb24").astype(int), frames + 1
        fps = 60
        y0, x0 = 820, 1476 if round(t * fps) // fps % 2 == 0 else 22
        points = {"green": ((212, 30), (0, 255, 0)), "blue": ((100, 150), (0, 0, 255)), "red": ((322, 150), (255, 0, 0)),
                  "blue corner": ((4, 232), (0, 0, 255)), "red corner": ((417, 232), (255, 0, 0)), "above it": ((212, -5), (40, 50, 60)),
                  "left of it": ((-6, 150), (40, 50, 60)), "right of it": ((428, 150), (40, 50, 60)), "other side": ((1476 + 22 - x0 - x0 + 212, 150), (40, 50, 60))}
        for name, ((x, y), colour) in points.items():
            if np.abs(image[y0 + y, x0 + x] - colour).max() > 24:
                wrong[name] = wrong.get(name, 0) + 1
    check(not wrong and frames, f"webcam right in all {frames} frames {wrong or ''}")


for p in sys.argv[2:]:
    print(p)
    {"pattern": pattern, "small": small, "plain": plain, "game": game, "webcam": webcam, "sound": sound}[sys.argv[1]](p)
sys.exit(failed)
