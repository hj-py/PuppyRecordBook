$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'MacBook'
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ('puppy-mac-' + [Guid]::NewGuid().ToString('N'))
$output = Join-Path $root 'Puppy-Record-Book-Mac-Setup.zip'
$files = @('Start Here.html', 'Puppy Record Book.webloc', 'Puppy Quick Log.webloc')

New-Item -ItemType Directory -Path $stage | Out-Null
try {
    foreach ($file in $files) {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination (Join-Path $stage $file)
    }
    Copy-Item -LiteralPath (Join-Path $root 'apple-touch-icon-v34.png') -Destination (Join-Path $stage 'Puppy.png')
    $assets = ($files + 'Puppy.png') | ForEach-Object { Join-Path $stage $_ }
    Compress-Archive -LiteralPath $assets -DestinationPath $output -Force
    Write-Output $output
}
finally {
    $assetsToRemove = ($files + 'Puppy.png') | ForEach-Object { Join-Path $stage $_ }
    foreach ($asset in $assetsToRemove) {
        if (Test-Path -LiteralPath $asset -PathType Leaf) { Remove-Item -LiteralPath $asset }
    }
    Remove-Item -LiteralPath $stage
}
