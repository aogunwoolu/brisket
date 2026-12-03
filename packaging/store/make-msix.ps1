# Builds Brisket's Microsoft Store package: a self-contained Store build (-p:StoreBuild=true, see
# src/Brisket/StorePackage.cs) for x64 and ARM64, each packed as an MSIX, then bundled. The Store signs it when it's
# submitted, so nothing is signed here.
#
#   pwsh packaging/store/make-msix.ps1 -IdentityName <Package/Identity/Name> -Publisher <Package/Identity/Publisher> -PublisherDisplayName <name>
#
# The three values are on Partner Center under the app > Product management > Product identity. Without them the
# package gets placeholders, which is enough to check that it builds, not to submit.
# Output: publish/store/Brisket-<version>.msixbundle
param(
    [string]$IdentityName = 'Brisket.Placeholder',
    [string]$Publisher = 'CN=00000000-0000-0000-0000-000000000000',
    [string]$PublisherDisplayName = 'aogunwoolu',   # must match Partner Center exactly
    [string]$Version,                       # defaults to <Version> in the project file
    [string[]]$Architectures = @('x64', 'arm64')
)
$ErrorActionPreference = 'Stop'
$App = 'Brisket'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $root "src\$App\$App.csproj"
if (-not $Version) { $Version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
# The Store wants four parts, with the last one 0.
$parts = @($Version.Split('.')) + @('0', '0', '0') | Select-Object -First 3
$packageVersion = ($parts -join '.') + '.0'

$sdk = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64\makeappx.exe' | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $sdk) { throw 'makeappx.exe not found: install the Windows 10/11 SDK.' }
$makeappx = $sdk.FullName
$makepri = Join-Path $sdk.DirectoryName 'makepri.exe'

$out = Join-Path $root 'publish\store'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$packages = New-Item -ItemType Directory -Force (Join-Path $out 'packages')

# The resource index (resources.pri) lets Windows pick the right logo size; it only needs the logos and the manifest.
$priDir = New-Item -ItemType Directory -Force (Join-Path $out 'pri')
Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $priDir 'Assets') -Recurse

foreach ($arch in $Architectures) {
    $layout = Join-Path $out "layout-$arch"
    dotnet publish $project -c Release -r "win-$arch" --self-contained true -p:StoreBuild=true -p:Version=$Version -o $layout -nologo -v q
    if ($LASTEXITCODE) { throw "dotnet publish failed for $arch" }
    Get-ChildItem $layout -Filter *.pdb | Remove-Item

    $manifest = (Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw).
        Replace('{IdentityName}', $IdentityName).Replace('{Publisher}', $Publisher).
        Replace('{PublisherDisplayName}', $PublisherDisplayName).Replace('{Version}', $packageVersion).Replace('{Arch}', $arch)
    Set-Content (Join-Path $layout 'AppxManifest.xml') $manifest -Encoding utf8
    Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $layout 'Assets') -Recurse

    Copy-Item (Join-Path $layout 'AppxManifest.xml') $priDir -Force
    & $makepri createconfig /cf (Join-Path $priDir 'priconfig.xml') /dq en-US /pv 10.0.0 /o | Out-Null
    & $makepri new /pr $priDir /cf (Join-Path $priDir 'priconfig.xml') /mn (Join-Path $priDir 'AppxManifest.xml') /of (Join-Path $layout 'resources.pri') /o | Out-Null
    if ($LASTEXITCODE) { throw "makepri failed for $arch" }

    & $makeappx pack /d $layout /p (Join-Path $packages "$App-$Version-$arch.msix") /o | Out-Null
    if ($LASTEXITCODE) { throw "makeappx pack failed for $arch" }
}

$bundle = Join-Path $out "$App-$Version.msixbundle"
& $makeappx bundle /d $packages /p $bundle /bv $packageVersion /o | Out-Null
if ($LASTEXITCODE) { throw 'makeappx bundle failed' }
Get-Item $bundle | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
