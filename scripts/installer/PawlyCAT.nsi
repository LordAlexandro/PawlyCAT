Unicode true
!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "Sections.nsh"
!include "ConverterIdentity.nsh"
!ifdef SIGNED_BASELINE
!include "StrFunc.nsh"
${StrTrimNewLines}
!endif

!ifdef VERIFY_INSTANCE
    !define ProductRegistration "PawlyCAT.${VERIFY_INSTANCE}"
    !define ShortcutName "PawlyCAT verification ${VERIFY_INSTANCE}"
!else
    !define ProductRegistration "PawlyCAT"
    !define ShortcutName "PawlyCAT"
!endif
!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\${ProductRegistration}"
Name "PawlyCAT"
Caption "PawlyCAT ${APP_VERSION}"
OutFile "${SETUP_OUT}"
InstallDir "$LOCALAPPDATA\Programs\${ProductRegistration}"
InstallDirRegKey HKCU "${UninstallKey}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${FILE_VERSION}"
VIAddVersionKey "ProductName" "PawlyCAT"
VIAddVersionKey "FileDescription" "PawlyCAT Setup"
VIAddVersionKey "FileVersion" "${FILE_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "CompanyName" "PawlyCAT"
VIAddVersionKey "LegalCopyright" "Copyright (c) PawlyCAT contributors"

!define MUI_ABORTWARNING
!define MUI_ICON "${BRAND_ICON}"
!define MUI_UNICON "${BRAND_ICON}"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${BRAND_WIZARD}"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${BRAND_WIZARD}"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP "${BRAND_HEADER}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!ifdef CONVERTER_INSTALLER
!insertmacro MUI_PAGE_COMPONENTS
!endif
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\PawlyCAT.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_WELCOME
!insertmacro MUI_UNPAGE_CONFIRM
!define MUI_PAGE_CUSTOMFUNCTION_PRE un.ConverterComponentsPre
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "Spanish"

LangString UnsupportedWindows ${LANG_ENGLISH} "PawlyCAT requires 64-bit Windows 10 or later."
LangString UnsupportedWindows ${LANG_SIMPCHINESE} "PawlyCAT 需要 64 位 Windows 10 或更新版本。"
LangString UnsupportedWindows ${LANG_SPANISH} "PawlyCAT requiere Windows 10 de 64 bits o una versión posterior."
LangString InstallFolderConflict ${LANG_ENGLISH} "Choose a new folder for a first install, or use the registered PawlyCAT installation folder to upgrade."
LangString InstallFolderConflict ${LANG_SIMPCHINESE} "首次安装请选择新文件夹。升级时请选择现有的 PawlyCAT 安装目录。"
LangString InstallFolderConflict ${LANG_SPANISH} "Para una instalación nueva, elige una carpeta nueva. Para actualizar, usa la carpeta de instalación actual de PawlyCAT."
LangString BusyInstallation ${LANG_ENGLISH} "Close PawlyCAT or allow the pending update to finish, then try again."
LangString BusyInstallation ${LANG_SIMPCHINESE} "请关闭 PawlyCAT 或等待更新完成后重试。"
LangString BusyInstallation ${LANG_SPANISH} "Cierra PawlyCAT o espera a que termine la actualización pendiente."
LangString ManagedInstallFailure ${LANG_ENGLISH} "Close PawlyCAT and use the latest signed setup to repair this installation. Setup could not verify the managed files or release."
LangString ManagedInstallFailure ${LANG_SIMPCHINESE} "无法验证受管文件或发布版本。请关闭 PawlyCAT，并使用最新的签名安装包修复。"
LangString ManagedInstallFailure ${LANG_SPANISH} "No se pudieron verificar los archivos administrados o la versión. Cierra PawlyCAT y usa el instalador firmado más reciente para reparar la instalación."
LangString PartialUninstall ${LANG_ENGLISH} "Setup removed the files it could verify. Use the latest PawlyCAT setup with a signed update manifest to repair the installation, then run uninstall again."
LangString PartialUninstall ${LANG_SIMPCHINESE} "已清理能够确认的文件。请使用最新的、带签名更新清单的 PawlyCAT 安装包修复后重试卸载。"
LangString PartialUninstall ${LANG_SPANISH} "Se han eliminado los archivos que se pudieron verificar. Repara la instalación con la versión más reciente del instalador de PawlyCAT con manifiesto firmado y luego repite la desinstalación."
LangString ConverterName ${LANG_ENGLISH} "TM/TB Converter"
LangString ConverterName ${LANG_SIMPCHINESE} "TM/TB 转换工具"
LangString ConverterName ${LANG_SPANISH} "Conversor TM/TB"
LangString ConverterInstallFailed ${LANG_ENGLISH} "PawlyCAT was installed. Retry with the separate TM/TB Converter installer."
LangString ConverterInstallFailed ${LANG_SIMPCHINESE} "PawlyCAT 已安装。请使用 TM/TB 转换工具的独立安装包重试。"
LangString ConverterInstallFailed ${LANG_SPANISH} "PawlyCAT está instalado. Vuelve a intentarlo con el instalador independiente del conversor TM/TB."
LangString ConverterUninstallFailed ${LANG_ENGLISH} "PawlyCAT was removed. Retry removing the TM/TB Converter from Windows Installed Apps."
LangString ConverterUninstallFailed ${LANG_SIMPCHINESE} "PawlyCAT 已卸载。请在 Windows 已安装的应用中重新卸载 TM/TB 转换工具。"
LangString ConverterUninstallFailed ${LANG_SPANISH} "PawlyCAT se ha desinstalado. Vuelve a desinstalar el conversor TM/TB en Aplicaciones instaladas de Windows."

