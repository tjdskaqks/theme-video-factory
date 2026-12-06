# Theme Video Factory (`theme-video-factory`)

코드 수정 없이 `themes/<theme-id>/theme.yaml` 폴더만 추가·교체해 **자료 수집 → 저작권 검증 → 대본·인간 검수 → TTS 합성 → 자막 정렬 → MP4 렌더링 + 블로그 마크다운**까지 일괄 생산하는 **`.NET 11 (C# 14)` 기반 로컬 영상 공장**입니다.

월 **₩0 ~ ₩10,000** 1인 운영과 Windows 로컬 PC(CPU / Intel Quick Sync Video `h264_qsv`) 환경을 기준으로 설계했습니다.

---

## 1. 결과물 미리보기 (모네 명화 쇼츠 & 음성 샘플)

실제 메트로폴리탄 미술관(The Met `/v1.1/search`)에서 수집한 **CC0 퍼블릭 도메인 원화**와 FFmpeg 자체 생성 로우파이 앰비언트 BGM, Google Cloud TTS로 생성한 시네마틱 쇼츠 샘플입니다.

| 1컷 (오프닝 훅 · 앰비언트 블러 배경) | 2컷 (원화 1.38× 디테일 크롭) | 5컷 (쇼츠 안전 영역 위 본편 유도 CTA) |
| :---: | :---: | :---: |
| ![Cut 1](samples/images/monet-cut1.png) | ![Cut 2](samples/images/monet-cut2.png) | ![Cut 5](samples/images/monet-last.png) |

- **샘플 쇼츠 영상 (`1080×1920`, `33.7초`, Intel `h264_qsv`)**: [samples/video/monet-shorts-v2.mp4](samples/video/monet-shorts-v2.mp4)

### 음성 엔진 비교 샘플 (동일 한국어 문장)

| 구분 | 엔진 / 보이스 | 비용 (상업 이용) | 샘플 파일 |
|---|---|---|---|
| **클라우드 (한국어 전용)** | Google Cloud `ko-KR-Neural2-A` (차분한 여성) | 월 100만 자 무료 (합법) | [google_ko-KR-Neural2-A.wav](samples/audio/google_ko-KR-Neural2-A.wav) |
| **클라우드 (한국어 전용)** | Google Cloud `ko-KR-Neural2-B` (밝은 여성) | 월 100만 자 무료 (합법) | [google_ko-KR-Neural2-B.wav](samples/audio/google_ko-KR-Neural2-B.wav) |
| **클라우드 (한국어 전용)** | Google Cloud `ko-KR-Neural2-C` (깔끔한 남성) | 월 100만 자 무료 (합법) | [google_ko-KR-Neural2-C.wav](samples/audio/google_ko-KR-Neural2-C.wav) |
| **클라우드 (다국어 HD)** | Google Cloud `ko-KR-Chirp3-HD-Aoede` | 월 100만 자 무료 (합법) | [google_ko-KR-Chirp3-HD-Aoede.wav](samples/audio/google_ko-KR-Chirp3-HD-Aoede.wav) |
| **로컬 오프라인 (₩0)** | Supertonic 3 ONNX `M3` (`steps=12`) | 완전 무료 · API 키 불필요 | [supertonic3_M3.wav](samples/audio/supertonic3_M3.wav) |
| **로컬 오프라인 (₩0)** | Supertonic 3 ONNX `F4` (`steps=12`) | 완전 무료 · API 키 불필요 | [supertonic3_F4.wav](samples/audio/supertonic3_F4.wav) |

---

## 2. 내장 테마 플러그인 (무코드 교체 지원)

`themes/` 아래에 폴더를 추가하는 것만으로 채널 주제를 즉시 확장할 수 있습니다.

