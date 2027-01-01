Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "x64.nsh"

!ifndef PRODUCT_VERSION
  !error "Build using scripts/Build-Installer.ps1"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\SaruJL"
!define PRODUCT_ID "SaruJL-Local-Install-v1"
Name "SaruJL ${PRODUCT_VERSION}"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\SaruJL"
InstallDirRegKey HKCU "Software\SaruJL" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID zlib
SetOverwrite on
BrandingText "SaruJL"
VIProductVersion "${PRODUCT_VERSION}.0"
VIAddVersionKey /LANG=1041 "ProductName" "SaruJL"
VIAddVersionKey /LANG=1041 "FileDescription" "SaruJL Windows x64 セットアップ"
VIAddVersionKey /LANG=1041 "FileVersion" "${PRODUCT_VERSION}"
VIAddVersionKey /LANG=1041 "LegalCopyright" "SaruJL"

!define MUI_ABORTWARNING
!define MUI_ICON "../src/SaruJL/SaruJL.ico"
!define MUI_UNICON "../src/SaruJL/SaruJL.ico"
!define MUI_WELCOMEPAGE_TEXT "SaruJL を現在のユーザー用にインストールします。$\r$\n$\r$\nJSON Lines (.jsonl) を開くアプリの候補として登録できます。既定のアプリは変更しません。$\r$\n$\r$\n更新する場合は、すべての SaruJL ウィンドウを閉じてください。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\SaruJL.exe"
!define MUI_FINISHPAGE_RUN_TEXT "SaruJL を起動する"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "Japanese"

Var NoIntegration

!macro CheckUnused FileName
  ${If} ${FileExists} "$INSTDIR\${FileName}"
    ClearErrors
    FileOpen $0 "$INSTDIR\${FileName}" a
    ${If} ${Errors}
      MessageBox MB_OK|MB_ICONSTOP "「${FileName}」を変更できません。SaruJL の全ウィンドウを閉じてからやり直してください。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    FileClose $0
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "SaruJL には 64 ビットの Windows が必要です。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  SetShellVarContext current
  SetRegView 64
  ; The isolated smoke test uses /NoIntegration to avoid changing the user's shell.
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/NoIntegration" $1
  ${IfNot} ${Errors}
    StrCpy $NoIntegration "1"
  ${EndIf}
FunctionEnd

Function ValidateInstallDirectory
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR", i ${NSIS_MAX_STRLEN}, w .r0, p 0) i.r1'
  ${If} $1 == 0
  ${OrIf} $1 >= ${NSIS_MAX_STRLEN}
    Goto bad_directory
  ${EndIf}
  StrCpy $INSTDIR $0
  ${GetRoot} "$INSTDIR" $0
  ${If} $INSTDIR == $0
  ${OrIf} $INSTDIR == "$0\"
    Goto bad_directory
  ${EndIf}
  IfFileExists "$INSTDIR\*" 0 done
  ReadINIStr $0 "$INSTDIR\SaruJL.install.ini" "Install" "Product"
  ${If} $0 != "${PRODUCT_ID}"
    System::Call 'shlwapi::PathIsDirectoryEmptyW(w "$INSTDIR") i.r0'
    ${If} $0 == 0
      Goto bad_directory
    ${EndIf}
  ${EndIf}
  !insertmacro CheckUnused "SaruJL.exe"
  Goto done
bad_directory:
  MessageBox MB_OK|MB_ICONSTOP "空のフォルダー、または SaruJL をインストール済みのフォルダーを選択してください。" /SD IDOK
  SetErrorLevel 2
  Abort
done:
FunctionEnd

Section "SaruJL 本体（必須）" SEC_APP
  SectionIn RO
  Call ValidateInstallDirectory
  SetOutPath "$INSTDIR"
  WriteINIStr "$INSTDIR\SaruJL.install.ini" "Install" "Product" "${PRODUCT_ID}"
  File /r "${PAYLOAD_DIR}/*"
  WriteINIStr "$INSTDIR\SaruJL.install.ini" "Install" "Version" "${PRODUCT_VERSION}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ${If} $NoIntegration != "1"
    WriteINIStr "$INSTDIR\SaruJL.install.ini" "Install" "WindowsIntegration" "1"
    WriteRegStr HKCU "Software\SaruJL" "InstallDir" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "SaruJL"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "SaruJL"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" '"$INSTDIR\SaruJL.exe",0'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
    ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
    CreateDirectory "$SMPROGRAMS\SaruJL"
    CreateShortcut "$SMPROGRAMS\SaruJL\SaruJL.lnk" "$INSTDIR\SaruJL.exe" "" "$INSTDIR\SaruJL.exe" 0
    CreateShortcut "$SMPROGRAMS\SaruJL\アンインストール.lnk" "$INSTDIR\Uninstall.exe"
  ${EndIf}
SectionEnd

