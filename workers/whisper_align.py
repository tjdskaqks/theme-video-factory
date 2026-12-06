"""
Local faster-whisper INT8 word timestamp aligner (requires av==18.1.0 on Windows).
Usage:
  python workers/whisper_align.py --audio cut_01.wav --compute-type int8
"""
import argparse
import json
import os
import socket
import sys

os.environ.setdefault("HF_HUB_DISABLE_XET", "1")
_orig_getaddrinfo = socket.getaddrinfo


def _ipv4_preferred_getaddrinfo(host, port, family=0, type=0, proto=0, flags=0):
    if family == 0:
        try:
            return _orig_getaddrinfo(host, port, socket.AF_INET, type, proto, flags)
        except socket.gaierror:
            pass
    return _orig_getaddrinfo(host, port, family, type, proto, flags)


socket.getaddrinfo = _ipv4_preferred_getaddrinfo


def main() -> int:
    parser = argparse.ArgumentParser(description="faster-whisper INT8 word timestamp extractor")
    parser.add_argument("--audio", required=True)
    parser.add_argument("--model", default="small")
    parser.add_argument("--compute-type", default="int8")
    parser.add_argument("--language", default="ko")
    args = parser.parse_args()

    try:
        import av  # type: ignore
        from faster_whisper import WhisperModel  # type: ignore
    except ImportError as exc:
        print(
            f"faster-whisper / PyAV not installed ({exc}). Run workers/setup-workers.ps1 first.",
            file=sys.stderr,
        )
        return 2

    model = WhisperModel(args.model, device="cpu", compute_type=args.compute_type)
    segments, _info = model.transcribe(args.audio, language=args.language, word_timestamps=True)

    words = []
    for seg in segments:
        for w in getattr(seg, "words", []) or []:
            text = (w.word or "").strip()
            if text:
                words.append({"word": text, "start": round(float(w.start), 3), "end": round(float(w.end), 3)})

    payload = {
        "pyavVersion": getattr(av, "__version__", "unknown"),
        "computeType": args.compute_type,
        "words": words,
    }
    print(json.dumps(payload, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
