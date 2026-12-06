"""
Local Supertonic ONNX TTS worker for ThemeVideoFactory (A-option: ₩0 offline Korean TTS).
Supports official supertonic voices: M1..M5, F1..F5 (unknown names map to M1).
Usage:
  python workers/supertonic_tts.py --text "안녕하세요" --voice "M1" --rate 1.0 --out cut_01.wav
"""
import argparse
import os
import socket
import sys
from pathlib import Path

os.environ.setdefault("HF_HUB_DISABLE_XET", "1")
os.environ.setdefault("HF_HUB_ENABLE_HF_TRANSFER", "0")

# Prefer IPv4 to avoid IPv6 TLS resets on some networks when fetching Hugging Face model assets.
_orig_getaddrinfo = socket.getaddrinfo


def _ipv4_preferred_getaddrinfo(host, port, family=0, type=0, proto=0, flags=0):
    if family == 0:
        try:
            return _orig_getaddrinfo(host, port, socket.AF_INET, type, proto, flags)
        except socket.gaierror:
            pass
    return _orig_getaddrinfo(host, port, family, type, proto, flags)


socket.getaddrinfo = _ipv4_preferred_getaddrinfo

VALID_VOICES = {"M1", "M2", "M3", "M4", "M5", "F1", "F2", "F3", "F4", "F5"}


def resolve_voice(requested: str) -> str:
    upper = (requested or "").strip().upper()
    if upper in VALID_VOICES:
        return upper
    if "F" in upper or "AOEDE" in upper or "SUNHI" in upper:
        return "F1"
    return "M1"


def main() -> int:
    parser = argparse.ArgumentParser(description="Supertonic ONNX local TTS worker")
    parser.add_argument("--text", required=True)
    parser.add_argument("--voice", default="M1")
    parser.add_argument("--rate", type=float, default=1.0)
    parser.add_argument("--lang", default="ko")
    parser.add_argument("--steps", type=int, default=12)
    parser.add_argument("--out", required=True)
    args = parser.parse_args()

    try:
        from supertonic import TTS  # type: ignore
    except ImportError as exc:
        print(
            f"Supertonic package not installed ({exc}). Run workers/setup-workers.ps1 to install local ONNX TTS.",
            file=sys.stderr,
        )
        return 2

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    voice_name = resolve_voice(args.voice)
    speed = max(0.7, min(2.0, float(args.rate)))

    tts = TTS(auto_download=True)
    style = tts.get_voice_style(voice_name=voice_name)
    wav, duration = tts.synthesize(
        text=args.text,
        voice_style=style,
        total_steps=args.steps,
        speed=speed,
        lang=args.lang,
    )
    tts.save_audio(wav, str(out_path))
    dur_val = float(duration.item()) if hasattr(duration, "item") else float(duration[0] if isinstance(duration, (list, tuple)) else duration)
    print(f"OK {out_path} voice={voice_name} duration={dur_val:.2f}s")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
