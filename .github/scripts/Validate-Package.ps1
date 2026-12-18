param(
    [Parameter(Mandatory = $true)]
    [string]$PackagePath,

    [Parameter(Mandatory = $true)]
    [string]$ExpectedVersion
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
    throw "Package not found: $PackagePath"
}

if ($ExpectedVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "Version must contain four numeric components: $ExpectedVersion"
}

$packageTempRoot = if ([string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { [IO.Path]::GetTempPath() } else { $env:RUNNER_TEMP }
$staging = Join-Path $packageTempRoot ("sranksentinel-package-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    # Verify the actual public ZIP too. Extraction on Windows would hide incorrect
    # path casing and backslashes, so inspect entry names and contents directly.
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
    try {
        $hashes = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot '../../Artwork/SHA256SUMS.txt'))
        $entries = @($archive.Entries | Where-Object { $_.FullName -match '^Assets[\\/](Hunts|Zones)[\\/]' })
        if ($hashes.Count -ne 101 -or $entries.Count -ne 101) {
            throw 'Expected exactly one hunt manifest and 50 pairs of banners and portraits.'
        }
        foreach ($line in $hashes) {
            $expectedHash, $name = $line -split '  ', 2
            $entry = $archive.GetEntry($name)
            if ($null -eq $entry) { throw "Missing or misnamed art file: $name" }
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($hash -ne $expectedHash) { throw "Hunt art differs from the approved file: $name" }
        }
    }
    finally { $archive.Dispose() }
    Write-Host 'Verified the hunt manifest and all 100 textures.'

    Expand-Archive -LiteralPath $PackagePath -DestinationPath $staging -Force

    $requiredFiles = @(
        'SRankSentinel.dll',
        'SRankSentinel.json',
        'SRankSentinel.deps.json'
    )

    foreach ($file in $requiredFiles) {
        $path = Join-Path $staging $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Package is missing required top-level file: $file"
        }
    }

    # The runtime loads the same local asset advertised by the installer.
    $crest = Join-Path $staging 'assets/icon.png'
    $sourceCrest = Join-Path $PSScriptRoot '../../assets/icon.png'
    if (-not (Test-Path -LiteralPath $crest -PathType Leaf) -or
        (Get-FileHash -LiteralPath $crest -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath $sourceCrest -Algorithm SHA256).Hash) {
        throw 'The package must contain the original S Rank crest at assets/icon.png.'
    }

    $nestedZip = Get-ChildItem -LiteralPath $staging -Recurse -File -Filter '*.zip' | Select-Object -First 1
    if ($null -ne $nestedZip) {
        throw "Package contains an unexpected nested ZIP: $($nestedZip.FullName)"
    }

    $manifestPath = Join-Path $staging 'SRankSentinel.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

    $expectedValues = [ordered]@{
        InternalName = 'SRankSentinel'
        Name = 'S Rank Sentinel'
        Author = 'MTitan'
        AssemblyVersion = $ExpectedVersion
        DalamudApiLevel = 15
        IconUrl = 'https://raw.githubusercontent.com/MarshalTitan/SRankSentinel/main/assets/icon.png'
    }

    foreach ($property in $expectedValues.Keys) {
        $actual = $manifest.$property
        $expected = $expectedValues[$property]
        if ($actual -ne $expected) {
            throw "Manifest field '$property' is '$actual'; expected '$expected'."
        }
    }

    foreach ($property in @('Punchline', 'Description')) {
        if ([string]::IsNullOrWhiteSpace([string]$manifest.$property)) {
            throw "Manifest field '$property' is required."
        }
    }

    & (Join-Path $PSScriptRoot 'Validate-SentinelCorePackage.ps1') -StagingPath $staging
    Write-Host "Validated SRankSentinel $ExpectedVersion package layout and manifest."
}
finally {
    if (Test-Path -LiteralPath $staging) {
        $resolvedStaging = [IO.Path]::GetFullPath($staging)
        $allowedPrefix = [IO.Path]::GetFullPath($packageTempRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        if (-not $resolvedStaging.StartsWith($allowedPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Unsafe package cleanup path: $resolvedStaging"
        }
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
