import platform
from faster_whisper import WhisperModel
from openai import AzureOpenAI

from config import (
    AZURE_OPENAI_ENDPOINT,
    AZURE_OPENAI_API_KEY,
    CLEANUP_DEPLOYMENT,
    API_VERSION,
    WHISPER_MODEL,
)

# mlx-whisper repo convention used by mlx-community on HuggingFace
_MLX_REPO = f"mlx-community/whisper-{WHISPER_MODEL}-mlx"


def _init_backend() -> tuple[str, WhisperModel | None]:
    """Returns (backend_name, model_or_None).
    Priority: Apple Silicon MLX > CPU.
    CUDA skipped: Pascal GPUs (GTX 10xx) offer no meaningful speedup over a modern CPU for int8 inference.
    """
    if platform.system() == "Darwin" and platform.machine() == "arm64":
        try:
            import mlx_whisper  # noqa: F401 — verify it's installed
            return "mlx", None
        except ImportError:
            pass  # mlx-whisper not installed, fall through

    return "cpu", WhisperModel(WHISPER_MODEL, device="cpu", compute_type="int8", cpu_threads=8)


_BACKEND, _model = _init_backend()

_client = AzureOpenAI(
    azure_endpoint=AZURE_OPENAI_ENDPOINT,
    api_key=AZURE_OPENAI_API_KEY,
    api_version=API_VERSION,
)

_CLEANUP_PROMPT = (
    "You are a transcription cleanup assistant. "
    "Remove filler words such as 'hmm', 'uh', 'um', 'eee', 'like', 'you know', 'so', 'right'. "
    "Fix obvious speech-to-text errors and homophones where the correct word is clear from context. "
    "Keep the original meaning and language intact. "
    "Return only the cleaned text, no commentary."
)


def transcribe(audio_path: str) -> str:
    if _BACKEND == "mlx":
        import mlx_whisper
        result = mlx_whisper.transcribe(audio_path, path_or_hf_repo=_MLX_REPO)
        return result["text"].strip()

    segments, _ = _model.transcribe(
        audio_path,
        beam_size=2,
        vad_filter=True,
        vad_parameters={"min_silence_duration_ms": 300},
    )
    return " ".join(segment.text.strip() for segment in segments)


def cleanup(text: str) -> str:
    response = _client.chat.completions.create(
        model=CLEANUP_DEPLOYMENT,
        messages=[
            {"role": "system", "content": _CLEANUP_PROMPT},
            {"role": "user", "content": text},
        ],
        temperature=0,
    )
    return response.choices[0].message.content.strip()
