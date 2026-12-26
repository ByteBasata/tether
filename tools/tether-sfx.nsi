; Fast ZLIB Self-Extracting Bootstrapper for TetherSetup.
; Unpacks the single shared .NET 10 payload + custom WPF TetherSetupUI.exe into
; a temporary NSIS plugins directory and launches Tether's own glass installer
; immediately in the foreground — zero default NSIS wizard window is ever shown.

Unicode True
SetCompressor zlib
SilentInstall silent
RequestExecutionLevel user
AutoCloseWindow true

!ifndef APP_VERSION
  !define APP_VERSION "1.0.1"
!endif
!ifndef STAGE_DIR
  !error "STAGE_DIR must be defined"
!endif
!ifndef ICON_FILE
  !error "ICON_FILE must be defined"
!endif
!ifndef OUT_FILE
  !error "OUT_FILE must be defined"
!endif

Name "Tether ${APP_VERSION} Setup"
OutFile "${OUT_FILE}"
Icon "${ICON_FILE}"

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "Tether"
VIAddVersionKey "FileDescription" "Tether ${APP_VERSION} Installer"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "ByteBasata"
VIAddVersionKey "LegalCopyright" "Copyright (c) ByteBasata and Tether contributors"

!include "FileFunc.nsh"

Section "Bootstrap"
  InitPluginsDir
  SetOutPath "$PLUGINSDIR\payload"
  File /r "${STAGE_DIR}\*.*"

  ${GetParameters} $R0
  System::Call 'user32::AllowSetForegroundWindow(i -1)'
  ExecWait '"$PLUGINSDIR\payload\TetherSetupUI.exe" --source "$PLUGINSDIR\payload" $R0' $0
  SetOutPath "$TEMP"
  SetErrorLevel $0
SectionEnd
