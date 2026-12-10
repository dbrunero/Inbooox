; Installer di Inbooox per Windows (NSIS 3).
; Si installa per tutti gli utenti in C:\Program Files\Dieghino\Inbooox (servono i permessi di amministratore).
Unicode true
SetCompressor /SOLID lzma

!define APPNAME "Inbooox"
!ifndef VERSION
  !define VERSION "0.1.0"
!endif
!ifndef SOURCE
  !define SOURCE "..\publish\win-x64"
!endif
!ifndef OUTFILE
  !define OUTFILE "..\dist\Inbooox-Setup-${VERSION}.exe"
!endif
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Inbooox"
!define PROGID "Inbooox.eml"

Name "${APPNAME}"
OutFile "${OUTFILE}"
InstallDir "$PROGRAMFILES64\Dieghino\Inbooox"
InstallDirRegKey HKLM "Software\Dieghino\Inbooox" "InstallDir"
RequestExecutionLevel admin
BrandingText "Inbooox ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Inbooox"
VIAddVersionKey "FileDescription" "Installazione di Inbooox"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "Dieghino"
VIAddVersionKey "LegalCopyright" "Dieghino"

!include "MUI2.nsh"
!include "x64.nsh"

!define MUI_ICON "..\src\Inbooox.App\Assets\Inbooox.ico"
!define MUI_UNICON "..\src\Inbooox.App\Assets\Inbooox.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\Inbooox.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Avvia Inbooox"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Italian"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Inbooox richiede Windows 10 o 11 a 64 bit."
    Abort
  ${EndIf}
  ; Chiavi di registro a 64 bit (NSIS è un programma a 32 bit).
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Section "Inbooox" SecMain
  SetShellVarContext all
  ; Chiude un'eventuale copia in esecuzione prima di aggiornarla.
  nsExec::Exec 'taskkill /IM Inbooox.exe /F'

  ; Le versioni precedenti si installavano per il solo utente in %LOCALAPPDATA%\Programs\Inbooox: si tolgono
  ; (la posta, gli account e gli archivi restano dove sono).
  ReadRegStr $0 HKCU "${UNINSTKEY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Disinstalla Inbooox.exe"
    ExecWait '"$0\Disinstalla Inbooox.exe" /S _?=$0'
    Delete "$0\Disinstalla Inbooox.exe"
    RMDir "$0"
  ${EndIf}

  SetOutPath "$INSTDIR"
  File /r "${SOURCE}\*.*"
  File "..\src\Inbooox.App\Assets\Inbooox.ico"

  CreateDirectory "$SMPROGRAMS\Inbooox"
  CreateShortcut "$SMPROGRAMS\Inbooox\Inbooox.lnk" "$INSTDIR\Inbooox.exe"
  CreateShortcut "$DESKTOP\Inbooox.lnk" "$INSTDIR\Inbooox.exe"

  WriteUninstaller "$INSTDIR\Disinstalla Inbooox.exe"
  WriteRegStr HKLM "Software\Dieghino\Inbooox" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayName" "Inbooox"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTKEY}" "Publisher" "Dieghino"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\Inbooox.exe"
  WriteRegStr HKLM "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Disinstalla Inbooox.exe"'
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1

  ; File .eml: Inbooox compare in "Apri con" e si può scegliere come app predefinita.
  WriteRegStr HKLM "Software\Classes\${PROGID}" "" "Messaggio di posta"
  WriteRegStr HKLM "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\Inbooox.ico"
  WriteRegStr HKLM "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\Inbooox.exe" "%1"'
  WriteRegStr HKLM "Software\Classes\.eml\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKLM "Software\Classes\Applications\Inbooox.exe\SupportedTypes" ".eml" ""
  WriteRegStr HKLM "Software\Classes\Applications\Inbooox.exe\shell\open\command" "" '"$INSTDIR\Inbooox.exe" "%1"'
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  ; I messaggi HTML si mostrano con WebView2, già presente in Windows 11: su Windows 10 potrebbe mancare.
  ReadRegStr $0 HKLM "SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  ReadRegStr $1 HKCU "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  ${If} $0 == ""
  ${AndIf} $1 == ""
    MessageBox MB_YESNO|MB_ICONINFORMATION "Per mostrare i messaggi impaginati serve Microsoft Edge WebView2, che su questo PC non risulta installato.$\n$\nSenza, Inbooox mostra comunque il testo dei messaggi.$\n$\nVuoi aprire la pagina per scaricarlo?" IDNO +2
      ExecShell "open" "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
  ${EndIf}
SectionEnd

Section "Uninstall"
  SetShellVarContext all
  nsExec::Exec 'taskkill /IM Inbooox.exe /F'
  Delete "$SMPROGRAMS\Inbooox\Inbooox.lnk"
  RMDir "$SMPROGRAMS\Inbooox"
  Delete "$DESKTOP\Inbooox.lnk"
  RMDir /r "$INSTDIR"
  RMDir "$PROGRAMFILES64\Dieghino"
  DeleteRegKey HKLM "${UNINSTKEY}"
  DeleteRegKey HKLM "Software\Dieghino\Inbooox"
  DeleteRegKey /ifempty HKLM "Software\Dieghino"
  DeleteRegKey HKLM "Software\Classes\${PROGID}"
  DeleteRegValue HKLM "Software\Classes\.eml\OpenWithProgids" "${PROGID}"
  DeleteRegKey HKLM "Software\Classes\Applications\Inbooox.exe"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  ; La posta, gli account e gli archivi restano in %APPDATA%\Inbooox: si cancellano a mano solo se lo si desidera.
SectionEnd