Section ".jsonl を開くアプリの候補に登録" SEC_ASSOC
  ${If} $NoIntegration != "1"
    ; Register an Open With candidate only. Never write the extension's default or UserChoice.
    WriteRegStr HKCU "Software\Classes\SaruJL.JsonLines" "" "JSON Lines"
    WriteRegStr HKCU "Software\Classes\SaruJL.JsonLines\DefaultIcon" "" '"$INSTDIR\SaruJL.exe",0'
    WriteRegStr HKCU "Software\Classes\SaruJL.JsonLines\shell\open\command" "" '"$INSTDIR\SaruJL.exe" "%1"'
    WriteRegStr HKCU "Software\Classes\.jsonl\OpenWithProgids" "SaruJL.JsonLines" ""
    WriteRegStr HKCU "Software\Classes\Applications\SaruJL.exe" "FriendlyAppName" "SaruJL"
    WriteRegStr HKCU "Software\Classes\Applications\SaruJL.exe\SupportedTypes" ".jsonl" ""
    WriteRegStr HKCU "Software\Classes\Applications\SaruJL.exe\shell\open\command" "" '"$INSTDIR\SaruJL.exe" "%1"'
    WriteRegStr HKCU "Software\SaruJL\Capabilities" "ApplicationName" "SaruJL"
    WriteRegStr HKCU "Software\SaruJL\Capabilities" "ApplicationDescription" "JSON Lines と SaruTerm のログを表示します。"
    WriteRegStr HKCU "Software\SaruJL\Capabilities" "ApplicationIcon" '"$INSTDIR\SaruJL.exe",0'
    WriteRegStr HKCU "Software\SaruJL\Capabilities\FileAssociations" ".jsonl" "SaruJL.JsonLines"
    WriteRegStr HKCU "Software\RegisteredApplications" "SaruJL" "Software\SaruJL\Capabilities"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  ${EndIf}
SectionEnd

Section /o "デスクトップにショートカットを作成" SEC_DESKTOP
  ${If} $NoIntegration != "1"
    CreateShortcut "$DESKTOP\SaruJL.lnk" "$INSTDIR\SaruJL.exe" "" "$INSTDIR\SaruJL.exe" 0
    WriteINIStr "$INSTDIR\SaruJL.install.ini" "Install" "DesktopShortcut" "1"
  ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_APP} "JSON Lines Viewer と .NET ランタイムをインストールし、スタートメニューにショートカットを追加します。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_ASSOC} "「プログラムから開く」と既定のアプリの候補に SaruJL を追加します。既定のアプリは変更しません。"
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_DESKTOP} "現在のユーザーのデスクトップに SaruJL のショートカットを作成します。"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  ReadINIStr $0 "$INSTDIR\SaruJL.install.ini" "Install" "Product"
  ${If} $0 != "${PRODUCT_ID}"
    MessageBox MB_OK|MB_ICONSTOP "SaruJL のインストール先を確認できません。削除を中止します。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  !insertmacro CheckUnused "SaruJL.exe"
FunctionEnd

Section "Uninstall"
  ReadINIStr $0 "$INSTDIR\SaruJL.install.ini" "Install" "WindowsIntegration"
  ${If} $0 == "1"
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $0 == $INSTDIR
      DeleteRegKey HKCU "${UNINSTALL_KEY}"
      Delete "$SMPROGRAMS\SaruJL\SaruJL.lnk"
      Delete "$SMPROGRAMS\SaruJL\アンインストール.lnk"
      RMDir "$SMPROGRAMS\SaruJL"
      ReadINIStr $1 "$INSTDIR\SaruJL.install.ini" "Install" "DesktopShortcut"
      ${If} $1 == "1"
        Delete "$DESKTOP\SaruJL.lnk"
      ${EndIf}
    ${EndIf}
    ReadRegStr $0 HKCU "Software\Classes\SaruJL.JsonLines\shell\open\command" ""
    ${If} $0 == '"$INSTDIR\SaruJL.exe" "%1"'
      DeleteRegValue HKCU "Software\Classes\.jsonl\OpenWithProgids" "SaruJL.JsonLines"
      DeleteRegKey /ifempty HKCU "Software\Classes\.jsonl\OpenWithProgids"
      DeleteRegKey HKCU "Software\Classes\SaruJL.JsonLines"
      DeleteRegKey HKCU "Software\Classes\Applications\SaruJL.exe"
      DeleteRegValue HKCU "Software\RegisteredApplications" "SaruJL"
      DeleteRegKey HKCU "Software\SaruJL\Capabilities"
      System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
    ${EndIf}
    ReadRegStr $0 HKCU "Software\SaruJL" "InstallDir"
    ${If} $0 == $INSTDIR
      DeleteRegValue HKCU "Software\SaruJL" "InstallDir"
      DeleteRegKey /ifempty HKCU "Software\SaruJL"
    ${EndIf}
  ${EndIf}
  !include "${UNINSTALL_MANIFEST}"
  Delete "$INSTDIR\SaruJL.install.ini"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
