$scriptRoot = $PSScriptRoot
$sandboxPrefix = "C:\Users\CodexSandboxOffline\"
if ($scriptRoot.StartsWith($sandboxPrefix)) {
  $documentsMarker = "\Documents\"
  $documentsIndex = $scriptRoot.IndexOf($documentsMarker)
  if ($documentsIndex -ge 0) {
    $scriptRoot = Join-Path ([Environment]::GetFolderPath("MyDocuments")) $scriptRoot.Substring($documentsIndex + $documentsMarker.Length)
  }
}
$v27ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v27\PuppyQuickLog.exe"
$v26ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v26\PuppyQuickLog.exe"
$v25ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v25\PuppyQuickLog.exe"
$v24ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v24\PuppyQuickLog.exe"
$v23ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v23\PuppyQuickLog.exe"
$v22ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v22\PuppyQuickLog.exe"
$v21ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v21\PuppyQuickLog.exe"
$v20ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v20\PuppyQuickLog.exe"
$v19ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v19\PuppyQuickLog.exe"
$v18ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v18\PuppyQuickLog.exe"
$v17ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v17\PuppyQuickLog.exe"
$v15ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v15\PuppyQuickLog.exe"
$v16ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v16\PuppyQuickLog.exe"
$v14ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v14\PuppyQuickLog.exe"
$v12ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v12\PuppyQuickLog.exe"
$v13ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v13\PuppyQuickLog.exe"
$v11ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v11\PuppyQuickLog.exe"
$v10ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v10\PuppyQuickLog.exe"
$v9ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v9\PuppyQuickLog.exe"
$v8ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v8\PuppyQuickLog.exe"
$v7ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v7\PuppyQuickLog.exe"
$v6ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v6\PuppyQuickLog.exe"
$v5ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v5\PuppyQuickLog.exe"
$v4ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v4\PuppyQuickLog.exe"
$v3ExePath = Join-Path $scriptRoot "bin\Release\native-widget-v3\PuppyQuickLog.exe"
$updatedExePath = Join-Path $scriptRoot "bin\Release\native-widget-updated\PuppyQuickLog.exe"
$defaultExePath = Join-Path $scriptRoot "bin\Release\net5.0-windows\PuppyQuickLog.exe"
$exePath = if (Test-Path $v27ExePath) { $v27ExePath } elseif (Test-Path $v26ExePath) { $v26ExePath } elseif (Test-Path $v25ExePath) { $v25ExePath } elseif (Test-Path $v24ExePath) { $v24ExePath } elseif (Test-Path $v23ExePath) { $v23ExePath } elseif (Test-Path $v22ExePath) { $v22ExePath } elseif (Test-Path $v21ExePath) { $v21ExePath } elseif (Test-Path $v20ExePath) { $v20ExePath } elseif (Test-Path $v19ExePath) { $v19ExePath } elseif (Test-Path $v18ExePath) { $v18ExePath } elseif (Test-Path $v17ExePath) { $v17ExePath } elseif (Test-Path $v16ExePath) { $v16ExePath } elseif (Test-Path $v15ExePath) { $v15ExePath } elseif (Test-Path $v14ExePath) { $v14ExePath } elseif (Test-Path $v13ExePath) { $v13ExePath } elseif (Test-Path $v12ExePath) { $v12ExePath } elseif (Test-Path $v11ExePath) { $v11ExePath } elseif (Test-Path $v10ExePath) { $v10ExePath } elseif (Test-Path $v9ExePath) { $v9ExePath } elseif (Test-Path $v8ExePath) { $v8ExePath } elseif (Test-Path $v7ExePath) { $v7ExePath } elseif (Test-Path $v6ExePath) { $v6ExePath } elseif (Test-Path $v5ExePath) { $v5ExePath } elseif (Test-Path $v4ExePath) { $v4ExePath } elseif (Test-Path $v3ExePath) { $v3ExePath } elseif (Test-Path $updatedExePath) { $updatedExePath } else { $defaultExePath }
foreach ($version in @(35, 34, 33, 32, 31, 30, 29, 28)) {
  $candidate = Join-Path $scriptRoot "bin\Release\native-widget-v$version\PuppyQuickLog.exe"
  if (Test-Path $candidate) {
    $exePath = $candidate
    break
  }
}
if (!(Test-Path $exePath)) {
  Write-Host "Build the native widget first by running build-native-widget.bat."
  exit 1
}
$launcherPath = Join-Path $scriptRoot "launch-native-widget.ps1"
if (!(Test-Path $launcherPath)) {
  Write-Host "Launcher script was not found."
  exit 1
}
$powerShellPath = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"

$shortcutName = "Puppy Quick Log.lnk"
$legacyShortcutNames = @("Puppy Quick Log Native.lnk")
$shell = New-Object -ComObject WScript.Shell
foreach ($folder in @([Environment]::GetFolderPath("Startup"), [Environment]::GetFolderPath("Desktop"))) {
  foreach ($legacyName in $legacyShortcutNames) {
    $legacyPath = Join-Path $folder $legacyName
    if (Test-Path $legacyPath) {
      Remove-Item -LiteralPath $legacyPath -Force
    }
  }
  $shortcutPath = Join-Path $folder $shortcutName
  $shortcut = $shell.CreateShortcut($shortcutPath)
  $shortcut.TargetPath = $powerShellPath
  $shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$launcherPath`""
  $shortcut.WorkingDirectory = $scriptRoot
  $shortcut.IconLocation = $exePath
  $shortcut.Description = "Open native Puppy Quick Log"
  $shortcut.Save()
}
Write-Host "Native Puppy Quick Log startup and desktop shortcuts were installed."
