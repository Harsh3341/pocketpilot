; PocketPilot 2.0 Custom NSIS Installer Hooks (VS Code / T3 Code style)
; - Adds "Open with PocketPilot" to Windows Explorer folder context menus
; - Adds bundled PocketPilot CLI runtime directory to user PATH

!ifndef BUILD_UNINSTALLER
; Helper: checks if substring (top of stack) is in string (next on stack)
Function PP_StrContains
  Exch $R1 ; needle
  Exch
  Exch $R2 ; haystack
  Push $R3
  Push $R4
  Push $R5
  StrLen $R3 $R1
  StrCpy $R4 0
  loop:
    StrCpy $R5 $R2 $R3 $R4
    StrCmp $R5 $R1 done
    StrCmp $R5 "" notfound
    IntOp $R4 $R4 + 1
    Goto loop
  notfound:
    StrCpy $R1 ""
  done:
    Pop $R5
    Pop $R4
    Pop $R3
    Pop $R2
    Exch $R1
FunctionEnd
!endif

!macro customInstall
  ; Explorer context menu: right-click a folder -> "Open with PocketPilot"
  WriteRegStr HKCU "Software\Classes\Directory\shell\PocketPilot" "" "Open with PocketPilot"
  WriteRegStr HKCU "Software\Classes\Directory\shell\PocketPilot" "Icon" "$INSTDIR\PocketPilot.exe,0"
  WriteRegStr HKCU "Software\Classes\Directory\shell\PocketPilot\command" "" '"$INSTDIR\PocketPilot.exe" "%V"'

  ; Explorer context menu: right-click inside a folder background -> "Open with PocketPilot"
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\PocketPilot" "" "Open with PocketPilot"
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\PocketPilot" "Icon" "$INSTDIR\PocketPilot.exe,0"
  WriteRegStr HKCU "Software\Classes\Directory\Background\shell\PocketPilot\command" "" '"$INSTDIR\PocketPilot.exe" "%V"'

  ; Add bundled CLI runtime directory to per-user PATH if not already present
  ReadRegStr $0 HKCU "Environment" "Path"
  StrCpy $1 "$INSTDIR\resources\runtime"
  ${If} $0 == ""
    WriteRegExpandStr HKCU "Environment" "Path" "$1"
  ${Else}
    Push $0
    Push $1
    Call PP_StrContains
    Pop $2
    ${If} $2 == ""
      WriteRegExpandStr HKCU "Environment" "Path" "$0;$1"
    ${EndIf}
  ${EndIf}

  ; Notify Windows shells of updated PATH
  SendMessage ${HWND_BROADCAST} ${WM_WININICHANGE} 0 "STR:Environment" /TIMEOUT=5000
!macroend

!macro customUnInstall
  DeleteRegKey HKCU "Software\Classes\Directory\shell\PocketPilot"
  DeleteRegKey HKCU "Software\Classes\Directory\Background\shell\PocketPilot"
!macroend
