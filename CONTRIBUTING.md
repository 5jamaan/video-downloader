# Build and verify

Build with Windows PowerShell or PowerShell 7 on Windows. The desktop app uses the Windows .NET Framework compiler.

```powershell
& .\derle.ps1
& .\tests\verify.ps1
& .\package-local.ps1 -OutputDirectory .\dist\release-candidate
```

To also create the Windows setup executable, pass `-InnoCompiler` with the full path to Inno Setup 6’s `ISCC.exe`. Use a new output directory for each package. The source archive includes the current source, build and test scripts, and documentation. Generated binaries and private workspace data are excluded from that archive.

Before publication, review the [MIT license](LICENSE) and the [third-party tool notices](THIRD_PARTY_NOTICES.md). Confirm install and uninstall in a clean Windows profile. In fresh Chrome, Firefox, Edge, and Brave profiles, load the packaged extension, test the desktop connection, and download an authorized sample from the toolbar. Confirm the extension IDs and disclosures before browser-store distribution. The local installer and portable package are unsigned release candidates unless a publisher signs them separately.
