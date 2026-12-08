!ifdef VERIFY_INSTANCE
    !define ConverterProduct "PawlyCAT.LibraryConverter.${VERIFY_INSTANCE}"
    !define ConverterShortcut "PawlyCAT TM-TB verification ${VERIFY_INSTANCE}"
!else
    !define ConverterProduct "PawlyCAT.LibraryConverter"
    !define ConverterShortcut "PawlyCAT TM-TB Converter"
!endif
!define ConverterUninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\${ConverterProduct}"
!define ConverterDir "$LOCALAPPDATA\Programs\${ConverterProduct}"
