param(
    [string]$Dotnet = 'dotnet',
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
Push-Location $PSScriptRoot
try {
    & $Dotnet publish src/Desktop/LowerPING.csproj -c Release -r win-x64 --self-contained true -o artifacts/app -p:RestoreLockedMode=true
    if ($LASTEXITCODE -ne 0) { throw "App publish failed ($LASTEXITCODE)." }
    Copy-Item -LiteralPath LICENSE,PRIVACY.md,THIRD-PARTY-NOTICES.txt -Destination artifacts/app/
    if (!$SkipInstaller) {
        & $Dotnet build packaging/LowerPING.Setup.wixproj -c Release
        if ($LASTEXITCODE -ne 0) { throw "Windows installer build failed ($LASTEXITCODE)." }
    }
} finally {
    Pop-Location
}
