$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'Puppy-Record-Book-Cloud-Source.zip'
if (Test-Path -LiteralPath $output) { throw "Archive already exists: $output" }

Push-Location -LiteralPath $root
try {
    $files = (node -p "require('./tools/stage-firebase.cjs').join('\n')") + @(
        '.gitignore', 'package.json', 'CLOUD-HANDOFF.md', 'FIREBASE-HOSTING.md',
        'GOOGLE-SIGNIN.md', 'PWA-SYNC.md', 'SYNC-AUDIT.md', 'firebase.json',
        'firebase.emulators.json', 'firestore.rules', 'firestore.indexes.json', 'leo-widget.ico',
        'tools/stage-firebase.cjs', 'tools/dev-server.cjs', 'tools/package-cloud-handoff.ps1',
        'tools/package-mac-setup.ps1', 'tools/copy-firebase-book.cjs',
        'MacBook/Start Here.html', 'MacBook/Puppy Record Book.webloc', 'MacBook/Puppy Quick Log.webloc'
    )
    if ($LASTEXITCODE -ne 0) { throw 'Unable to list app assets.' }
    $files += Get-ChildItem -LiteralPath tests -File | Where-Object Extension -in '.cjs','.json' | ForEach-Object { 'tests/' + $_.Name }
    $files += Get-ChildItem -LiteralPath NativeWidget -File | Where-Object Extension -in '.cs','.csproj','.ps1','.bat','.ico' | ForEach-Object { 'NativeWidget/' + $_.Name }
    $files += Get-ChildItem -LiteralPath $root -File | Where-Object Extension -in '.ps1','.bat' | ForEach-Object Name
    $ios = Join-Path $root 'PuppyRecordBook-iOS'
    $files += Get-ChildItem -LiteralPath $ios -File -Recurse | Where-Object Extension -in '.swift','.plist','.md' | ForEach-Object {
        $_.FullName.Substring($root.Length + 1).Replace('\','/')
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::Open($output, 'Create')
    try {
        foreach ($file in ($files | Sort-Object -Unique)) {
            $source = Get-Item -LiteralPath (Join-Path $root $file)
            if ($source.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Not packaging link: $file" }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $source.FullName, "PuppyRecordBook/$file") | Out-Null
        }
    }
    finally { $archive.Dispose() }
    Write-Output $output
}
finally { Pop-Location }