!include "${PAYLOAD_UNINSTALL}"

Var LockedInstallId
Var InstallIdentity

!macro ReadInstallIdentity target
    StrCpy ${target} ""
    ReadRegStr $5 HKCU "${UninstallKey}" "InstallLocation"
    ${If} $5 == $INSTDIR
        ReadRegStr $6 HKCU "${UninstallKey}" "InstallId"
        StrLen $5 $6
        ${If} $5 == 38
        ${AndIf} $6 != "{00000000-0000-0000-0000-000000000000}"
            System::Call 'ole32::CLSIDFromString(w r6, g .r5) i.r7'
            ${If} $7 == 0
                StrCpy ${target} $6
            ${EndIf}
        ${EndIf}
    ${EndIf}
!macroend

!macro HoldInstallLock
    !insertmacro ReadInstallIdentity $LockedInstallId
    StrCpy $7 "Local\PawlyCAT.Installation.v1"
    ${If} $LockedInstallId != ""
        StrCpy $7 "$7.$LockedInstallId"
    ${EndIf}
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w r7) p.r8'
    System::Call 'kernel32::WaitForSingleObject(p r8, i 0) i.r9'
    ${If} $9 != 0
    ${AndIf} $9 != 128
        MessageBox MB_ICONSTOP|MB_OK "$(BusyInstallation)" /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
    !insertmacro ReadInstallIdentity $InstallIdentity
    ${If} $InstallIdentity != $LockedInstallId
        System::Call 'kernel32::ReleaseMutex(p r8)'
        System::Call 'kernel32::CloseHandle(p r8)'
        MessageBox MB_ICONSTOP|MB_OK "$(BusyInstallation)" /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
!macroend

!macro UsePrivateRuntime
    System::Call 'kernel32::SetEnvironmentVariableW(w "DOTNET_ROOT", w "$INSTDIR\runtime")'
    System::Call 'kernel32::SetEnvironmentVariableW(w "DOTNET_ROOT_X64", w "$INSTDIR\runtime")'
!macroend

Function .onInit
    SetShellVarContext current
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        MessageBox MB_ICONSTOP|MB_OK "$(UnsupportedWindows)" /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
FunctionEnd

Section "PawlyCAT" SecMain
    SectionIn RO
    ReadRegStr $0 HKCU "${UninstallKey}" "InstallLocation"
    ${If} $0 != $INSTDIR
        ${If} $0 != ""
            Goto conflictingDirectory
        ${EndIf}
        IfFileExists "$INSTDIR\PawlyCAT.exe" conflictingDirectory
        IfFileExists "$INSTDIR\pawlycat-cli.exe" conflictingDirectory
        IfFileExists "$INSTDIR\Uninstall.exe" conflictingDirectory
        IfFileExists "$INSTDIR\app\*.*" conflictingDirectory
        IfFileExists "$INSTDIR\runtime\*.*" conflictingDirectory
    ${EndIf}
    Goto installFiles

conflictingDirectory:
    MessageBox MB_ICONSTOP|MB_OK "$(InstallFolderConflict)" /SD IDOK
    SetErrorLevel 2
    Abort

installFiles:
    !insertmacro HoldInstallLock
    IfFileExists "$INSTDIR\.pawlycat-update\pending.json" busyDirectory
    IfFileExists "$INSTDIR\.pawlycat-update\request.json" busyDirectory
    ${If} $InstallIdentity == ""
        System::Call 'ole32::CoCreateGuid(g .s) i.r7'
        Pop $InstallIdentity
        ${If} $7 != 0
        ${OrIf} $InstallIdentity == ""
            Goto managedFailure
        ${EndIf}
    ${EndIf}
    ${If} ${FileExists} "$INSTDIR\.pawlycat-update\installed.json"
    ${OrIf} ${FileExists} "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.exe"
