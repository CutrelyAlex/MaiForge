# SPDX-License-Identifier: GPL-3.0-only
"""One local inference job. Input and output share the editor's 48 kHz sample clock."""
import json
import os
import sys
from pathlib import Path

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["OPENBLAS_NUM_THREADS"] = "1"
import numpy as np
import soxr
import torch

torch.set_num_threads(min(8, max(1, (os.cpu_count() or 2) // 2)))
torch.set_num_interop_threads(1)
torch.manual_seed(11)
rate = 48000
model_rate = 44100
names = ("drums", "bass", "vocals", "other")
job, model_dir, work_dir = sys.argv[1:]
models = Path(model_dir)
work = Path(work_dir)


def progress(percent):
    print(int(percent), flush=True)


def windows(pcm, seconds):
    # Keep long recordings bounded. Only the center of each overlapping window is written.
    size = rate * seconds
    for start in range(0, len(pcm), size):
        end = min(start + size, len(pcm))
        left, right = max(0, start - 3 * rate), min(len(pcm), end + 3 * rate)
        x = pcm[left:right].astype(np.float32) / 32768
        yield start, end, left, soxr.resample(x, rate, model_rate, quality="HQ")


def separate(pcm, device):
    from demucs.apply import apply_model
    from demucs.hf import load_safetensors_model

    net = load_safetensors_model(models / "955717e8.safetensors").eval().to(device)
    if net.samplerate != model_rate or set(net.sources) != set(names):
        raise ValueError("Unexpected Demucs output")
    for start, end, left, x in windows(pcm, 150):
        def update(event):
            if event["state"] == "start":
                position = left + event["segment_offset"] * rate / model_rate
                progress(8 + 82 * position / len(pcm))

        wave = torch.from_numpy(np.ascontiguousarray(x.T))
        mono = wave.mean(0)
        mean, std = mono.mean(), mono.std(unbiased=False).clamp_min(1e-8)
        with torch.inference_mode():
            out = apply_model(net, ((wave - mean) / std)[None], device=device, shifts=0,
                              split=True, overlap=.25, callback=update)[0]
        for i, name in enumerate(net.sources):
            part = (out[i].cpu().numpy().T * float(std) + float(mean))
            y = soxr.resample(part, model_rate, rate, quality="HQ")[start-left:end-left]
            if not np.isfinite(y).all():
                raise ValueError("Non-finite Demucs output")
            if len(y) < end - start:
                y = np.pad(y, ((0, end - start - len(y)), (0, 0)))
            with (work / (name + ".pcm")).open("ab" if start else "wb") as target:
                np.clip(np.rint(y * 32768), -32768, 32767).astype("<i2").tofile(target)
        del out
        progress(8 + 86 * end / len(pcm))


def drums(pcm, device):
    from dettato.drums import DrumTranscriber
    from safetensors.torch import load_file

    config = json.loads((models / "config.json").read_text(encoding="utf-8"))
    net = DrumTranscriber(config, load_file(str(models / "model.safetensors")), device)
    # Multiple kit pieces at one instant share one timeline tick and one click.
    hits = {}
    for start, end, left, x in windows(pcm, 150):
        for hit in net.transcribe(x.mean(axis=1)):
            frame = left + round(hit["onset"] * rate)
            if start <= frame < end:
                hits[frame] = max(hits.get(frame, 0), hit["velocity"])
        progress(8 + 86 * end / len(pcm))
    (work / "hits.json").write_text(json.dumps(sorted(hits.items()), allow_nan=False), encoding="utf-8")


if job == "check":
    from demucs.hf import load_safetensors_model
    from dettato.drums import DrumTranscriber
    from safetensors.torch import load_file
else:
    data = np.memmap(work / "mix.pcm", dtype="<i2", mode="r").reshape(-1, 2)
    run = {"Demucs": separate, "Dettato": drums}[job]
    progress(5)
    if torch.cuda.is_available():
        try:
            run(data, "cuda")
        except RuntimeError:
            print("cpu", flush=True)
            torch.cuda.empty_cache()
            run(data, "cpu")
    else:
        run(data, "cpu")
progress(100)
