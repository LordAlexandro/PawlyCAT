Unicode true
!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"
!include "ConverterIdentity.nsh"

Name "${ConverterShortcut}"
OutFile "${SETUP_OUT}"
InstallDir "${ConverterDir}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${FILE_VERSION}"
VIAddVersionKey "ProductName" "PawlyCAT TM/TB Converter"
VIAddVersionKey "FileDescription" "PawlyCAT TM/TB Converter Setup"
VIAddVersionKey "FileVersion" "${FILE_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "PawlyCAT"
VIAddVersionKey "LegalCopyright" "Copyright (c) PawlyCAT contributors"

!define MUI_ICON "${BRAND_ICON}"
!define MUI_UNICON "${BRAND_ICON}"
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "Spanish"

LangString ConverterUnsupported ${LANG_ENGLISH} "The converter requires 64-bit Windows 10 or later."
LangString ConverterUnsupported ${LANG_SIMPCHINESE} "转换工具需要 64 位 Windows 10 或更新版本。"
LangString ConverterUnsupported ${LANG_SPANISH} "El conversor requiere Windows 10 de 64 bits o posterior."
LangString ConverterFailed ${LANG_ENGLISH} "Close the converter and any other setup window, then try again."
LangString ConverterFailed ${LANG_SIMPCHINESE} "请关闭转换工具及其他安装窗口后重试。"
LangString ConverterFailed ${LANG_SPANISH} "Cierra el conversor y cualquier otra ventana de instalación. Luego vuelve a intentarlo."

!macro HoldConverterLock
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\${ConverterProduct}.Setup") p.r8'
    ${If} $8 != 0
        System::Call 'kernel32::WaitForSingleObject(p r8, i 0) i.r9'
    ${Else}
        StrCpy $9 -1
    ${EndIf}
    ${If} $9 != 0
    ${AndIf} $9 != 128
        MessageBox MB_ICONSTOP|MB_OK "$(ConverterFailed)" /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
!macroend

Function .onInit
    SetShellVarContext current
    StrCpy $INSTDIR "${ConverterDir}"
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        MessageBox MB_ICONSTOP|MB_OK "$(ConverterUnsupported)" /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
FunctionEnd

Section
    !insertmacro HoldConverterLock
    ReadRegStr $0 HKCU "${ConverterUninstallKey}" "VersionOrder"
    ReadRegStr $1 HKCU "${ConverterUninstallKey}" "InstallLocation"
    ${If} $1 != ""
    ${AndIf} $1 != $INSTDIR
        Goto installFailed
    ${EndIf}
    ${If} $0 != ""
        ${VersionCompare} "$0" "${FILE_VERSION}" $2
        ${If} $2 == 1
            Goto installDone
        ${EndIf}
    ${ElseIf} ${FileExists} "$INSTDIR\PawlyCAT.LibraryConverter.Desktop.exe"
        Goto installFailed
    ${EndIf}
    ClearErrors
    SetOutPath "$INSTDIR"
    File "/oname=PawlyCAT.LibraryConverter.installing" "${CONVERTER_EXE}"
    IfErrors installFailed
    System::Call 'kernel32::MoveFileExW(w "$INSTDIR\PawlyCAT.LibraryConverter.installing", w "$INSTDIR\PawlyCAT.LibraryConverter.Desktop.exe", i 9) i.r0'
    StrCmp $0 0 installFailed

    ClearErrors
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    IfErrors installFailed
    WriteRegStr HKCU "${ConverterUninstallKey}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${ConverterUninstallKey}" "VersionOrder" "${FILE_VERSION}"
    WriteRegStr HKCU "${ConverterUninstallKey}" "DisplayName" "${ConverterShortcut}"
    WriteRegStr HKCU "${ConverterUninstallKey}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${ConverterUninstallKey}" "Publisher" "PawlyCAT"
    WriteRegStr HKCU "${ConverterUninstallKey}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "${ConverterUninstallKey}" "DisplayIcon" "$INSTDIR\PawlyCAT.LibraryConverter.Desktop.exe,0"
    WriteRegDWORD HKCU "${ConverterUninstallKey}" "NoModify" 1
    WriteRegDWORD HKCU "${ConverterUninstallKey}" "NoRepair" 1
    IfErrors installFailed
    ReadRegDWORD $3 HKCU "${ConverterUninstallKey}" "OwnsStartMenuShortcut"
    ${If} $3 == 1
    ${OrIfNot} ${FileExists} "$SMPROGRAMS\${ConverterShortcut}.lnk"
        ClearErrors
        CreateShortcut "$SMPROGRAMS\${ConverterShortcut}.lnk" "$INSTDIR\PawlyCAT.LibraryConverter.Desktop.exe"
        IfErrors installDone
        WriteRegDWORD HKCU "${ConverterUninstallKey}" "OwnsStartMenuShortcut" 1
    ${EndIf}
    Goto installDone
installFailed:
    Delete "$INSTDIR\PawlyCAT.LibraryConverter.installing"
    MessageBox MB_ICONSTOP|MB_OK "$(ConverterFailed)" /SD IDOK
    SetErrorLevel 2
    Abort
installDone:
    System::Call 'kernel32::ReleaseMutex(p r8)'
    System::Call 'kernel32::CloseHandle(p r8)'
SectionEnd

Function un.onInit
    SetShellVarContext current
    ReadRegStr $0 HKCU "${ConverterUninstallKey}" "InstallLocation"
    ${If} $0 != "${ConverterDir}"
    ${OrIf} $0 != $INSTDIR
        SetErrorLevel 2
        Abort
    ${EndIf}
FunctionEnd

Section "Uninstall"
    !insertmacro HoldConverterLock
    ClearErrors
    Delete "$INSTDIR\PawlyCAT.LibraryConverter.Desktop.exe"
    IfErrors uninstallFailed
    Delete "$INSTDIR\PawlyCAT.LibraryConverter.installing"
    ReadRegDWORD $0 HKCU "${ConverterUninstallKey}" "OwnsStartMenuShortcut"
    ${If} $0 == 1
        Delete "$SMPROGRAMS\${ConverterShortcut}.lnk"
    ${EndIf}
    DeleteRegKey HKCU "${ConverterUninstallKey}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    System::Call 'kernel32::ReleaseMutex(p r8)'
    System::Call 'kernel32::CloseHandle(p r8)'
    Goto uninstallDone
uninstallFailed:
    MessageBox MB_ICONSTOP|MB_OK "$(ConverterFailed)" /SD IDOK
    SetErrorLevel 2
    Abort
uninstallDone:
SectionEnd