!ifdef SIGNED_BASELINE
        InitPluginsDir
        SetOutPath "$PLUGINSDIR"
        File "/oname=pawlycat-incoming-baseline.json" "${SIGNED_BASELINE}"
        !insertmacro UsePrivateRuntime
        ; Check the existing installation with the incoming updater, including its process-exit fix.
        File "${PAYLOAD_ROOT}\app\PawlyCAT.Updater.exe"
        File "${PAYLOAD_ROOT}\app\PawlyCAT.Updater.dll"
        File "${PAYLOAD_ROOT}\app\PawlyCAT.Updater.deps.json"
        File "${PAYLOAD_ROOT}\app\PawlyCAT.Updater.runtimeconfig.json"
        ExecWait '"$PLUGINSDIR\PawlyCAT.Updater.exe" --check-baseline "$INSTDIR" "$PLUGINSDIR\pawlycat-incoming-baseline.json"' $0
        ${If} $0 != 0
            Goto managedFailure
        ${EndIf}
!else
        Goto managedFailure
!endif
    ${EndIf}
    SetOutPath "$INSTDIR"
    File "${PAYLOAD_ROOT}\PawlyCAT.exe"
    File "${PAYLOAD_ROOT}\pawlycat-cli.exe"
    SetOutPath "$INSTDIR\app"
    File /r "${PAYLOAD_ROOT}\app\*"
!ifdef SIGNED_BASELINE
    File "/oname=.pawlycat-baseline.json" "${SIGNED_BASELINE}"
!endif
    SetOutPath "$INSTDIR\runtime"
    File /r "${PAYLOAD_ROOT}\runtime\*"

    SetOutPath "$INSTDIR"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    ReadRegDWORD $1 HKCU "${UninstallKey}" "OwnsStartMenuShortcut"
    IfFileExists "$SMPROGRAMS\${ShortcutName}.lnk" 0 createShortcut
    StrCmp $1 1 createShortcut registerInstall
createShortcut:
    ClearErrors
    CreateShortcut "$SMPROGRAMS\${ShortcutName}.lnk" "$INSTDIR\PawlyCAT.exe"
    IfErrors registerInstall
    WriteRegDWORD HKCU "${UninstallKey}" "OwnsStartMenuShortcut" 1
registerInstall:
    WriteRegStr HKCU "${UninstallKey}" "DisplayName" "${ShortcutName}"
    WriteRegStr HKCU "${UninstallKey}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UninstallKey}" "Publisher" "PawlyCAT"
    WriteRegStr HKCU "${UninstallKey}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UninstallKey}" "DisplayIcon" '$\"$INSTDIR\PawlyCAT.exe$\",0'
    WriteRegStr HKCU "${UninstallKey}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegDWORD HKCU "${UninstallKey}" "EstimatedSize" ${PAYLOAD_SIZE_KIB}
    WriteRegDWORD HKCU "${UninstallKey}" "NoModify" 1
    WriteRegDWORD HKCU "${UninstallKey}" "NoRepair" 1
!ifdef SIGNED_BASELINE
    !insertmacro UsePrivateRuntime
    InitPluginsDir
    ExecWait '"$INSTDIR\app\PawlyCAT.Updater.exe" --register "$INSTDIR" "$PLUGINSDIR\pawlycat-retired-runtime.txt"' $0
    ${If} $0 != 0
        Goto managedFailure
    ${EndIf}
    IfFileExists "$PLUGINSDIR\pawlycat-retired-runtime.txt" 0 runtimeCleaned
    ClearErrors
    FileOpen $1 "$PLUGINSDIR\pawlycat-retired-runtime.txt" r
    IfErrors runtimeCleaned
retireRuntime:
    ClearErrors
    FileRead $1 $2
    IfErrors closeRuntimeList
    ${StrTrimNewLines} $2 $2
    StrCpy $3 $2 1
    StrCpy $2 $2 "" 1
    StrCpy $4 $2 8
    StrCmp $4 "runtime\" 0 retireRuntime
    ${If} $3 == "F"
        Delete "$INSTDIR\$2"
    ${ElseIf} $3 == "D"
        RMDir "$INSTDIR\$2"
    ${EndIf}
    Goto retireRuntime
closeRuntimeList:
    FileClose $1
