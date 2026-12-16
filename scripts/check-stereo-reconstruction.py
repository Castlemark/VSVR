"""Use docs/headless-harness.md's stereo temporal capture with 1440x1600 left,
1536x1472 right. Use fresh directories and VULKANSTORY_STEREO_TEMPORAL_FAULT
simulated-native then simulated-quality (or simulated-performance). No settings edits.
Stand still with HUD visible; inventory opens automatically after 0007.json. Wait
for panel-eye1-after.png. Inspect comparison PNGs at 100% for sharp hotbar,
panel text and ray/marker (native left, simulated right).
python scripts/check-stereo-reconstruction.py NATIVE TEST quality
Add --no-write to check UI overlap without replacing comparison PNGs.
For upscaler-right-failure, wait for stereo-temporal-0012.json (no inventory).
Run python scripts/check-stereo-reconstruction.py RECOVERY
For read-only SDK checks use --vendor dlss --mode balanced --layout asymmetric RUN
(or --layout equal; add --failure for vendor-right-failure).
For separate square sky/water dumps use --liquid RUN (three numbered eye pairs).
Requires Pillow and numpy. Not vendor qualification.
"""
import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image


def check(ok, message):
    if not ok:
        raise ValueError(message)


def pfm(path, size, channels):
    with path.open("rb") as stream:
        check(stream.readline().strip() == (b"PF" if channels == 3 else b"Pf") and
              tuple(map(int, stream.readline().split())) == size and
              float(stream.readline()) == -1, f"{path}: unexpected PFM")
        data = np.fromfile(stream, dtype="<f4").reshape(size[1], size[0], channels)
        check(np.isfinite(data).all(), f"{path}: nonfinite samples")
        return data


def check_samples(folder, source, output, resolve, presented):
    depth = pfm(folder / "0-Primary-depth-depth.pfm", source, 1)
    motion = pfm(folder / "0-Primary-motion-rgba16f.pfm", source, 3)
    check(np.ptp(depth) > 0, f"{folder}: no depth variation")
    if not resolve["resetHistory"]:
        check(np.count_nonzero(abs(motion[..., :2]) > .01) > 100, f"{folder}: no motion")
    with Image.open(folder / "0-Primary-color-rgba8.ppm") as image:
        check(image.size == source, f"{folder}: wrong color extent")
        color = np.asarray(image, dtype=np.float32) / 255
    actual = pfm(folder / "1-History-color-rgba16f.pfm", output, 3)
    if presented:
        # Post effects change brightness. Compare horizontal edges in display
        # orientation against both the resolve and a simple stretch of Primary.
        with Image.open(presented) as image:
            edges = np.diff(np.asarray(image.convert("L"), dtype=float)).ravel()
        with Image.open(folder / "0-Primary-color-rgba8.ppm") as image:
            stretch = np.asarray(image.convert("L").resize(output, Image.Resampling.BILINEAR), dtype=float)

        def correlation(reference):
            return np.corrcoef(edges, np.diff(reference[::-1]).ravel())[0, 1]

        score = correlation(actual.mean(axis=2))
        # On reset the resolve intentionally samples only the current frame.
        check(score > .7 and (resolve["resetHistory"] or score > correlation(stretch) + .05),
              f"{folder}: resolve not presented")
    if source == output:
        # Native final composition overwrites Primary.
        return motion
    # Independent current-only reference. On the cut it must match the resolve;
    # on moving frames accumulation must measurably depart from this image.
    def taps(axis):
        p = (np.arange(0, output[axis], 4) + .5) * source[axis] / output[axis]
        p = np.clip(p - .5 + resolve["currentJitter"][axis], 0, source[axis] - 1)
        a = p.astype(int)
        return a, np.minimum(a + 1, source[axis] - 1), p - a

    x, xx, u = taps(0)
    y, yy, v = taps(1)

    def row(indices):
        return ((1 - u[:, None]) * color[indices[:, None], x] +
                u[:, None] * color[indices[:, None], xx])

    spatial = (1 - v[:, None, None]) * row(y) + v[:, None, None] * row(yy)
    changed = np.count_nonzero(abs(actual[::4, ::4] - spatial) > .002)
    check(changed < 50 if resolve["resetHistory"] else changed > 100,
          f"{folder}: unexpected spatial-only difference ({changed} channels)")
    return motion


