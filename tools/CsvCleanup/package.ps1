# Builds a versioned, byte-for-byte repeatable package.
#   ./package.ps1                          release candidate (not for distribution)
#   ./package.ps1 -ApproveVersion 1.0.0    approved release of exactly that version
param([string]$ApproveVersion)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$version = ([xml](Get-Content "$root/CsvCleanup.csproj")).Project.PropertyGroup.Version
if ($ApproveVersion -and $ApproveVersion -ne $version) {
    throw "Approval is for '$ApproveVersion' but the project version is '$version'. Nothing was built."
}
$label = if ($ApproveVersion) { $version } else { "$version-candidate" }
$out = Join-Path $root "bin/package/logicmaple-csv-$label"
$zip = "$out.zip"
if (Test-Path $zip) { throw "$zip already exists. Releases are never overwritten." }
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish "$root/CsvCleanup.csproj" -c Release -o $out -p:UseAppHost=false -p:ContinuousIntegrationBuild=true
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item "$root/README.md", "$root/samples/customers.csv" $out

Add-Type -AssemblyName System.IO.Compression
$stamp = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
$file = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
$archive = [IO.Compression.ZipArchive]::new($file, [IO.Compression.ZipArchiveMode]::Create)
try {
    $names = [string[]](Get-ChildItem $out -File | ForEach-Object Name)
    [Array]::Sort($names, [StringComparer]::Ordinal)
    foreach ($name in $names) {
        $entry = $archive.CreateEntry($name)
        $entry.LastWriteTime = $stamp
        $bytes = [IO.File]::ReadAllBytes((Join-Path $out $name))
        $stream = $entry.Open()
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Dispose()
    }
}
finally { $archive.Dispose(); $file.Dispose() }
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path $zip -Leaf)" | Set-Content "$zip.sha256" -Encoding ascii
Write-Output "$zip`n$hash"
