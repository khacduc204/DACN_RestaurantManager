$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$target = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '.runtime8'))
if (!$target.StartsWith($workspace + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe runtime target.' }
$version = '8.0.25'
$metadata = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json' -TimeoutSec 30
$release = $metadata.releases | Where-Object { $_.'aspnetcore-runtime'.version -eq $version } | Select-Object -First 1
$file = $release.'aspnetcore-runtime'.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.zip' } | Select-Object -First 1
if (!$file -or ([uri]$file.url).Host -ne 'builds.dotnet.microsoft.com' -or ([uri]$file.url).Scheme -ne 'https') { throw 'Official runtime metadata not found.' }
New-Item -ItemType Directory -Path $target -Force | Out-Null
$archive = Join-Path $target 'aspnetcore-runtime.zip'
Invoke-WebRequest -UseBasicParsing -Uri $file.url -OutFile $archive -TimeoutSec 180
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $file.hash) { throw 'Runtime SHA512 mismatch.' }
Expand-Archive -LiteralPath $archive -DestinationPath $target -Force
# Use the locally installed matching Core runtime/host if the ASP.NET archive contains only the shared framework.
$installed = 'C:/Program Files/dotnet'
if (!(Test-Path (Join-Path $target 'dotnet.exe'))) { Copy-Item -LiteralPath (Join-Path $installed 'dotnet.exe') -Destination $target }
foreach ($relative in @("host/fxr/$version", "shared/Microsoft.NETCore.App/$version")) {
    $destination = Join-Path $target $relative
    if (!(Test-Path -LiteralPath $destination)) {
        $parent = Split-Path -Parent $destination
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $installed $relative) -Destination $parent -Recurse
    }
}
& (Join-Path $target 'dotnet.exe') --list-runtimes
if ($LASTEXITCODE -ne 0) { throw 'Isolated runtime failed.' }