def check_run(directory, mode):
    sizes = [(1440, 1600), (1536, 1472)]
    internal = {"native": sizes, "quality": [(960, 1067), (1024, 981)],
                "performance": [(720, 800), (768, 736)]}[mode]
    sr = mode != "native"
    previous = None
    warmup_recovery = False
    for n in range(8):
        prefix = directory / f"stereo-temporal-{n:04}"
        pair = json.loads(prefix.with_suffix(".json").read_text(encoding="utf-8-sig"))
        if n == 0 and not pair["selectedTaa"]:
            # Pipeline warmup can submit native spatial output, never a stretched pair.
            check(pair["submitted"] == (not sr) and not pair["reusable"] and
                  pair["renderedEyes"] == (0 if sr else 2), f"{prefix}: unsafe warmup")
            warmup_recovery = sr and pair["failureReason"] == "resolve unavailable"
            check(not sr or (warmup_recovery and pair["failedEye"] == 0 and
                             (pair["failedWidth"], pair["failedHeight"]) == internal[0]),
                  f"{prefix}: unexpected warmup failure")
            continue
        if warmup_recovery and n == 1:
            check(pair["submitted"] and pair["reusable"] and pair["selectedTaa"]
                  and pair["renderedEyes"] == 2 and pair["selectedUpscaler"] == "off"
                  and all(not eye["upscaled"] and eye["resolve"]["resetHistory"] and
                          (eye["internalWidth"], eye["internalHeight"]) == sizes[i]
                          for i, eye in enumerate(pair["eyes"])), f"{prefix}: expected native recovery")
            continue
        check(pair["submitted"] == pair["reusable"] == (n != 5) and pair["renderedEyes"] == 2 and
              pair["selectedUpscaler"] == ("simulated" if sr else "off") and
              pair["probeQuality"] == mode, f"{prefix}: incorrect selection or submission")
        left, right = pair["eyes"]
        a, b = left["resolve"], right["resolve"]
        check(a["frameId"] == b["frameId"] and left["displayTime"] == right["displayTime"] and
              left["worldPlayer"] and left["worldPlayer"] == right["worldPlayer"] and
              a["currentProjection"] != b["currentProjection"],
              f"{prefix}: incoherent pair or duplicate projection")
        banks = [r[key] for r in (a, b) for key in ("readFbo", "writeFbo")]
        textures = [t for r in (a, b) for key in ("readTextures", "writeTextures") for t in r[key]]
        check(len(set(banks)) == 4 and len(set(textures)) == 12, f"{prefix}: aliased histories")
        motions = []
        for i, eye in enumerate(pair["eyes"]):
            path = f"{prefix}-eye{i}.png"
            with Image.open(path) as image:
                check(image.size == sizes[i] == (eye["Width"], eye["Height"]) ==
                      (eye["recommendedWidth"], eye["recommendedHeight"]) and
                      (eye["internalWidth"], eye["internalHeight"]) == internal[i] and
                      eye["upscaled"] == sr and np.asarray(image.convert("RGB")).std() > 1,
                      f"{path}: blank, wrong size or fallback")
            r = eye["resolve"]
            check(eye["motionValid"] and (r["width"], r["height"]) == sizes[i] and
                  r["reconstruction"] == ("simulated" if sr else "stereo-accumulator"),
                  f"{path}: missing resolve")
            if n in (3, 6) or (warmup_recovery and n == 2):
                check(r["resetHistory"], f"{path}: reused rejected history")
            elif previous:
                old = previous[i]["resolve"]
                check(not r["resetHistory"] and r["readTextures"] == old["writeTextures"] and
                      r["previousProjection"] == old["currentProjection"] and
                      r["previousJitter"] == old["currentJitter"] and
                      r["currentJitter"] != old["currentJitter"] and r["viewMatrix"] != old["viewMatrix"] and
                      eye["displayTime"] > previous[i]["displayTime"], f"{path}: broken history or static pose")
            if sr and n in (1, 2, 3):
                presented = directory / f"hud-eye{i}-before.png" if n == 2 else None
                motions.append(check_samples(Path(f"{prefix}-eye{i}-inputs"), internal[i], sizes[i], r, presented))
        if motions and n != 3:
            h, w = np.minimum(motions[0].shape[:2], motions[1].shape[:2])
            check(not np.allclose(motions[0][:h, :w, :2], motions[1][:h, :w, :2]),
                  f"{prefix}: identical motion")
        previous = pair["eyes"]


