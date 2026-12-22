Unicode True
!include "MUI2.nsh"
Name "AI工作助手"
OutFile "../dist/AIWorkAssistant-Setup-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\AIWorkAssistant"
RequestExecutionLevel user
SetCompressor /SOLID lzma
!define MUI_ICON "../src/Desktop/Assistant.ico"
!define MUI_UNICON "../src/Desktop/Assistant.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\AIWorkAssistant.exe"
!define MUI_FINISHPAGE_RUN_TEXT "运行 AI工作助手"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWorkAssistant"
!macro CheckClosed
    System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\AIWorkAssistant.Jimeng.v1") p.r0'
    StrCmp $0 0 done
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONEXCLAMATION|MB_OK "请先退出 AI工作助手，然后重试。"
    Abort
    done:
!macroend
Section
    !insertmacro CheckClosed
    SetOutPath "$INSTDIR"
    File /r "../dist/${Stage}/app/*"
    SetOutPath "$INSTDIR\examples"
    File "../examples/check.json"
    SetOutPath "$INSTDIR"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateDirectory "$SMPROGRAMS\AI工作助手"
    CreateShortcut "$SMPROGRAMS\AI工作助手\AI工作助手.lnk" "$INSTDIR\AIWorkAssistant.exe"
    CreateShortcut "$SMPROGRAMS\AI工作助手\示例工作流.lnk" "$INSTDIR\examples"
    CreateShortcut "$DESKTOP\AI工作助手.lnk" "$INSTDIR\AIWorkAssistant.exe"
    WriteRegStr HKCU "${UninstallKey}" "DisplayName" "AI工作助手"
    WriteRegStr HKCU "${UninstallKey}" "DisplayVersion" "0.1.0"
    WriteRegStr HKCU "${UninstallKey}" "DisplayIcon" "$INSTDIR\AIWorkAssistant.exe"
    WriteRegStr HKCU "${UninstallKey}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegDWORD HKCU "${UninstallKey}" "NoModify" 1
    WriteRegDWORD HKCU "${UninstallKey}" "NoRepair" 1
SectionEnd
Section "Uninstall"
    !insertmacro CheckClosed
    Delete "$DESKTOP\AI工作助手.lnk"
    Delete "$SMPROGRAMS\AI工作助手\AI工作助手.lnk"
    Delete "$SMPROGRAMS\AI工作助手\示例工作流.lnk"
    RMDir "$SMPROGRAMS\AI工作助手"
    Delete "$INSTDIR\examples\check.json"
    RMDir "$INSTDIR\examples"
    !include "../dist/${Stage}/files.nsh"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    DeleteRegKey HKCU "${UninstallKey}"
SectionEnd
