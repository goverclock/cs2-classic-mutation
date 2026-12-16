param([switch]$Offline)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$dotnet = if (Test-Path '.\sdk\dotnet.exe') {
    (Resolve-Path '.\sdk\dotnet.exe').Path
} else {
    (Get-Command dotnet.exe -ErrorAction Stop).Source
}
function Expand-VerifiedPackage($name, $url, $hash) {
    if (!(Test-Path -LiteralPath $name)) {
        if ($Offline) { throw "Missing offline package: $name" }
        curl.exe -fLsS --retry 2 -o "$name.part" $url
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $url" }
        if ((Get-FileHash -LiteralPath "$name.part" -Algorithm SHA256).Hash -ne $hash) {
            throw "Unexpected SHA256: $name.part"
        }
        Move-Item -LiteralPath "$name.part" -Destination $name
    }
    if ((Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash -ne $hash) {
        throw "Unexpected SHA256: $name. Check the file before retrying."
    }
    tar.exe -xf $name -C framework
    if ($LASTEXITCODE -ne 0) { throw "Extraction failed: $name" }
}
New-Item -ItemType Directory -Force framework | Out-Null
Expand-VerifiedPackage 'mm.zip' 'https://mms.alliedmods.net/mmsdrop/2.0/mmsource-2.0.0-git1494-windows.zip' 'EE8D163A67AA17B524F50B3B747D65865CA3337BD1D08EA14634E4556CA13F10'
Expand-VerifiedPackage 'css.zip' 'https://github.com/roflmuffin/CounterStrikeSharp/releases/download/v1.0.381/counterstrikesharp-with-runtime-windows-1.0.381.zip' 'DF2167C937686B7F7E9612924F5ECF669BE33A666DD7E4C690BE6954D40944AC'
& $dotnet build Mutation -c Release -p:NuGetAudit=false --nologo
if ($LASTEXITCODE -ne 0) { throw 'Mutation build failed.' }