def check_recovery(directory):
    sizes = [(1440, 1600), (1536, 1472)]
    quality = [(960, 1067), (1024, 981)]
    previous = None
    for n in range(13):
        prefix = directory / f"stereo-temporal-{n:04}"
        pair = json.loads(prefix.with_suffix(".json").read_text(encoding="utf-8-sig"))
        requested = (pair["requestedUpscaler"], pair["requestedQuality"], pair["requestedFrameGeneration"])
        if n == 0:
            desktop = requested
            check(pair["submitted"] and pair["reusable"] and pair["selectedUpscaler"] == "simulated",
                  f"{prefix}: missing reduced baseline")
            previous = pair["eyes"]
        check(requested == desktop == (pair["desktopUpscalerAfter"], pair["desktopQualityAfter"],
                                       pair["desktopFrameGenerationAfter"]), f"{prefix}: desktop changed")
        if not n:
            continue
        failed = n == 1
        native = n == 2
        source = sizes if native else quality if n < 11 else [(720, 800), (768, 736)]
        check(pair["probeQuality"] == ("native" if native else "quality" if n < 11 else "performance"),
              f"{prefix}: wrong quality")
        check(pair["submitted"] == pair["reusable"] == (not failed) and
              pair["selectedUpscaler"] == ("off" if native else "simulated") and
              pair["renderedEyes"] == (1 if failed else 2) and pair["worldAdvances"] == 1 and
              pair["injectedUpscalerFailure"] == failed, f"{prefix}: unsafe recovery")
        if failed:
            check(pair["eyes"][1] is None and pair["failedEye"] == 1 and
                  (pair["failedWidth"], pair["failedHeight"]) == quality[1] and
                  "injected" in pair["failureReason"], f"{prefix}: expected reduced right-eye failure")
        else:
            a, b = pair["eyes"]
            check(a["resolve"]["frameId"] == b["resolve"]["frameId"] and
                  a["displayTime"] == b["displayTime"] and a["worldPlayer"] == b["worldPlayer"],
                  f"{prefix}: different world frames")
        if n == 5:
            check(pair["sessionGeneration"] != last["sessionGeneration"], f"{prefix}: session unchanged")
        if n == 7:
            check(b["resolve"]["currentProjection"] != previous[1]["resolve"]["currentProjection"],
                  f"{prefix}: projection unchanged")
        if n == 9:
            check(pair["worldLoadReset"], f"{prefix}: missing world reset")
        for i in range(pair["renderedEyes"]):
            eye = pair["eyes"][i]
            r = eye["resolve"]
            with Image.open(f"{prefix}-eye{i}.png") as image:
                check(image.size == sizes[i] == (r["width"], r["height"]) and
                      np.asarray(image.convert("RGB")).std() > 1 and
                      source[i] == (eye["internalWidth"], eye["internalHeight"]) and
                      eye["upscaled"] == (not native) and
                      r["reconstruction"] == ("stereo-accumulator" if native else "simulated"),
                      f"{prefix} eye {i}: incorrect raster or resolve")
            if n in (2, 3, 5, 7, 9, 11):
                check(r["resetHistory"], f"{prefix}: reused rejected history")
            elif previous:
                old = previous[i]["resolve"]
                check(not r["resetHistory"] and r["readTextures"] == old["writeTextures"] and
                      r["previousProjection"] == old["currentProjection"], f"{prefix}: lost continuity")
            if n in (2, 3, 4, 5, 7, 9, 11):
                check_samples(Path(f"{prefix}-eye{i}-inputs"), source[i], sizes[i], r,
                              directory / f"recovery-{n}-eye{i}-before.png")
        previous = pair["eyes"]
        last = pair


def extent(eye):
    return eye["internalWidth"], eye["internalHeight"]


