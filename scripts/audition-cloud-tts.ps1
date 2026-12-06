#Requires -Version 5.1
<#
.SYNOPSIS
  Google Cloud Chirp 3: HD (월 100만 자 무료) 및 Azure Speech F0 (월 50만 자 무료)
  한국어 인기 보이스 비교 오디션 샘플을 생성합니다.
.EXAMPLE
  # 현재 터미널에 이미 $env:GOOGLE_CLOUD_TTS_API_KEY가 있거나 setx/.env.local에 등록되어 있으면 바로 실행:
  .\scripts\audition-cloud-tts.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$outDir = Join-Path $root 'demo-out\cloud-audition'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function Resolve-SecretValue([string]$Name) {
    foreach ($scope in @('Process', 'User', 'Machine')) {
        $v = [System.Environment]::GetEnvironmentVariable($Name, $scope)
        if (-not [string]::IsNullOrWhiteSpace($v)) { return $v.Trim() }
    }
    $envLocal = Join-Path $root '.env.local'
    if (Test-Path $envLocal) {
        foreach ($line in Get-Content -LiteralPath $envLocal -Encoding UTF8) {
            $t = $line.Trim()
            if ($t -eq '' -or $t.StartsWith('#')) { continue }
            $idx = $t.IndexOf('=')
            if ($idx -gt 0 -and $t.Substring(0, $idx).Trim().Equals($Name, [StringComparison]::OrdinalIgnoreCase)) {
                return $t.Substring($idx + 1).Trim().Trim('"').Trim("'")
            }
        }
    }
    return $null
}

$sampleText = '왜 모네는 말년에 수백 장이나 똑같은 수련 연못을 다시 그렸을까요? 그 비밀은 19세기 화학 산업이 만들어낸 합성 안료 혁명에 숨어 있습니다.'
$generated = 0

# 1. Google Cloud TTS — Chirp 3: HD (1M chars/month free)
$googleKey = Resolve-SecretValue 'GOOGLE_CLOUD_TTS_API_KEY'
if (-not [string]::IsNullOrWhiteSpace($googleKey)) {
    Write-Host '=== Google Cloud Chirp 3: HD 샘플 생성 중 ===' -ForegroundColor Cyan
    $googleVoices = @(
        'ko-KR-Neural2-A',         # 한국어 전용: 차분하고 부드러운 여성
        'ko-KR-Neural2-B',         # 한국어 전용: 밝고 또렷한 여성
        'ko-KR-Neural2-C',         # 한국어 전용: 안정적이고 깔끔한 남성
        'ko-KR-Chirp3-HD-Aoede',   # 다국어 Chirp 3: 차분한 여성
        'ko-KR-Chirp3-HD-Kore',    # 다국어 Chirp 3: 현대적인 여성
        'ko-KR-Chirp3-HD-Charon',  # 다국어 Chirp 3: 묵직한 남성
        'ko-KR-Chirp3-HD-Fenrir'   # 다국어 Chirp 3: 힘 있는 남성
    )

    foreach ($voice in $googleVoices) {
        $body = @{
            input       = @{ text = $sampleText }
            voice       = @{ languageCode = 'ko-KR'; name = $voice }
            audioConfig = @{ audioEncoding = 'LINEAR16'; speakingRate = 1.02 }
        } | ConvertTo-Json -Depth 5

        $uri = "https://texttospeech.googleapis.com/v1/text:synthesize?key=$([Uri]::EscapeDataString($googleKey))"
        $resp = Invoke-RestMethod -Method Post -Uri $uri -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes($body))
        $bytes = [Convert]::FromBase64String($resp.audioContent)
        $file = Join-Path $outDir "google_$voice.wav"
        [System.IO.File]::WriteAllBytes($file, $bytes)
        Write-Host "  OK -> $file ($($bytes.Length) bytes)" -ForegroundColor Green
        $generated++
    }
} else {
    Write-Host '[SKIP] GOOGLE_CLOUD_TTS_API_KEY 미설정' -ForegroundColor Yellow
}

# 2. Azure Speech F0 Free Tier (500K chars/month free)
$azureKey = Resolve-SecretValue 'AZURE_SPEECH_KEY'
$azureRegion = Resolve-SecretValue 'AZURE_SPEECH_REGION'
if (-not [string]::IsNullOrWhiteSpace($azureKey) -and -not [string]::IsNullOrWhiteSpace($azureRegion)) {
    Write-Host '=== Azure Speech F0 샘플 생성 중 ===' -ForegroundColor Cyan
    $azureVoices = @(
        'ko-KR-InJoonNeural',
        'ko-KR-SunHiNeural',
        'ko-KR-HyunsuMultilingualNeural',
        'ko-KR-SeoHyeonNeural'
    )

    $escapedText = [System.Security.SecurityElement]::Escape($sampleText)
    foreach ($voice in $azureVoices) {
        $ssml = "<speak version='1.0' xml:lang='ko-KR'><voice name='$voice'><prosody rate='+2%'>$escapedText</prosody></voice></speak>"
        $uri = "https://$($azureRegion.Trim()).tts.speech.microsoft.com/cognitiveservices/v1"
        $headers = @{
            'Ocp-Apim-Subscription-Key' = $azureKey
            'X-Microsoft-OutputFormat'  = 'riff-24khz-16bit-mono-pcm'
            'Content-Type'              = 'application/ssml+xml; charset=utf-8'
            'User-Agent'                = 'ThemeVideoFactory/1.0'
        }
        $file = Join-Path $outDir "azure_$voice.wav"
        Invoke-WebRequest -Method Post -Uri $uri -Headers $headers -Body ([System.Text.Encoding]::UTF8.GetBytes($ssml)) -OutFile $file -UseBasicParsing
        $len = (Get-Item $file).Length
        Write-Host "  OK -> $file ($len bytes)" -ForegroundColor Green
        $generated++
    }
} else {
    Write-Host '[SKIP] AZURE_SPEECH_KEY / AZURE_SPEECH_REGION 미설정' -ForegroundColor Yellow
}

if ($generated -eq 0) {
    Write-Host "`n생성된 샘플이 없습니다. setx GOOGLE_CLOUD_TTS_API_KEY `"AIzaSy...`" 또는 .env.local 등록 후 다시 실행하세요." -ForegroundColor Red
    exit 1
}

Write-Host "`n완료! 총 $generated 개 샘플이 $outDir 에 저장되었습니다." -ForegroundColor Cyan
