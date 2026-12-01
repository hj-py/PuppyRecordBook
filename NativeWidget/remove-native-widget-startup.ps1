$shortcutName = "Puppy Quick Log Native.lnk"
foreach ($folder in @([Environment]::GetFolderPath("Startup"), [Environment]::GetFolderPath("Desktop"))) {
  $shortcutPath = Join-Path $folder $shortcutName
  if (Test-Path $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath
    Write-Host "Removed $shortcutPath"
  }
}
