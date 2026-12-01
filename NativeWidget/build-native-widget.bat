@echo off
copy /Y "..\leo-widget.ico" ".\leo-widget.ico" >nul
dotnet build -c Release -o ".\bin\Release\native-widget-v35"
pause
