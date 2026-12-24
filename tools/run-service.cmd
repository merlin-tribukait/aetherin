@echo off
python "D:\AETHERIN\aetherin\tools\service.py" >> "D:\AETHERIN\aetherin\prototype\backend\service.log" 2>&1
exit /b %ERRORLEVEL%
