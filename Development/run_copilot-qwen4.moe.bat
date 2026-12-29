@echo off

cd..

title Copilot CLI + LM Studio Fix
cls

echo ================================
echo   FIXED COPILOT CONFIG
echo ================================
echo.

set COPILOT_OFFLINE=true
REM set COPILOT_PROVIDER_BASE_URL=http://localhost:1234/v1
REM set COPILOT_MODEL=qwen4-35b-a3b

set COPILOT_PROVIDER_BASE_URL=http://127.0.0.1:8080/v1
set COPILOT_MODEL=strata/qwen4-35b-a3b-gsq-rco-iq3_xxs

set COPILOT_PROVIDER_MAX_PROMPT_TOKENS=262144
set COPILOT_PROVIDER_MAX_OUTPUT_TOKENS=262144

echo [+] Starting Strata...
START strata launch

echo [+] Starting Copilot CLI...
call copilot --banner --allow-all-tools

cmd /k