param([Parameter(Mandatory = $true)][string]$PythonExe)

# Explicit SETUP only. The service/worker never imports or invokes this script.
# Usage: ./scripts/prepare.ps1 -PythonExe <existing CPython 3.12.14 executable>
$ErrorActionPreference = 'Stop'
$taskRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Push-Location -LiteralPath $taskRoot
try {
    & $PythonExe -c "import sys; assert sys.version_info[:3] == (3,12,14), 'python_version_mismatch'"
    if ($LASTEXITCODE -ne 0) { throw 'python_version_mismatch' }
    if (-not (Test-Path -LiteralPath '.venv/Scripts/python.exe')) {
        & $PythonExe -m venv .venv
        if ($LASTEXITCODE -ne 0) { throw 'venv_setup_failed' }
    }
    $taskPython = (Resolve-Path -LiteralPath '.venv/Scripts/python.exe').Path
    & $taskPython -m pip download --disable-pip-version-check --require-hashes --only-binary=:all: --dest .packages/windows -r requirements-gateway.lock
    if ($LASTEXITCODE -ne 0) { throw 'gateway_download_failed' }
    & $taskPython -m pip install --disable-pip-version-check --no-index --find-links .packages/windows --require-hashes --only-binary=:all: -r requirements-gateway.lock
    if ($LASTEXITCODE -ne 0) { throw 'gateway_setup_failed' }
    $taskBase = 'python:3.12.14-slim-bookworm@sha256:392307d22300de8b5986851a12d9176dfc0fc073e65bf6523ebd7dcbeb23564e'
    docker pull $taskBase
    if ($LASTEXITCODE -ne 0) { throw 'base_image_unavailable' }
    docker run --rm --mount "type=bind,source=$taskRoot,target=/task" $taskBase python -m pip download --disable-pip-version-check --require-hashes --only-binary=:all: --dest /task/.packages/linux -r /task/requirements-worker.lock
    if ($LASTEXITCODE -ne 0) { throw 'worker_download_failed' }
    & $taskPython -B scripts/prepare_models.py
    if ($LASTEXITCODE -ne 0) { throw 'model_setup_failed' }
    docker build --tag smart-nutrition-lab-ocr:u10 .
    if ($LASTEXITCODE -ne 0) { throw 'worker_build_failed' }
    & $taskPython -B scripts/record_runtime.py --local
    if ($LASTEXITCODE -ne 0) { throw 'runtime_inventory_mismatch' }
    & $taskPython -B verify_environment.py --wheels --image
    if ($LASTEXITCODE -ne 0) { throw 'environment_verification_failed' }
    Write-Output 'Prepared isolated synthetic OCR environment; start with .venv/Scripts/python.exe -B serve.py'
}
finally {
    Pop-Location
}