def check_sdk_samples(directory, prefix, eyes):
    guides = []
    for i, eye in enumerate(eyes):
        folder = Path(f"{prefix}-eye{i}-inputs")
        source = extent(eye)
        output = eye["Width"], eye["Height"]
        motion = pfm(folder / "2-SDK-motion-rgba16f.pfm", source, 3)
        depth = pfm(folder / "0-Primary-depth-depth.pfm", source, 1)
        result = pfm(folder / "1-History-color-rgba16f.pfm", output, 3)
        check(np.ptp(depth) > 0 and np.count_nonzero(abs(motion[..., :2]) > .01) > 100,
              f"{folder}: missing depth or motion")
        # Compare the same normalized locations even when raster extents differ.
        x, y = [((np.arange(256) + .5) * size / 256).astype(int) for size in source]
        vectors = motion[y[:, None], x, :2]
        guides.append((depth[y[:, None], x], vectors, vectors / source))
        with Image.open(directory / f"hud-eye{i}-before.png") as image:
            check(image.size == output, f"{folder}: wrong presented size")
            edges = np.diff(np.asarray(image.convert("L"), dtype=float))
        check(np.corrcoef(edges.ravel(), np.diff(result[::-1].mean(axis=2)).ravel())[0, 1] > .7,
              f"{folder}: presented scene does not match SDK output")
        # Read each Primary at its own extent. Map both references to this
        # eye's grid before differencing; never stretch the PFM reader's shape.
        reduced = Image.fromarray(result.mean(axis=2)).resize(source, Image.Resampling.BILINEAR)
        resolved = np.diff(np.asarray(reduced)).ravel()
        scores = []
        for j in (i, 1 - i):
            raw = Path(f"{prefix}-eye{j}-inputs") / "0-Primary-color-rgba16f.pfm"
            primary = pfm(raw, extent(eyes[j]), 3).mean(axis=2)
            reference = Image.fromarray(primary).resize(source, Image.Resampling.BILINEAR)
            scores.append(np.corrcoef(resolved, np.diff(np.asarray(reference)).ravel())[0, 1])
        check(scores[0] > scores[1] + .05, f"{folder}: ambiguous or wrong source eye: {scores}")
    for name, left, right in zip(("depth", "pixel motion", "normalized motion"), *guides):
        check(not np.array_equal(left, right), f"{prefix}: identical SDK {name}")


def check_first_motion(directory, provider, quality):
    failed, recovery = [json.loads((directory / f"stereo-temporal-{n:04}.json").read_text(encoding="utf-8-sig"))
                        for n in range(2)]
    check(failed["injectedStereoEyeFault"] == "vendor-first-motion" and failed["failedEye"] == 0
          and failed["selectedUpscaler"] == provider and failed["probeQuality"] == quality
          and failed["failureReason"] == "motion coverage reset" and not failed["submitted"]
          and not failed["reusable"] and failed["renderedEyes"] == 0, "expected first-eye motion rejection")
    check(recovery["submitted"] and recovery["selectedUpscaler"] == "off" and recovery["renderedEyes"] == 2,
          "first pair after motion rejection must be submitted natively")
    for pair in (failed, recovery):
        check(pair["worldAdvances"] == 1 and pair["effectiveFrameGeneration"] == "off"
              and pair["hostGeneratedPresents"] == 0 and all(
                  failed["requested" + key] == pair["desktop" + key + "After"]
                  for key in ("Upscaler", "Quality", "FrameGeneration")), "world replay or changed settings")
    for eye in recovery["eyes"]:
        check(not eye["upscaled"] and eye["dispatch"] is None and
              extent(eye) == (eye["recommendedWidth"], eye["recommendedHeight"]) and
              eye["resolve"]["resetHistory"], "expected native eye with fresh history")