runtimeCleaned:
!endif
    WriteRegStr HKCU "${UninstallKey}" "InstallId" "$InstallIdentity"
    System::Call 'kernel32::ReleaseMutex(p r8)'
    System::Call 'kernel32::CloseHandle(p r8)'
    Goto installDone
busyDirectory:
    MessageBox MB_ICONSTOP|MB_OK "$(BusyInstallation)" /SD IDOK
    SetErrorLevel 2
    Abort
managedFailure:
    MessageBox MB_ICONSTOP|MB_OK "$(ManagedInstallFailure)" /SD IDOK
    SetErrorLevel 2
    Abort
installDone:
SectionEnd

!ifdef CONVERTER_INSTALLER
Section /o "$(ConverterName)" SecConverter
    IfSilent converterInstallDone
    InitPluginsDir
    SetOutPath "$PLUGINSDIR"
    File "/oname=PawlyCAT-Converter-Setup.exe" "${CONVERTER_INSTALLER}"
    ClearErrors
    ExecWait '"$PLUGINSDIR\PawlyCAT-Converter-Setup.exe" /S' $0
    IfErrors converterInstallFailed
    StrCmp $0 0 converterInstallDone
converterInstallFailed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "$(ConverterInstallFailed)" /SD IDOK
converterInstallDone:
SectionEnd
!endif

Section "un.PawlyCAT" SecUnMain
    SectionIn RO
    !insertmacro HoldInstallLock
    StrCpy $4 0
    ${If} ${FileExists} "$INSTDIR\.pawlycat-update\installed.json"
    ${OrIf} ${FileExists} "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.exe"
    ${OrIf} ${FileExists} "$INSTDIR\app\.pawlycat-baseline.json"
        !insertmacro UsePrivateRuntime
        ExecWait '"$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.exe" --uninstall-managed "$INSTDIR"' $0
        ${If} $0 == 3
            MessageBox MB_ICONEXCLAMATION|MB_OK "$(PartialUninstall)" /SD IDOK
            SetErrorLevel 3
            Abort
        ${EndIf}
        ${If} $0 != 0
            MessageBox MB_ICONSTOP|MB_OK "$(ManagedInstallFailure)" /SD IDOK
            SetErrorLevel 2
            Abort
        ${EndIf}
        Delete "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.exe"
        Delete "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.dll"
        Delete "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.deps.json"
        Delete "$INSTDIR\.pawlycat-update\runner\PawlyCAT.Updater.runtimeconfig.json"
        RMDir "$INSTDIR\.pawlycat-update\runner"
        Delete "$INSTDIR\.pawlycat-update\updater.log"
        RMDir "$INSTDIR\.pawlycat-update"
        StrCpy $4 1
    ${EndIf}
    Delete "$INSTDIR\app\.pawlycat-baseline.json"
    ${If} $4 == 1
        !insertmacro DeletePawlyCATRuntime
        RMDir "$INSTDIR\app"
    ${Else}
        !insertmacro DeletePawlyCATPayload
    ${EndIf}
    Delete "$INSTDIR\Uninstall.exe"
    ReadRegDWORD $0 HKCU "${UninstallKey}" "OwnsStartMenuShortcut"
    ${If} $0 == 1
        Delete "$SMPROGRAMS\${ShortcutName}.lnk"
    ${EndIf}
    DeleteRegKey HKCU "${UninstallKey}"
    RMDir "$INSTDIR"
    System::Call 'kernel32::ReleaseMutex(p r8)'
    System::Call 'kernel32::CloseHandle(p r8)'
SectionEnd

Section /o "un.$(ConverterName)" SecUnConverter
    IfSilent converterUninstallDone
    ReadRegStr $0 HKCU "${ConverterUninstallKey}" "InstallLocation"
    StrCmp $0 "${ConverterDir}" 0 converterUninstallDone
    IfFileExists "$0\Uninstall.exe" 0 converterUninstallFailed
    InitPluginsDir
    ClearErrors
    CopyFiles /SILENT "$0\Uninstall.exe" "$PLUGINSDIR\"
    IfErrors converterUninstallFailed
    ExecWait '"$PLUGINSDIR\Uninstall.exe" /S _?=$0' $1
    IfErrors converterUninstallFailed
    StrCmp $1 0 0 converterUninstallFailed
    Goto converterUninstallDone
converterUninstallFailed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "$(ConverterUninstallFailed)" /SD IDOK
converterUninstallDone:
SectionEnd

Function un.onInit
    SetShellVarContext current
FunctionEnd

Function un.ConverterComponentsPre
    ReadRegStr $0 HKCU "${ConverterUninstallKey}" "InstallLocation"
    ${If} $0 != "${ConverterDir}"
        Abort
    ${EndIf}
FunctionEnd
