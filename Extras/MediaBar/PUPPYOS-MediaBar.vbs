' Starts PUPPYOS-MediaBar.ps1 hidden (no console window). Used by the all-users Startup shortcut.
Set sh = CreateObject("WScript.Shell")
p = sh.ExpandEnvironmentStrings("%ProgramData%") & "\PUPPYOS\PUPPYOS-MediaBar.ps1"
sh.Run "powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & p & """", 0, False