def check_vendor(directory, provider, quality, failure, layout=None):
    shared = 0
    previous = None
    dlss_handles = {}
    fences = {}
    slots = {}
    last_done = [0, 0]
    for n in range(8):
        prefix = directory / f"stereo-temporal-{n:04}"
        pair = json.loads(prefix.with_suffix(".json").read_text(encoding="utf-8-sig"))
        rejected = failure and n == 1
        native = failure and n > 1
        if n == 0:
            outputs = [(eye["Width"], eye["Height"]) for eye in pair["eyes"]]
            sources = [extent(eye) for eye in pair["eyes"]]
            for (w, h), (width, height) in zip(sources, outputs):
                check(min(w, h) > 0 and abs(w * height - h * width) <= max(width, height),
                      f"{prefix}: distorted internal eye {w}x{h} -> {width}x{height}")
            if layout:
                right = (1536, 1472) if layout == "asymmetric" else (1440, 1600)
                check(outputs == [(1440, 1600), right], f"{prefix}: expected {layout} capture")
            for a, b, w, h in zip(*sources, *outputs):
                check(abs(a * h - b * w) <= max(w, h) and (a == b) == (w == h),
                      f"{prefix}: inconsistent eye scaling {sources} -> {outputs}")
        check(pair["injectedCut"] == (n == 3) and pair["injectedDrop"] == (n == 5)
              and pair["injectedUpscalerFailure"] == rejected and pair["reusable"] == pair["submitted"]
              and pair["selectedTaa"] == native and pair["probeQuality"] == ("native" if native else quality),
              f"{prefix}: unexpected fault, history or mode")
        check(pair["worldAdvances"] == 1 and pair["submitted"] == (not rejected and n != 5)
              and pair["renderedEyes"] == (1 if rejected else 2)
              and pair["selectedUpscaler"] == ("off" if native else provider),
              f"{prefix}: unexpected selection, replay or fallback")
        check(pair["requestedUpscaler"] == pair["desktopUpscalerAfter"] and
              pair["requestedQuality"] == pair["desktopQualityAfter"] and
              pair["requestedFrameGeneration"] == pair["desktopFrameGenerationAfter"] and
              pair["effectiveFrameGeneration"] == "off" and pair["hostGeneratedPresents"] == 0,
              f"{prefix}: desktop selection changed or frame generation active")
        if rejected:
            check(pair["failedEye"] == 1 and pair["eyes"][1] is None and not pair["reusable"]
                  and (pair["failedWidth"], pair["failedHeight"]) == sources[1]
                  and "injected" in pair["failureReason"], f"{prefix}: wrong failure")
        else:
            left, right = pair["eyes"]
            check(left["displayTime"] == right["displayTime"] and left["worldPlayer"]
                  and left["worldPlayer"] == right["worldPlayer"], f"{prefix}: inconsistent views")
            # Only the explicit right-eye rejection, dropped submission (5)
            # and native fallback are exempt. SDK resets still draw terrain.
            if not native and pair["submitted"]:
                check(right.get("consumedStereoTerrain") is True, f"{prefix}: SDK terrain replay")
                shared += 1
            if native:
                a, b = left["resolve"], right["resolve"]
                check(a and b and a["frameId"] == b["frameId"] and
                      a["currentProjection"] != b["currentProjection"], f"{prefix}: invalid recovery views")
                textures = [t for r in (a, b) for key in ("readTextures", "writeTextures") for t in r[key]]
                check(len(set(textures)) == 12, f"{prefix}: aliased native recovery histories")
        for i in range(pair["renderedEyes"]):
            eye = pair["eyes"][i]
            output = eye["recommendedWidth"], eye["recommendedHeight"]
            source = extent(eye)
            with Image.open(f"{prefix}-eye{i}.png") as image:
                check(image.size == output == outputs[i] == (eye["Width"], eye["Height"]) and
                      np.asarray(image.convert("L")).std() > 1, f"{prefix}: invalid eye {i}")
            d = eye["dispatch"]
            if native:
                r = eye["resolve"]
                check(d is None and not eye["upscaled"] and source == output and eye["motionValid"]
                      and eye["taa"] and r["reconstruction"] == "stereo-accumulator"
                      and (r["width"], r["height"]) == output and r["resetHistory"] == (n in (2, 3, 6)),
                      f"{prefix}: unsafe native recovery eye {i}")
                if not r["resetHistory"]:
                    old = previous[i]["resolve"]
                    check(r["readTextures"] == old["writeTextures"] and
                          r["previousProjection"] == old["currentProjection"], f"{prefix}: lost native history")
                continue
            check(eye["upscaled"] and eye["motionValid"] and d["Provider"] == provider and
                  d["Quality"] == quality and d["eye"] == i and d["Output"] != d["composite"]
                  and (d["RenderWidth"], d["RenderHeight"]) == source == sources[i]
                  and (d["DisplayWidth"], d["DisplayHeight"]) == output
                  and (source == output if quality == "dlaa" else all(a < b for a, b in zip(source, output)))
                  and d["Reset"] == (n in (0, 3, 6)), f"{prefix}: incorrect eye {i} dispatch")
            if i:
                left = pair["eyes"][0]
                images = [dispatch[key] for dispatch in (left["dispatch"], d)
                          for key in ("Color", "Depth", "Motion", "Output")]
                check(all(images) and len(set(images)) == 8,
                      f"{prefix}: SDK images must be independent")
                check(all(left["dispatch"][key] == d[key] for key in
                          ("FrameId", "stereoPhase", "JitterX", "JitterY")), f"{prefix}: inconsistent dispatch")
            if provider == "dlss":
                handle = d["dlssFeature"]
                check(handle and handle == dlss_handles.setdefault(i, handle)
                      and handle != dlss_handles.get(1 - i),
                      f"{prefix}: missing, shared or replaced DLSS feature")
            if provider == "fsr4":
                sync = d["exchange"]
                key = i, sync["Slot"]
                check(sync["Eye"] == i and sync["Fence"] != 0 and sync["Slot"] == n % 3
                      and sync["Ready"] > last_done[i] and sync["Fence"] == fences.setdefault(i, sync["Fence"])
                      and sync["Wait"] == slots.get(key, 0) and sync["Wait"] < sync["Ready"] < sync["Done"],
                      f"{prefix}: incorrect shared fence reuse")
                slots[key] = sync["Done"]
                last_done[i] = sync["Done"]
        if n == 2 and not native:
            check_sdk_samples(directory, prefix, pair["eyes"])
        previous = pair["eyes"]
    check(shared == (1 if failure else 7), f"{directory}: incomplete SDK terrain coverage")
    print(f"{directory}: shared terrain on {shared} submitted SDK pairs; {sources} -> {outputs}")
    if provider == "fsr4" and not failure:
        check(len(set(fences.values())) == 2 and len(slots) == 6, "FSR 4 rings not independent")


