@echo off

cd..

title Copilot CLI + LM Studio Fix
cls

echo ================================
echo   FIXED COPILOT CONFIG
echo ================================
echo.

set COPILOT_OFFLINE=true
set COPILOT_PROVIDER_BASE_URL=http://localhost:1234/v1
set COPILOT_MODEL=unsloth/qwen4-35b-a3b
REM set COPILOT_MODEL=qwen4-35b-a3b-gsq-rco

set COPILOT_PROVIDER_MAX_PROMPT_TOKENS=262144
set COPILOT_PROVIDER_MAX_OUTPUT_TOKENS=262144

echo [+] Starting Copilot CLI...
call copilot --banner

cmd /k