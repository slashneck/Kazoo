# Builds everything for a GitHub release into .\dist:
#   KazooSetup-<version>.exe              the installer, with Kazoo inside
#   Kazoo-<version>-win-x64.zip           the program alone, which the auto updater downloads
#   Kazoo-<version>-win-x64.zip.sha256    its checksum, which the updater verifies
#   Kazoo-<version>-source.zip            the source code without build output
#
# Needs the .NET 8 SDK. The version comes from src\Kazoo\Kazoo.csproj.

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Zip entries always use forward slashes, whatever the .NET version behind PowerShell does by default.
function New-Zip([string]$Folder, [string]$Destination, [string]$Prefix = '') {
    $archive = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem $Folder -Recurse -File) {
            $name = $Prefix + $file.FullName.Substring($Folder.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {
        $archive.Dispose()
    }
}

[xml]$project = Get-Content 'src\Kazoo\Kazoo.csproj'
$version = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
Write-Host "Building Kazoo $version"

# 1. The program
$dist = Join-Path $PSScriptRoot 'dist'
$app = Join-Path $dist 'app'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
dotnet publish 'src\Kazoo\Kazoo.csproj' -c Release -r win-x64 --self-contained true -o $app --nologo
if ($LASTEXITCODE) { throw 'Publishing Kazoo failed' }
Get-ChildItem $app -Recurse -Include *.pdb, Microsoft.Web.WebView2.*.xml | Remove-Item
Copy-Item 'LICENSE', 'THIRD-PARTY-NOTICES.md' $app

# 2. The file list. Updates and uninstalling only ever touch the files named here.
$files = Get-ChildItem $app -Recurse -File | ForEach-Object { $_.FullName.Substring($app.Length + 1) } | Sort-Object
[IO.File]::WriteAllLines((Join-Path $app 'kazoo-files.txt'), [string[]]$files, (New-Object Text.UTF8Encoding $false))

# 3. Zip and checksum
$zipName = "Kazoo-$version-win-x64.zip"
$zip = Join-Path $dist $zipName
New-Zip $app $zip
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$sha  $zipName`n")

# 4. Setup
$setupOut = Join-Path $dist 'setup'
dotnet build 'src\Kazoo.Setup\Kazoo.Setup.csproj' -c Release "-p:Version=$version" "-p:PayloadZip=$zip" -o $setupOut --nologo
if ($LASTEXITCODE) { throw 'Building the setup failed' }
Move-Item (Join-Path $setupOut 'KazooSetup.exe') (Join-Path $dist "KazooSetup-$version.exe")
Remove-Item $setupOut, $app -Recurse -Force

# 5. Source code, without build output
$source = Join-Path $dist "Kazoo-$version-source"
New-Item -ItemType Directory $source | Out-Null
Copy-Item '.gitignore', 'LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.md', 'build-release.ps1' $source
foreach ($dir in 'src', 'tools', 'assets') {
    robocopy $dir (Join-Path $source $dir) /E /XD bin obj __pycache__ /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying $dir failed" }
}
$global:LASTEXITCODE = 0
New-Zip $source (Join-Path $dist "Kazoo-$version-source.zip") "Kazoo-$version-source/"
Remove-Item $source -Recurse -Force

Write-Host ''
Write-Host "Done. Release files are in $dist"
Get-ChildItem $dist | Format-Table Name, @{ Name = 'MB'; Expression = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
