$ErrorActionPreference = 'Stop'
$projRoot = 'D:\Antigravity\projects\myasus-gemini-tool'

dotnet run --project "$projRoot\src\AsusApiStandalonePatcher\AsusApiStandalonePatcher.csproj" -c Release -- $projRoot
if ($LASTEXITCODE -ne 0) { throw "Adapter build failed: $LASTEXITCODE" }

$peverify = 'C:\Program Files (x86)\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\x64\PEVerify.exe'
$verifyDir = "$projRoot\scratch_verify"
if (Test-Path $verifyDir) { Remove-Item -Recurse -Force $verifyDir }
New-Item -ItemType Directory -Force -Path $verifyDir | Out-Null

Copy-Item 'D:\Antigravity\projects\myasus-lab\02_x64_unpacked\MyASUS\*.dll' -Destination $verifyDir -Force
Copy-Item 'D:\Antigravity\projects\myasus-lab\02_x64_unpacked\ModuleDll\Preload\*.dll' -Destination $verifyDir -Force
Copy-Item "$projRoot\lib_patched\AsusSSO.dll" -Destination $verifyDir -Force
Copy-Item "$projRoot\lib_patched\AsusAPI.dll" -Destination $verifyDir -Force

& $peverify "$verifyDir\AsusSSO.dll" /IL /MD /NOLOGO
$rcSso = $LASTEXITCODE

# AsusAPI references MyASUS's newer System.IdentityModel.Tokens.Jwt 8.19.2.0
Copy-Item 'D:\Antigravity\projects\myasus-lab\02_x64_unpacked\MyASUS\System.IdentityModel.Tokens.Jwt.dll' -Destination $verifyDir -Force
Copy-Item 'D:\Antigravity\projects\myasus-lab\02_x64_unpacked\MyASUS\Microsoft.IdentityModel.*.dll' -Destination $verifyDir -Force
& $peverify "$verifyDir\AsusAPI.dll" /IL /MD /NOLOGO
$rcApi = $LASTEXITCODE

Remove-Item -Recurse -Force $verifyDir
Write-Host "PEVERIFY_RESULT: AsusSSO=$rcSso AsusAPI=$rcApi"
if ($rcSso -ne 0 -or $rcApi -ne 0) { throw "PEVerify returned non-zero!" }
