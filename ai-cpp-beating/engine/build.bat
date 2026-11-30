@echo off
chcp 936 >nul
echo Building referee.exe and tournament.exe ...
set "VCVARS="
for %%P in (
    "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat"
    "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
) do if exist %%P if not defined VCVARS set "VCVARS=%%~P"
if defined VCVARS call "!VCVARS!" >nul 2>&1
cl /nologo /utf-8 /O2 /EHsc /std:c++17 referee.cpp /Fe:referee.exe
cl /nologo /utf-8 /O2 /EHsc /std:c++17 tournament.cpp /Fe:tournament.exe
echo.
echo Done.
pause