# TTS 프로바이더 설정 가이드 (A안: 로컬 ₩0 / B안: 클라우드 무료 한도)

`ThemeVideoFactory`는 **`edge-tts`를 영구 차단**하고, 상업적 유튜브 수익화가 100% 합법이면서 월 ₩0으로 운영 가능한 TTS만 지원합니다.
모든 합성은 `SHA-256(텍스트 | provider | voiceName | speakingRate)` 캐시로 중복 호출을 방지합니다.

---

## A안. 완전 무료 로컬 오프라인 TTS — Supertonic ONNX (현재 기본값)

API 키나 카드 등록 없이 Windows 로컬 CPU에서 바로 동작합니다.

```powershell
# 1회만 실행 (uv로 Python 3.12 가상환경 + supertonic + faster-whisper + av==18.1.0 설치)
.\workers\setup-workers.ps1
```

- `theme.yaml` 설정:
  ```yaml
  audio:
    ttsProvider: supertonic3-onnx
    voiceName: "ko-narrator-v3"
    speakingRate: 1.00
    wordAligner: faster-whisper-int8
  ```
- 워커가 아직 설치되지 않은 개발·테스트 단계에서는 자동으로 오프라인 PCM WAV 폴백으로 파이프라인 전체(`align` → `render` MP4)를 검증할 수 있습니다.

---

## B안. 클라우드 공식 무료 티어 TTS (나중에 API 키만 환경변수에 넣으면 즉시 전환)

어댑터 구현(`GoogleCloudTtsAdapter`, `AzureSpeechF0TtsAdapter`, `GeminiFlashTtsAdapter`)은 이미 코드에 내장되어 있습니다.
키가 비어 있으면 자동으로 A안(`supertonic3-onnx`)으로 안전 폴백되며, 아래 환경변수를 등록하는 즉시 고품질 클라우드 음성으로 전환됩니다.

### 1. Google Cloud TTS — Chirp 3: HD (⭐ 추천 1순위, 월 100만 자 무료)
- **무료 한도**: Chirp 3: HD / Neural2 / WaveNet **월 100만 자 무료** (10분 롱폼 3,500자 기준 월 250편+)
- **발급 경로**: Google Cloud Console → `Cloud Text-to-Speech API` 사용 설정 → API 및 서비스 → 사용자 인증 정보 → API 키 생성 (월 예산 알림 ₩1,000 설정 권장)
- **환경변수**:
  ```powershell
  $env:GOOGLE_CLOUD_TTS_API_KEY = "AIzaSy..."
  ```
- **권장 보이스 (`art-history/theme.yaml`에 이미 반영)**: `ko-KR-Chirp3-HD-Aoede`, `ko-KR-Chirp3-HD-Charon`

### 2. Azure AI Speech `F0` Free Tier (⭐ 추천 2순위, 월 50만 자 무료)
- **무료 한도**: **월 50만 자 무료** (`edge-tts`의 `SunHi`/`InJoon` 목소리를 합법 상업용으로 사용 가능!)
- **발급 경로**: Azure Portal → `Speech Service` 리소스 생성 시 가격 책정 계층을 반드시 **`Free F0`** 선택 (무료 한도 초과 시 과금 대신 차단됨) → 키 및 엔드포인트 복사
- **환경변수**:
  ```powershell
  $env:AZURE_SPEECH_KEY = "<your-key>"
  $env:AZURE_SPEECH_REGION = "koreacentral"
  ```
- **`theme.yaml` 적용 예시**:
  ```yaml
  audio:
    ttsProvider: azure-speech-f0
    voiceName: "ko-KR-SunHiNeural"
    speakingRate: 1.02
    wordAligner: faster-whisper-int8
  ```

### 3. Gemini Flash TTS (감정 연출 특화 + Batch 50% 할인 & 폴백)
- **단가 주의**: 2027-01-01부터 단가 2배 인상(`$9 → $18 / 1M 오디오 토큰`) 예정이므로 `batchDiscountEnabled: true` 및 무료 폴백(`fallbackTtsProvider: google-cloud-tts`) 병행 필수 (`it-deepdive/theme.yaml`에 이미 반영됨)
- **발급 경로**: Google AI Studio → API Key 발급
- **환경변수**:
  ```powershell
  $env:GEMINI_API_KEY = "AIzaSy..."
  ```
