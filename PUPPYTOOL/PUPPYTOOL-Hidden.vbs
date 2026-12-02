' Runs a PUPPYTOOL PowerShell script with no window: wscript PUPPYTOOL-Hidden.vbs <script.ps1> [args]
Set a = WScript.Arguments
If a.Count = 0 Then WScript.Quit
cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & a(0) & """"
For i = 1 To a.Count - 1
  cmd = cmd & " " & a(i)
Next
CreateObject("WScript.Shell").Run cmd, 0, False
