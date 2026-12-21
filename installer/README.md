# Windows installer

![Example setup screen with simulated hardware and download options](preview.png)

Build on Windows x64 with .NET Framework 4.8 and PowerShell. Use a fresh release folder produced by build-black-tea.ps1. The setup package contains the same portable archive and checks its SHA-256 and each embedded file. Verify the distributed EXE separately against a trusted release digest. Embedded checks do not authenticate an unsigned installer.

~~~powershell
Compress-Archive -LiteralPath .\dist\BLACK-TEA-Win64 -DestinationPath .\dist\portable.zip
.\installer\Build.ps1 -Portable .\dist\portable.zip
.\dist\BLACK-TEA-Setup-x64.exe --verify | Out-Null
if ($LASTEXITCODE) { throw "Setup verification failed" }
~~~

## Maintenance

- Setup installs into the current user's local Programs folder. The uninstall entry uses HKCU. An update checks for running processes, stages files, verifies hashes and rolls back replacements on a handled installation error. Rerun Setup to repair or update. Keep a portable installation separate.
- A compatible VODKA runtime directory or prior BLACK-TEA configuration can satisfy graphics checks. Save import and cache selection remain in the launcher. No user profile is copied by Setup.
- The Microsoft download option uses SHA-512 and Authenticode checks before starting missing x64 prerequisites. The .NET Desktop 8.0.34 and Visual C++ 14.52 packages are pinned for this preview. Refresh URLs and digests before subsequent releases. Microsoft installers may prompt for permission. Setup does not remove shared prerequisites.
- Graphics downloads use the verified upstream runtime catalog for D3D12 and, on detected RTX hardware, DLSS and Streamline. Archives and extracted files are checked against SHA-256 pins. DLL signatures are verified using Windows PowerShell. Optional add-ons are managed separately in the launcher.
- Uninstall preserves modified files, unrelated data and the separate BLACK-TEA profile. A small temporary removal helper may remain in the Windows temp directory until cleanup.
- Never ship the fixture build, intermediate directory, staging folders or downloaded proprietary packages.

## Isolated checks

The fixture redirects all program and shortcut paths to a fresh child folder. It uses a file instead of the real Apps registration and does not install system prerequisites. It tests a simulated upgrade failure and runs the fixture uninstaller. Run the network check separately to retrieve and verify D3D12 in the test directory.

~~~powershell
$test = Join-Path $PWD 'dist\fixture'
.\installer\Build.ps1 -Portable .\dist\portable.zip -Output $test -Fixture
$env:TEA_FIXTURE_ROOT = Join-Path $test ([guid]::NewGuid().ToString())
& "$test\SetupFixture.exe" | Out-Null
if ($LASTEXITCODE) { throw "See fixture-error.txt in the test folder" }
Get-Content "$test\results.txt"
$env:TEA_FIXTURE_ROOT = Join-Path $test ([guid]::NewGuid().ToString())
& "$test\SetupFixture.exe" --network | Out-Null
if ($LASTEXITCODE) { throw "D3D12 network check failed" }
~~~
