Unicode True
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWorkAssistant"
Name "AI工作助手 v${AppVersion}"
Caption "AI工作助手 v${AppVersion} 安装向导"
OutFile "../dist/AIWorkAssistant-v${AppVersion}-Setup-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\AIWorkAssistant"
InstallDirRegKey HKCU "${UninstallKey}" "InstallLocation"
RequestExecutionLevel user
VIProductVersion "${AppVersion}.0"
VIAddVersionKey "FileDescription" "AI工作助手安装程序"
VIAddVersionKey "FileVersion" "${AppVersion}"
VIAddVersionKey "ProductVersion" "${AppVersion}"
VIAddVersionKey "LegalCopyright" "AI工作助手"
SetCompressor /SOLID lzma
!define MUI_ICON "../src/Desktop/Assistant.ico"
!define MUI_UNICON "../src/Desktop/Assistant.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\AIWorkAssistant.exe"
!define MUI_FINISHPAGE_RUN_TEXT "运行 AI工作助手"
!insertmacro MUI_PAGE_WELCOME
!define MUI_DIRECTORYPAGE_TEXT_TOP "请选择安装文件夹。可以浏览其他磁盘或输入路径，例如 D:\Apps\AIWorkAssistant。确认后点击“安装”。"
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CheckDirectory
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Function CheckDirectory
    ; Older versions saved DisplayIcon without InstallLocation.
    ReadRegStr $0 HKCU "${UninstallKey}" "DisplayIcon"
    ${If} $0 != ""
    ${AndIf} ${FileExists} "$0"
        ${GetParent} "$0" $1
        ${If} $1 == $INSTDIR
            Return
        ${EndIf}
        MessageBox MB_ICONINFORMATION|MB_OK "检测到旧版位于 $1。请先在 Windows 应用列表卸载旧版，再在本页点击安装。您的工作流设置会保留。"
        Abort
    ${EndIf}
    ; Avoid overwriting files in a shared directory such as D:\Apps.
    FindFirst $0 $1 "$INSTDIR\*.*"
    loop:
        StrCmp $1 "" done
        StrCmp $1 "." next
        StrCmp $1 ".." next
        FindClose $0
        MessageBox MB_ICONEXCLAMATION|MB_OK "请选择空文件夹，或在路径末尾添加 \AIWorkAssistant。"
        Abort
    next:
        FindNext $0 $1
        Goto loop
    done:
    FindClose $0
FunctionEnd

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
    WriteRegStr HKCU "${UninstallKey}" "DisplayVersion" "${AppVersion}"
    WriteRegStr HKCU "${UninstallKey}" "InstallLocation" "$INSTDIR"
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
