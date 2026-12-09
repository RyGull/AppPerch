; WinDock installer (NSIS 3). Per-user install: no admin rights required.
; Build:  makensis -DVERSION=0.1.0 -DSRC_EXE=path\to\WinDock.exe -DOUT_FILE=WinDock-Setup.exe installer/WinDock.nsi

Unicode true
SetCompressor /SOLID lzma

!ifndef VERSION
  !error "Pass -DVERSION=x.y.z"
!endif
!ifndef SRC_EXE
  !error "Pass -DSRC_EXE=<path to published WinDock.exe>"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "WinDock-${VERSION}-Setup.exe"
!endif

!define APP_NAME     "WinDock"
!define APP_EXE      "WinDock.exe"
!define PUBLISHER    "WinDock"
!define UNINST_KEY   "Software\Microsoft\Windows\CurrentVersion\Uninstall\WinDock"
!define RUN_KEY      "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${APP_NAME} ${VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"
RequestExecutionLevel user
ManifestDPIAware true
BrandingText "${APP_NAME} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 RyGull. MIT License."

!include "MUI2.nsh"
!include "LogicLib.nsh"

!define MUI_ICON   "..\src\WinDock\Assets\WinDock.ico"
!define MUI_UNICON "..\src\WinDock\Assets\WinDock.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${APP_NAME} now"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

!define ADMIN_TASK "WinDock (Administrator)" ; logon task of the old admin mode (0.2 to 0.6)
!define SENSOR_EXE "$PROGRAMFILES64\WinDock\WinDockSensors.exe"

; The old admin mode's logon task started this per-user (user-writable) exe elevated with no prompt.
; WinDock 0.7 removes it itself the next time the task runs; the installer removes it right away.
!macro RemoveLegacyAdminTask
  nsExec::Exec '"$SYSDIR\schtasks.exe" /Query /TN "${ADMIN_TASK}"'
  Pop $0
  ${If} $0 == 0
    ExecShellWait "runas" "$SYSDIR\schtasks.exe" '/Delete /TN "${ADMIN_TASK}" /F' SW_HIDE
  ${EndIf}
!macroend

; Close a running dock so its exe can be replaced / removed. A dock running as administrator can't be
; closed from this (normal-rights) installer, so fall back to an elevated taskkill (one UAC prompt).
!macro StopWinDock
  nsExec::Exec 'taskkill /IM ${APP_EXE} /F'
  Pop $0
  Sleep 400
  nsExec::Exec 'cmd /c tasklist /FI "IMAGENAME eq ${APP_EXE}" /NH | find /I "${APP_EXE}"'
  Pop $0
  ${If} $0 == 0
    ExecShellWait "runas" "taskkill.exe" "/IM ${APP_EXE} /F" SW_HIDE
    Sleep 600
  ${EndIf}
!macroend

Section "${APP_NAME} (required)" SecCore
  SectionIn RO
  !insertmacro StopWinDock

  !insertmacro RemoveLegacyAdminTask

  SetOutPath "$INSTDIR"
  File "/oname=${APP_EXE}" "${SRC_EXE}"
  File "/oname=LICENSE.txt" "..\LICENSE"
  File "/oname=THIRD-PARTY-NOTICES.md" "..\THIRD-PARTY-NOTICES.md"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Add/Remove Programs entry (per-user)
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayName"          "${APP_NAME}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayVersion"       "${VERSION}"
  WriteRegStr   HKCU "${UNINST_KEY}" "Publisher"            "${PUBLISHER}"
  WriteRegStr   HKCU "${UNINST_KEY}" "DisplayIcon"          "$INSTDIR\${APP_EXE}"
  WriteRegStr   HKCU "${UNINST_KEY}" "InstallLocation"      "$INSTDIR"
  WriteRegStr   HKCU "${UNINST_KEY}" "UninstallString"      '"$INSTDIR\Uninstall.exe"'
  WriteRegStr   HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  SectionGetSize ${SecCore} $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" $0
SectionEnd

Section "Start automatically when I sign in" SecStartup
  ; Same value WinDock's own "Start with Windows" setting manages.
  WriteRegStr HKCU "${RUN_KEY}" "${APP_NAME}" '"$INSTDIR\${APP_EXE}"'
SectionEnd

Section "Temperature sensors (sensor service and PawnIO driver)" SecSensors
  ; Temperatures need administrator rights to read. WinDock runs with normal rights; a small sensor
  ; service (WinDockSensors.exe, embedded in WinDock.exe) runs as SYSTEM from Program Files instead.
  ; Installing or updating it asks for administrator permission once.
  ${If} ${FileExists} "${SENSOR_EXE}"
    DetailPrint "Updating the sensor service..."
  ${Else}
    DetailPrint "Installing the sensor service..."
  ${EndIf}
  ExecShellWait "runas" "$INSTDIR\${APP_EXE}" "--install-sensors" SW_HIDE
  ${IfNot} ${FileExists} "${SENSOR_EXE}"
    DetailPrint "The sensor service wasn't installed. You can install it later from WinDock Settings > Widgets."
  ${EndIf}

  ; PawnIO: needed for CPU and memory temperatures. winget fetches the publisher's signed installer and
  ; verifies its hash; Windows shows a UAC prompt for the driver.
  SetRegView 64 ; PawnIO registers in the 64-bit view; NSIS defaults to the 32-bit one
  ReadRegStr $0 HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO" "DisplayName"
  SetRegView 32
  ${If} $0 == ""
    DetailPrint "Installing PawnIO with winget..."
    nsExec::ExecToLog 'winget install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity'
    Pop $0
    ${If} $0 != 0
      DetailPrint "PawnIO install did not complete (code $0). You can install it later from WinDock Settings > Widgets."
    ${EndIf}
  ${Else}
    DetailPrint "PawnIO already installed."
  ${EndIf}
SectionEnd

Section "Start menu shortcut" SecStartMenu
  CreateShortcut "$SMPROGRAMS\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section /o "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section "Uninstall"
  !insertmacro StopWinDock

  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\THIRD-PARTY-NOTICES.md"
  RMDir  "$INSTDIR"

  Delete "$SMPROGRAMS\${APP_NAME}.lnk"
  Delete "$DESKTOP\${APP_NAME}.lnk"
  DeleteRegValue HKCU "${RUN_KEY}" "${APP_NAME}"
  DeleteRegKey   HKCU "${UNINST_KEY}"

  !insertmacro RemoveLegacyAdminTask

  ; Sensor service in Program Files: its own --uninstall removes the task and the folder (UAC prompt).
  ${If} ${FileExists} "${SENSOR_EXE}"
    ExecShellWait "runas" "${SENSOR_EXE}" "--uninstall" SW_HIDE
  ${EndIf}
  ; PawnIO is left installed: it's a shared driver other monitoring tools use. Remove it from Settings > Apps if unwanted.

  ; Settings, themes and custom icons live in %APPDATA%\WinDock.
  IfSilent keep
  MessageBox MB_YESNO|MB_ICONQUESTION "Also delete your WinDock settings, themes and custom icons?" /SD IDNO IDNO keep
    RMDir /r "$APPDATA\${APP_NAME}"
  keep:
SectionEnd