| 테마 ID | 채널 컨셉 | 주요 자료 출처 | 기본 비주얼 스타일 |
|---|---|---|---|
| `art-history` | 명화의 결정적 순간 | The Met (`v1.1/search`), AIC IIIF (`1600px+`), e뮤지엄 공공누리 1유형 | 풀블리드 앰비언트 블러 배경 + 원화 1.38× 디테일 크롭 + `Noto Serif KR` |
| `it-deepdive` | 백엔드 아키텍처 해부실 | 로컬 [`knowledge-mcp`](https://github.com/tjdskaqks/knowledge-mcp) (`knowledge.sqlite`, FTS5 + 2글자 LIKE), 로컬 마크다운 | 모던 다크 에디토리얼 카드 + 시안 어절 하이라이트 (`Noto Sans KR`) |
| `urban-engineering` | 도시 인프라 설계 도감 | Smithsonian CC0, NGA IIIF, 로컬 마크다운 | 모던 에디토리얼 + 데이터 차트/연표 씬 분리 |
| `story-anime` | 단편 애니메이션 극장 | 로컬 자체 일러스트(`.jpg`/`.png`/`.webp`) | 2.5D 시네마틱 레터박스 + 좌↔우 부드러운 카메라 패닝 + 영화관 자막 |

---

## 3. 핵심 아키텍처 및 안전장치

- **저작권 Fail-Closed 화이트리스트 (`LicenseGate`)**:
  - `FrozenDictionary` 기반 교차 검증으로 **CC0 / Public Domain**(The Met, AIC, Cleveland, NGA, Smithsonian, Wikimedia CC0 한정)과 **국립중앙박물관 e뮤지엄 공공누리 제1유형(출처표시, 의무 출처문 자동 생성)** 및 자체 원본(`owned-original`)만 통과시킵니다.
  - **`CC BY-SA`**, `CC BY-NC`, `CC BY-ND`, **공공누리 제2·3·4유형**, 그리고 Microsoft ToS 위반인 **`edge-tts`** 는 코드·매니페스트 단계에서 즉시 차단합니다.
- **수익화 정책 대응 (YouTube YPP 2027-02 롱폼 8,000시간 / 비진정성 정책)**:
  - **인간 검수 게이트**: 오프닝 훅 승인(`ApproveHook=true`)과 최소 80자 이상의 고유 비평(`EditorialCommentary`)이 없으면 스토리보드 생성을 차단합니다.
  - **듀얼 산출 + 템플릿 엔트로피**: 4종 훅 패턴 순환, 유입용 1분 쇼츠(`9:16`, 5컷 + 본편 유도 브릿지 CTA) + 수익화 본체 12컷 롱폼(`16:9`, 3연속 정지 이미지 금지·동적 모션 4컷 이상) + 출처 포함 블로그 마크다운을 동시 생성합니다.
- **`.NET 11 / C# 14` 실무 성능 가드레일**:
  - `SocketsHttpHandler`(풀 수명 2분·유휴 30초) 단일 공유 `HttpClient`, `429`/`4xx`/`410 Gone` 무재시도 및 소스별 예외 격리
  - `[JsonSerializable]` Source Generator, `AsSpan().EnumerateLines()` 제로 할당 지향 파싱
  - `Channel.CreateBounded<T>` 배압 큐 + `Stream.CopyToAsync` 직결 (85KB+ 고해상도 원화·오디오 LOH 적재 방지)
  - FFmpeg **Intel `h264_qsv` 하드웨어 프로브 우선 + `libx264` 자동 폴백**, `SHA-256` TTS 캐시
- **최신 외부 API·워커 규약 반영**:
  - The Met API 검색(`/public/collection/v1.1/search?offset=...&limit=...`)과 상세(`/public/collection/v1/objects/{id}`) 분리 및 구버전 `/v1/search` 차단
  - AIC IIIF 최소 `1600px` 이상 강제 및 `IiifCropRegion` 부분 크롭 지원
  - Wikimedia Commons 연락처 포함 `User-Agent` 및 동시 요청 3개 이하 강제
  - PDF 2단 라우팅(`PyMuPDF4LLM` 1차 + 복잡/스캔 페이지만 `GeminiFlash` 폴백, `Marker` CPU 단독 금지), `faster-whisper` Windows 호환 `av==18.1.0` + `int8` 핀, `yt-dlp --js-runtimes node` 고정

---

## 4. 사전 요구사항

- [.NET 11 SDK](https://dotnet.microsoft.com/) (`net11.0`)
- [FFmpeg](https://ffmpeg.org/) (`ffmpeg`, `ffprobe`가 `PATH`에 등록되어 있어야 함 — Intel QSV 지원 시 자동 하드웨어 가속)
- *(로컬 오프라인 TTS / Whisper 사용 시)* [uv](https://docs.astral.sh/uv/) 및 Python 3.12+
- *(선택: HyperFrames / Remotion 연동 시)* Node.js 22+ (`npx`)

```powershell
# 저장소 클론 및 빌드·테스트 (59개 단위/통합 테스트)
git clone https://github.com/tjdskaqks/theme-video-factory.git
cd theme-video-factory
dotnet test ThemeVideoFactory.sln
```

---

## 5. TTS 설정 방법 (로컬 ₩0 vs 클라우드 무료 한도)

### 방법 A. API 키 없이 100% 로컬 설치 모델 사용 (`Supertonic 3 ONNX` + `faster-whisper`)

외부 API 키나 카드 등록 없이 내 PC에서 완전 무료·오프라인으로 실행합니다.

```powershell
# 최초 1회 실행: uv로 Python 3.12 가상환경(workers/.venv)에
# supertonic(ONNX), faster-whisper, av==18.1.0, pymupdf4llm 일괄 설치
.\workers\setup-workers.ps1
```

- **첫 실행 시 자동 모델 캐시**: `Supertone/supertonic-3` 모델(약 400MB)이 `~/.cache/supertonic3`에 1회 다운로드된 뒤 영구 오프라인으로 동작합니다.
  - 한국 일부 ISP/방화벽 환경의 Hugging Face IPv6 TLS 리셋(`WinError 10054`)을 방지하기 위해 [workers/supertonic_tts.py](workers/supertonic_tts.py)와 [workers/whisper_align.py](workers/whisper_align.py)에 **IPv4 우선 연결 패치**가 내장되어 있습니다.
- **내장 보이스 10종**: `M1`~`M5` (남성), `F1`~`F5` (여성), 기본 `total_steps=12` (44.1kHz WAV 출력).
- **자동 2차 폴백**: Python 워커가 미설치된 Windows 환경에서는 기본 내장 한국어 음성(`Microsoft Heami Desktop`)으로 자동 폴백되어 테스트가 끊기지 않습니다.
- `theme.yaml` 적용 예시 (`themes/urban-engineering/theme.yaml`):
  ```yaml
  audio:
    ttsProvider: supertonic3-onnx
    voiceName: "M3"
    speakingRate: 1.02
    wordAligner: faster-whisper-int8
  ```

---

### 방법 B. 클라우드 공식 무료 티어 API 키 등록 (고품질 한국어 음성, 월 ₩0 운영)

어댑터가 이미 구현되어 있으므로 **API 키만 등록하면 코드 수정 없이 즉시 전환**됩니다. 키가 비어 있으면 자동으로 방법 A(`supertonic3-onnx`)로 안전 폴백됩니다. *(상세 가이드: [docs/TTS-SETUP.md](docs/TTS-SETUP.md))*

#### 1) Google Cloud TTS (`ko-KR-Neural2-A/B/C`, `Chirp 3: HD` — ⭐ 월 100만 자 무료)
1. [Google Cloud Console](https://console.cloud.google.com/) → 프로젝트 생성 → **Cloud Text-to-Speech API** 사용 설정
2. **결제 → 예산 및 알림**에서 월 ₩1,000 알림 설정 (무료 한도 초과 방지)
3. **API 및 서비스 → 사용자 인증 정보 → API 키 만들기** (`Cloud Text-to-Speech API`로 키 제한 권장)
4. PowerShell에 영구 등록(둘 중 택 1):
   ```powershell
   # 옵션 1: Windows 사용자 환경변수 영구 등록
   setx GOOGLE_CLOUD_TTS_API_KEY "AIzaSy..."

   # 옵션 2: 프로젝트 루트의 .env.local 파일에 저장 (.gitignore에 의해 Git 커밋 차단됨)
   # GOOGLE_CLOUD_TTS_API_KEY=AIzaSy...
   ```

#### 2) Azure AI Speech `F0` Free Tier (`InJoonNeural`, `SunHiNeural` — 월 50만 자 무료)
1. [Azure Portal](https://portal.azure.com/) → **Speech Services** 생성 시 가격 책정 계층을 반드시 **`Free F0`** 선택 (한도 초과 시 과금 대신 자동 차단)
2. 지역(`koreacentral`)과 `KEY 1`을 환경변수 또는 `.env.local`에 등록:
   ```powershell
   setx AZURE_SPEECH_KEY "<KEY 1>"
   setx AZURE_SPEECH_REGION "koreacentral"
   ```

#### 3) Gemini Flash TTS (감정 연출 + Batch 50% 할인 & 폴백)
```powershell
setx GEMINI_API_KEY "AIzaSy..."
```

#### 클라우드 보이스 한 번에 비교 오디션하기
키를 등록한 뒤 아래 스크립트를 실행하면 `demo-out\cloud-audition\` 폴더에 Google 7종(`Neural2-A/B/C` + `Chirp3-HD` 4종) 및 Azure 4종 비교 WAV가 즉시 생성됩니다:
```powershell
.\scripts\audition-cloud-tts.ps1
```

---

## 6. CLI 사용법 (원샷 실행 & 단계별 실행)

### 원샷 MP4 생성 (`produce`)

```powershell
# 1) 명화 쇼츠 (The Met CC0 실 API 수집 + Google TTS/Supertonic + Intel QSV MP4)
dotnet run --project src/ThemeVideoFactory.Cli -- produce `
  --theme ./themes/art-history `
  --topic "모네의 수련과 19세기 합성 안료의 혁명" `
  --hook "왜 모네는 말년에 수백 장이나 똑같은 수련 연못을 다시 그렸을까요?" `
  --commentary "단순한 인상파의 낭만이 아니라 19세기 화학 산업이 만들어낸 합성 코발트와 카드뮴 안료, 그리고 튜브 물감의 발명이 야외 사생과 색채 혁명을 가능하게 만든 기술사적 분기점을 원화로 해부합니다." `
  --out ./output/monet-ep01 `
  --format shorts

# 2) 2.5D 모션 그림책 단편 (themes/story-anime/assets/에 직접 만든 일러스트 .jpg/.png 배치 후 실행)
dotnet run --project src/ThemeVideoFactory.Cli -- produce `
  --theme ./themes/story-anime `
  --topic "작은 원숭이의 첫 번째 용기" `
  --hook "무리에서 밀려난 작은 원숭이는 왜 끝까지 고개를 숙이지 않았을까요?" `
  --commentary "집단의 경계선에서 스스로 자리를 지켜내는 작은 용기와 관계의 온도를 2.5D 시네마틱 모션 그림책 형식으로 풀어낸 단편 스토리입니다." `
  --out ./output/story-ep01 `
  --format shorts
```

### 단계별 서브커맨드

| 커맨드 | 설명 |
|---|---|
| `themes list [--root ./themes]` | 등록된 모든 테마 플러그인 검증 및 요약 출력 |
| `themes validate <themeDir>` | 특정 `theme.yaml`과 템플릿 CSS 가드레일 검증 |
| `ingest --theme <dir> [--offline-seed]` | 오픈 아카이브 / `knowledge.sqlite` / 로컬 일러스트 스트리밍 수집 및 SQLite WAL 저장 |
| `draft --theme <dir> --topic <t>` | 테마 페르소나 + 4종 훅 순환 대본 초안 생성 (`AwaitingHumanReview`) |
| `approve --episode <id> --theme <dir> --hook <h> --commentary <c>` | 인간 검수 훅·고유 해설 승인 (`ApprovedForStoryboard`) |
| `storyboard --episode <id> --theme <dir> --out <dir>` | 쇼츠(5컷) + 롱폼(12컷) + `HyperFrames` HTML + `Remotion` props + 블로그 MD 생성 |
| `synthesize --storyboard <json> --theme <dir>` | SHA-256 캐시 기반 TTS 음성 합성 (`audio-manifest.json` 생성) |
| `align --storyboard <json> --audio-manifest <json> [--use-whisper]` | 실측 오디오 길이 기준 타임라인 재정렬 및 `subtitles.srt` / `captions.json` 생성 |
| `render --bundle <dir> --theme <dir> [--format shorts\|longform\|both]` | Intel `h264_qsv` (폴백 `libx264`) 최종 MP4 인코딩 |
| `produce ...` | `ingest` → `draft` → `approve` → `storyboard` → `synthesize` → `align` → `render` 원샷 실행 |

---

## 7. 프로젝트 구조

```text
theme-video-factory/
├── src/
│   ├── ThemeVideoFactory.Core/      # 테마 파서, 라이선스 게이트, 수집기, SQLite, 대본, TTS, 자막, 렌더러
│   └── ThemeVideoFactory.Cli/       # CLI 오케스트레이터 (themes/ingest/draft/approve/storyboard/synthesize/align/render/produce)
├── tests/
│   └── ThemeVideoFactory.Tests/     # xUnit TDD 수직 슬라이스 테스트 (59개 통과)
├── themes/                          # 무코드 교체 테마 플러그인 (art-history, it-deepdive, urban-engineering, story-anime)
├── workers/                         # 로컬 Python 워커 (supertonic_tts.py, whisper_align.py, requirements.txt, setup-workers.ps1)
├── scripts/                         # 클라우드 TTS 비교 오디션 스크립트 (audition-cloud-tts.ps1)
├── samples/                         # CC0 명화 쇼츠 샘플 영상·이미지·음성 비교 샘플
├── docs/TTS-SETUP.md                # A안(로컬) & B안(클라우드 무료 티어) TTS 상세 가이드
└── GLOSSARY.md                      # 도메인 용어집
```

---

## 8. 개발 워크플로우 (사용한 스킬 & MCP)

- **적용한 에이전트 스킬**: `codebase-design` (Deep Module & Seam 설계), `tdd` (Seam 1~7 Red → Green 수직 슬라이스 59개 테스트), `domain-modeling` (`GLOSSARY.md` 도메인 용어 정립)
- **활용한 MCP 서버**:
  - **[`knowledge-mcp`](https://github.com/tjdskaqks/knowledge-mcp)** *(자체 구축 ₩0 로컬 지식 MCP 서버 — `.NET 11` + SQLite FTS5 trigram + `sqlite-vec`/로컬 ONNX 하이브리드 검색)*:
    - 개발 단계에서 사전 의사결정(ADR-003/004)과 `HyperFrames`/`Remotion` 최신 릴리스 변경점을 2단계 요약→본문 조회로 참조하고, 구현·벤치마크·트러블슈팅 노트 4건을 영구 기록했습니다.
    - 런타임에서도 `it-deepdive` 테마의 `knowledge-sqlite` 어댑터가 `knowledge.sqlite`를 읽기 전용으로 직접 조회해 영상 대본의 1차 근거 자료로 활용합니다.
  - **`jetbrains-rider` MCP**: 솔루션 빌드(`build_solution_start`/`state`) 및 파일·프로젝트 진단(`get_file_problems`, `get_project_problems`)으로 경고 0·오류 0 검증
  - **`mobbin_mobbin` MCP**: UI 레퍼런스 조회 시도 (유료 플랜 필요 확인)