def raw_attachment(folder, name, channels):
    files = list(folder.glob(f"{name}-*"))
    check(len(files) == 1, f"{folder}: expected one {name} attachment")
    path = files[0]
    size = int(path.stem.split("-", 1)[1])
    check(size > 0 and (path.suffix == ".f32" or (name == "sky" and path.suffix == ".u8")),
          f"{path}: unsupported attachment")
    data = np.memmap(path, mode="r", dtype="<f4" if path.suffix == ".f32" else "u1")
    check(data.size == size * size * channels and np.isfinite(data).all(), f"{path}: invalid samples")
    return data.reshape(size, size, channels)


def check_daylight_clouds(directory):
    """Upward daylight fixture: opaque clouds in both eyes, no terrain in the upper sky."""
    for n in (1, 2, 3):
        prefix = directory / f"stereo-temporal-{n:04}"
        pair = json.loads(prefix.with_suffix(".json").read_text(encoding="utf-8-sig"))
        check(pair["submitted"], f"{prefix}: missing submitted cloud pair")
        for i, eye in enumerate(pair["eyes"]):
            folder = Path(f"{prefix}-eye{i}-inputs")
            color = pfm(folder / "0-Primary-color-rgba16f.pfm", extent(eye), 3)
            sky = color[::-1][:int(len(color) * .47)]
            black = (sky.max(axis=2) < .03).mean()
            bright = (sky.min(axis=2) > .3).mean()
            print(f"{folder}: black {black:.2%}, bright {bright:.2%}")
            check(black < .01, f"{folder}: black clouds before reconstruction")
            check(bright > .02, f"{folder}: insufficient daylight cloud cover")


