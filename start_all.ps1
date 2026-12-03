# Script khởi động toàn bộ Hệ sinh thái GNN-EduGuard (GNN local + Gemini API + ASP.NET Core)
$ErrorActionPreference = "Continue"
$env:CURL_CA_BUNDLE = $null
$env:PYTHONIOENCODING = "utf-8"
$env:AI_ENVIRONMENT = "Development"
$aiDir = Join-Path $PSScriptRoot "ai-service"
$webDir = Join-Path $PSScriptRoot "GNN-EduGuard"
$pythonExe = Join-Path $aiDir ".venv\Scripts\python.exe"
if (-not (Test-Path -LiteralPath $pythonExe)) {
    Write-Error "Khong tim thay Python tai $pythonExe. Hay tao moi truong ai-service/.venv va cai requirements.txt truoc."
    exit 1
}

foreach ($port in 5184, 8000) {
    $probe = [Net.Sockets.TcpClient]::new()
    try {
        $probe.Connect("127.0.0.1", $port)
    } catch [Net.Sockets.SocketException] {
        continue
    } finally {
        $probe.Dispose()
    }
    Write-Error "Cong $port dang duoc su dung. Hay dung phien EduGuard cu, roi chay lai script."
    exit 1
}

Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "     KHOI DONG GNN-EDUGUARD (GEMINI API + ASP.NET CORE)     " -ForegroundColor Cyan
Write-Host "================================================================" -ForegroundColor Cyan

# 1. Kiem tra Gemini API key ma khong in gia tri secret
Write-Host "[1/3] Kiem tra cau hinh Gemini API..." -ForegroundColor Yellow
@'
import os
import sys
from dotenv import load_dotenv
load_dotenv(sys.argv[1], encoding="utf-8-sig")
sys.exit(0 if os.getenv("GEMINI_API_KEY", "").strip() else 2)
'@ | & $pythonExe - (Join-Path $PSScriptRoot ".env")
if ($LASTEXITCODE -eq 2) {
    Write-Warning "Chua co GEMINI_API_KEY. Dien key vao .env roi khoi dong lai; trong luc nay chat chi tra loi theo quy tac/du phong va RAG chua san sang."
} elseif ($LASTEXITCODE -ne 0) {
    Write-Error "Khong kiem tra duoc cau hinh. Hay cai dependency trong ai-service/requirements.txt."
    exit 1
} else {
    Write-Host "Da co GEMINI_API_KEY. Quyen truy cap model se duoc kiem tra khi goi API." -ForegroundColor Green
}

# 2. Khoi dong Python FastAPI AI Microservice (:8000)
Write-Host "[2/3] Khoi dong Python FastAPI AI Microservice tai http://127.0.0.1:8000 ..." -ForegroundColor Yellow
$env:PYTHONPATH = $aiDir
$env:PYTHONDONTWRITEBYTECODE = "1"
$aiProcess = Start-Process -FilePath $pythonExe -ArgumentList "-B", "-m", "uvicorn", "main:app", "--host", "127.0.0.1", "--port", "8000" -WorkingDirectory $aiDir -WindowStyle Hidden -RedirectStandardOutput (Join-Path $aiDir "uvicorn.log") -RedirectStandardError (Join-Path $aiDir "uvicorn-error.log") -PassThru
Write-Host "Log AI: ai-service/uvicorn.log va ai-service/uvicorn-error.log"

Start-Sleep -Seconds 2

# 3. Khoi dong ASP.NET Core Web App + Razor Views (:5184)
Write-Host "[3/3] Khoi dong Web App GNN-EduGuard (Razor Views + Astryx Themes) tai http://127.0.0.1:5184 ..." -ForegroundColor Green
Push-Location $webDir
try {
    dotnet run --launch-profile http
} finally {
    Pop-Location
    if ($aiProcess -and -not $aiProcess.HasExited) {
        Stop-Process -Id $aiProcess.Id
    }
}
