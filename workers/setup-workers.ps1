#Requires -Version 5.1
# One-click local Python 3.12 worker venv setup using uv (Windows)
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$venvDir = Join-Path $scriptDir '.venv'

Write-Host "Creating Python 3.12 virtual environment at $venvDir ..."
uv venv --python 3.12 $venvDir
uv pip install --python (Join-Path $venvDir 'Scripts\python.exe') -r (Join-Path $scriptDir 'requirements.txt')
Write-Host "Done! Local Supertonic ONNX & faster-whisper (av==18.1.0) workers are ready."
