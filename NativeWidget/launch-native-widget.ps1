$scriptRoot = $PSScriptRoot
$exeCandidates = @(
  "bin\Release\native-widget-v35\PuppyQuickLog.exe",
  "bin\Release\native-widget-v34\PuppyQuickLog.exe",
  "bin\Release\native-widget-v33\PuppyQuickLog.exe",
  "bin\Release\native-widget-v32\PuppyQuickLog.exe",
  "bin\Release\native-widget-v31\PuppyQuickLog.exe",
  "bin\Release\native-widget-v30\PuppyQuickLog.exe",
  "bin\Release\native-widget-v29\PuppyQuickLog.exe",
  "bin\Release\native-widget-v28\PuppyQuickLog.exe",
  "bin\Release\native-widget-v27\PuppyQuickLog.exe",
  "bin\Release\native-widget-v26\PuppyQuickLog.exe",
  "bin\Release\native-widget-v25\PuppyQuickLog.exe",
  "bin\Release\native-widget-v24\PuppyQuickLog.exe",
  "bin\Release\native-widget-v23\PuppyQuickLog.exe",
  "bin\Release\native-widget-v22\PuppyQuickLog.exe",
  "bin\Release\native-widget-v21\PuppyQuickLog.exe",
  "bin\Release\native-widget-v20\PuppyQuickLog.exe",
  "bin\Release\native-widget-v19\PuppyQuickLog.exe",
  "bin\Release\native-widget-v18\PuppyQuickLog.exe",
  "bin\Release\native-widget-v17\PuppyQuickLog.exe",
  "bin\Release\native-widget-v16\PuppyQuickLog.exe",
  "bin\Release\native-widget-v15\PuppyQuickLog.exe",
  "bin\Release\native-widget-v14\PuppyQuickLog.exe",
  "bin\Release\native-widget-v13\PuppyQuickLog.exe",
  "bin\Release\native-widget-v12\PuppyQuickLog.exe",
  "bin\Release\net5.0-windows\PuppyQuickLog.exe"
)

foreach ($relativePath in $exeCandidates) {
  $exePath = Join-Path $scriptRoot $relativePath
  if (Test-Path $exePath) {
    Start-Process -FilePath $exePath -WorkingDirectory (Split-Path $exePath) -WindowStyle Normal
    exit 0
  }
}

Add-Type -AssemblyName System.Windows.Forms
[System.Windows.Forms.MessageBox]::Show("Puppy Quick Log executable was not found. Please rebuild the native widget.", "Puppy Quick Log") | Out-Null
exit 1
