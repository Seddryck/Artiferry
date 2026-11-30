<#
.SYNOPSIS
Builds Artiferry PNG and ICO assets from the grayscale masks in assets/logo/layers/.
.DESCRIPTION
Requires ImageMagick 7 (magick on PATH). The Coastal palette has light blue
tiles. Black and White are foreground-only versions for transparent use.
In each mask white is opaque, black is transparent, and gray controls edge
coverage. Keep masks at their original dimensions to preserve alignment.
.EXAMPLE
./Build-Logo.ps1 -Version 0.1.0-preview.1
#>
[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/branding'),

    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z')]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$magick = (Get-Command magick -CommandType Application -TotalCount 1 -ErrorAction Stop).Source
$layerPath = Join-Path $PSScriptRoot 'assets/logo/layers'
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null

$iconSizes = 256, 128, 64, 32, 16
$logoWidths = 940, 470, 256, 128

# Each palette maps the mask names to flat colors. A missing layer is skipped.
# The hull accent can be omitted when it uses the same color as the hull.
$palettes = [ordered]@{
    coastal = @{
        Background = '#C6E4EE'
        Bridge = '#183749'
        Hull = '#183749'
        'Hull-Accent' = '#DB9B54'
        Wake = '#6FA6C5'
        Wordmark = '#183749'
    }
    black = @{
        Bridge = '#000000'
        Hull = '#000000'
        Wake = '#000000'
        Wordmark = '#000000'
    }
    white = @{
        Bridge = '#FFFFFF'
        Hull = '#FFFFFF'
        Wake = '#FFFFFF'
        Wordmark = '#FFFFFF'
    }
}

function Invoke-Magick {
    param([string[]] $Arguments)

    & $magick @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "ImageMagick failed with exit code $LASTEXITCODE while writing $($Arguments[-1])."
    }
}

function Build-Composition {
    param(
        [string] $Kind,
        [string] $Canvas,
        [string] $FerryOffset,
        [int[]] $Widths,
        [string] $PaletteName,
        [hashtable] $Palette
    )

    $ferryCanvas = '512x512'
    $layers = @(
        @{ Name = 'Background'; File = "$Kind-background"; Size = $Canvas; Offset = '+0+0' }
        @{ Name = 'Bridge'; File = 'bridge'; Size = $ferryCanvas; Offset = $FerryOffset }
        @{ Name = 'Hull'; File = 'hull'; Size = $ferryCanvas; Offset = $FerryOffset }
        @{ Name = 'Hull-Accent'; File = 'hull-accent'; Size = $ferryCanvas; Offset = $FerryOffset }
        @{ Name = 'Wake'; File = 'wake'; Size = $ferryCanvas; Offset = $FerryOffset }
    )
    if ($Kind -eq 'logo') {
        $layers += @{ Name = 'Wordmark'; File = 'wordmark'; Size = $Canvas; Offset = '+0+0' }
    }

    $arguments = [System.Collections.Generic.List[string]]::new()
    $arguments.AddRange([string[]] @('-size', $Canvas, 'xc:none'))
    foreach ($layer in $layers) {
        $color = $Palette[$layer.Name]
        if (!$color) { continue }

        $mask = Join-Path $layerPath "$($layer.File).png"
        if (!(Test-Path -LiteralPath $mask -PathType Leaf)) {
            throw "Missing layer mask: $mask"
        }
        $arguments.AddRange([string[]] @(
            '(', '-size', $layer.Size, "xc:$color", $mask,
            '-alpha', 'off', '-compose', 'CopyOpacity', '-composite', ')',
            '-geometry', $layer.Offset, '-compose', 'Over', '-composite', '+geometry'
        ))
    }

    # Save a copy of the full composition at each width to avoid chaining resizes.
    $destinations = foreach ($width in $Widths) {
        $destination = Join-Path $outputPath "artiferry-$Kind-$PaletteName-$width.png"
        $arguments.AddRange([string[]] @(
            '(', '+clone', '-filter', 'Lanczos', '-resize', "${width}x", '-strip',
            '-define', 'png:exclude-chunk=date,time', '-write', "PNG32:$destination", '+delete', ')'
        ))
        $destination
    }
    $arguments.Add('null:')
    Invoke-Magick -Arguments ($arguments.ToArray())
    $destinations
}

$brandingFiles = foreach ($paletteName in $palettes.Keys) {
    $palette = $palettes[$paletteName]
    Build-Composition -Kind 'icon' -Canvas '512x512' -FerryOffset '+0+0' -Widths $iconSizes -PaletteName $paletteName -Palette $palette
    Build-Composition -Kind 'logo' -Canvas '1880x672' -FerryOffset '+80+80' -Widths $logoWidths -PaletteName $paletteName -Palette $palette

    $iconFrames = foreach ($size in $iconSizes) {
        Join-Path $outputPath "artiferry-icon-$paletteName-$size.png"
    }
    $iconFile = Join-Path $outputPath "artiferry-$paletteName.ico"
    Invoke-Magick -Arguments ($iconFrames + $iconFile)
    $iconFile
}

$favicon = Join-Path $outputPath 'favicon.ico'
Copy-Item -LiteralPath (Join-Path $outputPath 'artiferry-coastal.ico') -Destination $favicon -Force
$brandingFiles += $favicon

if ($Version) {
    $archivePath = Join-Path $outputPath "artiferry-branding-$Version.zip"
    $archiveStream = [System.IO.File]::Create($archivePath)
    try {
        $archive = [System.IO.Compression.ZipArchive]::new(
            $archiveStream, [System.IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($file in ($brandingFiles | Sort-Object)) {
                $entry = $archive.CreateEntry([System.IO.Path]::GetFileName($file))
                $entry.LastWriteTime = [System.DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [System.TimeSpan]::Zero)
                $sourceStream = [System.IO.File]::OpenRead($file)
                try {
                    $entryStream = $entry.Open()
                    try {
                        $sourceStream.CopyTo($entryStream)
                    }
                    finally {
                        $entryStream.Dispose()
                    }
                }
                finally {
                    $sourceStream.Dispose()
                }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $archiveStream.Dispose()
    }
}

Write-Output $outputPath