def check_liquid(directory):
    """Dark sky silhouettes must follow this eye's liquid depth, not the other layer."""
    for n in range(3):
        folders = [directory / f"{n}-eye{i}" for i in range(2)]
        water = [raw_attachment(folder, "water", 1)[..., 0] for folder in folders]
        for i, folder in enumerate(folders):
            sky = raw_attachment(folder, "sky", 4)
            scale = 255 if sky.dtype == np.uint8 else 1
            dark = (sky[..., 2] < .42 * scale) & (sky[..., 0] < .33 * scale)
            masks = []
            for depth in water:
                t = ((np.arange(len(sky)) + .5) * len(depth) / len(sky)).astype(int)
                wet = depth[t[:, None], t] < 1
                # Allow the measured vertical sky sampling offset without wrapping.
                mask = wet.copy()
                for shift in (3, 6):
                    mask[:-shift] |= wet[shift:]
                masks.append(mask)
            own, other = masks[i], masks[1 - i]
            same = np.count_nonzero(dark & own & ~other)
            wrong = np.count_nonzero(dark & other & ~own)
            total = same + wrong
            check(total > 200, f"{folder}: inconclusive liquid disparity ({total} pixels)")
            print(f"{folder}: same-eye liquid coverage {same}/{total} = {same / total:.4f}")
            check(same / total > .95, f"{folder}: sky not aligned to own liquid depth")


def compare_ui(native, test, write=True):
    for i, size in enumerate(((1440, 1600), (1536, 1472))):
        for layer in ("hud", "panel"):
            comparison = Image.new("RGB", (2 * size[0], size[1]))
            masks = []
            for column, folder in enumerate((native, test)):
                prefix = folder / f"{layer}-eye{i}"
                with Image.open(f"{prefix}-before.png") as before, Image.open(f"{prefix}-after.png") as after:
                    check(before.size == size == after.size, f"{prefix}: low resolution composition")
                    comparison.paste(after, (column * size[0], 0))
                    delta = np.asarray(before.convert("RGB"), dtype=np.int16) - np.asarray(after.convert("RGB"))
                    masks.append(np.max(abs(delta), axis=2) > 12)
            overlap = (masks[0] & masks[1]).sum()
            check(overlap > 500 and overlap > .4 * max(m.sum() for m in masks),
                  f"{layer} eye {i}: missing or displaced UI")
            if write:
                comparison.save(test / f"compare-{layer}-eye{i}.png")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--vendor", choices=["dlss", "fsr3", "fsr4", "xess"])
    parser.add_argument("--mode", default="quality")
    faults = parser.add_mutually_exclusive_group()
    faults.add_argument("--failure", action="store_true")
    faults.add_argument("--first-motion", action="store_true")
    parser.add_argument("--no-write", action="store_true", help="do not save UI comparisons")
    parser.add_argument("--layout", choices=["equal", "asymmetric"], help="require standard SDK eye sizes")
    parser.add_argument("--liquid", action="store_true", help="check 0-eye0 through 2-eye1 sky/water dumps")
    parser.add_argument("--clouds", action="store_true", help="check upward daylight vendor capture with visible clouds")
    parser.add_argument("native", type=Path)
    parser.add_argument("test", type=Path, nargs="?")
    parser.add_argument("quality", choices=["quality", "performance"], nargs="?")
    args = parser.parse_args()
    if (args.layout or args.failure or args.first_motion) and not args.vendor:
        parser.error("vendor layout and fault checks require --vendor")
    if args.first_motion:
        check_first_motion(args.native, args.vendor, args.mode)
        parser.exit(message="Initial motion recovery passed.\n")
    if args.clouds:
        if args.liquid or args.vendor or args.test:
            parser.error("--clouds takes one daylight capture directory")
        check_daylight_clouds(args.native)
        parser.exit()
    if args.liquid:
        if args.vendor or args.test:
            parser.error("--liquid takes one raw capture directory and no vendor")
        check_liquid(args.native)
        parser.exit()
    if args.vendor:
        check_vendor(args.test or args.native, args.vendor, args.mode, args.failure, args.layout)
        if args.test and not args.failure:
            compare_ui(args.native, args.test, not args.no_write)
        print("Vendor stereo harness passed; headset qualification still required.")
        parser.exit()
    if not args.test:
        check_recovery(args.native)
        parser.exit(message="Stereo recovery capture checks passed.\n")
    if not args.quality:
        parser.error("Specify quality or performance for UI comparison.")
    check_run(args.native, "native")
    check_run(args.test, args.quality)
    compare_ui(args.native, args.test, not args.no_write)
    print("Stereo capture checks passed. Inspect UI sharpness and pointer placement manually.")
